using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Setu.Ui;

namespace Setu.ConsoleApp;

// Add PC: install Setu on a new PC, or only place a tile for one.
sealed class AddPcWindow : Window
{
    public AddPcWindow(Window owner, Action setup, Action tile)
    {
        Owner = owner;
        Title = "Setu - Add PC"; Width = 420; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Theme.StyleWindow(this);

        var root = new StackPanel { Margin = new Thickness(18, 18, 18, 4) };
        void Choice(string name, string about, Brush color, Action run)
        {
            var b = Theme.Button(name, color);
            b.Click += (_, __) => { Close(); run(); };
            root.Children.Add(b);
            root.Children.Add(new TextBlock { Text = about, Foreground = Theme.Sub, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 16) });
        }
        Choice("Set up a new PC", "Save the installer that connects a PC to this console.", Theme.Blue, setup);
        Choice("Add a tile only", "Place a PC on the map before Setu is installed on it.", Theme.Line, tile);
        Content = root;
    }
}
