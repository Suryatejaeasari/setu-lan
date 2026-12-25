using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Setu.Core;
using Setu.Ui;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Setu.Agent;

static class Program
{
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    // "--hidden" (used at logon) starts in the tray. Started any other way, the Setu window opens.
    [STAThread]
    static void Main(string[] args)
    {
        bool hidden = args.Contains("--hidden");
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SetuAgentShow");
        using var mtx = new Mutex(true, @"Local\SetuAgent", out bool created);
        if (!created)   // already running for this user: ask it to open its window
        {
            if (!hidden) { AllowSetForegroundWindow(-1); show.Set(); }
            return;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash.Dump("agent", e.ExceptionObject as Exception, true);
        app.DispatcherUnhandledException += (_, e) => { Crash.Dump("agent", e.Exception, true); e.Handled = true; };
        var agent = new AgentApp();
        app.Startup += (_, __) => { try { agent.Start(); if (!hidden) agent.ShowWindow(); } catch (Exception ex) { Crash.Dump("agent", ex, true); } };
        app.Exit += (_, __) => agent.Stop();
        ThreadPool.RegisterWaitForSingleObject(show, (_, __) => app.Dispatcher.InvokeAsync(agent.ShowWindow), null, -1, false);
        app.Run();
    }
}

// One chat on this PC. Lives only in memory.
sealed class Convo
{
    public const string Class = "#class", Host = "#host";
    public required string Key;          // Class, Host, or a computer name
    public string State = "";            // students: asked (by me), wants (them), open, ended
    public int New;
    public string Last = "";
    public readonly ChatView View = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    public readonly List<ChatLine> Log = new();   // for a report
    public ToastWindow? Toast;
    public void Clear() { View.Clear(); Log.Clear(); New = 0; Last = ""; Toast?.Dismiss(); Toast = null; }
}

sealed partial class AgentApp
{
    SetuConfig _cfg = new();
    readonly string _root = AppContext.BaseDirectory;
    string _dataDir = "", _ipCache = "", _nickPath = "", _logPath = "";
    string? _consoleIp, _epoch;
    string _nick = "";
    WinForms.NotifyIcon? _tray;
    WinForms.ToolStripMenuItem? _busyItem;
    MainWindow? _win;
    readonly List<ToastWindow> _toasts = new();
    AgentLink _link = null!;
    long _cpuIdlePrev, _cpuBusyPrev;

    // what the window shows
    public readonly string MyName = Environment.MachineName;
    public LinkState State;
    public string? Ip;
    public string Code => _link.Code;
    public string HostName = "Console";
    public bool ChatOn, AllowReplies, AllowNaming, PeersOn, Busy;
    public List<Seat> Room = new();
    public readonly Dictionary<string, Convo> Convos = new();
    public readonly HashSet<string> Blocked = new();

    Application App => Application.Current;

    public void Start()
    {
        _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Setu");
        Directory.CreateDirectory(_dataDir);
        _ipCache = Path.Combine(_dataDir, "console.ip");
        _nickPath = Path.Combine(_dataDir, "nick.txt");
        _logPath = Path.Combine(_dataDir, "agent-log.txt");

        try { _cfg = SetuConfig.LoadInstalled(Path.Combine(_root, "setu.json")); }
        catch (Exception ex) { Log("config load failed: " + ex.Message); }
        if (File.Exists(_ipCache)) _consoleIp = File.ReadAllText(_ipCache).Trim();
        if (File.Exists(_nickPath)) _nick = File.ReadAllText(_nickPath).Trim();

        Chat(Convo.Class); Chat(Convo.Host);

        _tray = new WinForms.NotifyIcon { Icon = LoadIcon(), Visible = true, Text = "Setu: starting" };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open Setu", null, (_, __) => App.Dispatcher.Invoke(ShowWindow));
        menu.Items.Add("Change my name", null, (_, __) => App.Dispatcher.Invoke(PromptNick));
        _busyItem = new WinForms.ToolStripMenuItem("Busy (no chat notifications)", null, (_, __) => App.Dispatcher.Invoke(ToggleBusy));
        menu.Items.Add(_busyItem);
        menu.Items.Add("Add Setu to VS Code", null, (_, __) => App.Dispatcher.Invoke(AddToVsCode));
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, __) => App.Dispatcher.Invoke(ShowWindow);

        PrimeCpu();
        string pinPath = Path.Combine(_dataDir, "console.pin");
        var key = Identity.Agent(Path.Combine(_dataDir, "agent-key.bin"),
            b => ProtectedData.Protect(b, null, DataProtectionScope.CurrentUser),
            b => ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser));
        _link = new AgentLink(_cfg, key, _consoleIp, File.Exists(pinPath) ? File.ReadAllText(pinPath).Trim() : null,
            pin => File.WriteAllText(pinPath, pin), Hello, Stat, Log);
        _link.Status = (st, ip) => App.Dispatcher.InvokeAsync(() => OnStatus(st, ip));
        _link.Received = m => App.Dispatcher.InvokeAsync(() => Apply(m));
        StartEditor();
        _link.Start();
    }

    public void Stop()
    {
        _link?.Stop();
        _ed?.Stop();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
    }

    // ---------------- connection ----------------
    // Sent every few seconds: only what changes.
    Msg Stat() => new() { Cpu = Math.Round(ReadCpu(), 0), Ram = ReadRam(), Up = Environment.TickCount64 / 1000 };

    // Sent once per connection.
    Msg Hello()
    {
        var m = Stat();
        m.Name = MyName; m.Ver = Protocol.AppVersion; m.Mac = ReadMac(); m.Os = ReadOs(); m.Busy = Busy;
        m.Nick = string.IsNullOrWhiteSpace(_nick) ? null : _nick;
        return m;
    }

    void OnStatus(LinkState st, string? ip)
    {
        State = st; Ip = ip;
        if (st == LinkState.Connected && ip != null && ip != _consoleIp)
        {
            _consoleIp = ip;
            try { File.WriteAllText(_ipCache, ip); } catch { }
        }
        TrayText();
        Redraw();
    }

    void TrayText()
    {
        if (_tray != null) _tray.Text = "Setu: " + State switch
        {
            LinkState.Connected => "connected",
            LinkState.Waiting => "waiting for approval",
            LinkState.WrongConsole => "refused an unknown console",
            _ => "connecting"
        } + (Busy ? ", busy" : "");
    }

    // ---------------- messages ----------------
    void Apply(Msg m)
    {
        switch (m.Kind)
        {
            case "state": ApplyState(m); break;
            case "room": Room = m.Room ?? new(); break;
            case "push": ApplyPush(m); break;
            case "bye": ForgetChats(); break;
            case "ack": ApplyAck(m); break;
            case "code": CodeFrom(m.To ?? "", m.Text ?? ""); return;
            case "nick":
                if (m.Ok)
                {
                    _nick = m.Nick ?? "";
                    try { File.WriteAllText(_nickPath, _nick); } catch { }
                }
                else WinForms.MessageBox.Show(m.Text ?? "That name cannot be used.", "Setu");
                break;
        }
        Redraw();
    }

    void ApplyState(Msg m)
    {
        if (_epoch != null && _epoch != m.Epoch) ForgetChats();   // the console was restarted
        _epoch = m.Epoch;
        bool wasOn = ChatOn;
        ChatOn = m.ChatOn; AllowReplies = m.AllowReplies; AllowNaming = m.AllowNaming;
        PeersOn = m.PeersOn; HostName = m.Host ?? HostName;
        if (!ChatOn) Chat(Convo.Class).Clear();
        if (ChatOn && !wasOn) Open(Convo.Class);   // the class chat was switched on
    }

    void ForgetChats()
    {
        foreach (var c in Convos.Values.ToList()) { c.Clear(); if (!c.Key.StartsWith('#')) Convos.Remove(c.Key); }
        ChatOn = false;
    }

    void ApplyPush(Msg m)
    {
        foreach (var n in m.Notify ?? new()) ShowToast("Message from " + n.From, n.Text);
        // A closed or minimized window stays that way: the student gets a notification only.
        if (m.Chat?.Count > 0) Lines(Chat(Convo.Class), m.Chat, "Class chat - ");
        if (m.Dm?.Count > 0) Lines(Chat(Convo.Host), m.Dm, "");
        foreach (var e in m.Events ?? new()) PeerEvent(e);
    }

    void Lines(Convo c, List<ChatLine> lines, string where)
    {
        foreach (var l in lines)
        {
            bool mine = l.Owner == MyName;
            c.View.Bubble(l.From, l.Text, string.IsNullOrEmpty(l.Owner) ? Theme.NameAdmin : Theme.NameOther, mine, DateTime.Now);
            c.Last = l.Text;
        }
        var others = lines.Where(l => l.Owner != MyName).ToList();
        if (others.Count > 0) Tell(c, others.Count, where + others[^1].From, others[^1].Text, others.Any(l => l.Loud));
    }

    void PeerEvent(PeerEvent e)
    {
        string who = Show(e.From);
        var c = Chat(e.From);
        switch (e.What)
        {
            case "ask":
                c.State = "wants";
                c.Toast?.Dismiss();
                if (Busy) break;   // sent just before Busy was chosen: it waits in the list
                c.Toast = ShowToast($"{who} wants to chat with you", "You can end the chat at any time.", null, null, 30,
                    ("Accept", Theme.Green, () => Accept(e.From)), ("Decline", Theme.Line, () => Decline(e.From)), ("Block", Theme.Line, () => Block(e.From)));
                break;
            case "accept":
                if (c.State == "open") break;
                c.State = "open";
                c.View.Info($"{who} accepted. This chat is deleted when either PC restarts or signs out.");
                Tell(c, 0, $"{who} accepted", "You can chat now.");
                break;
            case "decline":
                c.State = "ended";
                c.View.Info($"{who} is not free to chat now.");
                break;
            case "end":
                if (c.State == "wants") { Remove(e.From); break; }
                if (c.State == "open") c.View.Info("This chat has ended.");
                c.State = "ended";
                _ed?.DropInvites(e.From);
                break;
            case "text":
                c.State = "open";
                Keep(c, e.From, who, e.Text ?? "");
                Tell(c, 1, who, e.Text ?? "");
                break;
        }
    }

    void Keep(Convo c, string owner, string from, string text)
    {
        c.View.Bubble(from, text, Theme.NameOther, owner == MyName, DateTime.Now);
        c.Last = text;
        c.Log.Add(new ChatLine { Owner = owner, Text = text });
        if (c.Log.Count > Protocol.ReportLines) c.Log.RemoveAt(0);
    }

    void ApplyAck(Msg m)
    {
        if (m.What == "report" && m.To != null && Convos.TryGetValue(m.To, out var r))
        { r.View.Info(m.Ok ? $"Report sent to {HostName}." : "The report could not be sent."); return; }
        if (m.Ok) return;
        if (m.What == "code") { _ed?.Refused(m.To ?? "", m.Text); return; }
        string why = m.Text ?? "Not sent: replies are turned off.";
        if (m.What == "chat") Chat(Convo.Class).View.Info(why);
        else if (m.What == "dm") Chat(Convo.Host).View.Info(why);
        else if (m.To != null && Convos.TryGetValue(m.To, out var c))
        {
            c.View.Info(why);
            if (m.What is "ask" or "accept" || c.State == "asked") c.State = "ended";
        }
    }

    // Busy: only notifications from the console appear, and private messages it marked "notify
    // anyway" (loud). Everything else is counted and waits in the list.
    // Notify unless the student is looking at that chat right now. One notification per
    // chat: a newer message replaces the older one instead of filling the screen.
    void Tell(Convo c, int count, string title, string text, bool loud = false)
    {
        if (_win?.IsLookingAt(c.Key) == true || _ed?.IsLookingAt(c.Key) == true) return;
        c.New += count;
        if (Busy && !loud) return;
        c.Toast?.Dismiss();
        c.Toast = ShowToast(title, text, () => Open(c.Key), c.New > 1 ? $"{c.New} new messages. Click to open" : "Click to open");
    }

    ToastWindow ShowToast(string title, string text, Action? open = null, string? hint = null, int seconds = 8, params (string, Brush, Action)[] buttons)
    {
        var t = new ToastWindow(title, text, _toasts, open, hint, seconds, buttons);
        _toasts.Add(t);
        t.ShowStacked();
        return t;
    }

    // ---------------- what the student does ----------------
    public Convo Chat(string key)
    {
        if (!Convos.TryGetValue(key, out var c)) { Convos[key] = c = new Convo { Key = key }; Follow(c); }
        return c;
    }

    public string Show(string pc) => Room.FirstOrDefault(s => !s.Host && s.Name == pc)?.Show ?? pc;
    public string MyShow => Show(MyName);

    public void ShowWindow()
    {
        _win ??= new MainWindow(this);
        _win.Refresh();
        _win.Front();
    }

    public void Open(string key)
    {
        _win ??= new MainWindow(this);
        _win.Select(key);
        _win.Front();
    }

    public void Seen(string key)
    {
        if (!Convos.TryGetValue(key, out var c) || c.State == "wants") return;
        c.New = 0; c.Toast?.Dismiss(); c.Toast = null;
    }

    public void SendText(string key, string text)
    {
        var c = Chat(key);
        bool now;
        if (key == Convo.Class) now = _link.SendChat(text);
        else if (key == Convo.Host) now = _link.SendDm(text);
        else { now = _link.SendPeer(key, "text", text); Keep(c, MyName, MyShow, text); }
        if (!now) c.View.Info("Not connected. This is sent when the connection is back.");
    }

    public void Ask(string pc, bool show = true)
    {
        var c = Chat(pc);
        if (c.State is "asked" or "open") { if (show) Open(pc); return; }
        c.State = "asked";
        c.View.Info($"Request sent to {Show(pc)}.");
        _link.SendPeer(pc, "ask");
        if (show) Open(pc);
    }

    public void Accept(string pc, bool show = true)
    {
        var c = Chat(pc);
        if (c.State != "wants") return;
        c.Toast?.Dismiss(); c.Toast = null;
        c.State = "open";
        c.View.Info($"You are chatting with {Show(pc)}. This chat is deleted when either PC restarts or signs out.");
        _link.SendPeer(pc, "accept");
        if (show) Open(pc);
    }

    public void Decline(string pc) { _link.SendPeer(pc, "decline"); Remove(pc); Redraw(); }

    public void End(string pc)
    {
        _link.SendPeer(pc, "end");
        var c = Chat(pc);
        c.State = "ended";
        c.View.Info("You ended this chat.");
        Redraw();
    }

    public void Block(string pc) { Blocked.Add(pc); _link.SendPeer(pc, "block"); Remove(pc); Redraw(); }
    public void Unblock(string pc) { Blocked.Remove(pc); _link.SendPeer(pc, "unblock"); Redraw(); }

    public void Remove(string pc)
    {
        if (Convos.Remove(pc, out var c)) c.Clear();
        _ed?.DropInvites(pc);
        Redraw();
    }

    public void Report(string pc)
    {
        var c = Chat(pc);
        if (c.Log.Count == 0) { c.View.Info("There are no messages to report."); return; }
        var ok = MessageBox.Show($"Send the last {Protocol.ReportLines} messages of this chat to {HostName}?", "Report", MessageBoxButton.YesNo);
        if (ok == MessageBoxResult.Yes) SendReport(pc);
    }

    void SendReport(string pc) => _link.SendReport(pc, Chat(pc).Log.ToList());

    public void ToggleBusy()
    {
        Busy = !Busy;
        _link.SendBusy(Busy);
        if (Busy) foreach (var c in Convos.Values) { c.Toast?.Dismiss(); c.Toast = null; }
        if (_busyItem != null) _busyItem.Checked = Busy;
        TrayText();
        Redraw();
    }

    public void PromptNick()
    {
        string? no = State != LinkState.Connected ? "Setu is not connected right now." : !AllowNaming ? "Changing names is turned off right now." : null;
        if (no != null) { WinForms.MessageBox.Show(no, "Setu"); return; }
        var val = Prompt.Ask("Your name (empty = computer name):", _nick);
        if (val != null) _link.SendNick(val.Trim());   // the console checks it and answers
    }

    // ---------------- metrics ----------------
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [StructLayout(LayoutKind.Sequential)]
    struct MEMSTAT { public uint Length, Load; public ulong TotPhys, AvailPhys, TotPage, AvailPage, TotVirt, AvailVirt, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTAT s);

    void PrimeCpu() { GetSystemTimes(out _cpuIdlePrev, out long k, out long u); _cpuBusyPrev = k + u; }

    double ReadCpu()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
        long busy = kernel + user;
        long dBusy = busy - _cpuBusyPrev;
        long dIdle = idle - _cpuIdlePrev;
        _cpuBusyPrev = busy; _cpuIdlePrev = idle;
        if (dBusy <= 0) return 0;
        double pct = 100.0 * (dBusy - dIdle) / dBusy;
        return Math.Max(0, Math.Min(100, pct));
    }

    double ReadRam()
    {
        var s = new MEMSTAT { Length = (uint)Marshal.SizeOf<MEMSTAT>() };
        return GlobalMemoryStatusEx(ref s) ? s.Load : 0;
    }

    static string ReadMac()
    {
        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                         && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                         && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .OrderByDescending(n => n.Speed)
                .FirstOrDefault();
            var b = nic?.GetPhysicalAddress().GetAddressBytes();
            return (b != null && b.Length == 6) ? string.Join(":", b.Select(x => x.ToString("X2"))) : "";
        }
        catch { return ""; }
    }

    static string ReadOs()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var name = k?.GetValue("ProductName") as string;
            if (!string.IsNullOrEmpty(name)) return name!;
        }
        catch { }
        return Environment.OSVersion.VersionString;
    }

    Drawing.Icon LoadIcon()
    {
        try
        {
            var p = Path.Combine(_root, "setu.ico");
            if (File.Exists(p)) return new Drawing.Icon(p);
        }
        catch { }
        return Drawing.SystemIcons.Application;
    }

    void Log(string m) { try { File.AppendAllText(_logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {m}{Environment.NewLine}"); } catch { } }
}
