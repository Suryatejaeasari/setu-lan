using System.Windows;
using System.Windows.Controls;
using Setu.Core;
using Setu.Ui;

namespace Setu.ConsoleApp;

// Student chats someone chose to report. Kept until the console closes.
public sealed class ReportsWindow : Window
{
    readonly StackPanel _list = new();
    int _shown = -1;

    public ReportsWindow()
    {
        Title = "Setu - Reports"; Width = 560; Height = 560; MinWidth = 420; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Theme.StyleWindow(this);
        var root = new DockPanel { Margin = new Thickness(14) };
        var note = new TextBlock
        {
            Text = "The messages come from the PC that reported, so treat them as that student's account of what was said.",
            Foreground = Theme.Sub, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        };
        DockPanel.SetDock(note, Dock.Top); root.Children.Add(note);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });
        Content = root;
    }

    public void Show(LabServer srv)
    {
        if (srv.ReportCount == _shown) return;
        _shown = srv.ReportCount;
        _list.Children.Clear();
        for (int i = srv.Reports.Count - 1; i >= 0; i--)
        {
            var r = srv.Reports[i];
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"{r.By} reported {r.About}", Foreground = Theme.Text, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = r.At.ToString("dd MMM, HH:mm"), Foreground = Theme.Sub, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) });
            foreach (var l in r.Lines)
                sp.Children.Add(new TextBlock { Text = $"{l.From}: {l.Text}", Foreground = Theme.Text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });
            _list.Children.Add(new Border { Background = Theme.Panel, BorderBrush = Theme.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = sp });
        }
    }
}
