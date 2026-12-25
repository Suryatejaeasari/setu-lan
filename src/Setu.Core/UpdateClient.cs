using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Setu.Core;

// Runs inside the update service on each lab PC. It takes installers only from the console
// whose identity came with the installer, which students cannot change. Without one it does nothing:
// a program that installs software must never trust the first console it meets.
public sealed class UpdateClient
{
    sealed class Order { public string Id { get; set; } = ""; public string Version { get; set; } = ""; public string? Failed { get; set; } }

    readonly SetuConfig _cfg;
    readonly string _name, _dir, _statePath;
    readonly Version _mine;
    readonly Func<string, CancellationToken, Task<string?>> _install;
    readonly Action<string> _log;
    Order? _last;
    string? _lastProblem;

    // True when this start follows an install, whether it worked or not.
    public bool AfterInstall { get; }

    // dir must be writable only by administrators.
    // install returns null, or the reason it failed. On success the service is usually replaced before it returns.
    public UpdateClient(SetuConfig cfg, string name, string version, string dir, Func<string, CancellationToken, Task<string?>> install, Action<string> log)
    {
        _cfg = cfg; _name = name; _mine = Protocol.Ver(version); _dir = dir; _install = install; _log = log;
        Directory.CreateDirectory(dir);
        _statePath = Path.Combine(dir, "last-update.json");
        try { if (File.Exists(_statePath)) _last = JsonSerializer.Deserialize<Order>(File.ReadAllText(_statePath)); } catch (JsonException) { }
        if (_last is { Failed: null })
        {
            AfterInstall = true;
            if (_mine >= Protocol.Ver(_last.Version)) { _log($"updated to {_mine}"); _last = null; File.Delete(_statePath); }
            else Failed("Windows undid the install");
        }
        foreach (var f in Directory.GetFiles(dir, "*.msi")) try { File.Delete(f); } catch { }
    }

    void Save() => File.WriteAllText(_statePath, JsonSerializer.Serialize(_last));
    void Failed(string why) { _last!.Failed = why; Save(); _log("update failed: " + why); }

    public async Task RunAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_cfg.ConsolePin)) { _log("no console identity on this PC, updates are off"); return; }
        string? good = null;
        int wait = 1000;
        while (!ct.IsCancellationRequested)
        {
            bool worked = false;
            var places = new List<string?> { good, _cfg.Console };
            for (int i = 0; i < places.Count && !worked && !ct.IsCancellationRequested; i++)
            {
                if (!string.IsNullOrWhiteSpace(places[i]) && places.IndexOf(places[i]) == i)
                    try { worked = await SessionAsync(places[i]!, ct).ConfigureAwait(false); if (worked) good = places[i]; }
                    catch (Exception ex) when (!ct.IsCancellationRequested) { Problem($"{places[i]}: {ex.Message}"); }
                    catch (OperationCanceledException) { }
                if (i == 1 && !worked)
                    try { places.AddRange(await Discovery.FindAsync(_cfg.Port, ct).ConfigureAwait(false)); }
                    catch (Exception ex) { Problem("discovery: " + ex.Message); }
            }
            wait = worked ? 1000 : Math.Min(wait * 2, 30000);
            try { await Task.Delay(wait + Random.Shared.Next(1000), ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    // One connection. True if it was the right console.
    async Task<bool> SessionAsync(string ip, CancellationToken stop)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var cli = new TcpClient { NoDelay = true };
        using var tls = new SslStreamHolder();
        using (var c = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
        {
            c.CancelAfter(5000);
            await cli.ConnectAsync(ip, _cfg.Port, c.Token).ConfigureAwait(false);
            tls.S = new SslStream(cli.GetStream(), false, (_, cert, _, _) => cert != null &&
                Identity.Pin(cert as X509Certificate2 ?? new X509Certificate2(cert)).Equals(_cfg.ConsolePin!.Trim(), StringComparison.OrdinalIgnoreCase));
            await tls.S.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "setu" }, c.Token).ConfigureAwait(false);
        }
        var wire = new Wire(tls.S);
        wire.Reader.Limit = Protocol.MaxLine;
        var first = await wire.Reader.ReadAsync(5000, cts.Token).ConfigureAwait(false);
        if (first == null || Protocol.Unpack(first)?.Kind != "challenge") return false;
        await wire.WriteNowAsync(new Msg
        {
            Kind = "updater", Name = _name, Ver = _mine.ToString(),
            Id = _last?.Id, What = _last?.Failed != null ? "failed" : null, Text = _last?.Failed
        }, cts.Token).ConfigureAwait(false);

        string? file = null;
        var writer = AgentLink.Watch(wire.WriteLoopAsync(cts.Token), cts);
        var beat = AgentLink.Watch(BeatAsync(wire, cts.Token), cts);
        try
        {
            while (file == null && await NextAsync(wire, cts.Token).ConfigureAwait(false) is { } m)
            {
                _lastProblem = null;
                if (m.Kind != "offer" || m.Id == null) continue;
                if (m.Id == _last?.Id) { Say(wire, "failed", _last.Failed ?? "it was tried already"); continue; }
                _last = new Order { Id = m.Id, Version = m.Ver ?? "" };
                string? why;
                (file, why) = await FetchAsync(wire, m, cts.Token).ConfigureAwait(false);
                if (why != null) { Failed(why); Say(wire, "failed", why); continue; }
                Say(wire, "installing", null);
                while (await NextAsync(wire, cts.Token).ConfigureAwait(false) is { } a && a.Kind != "ack") { }
            }
        }
        catch (OperationCanceledException) { if (_last is { Failed: null } && file == null) _last = null; }   // a lost connection is not a failed update
        catch (IOException) { if (_last is { Failed: null } && file == null) _last = null; }
        finally
        {
            cts.Cancel();
            await Task.WhenAll(writer, beat).ConfigureAwait(false);
        }
        if (file != null && !stop.IsCancellationRequested) await InstallAsync(file, stop).ConfigureAwait(false);
        return true;
    }

    sealed class SslStreamHolder : IDisposable { public SslStream S = null!; public void Dispose() => S?.Dispose(); }

    async Task InstallAsync(string file, CancellationToken stop)
    {
        _log($"installing {_last!.Version}");
        Save();   // read by the next start of this service
        var why = await _install(file, stop).ConfigureAwait(false);
        if (stop.IsCancellationRequested) return;   // being replaced right now
        Failed(why ?? "Windows reported success, but this service was not replaced");
        try { File.Delete(file); } catch { }
    }

    void Say(Wire w, string what, string? text) => w.Send(new Msg { Kind = "upd", Id = _last!.Id, What = what, Text = text });

    static async Task<Msg?> NextAsync(Wire w, CancellationToken ct)
    {
        var line = await w.Reader.ReadAsync(Protocol.DeadAfterMs, ct).ConfigureAwait(false);
        return line == null ? null : Protocol.Unpack(line) ?? throw new IOException("bad packet");
    }

    // The downloaded file, or why it was refused.
    async Task<(string?, string?)> FetchAsync(Wire wire, Msg offer, CancellationToken ct)
    {
        if (Protocol.Ver(offer.Ver) <= _mine) return (null, "that version is not newer than " + _mine);
        if (offer.Size is <= 0 or > Protocol.MaxPackage) return (null, "the installer has an impossible size");
        string path = Path.Combine(_dir, $"Setu-Agent-{Protocol.Ver(offer.Ver)}.msi");
        bool ok = false;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                for (long at = 0; at < offer.Size;)
                {
                    wire.Send(new Msg { Kind = "get", At = at });
                    Msg? m;
                    do m = await NextAsync(wire, ct).ConfigureAwait(false); while (m is { Kind: not "part" });
                    if (m == null) throw new IOException("the console closed the connection");
                    if (m.At != at || m.Data is not { Length: > 0 } d || at + d.Length > offer.Size) return (null, "the download was damaged");
                    hash.AppendData(d);
                    await f.WriteAsync(d, ct).ConfigureAwait(false);
                    at += d.Length;
                }
            ok = Convert.ToHexString(hash.GetHashAndReset()).Equals(offer.Sha, StringComparison.OrdinalIgnoreCase);
            return ok ? (path, null) : (null, "the installer does not match its fingerprint");
        }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070070)) { return (null, "the disk is full"); }
        finally { if (!ok) try { File.Delete(path); } catch { } }
    }

    static async Task BeatAsync(Wire wire, CancellationToken ct)
    {
        while (true) { await Task.Delay(Protocol.HeartbeatMs, ct).ConfigureAwait(false); wire.Send(new Msg { Kind = "stat" }); }
    }

    void Problem(string m) { if (m != _lastProblem) _log(_lastProblem = m); }
}
