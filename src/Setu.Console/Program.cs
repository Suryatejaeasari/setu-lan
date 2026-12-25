using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Setu.Core;
using Setu.Ui;

namespace Setu.ConsoleApp;

static class Program
{
    static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Setu");

    // This console's identity: made on first use, readable only by this Windows user on this PC.
    public static X509Certificate2 Cert() => Identity.Console(Path.Combine(Data, "console-identity.bin"),
        b => ProtectedData.Protect(b, null, DataProtectionScope.CurrentUser),
        b => ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser));

    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash.Dump("console", e.ExceptionObject as Exception, true);
        app.DispatcherUnhandledException += (_, e) => { Crash.Dump("console", e.Exception, true); e.Handled = true; };
        try { app.Run(new ConsoleWindow()); }
        catch (Exception ex) { Crash.Dump("console", ex, true); return 1; }
        return 0;
    }
}

sealed class LayoutEntry { public string? Label { get; set; } public double X { get; set; } public double Y { get; set; } }

sealed partial class ConsoleWindow : Window
{
    readonly SetuConfig _cfg;
    readonly LabServer _srv;
    readonly string _dataDir, _layoutPath, _logPath;

    readonly Canvas _canvas = new();
    ScrollViewer _scroll = null!;
    readonly Dictionary<string, TileControl> _tiles = new(StringComparer.OrdinalIgnoreCase);
    string? _selected;

    // toolbar toggles
    Button _btnSetup = null!, _btnEdit = null!, _btnChat = null!, _btnReplies = null!, _btnNaming = null!, _btnPeers = null!, _btnReports = null!, _btnBusy = null!;
    ReportsWindow? _reports;
    SetupWindow? _setup;
    int _reportsSeen;
    const string Me = "*me*";   // this PC's own tile
    bool _editLayout;

    // inspector
    StackPanel _insp = null!;
    string? _inspFor;
    TextBlock _inspTitle = null!;
    readonly Dictionary<string, TextBlock> _inspRows = new();
    bool _refreshQueued;
    TextBlock _status = null!;

    // chat windows
    ApproveWindow? _approve;
    Button _btnApprove = null!;
    Button _btnChats = null!;
    Button _btnUpdates = null!;
    UpdatesWindow? _updates;
    public string UpdateProblem = "";

    KonamiHook? _konami;

    // drag state
    bool _dragging; TileControl? _dragTile; Point _dragStart; double _origX, _origY;

    public ConsoleWindow()
    {
        _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Setu");
        Directory.CreateDirectory(_dataDir);
        _layoutPath = Path.Combine(_dataDir, "layout.json");
        _logPath = Path.Combine(_dataDir, "console-log.txt");

        SetuConfig cfg;
        try { cfg = SetuConfig.Load(Path.Combine(AppContext.BaseDirectory, "setu.json")); }
        catch { cfg = new SetuConfig(); }
        _cfg = cfg;

        Title = "Setu Console"; Width = 1040; Height = 680; MinWidth = 820; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Theme.StyleWindow(this);

        BuildUi();

        _srv = new LabServer(_cfg, Program.Cert(), a => Dispatcher.InvokeAsync(a), _logPath, Path.Combine(_dataDir, "approved-pcs.json"));
        _srv.Changed += QueueRefresh;
        _srv.GroupIn += l => OnLine(ChatsWindow.Class, l, "Class chat - ");
        _srv.DmIn += (pc, l) => OnLine(pc, l, "");
        _srv.DmCleared += OnDmCleared;
        _srv.Logged += m => _status.Text = m;

        LoadLayout();
        RefreshTiles();
        UpdateInspector();

        Loaded += (_, __) =>
        {
            _srv.Start();
            StartEditor();
            _ = LoadPackage();
            try { _konami = new KonamiHook(() => Dispatcher.Invoke(FocusSelf)); } catch { }
        };
        Closing += (_, __) => { SaveLayout(); _srv.Stop(); _ed?.Stop(); _konami?.Dispose(); };

        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        tick.Tick += (_, __) => { RefreshTiles(); UpdateInspector(); UpdateUpdates(); };
        tick.Start();
    }

    // ---------------- UI ----------------
    void BuildUi()
    {
        var root = new DockPanel();

        // toolbar
        var bar = new WrapPanel { Margin = new Thickness(12, 12, 12, 6) };
        DockPanel.SetDock(bar, Dock.Top);
        Button Mk(string t, RoutedEventHandler h, Brush? bg = null)
        {
            var b = Theme.Button(t, bg ?? Theme.Line);
            b.Margin = new Thickness(0, 0, 8, 8);
            b.Click += h;
            return b;
        }
        _btnSetup = Mk("Set up lab PCs", (_, __) => OpenSetup(), Theme.Blue);
        bar.Children.Add(_btnSetup);
        bar.Children.Add(Mk("Add PC", (_, __) => new AddPcWindow(this, OpenSetup, AddPc).ShowDialog()));
        _btnEdit = Mk("Edit layout: OFF", (_, __) => ToggleEdit());
        _btnChat = Mk("Class chat: OFF", (_, __) => ToggleChat());
        _btnReplies = Mk("Allow replies: OFF", (_, __) => ToggleReplies());
        _btnNaming = Mk("Allow naming: ON", (_, __) => ToggleNaming(), Theme.Green);
        _btnPeers = Mk("Student chat: OFF", (_, __) => TogglePeers());
        bar.Children.Add(_btnEdit); bar.Children.Add(_btnChat);
        bar.Children.Add(_btnReplies); bar.Children.Add(_btnNaming); bar.Children.Add(_btnPeers);
        _btnChats = Mk("Chats", (_, __) => OpenChat(_chats?.Current ?? ChatsWindow.Class));
        bar.Children.Add(_btnChats);
        bar.Children.Add(Mk("Notify all", (_, __) => NotifyAll()));
        _btnApprove = Mk("", (_, __) => OpenApprove(), Theme.Amber);
        _btnApprove.Visibility = Visibility.Collapsed;
        bar.Children.Add(_btnApprove);
        _btnReports = Mk("", (_, __) => OpenReports(), Theme.Red);
        _btnReports.Visibility = Visibility.Collapsed;
        bar.Children.Add(_btnReports);
        _btnBusy = Mk("Available", (_, __) => ToggleBusy());
        _btnBusy.ToolTip = "Chat notifications are on. Click to be busy.";
        bar.Children.Add(_btnBusy);
        _btnUpdates = Mk("Updates", (_, __) => OpenUpdates());
        bar.Children.Add(_btnUpdates);
        root.Children.Add(bar);

        // status bar
        _status = new TextBlock { Foreground = Theme.Sub, FontSize = 12, Margin = new Thickness(14, 4, 12, 8), Text = "Starting..." };
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);

        // inspector (right)
        var inspBorder = new Border
        {
            Width = 260, Background = Theme.Panel, BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 6, 12, 6)
        };
        DockPanel.SetDock(inspBorder, Dock.Right);
        _insp = new StackPanel { Margin = new Thickness(14) };
        inspBorder.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _insp };
        root.Children.Add(inspBorder);

        // canvas (center)
        var canvasHost = new Border
        {
            Background = Theme.Panel, BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Margin = new Thickness(12, 6, 0, 6), ClipToBounds = true
        };
        _canvas.Background = Brushes.Transparent;
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _canvas
        };
        canvasHost.Child = _scroll;
        root.Children.Add(canvasHost);

        Content = root;
        SizeChanged += (_, __) => RefreshTiles();   // keep the workspace filling the window
    }

    void FocusSelf()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate(); Topmost = true; Topmost = false; Focus();
    }

    // Many updates in one moment cause a single repaint.
    void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.InvokeAsync(() => { _refreshQueued = false; RefreshTiles(); UpdateInspector(); UpdateWaiting(); UpdateChats(); UpdateUpdates(); EditorState(); }, DispatcherPriority.Background);
    }

    // ---------------- updates ----------------
    // The installer for the lab PCs comes with the console, the same for everybody. This makes
    // the copy that trusts this console: for the updates and for new PCs.
    // It takes a moment, so not on this thread.
    public string LabMsi = "";
    public string LabAddress => _labAddress;
    string _labAddress = "";
    readonly System.Threading.SemaphoreSlim _making = new(1, 1);
    string AddressPath => Path.Combine(_dataDir, "address.txt");

    public async System.Threading.Tasks.Task<bool> LoadPackage(string? address = null)
    {
        string original = Path.Combine(AppContext.BaseDirectory, "Setu-Agent.msi");
        await _making.WaitAsync();
        try
        {
            if (!File.Exists(original)) { UpdateProblem = "This console was installed without the installer for the lab PCs."; return false; }
            string saved = File.Exists(AddressPath) ? File.ReadAllText(AddressPath).Trim() : "";
            string ip = address ?? (LabInstaller.IsAddress(saved) ? saved : LabInstaller.MyAddress());
            // a new name each time: the copy in use stays open and cannot be replaced
            string msi = Path.Combine(_dataDir, $"lab-installer-{Guid.NewGuid():N}.msi"), pin = _srv.Pin;
            var p = await System.Threading.Tasks.Task.Run(() =>
            {
                foreach (var old in Directory.GetFiles(_dataDir, "lab-installer-*")) try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // the one in use
                LabInstaller.Make(original, msi, pin, ip);
                return UpdatePackage.Open(msi, Protocol.AppVersion);
            });
            if (address != null) File.WriteAllText(AddressPath, address);
            _labAddress = ip; LabMsi = msi; UpdateProblem = "";
            _srv.SetPackage(p, Path.Combine(_dataDir, "updates.json"));
            return true;
        }
        catch (Exception ex) { UpdateProblem = "The installer for the lab PCs could not be made: " + ex.Message; return false; }
        finally { _making.Release(); QueueRefresh(); }
    }

    void OpenSetup()
    {
        if (_setup == null)
        {
            _setup = new SetupWindow(this);
            _setup.Closed += (_, __) => _setup = null;
        }
        _setup.Show(); _setup.Activate();
    }

    void OpenUpdates()
    {
        if (_updates == null)
        {
            _updates = new UpdatesWindow(this);
            _updates.Closed += (_, __) => _updates = null;
        }
        _updates.Refresh(); _updates.Show(); _updates.Activate();
    }

    void UpdateUpdates()
    {
        int old = _srv.Package == null ? 0 : _srv.Pcs.Values.Count(p => _srv.IsLinked(p) && !_srv.IsCurrent(p));
        _btnUpdates.Content = old > 0 ? $"Updates: {old}" : "Updates";
        _btnUpdates.Background = old > 0 ? Theme.Amber : Theme.Line;
        _updates?.Refresh();
    }

    void UpdateChats()
    {
        int n = Convos.Values.Sum(c => c.New);
        _btnChats.Content = n > 0 ? $"Chats: {n} new" : "Chats";
        _btnChats.Background = n > 0 ? Theme.Blue : Theme.Line;
        _chats?.Refresh();
    }

    void UpdateWaiting()
    {
        var w = _srv.Waiting;
        _btnApprove.Visibility = w.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _btnApprove.Content = $"New PCs waiting: {w.Count}";
        _approve?.Show(w);

        int fresh = _srv.ReportCount - _reportsSeen;
        _btnReports.Visibility = _srv.ReportCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _btnReports.Content = fresh > 0 ? $"New reports: {fresh}" : "Reports";
        _btnReports.Background = fresh > 0 ? Theme.Red : Theme.Line;
    }

    void OpenReports()
    {
        if (_reports == null)
        {
            _reports = new ReportsWindow();
            _reports.Closed += (_, __) => _reports = null;
        }
        _reports.Show(_srv);
        _reports.Show(); _reports.Activate();
        _reportsSeen = _srv.ReportCount;
        UpdateWaiting();
    }

    string Key(Pc pc) => pc == _srv.Host ? Me : pc.Name;
    Pc? Find(string? key) => key == Me ? _srv.Host : key != null && _srv.Pcs.TryGetValue(key, out var pc) ? pc : null;

    void OpenApprove()
    {
        if (_approve == null)
        {
            _approve = new ApproveWindow(_srv);
            _approve.Closed += (_, __) => _approve = null;
        }
        _approve.Show(_srv.Waiting);
        _approve.Show(); _approve.Activate();
    }

    // ---------------- tiles ----------------
    void RefreshTiles()
    {
        // the first step for a new console; later it is under Add PC
        _btnSetup.Visibility = _srv.Pcs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // remove tiles for gone PCs
        foreach (var name in _tiles.Keys.Where(k => Find(k) == null).ToList())
        {
            _canvas.Children.Remove(_tiles[name]);
            _tiles.Remove(name);
        }
        double maxX = 0, maxY = 0;
        foreach (var pc in _srv.Pcs.Values.Append(_srv.Host))
        {
            if (!_tiles.TryGetValue(Key(pc), out var tile))
            {
                tile = new TileControl(Key(pc));
                tile.MouseLeftButtonDown += OnTileDown;
                tile.MouseMove += OnTileMove;
                tile.MouseLeftButtonUp += OnTileUp;
                _tiles[Key(pc)] = tile;
                _canvas.Children.Add(tile);
                // position is set once, on creation; after that only dragging moves it
                Canvas.SetLeft(tile, pc.X);
                Canvas.SetTop(tile, pc.Y);
            }
            var (label, dot) = pc == _srv.Host ? (_srv.MyBusy ? "You, busy" : "This PC (you)", _srv.MyBusy ? Theme.DotBusy : Theme.DotOnline) : StatusOf(pc);
            tile.Update(pc, _srv.AllowNaming, Key(pc) == _selected, label, dot, Convos.TryGetValue(Key(pc), out var talk) ? talk.New : 0);
            maxX = Math.Max(maxX, pc.X + tile.Width + 24);
            maxY = Math.Max(maxY, pc.Y + tile.Height + 24);
        }
        // fill the visible area so tiles can be dragged anywhere; grow if spread beyond it
        double vw = _scroll?.ViewportWidth ?? 0, vh = _scroll?.ViewportHeight ?? 0;
        _canvas.Width = Math.Max(maxX, vw > 0 ? vw : 800);
        _canvas.Height = Math.Max(maxY, vh > 0 ? vh : 500);
    }

    static (string, Brush) StatusOf(Pc pc)
    {
        if (pc.LastSeen == default) return ("Never", Theme.DotOffline);
        var age = (DateTime.Now - pc.LastSeen).TotalSeconds;
        if (age <= 20 && !pc.Dropped) return pc.Cpu > 85 ? ("High CPU", Theme.DotBusy) : ("Online", Theme.DotOnline);
        if (age <= 60) return ("Stale", Theme.DotStale);
        return ("Offline", Theme.DotOffline);
    }

    void OnTileDown(object sender, MouseButtonEventArgs e)
    {
        var tile = (TileControl)sender;
        _selected = tile.Machine;
        UpdateInspector();
        RefreshTiles();
        if (_editLayout)
        {
            _dragging = true; _dragTile = tile;
            _dragStart = e.GetPosition(_canvas);
            _origX = Canvas.GetLeft(tile); _origY = Canvas.GetTop(tile);
            tile.CaptureMouse();
        }
    }

    void OnTileMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || _dragTile == null) return;
        var p = e.GetPosition(_canvas);
        double maxLeft = Math.Max(0, _canvas.Width - _dragTile.Width);
        double maxTop = Math.Max(0, _canvas.Height - _dragTile.Height);
        double nx = Math.Min(maxLeft, Math.Max(0, _origX + (p.X - _dragStart.X)));
        double ny = Math.Min(maxTop, Math.Max(0, _origY + (p.Y - _dragStart.Y)));
        Canvas.SetLeft(_dragTile, nx);
        Canvas.SetTop(_dragTile, ny);
    }

    void OnTileUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging || _dragTile == null) return;
        _dragging = false;
        _dragTile.ReleaseMouseCapture();
        if (Find(_dragTile.Machine) is { } pc)
        {
            pc.X = Canvas.GetLeft(_dragTile);
            pc.Y = Canvas.GetTop(_dragTile);
            SaveLayout();
        }
        _dragTile = null;
    }

    // ---------------- inspector ----------------
    void UpdateInspector()
    {
        if (_selected == Me)
        {
            if (_inspFor != Me)
            {
                _inspFor = Me;
                _insp.Children.Clear();
                _inspTitle = new TextBlock { Foreground = Theme.Text, FontSize = 16, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
                _insp.Children.Add(_inspTitle);
                _insp.Children.Add(new TextBlock { Text = "This PC. Students see this name on the map and on your messages.", Foreground = Theme.Sub, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) });
                _insp.Children.Add(MkBtn("Change my name", Theme.Blue, ChangeMyName));
                _insp.Children.Add(MkBtn("Add Setu to VS Code", Theme.Line, AddToVsCode));
            }
            _inspTitle.Text = _srv.Sender;
            return;
        }
        if (Find(_selected) is not { } pc)
        {
            _inspFor = null;
            _insp.Children.Clear();
            _insp.Children.Add(new TextBlock { Text = "Select a PC", Foreground = Theme.Sub, FontSize = 13 });
            return;
        }
        // build once per PC, then only change the text: buttons are never replaced under the mouse
        if (_inspFor != pc.Name) { _inspFor = pc.Name; BuildInspector(pc.Name); }

        bool never = pc.LastSeen == default;
        _inspTitle.Text = pc.Disp(_srv.AllowNaming);
        void Set(string k, string v) => _inspRows[k].Text = string.IsNullOrEmpty(v) ? "-" : v;
        Set("Status", StatusOf(pc).Item1);
        Set("Student", !_srv.IsLinked(pc) ? "" : LabServer.IsBusy(pc) ? "Busy: only your notifications appear" : "Available");
        Set("Computer name", pc.Name);
        Set("IP address", pc.Ip);
        Set("MAC", pc.Mac);
        Set("PC's ID", pc.Code);
        Set("OS", pc.Os);
        Set("Setu version", never ? "" : pc.Ver ?? "older than 1.6");
        Set("Uptime", never ? "" : FmtUp(pc.Up));
        Set("CPU / RAM", never ? "" : $"{pc.Cpu:0}%  /  {pc.Ram:0}%");
        Set("Last seen", never ? "never" : pc.LastSeen.ToString("HH:mm:ss"));
    }

    void BuildInspector(string machine)
    {
        _insp.Children.Clear();
        _inspRows.Clear();
        _inspTitle = new TextBlock { Foreground = Theme.Text, FontSize = 16, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        _insp.Children.Add(_inspTitle);
        foreach (var k in new[] { "Status", "Student", "Computer name", "IP address", "MAC", "PC's ID", "OS", "Setu version", "Uptime", "CPU / RAM", "Last seen" })
        {
            var v = new TextBlock { Foreground = Theme.Text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            sp.Children.Add(new TextBlock { Text = k, Foreground = Theme.Sub, FontSize = 11 });
            sp.Children.Add(v);
            _insp.Children.Add(sp);
            _inspRows[k] = v;
        }
        _insp.Children.Add(MkBtn("Message", Theme.Blue, () => MessageOne(machine)));
        _insp.Children.Add(MkBtn("Private chat", Theme.Green, () => OpenChat(machine)));
        _insp.Children.Add(MkBtn("Rename", Theme.Line, () => RenamePc(machine)));
        _insp.Children.Add(MkBtn("Remove", Theme.Red, () => RemovePc(machine)));
    }

    Button MkBtn(string t, Brush bg, Action a)
    {
        var b = Theme.Button(t, bg);
        b.Margin = new Thickness(0, 8, 0, 0);
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.Click += (_, __) => a();
        return b;
    }

    static string FmtUp(long sec)
    {
        var ts = TimeSpan.FromSeconds(sec);
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}h {ts.Minutes}m" : $"{ts.Minutes}m";
    }

    // ---------------- toolbar actions ----------------
    void ToggleEdit()
    {
        _editLayout = !_editLayout;
        _btnEdit.Content = _editLayout ? "Edit layout: ON" : "Edit layout: OFF";
        _btnEdit.Background = _editLayout ? Theme.Green : Theme.Line;
    }

    public void ToggleChat()
    {
        _srv.ChatOn = !_srv.ChatOn;
        _btnChat.Content = _srv.ChatOn ? "Class chat: ON" : "Class chat: OFF";
        _btnChat.Background = _srv.ChatOn ? Theme.Green : Theme.Line;
        if (_srv.ChatOn) OpenChat(ChatsWindow.Class); else Chat(ChatsWindow.Class).Clear();
        _chats?.Refresh();
    }

    public void ToggleReplies()
    {
        _srv.AllowReplies = !_srv.AllowReplies;
        _btnReplies.Content = _srv.AllowReplies ? "Allow replies: ON" : "Allow replies: OFF";
        _btnReplies.Background = _srv.AllowReplies ? Theme.Green : Theme.Line;
        _chats?.Refresh();
    }

    void ToggleNaming()
    {
        _srv.AllowNaming = !_srv.AllowNaming;
        _btnNaming.Content = _srv.AllowNaming ? "Allow naming: ON" : "Allow naming: OFF";
        _btnNaming.Background = _srv.AllowNaming ? Theme.Green : Theme.Line;
        RefreshTiles();
    }

    void NotifyAll()
    {
        var t = Prompt.Ask("Notification to send to ALL PCs:");
        if (string.IsNullOrWhiteSpace(t)) return;
        _srv.NotifyAll(t.Trim());
        int on = _srv.Pcs.Values.Count(_srv.IsLinked), off = _srv.Pcs.Count - on;
        _status.Text = $"Notification sent to {on} PC(s)." + (off > 0 ? $" {off} not connected - they get it when they are back." : "");
    }

    public void MessageOne(string machine)
    {
        var t = Prompt.Ask($"Notification to send to {machine}:");
        if (string.IsNullOrWhiteSpace(t)) return;
        _srv.NotifyOne(machine, t.Trim());
        bool on = _srv.Pcs.TryGetValue(machine, out var pc) && _srv.IsLinked(pc);
        _status.Text = on ? $"Notification sent to {machine}." : $"{machine} is not connected - it gets the notification when it is back.";
    }

    // Busy: no chat notifications on this PC. The Chats button still counts new messages.
    void ToggleBusy()
    {
        _srv.MyBusy = !_srv.MyBusy;
        _btnBusy.Content = _srv.MyBusy ? "Busy" : "Available";
        _btnBusy.Background = _srv.MyBusy ? Theme.Amber : Theme.Line;
        _btnBusy.ToolTip = _srv.MyBusy ? "No chat notifications here, and students see that you are busy. Click to change." : "Chat notifications are on. Click to be busy.";
        if (_srv.MyBusy) foreach (var c in Convos.Values) { c.Toast?.Dismiss(); c.Toast = null; }
    }

    void TogglePeers()
    {
        _srv.PeersOn = !_srv.PeersOn;
        _btnPeers.Content = _srv.PeersOn ? "Student chat: ON" : "Student chat: OFF";
        _btnPeers.Background = _srv.PeersOn ? Theme.Green : Theme.Line;
    }

    void ChangeMyName()
    {
        var v = Prompt.Ask("Your name (empty = computer name):", _srv.Host.Label ?? "");
        if (v == null) return;
        if (_srv.SetMyName(v) is { } problem) { MessageBox.Show(problem, "Setu"); return; }
        SaveLayout(); RefreshTiles(); UpdateInspector();
    }

    void AddPc()
    {
        var name = Prompt.Ask("Computer name (or label) for the new tile:");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (_srv.Pcs.ContainsKey(name)) { MessageBox.Show("A PC with that name already exists."); return; }
        var pc = new Pc { Name = name };
        _srv.Place(pc);
        _srv.Pcs[name] = pc;
        SaveLayout(); RefreshTiles();
    }

    void RenamePc(string machine)
    {
        if (!_srv.Pcs.TryGetValue(machine, out var pc)) return;
        var v = Prompt.Ask("Display label for this PC (blank to clear):", pc.Label ?? "");
        if (v == null) return;
        pc.Label = string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        SaveLayout(); RefreshTiles(); UpdateInspector();
    }

    void RemovePc(string machine)
    {
        if (MessageBox.Show($"Remove {machine}? Its approval is removed too, so it must be approved again to come back.", "Setu", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _srv.Forget(machine);
        if (Convos.Remove(machine, out var gone)) gone.Clear();
        if (_selected == machine) _selected = null;
        SaveLayout(); RefreshTiles(); UpdateInspector();
    }

    // ---------------- chat ----------------
    // Every chat, kept while the console runs, whether or not the window is open.
    public sealed class Convo
    {
        public int New;
        public string Last = "";
        public readonly ChatView View = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        public ToastWindow? Toast;
        public void Clear() { View.Clear(); New = 0; Last = ""; Toast?.Dismiss(); Toast = null; }
    }

    public LabServer Srv => _srv;
    public readonly Dictionary<string, Convo> Convos = new(StringComparer.OrdinalIgnoreCase);
    readonly List<ToastWindow> _toasts = new();
    ChatsWindow? _chats;
    public readonly HashSet<string> NotifyAnyway = new(StringComparer.OrdinalIgnoreCase);   // busy PCs, until they are available again

    public Convo Chat(string key)
    {
        if (!Convos.TryGetValue(key, out var c)) { Convos[key] = c = new Convo(); Follow(key, c); }
        return c;
    }

    void OpenChat(string key)
    {
        _chats ??= new ChatsWindow(this);
        _chats.Select(key);
        _chats.Front();
    }

    void OnLine(string key, ChatLine l, string where)
    {
        var c = Chat(key);
        bool mine = string.IsNullOrEmpty(l.Owner);
        c.View.Bubble(l.From, l.Text, Theme.NameOther, mine, DateTime.Now);
        c.Last = l.Text;
        // A message never opens a window: a notification, unless you are reading that chat.
        if (!mine && _chats?.IsLookingAt(key) != true && _ed?.IsLookingAt(key) != true)
        {
            c.New++;
            if (!_srv.MyBusy)
            {
                Toast(c, where + l.From, l.Text, () => OpenChat(key), c.New > 1 ? $"{c.New} new messages. Click to open" : "Click to open");
            }
        }
        QueueRefresh();
    }

    void Toast(Convo c, string title, string text, Action open, string hint)
    {
        c.Toast?.Dismiss();
        c.Toast = new ToastWindow(title, text, _toasts, open, hint);
        _toasts.Add(c.Toast);
        c.Toast.ShowStacked();
    }

    void OnDmCleared(string machine)
    {
        var c = Chat(machine);
        c.Clear();
        c.View.Info("This PC or its Setu restarted, so the earlier messages were deleted.");
        if (_srv.Pcs.TryGetValue(machine, out var pc))   // messages it has not received yet
            foreach (var l in pc.Dm) { c.View.Bubble(l.From, l.Text, Theme.NameOther, l.Owner == "", DateTime.Now); c.Last = l.Text; }
    }

    public void Seen(string key)
    {
        var c = Chat(key);
        if (c.New == 0 && c.Toast == null) return;
        c.New = 0; c.Toast?.Dismiss(); c.Toast = null;
        QueueRefresh();
    }

    public void SendText(string key, string text)
    {
        if (key == ChatsWindow.Class) { _srv.AdminGroupSend(text); return; }
        _srv.AdminDmSend(key, text, NotifyAnyway.Contains(key));
        if (_srv.Pcs.TryGetValue(key, out var pc) && !_srv.IsLinked(pc))
            Chat(key).View.Info($"{pc.Disp(_srv.AllowNaming)} is offline. It gets this when it is back.");
    }

    // ---------------- layout persistence ----------------
    void LoadLayout()
    {
        try
        {
            if (!File.Exists(_layoutPath)) return;
            var map = JsonSerializer.Deserialize<Dictionary<string, LayoutEntry>>(File.ReadAllText(_layoutPath));
            if (map == null) return;
            foreach (var kv in map)
            {
                if (kv.Key == Me)
                {
                    _srv.Host.X = kv.Value.X; _srv.Host.Y = kv.Value.Y;
                    if (kv.Value.Label != null) _srv.SetMyName(kv.Value.Label);
                    continue;
                }
                var pc = new Pc { Name = kv.Key, Label = kv.Value.Label, X = kv.Value.X, Y = kv.Value.Y };
                _srv.Pcs[kv.Key] = pc;
            }
            if (!map.ContainsKey(Me)) _srv.Place(_srv.Host);   // layout from before v1.5
        }
        catch { }
    }

    void SaveLayout()
    {
        try
        {
            var map = _srv.Pcs.Values.Append(_srv.Host).ToDictionary(Key, p => new LayoutEntry { Label = p.Label, X = p.X, Y = p.Y });
            File.WriteAllText(_layoutPath, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
        _srv.RoomChanged();   // students' maps follow
    }
}

sealed class TileControl : Border
{
    public string Machine { get; }
    readonly System.Windows.Shapes.Ellipse _dot;
    readonly TextBlock _name, _sub;
    readonly Border _new = new()   // unread private messages
    {
        Background = Theme.Blue, CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 1), Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold }
    };

    public TileControl(string machine)
    {
        Machine = machine;
        Width = 156; Height = 78; CornerRadius = new CornerRadius(10);
        Background = Theme.PanelHi; BorderBrush = Theme.Line; BorderThickness = new Thickness(1);
        Cursor = Cursors.Hand;

        var g = new Grid { Margin = new Thickness(12, 10, 12, 10) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new StackPanel { Orientation = Orientation.Horizontal };
        _dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Fill = Theme.DotOffline };
        _name = new TextBlock { Foreground = Theme.Text, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 110 };
        top.Children.Add(_dot); top.Children.Add(_name);
        Grid.SetRow(top, 0); g.Children.Add(top);

        _sub = new TextBlock { Foreground = Theme.Sub, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetRow(_sub, 1); g.Children.Add(_sub);

        Grid.SetRow(_new, 1); g.Children.Add(_new);

        Child = g;
    }

    public void Update(Pc pc, bool naming, bool selected, string status, Brush dot, int unread)
    {
        _name.Text = pc.Disp(naming);
        _dot.Fill = dot;
        _sub.Text = (status == "Online" || status == "High CPU") ? $"CPU {pc.Cpu:0}%   RAM {pc.Ram:0}%" : status;
        BorderBrush = selected ? Theme.Blue : Theme.Line;
        BorderThickness = new Thickness(selected ? 2 : 1);
        _new.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)_new.Child).Text = unread.ToString();
    }
}
