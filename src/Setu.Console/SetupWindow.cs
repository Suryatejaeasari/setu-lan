using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Setu.Core;
using Setu.Ui;

namespace Setu.ConsoleApp;

// Saves the installer that makes a lab PC trust this console.
sealed class SetupWindow : Window
{
    readonly ConsoleWindow _con;
    readonly TextBox _address = Theme.Input();
    readonly TextBlock _result = Say("", 13);
    readonly Button _save = Theme.Button("Save the installer", Theme.Green);

    static TextBlock Say(string t, double size) => new() { Text = t, FontSize = size, Foreground = Theme.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };

    public SetupWindow(ConsoleWindow con)
    {
        _con = con;
        Title = "Setu - Set up lab PCs"; Width = 520; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Theme.StyleWindow(this);

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(Theme.Header("Set up lab PCs"));
        root.Children.Add(Say("1.  Save the installer to a USB stick or a shared folder. It is made for this console: the PCs you install it on trust only this one.\n\n"
            + "2.  Run it on each lab PC. Try one PC first.\n\n"
            + "3.  Click \"New PCs waiting\" here, compare the ID with the one on that PC, and approve it.", 13));
        var label = Say("Address of this PC", 13); label.FontWeight = FontWeights.SemiBold; label.Margin = new Thickness(0, 6, 0, 4);
        root.Children.Add(label);
        _address.Text = con.LabAddress != "" ? con.LabAddress : LabInstaller.MyAddress();
        root.Children.Add(_address);
        var hint = Say(_address.Text == "" ? "Setu could not find the address of this PC. Is it connected to the lab network?"
            : "Change it only if the lab PCs reach this PC at another address. If it changes later, they search the network for this console.", 12);
        hint.Foreground = Theme.Sub; hint.Margin = new Thickness(0, 6, 0, 12);
        root.Children.Add(hint);
        _save.HorizontalAlignment = HorizontalAlignment.Left; _save.Margin = new Thickness(0, 0, 0, 10);
        _save.Click += async (_, __) => await Save();
        root.Children.Add(_save);
        root.Children.Add(_result);
        Content = root;
    }

    async Task Save()
    {
        string ip = _address.Text.Trim();
        if (!LabInstaller.IsAddress(ip)) { Tell("That is not an address. Use an IPv4 address such as 192.168.0.10, or the name of this PC.", false); return; }
        var d = new Microsoft.Win32.SaveFileDialog { FileName = "Setu-Agent.msi", Filter = "Windows installer|*.msi", DefaultExt = ".msi", Title = "Save the installer for the lab PCs" };
        if (d.ShowDialog(this) != true) return;
        _save.IsEnabled = false;
        Tell("Making the installer...", true);
        try
        {
            if ((_con.LabMsi == "" || ip != _con.LabAddress) && !await _con.LoadPackage(ip)) { Tell(_con.UpdateProblem, false); return; }
            string from = _con.LabMsi;
            await Task.Run(() => File.Copy(from, d.FileName, true));
            Tell("Saved: " + d.FileName, true);
        }
        catch (Exception ex) { Tell("The installer could not be saved: " + ex.Message, false); }
        finally { _save.IsEnabled = true; }
    }

    void Tell(string t, bool good) { _result.Text = t; _result.Foreground = good ? Theme.NameOther : Theme.NameAdmin; }
}
