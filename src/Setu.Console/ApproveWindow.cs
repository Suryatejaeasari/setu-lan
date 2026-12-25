using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Setu.Core;
using Setu.Ui;

namespace Setu.ConsoleApp;

// Lists PCs that want to join. Nothing from them is accepted before approval.
public sealed class ApproveWindow : Window
{
    readonly LabServer _srv;
    readonly StackPanel _list = new();
    readonly Button _all;
    string _shown = "?";

    public ApproveWindow(LabServer srv)
    {
        _srv = srv;
        Title = "Setu - New PCs"; Width = 560; Height = 460; MinWidth = 460; MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Theme.StyleWindow(this);

        var root = new DockPanel { Margin = new Thickness(14) };
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(Theme.Header("New PCs waiting for approval"));
        head.Children.Add(new TextBlock
        {
            Text = "The ID must match the one on that PC (tray icon > Open Setu).",
            Foreground = Theme.Sub, FontSize = 12, TextWrapping = TextWrapping.Wrap
        });
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        _all = Theme.Button("Approve all", Theme.Green);
        _all.HorizontalAlignment = HorizontalAlignment.Right;
        _all.Margin = new Thickness(0, 10, 0, 0);
        _all.Click += (_, __) => _srv.ApproveAll();
        DockPanel.SetDock(_all, Dock.Bottom);
        root.Children.Add(_all);

        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });
        Content = root;
    }

    public void Show(IReadOnlyList<WaitingPc> waiting)
    {
        // rebuild only when the list really changed, so buttons do not move under the mouse
        string now = string.Join("|", waiting.Select(w => w.Print + w.Name + w.Suspicious));
        if (now == _shown) return;
        _shown = now;
        _list.Children.Clear();
        _all.IsEnabled = waiting.Any(w => !w.Suspicious);
        if (waiting.Count == 0)
            _list.Children.Add(new TextBlock { Text = "No PCs are waiting.", Foreground = Theme.Sub, FontSize = 13 });

        foreach (var w in waiting)
        {
            var row = new DockPanel { Margin = new Thickness(12, 10, 12, 10) };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var no = Theme.Button("Refuse", Theme.Line);
            no.Margin = new Thickness(8, 0, 8, 0);
            no.Click += (_, __) => _srv.RefusePc(w.Print);
            var yes = Theme.Button("Approve", Theme.Green);
            yes.Click += (_, __) => _srv.Approve(w.Print, w.Name);
            btns.Children.Add(no); btns.Children.Add(yes);
            DockPanel.SetDock(btns, Dock.Right);
            row.Children.Add(btns);

            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = w.Name, Foreground = Theme.Text, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = $"{w.Ip}    ID {w.Code}", Foreground = Theme.Sub, FontSize = 12 });
            if (w.Suspicious)
                info.Children.Add(new TextBlock
                {
                    Text = "This name was approved before with a different ID. Normal after a Windows reinstall or for a new Windows user on that PC. Otherwise it may be another PC pretending: check the ID.",
                    Foreground = Theme.NameAdmin, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
                });
            row.Children.Add(info);

            _list.Children.Add(new Border
            {
                Background = Theme.Panel, BorderBrush = w.Suspicious ? Theme.Amber : Theme.Line, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 8), Child = row
            });
        }
    }
}
