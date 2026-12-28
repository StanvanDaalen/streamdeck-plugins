using System.Text.Json;

namespace SonosControl;

/// <summary>Your own names for the rooms, for every key and dial. The Sonos app keeps its own.</summary>
internal static class Names
{
    private static readonly string File_ = Path.Combine(Log.Dir, "names.json");
    private static volatile Dictionary<string, string> _own = Load();

    private static Dictionary<string, string> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(File_)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public static string? Own(string room) => _own.GetValueOrDefault(room) is { Length: > 0 } name ? name : null;

    /// <summary>Your name; without one the only soundbar is "TV" and the others are called as in the Sonos app.</summary>
    public static string Of(Room r, Snapshot now) => Own(r.Id) ?? (r.Tv && now.Rooms.Count(x => x.Tv) == 1 ? "TV" : r.Name);

    public static void Set(string room, string name)
    {
        var all = new Dictionary<string, string>(_own);
        if (name.Trim() is { Length: > 0 } s) all[room] = s.Length > 30 ? s[..30] : s; else all.Remove(room);
        _own = all;
        try { Directory.CreateDirectory(Log.Dir); File.WriteAllText(File_, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("names.json: " + e.Message); }
    }
}
