using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GameVolume;

/// <param name="Edition">Which version of a game that is installed more than once (Minecraft: Lunar Client, Java, Bedrock), shown next to its name.</param>
public sealed record GameEntry(string Id, string Name, string? InstallDir, string? SteamAppId, string? ExactExe = null, string? IconExe = null, string? Edition = null, string? EpicLaunchId = null);

public sealed class RunningGame
{
    public required GameEntry Entry { get; init; }
    public required IntPtr Window { get; set; }
    public required string? ExePath { get; set; }
    public required HashSet<int> Pids { get; init; }
    public required DateTime Started { get; init; }
}

public sealed class GameLibrary
{
    private static readonly Regex NotAGame = new(
        @"crash|report|launcher|bootstrap|easyanticheat|_eac|eac_|beservice|battleye|webhelper|cefprocess|redist|setup|unins|install|updater|overlay",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<string, string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Minecraft for Windows"] = "Minecraft",
    };

    public static readonly GameEntry Minecraft = new("lunar:minecraft", "Minecraft", null, null, null,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Lunar Client", "Lunar Client.exe"), "Lunar Client");

    /// <summary>Minecraft Java through Microsoft's own Minecraft Launcher (the "normal" Minecraft next to Lunar Client).</summary>
    public static readonly GameEntry MinecraftJava = new("mc:java", "Minecraft", null, null, null, FindMinecraftLauncher(), "Java");

    private static string? FindMinecraftLauncher()
    {
        foreach (var path in new[]
        {
            @"C:\XboxGames\Minecraft Launcher\Content\Minecraft.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Minecraft Launcher", "MinecraftLauncher.exe"),
        })
            if (File.Exists(path)) return path;
        return null;
    }

    private List<GameEntry> _entries = new();
    public IReadOnlyList<GameEntry> Entries => _entries;
    public string? SteamRoot { get; private set; }

    public void Reload()
    {
        var list = new List<GameEntry>();
        try { LoadSteam(list); } catch (Exception e) { SettingsStore.Log("steam: " + e.Message); }
        try { LoadEpicManifests(list); } catch (Exception e) { SettingsStore.Log("epic manifests: " + e.Message); }
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            LoadEpicInstallations(list, Path.Combine(local, "com.epicgames.eglv2"));
        }
        catch (Exception e) { SettingsStore.Log("epic installations: " + e.Message); }
        try { LoadXbox(list); } catch (Exception e) { SettingsStore.Log("xbox: " + e.Message); }
        list.Add(Minecraft);
        if (MinecraftJava.IconExe != null) list.Add(MinecraftJava);
        foreach (var c in SettingsStore.Current.CustomGames)
            list.Add(new GameEntry("custom:" + c.Exe.ToLowerInvariant(), c.Name, null, null, c.Exe));
        _entries = list;
    }

    /// <summary>Best guess for a game that has not been seen running: the largest program in its folder.</summary>
    public static string? GuessExe(GameEntry e)
    {
        if (e.ExactExe != null) return e.ExactExe;
        if (e.InstallDir == null || !Directory.Exists(e.InstallDir)) return null;
        try
        {
            static string Letters(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            var folder = Letters(Path.GetFileName(e.InstallDir.TrimEnd('\\')));
            // A program named after its game folder beats a larger helper tool in the same folder.
            return new DirectoryInfo(e.InstallDir).EnumerateFiles("*.exe", SearchOption.AllDirectories)
                .Where(f => !NotAGame.IsMatch(Path.GetFileNameWithoutExtension(f.Name)))
                .OrderByDescending(f =>
                {
                    var name = Letters(Path.GetFileNameWithoutExtension(f.Name));
                    return name.Contains(folder) || folder.Contains(name);
                })
                .ThenByDescending(f => f.Length).FirstOrDefault()?.FullName;
        }
        catch (Exception ex) { SettingsStore.Log("guess exe: " + ex.Message); return null; }
    }

    /// <summary>True for helper programs such as launchers and anti-cheat, which are never the game itself.</summary>
    public static bool IsHelper(string path) => NotAGame.IsMatch(Path.GetFileNameWithoutExtension(path));

    private static bool Hidden(GameEntry e) => SettingsStore.Current.HiddenGames.Contains(e.Id);

    public GameEntry? Match(string? path, string title)
    {
        var e = MatchAny(path, title);
        return e != null && Hidden(e) ? null : e;
    }

    public static string CleanName(string name)
    {
        var s = Regex.Replace(name, "[®™©]", "");
        s = Regex.Replace(s, @"\s{2,}", " ").Trim();
        return KnownNames.TryGetValue(s, out var known) ? known : s;
    }

    private static string WithSlash(string dir) => dir.TrimEnd('\\', '/').Replace('/', '\\') + "\\";

    private void LoadSteam(List<GameEntry> list)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        var root = (key?.GetValue("SteamPath") as string)?.Replace('/', '\\')
                   ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        SteamRoot = root;
        var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        var libs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
        if (File.Exists(vdf))
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"(.+?)\""))
                libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));

        foreach (var lib in libs)
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var t = File.ReadAllText(acf);
                string Field(string f) => Regex.Match(t, $"\"{f}\"\\s+\"(.*?)\"", RegexOptions.IgnoreCase).Groups[1].Value;
                var id = Field("appid");
                var name = Field("name");
                var dir = Field("installdir");
                if (id is "228980" or Soundpad || dir.Length == 0 || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new GameEntry("steam:" + id, CleanName(name), WithSlash(Path.Combine(apps, "common", dir)), id));
            }
        }
    }

    /// <summary>In Steam, but no game: a soundboard that stays open in the background.</summary>
    private const string Soundpad = "629520";

    private static void LoadEpicManifests(List<GameEntry> list)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*.item"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            var r = doc.RootElement;
            if (r.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True) continue;
            var name = r.GetProperty("DisplayName").GetString();
            var loc = r.GetProperty("InstallLocation").GetString();
            var app = r.TryGetProperty("AppName", out var a) ? a.GetString() : name;
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(loc)) continue;
            list.Add(new GameEntry("epic:" + app, CleanName(name), WithSlash(loc), null));
        }
    }

    private static string? Text(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static void LoadEpicInstallations(List<GameEntry> list, string root)
    {
        var file = Path.Combine(root, "installations.jsonl");
        if (!File.Exists(file)) return;

        var installations = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(file))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var row = doc.RootElement;
                // The header has no installation ID. Later rows supersede earlier states of the same installation.
                if (Text(row, "installationId") is { Length: > 0 } id)
                    installations[id] = row.Clone();
            }
            catch (JsonException e) { SettingsStore.Log("epic installation record: " + e.Message); }
        }

        var catalogItems = default(JsonElement);
        var catalog = Path.Combine(root, "cache", "prod", "catalog-cache.json");
        try
        {
            if (File.Exists(catalog))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(catalog));
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("items", out var items))
                    catalogItems = items.Clone();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            SettingsStore.Log("epic catalog: " + e.Message);
        }

        foreach (var row in installations.Values)
        {
            if (!string.Equals(Text(row, "platform"), "Windows", StringComparison.OrdinalIgnoreCase)
                || !row.TryGetProperty("complete", out var complete) || complete.ValueKind != JsonValueKind.True
                || Text(row, "artifactId") is not { Length: > 0 } artifact
                || Text(row, "dir") is not { Length: > 0 } dir || !Directory.Exists(dir))
                continue;

            var id = "epic:" + artifact;
            var previous = list.FindIndex(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            var ns = Text(row, "namespace");
            var itemId = Text(row, "itemId");
            string? name = null;
            if (itemId != null && catalogItems.ValueKind == JsonValueKind.Object
                && catalogItems.TryGetProperty(itemId, out var cached) && cached.ValueKind == JsonValueKind.Object
                && cached.TryGetProperty("item", out var item))
                name = Text(item, "title");
            name ??= previous >= 0 ? list[previous].Name : Path.GetFileName(Path.TrimEndingDirectorySeparator(dir));

            var launchId = !string.IsNullOrEmpty(ns) && !string.IsNullOrEmpty(itemId)
                ? $"{ns}:{itemId}:{artifact}" : artifact;
            var entry = new GameEntry(previous >= 0 ? list[previous].Id : id, CleanName(name), WithSlash(dir), null, EpicLaunchId: launchId);
            if (previous >= 0) list[previous] = entry;
            else list.Add(entry);
        }
    }

    public string EpicLaunchTarget(string id)
    {
        var launchId = _entries.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.EpicLaunchId ?? id[5..];
        return $"com.epicgames.launcher://apps/{Uri.EscapeDataString(launchId)}?action=launch&silent=true";
    }

    private void LoadXbox(List<GameEntry> list)
    {
        const string root = @"C:\XboxGames";
        if (!Directory.Exists(root)) return;
        foreach (var d in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(d);
            if (name.Equals("GameSave", StringComparison.OrdinalIgnoreCase) || name.Contains("Launcher", StringComparison.OrdinalIgnoreCase)) continue;
            // Minecraft for Windows is the Bedrock edition, next to Java and Lunar Client.
            var edition = name.Equals("Minecraft for Windows", StringComparison.OrdinalIgnoreCase) ? "Bedrock" : null;
            list.Add(new GameEntry("xbox:" + name.ToLowerInvariant(), CleanName(name), WithSlash(d), null, Edition: edition));
        }
    }

    private GameEntry? MatchAny(string? path, string title)
    {
        if (path is null)
        {
            // Anti-cheat can hide a process path: fall back to an exact window-title match.
            var norm = CleanName(title);
            return norm.Length == 0 ? null : _entries.FirstOrDefault(e => e.Name.Equals(norm, StringComparison.OrdinalIgnoreCase));
        }

        var file = Path.GetFileNameWithoutExtension(path);
        if (file.Equals("java", StringComparison.OrdinalIgnoreCase) || file.Equals("javaw", StringComparison.OrdinalIgnoreCase))
        {
            if (path.Contains(@"\.lunarclient\", StringComparison.OrdinalIgnoreCase) || title.StartsWith("Lunar Client", StringComparison.OrdinalIgnoreCase))
                return Minecraft;
            // Plain Minecraft Java (window "Minecraft 1.21.11"): its own entry when the Minecraft Launcher is installed.
            if (title.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase))
                return _entries.Contains(MinecraftJava) ? MinecraftJava : Minecraft;
            return null;
        }

        var exact = _entries.FirstOrDefault(e => e.ExactExe != null && e.ExactExe.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        if (NotAGame.IsMatch(file)) return null;

        GameEntry? best = null;
        foreach (var e in _entries)
            if (e.InstallDir != null && path.StartsWith(e.InstallDir, StringComparison.OrdinalIgnoreCase)
                && (best == null || e.InstallDir.Length > best.InstallDir!.Length))
                best = e;
        return best;
    }
}

public sealed class GameDetector
{
    private readonly GameLibrary _lib;
    public GameDetector(GameLibrary lib) => _lib = lib;

    public RunningGame? FindCurrent(RunningGame? previous)
    {
        var found = Scan(previous);
        if (found.Count == 0) return null;
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint fgPid);
        return found.Values.FirstOrDefault(g => g.Pids.Contains((int)fgPid))
               ?? found.Values.OrderByDescending(g => g.Started).First();
    }

    public RunningGame? FindById(string id) => Scan(null).GetValueOrDefault(id);

    /// <summary>Every game of the library that has a window open now, by id (one scan for a whole list of games).</summary>
    public Dictionary<string, RunningGame> FindAll() => Scan(null);

    private Dictionary<string, RunningGame> Scan(RunningGame? previous)
    {
        var found = new Dictionary<string, RunningGame>();
        var best = new Dictionary<string, long>();

        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd) || Native.GetWindow(hwnd, 4) != IntPtr.Zero || Native.IsCloaked(hwnd)) return true;
            var title = Native.WindowTitle(hwnd);
            if (title.Length == 0) return true;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            var path = Native.ProcessPath(pid);
            var entry = _lib.Match(path, title);
            if (entry == null) return true;

            if (!found.TryGetValue(entry.Id, out var g))
            {
                g = new RunningGame
                {
                    Entry = entry, Window = hwnd, ExePath = path, Pids = new(),
                    Started = previous?.Entry.Id == entry.Id ? previous.Started : StartTime(pid),
                };
                found[entry.Id] = g;
                best[entry.Id] = -1;
            }
            g.Pids.Add((int)pid);
            var area = Native.IsIconic(hwnd) ? 0 : Native.WindowArea(hwnd);
            if (area > best[entry.Id]) { best[entry.Id] = area; g.Window = hwnd; g.ExePath = path; }
            return true;
        }, IntPtr.Zero);

        return found;
    }

    private static DateTime StartTime(uint pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.StartTime; }
        catch { return DateTime.Now; }
    }
}

public sealed record AppWindow(IntPtr Window, HashSet<int> Pids, string? ExePath);

public static class WindowControl
{
    private static void ForEachAppWindow(Action<IntPtr, uint, string> visit) =>
        Native.EnumWindows((hwnd, _) =>
        {
            if (Native.IsWindowVisible(hwnd) && Native.GetWindow(hwnd, 4) == IntPtr.Zero && !Native.IsCloaked(hwnd)
                && Native.WindowTitle(hwnd).Length > 0)
            {
                Native.GetWindowThreadProcessId(hwnd, out uint pid);
                if (Native.ProcessPath(pid) is { } path && !Native.IsBundledObs(path)) visit(hwnd, pid, path);
            }
            return true;
        }, IntPtr.Zero);

    public static List<string> ProcessesWithWindows()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ForEachAppWindow((_, _, path) => names.Add(Path.GetFileNameWithoutExtension(path)));
        return names.ToList();
    }

    /// <summary>The titles of a process's windows; a browser's title is its active tab.</summary>
    public static List<string> WindowTitles(string process)
    {
        var titles = new List<string>();
        ForEachAppWindow((hwnd, _, path) =>
        {
            if (Path.GetFileNameWithoutExtension(path).Equals(process, StringComparison.OrdinalIgnoreCase)) titles.Add(Native.WindowTitle(hwnd));
        });
        return titles;
    }

    /// <summary>Every main window of a process (also minimized ones), for example each Chrome window.</summary>
    public static List<IntPtr> AppWindows(string process)
    {
        var list = new List<IntPtr>();
        ForEachAppWindow((hwnd, _, path) =>
        {
            if (Path.GetFileNameWithoutExtension(path).Equals(process, StringComparison.OrdinalIgnoreCase)) list.Add(hwnd);
        });
        return list;
    }

    public static AppWindow? FindApp(string process)
    {
        AppWindow? found = null;
        long best = -1;
        var pids = new HashSet<int>();
        ForEachAppWindow((hwnd, pid, path) =>
        {
            if (!Path.GetFileNameWithoutExtension(path).Equals(process, StringComparison.OrdinalIgnoreCase)) return;
            pids.Add((int)pid);
            var area = Native.IsIconic(hwnd) ? 0 : Native.WindowArea(hwnd);
            if (area > best) { best = area; found = new AppWindow(hwnd, pids, path); }
        });
        return found;
    }

    /// <summary>Asks every window of these processes to close, exactly like clicking its X. Never forces anything.</summary>
    public static void CloseWindows(HashSet<int> pids)
    {
        ForEachAppWindow((hwnd, pid, _) =>
        {
            if (pids.Contains((int)pid)) Native.PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
        });
    }

    public static void ToggleApp(AppWindow app)
    {
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid);
        if (app.Pids.Contains((int)pid)) Minimize(app.Window);
        else Activate(app.Window);
    }

    public static bool IsForeground(RunningGame g)
    {
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid);
        return g.Pids.Contains((int)pid);
    }

    public static void Minimize(IntPtr hwnd) => Native.ShowWindowAsync(hwnd, 6);

    /// <summary>
    /// The window of a process whose title contains this text (a browser's title is its active tab), so the window
    /// with the playing video; otherwise the app's main window.
    /// </summary>
    public static IntPtr FindWindow(string process, string text, bool any = true)
    {
        var hwnd = IntPtr.Zero;
        if (text.Trim().Length > 1)
            ForEachAppWindow((h, _, path) =>
            {
                if (hwnd == IntPtr.Zero && Path.GetFileNameWithoutExtension(path).Equals(process, StringComparison.OrdinalIgnoreCase)
                    && Native.WindowTitle(h).Contains(text.Trim(), StringComparison.OrdinalIgnoreCase)) hwnd = h;
            });
        return hwnd != IntPtr.Zero || !any ? hwnd : FindApp(process)?.Window ?? IntPtr.Zero;
    }

    /// <summary>
    /// Fullscreen on or off for the video in this window. Esc leaves it everywhere. To go fullscreen, a browser gets
    /// the Now Playing extension's own key (Ctrl+Alt+Shift+F), which presses the site's fullscreen button, whatever the
    /// site; without the extension, or in an app, F (what most video players use), and in an app that ignores F, F11.
    /// Each next try only when the window did not go fullscreen. The window comes to the front first, since the keys
    /// go to the window in front.
    /// </summary>
    public static async Task ToggleFullscreen(IntPtr hwnd, bool refocus = false, bool browser = false)
    {
        if (SettingsStore.Testing) { SettingsStore.Log("fullscreen"); return; } // a test leaves your windows alone
        // A video that Video Snap has on one side is fullscreen too, also when its window is smaller.
        bool Full() => (Native.FillsMonitor(hwnd) || SideVideo.IsOn(hwnd)) && !Native.IsIconic(hwnd);
        bool inSight = SideVideo.InSight(hwnd) && !refocus;
        bool full = Full();
        bool minimized = Native.IsIconic(hwnd);
        bool wasFront = Native.GetForegroundWindow() == hwnd && !refocus; // refocus: the caller just switched tabs
        if (!wasFront)
        {
            Activate(hwnd);
            // A minimized window takes a moment to come back; wait until it is in front (at most a second).
            for (int i = 0; i < 20 && (Native.GetForegroundWindow() != hwnd || Native.IsIconic(hwnd)); i++) await Task.Delay(50);
            if (minimized) await Task.Delay(150); // its restore animation
            await Task.Delay(60);
            // Brought back already fullscreen (it was minimized while fullscreen): in front is all that was asked.
            // Beside another window it was in sight all along: then the gesture is meant to end it.
            if (!refocus && Full() && !inSight) return;
        }
        if (Native.GetForegroundWindow() != hwnd)
        {
            SettingsStore.Log($"fullscreen: '{Native.WindowTitle(hwnd)}' did not come to the front");
            return; // never send keys to another window
        }
        if (full && (wasFront || inSight)) { Native.Tap(0x1B); return; } // Esc
        // Activating may have tapped Alt, which puts Chrome's focus on its menu button; Esc puts it back on the page.
        if (!wasFront) { Native.Tap(0x1B); await Task.Delay(40); }
        var tries = browser
            ? new Action[] { () => Native.Chord(0x11, 0x12, 0x10, 0x46), () => Native.Tap(0x46) } // Ctrl+Alt+Shift+F, F
            : new Action[] { () => Native.Tap(0x46), () => Native.Tap(0x7A) };                    // F, F11
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int t = 0; t < tries.Length; t++)
        {
            if (Native.GetForegroundWindow() != hwnd) return;
            tries[t]();
            // The extension waits for a slow player itself; a second key too soon would end what the first one started.
            for (int i = 0; i < (browser && t == 0 ? 18 : 12); i++)
            {
                await Task.Delay(100);
                if (Full()) { SettingsStore.Log($"fullscreen: on with try {t + 1} after {watch.ElapsedMilliseconds} ms (was {(minimized ? "minimized" : wasFront ? "in front" : "behind")})"); return; }
            }
        }
        SettingsStore.Log($"fullscreen: '{Native.WindowTitle(hwnd)}' did not go fullscreen");
    }

    /// <summary>
    /// The button of the Video Snap extension in this window's player: the video to one side of the monitor, and back.
    /// Returns false when nothing came of it (that extension is not there, or this page has no player).
    /// </summary>
    public static async Task<bool> ToggleSideVideo(IntPtr hwnd)
    {
        if (SettingsStore.Testing) { SettingsStore.Log("side video"); return true; }
        bool minimized = Native.IsIconic(hwnd), wasOn = SideVideo.IsOn(hwnd), wasFull = Native.FillsMonitor(hwnd), inSight = SideVideo.InSight(hwnd);
        if (Native.GetForegroundWindow() != hwnd)
        {
            Activate(hwnd);
            for (int i = 0; i < 20 && (Native.GetForegroundWindow() != hwnd || Native.IsIconic(hwnd)); i++) await Task.Delay(50);
            await Task.Delay(minimized ? 210 : 60);
            if (wasOn && !inSight) return true; // it was away behind something: back in sight is all that was asked
            if (Native.GetForegroundWindow() != hwnd)
            {
                SettingsStore.Log($"side video: '{Native.WindowTitle(hwnd)}' did not come to the front");
                return true; // never send keys to another window
            }
            // Activating may have tapped Alt, which puts Chrome's focus on its menu button. Esc would end fullscreen.
            if (!wasOn && !wasFull) { Native.Tap(0x1B); await Task.Delay(40); }
        }
        if (wasOn) { Native.Tap(0x1B); return true; } // Esc: back at once, also without our extension
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Native.Chord(0x11, 0x12, 0x10, 0x56); // Ctrl+Alt+Shift+V
        while (watch.ElapsedMilliseconds < 2000)
        {
            await Task.Delay(50);
            if (Native.IsWindow(hwnd) && !SideVideo.IsOn(hwnd) && (wasFull || !Native.FillsMonitor(hwnd))) continue;
            SettingsStore.Log($"side video: on after {watch.ElapsedMilliseconds} ms");
            return true;
        }
        SettingsStore.Log($"side video: no answer from '{Native.WindowTitle(hwnd)}'");
        return false;
    }

    public static void Activate(IntPtr hwnd)
    {
        if (Native.IsIconic(hwnd)) Native.ShowWindowAsync(hwnd, 9);
        var fg = Native.GetForegroundWindow();
        uint fgThread = Native.GetWindowThreadProcessId(fg, out _);
        uint me = Native.GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != me && Native.AttachThreadInput(me, fgThread, true);
        Native.BringWindowToTop(hwnd);
        Native.SetForegroundWindow(hwnd);
        if (attached) Native.AttachThreadInput(me, fgThread, false);

        if (Native.GetForegroundWindow() != hwnd)
        {
            // Windows only allows a focus change right after input; a bare Alt tap satisfies that.
            Native.keybd_event(0x12, 0, 0, UIntPtr.Zero);
            Native.keybd_event(0x12, 0, 2, UIntPtr.Zero);
            Native.SetForegroundWindow(hwnd);
        }
    }
}
