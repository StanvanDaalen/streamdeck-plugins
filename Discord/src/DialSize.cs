using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DiscordControl;

/// <summary>
/// Look → Size (Panel | Full) per dial, and "Same size on" this page, this profile or everywhere, for the dials of the
/// user's own plugins at once. Shared contract with Discord Control (keep it the same there):
/// - %APPDATA%\StanDeck\dial-size.json holds {"size","at"} (the last "everywhere", unix ms) and "scoped": a list of
///   {"size","at","scope":"page"|"profile"|"everywhere","profile","page"}, newest last.
/// - A dial stores "size" and "sizeAt" (unix ms, as a string) when Panel or Full is picked on that dial, and a
///   "dialId" of its own: Stream Deck saves it in the profile's files (ProfilesV3), which is how a dial finds out
///   on which page and in which profile it is (Stream Deck itself never tells a plugin).
/// - A dial's size: the newest entry that is about this dial and newer than the dial's own choice; otherwise its
///   own; Panel by default.
/// - "Same look on": an entry may also carry "look", the rest of the look in shared words (see <see cref="Shared"/>):
///   "style" picture|player|classic, "ring" app|off|#RRGGBB, "glow" off|white|app|#RRGGBB, "glowLevel" (number),
///   "accentPlay", "accentTimeline", "accentLogo" (true|false). Each plugin takes what it has, once per entry
///   (<see cref="TakeLook"/>; the dial keeps "lookSyncAt"), and writes it into the dial's own settings, so a later
///   change on one dial simply wins.
/// Same file as in Volume &amp; Launcher (VolumeLauncher/src/DialSize.cs), also used by Scarlett Switch, Better Spotify Dial, Console for OBS and F1 Race Control.
/// </summary>
internal static class DialSize
{
    public const string Key = "size", AtKey = "sizeAt", AllKey = "sizeAll", ScopeKey = "sizeScope", IdKey = "dialId";

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanDeck", "dial-size.json");

    private static readonly string ProfilesRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "ProfilesV3");

    private sealed record Entry(string Size, long At, string Scope, string? Profile, string? Page, JsonObject? Look = null);

    /// <summary>The words of the shared look; anything else in a "look" is ignored.</summary>
    public static readonly string[] Shared = { "style", "ring", "glow", "glowLevel", "accentPlay", "accentTimeline", "accentLogo" };
    public const string LookSyncKey = "lookSyncAt";

    private static readonly object Lock = new();
    private static DateTime _stamp = DateTime.MinValue, _checkedAt = DateTime.MinValue;
    private static List<Entry> _entries = new();

    /// <summary>Gives a dial its own "dialId" when it has none; true when the settings changed (save them with setSettings).</summary>
    public static bool EnsureId(JsonObject settings)
    {
        if (settings[IdKey] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0) return false;
        settings[IdKey] = Guid.NewGuid().ToString("N");
        return true;
    }

    /// <summary>"panel" or "full" for a dial with these settings.</summary>
    public static string Effective(JsonObject? settings)
    {
        var own = settings?[Key] is JsonValue v && v.TryGetValue<string>(out var s) && s is "panel" or "full" ? s : null;
        long ownAt = settings?[AtKey] is JsonValue a && a.TryGetValue<string>(out var t) && long.TryParse(t, out var n) ? n : 0;
        var id = settings?[IdKey] is JsonValue iv && iv.TryGetValue<string>(out var i) ? i : null;
        List<Entry> entries;
        Refresh();
        lock (Lock) entries = _entries;
        for (int k = entries.Count - 1; k >= 0; k--)
        {
            var e = entries[k];
            if (own != null && e.At <= ownAt) break; // older than the dial's own choice: so are the ones before it
            if (Applies(e, id)) return e.Size;
        }
        return own ?? "panel";
    }

    public static bool IsPanel(JsonObject? settings) => Effective(settings) != "full";

    private static bool Applies(Entry e, string? id)
    {
        if (e.Scope == "everywhere") return true;
        if (id == null || Locate(id, false) is not { } where) return false;
        return e.Scope == "profile" ? where.Profile == e.Profile : where.Page == e.Page;
    }

    /// <summary>
    /// "Same size on": the dials of your plugins on the page of <paramref name="from"/> (scope "page"), on every page
    /// of its profile ("profile") or everywhere take this size, until one dial is changed on its own. False when the
    /// dial's page could not be found (Stream Deck had not saved the dial yet): then nothing changed.
    /// </summary>
    public static bool SetAll(string size, string? scope = null, JsonObject? from = null, JsonObject? look = null)
    {
        if (look != null)
        {
            var clean = new JsonObject();
            foreach (var k in Shared) if (look[k] is JsonValue v) clean[k] = v.DeepClone();
            look = clean.Count > 0 ? clean : null;
        }
        size = size == "full" ? "full" : "panel";
        scope = scope is "page" or "profile" ? scope : "everywhere";
        string? profile = null, page = null;
        if (scope != "everywhere")
        {
            var id = from?[IdKey] is JsonValue iv && iv.TryGetValue<string>(out var i) ? i : null;
            if (id == null || Locate(id, true) is not { } where) { Log($"same size on {scope}: this dial's page was not found"); return false; }
            (profile, page) = where;
        }
        try
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var entries = Read();
            entries.Add(new Entry(size, now, scope, profile, page, look));
            // The dial the look came from has it already.
            if (look != null && from != null) from[LookSyncKey] = now.ToString();
            // An entry for everywhere makes all older ones pointless.
            int last = entries.FindLastIndex(e => e.Scope == "everywhere");
            if (last > 0) entries.RemoveRange(0, last);
            if (entries.Count > 30) entries.RemoveRange(0, entries.Count - 30);
            var json = new JsonObject();
            if (entries.LastOrDefault(e => e.Scope == "everywhere") is { } all) { json["size"] = all.Size; json["at"] = all.At; }
            json["scoped"] = new JsonArray(entries.Select(e => (JsonNode)new JsonObject
            {
                ["size"] = e.Size, ["at"] = e.At, ["scope"] = e.Scope, ["profile"] = e.Profile, ["page"] = e.Page,
                ["look"] = e.Look?.DeepClone(),
            }).ToArray());
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, json.ToJsonString());
        }
        catch (Exception e) { Log("same size: " + e.Message); return false; }
        lock (Lock) _checkedAt = DateTime.MinValue; // read it again right away
        Refresh();
        return true;
    }

    /// <summary>
    /// The shared look (in the words of <see cref="Shared"/>) of the newest "Same look on" entry about this dial that it
    /// has not taken yet; null when there is none. Marks it taken ("lookSyncAt"): save the dial's settings after
    /// writing the look into them. A dial that is new takes the newest one too.
    /// </summary>
    public static JsonObject? TakeLook(JsonObject settings)
    {
        long seen = settings[LookSyncKey] is JsonValue a && a.TryGetValue<string>(out var t) && long.TryParse(t, out var n) ? n : 0;
        var id = settings[IdKey] is JsonValue iv && iv.TryGetValue<string>(out var i) ? i : null;
        List<Entry> entries;
        Refresh();
        lock (Lock) entries = _entries;
        for (int k = entries.Count - 1; k >= 0; k--)
        {
            var e = entries[k];
            if (e.At <= seen) break;
            if (e.Look == null || !Applies(e, id)) continue;
            settings[LookSyncKey] = e.At.ToString();
            return (JsonObject)e.Look.DeepClone();
        }
        return null;
    }

    /// <summary>A value of the shared look as text ("picture", "off", …), or null.</summary>
    public static string? Text(JsonObject look, string key) => look[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>A true/false of the shared look, or null.</summary>
    public static bool? Flag(JsonObject look, string key) => look[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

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
            _entries = Read();
            Version++;
        }
    }

    private static List<Entry> Read()
    {
        var list = new List<Entry>();
        try
        {
            if (!File.Exists(FilePath)) return list;
            if (JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject o) return list;
            if (o["scoped"] is JsonArray arr)
            {
                foreach (var n in arr.OfType<JsonObject>())
                    if ((string?)n["size"] is "panel" or "full" && n["at"] is JsonValue v && v.TryGetValue<long>(out var at))
                        list.Add(new Entry((string)n["size"]!, at, (string?)n["scope"] ?? "everywhere", (string?)n["profile"], (string?)n["page"], n["look"] as JsonObject));
            }
            else if ((string?)o["size"] is "panel" or "full" && o["at"] is JsonValue v && v.TryGetValue<long>(out var at))
                list.Add(new Entry((string)o["size"]!, at, "everywhere", null, null)); // written before pages and profiles
        }
        catch { }
        list.Sort((a, b) => a.At.CompareTo(b.At));
        return list;
    }

    // ---- Where a dial is: from the "dialId" in the profile files ----

    private static readonly Dictionary<string, (string Profile, string Page)> Where = new();
    private static DateTime _scannedAt = DateTime.MinValue;
    private static readonly Regex IdPattern = new("\"" + IdKey + "\"\\s*:\\s*\"([0-9a-f]{32})\"", RegexOptions.Compiled);

    /// <summary>The profile and page (folder names in ProfilesV3) of the dial with this id; null when not found.</summary>
    private static (string Profile, string Page)? Locate(string id, bool force)
    {
        lock (Where)
        {
            if (!force && Where.TryGetValue(id, out var hit)) return hit;
            // Not found (yet): Stream Deck saves new settings after a moment, so look again, but not too often.
            if (force || DateTime.UtcNow - _scannedAt > TimeSpan.FromSeconds(20)) Scan();
            return Where.TryGetValue(id, out var found) ? found : null;
        }
    }

    private static void Scan()
    {
        _scannedAt = DateTime.UtcNow;
        try
        {
            if (!Directory.Exists(ProfilesRoot)) return;
            Where.Clear();
            foreach (var profile in Directory.GetDirectories(ProfilesRoot, "*.sdProfile"))
            {
                var pages = Path.Combine(profile, "Profiles");
                if (!Directory.Exists(pages)) continue;
                foreach (var page in Directory.GetDirectories(pages))
                {
                    var file = Path.Combine(page, "manifest.json");
                    if (!File.Exists(file)) continue;
                    foreach (Match m in IdPattern.Matches(File.ReadAllText(file)))
                        Where[m.Groups[1].Value] = (Path.GetFileNameWithoutExtension(profile), Path.GetFileName(page));
                }
            }
        }
        catch (Exception e) { Log("profiles: " + e.Message); }
    }

    /// <summary>Where the plugin's log goes; set by plugins that have one.</summary>
    public static Action<string>? Logger { get; set; }

    private static void Log(string text) => Logger?.Invoke(text);
}
