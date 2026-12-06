using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Look → Size (Panel | Full) per dial, and "All dials" for every dial of the user's own plugins at once.
/// Shared contract with Discord Control (keep it the same there):
/// - %APPDATA%\StanDeck\dial-size.json holds {"size":"panel"|"full","at":unix ms}; "All dials" writes it.
/// - A dial stores "size" and "sizeAt" (unix ms, as a string) when Panel or Full is picked on that dial.
/// - A dial's size: the file's when the file exists and the dial has no own choice or chose before the file
///   was written; otherwise its own; Panel by default.
/// Linked into Volume &amp; Launcher, Better Spotify Dial, PlayStation 5 for OBS and F1 Race Control.
/// </summary>
internal static class DialSize
{
    public const string Key = "size", AtKey = "sizeAt", AllKey = "sizeAll";

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanDeck", "dial-size.json");

    private static readonly object Lock = new();
    private static DateTime _stamp = DateTime.MinValue, _checkedAt = DateTime.MinValue;
    private static (string Size, long At)? _shared;

    /// <summary>"panel" or "full" for a dial with these settings.</summary>
    public static string Effective(JsonObject? settings)
    {
        var own = settings?[Key] is JsonValue v && v.TryGetValue<string>(out var s) && s is "panel" or "full" ? s : null;
        long ownAt = settings?[AtKey] is JsonValue a && a.TryGetValue<string>(out var t) && long.TryParse(t, out var n) ? n : 0;
        var shared = Shared();
        if (shared is { } f && (own == null || f.At > ownAt)) return f.Size;
        return own ?? "panel";
    }

    public static bool IsPanel(JsonObject? settings) => Effective(settings) != "full";

    /// <summary>"All dials": every dial of every plugin takes this size, until one dial is changed on its own.</summary>
    public static void SetAll(string size)
    {
        size = size == "full" ? "full" : "panel";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var json = new JsonObject { ["size"] = size, ["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            File.WriteAllText(FilePath, json.ToJsonString());
        }
        catch { }
        lock (Lock) _checkedAt = DateTime.MinValue; // read it again right away
        Refresh();
    }

    /// <summary>Goes up each time the shared file changed (by this plugin or another one): re-render all dials then.</summary>
    public static int Version { get; private set; }

    /// <summary>Looks at the shared file, no more than every 2 s; call it from the plugin's timer.</summary>
    public static void Refresh()
    {
        lock (Lock)
        {
            if (DateTime.UtcNow - _checkedAt < TimeSpan.FromSeconds(2)) return;
            _checkedAt = DateTime.UtcNow;
            var stamp = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue;
            if (stamp == _stamp) return;
            _stamp = stamp;
            _shared = Read();
            Version++;
        }
    }

    private static (string Size, long At)? Shared()
    {
        Refresh();
        lock (Lock) return _shared;
    }

    private static (string Size, long At)? Read()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var o = JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject;
            var size = (string?)o?["size"];
            if (size is not ("panel" or "full")) return null;
            long at = o?["at"] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
            return (size, at);
        }
        catch { return null; }
    }
}
