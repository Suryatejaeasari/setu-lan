using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Setu.Core;
using Setu.Ui;

namespace Setu.ConsoleApp;

// All of the console's chats in one window, in the same design as on the lab PCs.
// Student-to-student chats are not here: the console does not show them.
sealed class ChatsWindow : Window
{
    public const string Class = "#class";

    readonly ConsoleWindow _app;
    string _key = Class, _listSig = "", _actSig = "";
    readonly StackPanel _list = new();
    readonly TextBox _find = Theme.Input();
    readonly TextBlock _title = new() { FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Theme.Text, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _sub = new() { FontSize = 12, Foreground = Theme.Sub, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _viewHost = new() { Padding = new Thickness(6, 0, 6, 0) };
    readonly TextBox _box = Theme.Input();
    readonly Button _send = Theme.Button("Send", Theme.Green);

    public string Current => _key;

    public ChatsWindow(ConsoleWindow app)
    {
        _app = app;
        Title = "Setu - Chats"; Width = 900; Height = 620; MinWidth = 640; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Theme.StyleWindow(this);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var side = new DockPanel();
        var search = new StackPanel { Margin = new Thickness(12, 12, 12, 4) };
        search.Children.Add(new TextBlock { Text = "Find a PC or name", Foreground = Theme.Sub, FontSize = 11, Margin = new Thickness(2, 0, 0, 4) });
        search.Children.Add(_find);
        DockPanel.SetDock(search, Dock.Top); side.Children.Add(search);
        side.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list, Padding = new Thickness(8, 4, 8, 8) });
        root.Children.Add(new Border { BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 0, 1, 0), Child = side });

        var right = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(18, 12, 16, 12) };
        DockPanel.SetDock(_actions, Dock.Right); head.Children.Add(_actions);
        var titles = new StackPanel(); titles.Children.Add(_title); titles.Children.Add(_sub);
        head.Children.Add(titles);
        DockPanel.SetDock(head, Dock.Top); right.Children.Add(head);
        right.Children.Add(Parts.Rule(Dock.Top));
        var input = new DockPanel { Margin = new Thickness(14, 10, 14, 14) };
        _send.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(_send, Dock.Right); input.Children.Add(_send); input.Children.Add(_box);
        DockPanel.SetDock(input, Dock.Bottom); right.Children.Add(input);
        right.Children.Add(Parts.Rule(Dock.Bottom));
        right.Children.Add(_viewHost);
        Grid.SetColumn(right, 1); root.Children.Add(right);
        Content = root;

        _send.Click += (_, __) => Fire();
        _box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Fire(); } };
        _find.TextChanged += (_, __) => Refresh();
        Activated += (_, __) => { _app.Seen(_key); Refresh(); };
        Closing += (_, e) => { e.Cancel = true; Hide(); };   // ends with the console itself
        Refresh();
    }

    public bool IsLookingAt(string key) => IsVisible && IsActive && WindowState != WindowState.Minimized && _key == key;

    public void Front()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void Select(string key)
    {
        Switch(key);
        if (IsActive) _app.Seen(key);
        Refresh();
        _box.Focus();
    }

    // A half-typed message must never end up in another chat.
    void Switch(string key) { if (key != _key) { _key = key; _box.Clear(); } }

    void Fire()
    {
        var t = _box.Text.Trim();
        if (t.Length == 0 || !_box.IsEnabled) return;
        _box.Clear();
        _app.SendText(_key, t);
    }

    public void Refresh()
    {
        var srv = _app.Srv;
        if (_key != Class && !srv.Pcs.ContainsKey(_key)) Switch(Class);
        string find = _find.Text.Trim();
        var pcs = srv.Pcs.Values
            .Select(p => (Pc: p, Name: p.Disp(srv.AllowNaming), On: srv.IsLinked(p), Busy: LabServer.IsBusy(p), Chat: _app.Convos.TryGetValue(p.Name, out var c) ? c : null))
            .Where(p => find.Length == 0 || p.Name.Contains(find, StringComparison.OrdinalIgnoreCase) || p.Pc.Name.Contains(find, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var cls = _app.Chat(Class);

        string sig = $"{_key}|{srv.ChatOn}|{cls.New}|{cls.Last}\n" + string.Join("\n", pcs.Select(p => $"{p.Pc.Name}|{p.Name}|{p.On}|{p.Busy}|{p.Chat?.New}|{p.Chat?.Last}"));
        if (sig != _listSig)
        {
            _listSig = sig;
            _list.Children.Clear();
            _list.Children.Add(Parts.Row("Class chat", !srv.ChatOn ? "Off" : cls.Last.Length > 0 ? cls.Last : "Everyone in the lab",
                srv.ChatOn ? Theme.DotOnline : Theme.DotOffline, cls.New, _key == Class, () => Select(Class)));
            void Section(string title, Func<(Pc Pc, string Name, bool On, bool Busy, ConsoleWindow.Convo? Chat), bool> which)
            {
                var some = pcs.Where(which).ToList();
                if (some.Count == 0) return;
                _list.Children.Add(Parts.Head(title));
                foreach (var p in some)
                    _list.Children.Add(Parts.Row(p.Name, p.Chat?.Last.Length > 0 ? p.Chat.Last : p.Name == p.Pc.Name ? (p.Busy ? "Busy" : p.On ? "Online" : "Offline") : p.Pc.Name,
                        p.Busy ? Theme.DotBusy : p.On ? Theme.DotOnline : Theme.DotOffline, p.Chat?.New ?? 0, _key == p.Pc.Name, () => Select(p.Pc.Name)));
            }
            Section("Your chats", p => p.Chat?.Last.Length > 0);
            Section("Online", p => p.On && !(p.Chat?.Last.Length > 0));
            Section("Offline", p => !p.On && !(p.Chat?.Last.Length > 0));
        }

        var view = _app.Chat(_key).View;
        if (_viewHost.Child != view) _viewHost.Child = view;
        // the switch goes back to off by itself, so a later "busy" is respected again
        _app.NotifyAnyway.RemoveWhere(n => !srv.Pcs.TryGetValue(n, out var q) || srv.IsLinked(q) && !LabServer.IsBusy(q));
        bool busy = srv.Pcs.TryGetValue(_key, out var cur) && LabServer.IsBusy(cur), loud = _app.NotifyAnyway.Contains(_key);
        string act = $"{_key}|{srv.ChatOn}|{srv.AllowReplies}|{busy}|{loud}";
        bool redraw = act != _actSig;
        if (redraw) { _actSig = act; _actions.Children.Clear(); }
        void Act(string t, Brush b, Action a)
        {
            if (!redraw) return;
            var x = Theme.Button(t, b); x.Margin = new Thickness(8, 0, 0, 0); x.Click += (_, __) => a(); _actions.Children.Add(x);
        }
        bool can = true;
        if (_key == Class)
        {
            _title.Text = "Class chat";
            _sub.Text = srv.ChatOn ? $"{srv.Pcs.Values.Count(srv.IsLinked)} PCs online" : "Off. Turn it on to write to everyone.";
            can = srv.ChatOn;
            if (srv.ChatOn) Act(srv.AllowReplies ? "Replies: ON" : "Replies: OFF", srv.AllowReplies ? Theme.Green : Theme.Line, _app.ToggleReplies);
            Act(srv.ChatOn ? "Turn off" : "Turn on", srv.ChatOn ? Theme.Line : Theme.Green, _app.ToggleChat);
        }
        else
        {
            var pc = srv.Pcs[_key];
            string name = pc.Disp(srv.AllowNaming), state = LabServer.IsBusy(pc) ? "busy" : srv.IsLinked(pc) ? "online" : "offline";
            _title.Text = name;
            _sub.Text = name == pc.Name ? char.ToUpper(state[0]) + state[1..] : $"{pc.Name}, {state}";
            if (busy)
            {
                _sub.Text += loud ? ". Your messages show a notification" : ". Your messages arrive silently";
                Act(loud ? "Notify anyway: ON" : "Notify anyway: OFF", loud ? Theme.Green : Theme.Line, () =>
                {
                    if (!_app.NotifyAnyway.Remove(pc.Name)) _app.NotifyAnyway.Add(pc.Name);
                    Refresh();
                });
            }
            Act("Send notification", Theme.Line, () => _app.MessageOne(pc.Name));
        }
        _box.IsEnabled = _send.IsEnabled = can;
    }
}
