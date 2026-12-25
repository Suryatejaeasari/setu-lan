using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Setu.Core;

// One message between Setu and its VS Code extension on the same PC.
//   VS Code -> Setu : hi, view, send, ask, accept, decline, end, remove, report, block, unblock, busy, code
//   Setu -> VS Code : state, log, line, code, refused, taken
public sealed class EdMsg
{
    public string T { get; set; } = "";
    public string? Key { get; set; }      // which chat: "#class", "#host" or a computer name
    public string? Text { get; set; }
    public string? Data { get; set; }     // code sharing, passed on unread
    public string? Ver { get; set; }      // version of the extension that belongs to this Setu
    public bool On { get; set; }          // view: VS Code is in front. state: connected
    public bool Busy { get; set; }
    public bool Peers { get; set; }       // student chat is allowed
    public string? Me { get; set; }
    public List<EdChat>? Chats { get; set; }
    public List<EdChat>? People { get; set; }   // online, no chat yet
    public List<EdLine>? Lines { get; set; }
}

public sealed class EdChat
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sub { get; set; } = "";
    public string State { get; set; } = "";     // asked, wants, open, ended
    public int New { get; set; }
    public bool On { get; set; }
    public bool Busy { get; set; }
    public bool Can { get; set; }               // writing is possible
    public bool Share { get; set; }             // code can be shared here
    public bool Report { get; set; }            // there is something to report
    public bool Blocked { get; set; }
}

public sealed record EdLine(string From, string Text, bool Mine, bool Info, string At);

// The door for VS Code. A named pipe with a random name that only this Windows user can
// find (it is written in the user's own folder) and only this Windows user can open.
public sealed class EditorHub
{
    public const string ExtensionVersion = "1.7.1";
    const int MaxLine = 4 << 20;

    sealed class Client
    {
        public readonly Channel<string> Out = Channel.CreateBounded<string>(5000);
        public required CancellationTokenSource Cts;
        public string? View;
        public bool Front;
        public readonly HashSet<(string Key, string Sid)> Shares = new(), Joined = new();
        public void Send(string s) { if (!Out.Writer.TryWrite(s)) Cts.Cancel(); }   // VS Code hangs: drop it
    }

    static readonly JsonSerializerOptions J = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    readonly string _infoPath, _pipe = "setu-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    readonly Action<Action> _post;
    readonly Action<string> _log;
    readonly CancellationTokenSource _cts = new();
    readonly List<Client> _clients = new();                                  // touched only inside post
    readonly Dictionary<(string Key, string Sid), string> _invites = new();  // waiting for an answer
    string _state = "";

    // All raised inside post.
    public Action<EdMsg>? Got;                   // everything except hi, view and code
    public Action<string>? Viewed;               // that chat is on the screen now
    public Action<string, string>? SendCode;     // chat, data
    public required Func<string, List<EdLine>> Log;

    public EditorHub(string infoPath, Action<Action> post, Action<string> log) { _infoPath = infoPath; _post = post; _log = log; }

    public bool Front => _clients.Any(c => c.Front);
    public bool IsLookingAt(string key) => _clients.Any(c => c.Front && c.View == key);

    public void Start()
    {
        File.WriteAllText(_infoPath, JsonSerializer.Serialize(new { pipe = _pipe }));
        _ = Task.Run(AcceptAsync);
    }
    public void Stop() { _cts.Cancel(); try { File.Delete(_infoPath); } catch { } }

    // Sent only when something really changed.
    public void State(EdMsg m)
    {
        m.T = "state"; m.Ver = ExtensionVersion;
        string s = JsonSerializer.Serialize(m, J);
        if (s == _state) return;
        _state = s;
        foreach (var c in _clients) c.Send(s);
    }

    public void Line(string key, EdLine l) { foreach (var c in _clients) if (c.View == key) c.Send(Pack(new EdMsg { T = "line", Key = key, Lines = new() { l } })); }
    public void Reset(string key) { foreach (var c in _clients) if (c.View == key) c.Send(Pack(new EdMsg { T = "log", Key = key, Lines = Log(key) })); }
    public void Refused(string key, string? why) => All(new EdMsg { T = "refused", Key = key, Text = why });
    public void DropInvites(string key) { foreach (var i in _invites.Keys.Where(i => i.Key == key).ToList()) Taken(i); }

    // Code sharing from another PC. Returns the file name when it is an invitation that needs a notification.
    public string? Code(string key, string data)
    {
        var (sid, kind, name) = Peek(data);
        if (sid == null) return null;
        if (kind == "invite")
        {
            if (_invites.Count >= 20 && !_invites.ContainsKey((key, sid))) return null;
            _invites[(key, sid)] = data;
        }
        if (kind == "end") _invites.Remove((key, sid));
        All(new EdMsg { T = "code", Key = key, Data = data });
        if (kind != "invite") return null;
        if (_clients.Count == 0) SendCode?.Invoke(key, JsonSerializer.Serialize(new { s = sid, k = "noeditor" }));
        return Front ? null : name;
    }

    // Only the envelope is read here; the text itself passes through.
    static (string? Sid, string? Kind, string Name) Peek(string data)
    {
        try
        {
            using var d = JsonDocument.Parse(data);
            string? S(string n) => d.RootElement.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string name = new((S("name") ?? "a file").Where(ch => !char.IsControl(ch)).Take(80).ToArray());
            return (S("s") is { Length: > 0 and <= 40 } s ? s : null, S("k"), name);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return (null, null, ""); }
    }

    static string Pack(EdMsg m) => JsonSerializer.Serialize(m, J);
    void All(EdMsg m) { string s = Pack(m); foreach (var c in _clients) c.Send(s); }
    void Taken((string Key, string Sid) i) { if (_invites.Remove(i)) All(new EdMsg { T = "taken", Key = i.Key, Text = i.Sid }); }

    void On(Client c, EdMsg m)
    {
        if (!_clients.Contains(c)) return;
        switch (m.T)
        {
            case "view":
                bool fresh = c.View != m.Key;
                c.View = m.Key; c.Front = m.On;
                if (fresh && m.Key != null) c.Send(Pack(new EdMsg { T = "log", Key = m.Key, Lines = Log(m.Key) }));
                if (c.Front && c.View != null) Viewed?.Invoke(c.View);
                break;
            case "code":
                if (m.Key == null || m.Data == null) break;
                var (sid, kind, _) = Peek(m.Data);
                if (sid == null) break;
                var id = (m.Key, sid);
                if (kind == "invite") c.Shares.Add(id);
                if (kind == "join") c.Joined.Add(id);
                if (kind is "end") c.Shares.Remove(id);
                if (kind is "leave") c.Joined.Remove(id);
                if (kind is "join" or "decline") Taken(id);
                SendCode?.Invoke(m.Key, m.Data);
                break;
            default: Got?.Invoke(m); break;
        }
    }

    // VS Code was closed: nobody should wait for it.
    void Gone(Client c)
    {
        if (!_clients.Remove(c)) return;
        foreach (var (key, sid) in c.Shares) SendCode?.Invoke(key, JsonSerializer.Serialize(new { s = sid, k = "end", why = "VS Code was closed there." }));
        foreach (var (key, sid) in c.Joined) SendCode?.Invoke(key, JsonSerializer.Serialize(new { s = sid, k = "leave" }));
    }

    async Task AcceptAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? p = null;
            try
            {
                p = new NamedPipeServerStream(_pipe, PipeDirection.InOut, 16, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await p.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                var s = p; p = null;
                _ = Task.Run(() => ServeAsync(s));
            }
            catch (OperationCanceledException) { p?.Dispose(); }
            catch (Exception ex)
            {
                p?.Dispose();
                _log("VS Code link: " + ex.Message);
                try { await Task.Delay(5000, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
        }
    }

    async Task ServeAsync(NamedPipeServerStream p)
    {
        using var _ = p;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var c = new Client { Cts = cts };
        async Task WriteAsync()
        {
            await foreach (var s in c.Out.Reader.ReadAllAsync(cts.Token).ConfigureAwait(false))
                await p.WriteAsync(Encoding.UTF8.GetBytes(s + "\n"), cts.Token).ConfigureAwait(false);
        }
        var writer = AgentLink.Watch(WriteAsync(), cts);
        try
        {
            var r = new LineReader(p) { Limit = MaxLine };
            bool hi = false;
            while (await r.ReadAsync(hi ? -1 : 5000, cts.Token).ConfigureAwait(false) is { } line)
            {
                EdMsg? m;
                try { m = JsonSerializer.Deserialize<EdMsg>(line, J); } catch (JsonException) { break; }
                if (m == null) break;
                if (hi) { _post(() => On(c, m)); continue; }
                if (m.T != "hi") break;
                hi = true;
                _post(() =>
                {
                    _clients.Add(c);
                    if (_state != "") c.Send(_state);
                    foreach (var (i, data) in _invites) c.Send(Pack(new EdMsg { T = "code", Key = i.Key, Data = data }));
                });
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally
        {
            cts.Cancel();
            await writer.ConfigureAwait(false);
            _post(() => Gone(c));
        }
    }

    // ---------------- installing the extension ----------------
    // Returns what to tell the user.
    public static async Task<string> InstallAsync(string vsix)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string? code = new[] { Path.Combine(local, "Programs"), pf }.Select(d => Path.Combine(d, "Microsoft VS Code", "bin", "code.cmd")).FirstOrDefault(File.Exists);
        if (code == null) return "VS Code was not found on this PC.";
        if (!File.Exists(vsix)) return "The extension is missing. Install Setu again.";
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /s /c \"\"{code}\" --install-extension \"{vsix}\" --force\"") { UseShellExecute = false, CreateNoWindow = true })!;
            await p.WaitForExitAsync().ConfigureAwait(false);
            return p.ExitCode == 0 ? "Setu is now in VS Code. If VS Code is open, close and open it once." : $"VS Code could not add the extension (error {p.ExitCode}).";
        }
        catch (Exception ex) { return "VS Code could not be started: " + ex.Message; }
    }
}
