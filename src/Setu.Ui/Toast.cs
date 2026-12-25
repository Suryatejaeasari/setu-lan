using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Setu.Ui;

// Bottom-right notification, stacks with its siblings, auto-dismisses.
public sealed class ToastWindow : Window
{
    readonly List<ToastWindow> _siblings;
    DispatcherTimer? _timer;
    bool _gone;
    readonly int _seconds;

    public ToastWindow(string title, string text, List<ToastWindow> siblings, Action? open = null, string? hint = null,
        int seconds = 8, params (string Text, Brush Color, Action Do)[] buttons)
    {
        _siblings = siblings;
        _seconds = seconds;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; Topmost = true; ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height; Width = 360; ShowActivated = false;

        var card = new Border
        {
            Background = (Brush)new BrushConverter().ConvertFromString("#20262E")!,
            BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Margin = new Thickness(8)
        };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var accent = new Border { Background = Theme.Blue, Width = 5, CornerRadius = new CornerRadius(10, 0, 0, 10) };
        Grid.SetColumn(accent, 0); row.Children.Add(accent);
        var sp = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
        sp.Children.Add(new TextBlock { Text = title, Foreground = Theme.Sub, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
        sp.Children.Add(new TextBlock { Text = text, Foreground = Theme.Text, FontSize = 14, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, MaxHeight = open == null ? double.PositiveInfinity : 60, TextTrimming = TextTrimming.CharacterEllipsis });
        if (hint != null) sp.Children.Add(new TextBlock { Text = hint, Foreground = Theme.NameMe, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });
        if (buttons.Length > 0)
        {
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var x in buttons)
            {
                var b = Theme.Button(x.Text, x.Color);
                b.Margin = new Thickness(0, 0, 8, 0);
                b.Click += (_, __) => { Dismiss(); x.Do(); };
                bar.Children.Add(b);
            }
            sp.Children.Add(bar);
        }
        Grid.SetColumn(sp, 1); row.Children.Add(sp);
        card.Child = row; Content = card;

        if (open != null) Cursor = Cursors.Hand;
        MouseLeftButtonUp += (_, __) => { Dismiss(); open?.Invoke(); };
    }

    public void ShowStacked()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 8; Top = wa.Bottom - 120;
        Show();
        UpdateLayout();
        Reflow(_siblings);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_seconds) };
        _timer.Tick += (_, __) => Dismiss();
        _timer.Start();
    }

    static void Reflow(List<ToastWindow> list)
    {
        var wa = SystemParameters.WorkArea;
        double y = wa.Bottom - 8;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var t = list[i];
            t.Left = wa.Right - t.Width - 8;
            y -= t.ActualHeight;
            t.Top = y;
            y -= 4;
        }
    }

    public void Dismiss()
    {
        if (_gone) return;
        _gone = true;
        _timer?.Stop();
        _siblings.Remove(this);
        Close();
        Reflow(_siblings);
    }
}
