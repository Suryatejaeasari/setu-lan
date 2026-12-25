using System;
using System.IO;

namespace Setu.Ui;

// Last-resort error reporter: writes the full exception to
// %LOCALAPPDATA%\Setu\<who>-crash.txt and (optionally) shows it.
public static class Crash
{
    public static void Dump(string who, Exception? ex, bool show)
    {
        string path = "(unknown)";
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Setu");
            Directory.CreateDirectory(dir);
            path = Path.Combine(dir, who + "-crash.txt");
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
        if (show)
        {
            try { System.Windows.MessageBox.Show((ex?.Message ?? "unknown error") + "\n\nDetails saved to:\n" + path, "Setu error"); }
            catch { }
        }
    }
}
