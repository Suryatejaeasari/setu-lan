using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Setu.Core;
using Setu.Ui;

namespace Setu.Agent;

// The one window students see: all chats, who is online, and the lab map.
// Closing it only hides it; Setu keeps running in the tray.
sealed class MainWindow : Window
{
    readonly AgentApp _app;
    string _key = Convo.Class;
    bool _map;
    string _listSig = "", _mapSig = "", _actSig = "";

    readonly TextBlock _me = new() { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Theme.Text, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _mePc = new() { FontSize = 12, Foreground = Theme.Sub };
    readonly Button _busy = Theme.Button("", Theme.Line), _name = Theme.Button("Change name", Theme.Line);
    readonly Button _tabChats = Theme.Button("Chats", Theme.Blue), _tabMap = Theme.Button("Lab map", Theme.Line);
    readonly TextBlock _status = new() { FontSize = 12, Foreground = Theme.Sub, TextWrapping = TextWrapping.Wrap };
    readonly StackPanel _list = new();
    readonly Grid _chats = new();
    readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Theme.Text, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _sub = new() { FontSize = 12, Foreground = Theme.Sub };
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _viewHost = new() { Padding = new Thickness(6, 0, 6, 0) };
    readonly TextBox _box = Theme.Input();
    readonly Button _send = Theme.Button("Send", Theme.Green);
    readonly Border _mapHost = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(14), Padding = new Thickness(14), Background = Theme.Panel, BorderBrush = Theme.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10) };
    readonly Canvas _canvas = new();
    Popup? _popup;

    public MainWindow(AgentApp app)
    {
        _app = app;
        Title = "Setu"; Width = 880; Height = 600; MinWidth = 640; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Theme.StyleWindow(this);

        var root = new DockPanel();

        // top: who am I
        var top = new DockPanel { Margin = new Thickness(14, 12, 14, 12) };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _tabMap.Margin = new Thickness(6, 0, 0, 0);
        tabs.Children.Add(_tabChats); tabs.Children.Add(_tabMap);
        DockPanel.SetDock(tabs, Dock.Right); top.Children.Add(tabs);
        var mine = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var names = new StackPanel { MaxWidth = 220, Margin = new Thickness(0, 0, 14, 0) };
        names.Children.Add(_me); names.Children.Add(_mePc);
        _name.Margin = new Thickness(0, 0, 6, 0);
        mine.Children.Add(names); mine.Children.Add(_name); mine.Children.Add(_busy);
        top.Children.Add(mine);
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        root.Children.Add(Parts.Rule(Dock.Top));

        // bottom: connection
        var foot = new Border { Padding = new Thickness(14, 7, 14, 8), Child = _status };
        DockPanel.SetDock(foot, Dock.Bottom); root.Children.Add(foot);
        root.Children.Add(Parts.Rule(Dock.Bottom));

        // chats
        _chats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        _chats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var side = new Border
        {
            BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list, Padding = new Thickness(8) }
        };
        _chats.Children.Add(side);
        var right = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(16, 10, 16, 10) };
        DockPanel.SetDock(_actions, Dock.Right); head.Children.Add(_actions);
        var titles = new StackPanel(); titles.Children.Add(_title); titles.Children.Add(_sub);
        head.Children.Add(titles);
        DockPanel.SetDock(head, Dock.Top); right.Children.Add(head);
        right.Children.Add(Parts.Rule(Dock.Top));
        var input = new DockPanel { Margin = new Thickness(14, 10, 14, 12) };
        _send.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(_send, Dock.Right); input.Children.Add(_send); input.Children.Add(_box);
        DockPanel.SetDock(input, Dock.Bottom); right.Children.Add(input);
        right.Children.Add(_viewHost);
        Grid.SetColumn(right, 1); _chats.Children.Add(right);

        _mapHost.Child = new Viewbox { Child = _canvas, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        var body = new Grid();
        body.Children.Add(_chats); body.Children.Add(_mapHost);
        root.Children.Add(body);
        Content = root;

        _name.Click += (_, __) => _app.PromptNick();
        _busy.Click += (_, __) => _app.ToggleBusy();
        _tabChats.Click += (_, __) => Tab(false);
        _tabMap.Click += (_, __) => Tab(true);
        _send.Click += (_, __) => Fire();
        _box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Fire(); } };
        Activated += (_, __) => { if (!_map) { _app.Seen(_key); Refresh(); } };

        bool ending = false;
        Application.Current.SessionEnding += (_, __) => ending = true;
        Closing += (_, e) => { if (!ending) { e.Cancel = true; Hide(); } };
        Refresh();
    }

    public bool IsLookingAt(string key) => IsVisible && IsActive && WindowState != WindowState.Minimized && !_map && _key == key;

    public void Front()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void Select(string key) { Switch(key); Tab(false); _box.Focus(); }

    // A half-typed message must never end up in another chat.
    void Switch(string key) { if (key != _key) { _key = key; _box.Clear(); } }

    void Tab(bool map)
    {
        _map = map;
        _chats.Visibility = map ? Visibility.Collapsed : Visibility.Visible;
        _mapHost.Visibility = map ? Visibility.Visible : Visibility.Collapsed;
        _tabChats.Background = map ? Theme.Line : Theme.Blue;
        _tabMap.Background = map ? Theme.Blue : Theme.Line;
        if (!map && IsActive) _app.Seen(_key);
        Refresh();
    }

    void Fire()
    {
        var t = _box.Text.Trim();
        if (t.Length == 0 || !_box.IsEnabled) return;
        _box.Clear();
        _app.SendText(_key, t);
        Refresh();
    }

    // ---------------- drawing ----------------
    public void Refresh()
    {
        if (!_app.Convos.ContainsKey(_key)) Switch(Convo.Class);
        _me.Text = _app.MyShow;
        _mePc.Text = _app.MyName;
        _busy.Content = _app.Busy ? "Busy" : "Available";
        _busy.Background = _app.Busy ? Theme.Amber : Theme.Line;
        _busy.ToolTip = _app.Busy ? $"No chat requests and no chat notifications. Notifications from {_app.HostName} still appear. Click to change." : "Others can ask to chat with you. Click to change.";
        _name.IsEnabled = _app.AllowNaming;
        _status.Text = _app.State switch
        {
            LinkState.Connected => "Connected",
            LinkState.Waiting => $"Waiting for approval. This PC's ID is {_app.Code}",
            LinkState.WrongConsole => $"Refused {_app.Ip}: it is not the PC that runs Setu here.",
            _ => "Connecting..."
        } + (_app.State == LinkState.Connected ? $"     ID {_app.Code}" : "");
        _status.Foreground = _app.State switch { LinkState.Connected => Theme.Sub, LinkState.WrongConsole => Theme.Red, _ => Theme.NameAdmin };
        DrawList();
        DrawChat();
        if (_map) DrawMap();
        _app.EditorState();      // the same picture in VS Code
    }

    IEnumerable<Seat> Others => _app.Room.Where(s => !s.Host && s.Name != _app.MyName);
    bool HostBusy => _app.Room.Any(s => s.Host && s.Busy);
    Seat? SeatOf(string pc) => _app.Room.FirstOrDefault(s => !s.Host && s.Name == pc);
    static Brush Dot(Seat? s) => s is not { On: true } ? Theme.DotOffline : s.Busy ? Theme.DotBusy : Theme.DotOnline;
    static string Doing(Seat? s) => s is not { On: true } ? "Offline" : s.Busy ? "Busy" : "Available";

    // Second line under a name: the computer name when it is not already the name.
    static string Under(Seat s) => s.Show == s.Name ? Doing(s) : $"{s.Name}, {Doing(s).ToLowerInvariant()}";

    void DrawList()
    {
        var chats = _app.Convos.Values.Where(c => c.State != "").OrderBy(c => _app.Show(c.Key)).ToList();
        var online = Others.Where(s => s.On && !chats.Any(c => c.Key == s.Name)).OrderBy(s => s.Show).ToList();
        string sig = string.Join("\n", new[] { _key, _app.ChatOn.ToString(), _app.PeersOn.ToString(), _app.HostName, _app.State + "/" + HostBusy, _app.Chat(Convo.Class).New + "/" + _app.Chat(Convo.Host).New + _app.Chat(Convo.Host).Last }
            .Concat(chats.Select(c => $"{c.Key}|{c.State}|{c.New}|{c.Last}|{_app.Show(c.Key)}|{Doing(SeatOf(c.Key))}"))
            .Concat(online.Select(s => $"{s.Name}|{s.Show}|{s.Busy}|{_app.Blocked.Contains(s.Name)}")));
        if (sig == _listSig) return;
        _listSig = sig;
        _list.Children.Clear();

        var cls = _app.Chat(Convo.Class); var host = _app.Chat(Convo.Host);
        Row("Class chat", _app.ChatOn ? "Everyone in the lab" : "Off right now", _app.ChatOn ? Theme.DotOnline : Theme.DotOffline, cls.New, Convo.Class, () => Select(Convo.Class));
        Row(_app.HostName, host.Last.Length > 0 ? host.Last : HostBusy ? "Busy" : "Private messages", _app.State != LinkState.Connected ? Theme.DotOffline : HostBusy ? Theme.DotBusy : Theme.DotOnline, host.New, Convo.Host, () => Select(Convo.Host));

        if (chats.Count > 0) Head("Your chats");
        foreach (var c in chats)
            Row(_app.Show(c.Key), c.State switch { "asked" => "Request sent", "wants" => "Wants to chat with you", "ended" => "Ended", _ => c.Last.Length > 0 ? c.Last : Doing(SeatOf(c.Key)) },
                Dot(SeatOf(c.Key)), c.State == "wants" ? 1 : c.New, c.Key, () => Select(c.Key));

        Head(_app.PeersOn ? "Online now" : "Online now (student chat is off)");
        foreach (var s in online)
        {
            bool blocked = _app.Blocked.Contains(s.Name);
            var (text, act) = blocked ? ("Unblock", () => _app.Unblock(s.Name)) : _app.PeersOn && !s.Busy ? ("Ask to chat", (Action?)(() => _app.Ask(s.Name))) : ("", null);
            Row(s.Show, blocked ? "Blocked" : Under(s), Dot(s), 0, "", null, text, act);
        }
        if (online.Count == 0) _list.Children.Add(new TextBlock { Text = "Nobody else is online.", Foreground = Theme.Sub, FontSize = 12, Margin = new Thickness(10, 4, 0, 0) });
    }

    void Head(string t) => _list.Children.Add(Parts.Head(t));

    void Row(string name, string sub, Brush dot, int unread, string key, Action? click, string link = "", Action? act = null)
        => _list.Children.Add(Parts.Row(name, sub, dot, unread, key == _key && key != "", click, link, act));

    void DrawChat()
    {
        var c = _app.Chat(_key);
        if (_viewHost.Child != c.View) _viewHost.Child = c.View;
        bool on = _app.State == LinkState.Connected;
        var other = SeatOf(_key);
        string sig = $"{_key}|{c.State}|{c.Log.Count > 0}|{_app.PeersOn}|{other?.On}|{other?.Busy}";
        bool redraw = sig != _actSig;      // buttons are not replaced under the mouse
        if (redraw) { _actSig = sig; _actions.Children.Clear(); }
        void Act(string t, Brush b, Action a)
        {
            if (!redraw) return;
            var x = Theme.Button(t, b); x.Margin = new Thickness(8, 0, 0, 0); x.Click += (_, __) => a(); _actions.Children.Add(x);
        }
        bool can;
        if (_key == Convo.Class)
        {
            _title.Text = "Class chat";
            _sub.Text = !_app.ChatOn ? "Off right now" : $"{_app.Room.Count(s => s.On)} online";
            can = _app.ChatOn && _app.AllowReplies;
            _box.ToolTip = can ? null : _app.ChatOn ? "Replies are turned off" : "The class chat is off";
        }
        else if (_key == Convo.Host)
        {
            _title.Text = _app.HostName; _sub.Text = HostBusy ? "Busy, may answer later" : "Private messages"; can = true; _box.ToolTip = null;
        }
        else
        {
            var seat = other;
            string pc = _key;
            _title.Text = _app.Show(pc);
            _sub.Text = seat == null ? pc : Under(seat);
            can = c.State == "open"; _box.ToolTip = null;
            switch (c.State)
            {
                case "wants":
                    Act("Accept", Theme.Green, () => _app.Accept(pc)); Act("Decline", Theme.Line, () => _app.Decline(pc)); Act("Block", Theme.Line, () => _app.Block(pc)); break;
                case "open":
                    Act("Report", Theme.Line, () => _app.Report(pc)); Act("Block", Theme.Line, () => _app.Block(pc)); Act("End chat", Theme.Red, () => _app.End(pc)); break;
                case "asked":
                    Act("Cancel", Theme.Line, () => _app.End(pc)); break;
                case "ended":
                    if (c.Log.Count > 0) Act("Report", Theme.Line, () => _app.Report(pc));
                    if (_app.PeersOn && seat is { On: true, Busy: false }) Act("Ask again", Theme.Green, () => _app.Ask(pc));
                    Act("Delete", Theme.Line, () => _app.Remove(pc)); break;
            }
        }
        _box.IsEnabled = can; _send.IsEnabled = can && (on || _key != Convo.Class);
    }

    void DrawMap()
    {
        string sig = $"{_app.PeersOn}|" + string.Join("\n", _app.Room.Select(s => $"{s.Name}|{s.Show}|{s.X}|{s.Y}|{s.On}|{s.Busy}|{s.Host}"));
        if (sig == _mapSig) return;
        _mapSig = sig;
        if (_popup != null) _popup.IsOpen = false;
        _canvas.Children.Clear();
        if (_app.Room.Count == 0) return;
        double x0 = _app.Room.Min(s => s.X), y0 = _app.Room.Min(s => s.Y);   // no empty border
        _canvas.Width = _app.Room.Max(s => s.X) - x0 + 156;
        _canvas.Height = _app.Room.Max(s => s.Y) - y0 + 78;
        foreach (var s in _app.Room)
        {
            bool me = !s.Host && s.Name == _app.MyName;
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = Dot(s), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(new TextBlock { Text = s.Show, Foreground = Theme.Text, FontSize = 14, FontWeight = FontWeights.SemiBold, MaxWidth = 108, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(line);
            sp.Children.Add(new TextBlock { Text = me ? "You" : s.Host ? Doing(s) : s.Show == s.Name ? Doing(s) : s.Name, Foreground = Theme.Sub, FontSize = 12, Margin = new Thickness(18, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var tile = new Border
            {
                Width = 156, Height = 78, Padding = new Thickness(12, 0, 10, 0), CornerRadius = new CornerRadius(10), Child = sp,
                Background = me ? Theme.Mine : Theme.PanelHi, BorderBrush = me ? Theme.NameMe : Theme.Line,
                BorderThickness = new Thickness(me ? 2 : 1), Opacity = s.On ? 1 : 0.5, ToolTip = s.Host ? s.Show : $"{s.Show} ({s.Name})"
            };
            if (!me) { tile.Cursor = Cursors.Hand; tile.MouseLeftButtonUp += (_, __) => TileMenu(tile, s); }
            Canvas.SetLeft(tile, s.X - x0); Canvas.SetTop(tile, s.Y - y0);
            _canvas.Children.Add(tile);
        }
    }

    void TileMenu(Border tile, Seat s)
    {
        if (s.Host) { Select(Convo.Host); return; }
        var sp = new StackPanel { MinWidth = 170 };
        sp.Children.Add(new TextBlock { Text = s.Show, Foreground = Theme.Text, FontSize = 14, FontWeight = FontWeights.Bold });
        sp.Children.Add(new TextBlock { Text = Under(s), Foreground = Theme.Sub, FontSize = 12 });
        void Act(string t, Brush b, Action a)
        {
            var x = Theme.Button(t, b); x.Margin = new Thickness(0, 8, 0, 0);
            x.Click += (_, __) => { if (_popup != null) _popup.IsOpen = false; a(); };
            sp.Children.Add(x);
        }
        string state = _app.Convos.TryGetValue(s.Name, out var c) ? c.State : "";
        if (_app.Blocked.Contains(s.Name)) Act("Unblock", Theme.Line, () => _app.Unblock(s.Name));
        else if (state is "open" or "asked" or "wants") Act("Open chat", Theme.Blue, () => Select(s.Name));
        else if (!_app.PeersOn) sp.Children.Add(new TextBlock { Text = "Student chat is off.", Foreground = Theme.Sub, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) });
        else if (s.On && !s.Busy) Act("Ask to chat", Theme.Green, () => _app.Ask(s.Name));

        if (_popup != null) _popup.IsOpen = false;
        _popup = new Popup
        {
            PlacementTarget = tile, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, IsOpen = true,
            Child = new Border { Background = Theme.Bg, BorderBrush = Theme.Blue, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14), Margin = new Thickness(0, 6, 0, 0), Child = sp }
        };
    }
}
