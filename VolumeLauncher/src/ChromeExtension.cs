namespace GameVolume;

/// <summary>
/// The Stream Deck Now Playing Chrome extension ships inside this plugin (sdPlugin\chrome-extension). Chrome only
/// loads such an extension by hand, from a folder that must stay put, so the plugin keeps a copy in a fixed folder
/// outside Downloads and the plugin folder (which a plugin update replaces), and refreshes it after every update.
/// </summary>
public static class ChromeExtension
{
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stream Deck Now Playing");

    private static string Source => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "chrome-extension"));

    private static readonly object Lock = new();
    private static DateTime _nameOnlyAt = DateTime.MinValue;
    private static string? _nameOnlySource;
    private static readonly Dictionary<string, (DateTime At, bool? Installed)> Installs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What a browser reported for a video service: only the service's name ("Netflix"), or more. Called on every
    /// refresh of an App Volume dial on a browser, so the hint goes away once something else plays.
    /// </summary>
    public static void Report(bool nameOnly, string? source)
    {
        lock (Lock)
        {
            if (nameOnly) { _nameOnlyAt = DateTime.UtcNow; _nameOnlySource = source; }
            else _nameOnlyAt = DateTime.MinValue;
        }
    }

    /// <summary>
    /// True when the hint "load the extension" applies: a browser reported only a service's name in the last minutes,
    /// and the browser profile that played it does not have the extension. With the extension in that profile, the
    /// site itself gives nothing more and loading it again would not help.
    /// </summary>
    public static bool NeedsLoading
    {
        get
        {
            string? source;
            lock (Lock)
            {
                if (DateTime.UtcNow - _nameOnlyAt > TimeSpan.FromMinutes(2)) return false;
                source = _nameOnlySource;
            }
            return InstalledFor(source) != true;
        }
    }

    /// <summary>
    /// Whether the browser profile behind a media session ("Chrome.UserData.Profile10", "Chrome", "MSEdge") has this
    /// extension loaded, read from that profile's preferences; null when the profile is not found.
    /// </summary>
    public static bool? InstalledFor(string? source)
    {
        if (string.IsNullOrEmpty(source)) return null;
        lock (Lock)
            if (Installs.TryGetValue(source, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromSeconds(30)) return known.Installed;
        bool? installed = null;
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var browser = source.StartsWith("MSEdge", StringComparison.OrdinalIgnoreCase) ? Path.Combine(local, "Microsoft", "Edge", "User Data")
                : source.StartsWith("Brave", StringComparison.OrdinalIgnoreCase) ? Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data")
                : source.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase) ? Path.Combine(local, "Google", "Chrome", "User Data")
                : null;
            // "…UserData.Profile10" is the folder "Profile 10"; without a profile part it is the first one, "Default".
            var m = System.Text.RegularExpressions.Regex.Match(source, @"UserData\.(?<p>.+)$");
            var profile = !m.Success ? "Default"
                : System.Text.RegularExpressions.Regex.Replace(m.Groups["p"].Value, @"^Profile(\d+)$", "Profile $1");
            if (browser != null && Directory.Exists(Path.Combine(browser, profile)))
            {
                // Unpacked extensions are listed with their folder, JSON-escaped ("C:\Users\…").
                var needle = System.Text.Json.JsonSerializer.Serialize(Folder).Trim('"');
                installed = new[] { "Secure Preferences", "Preferences" }
                    .Select(f => Path.Combine(browser, profile, f))
                    .Any(f => File.Exists(f) && File.ReadAllText(f).Contains(needle, StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (Exception e) { SettingsStore.Log("extension check: " + e.Message); }
        lock (Lock) Installs[source] = (DateTime.UtcNow, installed);
        return installed;
    }

    /// <summary>Copies the bundled extension to its fixed folder when anything in it changed.</summary>
    public static void Sync()
    {
        try
        {
            if (!Directory.Exists(Source)) return;
            Directory.CreateDirectory(Folder);
            foreach (var file in Directory.GetFiles(Source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(Folder, Path.GetRelativePath(Source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(file)))
                    File.Copy(file, target, true);
            }
        }
        catch (Exception e) { SettingsStore.Log("chrome extension: " + e.Message); }
    }

    /// <summary>Opens the fixed folder in Explorer, for Chrome's "Load unpacked".</summary>
    public static void OpenFolder()
    {
        Sync();
        try { System.Diagnostics.Process.Start("explorer.exe", $"\"{Folder}\""); }
        catch (Exception e) { SettingsStore.Log("open extension folder: " + e.Message); }
    }
}
