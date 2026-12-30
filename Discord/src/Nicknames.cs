using System.Text.Json;

namespace DiscordControl;

/// <summary>Your own short names for people ("Alexander Smith" → "Alex"), kept in nicknames.json and used on every dial and key.
/// Each entry also keeps the person's Discord name, so the settings can show who it is while they are not in your call.</summary>
public static class Nicknames
{
    public sealed record Entry(string Nick, string Discord);

    private static readonly string FilePath = Path.Combine(Store.Dir, "nicknames.json");
    private static readonly object Lock = new();
    private static Dictionary<string, Entry>? _all;

    private static Dictionary<string, Entry> All()
    {
        if (_all != null) return _all;
        try { _all = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) : null; }
        catch { _all = null; }
        return _all ??= new();
    }

    /// <summary>Your name for this person, or null.</summary>
    public static string? Get(string id) { lock (Lock) return All().TryGetValue(id, out var e) ? e.Nick : null; }

    public static List<(string Id, Entry Entry)> List() { lock (Lock) return All().Select(x => (x.Key, x.Value)).ToList(); }

    /// <summary>Saves a name; an empty one goes back to the Discord name.</summary>
    public static void Set(string id, string nick, string discordName)
    {
        lock (Lock)
        {
            var all = All();
            nick = nick.Trim();
            if (nick.Length == 0 || nick == discordName) all.Remove(id);
            else all[id] = new Entry(nick, discordName);
            Directory.CreateDirectory(Store.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
