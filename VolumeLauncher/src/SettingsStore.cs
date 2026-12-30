using System.Text.Json;

namespace GameVolume;

/// <summary>Your own name for an output device (the line below "Speakers": Focusrite, AirPods, …); empty means Windows' own.</summary>
/// <summary>Your own settings for an output device (System Volume, Output Device key): name, kind, icon and logo.</summary>
public sealed class DeviceName
{
    public string? Name { get; set; }
    /// <summary>Your own name for the device (Yamaha HS5, AirPods); null: Windows' own.</summary>
    public string? Label { get; set; }
    /// <summary>"speakers" or "headphones"; null: what Windows reports.</summary>
    public string? Kind { get; set; }
    /// <summary>Your own icon file; null: the default speakers or headphones.</summary>
    public string? Icon { get; set; }
    /// <summary>Your own logo file for the Picture style; null: none.</summary>
    public string? Logo { get; set; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(Label) && Kind == null && string.IsNullOrEmpty(Icon) && string.IsNullOrEmpty(Logo) && Name == null;
}

public sealed class GameOverride
{
    public string? Name { get; set; }
    public string? Image { get; set; }
}

public sealed class CustomGame
{
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class GlobalSettings
{
    public bool RememberVolume { get; set; } = true;
    public bool Balance { get; set; } = true;
    /// <summary>Look up episode pictures on TVmaze for series whose service shows none.</summary>
    public bool EpisodeArt { get; set; } = true;
    /// <summary>Episode names as the series itself has them (TVmaze), instead of the service's translation.</summary>
    public bool OriginalTitles { get; set; } = true;
    /// <summary>Series: season and episode ("S2·E5") on the dial and the App Key.</summary>
    public bool EpisodeNumber { get; set; } = true;
    /// <summary>Football matches: the score below the clubs (from ESPN, a minute late).</summary>
    public bool ShowScore { get; set; } = true;
    /// <summary>Football: the goals in the service's colour (Prime blue, …) instead of white.</summary>
    public bool ScoreColor { get; set; } = true;
    /// <summary>Football: each club's name in its own colour (taken from its badge) instead of white.</summary>
    public bool TeamColors { get; set; } = true;
    /// <summary>Racing: the race weekend's country flag as the picture (F1 TV, MotoGP, WEC).</summary>
    public bool RaceFlag { get; set; } = true;
    /// <summary>Racing: F2 and F3 on F1 TV in their own colour and with their own logo instead of F1 TV's.</summary>
    public bool SeriesColors { get; set; } = true;
    /// <summary>Racing: a race stream that plays muted (F1 TV, MotoGP start that way) is still shown, read from its tab.</summary>
    public bool MutedRaces { get; set; } = true;
    public Dictionary<string, float> GameVolumes { get; set; } = new();
    /// <summary>Highest volume (0-1) per output device id, for System Volume dials and keys with the limit on.</summary>
    public Dictionary<string, float> DeviceLimits { get; set; } = new();
    /// <summary>Your own names for output devices (by device id), shown on every System dial and key.</summary>
    public Dictionary<string, DeviceName> DeviceNames { get; set; } = new();
    public Dictionary<string, GameOverride> Overrides { get; set; } = new();
    public List<CustomGame> CustomGames { get; set; } = new();
    public HashSet<string> HiddenGames { get; set; } = new();
    /// <summary>Favourite volume (0-1) per game id or "app:name".</summary>
    public Dictionary<string, float> Favorites { get; set; } = new();
    public bool StartOnFavorite { get; set; }
    /// <summary>Last known program path per process name, so closed apps can be started again.</summary>
    public Dictionary<string, string> AppExes { get; set; } = new();
    /// <summary>Volume (0-1) per App Volume app, also set while the app plays nothing; new audio of the app starts at it.</summary>
    public Dictionary<string, float> AppVolumes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Continue Watching: the country (US) VPN Control connects to first, per streaming service (paramount).</summary>
    public Dictionary<string, string> ServiceVpn { get; set; } = new();
    /// <summary>Upcoming keys: the service (prime) where you watch a series, when that is not the one that made it.</summary>
    public Dictionary<string, string> SeriesService { get; set; } = new();
    /// <summary>Series you took from the keys, and when: they come back once you watch them again.</summary>
    public Dictionary<string, DateTime> HiddenSeries { get; set; } = new();
    /// <summary>Upcoming keys: the episodes you want a notification for when they come out (Reminders.cs).</summary>
    public Dictionary<string, Reminder> Reminders { get; set; } = new();
    public string? LastGameId { get; set; }
    /// <summary>When each game (by id) was last played: started or closed. Orders the list of games on Game Volume.</summary>
    public Dictionary<string, DateTime> LastPlayed { get; set; } = new();
    public string? LastGameExe { get; set; }
    /// <summary>Minutes this plugin counted per game (GameFacts.cs); for a Steam game only what Steam has not added yet.</summary>
    public Dictionary<string, double> PlayedMinutes { get; set; } = new();
    /// <summary>What Steam said when that counting began.</summary>
    public Dictionary<string, double> SteamMinutes { get; set; } = new();
    /// <summary>Game Sort: own, last, most or name.</summary>
    public string GameOrder { get; set; } = "own";
    /// <summary>Spotify's normal volume from the old "Lower Spotify while gaming" option; restored once, then cleared.</summary>
    public float? DuckRestore { get; set; }
}

public static class SettingsStore
{
    /// <summary>Another folder for a test beside the installed plugin (GAMEVOLUME_DIR).</summary>
    public static readonly bool Testing = Environment.GetEnvironmentVariable("GAMEVOLUME_DIR") is { Length: > 0 };
    public static readonly string Dir = Testing ? Environment.GetEnvironmentVariable("GAMEVOLUME_DIR")! : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanGameVolume");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");
    private static string LogPath => Path.Combine(Dir, LogFile);
    private static readonly object LogLock = new();
    private static bool _dirty;
    private static DateTime _knownTime;
    /// <summary>Game overrides this process changed since its last save; other overrides follow the file on disk.</summary>
    private static readonly HashSet<string> TouchedOverrides = new();

    /// <summary>Each plugin process keeps its own log; set this before calling Load.</summary>
    public static string LogFile { get; set; } = "plugin.log";

    public static GlobalSettings Current { get; private set; } = new();

    public static DateTime FileTime => File.GetLastWriteTimeUtc(FilePath);

    public static void Load()
    {
        Directory.CreateDirectory(Dir);
        try { File.WriteAllText(LogPath, ""); } catch { }
        Reload();
    }

    public static void Reload()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                _knownTime = FileTime;
                Current = JsonSerializer.Deserialize<GlobalSettings>(File.ReadAllText(FilePath)) ?? new();
            }
        }
        catch (Exception e) { Log("settings load: " + e.Message); }
    }

    public static void MarkDirty() => _dirty = true;

    /// <summary>Marks a game's name or image as changed here, so a save keeps this version over the one on disk.</summary>
    public static void TouchOverride(string id) { TouchedOverrides.Add(id); _dirty = true; }

    /// <summary>
    /// Saves pending changes. Audio and Launcher share this file, so names and images set in the other plugin
    /// are taken over first instead of being overwritten. Returns true when it loaded changes from the other plugin.
    /// </summary>
    public static bool SaveIfDirty()
    {
        bool changedOnDisk = File.Exists(FilePath) && FileTime != _knownTime;
        if (!_dirty)
        {
            if (changedOnDisk) Reload();
            return changedOnDisk;
        }
        _dirty = false;
        try
        {
            if (changedOnDisk && JsonSerializer.Deserialize<GlobalSettings>(File.ReadAllText(FilePath)) is { } disk)
            {
                foreach (var id in Current.Overrides.Keys.Where(k => !TouchedOverrides.Contains(k) && !disk.Overrides.ContainsKey(k)).ToList())
                    Current.Overrides.Remove(id);
                foreach (var (id, o) in disk.Overrides)
                    if (!TouchedOverrides.Contains(id)) Current.Overrides[id] = o;
            }
            TouchedOverrides.Clear();
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
            _knownTime = FileTime;
        }
        catch (Exception e) { Log("settings save: " + e.Message); }
        return changedOnDisk;
    }

    /// <summary>Copies a chosen game logo next to the settings, so it stays when the original file is moved or deleted.</summary>
    public static string KeepLogo(string gameId, string source)
    {
        try
        {
            var dir = Path.Combine(Dir, "logos");
            Directory.CreateDirectory(dir);
            if (Path.GetDirectoryName(Path.GetFullPath(source))!.Equals(dir, StringComparison.OrdinalIgnoreCase)) return source;
            var safe = string.Concat(gameId.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
            foreach (var old in Directory.EnumerateFiles(dir, safe + ".*")) File.Delete(old);
            var target = Path.Combine(dir, safe + Path.GetExtension(source).ToLowerInvariant());
            File.Copy(source, target, true);
            return target;
        }
        catch (Exception e) { Log("logo copy: " + e.Message); return source; }
    }

    public static void Log(string msg)
    {
        lock (LogLock)
        {
            try
            {
                // At most about 2 MB: a full log moves to .old.log (replacing the one before), so watching for days
                // never makes it huge.
                if (++_logWrites % 200 == 0 && new FileInfo(LogPath) is { Exists: true, Length: > 2_000_000 })
                    File.Move(LogPath, Path.ChangeExtension(LogPath, ".old.log"), overwrite: true);
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss} {msg}\n");
            }
            catch { }
        }
    }

    private static int _logWrites;
}
