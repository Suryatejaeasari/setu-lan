using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Setu.Ui;

// Calm dark palette shared by the console and the agent windows.
public static class Theme
{
    static SolidColorBrush B(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex)!;
        var br = new SolidColorBrush(c);
        br.Freeze();
        return br;
    }

    public static readonly Brush Bg        = B("#1E2227");
    public static readonly Brush Panel     = B("#262B32");
    public static readonly Brush PanelHi   = B("#2E343C");
    public static readonly Brush Line      = B("#3A424B");
    public static readonly Brush Text      = B("#E6E9ED");
    public static readonly Brush Sub       = B("#9AA4AF");
    public static readonly Brush Green     = B("#2F8F5B");
    public static readonly Brush Blue      = B("#3B82C4");
    public static readonly Brush Red       = B("#C0504D");
    public static readonly Brush Mine      = B("#24507A");
    public static readonly Brush Amber     = B("#B7791F");
    public static readonly Brush NameMe    = B("#8FC2FF");
    public static readonly Brush NameOther = B("#74C69D");
    public static readonly Brush NameAdmin = B("#F0B45A");

    // Status dot colours
    public static readonly Brush DotOnline  = B("#43C06B");
    public static readonly Brush DotBusy    = B("#E0A33E");
    public static readonly Brush DotStale   = B("#8A6D3B");
    public static readonly Brush DotOffline = B("#6B7682");

    public static void StyleWindow(Window w)
    {
        w.Background = Bg;
        w.FontFamily = new FontFamily("Segoe UI");
        w.Foreground = Text;
    }

    public static TextBlock Header(string t) => new()
    {
        Text = t, Foreground = Text, FontSize = 15, FontWeight = FontWeights.Bold,
        Margin = new Thickness(2, 0, 0, 8)
    };

    public static TextBox Input() => new()
    {
        Background = PanelHi, Foreground = Text, BorderBrush = Line,
        BorderThickness = new Thickness(1), Padding = new Thickness(9, 7, 9, 7),
        FontSize = 13, CaretBrush = Text, MinHeight = 36, MaxLength = 2000, VerticalContentAlignment = VerticalAlignment.Center
    };

    // Flat, rounded button (no default WPF chrome). Background is bindable so
    // callers can recolour toggles by setting button.Background.
    public static Button Button(string text, Brush bg)
    {
        var b = new Button
        {
            Content = text, Foreground = Brushes.White, FontSize = 13,
            FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand,
            BorderThickness = new Thickness(0), Focusable = true, Background = bg
        };
        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "bd";
        bd.SetBinding(Border.BackgroundProperty,
            new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        bd.SetValue(Border.PaddingProperty, new Thickness(14, 7, 14, 7));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;
        var trig = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        trig.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "bd"));
        tpl.Triggers.Add(trig);
        b.Template = tpl;
        return b;
    }
}

// Scrollable, coloured chat transcript used in both apps.
public sealed class ChatView : Border
{
    readonly StackPanel _stack;
    readonly ScrollViewer _sv;

    // The same lines as plain text, for VS Code.
    public readonly System.Collections.Generic.List<Setu.Core.EdLine> Lines = new();
    public Action<Setu.Core.EdLine>? Added;
    public Action? Cleared;
    void Note(string from, string text, bool mine, bool info, string at)
    {
        var l = new Setu.Core.EdLine(from, text, mine, info, at);
        Lines.Add(l);
        if (Lines.Count > 500) Lines.RemoveAt(0);
        Added?.Invoke(l);
    }

    public ChatView()
    {
        Background = Theme.Panel;
        BorderBrush = Theme.Line;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        _stack = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
        _sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _stack };
        Child = _sv;
    }

    public void AddLine(string from, string text, Brush nameBrush)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3), FontSize = 13 };
        tb.Inlines.Add(new Run(from + "  ") { Foreground = nameBrush, FontWeight = FontWeights.SemiBold });
        tb.Inlines.Add(new Run(text) { Foreground = Theme.Text });
        Add(tb);
    }

    // Chat bubble: own messages on the right, others on the left with their name.
    public void Bubble(string from, string text, Brush nameBrush, bool mine, DateTime at)
    {
        var sp = new StackPanel();
        if (!mine) sp.Children.Add(new TextBlock { Text = from, Foreground = nameBrush, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(new TextBlock { Text = text, Foreground = Theme.Text, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(new TextBlock { Text = at.ToString("HH:mm"), Foreground = Theme.Sub, FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0) });
        Add(new Border
        {
            Child = sp, Background = mine ? Theme.Mine : Theme.PanelHi, CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(mine ? 60 : 0, 4, mine ? 0 : 60, 4),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left
        });
        Note(from, text, mine, false, at.ToString("HH:mm"));
    }

    public void Info(string text)
    {
        Add(new TextBlock
        {
            Text = text, Foreground = Theme.Sub, FontStyle = FontStyles.Italic,
            Margin = new Thickness(0, 3, 0, 3), FontSize = 12, TextWrapping = TextWrapping.Wrap
        });
        Note("", text, false, true, "");
    }

    // Only the newest lines stay on screen, so a long chat does not slow the window down.
    void Add(UIElement e)
    {
        _stack.Children.Add(e);
        if (_stack.Children.Count > 500) _stack.Children.RemoveAt(0);
        _sv.ScrollToEnd();
    }

    public void Clear() { _stack.Children.Clear(); Lines.Clear(); Cleared?.Invoke(); }
}
