using System.Text.Json;
using System.Text.Json.Serialization;

namespace Setu.Core;

// One message type carries every exchange over one long-lived TLS connection.
//   console -> agent : challenge (first), wait (not approved yet), state, room, push, nick, ack, pong, bye
//   agent -> console : hello (once), stat (heartbeat), chat, dm, peer, busy, report, nick, seen
//   both ways        : code (live code sharing between VS Code windows)
// The update service on each PC has its own connection:
//   service -> console : updater (once), stat, get, upd
//   console -> service : challenge, offer, part, ack, pong
public sealed class Msg
{
    public string Kind { get; set; } = "";

    // ---- agent -> console (report) ----
    public string? Name { get; set; }   // computer name
    public double Cpu { get; set; }     // 0..100
    public double Ram { get; set; }     // 0..100 (% used)
    public long Up { get; set; }        // seconds since boot
    public string? Mac { get; set; }
    public string? Os { get; set; }
    public string? Nick { get; set; }   // self-chosen name (if allowed)
    public string? ChatText { get; set; } // group-chat line the agent is sending
    public string? DmText { get; set; }   // private-chat line the agent is sending
    public long CSeq { get; set; }      // last group seq the agent already has
    public long DSeq { get; set; }      // last DM seq the agent already has

    // ---- console -> agent (resp) ----
    public List<NotifyItem>? Notify { get; set; }
    public bool ChatOn { get; set; }
    public bool AllowReplies { get; set; }
    public bool AllowNaming { get; set; }
    public List<ChatLine>? Chat { get; set; }  // group-chat delta
    public List<ChatLine>? Dm { get; set; }    // private-chat delta for this PC

    // ---- persistent link ----
    public string? Epoch { get; set; }  // changes when the console restarts
    public string? Id { get; set; }     // unique id of a chat/dm, echoed in its ack
    public bool Ok { get; set; }        // ack: false = the console refused the message
    public long NSeq { get; set; }      // highest notification already shown

    // ---- student to student ----
    public string? Run { get; set; }       // new every time the agent starts
    public bool PeersOn { get; set; }      // state: student chat is allowed
    public string? Host { get; set; }      // state: name of the person running Setu
    public string? To { get; set; }        // computer name of the other student
    public string? What { get; set; }      // peer: ask, accept, decline, end, text, block, unblock
    public string? Text { get; set; }
    public bool Busy { get; set; }
    public long PSeq { get; set; }         // highest peer event already received
    public List<PeerEvent>? Events { get; set; }
    public List<ChatLine>? Lines { get; set; }   // report
    public List<Seat>? Room { get; set; }

    // ---- proof of identity (hello) ----
    public string? Key { get; set; }    // the PC's public key
    public string? Sig { get; set; }    // signature over the console's challenge

    // ---- updates (Id = the order, What = installing/failed) ----
    public string? Ver { get; set; }    // hello/updater: installed version. offer: new version
    public long Size { get; set; }
    public string? Sha { get; set; }    // SHA-256 of the whole installer
    public long At { get; set; }        // get/part: position in the installer
    public byte[]? Data { get; set; }
}

public sealed class NotifyItem
{
    public long Seq { get; set; }
    public string From { get; set; } = "";
    public string Text { get; set; } = "";
}

// What one student did, delivered to the other. What: ask, accept, decline, end, text.
public sealed class PeerEvent
{
    public long Seq { get; set; }
    public string From { get; set; } = "";   // computer name
    public string What { get; set; } = "";
    public string? Text { get; set; }
}

// One PC on the lab map. Deliberately nothing technical: no IP, MAC, CPU or RAM.
public sealed class Seat
{
    public string Name { get; set; } = "";   // computer name
    public string Show { get; set; } = "";   // chosen name
    public double X { get; set; }
    public double Y { get; set; }
    public bool On { get; set; }
    public bool Busy { get; set; }
    public bool Host { get; set; }
}

public sealed class ChatLine
{
    public long Seq { get; set; }
    public string From { get; set; } = "";   // display name of the author
    public string Text { get; set; } = "";
    public string Owner { get; set; } = "";  // author's computer name ("" = the console/admin)
    public bool Loud { get; set; }           // private message from the console: notify even a busy PC
}

public static class Protocol
{
    public const int DefaultPort = 50600;
    public const int HeartbeatMs = 5000;     // agent status report
    public const int DeadAfterMs = 16000;    // silence that means the other side is gone
    public const int MaxText = 2000;         // characters in one message
    public const int MaxLine = 1 << 20;      // bytes in one packet
    public const int MaxLineNew = 1 << 14;   // the same, from a PC that is not approved
    public const int MaxName = 63;
    public const int MaxNick = 24;
    public const int ReportLines = 30;
    public const int Batch = 25;             // chat lines per packet
    public const int History = 500;          // chat lines kept in memory

    public const string HostKey = "#host";   // "the console" where a computer name is expected
    // Packed twice as JSON it must still fit in one packet.
    internal static bool CodeFits(string s) => s.Length <= 900_000 && JsonSerializer.Serialize(s).Length < 1_000_000;

    public const int PartBytes = 128 * 1024;            // one piece of an installer
    public const long MaxPackage = 500L * 1024 * 1024;

    // The version this copy of Setu was built as (set in build.bat).
    public static readonly string AppVersion = typeof(Protocol).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public static Version Ver(string? v) => Version.TryParse(v, out var x) ? new Version(x.Major, x.Minor, Math.Max(0, x.Build)) : new Version(0, 0, 0);

    static readonly JsonSerializerOptions J = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    internal static string Pack(Msg m) => JsonSerializer.Serialize(m, J);

    // null = not a valid message
    internal static Msg? Unpack(string line)
    {
        try { return JsonSerializer.Deserialize<Msg>(line, J); } catch (JsonException) { return null; }
    }
}
