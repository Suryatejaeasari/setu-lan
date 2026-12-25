using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Setu.Core;
using Setu.Ui;

namespace Setu.ConsoleApp;

// Sends the new version to one PC, or to all of them.
sealed class UpdatesWindow : Window
{
    readonly ConsoleWindow _con;
    readonly StackPanel _list = new();
    readonly TextBlock _head = Theme.Header(""), _info = new() { Foreground = Theme.Sub, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    readonly Button _all = Theme.Button("Update all", Theme.Green);
    readonly Dictionary<string, (TextBlock Text, Button Go)> _rows = new();
    string _shown = "?";

    public UpdatesWindow(ConsoleWindow con)
    {
        _con = con;
        Title = "Setu - Updates"; Width = 600; Height = 560; MinWidth = 480; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Theme.StyleWindow(this);

        var root = new DockPanel { Margin = new Thickness(14) };
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(_head); head.Children.Add(_info);
        DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

        _all.HorizontalAlignment = HorizontalAlignment.Right; _all.Margin = new Thickness(0, 10, 0, 0);
        _all.Click += (_, __) => All();
        DockPanel.SetDock(_all, Dock.Bottom); root.Children.Add(_all);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });
        Content = root;
    }

    LabServer Srv => _con.Srv;

    void All()
    {
        var todo = Srv.Pcs.Values.Where(p => !Srv.IsCurrent(p) && !Srv.IsOrdered(p) && !Srv.NeedsVisit(p)).Select(p => p.Name).ToArray();
        if (todo.Length == 0) return;
        if (MessageBox.Show($"Update {todo.Length} PC(s) to Setu {Srv.Package!.Version}?\n\nSetu closes on each PC for a moment and the open chats there are deleted. PCs that are off are updated when they are next on.",
            "Setu", MessageBoxButton.YesNo) == MessageBoxResult.Yes) Srv.OrderUpdate(todo);
    }

    void Click(string name)
    {
        if (!Srv.Pcs.TryGetValue(name, out var pc)) return;
        if (Srv.IsOrdered(pc)) Srv.CancelUpdate(name); else Srv.OrderUpdate(name);
    }

    public void Refresh()
    {
        var p = Srv.Package;
        _head.Text = p == null ? "Updates" : $"Setu {p.Version} for the lab PCs";
        _info.Text = p != null ? "Try one PC first. Setu closes there for a moment, and the open chats on that PC are deleted."
            : _con.UpdateProblem != "" ? _con.UpdateProblem : "Reading the installer...";
        var pcs = Srv.Pcs.Values.OrderBy(x => x.Disp(Srv.AllowNaming), StringComparer.OrdinalIgnoreCase).ToList();
        _all.IsEnabled = p != null && pcs.Any(x => !Srv.IsCurrent(x) && !Srv.IsOrdered(x) && !Srv.NeedsVisit(x));

        // rebuild only when the list of PCs changed, so buttons do not move under the mouse
        string now = string.Join("|", pcs.Select(x => x.Name + "/" + x.Disp(Srv.AllowNaming)));
        if (now != _shown)
        {
            _shown = now; _rows.Clear(); _list.Children.Clear();
            foreach (var pc in pcs) AddRow(pc);
        }
        foreach (var pc in pcs)
        {
            var (text, go) = _rows[pc.Name];
            bool ordered = Srv.IsOrdered(pc);
            string state = Srv.UpdateText(pc);
            text.Text = $"Setu {pc.Ver ?? (Srv.IsLinked(pc) ? "older than 1.6" : "version unknown")}" + (state == "" ? "" : "  -  " + state);
            text.Foreground = state.StartsWith("Failed") || state.StartsWith("No answer") || Srv.NeedsVisit(pc) ? Theme.NameAdmin : Srv.IsCurrent(pc) ? Theme.NameOther : Theme.Sub;
            bool installing = state == "Installing";
            go.Content = ordered && !installing ? (state.StartsWith("No answer") ? "Clear" : "Cancel") : "Update";
            go.Background = ordered ? Theme.Line : Theme.Blue;
            go.Visibility = p == null || Srv.IsCurrent(pc) || Srv.NeedsVisit(pc) || installing ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    void AddRow(Pc pc)
    {
        var row = new DockPanel { Margin = new Thickness(12, 9, 12, 9) };
        var go = Theme.Button("Update", Theme.Blue);
        go.VerticalAlignment = VerticalAlignment.Center; go.Margin = new Thickness(8, 0, 0, 0);
        go.Click += (_, __) => Click(pc.Name);
        DockPanel.SetDock(go, Dock.Right); row.Children.Add(go);
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        string show = pc.Disp(Srv.AllowNaming);
        t.Children.Add(new TextBlock { Text = show == pc.Name ? show : $"{show}  ({pc.Name})", Foreground = Theme.Text, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var sub = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        t.Children.Add(sub); row.Children.Add(t);
        _rows[pc.Name] = (sub, go);
        _list.Children.Add(new Border { Background = Theme.Panel, BorderBrush = Theme.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 6), Child = row });
    }
}
