using System.Text.Json;
using System.Text.Json.Serialization;

namespace Setu.Core;

// setu.json. Holds no secret: safe to read, share and publish.
public sealed class SetuConfig
{
    public int Port { get; set; } = Protocol.DefaultPort;
    public string? Console { get; set; }      // address of the console PC (agents)
    public string? ConsolePin { get; set; }   // identity of the console (agents); written by build.bat
    public string? Sender { get; set; }       // name shown on messages (console)

    static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static SetuConfig Load(string path)
        => JsonSerializer.Deserialize<SetuConfig>(File.ReadAllText(path), Opts) ?? new SetuConfig();

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Opts));
}
