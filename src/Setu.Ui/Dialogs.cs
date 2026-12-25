using System;
using System.Windows;
using System.Windows.Controls;

namespace Setu.Ui;

// Minimal dark-themed modal text prompt. Returns null on cancel.
public static class Prompt
{
    public static string? Ask(string message, string def = "")
    {
        var w = new Window
        {
            Width = 360, SizeToContent = SizeToContent.Height, Title = "Setu",
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.NoResize
        };
        Theme.StyleWindow(w);
        var g = new StackPanel { Margin = new Thickness(16) };
        g.Children.Add(new TextBlock { Text = message, Foreground = Theme.Text, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
        var box = Theme.Input(); box.Text = def; g.Children.Add(box);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = Theme.Button("OK", Theme.Green);
        var cancel = Theme.Button("Cancel", Theme.Line);
        cancel.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(cancel); row.Children.Add(ok);
        g.Children.Add(row);
        w.Content = g;

        string? result = null;
        ok.Click += (_, __) => { result = box.Text; w.DialogResult = true; };
        cancel.Click += (_, __) => { w.DialogResult = false; };
        box.Loaded += (_, __) => { box.Focus(); box.SelectAll(); };
        w.ShowDialog();
        return result;
    }
}
