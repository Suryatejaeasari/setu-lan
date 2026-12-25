using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Setu.Core;

public enum LinkState { Searching, Waiting, Connected, WrongConsole }

// The agent's end of the connection. Finds the console, stays connected, reconnects by
// itself, and keeps unsent messages until the console confirms them.
// Events are raised on a background thread, in order.
public sealed class AgentLink
{
    readonly SetuConfig _cfg;
    readonly Func<Msg> _hello, _stat;
    readonly ECDsa _key;
    readonly string _myKey;
    readonly Action<string> _savePin;
    readonly Action<string> _log;
    readonly CancellationTokenSource _cts = new();
    readonly object _lock = new();
    readonly List<Msg> _outbox = new();
    Wire? _wire;          // set only while connected and accepted
    string? _lastIp, _epoch, _lastProblem, _pin;
    readonly string _run = Guid.NewGuid().ToString("N");
    long _cseq, _dseq, _nseq, _pseq;

    public Action<Msg>? Received;            // state, push, ack
    public Action<LinkState, string?>? Status;   // state, console ip
    public string Code { get; }              // the same code the console shows for this PC

    // savedPin: the console this PC trusted earlier. A pin from the installer always wins.
    // With neither, the first console that approves this PC becomes the trusted one.
    public AgentLink(SetuConfig cfg, ECDsa key, string? lastIp, string? savedPin, Action<string> savePin, Func<Msg> hello, Func<Msg> stat, Action<string> log)
    {
        _cfg = cfg; _key = key; _lastIp = lastIp; _savePin = savePin; _hello = hello; _stat = stat; _log = log;
        _pin = !string.IsNullOrWhiteSpace(cfg.ConsolePin) ? cfg.ConsolePin.Trim() : savedPin;
        byte[] pub = key.ExportSubjectPublicKeyInfo();
        _myKey = Convert.ToBase64String(pub);
        Code = Identity.Code(Identity.Print(pub));
    }

    public void Start() => _ = Task.Run(RunAsync);
    public void Stop() => _cts.Cancel();

    // Returns false when there is no connection right now (the message is kept and sent later).
    public bool SendChat(string text) => Queue(new Msg { Kind = "chat", Id = NewId(), ChatText = text });
    public bool SendDm(string text) => Queue(new Msg { Kind = "dm", Id = NewId(), DmText = text });
    public bool SendPeer(string to, string what, string? text = null) => Queue(new Msg { Kind = "peer", Id = NewId(), To = to, What = what, Text = text });
    public bool SendReport(string to, List<ChatLine> lines) => Queue(new Msg { Kind = "report", Id = NewId(), To = to, Lines = lines });
    public void SendBusy(bool busy) { lock (_lock) _wire?.Send(new Msg { Kind = "busy", Busy = busy }); }
    // Not kept when offline: the two VS Code windows compare notes and repeat what is missing.
    public bool SendCode(string to, string data)
    {
        if (!Protocol.CodeFits(data)) return false;
        lock (_lock) { _wire?.Send(new Msg { Kind = "code", To = to, Text = data }); return _wire != null; }
    }
    public void SendNick(string nick) { lock (_lock) _wire?.Send(new Msg { Kind = "nick", Nick = nick }); }

    static string NewId() => Guid.NewGuid().ToString("N");

    bool Queue(Msg m)
    {
        lock (_lock)
        {
            _outbox.Add(m);
            _wire?.Send(m);
            return _wire != null;
        }
    }

    async Task RunAsync()
    {
        int wait = 1000;
        while (!_cts.IsCancellationRequested)
        {
            bool worked = false;
            var tried = new HashSet<string>();
            var places = new Queue<string?>(new[] { _lastIp, _cfg.Console });
            bool asked = false;
            while (true)
            {
                if (places.Count == 0)
                {
                    // Known addresses failed: ask the network. Only when we can check the
                    // answer; without a pin, a stranger could become the trusted console.
                    if (asked || _pin == null) break;
                    asked = true;
                    try { foreach (var f in await Discovery.FindAsync(_cfg.Port, _cts.Token).ConfigureAwait(false)) places.Enqueue(f); }
                    catch (Exception ex) { Problem("discovery: " + ex.Message); }
                    continue;
                }
                var ip = places.Dequeue();
                if (string.IsNullOrWhiteSpace(ip) || !tried.Add(ip)) continue;
                try { worked = await SessionAsync(ip).ConfigureAwait(false); }
                catch (Exception ex) { Problem($"{ip}: {ex.Message}"); }
                if (worked || _cts.IsCancellationRequested) break;
            }
            wait = worked ? 500 : Math.Min(wait * 2, 10000);
            // random part: the PCs of a lab must not all reconnect in the same instant
            try { await Task.Delay(wait + Random.Shared.Next(500), _cts.Token).ConfigureAwait(false); } catch { }
        }
    }

    // Runs one connection until it ends. True if the console had accepted us.
    async Task<bool> SessionAsync(string ip)
    {
        using var cli = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        using (var c = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
        {
            c.CancelAfter(2000);
            await cli.ConnectAsync(ip, _cfg.Port, c.Token).ConfigureAwait(false);
        }
        cli.NoDelay = true;   // send small messages at once
        string? seen = null;
        using var tls = new SslStream(cli.GetStream(), false, (_, cert, _, _) =>
        {
            if (cert == null) return false;
            seen = Identity.Pin(cert as X509Certificate2 ?? new X509Certificate2(cert));
            return _pin == null || seen.Equals(_pin, StringComparison.OrdinalIgnoreCase);
        });
        using (var c = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
        {
            c.CancelAfter(5000);
            try { await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "setu" }, c.Token).ConfigureAwait(false); }
            catch (AuthenticationException) when (seen != null && _pin != null && !seen.Equals(_pin, StringComparison.OrdinalIgnoreCase))
            {
                Problem($"{ip} is NOT the trusted console (its ID is {Identity.Code(seen)}, expected {Identity.Code(_pin.PadRight(16))}). Refused.");
                Status?.Invoke(LinkState.WrongConsole, ip);
                return false;
            }
        }
        var wire = new Wire(tls);
        wire.Reader.Limit = Protocol.MaxLine;

        var first = await wire.Reader.ReadAsync(5000, cts.Token).ConfigureAwait(false);
        var ask = first == null ? null : Protocol.Unpack(first);
        if (ask?.Kind != "challenge" || ask.Id == null) { Problem($"{ip}: unexpected answer"); return false; }

        var hello = _hello();
        hello.Key = _myKey;
        hello.Sig = Convert.ToBase64String(_key.SignData(Identity.Challenge(ask.Id, seen!, hello.Name ?? ""), HashAlgorithmName.SHA256));
        hello.Kind = "hello"; hello.Epoch = _epoch;
        hello.CSeq = _cseq; hello.DSeq = _dseq; hello.NSeq = _nseq;
        hello.PSeq = _pseq; hello.Run = _run;
        await wire.WriteNowAsync(hello, cts.Token).ConfigureAwait(false);

        bool accepted = false;
        var writer = Watch(wire.WriteLoopAsync(cts.Token), cts);
        var beat = Watch(BeatAsync(wire, cts.Token), cts);
        try
        {
            while (true)
            {
                var line = await wire.Reader.ReadAsync(Protocol.DeadAfterMs, cts.Token).ConfigureAwait(false);
                if (line == null) { if (!accepted) Problem($"{ip}: the console closed the connection"); break; }
                var m = Protocol.Unpack(line);
                if (m == null) { Problem($"{ip}: bad packet"); break; }

                if (!accepted)
                {
                    if (m.Kind == "wait") { Problem($"{ip}: waiting for approval, this PC's ID is {Code}"); Status?.Invoke(LinkState.Waiting, ip); continue; }
                    if (m.Kind == "pong") continue;
                    if (m.Kind != "state") break;
                    accepted = true; _lastIp = ip; _lastProblem = null;
                    if (_pin == null) { _pin = seen!; _savePin(seen!); }
                    if (m.Epoch != _epoch) { _epoch = m.Epoch; _cseq = _dseq = _nseq = _pseq = 0; }  // console restarted
                    lock (_lock) { _wire = wire; foreach (var o in _outbox) wire.Send(o); }
                    Status?.Invoke(LinkState.Connected, ip);
                }
                Handle(m, wire);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally
        {
            lock (_lock) _wire = null;
            cts.Cancel();
            await Task.WhenAll(writer, beat).ConfigureAwait(false);
            Status?.Invoke(LinkState.Searching, null);
        }
        return accepted;
    }

    void Handle(Msg m, Wire wire)
    {
        switch (m.Kind)
        {
            case "ack":
                lock (_lock) _outbox.RemoveAll(o => o.Id == m.Id);
                break;
            case "push":   // drop anything we already have
                m.Chat = m.Chat?.Where(x => x.Seq > _cseq).ToList();
                m.Dm = m.Dm?.Where(x => x.Seq > _dseq).ToList();
                m.Notify = m.Notify?.Where(x => x.Seq > _nseq).ToList();
                if (m.Chat?.Count > 0) _cseq = m.Chat.Max(x => x.Seq);
                if (m.Dm?.Count > 0) _dseq = m.Dm.Max(x => x.Seq);
                m.Events = m.Events?.Where(x => x.Seq > _pseq).ToList();
                if (m.Notify?.Count > 0) _nseq = m.Notify.Max(x => x.Seq);
                if (m.Events?.Count > 0) _pseq = m.Events.Max(x => x.Seq);
                if (m.Notify?.Count > 0 || m.Events?.Count > 0 || m.Dm?.Count > 0)
                    wire.Send(new Msg { Kind = "seen", NSeq = _nseq, PSeq = _pseq, DSeq = _dseq });
                break;
            case "state": case "room": case "nick": case "bye": case "code": break;
            default: return;
        }
        Received?.Invoke(m);
    }

    async Task BeatAsync(Wire wire, CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(Protocol.HeartbeatMs, ct).ConfigureAwait(false);
            var s = _stat(); s.Kind = "stat";
            wire.Send(s);
        }
    }

    // When a helper task ends for any reason, the whole connection ends.
    internal static async Task Watch(Task t, CancellationTokenSource cts)
    {
        try { await t.ConfigureAwait(false); } catch { }
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    void Problem(string m)
    {
        if (m == _lastProblem) return;   // do not fill the log while the console is off
        _lastProblem = m;
        _log(m);
    }
}
