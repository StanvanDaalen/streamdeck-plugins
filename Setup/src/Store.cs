using System.Text.Json;
using System.Text.Json.Serialization;

namespace SetupKey;

/// <summary>Where a window stands: a monitor and a rectangle in its physical pixels, from the monitor's corner.</summary>
public sealed class Place
{
    public string Monitor { get; set; } = "";
    public string MonitorName { get; set; } = "";
    /// <summary>The monitor's size when it was saved: another resolution now scales the window along.</summary>
    public int MonitorW { get; set; }
    public int MonitorH { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    /// <summary>normal | max | min</summary>
    public string State { get; set; } = "normal";
}

public sealed class SavedTab
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Pinned { get; set; }
    public bool Active { get; set; }
    public bool Muted { get; set; }
    /// <summary>The tab group: tabs with the same number belong together; -1 = none.</summary>
    public int Group { get; set; } = -1;
    public string GroupTitle { get; set; } = "";
    public string GroupColor { get; set; } = "";
}

public sealed class SavedWindow
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    /// <summary>app | chrome | folder</summary>
    public string Kind { get; set; } = "app";
    /// <summary>Unticked in the panel: stays in the setup, but is left alone.</summary>
    public bool On { get; set; } = true;
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string Exe { get; set; } = "";
    public string AppId { get; set; } = "";
    /// <summary>AppId is that of a Store app, which starts by it.</summary>
    public bool Store { get; set; }
    public string Class { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>Chrome: the profile's folder ("Profile 10") and the tabs of this window.</summary>
    public string Profile { get; set; } = "";
    public List<SavedTab> Tabs { get; set; } = new();
    public Place Place { get; set; } = new();
}

public sealed class Devices
{
    /// <summary>"" = leave as it is, "off", or a scene's id in Hue Control.</summary>
    public string Lights { get; set; } = "";
    /// <summary>The room or zone, for "off".</summary>
    public string Room { get; set; } = "";
    public string Monitor { get; set; } = "";
    public int Input { get; set; }
    /// <summary>"" | speakers | headphones</summary>
    public string Sound { get; set; } = "";
}

public sealed class SavedSetup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Setup";
    public string Color { get; set; } = "#4C8DFF";
    /// <summary>Apps that are closed: start them.</summary>
    public bool Start { get; set; } = true;
    /// <summary>Windows that are not in the setup: leave | minimize</summary>
    public string Others { get; set; } = "leave";
    public DateTime SavedAt { get; set; }
    public List<SavedWindow> Windows { get; set; } = new();
    public Devices Devices { get; set; } = new();
}

/// <summary>The setups, in %APPDATA%\StanSetup\setups.json (this PC only: the web addresses of your tabs are in it).</summary>
internal static class Store
{
    public static readonly string Dir = Environment.GetEnvironmentVariable("STAN_SETUP_DIR") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanSetup");
    private static string FilePath => Path.Combine(Dir, "setups.json");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static List<SavedSetup> All { get; private set; } = new();

    public static void Load()
    {
        if (!File.Exists(FilePath)) return;
        try { All = JsonSerializer.Deserialize<List<SavedSetup>>(File.ReadAllText(FilePath), Json) ?? new(); }
        catch (Exception e)
        {
            Log.Write("setups.json: " + e.Message);
            // Never write an empty list over a file that could not be read.
            try { File.Copy(FilePath, FilePath + ".unreadable", true); } catch { }
        }
    }

    public static void Save()
    {
        Directory.CreateDirectory(Dir);
        var temp = FilePath + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(All, Json));
        // The version before stays, so a setup saved over by mistake can be put back.
        if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak"); else File.Move(temp, FilePath);
    }

    public static SavedSetup? Find(string id) => All.FirstOrDefault(s => s.Id == id);
}

internal static class Log
{
    private static readonly object Lock = new();

    public static void Write(string msg)
    {
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(Store.Dir);
                var path = Path.Combine(Store.Dir, "plugin.log");
                if (new FileInfo(path) is { Exists: true, Length: > 1_000_000 }) File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
            }
            catch { }
        }
    }
}
