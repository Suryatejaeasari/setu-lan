using System.Text.Json;
using Microsoft.Win32;
using System.Text.Json.Serialization;

namespace Setu.Core;

// setu.json, and on lab PCs the console written to the registry by the installer.
// Holds no secret: safe to read, share and publish.
public sealed class SetuConfig
{
    public int Port { get; set; } = Protocol.DefaultPort;
    public string? Console { get; set; }      // address of the console PC (agents)
    public string? ConsolePin { get; set; }   // identity of the console (agents)
    public string? Sender { get; set; }       // name shown on messages (console)

    static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static SetuConfig Load(string path)
        => JsonSerializer.Deserialize<SetuConfig>(File.ReadAllText(path), Opts) ?? new SetuConfig();

    // Lab PCs: which console to trust. Only administrators can write there, like in Program Files.
    public static SetuConfig LoadInstalled(string path)
    {
        var c = Load(path);
        if (!OperatingSystem.IsWindows()) return c;
        using var k = Registry.LocalMachine.OpenSubKey(@"Software\Setu");
        if (k?.GetValue("ConsolePin") is string pin && pin.Trim() != "")
        {
            c.ConsolePin = pin.Trim();
            if (k.GetValue("ConsoleAddress") is string ip && ip.Trim() != "") c.Console = ip.Trim();
        }
        return c;
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Opts));
}
