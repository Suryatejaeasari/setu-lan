using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Setu.Ui;

// Pieces of the chat window that the console and the lab PCs share.
public static class Parts
{
    public static Border Rule(Dock d) { var b = new Border { Height = 1, Background = Theme.Line }; DockPanel.SetDock(b, d); return b; }

    public static TextBlock Head(string t) => new() { Text = t, Foreground = Theme.Sub, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 14, 0, 4) };

    public static Border Row(string name, string sub, Brush dot, int unread, bool selected, Action? click, string link = "", Action? act = null)
    {
        var d = new DockPanel();
        var mark = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = dot, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        d.Children.Add(mark);
        if (unread > 0)
        {
            var n = new Border { Background = Theme.Blue, CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 1), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = unread.ToString(), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold } };
            DockPanel.SetDock(n, Dock.Right); d.Children.Add(n);
        }
        if (act != null)
        {
            var l = new TextBlock { Text = link, Foreground = Theme.NameMe, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Padding = new Thickness(6, 6, 2, 6), Background = Brushes.Transparent };
            l.MouseLeftButtonUp += (_, e) => { e.Handled = true; act(); };
            DockPanel.SetDock(l, Dock.Right); d.Children.Add(l);
        }
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        t.Children.Add(new TextBlock { Text = name, Foreground = Theme.Text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        t.Children.Add(new TextBlock { Text = sub.ReplaceLineEndings(" "), Foreground = Theme.Sub, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        d.Children.Add(t);
        var row = new Border { Child = d, Padding = new Thickness(10, 7, 8, 7), CornerRadius = new CornerRadius(8), Background = selected ? Theme.PanelHi : Brushes.Transparent };
        if (click != null) { row.Cursor = Cursors.Hand; row.MouseLeftButtonUp += (_, __) => click(); }
        return row;
    }
}
