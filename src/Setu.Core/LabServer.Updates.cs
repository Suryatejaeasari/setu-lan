using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Setu.Core;

// The agent installer that this console can send out. The file stays open, so nobody can
// change it between the check and the sending.
public sealed class UpdatePackage
{
    readonly SafeFileHandle _file;
    public Version Version { get; }
    public long Size { get; }
    public string Sha { get; }

    UpdatePackage(SafeFileHandle f, Version v, string sha) { _file = f; Version = v; Size = RandomAccess.GetLength(f); Sha = sha; }

    // Reads the whole file: call it on a background thread.
    public static UpdatePackage Open(string path, string version)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        string sha = Convert.ToHexString(SHA256.HashData(s));
        return new UpdatePackage(File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read), Protocol.Ver(version), sha);
    }

    internal byte[] Part(long at)
    {
        var b = new byte[(int)Math.Clamp(Size - at, 0, Protocol.PartBytes)];
        int n = 0;
        while (n < b.Length)
        {
            int r = RandomAccess.Read(_file, b.AsSpan(n), at + n);
            if (r == 0) throw new IOException("the installer file is shorter than before");
            n += r;
        }
        return b;
    }
}

// Sends the new agent installer to the PCs you chose, a few at a time.
// The installer is not secret and each PC checks that it talks to its own console, so the
// update service does not need approval. What it says about itself is only shown.
public sealed partial class LabServer
{
    sealed class Updater
    {
        public required Wire Wire;
        public required string Name, Ip;
        public required Version Ver;
        public required CancellationTokenSource Cts;
        public string? Offered;               // the order it was last given
        public bool Active;                   // uses one of the sending places
        public volatile UpdatePackage? Pkg;   // may be fetched on this connection
        public long LastGet, Got;
    }

    sealed class Orders { public string Version { get; set; } = ""; public Dictionary<string, string> Pcs { get; set; } = new(); }

    public const int UpdatesAtOnce = 4;       // the rest of the lab still needs the network
    public int StallMs = 60_000;
    readonly List<Updater> _updaters = new();
    readonly Dictionary<string, string> _orders = new(StringComparer.OrdinalIgnoreCase);   // PC -> order id
    string? _ordersPath;
    public UpdatePackage? Package { get; private set; }

    // Orders are kept, so a PC that is off now is updated when it is next on.
    public void SetPackage(UpdatePackage p, string ordersPath)
    {
        Package = p; _ordersPath = ordersPath;
        try
        {
            if (File.Exists(ordersPath) && JsonSerializer.Deserialize<Orders>(File.ReadAllText(ordersPath)) is { } o && o.Version == p.Version.ToString())
                foreach (var (pc, id) in o.Pcs) if (Pcs.ContainsKey(pc)) _orders[pc] = id;
        }
        catch (Exception ex) { Log("could not read the update list: " + ex.Message); }
        foreach (var pc in Pcs.Values) CheckDone(pc);
        Pump(); Changed?.Invoke();
    }

    void SaveOrders()
    {
        if (_ordersPath == null || Package == null) return;
        try
        {
            File.WriteAllText(_ordersPath + ".tmp", JsonSerializer.Serialize(new Orders { Version = Package.Version.ToString(), Pcs = new(_orders) }));
            File.Move(_ordersPath + ".tmp", _ordersPath, true);
        }
        catch (Exception ex) { Log("could not save the update list: " + ex.Message); }
    }

    public bool IsCurrent(Pc pc) => Package != null && Protocol.Ver(pc.Ver) >= Package.Version;
    public bool IsOrdered(Pc pc) => _orders.ContainsKey(pc.Name);
    // Older than 1.6: has no update service, so somebody has to go there once.
    public bool NeedsVisit(Pc pc) => IsLinked(pc) && pc.Ver == null;

    public void OrderUpdate(params string[] machines)
    {
        if (Package == null) return;
        foreach (var name in machines)
        {
            if (!Pcs.TryGetValue(name, out var pc) || IsCurrent(pc) || pc.Update == "installing" && IsOrdered(pc) && (DateTime.UtcNow - pc.UpdateAt).TotalMinutes < 10) continue;
            _orders[pc.Name] = Guid.NewGuid().ToString("N");
            pc.Update = "";
        }
        SaveOrders(); Pump(); Changed?.Invoke();
    }

    // Stops one that has not started installing.
    public void CancelUpdate(string machine)
    {
        if (!_orders.Remove(machine)) return;
        SaveOrders();
        foreach (var u in _updaters.Where(u => u.Active && Same(u.Name, machine))) Close(u);
        Changed?.Invoke();
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    static void Close(Updater u) { try { u.Cts.Cancel(); } catch (ObjectDisposedException) { } }

    void CheckDone(Pc pc)
    {
        if (!IsCurrent(pc)) return;
        pc.Update = "";
        if (_orders.Remove(pc.Name)) { SaveOrders(); Log($"{pc.Name} now has Setu {pc.Ver}"); }
    }

    // Plain words for the updates window.
    public string UpdateText(Pc pc)
    {
        if (Package == null) return "";
        if (IsCurrent(pc)) return "Up to date";
        if (NeedsVisit(pc)) return "Needs one visit. Use Add PC, then Set up a new PC";
        var u = _updaters.FirstOrDefault(u => Same(u.Name, pc.Name) && Fits(pc, u));
        if (IsOrdered(pc))
        {
            if (pc.Update == "installing")
                return (DateTime.UtcNow - pc.UpdateAt).TotalMinutes < 10 ? "Installing" : "No answer since the install started. Check that PC";
            if (u == null) return IsLinked(pc) ? "Its update service is not running. Restart that PC" : "Starts when the PC is on";
            return u.Active ? $"Downloading {100 * Math.Min(u.Got, Package.Size) / Package.Size}%" : "In the queue";
        }
        if (pc.Update != "") return "Failed: " + pc.Update;
        return IsLinked(pc) || u != null ? "Update available" : "Offline";
    }

    // While a PC's agent is connected, only the same address may speak for that PC.
    bool Fits(Pc pc, Updater u) => pc.Ip == u.Ip || !IsLinked(pc);

    // ---------------- one update service (background) ----------------
    async Task ServeUpdaterAsync(Wire wire, Msg hello, string name, string ip, CancellationTokenSource cts)
    {
        var u = new Updater { Wire = wire, Name = name, Ip = ip, Ver = Protocol.Ver(hello.Ver), Cts = cts };
        _post(() => UpdaterArrived(u, hello));
        long budget = 0;
        try
        {
            while (await wire.Reader.ReadAsync(Protocol.DeadAfterMs, cts.Token).ConfigureAwait(false) is { } line)
            {
                var m = Protocol.Unpack(line);
                if (m == null) return;
                if (m.Kind == "stat") { wire.Send(new Msg { Kind = "pong" }); _post(Pump); }
                else if (m.Kind == "upd") _post(() => UpdaterSays(u, m));
                else if (m.Kind == "get" && u.Pkg is { } p && m.At >= 0 && m.At < p.Size)
                {
                    var data = p.Part(m.At);
                    if ((budget += data.Length) > 3 * p.Size) return;   // nobody needs it this often
                    u.LastGet = Environment.TickCount64; u.Got = m.At + data.Length;
                    wire.Send(new Msg { Kind = "part", At = m.At, Data = data });
                }
            }
        }
        finally { _post(() => { _updaters.Remove(u); Pump(); Changed?.Invoke(); }); }
    }

    // ---------------- state (inside post) ----------------
    void UpdaterArrived(Updater u, Msg hello)
    {
        if (!Pcs.TryGetValue(u.Name, out var pc) || _updaters.Count >= 200) { Close(u); return; }
        _updaters.Add(u);
        if (!IsLinked(pc)) { pc.Ver = u.Ver.ToString(); CheckDone(pc); }
        if (hello.What == "failed") UpdaterSays(u, hello);
        Pump(); Changed?.Invoke();
    }

    void UpdaterSays(Updater u, Msg m)
    {
        if (!_updaters.Contains(u) || !Pcs.TryGetValue(u.Name, out var pc)) return;
        if (Fits(pc, u) && _orders.TryGetValue(pc.Name, out var id) && id == m.Id)
        {
            pc.UpdateAt = DateTime.UtcNow;
            if (m.What == "installing") pc.Update = "installing";
            else
            {
                pc.Update = Clip(m.Text ?? "unknown reason", 200);
                _orders.Remove(pc.Name); SaveOrders();
                Log($"{pc.Name}: the update failed: {pc.Update}");
            }
        }
        u.Active = false; u.Pkg = null;
        u.Wire.Send(new Msg { Kind = "ack", Id = m.Id });
        Pump(); Changed?.Invoke();
    }

    void Pump()
    {
        if (Package == null) return;
        int busy = 0;
        foreach (var u in _updaters.Where(u => u.Active))
            if (Environment.TickCount64 - u.LastGet > StallMs) { u.Active = false; Close(u); } else busy++;
        foreach (var u in _updaters)
        {
            if (busy >= UpdatesAtOnce) return;
            if (u.Active || u.Ver >= Package.Version || !Pcs.TryGetValue(u.Name, out var pc) || !Fits(pc, u)) continue;
            if (!_orders.TryGetValue(pc.Name, out var id) || u.Offered == id) continue;
            u.Offered = id; u.Active = true; u.Got = 0; u.LastGet = Environment.TickCount64; u.Pkg = Package;
            pc.Update = "";
            busy++;
            u.Wire.Send(new Msg { Kind = "offer", Id = id, Ver = Package.Version.ToString(), Size = Package.Size, Sha = Package.Sha });
        }
    }
}
