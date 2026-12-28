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
    /// <summary>A chosen part of the monitor, see <see cref="Desk.Parts"/>; "" = the rectangle.</summary>
    public string Part { get; set; } = "";
    /// <summary>For the part "free": left, top, right and bottom as fractions of the space without the taskbar.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double[]? Area { get; set; }
    /// <summary>The rectangle is what you see of the window, without the invisible borders Windows gives it.</summary>
    [JsonIgnore] public bool Frame { get; set; }
}

public sealed class SavedTab
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Pinned { get; set; }
    public bool Active { get; set; }
    public bool Muted { get; set; }
    /// <summary>The address of the site's icon, for the layout window.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Icon { get; set; }
    /// <summary>The tab group: tabs with the same number belong together; -1 = none.</summary>
    public int Group { get; set; } = -1;
    public string GroupTitle { get; set; } = "";
    public string GroupColor { get; set; } = "";
    /// <summary>The Chrome window this tab is in now, when it has to come from there.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int From { get; set; }
}

public sealed class SavedWindow
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    /// <summary>app | chrome | folder | code (a folder that opens in VS Code) | file (opened as with a double-click)</summary>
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
    /// <summary>The entry in the Start menu, for an app that only starts well from there.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Shortcut { get; set; }
    public string Folder { get; set; } = "";
    /// <summary>What you chose in Explorer: the file, or the shortcut that starts this app.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? File { get; set; }
    /// <summary>Chrome: the profile's folder ("Profile 10") and the tabs of this window.</summary>
    public string Profile { get; set; } = "";
    public List<SavedTab> Tabs { get; set; } = new();
    /// <summary>Its number on the taskbar, from the left; 0 = none chosen.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Order { get; set; }
    public Place Place { get; set; } = new();
    /// <summary>A place chosen in the panel, instead of where the window was when it was saved.</summary>
    public Place? Spot { get; set; }
    [JsonIgnore] public Place At => Spot ?? Place;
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
    /// <summary>Windows that are not in the setup: leave | room (those in the way move aside) | minimize</summary>
    public string Others { get; set; } = "leave";
    /// <summary>Only windows you add yourself; saving renews their places and never adds others.</summary>
    public bool Pick { get; set; }
    /// <summary>Another press puts everything back as it was before.</summary>
    public bool Back { get; set; }
    /// <summary>An icon of <see cref="Icons"/>, "app" for the logo of its first app, "" = one that fits the name.</summary>
    public string Icon { get; set; } = "";
    /// <summary>The Chrome profile its windows open in; "" = see <see cref="Prefs"/>.</summary>
    public string Profile { get; set; } = "";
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
    /// <summary>Goes up with every change, so the layout window knows when to read a setup again.</summary>
    public static int Revision { get; private set; }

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
        Revision++;
        Directory.CreateDirectory(Dir);
        var temp = FilePath + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(All, Json));
        // The version before stays, so a setup saved over by mistake can be put back.
        if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak"); else File.Move(temp, FilePath);
    }

    public static SavedSetup? Find(string id) => All.FirstOrDefault(s => s.Id == id);
}

/// <summary>
/// The Chrome profile for setups that have none of their own: the last one you chose, one for work and one for the rest.
/// In %APPDATA%\StanSetup\chrome.json, on this PC only.
/// </summary>
internal sealed class Prefs
{
    public string Work { get; set; } = "";
    public string Other { get; set; } = "";

    private static readonly string FilePath = Path.Combine(Store.Dir, "chrome.json");
    private static readonly Prefs Now = Load();

    private static Prefs Load()
    {
        try { return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); } // nothing chosen yet
    }

    private static bool IsWork(SavedSetup s) => System.Text.RegularExpressions.Regex.IsMatch(s.Name, "work|werk|office|kantoor", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static string Of(SavedSetup s) => IsWork(s) ? Now.Work : Now.Other;

    public static void Choose(SavedSetup s, string profile)
    {
        s.Profile = profile;
        if (profile.Length == 0) return;
        if (IsWork(s)) Now.Work = profile; else Now.Other = profile;
        try { Directory.CreateDirectory(Store.Dir); File.WriteAllText(FilePath, JsonSerializer.Serialize(Now)); }
        catch (Exception e) { Log.Write("chrome.json: " + e.Message); }
    }

    /// <summary>All Chrome windows of a setup open in its profile, also when they were saved from another one.</summary>
    public static void Apply(SavedSetup s)
    {
        var p = s.Profile.Length > 0 ? s.Profile : Of(s);
        if (p.Length == 0 || !Chrome.Profiles().ContainsKey(p)) return;
        foreach (var w in s.Windows.Where(w => w.Kind == "chrome")) w.Profile = p;
    }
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
