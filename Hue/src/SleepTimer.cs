using System.Text.Json;

namespace HueControl;

/// <summary>
/// The lights that Sleep is dimming to off, and the scene you chose last. Kept in %APPDATA%\StanHue\state.json, so
/// it goes on after Stream Deck or the PC restarted: the bridge itself does the dimming.
/// </summary>
internal sealed class SleepTimer
{
    public DateTime Started { get; set; }
    public int Minutes { get; set; }
    /// <summary>The lamps that are going down now.</summary>
    public HashSet<string> Fading { get; set; } = new();
    /// <summary>How bright each lamp was before, to come back at that brightness.</summary>
    public Dictionary<string, int> Levels { get; set; } = new();
    /// <summary>The scene you chose last, on whatever lights.</summary>
    public string? Chosen { get; set; }

    private static string FilePath => Path.Combine(BridgeInfo.Dir, "state.json");

    public static SleepTimer Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<SleepTimer>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) { Log.Write("state.json: " + e.Message); }
        return new();
    }

    private void Save()
    {
        try { Directory.CreateDirectory(BridgeInfo.Dir); File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch (Exception e) { Log.Write("save state: " + e.Message); }
    }

    private double Done => Minutes <= 0 ? 1 : Math.Clamp((DateTime.UtcNow - Started).TotalMinutes / Minutes, 0, 1);
    [System.Text.Json.Serialization.JsonIgnore] public bool Running => Fading.Count > 0 && Done < 1;
    [System.Text.Json.Serialization.JsonIgnore] public int MinutesLeft => Math.Max(1, (int)Math.Ceiling(Minutes * (1 - Done) - 0.02));

    public void Choose(string scene)
    {
        if (Chosen == scene) return;
        Chosen = scene;
        Save();
    }

    public void Start(Dictionary<string, int> lamps, int minutes)
    {
        Started = DateTime.UtcNow;
        Minutes = minutes;
        Fading = lamps.Keys.ToHashSet();
        foreach (var (lamp, bri) in lamps) Levels[lamp] = bri;
        Save();
    }

    /// <summary>The level of a lamp that is going down; null for the others.</summary>
    public int? LevelOf(string lamp) => Running && Fading.Contains(lamp) ? Math.Max(1, (int)Math.Round(Levels.GetValueOrDefault(lamp, 254) * (1 - Done))) : null;

    /// <summary>Stops: the lamps and the level each has at this moment.</summary>
    public Dictionary<string, int> Stop()
    {
        var now = Fading.ToDictionary(l => l, l => LevelOf(l) ?? 1);
        Leave(now.Keys, forget: true);
        return now;
    }

    /// <summary>These lamps got something else to do. <paramref name="forget"/>: their brightness from before does not matter any more.</summary>
    public void Leave(IReadOnlyCollection<string> lamps, bool forget)
    {
        int gone = Fading.RemoveWhere(lamps.Contains);
        if (forget) foreach (var l in lamps) if (Levels.Remove(l)) gone++;
        if (gone > 0) Save();
    }

    public Dictionary<string, int> LevelsBefore(IEnumerable<string> lamps) => lamps.Where(Levels.ContainsKey).ToDictionary(l => l, l => Levels[l]);

    /// <summary>After each reading of the lights: the end of Sleep, and lamps that were switched on some other way.</summary>
    public void Watch(Bridge bridge)
    {
        bool change = false;
        var since = DateTime.UtcNow - Started;
        if (Fading.Count > 0 && Done >= 1) { Fading.Clear(); change = true; }
        // A moment for the bridge to take the command, and at the end to say that the lamps are off.
        if (since > TimeSpan.FromSeconds(6) && (Fading.Count > 0 || since > TimeSpan.FromMinutes(Minutes) + TimeSpan.FromSeconds(45)))
            foreach (var l in Levels.Keys.Where(l => bridge.Lights.GetValueOrDefault(l) is { On: true }).ToList())
            {
                // While it dims, the bridge says the lamp is on, at the level of a moment ago: only brighter than that is someone else.
                int before = Levels[l], slack = 12 + (int)(before * Math.Min(1, 20 / (Minutes * 60.0)));
                if (LevelOf(l) is { } now && bridge.Lights[l].Bri <= now + slack) continue;
                Levels.Remove(l);
                Fading.Remove(l);
                change = true;
            }
        if (change) Save();
    }
}
