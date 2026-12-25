using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Setu.Core;

public sealed class Pc
{
    public string Name = "";
    public string? Label;      // admin rename (wins)
    public string? Nick;       // self name
    public string Ip = "", Mac = "", Os = "", Code = "";
    public string? Ver;        // installed Setu version; null = unknown, or older than 1.6
    internal string Update = "";    // installing, or why the last update failed
    internal DateTime UpdateAt;
    public double Cpu, Ram;
    public long Up;
    public DateTime LastSeen;  // default = never
    public bool Dropped;       // connection was lost since LastSeen
    public double X = 24, Y = 24;
    public readonly List<NotifyItem> NotifyQ = new();
    public readonly List<ChatLine> Dm = new();
    internal readonly Queue<string> RecentIds = new();
    internal Session? Active;       // the running agent that private messages go to
    internal long DmDelivered;

    public string Disp(bool naming)
        => !string.IsNullOrWhiteSpace(Label) ? Label!
         : (naming && !string.IsNullOrWhiteSpace(Nick)) ? Nick!
         : Name;
}

// A PC that is connected but not approved. Suspicious: the name was approved before with another ID.
public sealed record WaitingPc(string Name, string Ip, string Print, string Code, bool Suspicious);

// The console's engine: one long-lived connection per PC, messages pushed at once.
// All state is touched only inside 'post' (the UI thread in the real app);
// encryption, identity checks and sockets stay on background threads.
public sealed partial class LabServer
{
    sealed class Conn
    {
        public required Wire Wire;
        public required Msg Hello;
        public required string Ip, Print, Name;
        public required CancellationTokenSource Cts;
        public Pc? Pc;
        public Session Session = null!;
        public long SentC, SentD;
    }

    readonly SetuConfig _cfg;
    readonly Action<Action> _post;
    readonly string _logPath, _trustPath, _pin;
    readonly X509Certificate2 _cert;
    readonly Dictionary<string, string> _trust = new();      // key fingerprint -> PC name
    readonly HashSet<string> _refused = new();               // until the console restarts
    readonly List<Conn> _waiting = new();
    readonly Dictionary<string, int> _perIp = new();         // open connections, guarded by itself
    readonly string _epoch = Guid.NewGuid().ToString("N");
    readonly CancellationTokenSource _cts = new();
    readonly List<Conn> _conns = new();
    readonly Dictionary<string, DateTime> _rejects = new();
    long _seq;   // one counter for chat, dm and notifications
    public int MaxPerIp = 10;
    bool _chatOn, _allowReplies, _allowNaming = true;

    public readonly Dictionary<string, Pc> Pcs = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<ChatLine> Group = new();

    public bool ChatOn { get => _chatOn; set { _chatOn = value; if (!value) Group.Clear(); Broadcast(); } }
    public bool AllowReplies { get => _allowReplies; set { _allowReplies = value; Broadcast(); } }
    public bool AllowNaming { get => _allowNaming; set { _allowNaming = value; Broadcast(); RoomChanged(); } }

    TcpListener? _listener;

    // All raised through 'post'.
    public Action? Changed;
    public Action<ChatLine>? GroupIn;
    public Action<string, ChatLine>? DmIn;
    public Action<string>? DmCleared;     // that PC restarted, its old private chat is gone
    public Action<string>? Logged;

    public LabServer(SetuConfig cfg, X509Certificate2 cert, Action<Action> post, string logPath, string trustPath)
    {
        _cfg = cfg; _cert = cert; _pin = Identity.Pin(cert); _post = post; _logPath = logPath; _trustPath = trustPath;
        if (File.Exists(trustPath))   // a damaged file must be noticed, not treated as "nobody approved"
            _trust = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(trustPath)) ?? _trust;
        Host = new Pc { Name = Environment.MachineName, Label = string.IsNullOrWhiteSpace(cfg.Sender) ? null : cfg.Sender };
    }

    public string Pin => _pin;
    public string Code => Identity.Code(_pin);
    public IReadOnlyList<WaitingPc> Waiting => _waiting
        .Select(c => new WaitingPc(c.Name, c.Ip, c.Print, Identity.Code(c.Print), _trust.ContainsValue(c.Name)))
        .DistinctBy(w => w.Print + w.Name).ToList();

    public bool IsLinked(Pc pc) => _conns.Any(c => c.Pc == pc);

    public void Start()
    {
        try { if (new FileInfo(_logPath) is { Exists: true, Length: > 1_000_000 }) File.Delete(_logPath); } catch { }
        try
        {
            _listener = new TcpListener(IPAddress.Any, _cfg.Port);
            _listener.Start(64);
            Log($"listening on TCP {_cfg.Port}");
        }
        catch (Exception ex) { Log("listen failed: " + ex.Message); return; }
        _ = Task.Run(AcceptAsync);
        _ = Task.Run(() => Discovery.AnswerAsync(_cfg.Port, Log, _cts.Token));
    }

    public void Stop()
    {
        foreach (var c in _conns) c.Wire.Send(new Msg { Kind = "bye" });   // agents delete their chats
        if (_conns.Count > 0) Thread.Sleep(200);
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
    }

    // ---------------- sockets (background) ----------------
    async Task AcceptAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var cli = await _listener!.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(cli));
            }
            catch (Exception ex)
            {
                if (_cts.IsCancellationRequested) return;
                Log("accept error: " + ex.Message);
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
    }

    async Task ServeAsync(TcpClient cli)
    {
        using var _ = cli;
        string ip = (cli.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
        lock (_perIp)   // one PC cannot use up all connections
        {
            int n = _perIp.GetValueOrDefault(ip);
            if (n >= MaxPerIp || _perIp.Values.Sum() >= 300) return;
            _perIp[ip] = n + 1;
        }
        try { await TalkAsync(cli, ip).ConfigureAwait(false); }
        finally { lock (_perIp) if (--_perIp[ip] <= 0) _perIp.Remove(ip); }
    }

    async Task TalkAsync(TcpClient cli, string ip)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        Conn? conn = null;
        Task writer = Task.CompletedTask;
        try
        {
            cli.NoDelay = true;
            using var tls = new SslStream(cli.GetStream(), false);
            string nonce;
            using (var hs = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
            {
                hs.CancelAfter(5000);
                var peek = new byte[1];
                if (await cli.Client.ReceiveAsync(peek, SocketFlags.Peek, hs.Token).ConfigureAwait(false) == 0) return;
                if (peek[0] == (byte)'{') { Refuse(ip, "OLD agent at " + ip + " (before v1.3) - install the new agent there"); return; }
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _cert }, hs.Token).ConfigureAwait(false);
            }
            var wire = new Wire(tls);
            nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            await wire.WriteNowAsync(new Msg { Kind = "challenge", Id = nonce }, cts.Token).ConfigureAwait(false);

            while (true)
            {
                var line = await wire.Reader.ReadAsync(conn == null ? 5000 : Protocol.DeadAfterMs, cts.Token).ConfigureAwait(false);
                if (line == null) return;
                var m = Protocol.Unpack(line);
                if (m == null) { Refuse(ip, $"REFUSED {ip}: bad packet"); return; }

                if (conn != null) { var c = conn; _post(() => OnMsg(c, m)); continue; }

                string name = m.Name ?? "";
                if (m.Kind == "updater" && name.Length is > 0 and <= Protocol.MaxName)
                {
                    writer = AgentLink.Watch(wire.WriteLoopAsync(cts.Token), cts);
                    await ServeUpdaterAsync(wire, m, name, ip, cts).ConfigureAwait(false);
                    return;
                }
                if (m.Kind != "hello" || name.Length is 0 or > Protocol.MaxName || name.Any(char.IsControl)) return;
                string? print = Proven(m, nonce, name);
                if (print == null) { Refuse(ip, $"REFUSED {ip}: '{name}' could not prove its identity"); return; }

                var n = conn = new Conn { Wire = wire, Hello = m, Ip = ip, Print = print, Name = name, Cts = cts };
                writer = AgentLink.Watch(wire.WriteLoopAsync(cts.Token), cts);
                _post(() => Arrive(n));
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (SocketException) { }
        catch (AuthenticationException) { }   // not a Setu agent, or it does not trust this console
        catch (Exception ex) { Log("connection error: " + ex.Message); }
        finally
        {
            cts.Cancel();
            await writer.ConfigureAwait(false);
            if (conn != null) { var c = conn; _post(() => Detach(c)); }
        }
    }

    // The PC's key fingerprint, if it really owns the key it presents.
    string? Proven(Msg m, string nonce, string name)
    {
        try
        {
            byte[] pub = Convert.FromBase64String(m.Key ?? "");
            using var k = ECDsa.Create();
            k.ImportSubjectPublicKeyInfo(pub, out int used);
            if (used != pub.Length || k.KeySize != 256) return null;
            return k.VerifyData(Identity.Challenge(nonce, _pin, name), Convert.FromBase64String(m.Sig ?? ""), HashAlgorithmName.SHA256)
                ? Identity.Print(pub) : null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return null; }
    }

    void Refuse(string ip, string msg)
    {
        string key = ip + msg[0];   // old agent / refused
        lock (_rejects)   // the same PC is logged once a minute
        {
            if (_rejects.TryGetValue(key, out var t) && (DateTime.UtcNow - t).TotalSeconds < 60) return;
            if (_rejects.Count > 500) _rejects.Clear();
            _rejects[key] = DateTime.UtcNow;
        }
        Log(msg);
    }

    // ---------------- state (inside post) ----------------
    void Arrive(Conn c)
    {
        if (_refused.Contains(c.Print)) { Close(c); return; }
        if (_trust.TryGetValue(c.Print, out var n) && n.Equals(c.Name, StringComparison.OrdinalIgnoreCase)) { Attach(c); return; }
        if (_waiting.Count >= 100) { Close(c); return; }
        bool isNew = !_waiting.Any(w => w.Print == c.Print);
        _waiting.Add(c);
        c.Wire.Send(new Msg { Kind = "wait" });
        if (isNew) Log($"{c.Name} ({c.Ip}) is waiting for approval, ID {Identity.Code(c.Print)}");
        Changed?.Invoke();
    }

    static void Close(Conn c) { try { c.Cts.Cancel(); } catch (ObjectDisposedException) { } }

    public void Approve(string print, string name)
    {
        _trust[print] = name;
        SaveTrust();
        foreach (var c in _waiting.Where(w => w.Print == print && w.Name == name).ToList()) { _waiting.Remove(c); Attach(c); }
        Changed?.Invoke();
    }

    // Suspicious ones are left out on purpose: those need a look.
    public void ApproveAll() { foreach (var w in Waiting.Where(w => !w.Suspicious)) Approve(w.Print, w.Name); }

    public void RefusePc(string print)
    {
        _refused.Add(print);
        foreach (var c in _waiting.Where(w => w.Print == print).ToList()) { _waiting.Remove(c); Close(c); }
        Changed?.Invoke();
    }

    // Removes the tile and the approval. If the PC is still running Setu it asks again.
    public void Forget(string machine)
    {
        foreach (var k in _trust.Where(t => t.Value.Equals(machine, StringComparison.OrdinalIgnoreCase)).Select(t => t.Key).ToList()) _trust.Remove(k);
        SaveTrust();
        CancelUpdate(machine);
        if (Pcs.TryGetValue(machine, out var gone) && gone.Active != null)
            foreach (var p in _peers.Where(p => p.Has(gone.Active)).ToList()) EndPeer(p, gone.Active);
        RoomChanged();
        if (Pcs.Remove(machine, out var pc))
            foreach (var c in _conns.Where(c => c.Pc == pc).ToList()) { _conns.Remove(c); Close(c); }
        Changed?.Invoke();
    }

    void SaveTrust()
    {
        try
        {
            File.WriteAllText(_trustPath + ".tmp", JsonSerializer.Serialize(_trust, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(_trustPath + ".tmp", _trustPath, true);
        }
        catch (Exception ex) { Log("could not save approvals: " + ex.Message); }
    }

    // First free spot, row by row.
    public void Place(Pc pc)
    {
        for (int n = 0; ; n++)
        {
            pc.X = 24 + n % 5 * 172; pc.Y = 24 + n / 5 * 94;
            if (Pcs.Values.Append(Host).All(p => p == pc || Math.Abs(p.X - pc.X) >= 156 || Math.Abs(p.Y - pc.Y) >= 78)) return;
        }
    }

    Pc Known(Conn c)
    {
        if (!Pcs.TryGetValue(c.Name, out var pc))
        {
            pc = new Pc { Name = c.Name };
            Place(pc);
            Pcs[c.Name] = pc;
        }
        pc.Ip = c.Ip; pc.Code = Identity.Code(c.Print);
        pc.Mac = Clip(c.Hello.Mac ?? "", 40);
        pc.Os = Clip(c.Hello.Os ?? "", 80);
        pc.Ver = c.Hello.Ver == null ? null : Protocol.Ver(c.Hello.Ver).ToString();
        CheckDone(pc);
        return pc;
    }

    static void Stats(Pc pc, Msg r)
    {
        pc.Cpu = r.Cpu; pc.Ram = r.Ram; pc.Up = r.Up;
        pc.LastSeen = DateTime.Now; pc.Dropped = false;
    }

    void Attach(Conn c)
    {
        var h = c.Hello;
        c.Wire.Reader.Limit = Protocol.MaxLine;
        _conns.Add(c);
        var pc = c.Pc = Known(c);
        pc.Nick = CleanNick(h.Nick) is { } nick && NickProblem(pc, nick) == null ? nick : null;
        Stats(pc, h);
        bool same = h.Epoch == _epoch;   // otherwise its counters belong to an earlier console run
        c.SentC = same ? h.CSeq : 0;
        bool sameRun = OpenSession(c, h);
        if (!sameRun && pc.Dm.RemoveAll(d => d.Seq <= pc.DmDelivered) > 0)   // the PC restarted: old private chat is gone
            DmCleared?.Invoke(pc.Name);
        c.SentD = same && sameRun ? h.DSeq : pc.DmDelivered;
        if (same) pc.NotifyQ.RemoveAll(n => n.Seq <= h.NSeq);
        c.Wire.Send(State());
        if (pc.NotifyQ.Count > 0) c.Wire.Send(new Msg { Kind = "push", Notify = pc.NotifyQ.ToList() });
        Flush(c);
        SendRoom(c);
        Resend(c, h);
        RoomChanged();
        Changed?.Invoke();
    }

    void Detach(Conn c)
    {
        _conns.Remove(c); _waiting.Remove(c);
        if (c.Pc != null && !IsLinked(c.Pc)) c.Pc.Dropped = true;
        SessionLost(c);
        RoomChanged();
        Changed?.Invoke();
    }

    void OnMsg(Conn c, Msg m)
    {
        if (!_conns.Contains(c))
        {
            if (_waiting.Contains(c)) c.Wire.Send(new Msg { Kind = "pong" });   // nothing else until approved
            return;
        }
        var pc = c.Pc!;
        pc.LastSeen = DateTime.Now; pc.Dropped = false;
        switch (m.Kind)
        {
            case "stat":
                Stats(pc, m);
                c.Wire.Send(new Msg { Kind = "pong" });
                break;
            case "nick":
                var nick = CleanNick(m.Nick);
                var problem = !AllowNaming ? "Changing names is turned off right now." : nick == null ? null : NickProblem(pc, nick);
                if (problem == null) { pc.Nick = nick; RoomChanged(); }
                c.Wire.Send(new Msg { Kind = "nick", Ok = problem == null, Nick = nick, Text = problem });
                break;
            case "seen":
                pc.NotifyQ.RemoveAll(n => n.Seq <= m.NSeq);
                c.Session.Queue.RemoveAll(e => e.Seq <= m.PSeq);
                if (c.Session == pc.Active) pc.DmDelivered = Math.Max(pc.DmDelivered, m.DSeq);
                break;
            case "busy":
                c.Session.Busy = m.Busy;
                RoomChanged();
                break;
            case "code":
                PassCode(c, m);
                return;            // nothing on the screen changes
            case "chat":
            case "dm":
            case "peer":
            case "report":
                bool ok = true;
                string? why = null;
                if (m.Id != null && !pc.RecentIds.Contains(m.Id))   // a resend after a lost ack is ignored
                {
                    if (!c.Session.MayTalk()) { ok = false; why = "Too many messages. Wait a few seconds."; }
                    else if (m.Kind == "peer") { why = PeerAction(c, m); ok = why == null; }
                    else if (m.Kind == "report") ok = Report(pc, m);
                    else { if (m.Kind == "dm") Activate(c); ok = FromPc(pc, m); }
                    pc.RecentIds.Enqueue(m.Id);
                    if (pc.RecentIds.Count > 200) pc.RecentIds.Dequeue();
                }
                c.Wire.Send(new Msg { Kind = "ack", Id = m.Id, Ok = ok, Text = why, To = m.To, What = m.What ?? m.Kind });
                break;
        }
        Changed?.Invoke();
    }

    bool FromPc(Pc pc, Msg m)
    {
        if (!string.IsNullOrWhiteSpace(m.DmText)) { AddDm(pc, pc.Disp(AllowNaming), m.DmText!, pc.Name); return true; }
        if (string.IsNullOrWhiteSpace(m.ChatText) || !ChatOn || !AllowReplies) return false;
        AddGroup(pc.Disp(AllowNaming), m.ChatText!, pc.Name);
        return true;
    }

    Msg State() => new() { Kind = "state", Epoch = _epoch, ChatOn = ChatOn, AllowReplies = AllowReplies, AllowNaming = AllowNaming, PeersOn = PeersOn, Host = Sender };

    void Broadcast()
    {
        foreach (var c in _conns) { c.Wire.Send(State()); Flush(c); }
    }

    // Push whatever this PC does not have yet. History goes out in small packets.
    void Flush(Conn c)
    {
        if (ChatOn)
            foreach (var part in After(Group, c.SentC).Chunk(Protocol.Batch))
            { c.Wire.Send(new Msg { Kind = "push", Chat = part.ToList() }); c.SentC = part[^1].Seq; }
        if (c.Pc!.Active != c.Session) return;   // another Windows user is using this PC now
        foreach (var part in After(c.Pc.Dm, c.SentD).Chunk(Protocol.Batch))
        { c.Wire.Send(new Msg { Kind = "push", Dm = part.ToList() }); c.SentD = part[^1].Seq; }
    }

    static List<ChatLine> After(List<ChatLine> all, long seq)
    {
        int i = all.Count;
        while (i > 0 && all[i - 1].Seq > seq) i--;
        return all.GetRange(i, all.Count - i);
    }

    ChatLine Line(List<ChatLine> to, string from, string text, string owner, bool loud = false)
    {
        var l = new ChatLine { Seq = ++_seq, From = from, Text = Clip(text, Protocol.MaxText), Owner = owner, Loud = loud };
        to.Add(l);
        if (to.Count > Protocol.History) to.RemoveAt(0);
        return l;
    }

    void AddGroup(string from, string text, string owner)
    {
        var l = Line(Group, from, text, owner);
        foreach (var c in _conns) Flush(c);
        GroupIn?.Invoke(l);
    }

    void AddDm(Pc pc, string from, string text, string owner, bool loud = false)
    {
        var l = Line(pc.Dm, from, text, owner, loud);
        foreach (var c in _conns) if (c.Pc == pc) Flush(c);
        DmIn?.Invoke(pc.Name, l);
    }

    static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    // ---------------- admin actions (inside post / UI thread) ----------------
    public void AdminGroupSend(string text) => AddGroup(Sender, text, "");
    public void AdminDmSend(string machine, string text, bool loud = false) { if (Pcs.TryGetValue(machine, out var pc)) AddDm(pc, Sender, text, "", loud); }
    public void NotifyAll(string text) { foreach (var pc in Pcs.Values) Notify(pc, text); }
    public void NotifyOne(string machine, string text) { if (Pcs.TryGetValue(machine, out var pc)) Notify(pc, text); }

    // Stays queued until the PC confirms it was shown.
    void Notify(Pc pc, string text)
    {
        var n = new NotifyItem { Seq = ++_seq, From = Sender, Text = Clip(text, Protocol.MaxText) };
        pc.NotifyQ.Add(n);
        if (pc.NotifyQ.Count > 50) pc.NotifyQ.RemoveAt(0);
        foreach (var c in _conns)
            if (c.Pc == pc) c.Wire.Send(new Msg { Kind = "push", Notify = new List<NotifyItem> { n } });
    }

    void Log(string m)
    {
        lock (_rejects)
            try { File.AppendAllText(_logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {m}{Environment.NewLine}"); } catch { }
        _post(() => Logged?.Invoke(m));
    }
}
