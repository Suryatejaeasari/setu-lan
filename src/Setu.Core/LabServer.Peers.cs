using System.Globalization;

namespace Setu.Core;

// One run of an agent. A restart, sign-out or another Windows user is a new session,
// so private chats never pass from one student to the next.
sealed class Session
{
    public required Pc Pc;
    public required string Run;
    public object? Link;         // the live connection, null while disconnected
    public bool Busy;
    public readonly List<PeerEvent> Queue = new();   // only until the PC confirms them
    readonly Queue<long> _recent = new();

    public bool MayTalk()        // 40 messages in 10 seconds is plenty
    {
        long now = Environment.TickCount64;
        while (_recent.Count > 0 && now - _recent.Peek() > 10000) _recent.Dequeue();
        if (_recent.Count >= 40) return false;
        _recent.Enqueue(now);
        return true;
    }

    long _codeFrom, _codeCount, _codeSize;
    public bool MayCode(int size)    // enough for one person typing to 8 others
    {
        long now = Environment.TickCount64;
        if (now - _codeFrom > 10000) { _codeFrom = now; _codeCount = _codeSize = 0; }
        return ++_codeCount <= 3000 && (_codeSize += size) <= 12_000_000;
    }
}

public sealed record PeerReport(DateTime At, string By, string About, IReadOnlyList<ChatLine> Lines);

// Names, the lab map, and chat between students. The console passes student messages on
// and forgets them; it shows neither the messages nor who is talking, except in a report.
public sealed partial class LabServer
{
    sealed class PeerChat
    {
        public required Session A, B;    // A asked
        public bool Open;
        public Session Other(Session s) => s == A ? B : A;
        public bool Has(Session s) => s == A || s == B;
    }

    readonly Dictionary<string, Session> _sessions = new();
    readonly List<PeerChat> _peers = new();
    readonly HashSet<(string By, string Who)> _blocks = new();
    readonly Dictionary<(string, string), DateTime> _declined = new();
    bool _peersOn, _roomQueued;
    public int LostChatMs = 120_000;     // how long a chat survives a dropped connection

    public readonly List<PeerReport> Reports = new();
    public int ReportCount { get; private set; }
    public readonly Pc Host;             // the console's own place on the map
    bool _myBusy;
    public bool MyBusy { get => _myBusy; set { _myBusy = value; RoomChanged(); Changed?.Invoke(); } }
    public static bool IsBusy(Pc pc) => pc.Active is { Link: not null, Busy: true };   // chosen by the student
    public string Sender => Host.Label ?? Host.Name;

    public bool PeersOn
    {
        get => _peersOn;
        set
        {
            _peersOn = value;
            if (!value) foreach (var p in _peers.ToList()) EndPeer(p, null);
            Broadcast();
        }
    }

    // ---------------- names ----------------
    // Invisible and direction-changing characters would allow look-alike names.
    static string? CleanNick(string? s)
    {
        if (s == null) return null;
        s = new string(s.Normalize().Where(ch => char.GetUnicodeCategory(ch) is not
            (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse)).ToArray());
        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        s = Clip(s, Protocol.MaxNick).Trim();
        return s.Length == 0 ? null : s;
    }

    string? NickProblem(Pc? me, string nick)
    {
        bool Same(string? x) => x != null && x.Equals(nick, StringComparison.OrdinalIgnoreCase);
        bool taken = Pcs.Values.Any(p => p != me && (Same(p.Name) || Same(p.Label) || Same(p.Nick)))
                  || (me != Host && (Same(Host.Name) || Same(Host.Label)));
        return taken ? $"The name \"{nick}\" is already used." : null;
    }

    // Returns the problem, or null when done.
    public string? SetMyName(string? name)
    {
        var n = CleanNick(name);
        if (n != null && NickProblem(Host, n) is { } p) return p;
        Host.Label = n;
        Broadcast(); RoomChanged(); Changed?.Invoke();
        return null;
    }

    // ---------------- lab map ----------------
    // Call after anything students can see has changed. Many changes become one update.
    public void RoomChanged()
    {
        if (_roomQueued) return;
        _roomQueued = true;
        _ = Task.Delay(150).ContinueWith(_ => _post(() =>
        {
            _roomQueued = false;
            foreach (var c in _conns) SendRoom(c);
        }));
    }

    void SendRoom(Conn c)
    {
        var room = Pcs.Values.Select(p => new Seat
        {
            Name = p.Name, Show = p.Disp(AllowNaming), X = p.X, Y = p.Y,
            On = p.Active?.Link != null, Busy = p.Active?.Busy == true
        }).ToList();
        room.Add(new Seat { Name = "", Show = Sender, X = Host.X, Y = Host.Y, On = true, Busy = MyBusy, Host = true });
        c.Wire.Send(new Msg { Kind = "room", Room = room });
    }

    // Student messages the console is holding for delivery right now.
    public int Queued => _sessions.Values.Sum(s => s.Queue.Count);

    // ---------------- sessions ----------------
    // True when this is the same agent run coming back after a dropped connection.
    bool OpenSession(Conn c, Msg h)
    {
        string run = c.Print + (h.Run ?? "");
        bool known = _sessions.TryGetValue(run, out var s) && s.Pc == c.Pc;
        if (!known) _sessions[run] = s = new Session { Pc = c.Pc!, Run = run };
        s!.Link = c; s.Busy = h.Busy;
        c.Session = s;
        bool was = c.Pc!.Active == s;
        if (!was) TakeOver(s);
        return was;
    }

    void TakeOver(Session s)
    {
        var old = s.Pc.Active;
        s.Pc.Active = s;
        if (old == null) return;
        foreach (var p in _peers.Where(p => p.Has(old)).ToList()) EndPeer(p, old);
        _blocks.RemoveWhere(b => b.By == s.Pc.Name);
        old.Queue.Clear();
        if (old.Link == null) _sessions.Remove(old.Run);
    }

    // Two Windows users signed in on one PC: whoever does something is the active one.
    void Activate(Conn c)
    {
        if (c.Pc!.Active == c.Session) return;
        TakeOver(c.Session);
        c.SentD = _seq;          // never the other user's messages
        RoomChanged();
    }

    void SessionLost(Conn c)
    {
        var s = c.Session;
        if (s == null || s.Link != c) return;
        s.Link = null;
        _ = Task.Delay(LostChatMs).ContinueWith(_ => _post(() =>
        {
            if (s.Link != null) return;
            foreach (var p in _peers.Where(p => p.Has(s)).ToList()) EndPeer(p, s);
            if (s.Pc.Active != s) _sessions.Remove(s.Run);
        }));
    }

    void Resend(Conn c, Msg h)
    {
        if (h.Epoch == _epoch) c.Session.Queue.RemoveAll(e => e.Seq <= h.PSeq);
        if (c.Session.Queue.Count > 0) c.Wire.Send(new Msg { Kind = "push", Events = c.Session.Queue.ToList() });
    }

    void Tell(Session to, Session from, string what, string? text = null)
    {
        var e = new PeerEvent { Seq = ++_seq, From = from.Pc.Name, What = what, Text = text };
        to.Queue.Add(e);
        if (to.Queue.Count > 200) to.Queue.RemoveAt(0);
        (to.Link as Conn)?.Wire.Send(new Msg { Kind = "push", Events = new List<PeerEvent> { e } });
    }

    // ---------------- student to student ----------------
    void EndPeer(PeerChat p, Session? by)
    {
        _peers.Remove(p);
        if (by != p.A) Tell(p.A, p.B, "end");
        if (by != p.B) Tell(p.B, p.A, "end");
    }

    // Returns why it was refused, or null.
    string? PeerAction(Conn c, Msg m)
    {
        if (!Pcs.TryGetValue(m.To ?? "", out var pc) || pc == c.Pc) return "That PC is not in the lab.";
        var me = c.Session;
        if (m.What == "block") _blocks.Add((me.Pc.Name, pc.Name));
        if (m.What == "unblock") { _blocks.Remove((me.Pc.Name, pc.Name)); return null; }

        var to = pc.Active;
        var chat = to == null ? null : _peers.FirstOrDefault(p => p.Has(me) && p.Has(to));
        switch (m.What)
        {
            case "ask":
                if (!PeersOn) return "Student chat is off right now.";
                if (to?.Link == null) return "That PC is offline.";
                if (chat is { Open: true }) return null;
                if (chat != null && chat.A == me) return null;          // already asked
                Activate(c);
                if (chat != null) { chat.Open = true; Tell(to, me, "accept"); Tell(me, to, "accept"); return null; }   // both asked
                if (to.Busy) return "They are busy right now.";
                if (_peers.Count(p => p.A == me && !p.Open) >= 5) return "You already have 5 requests waiting.";
                var key = (me.Pc.Name, pc.Name);
                if (_blocks.Contains((pc.Name, me.Pc.Name)) ||
                    _declined.TryGetValue(key, out var t) && (DateTime.UtcNow - t).TotalSeconds < 60) return "They are not taking requests right now.";
                _peers.Add(new PeerChat { A = me, B = to });
                Tell(to, me, "ask");
                return null;
            case "accept":
                if (chat == null || chat.B != me) return "That request is no longer open.";
                if (!chat.Open) { chat.Open = true; Tell(chat.A, me, "accept"); }
                return null;
            case "text":
                if (chat is not { Open: true }) return "This chat has ended.";
                if (string.IsNullOrWhiteSpace(m.Text)) return null;
                Tell(chat.Other(me), me, "text", Clip(m.Text, Protocol.MaxText));
                return null;
            case "decline": case "end": case "block":
                if (chat == null) return null;
                if (!chat.Open && chat.B == me)
                {
                    if (_declined.Count > 500) _declined.Clear();
                    _declined[(chat.A.Pc.Name, me.Pc.Name)] = DateTime.UtcNow;
                    _peers.Remove(chat);
                    Tell(chat.A, me, "decline");      // a block looks like a normal "no"
                }
                else EndPeer(chat, me);
                return null;
        }
        return "Unknown request.";
    }

    bool Report(Pc by, Msg m)
    {
        if (m.Lines == null || m.Lines.Count == 0 || !Pcs.TryGetValue(m.To ?? "", out var about)) return false;
        var lines = m.Lines.TakeLast(Protocol.ReportLines)
            .Select(l => new ChatLine { Seq = l.Seq, Owner = l.Owner == by.Name ? by.Name : about.Name, Text = Clip(l.Text ?? "", Protocol.MaxText) }).ToList();
        foreach (var l in lines) l.From = (l.Owner == by.Name ? by : about).Disp(AllowNaming);
        Reports.Add(new PeerReport(DateTime.Now, $"{by.Disp(AllowNaming)} ({by.Name})", $"{about.Disp(AllowNaming)} ({about.Name})", lines));
        ReportCount++;
        if (Reports.Count > 50) Reports.RemoveAt(0);
        return true;
    }
}
