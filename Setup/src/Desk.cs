using System.Diagnostics;
using System.Text.RegularExpressions;
using GameVolume;

namespace SetupKey;

/// <summary>A window that is open now.</summary>
internal sealed class OpenWindow
{
    public required IntPtr H;
    public string Kind = "app", Exe = "", AppId = "", Class = "", Title = "", Profile = "", Folder = "";
    public bool Store;
    public string ExeName => Path.GetFileNameWithoutExtension(Exe);
}

/// <summary>Reads, matches, starts and moves windows.</summary>
internal static class Desk
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow", "Windows.UI.Core.CoreWindow" };

    /// <summary>Apps that place their own windows (F1 Party Control opens those): never saved, moved or minimized.</summary>
    private static readonly Regex OwnPlaces = new("^(MultiViewer|Ultimate ?F1|SideVideoHost|PowerToys)", RegexOptions.IgnoreCase);

    /// <summary>The app windows as you see them in Alt+Tab, front to back. Windows of games in fullscreen and of Video Snap are left out.</summary>
    public static List<OpenWindow> Windows() => Win.Pixels(() =>
    {
        var list = new List<OpenWindow>();
        Win.EnumWindows((h, _) =>
        {
            if (Read(h) is { } w) list.Add(w);
            return true;
        }, IntPtr.Zero);
        if (list.Any(w => w.Kind == "folder")) ReadFolders(list);
        return list;
    });

    private static OpenWindow? Read(IntPtr h)
    {
        if (!Win.IsWindowVisible(h) || Win.GetWindow(h, 4) != IntPtr.Zero || Win.Cloaked(h)) return null;
        int ex = Win.ExStyle(h);
        if ((ex & 0x80) != 0 || (ex & 0x08000000) != 0) return null; // tool window, or one that never takes the focus
        var title = Win.TitleOf(h);
        var cls = Win.ClassOf(h);
        if (title.Length == 0 || ShellClasses.Contains(cls)) return null;
        if (!Win.IsIconic(h) && Win.GetWindowRect(h, out var r) && (r.W < 160 || r.H < 100)) return null;
        if (Protected(h)) return null;
        var (exe, packaged) = Win.ProcessOf(h);
        if (exe.Length == 0) return null;
        var w = new OpenWindow { H = h, Exe = exe, Class = cls, Title = title };
        if (OwnPlaces.IsMatch(w.ExeName)) return null;
        if (w.ExeName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            w.AppId = Win.AppIdOf(h);
            w.Store = w.AppId.Contains('!');
            if (!w.Store) return null;
        }
        else if (packaged.Length > 0) { w.AppId = packaged; w.Store = true; }
        else if (w.ExeName.Equals("chrome", StringComparison.OrdinalIgnoreCase) && cls == "Chrome_WidgetWin_1")
        {
            w.AppId = Win.AppIdOf(h);
            w.Profile = Chrome.ProfileOf(w.AppId);
            if (!w.AppId.Contains("_crx_")) w.Kind = "chrome";
        }
        else if (cls == "CabinetWClass") w.Kind = "folder";
        return w;
    }

    private static bool Protected(IntPtr h) => Win.Prop(h, "SideVideoHelper") || Win.Fullscreen(h);

    private static void ReadFolders(List<OpenWindow> list)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic f in shell.Windows())
            {
                try
                {
                    var w = list.FirstOrDefault(x => x.Kind == "folder" && x.H == new IntPtr((long)f.HWND));
                    string url = f.LocationURL, name = f.LocationName;
                    // Every tab of an Explorer window is in this list: the one in its title is in front.
                    if (w == null || !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) continue;
                    if (w.Folder.Length == 0 || w.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase)) w.Folder = new Uri(url).LocalPath;
                }
                catch { } // closed meanwhile
            }
        }
        catch (Exception e) { Log.Write("folders: " + e.Message); }
    }

    // ---------- saving ----------

    public static SavedWindow Save(OpenWindow w) => new()
    {
        Kind = w.Kind, Name = NameOf(w), Title = w.Title, Exe = w.Exe, AppId = w.AppId, Store = w.Store, Class = w.Class,
        Folder = w.Folder, Profile = w.Profile, Place = PlaceOf(w.H),
    };

    private static string NameOf(OpenWindow w)
    {
        if (w.Kind == "chrome") return "Chrome";
        if (w.Kind == "folder") return "Folder";
        if (w.Store && w.ExeName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return w.Title;
        if (w.AppId.Contains("_crx_")) return w.Title;
        if (w.ExeName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase)) return "Steam";
        try { if (FileVersionInfo.GetVersionInfo(w.Exe).FileDescription?.Trim() is { Length: > 0 and < 40 } d) return d; } catch { }
        return w.ExeName;
    }

    private static Place PlaceOf(IntPtr h) => Win.Pixels(() =>
    {
        bool min = Win.IsIconic(h), max = !min && Win.IsZoomed(h);
        Win.GetWindowRect(h, out var r);
        if (min || max) r = Win.NormalRect(h);
        var hm = min ? Win.MonitorAt(r) : Win.MonitorFromWindow(h, 2);
        var all = WindowPlacement.Monitors();
        if ((all.FirstOrDefault(m => m.Handle == hm) ?? all.FirstOrDefault(m => m.Primary)) is not { } mon) return new Place();
        int mw = mon.Bounds.Right - mon.Bounds.Left, mh = mon.Bounds.Bottom - mon.Bounds.Top;
        var p = new Place
        {
            Monitor = mon.Id, MonitorName = mon.Model, MonitorW = mw, MonitorH = mh,
            X = r.Left - mon.Bounds.Left, Y = r.Top - mon.Bounds.Top, W = r.W, H = r.H, State = min ? "min" : max ? "max" : "normal",
        };
        // Maximized here, while its normal size belongs to another monitor: a size that fits this one.
        if ((max || min) && (p.X + p.W / 2 < 0 || p.X + p.W / 2 > mw || p.Y + p.H / 2 < 0 || p.Y + p.H / 2 > mh))
            (p.X, p.Y, p.W, p.H) = (mw / 6, mh / 6, mw * 2 / 3, mh * 2 / 3);
        return p;
    });

    // ---------- finding a saved window among the open ones ----------

    /// <summary>The path without version numbers, so an app is still the same one after an update.</summary>
    private static string Plain(string exe) => Regex.Replace(exe, @"\d+(\.\d+)+", "#").ToLowerInvariant();

    private static int Score(SavedWindow s, OpenWindow w)
    {
        if (s.Kind != w.Kind || s.Kind == "chrome") return -1;
        bool same = s.AppId.Length > 0 && (s.Store || s.AppId.Contains("_crx_")) ? s.AppId == w.AppId : Plain(s.Exe) == Plain(w.Exe) && !w.AppId.Contains("_crx_");
        if (!same) return -1;
        if (s.Kind == "folder") return s.Folder.Equals(w.Folder, StringComparison.OrdinalIgnoreCase) ? 100 : -1;
        int score = s.Class == w.Class ? 20 : 0;
        if (s.Title == w.Title) score += 50;
        else score += 30 * s.Title.Split(' ').Intersect(w.Title.Split(' ')).Count() / Math.Max(1, s.Title.Split(' ').Length);
        return score;
    }

    /// <summary>The best pairs of saved and open windows; every window is used once.</summary>
    public static Dictionary<SavedWindow, OpenWindow> Match(IEnumerable<SavedWindow> saved, IEnumerable<OpenWindow> open)
    {
        var result = new Dictionary<SavedWindow, OpenWindow>();
        var used = new HashSet<IntPtr>();
        var o = open.ToList();
        foreach (var (s, w, _) in saved.SelectMany(s => o.Select(w => (S: s, W: w, Score: Score(s, w)))).Where(x => x.Score >= 0).OrderByDescending(x => x.Score))
            if (!result.ContainsKey(s) && used.Add(w.H)) result[s] = w;
        return result;
    }

    // ---------- starting ----------

    /// <summary>What to start for a window; the same text for two windows of one app, which starts once.</summary>
    public static string StartKey(SavedWindow s) => s.Kind == "folder" ? "folder:" + s.Folder : s.Store || s.AppId.Contains("_crx_") ? s.AppId : Plain(s.Exe);

    /// <summary>Starts the app; a message when that did not work.</summary>
    public static string? Start(SavedWindow s)
    {
        try
        {
            if (s.Kind == "folder")
            {
                if (s.Folder.Length > 0 && !Directory.Exists(s.Folder)) return $"{s.Folder} is gone";
                Run("explorer.exe", s.Folder.Length > 0 ? new[] { s.Folder } : Array.Empty<string>());
            }
            else if (s.Store) Run("explorer.exe", new[] { @"shell:AppsFolder\" + s.AppId });
            else if (Regex.Match(s.AppId, "_crx_([a-p]{32})") is { Success: true } app)
                Run(s.Exe, new[] { "--profile-directory=" + (s.Profile.Length > 0 ? s.Profile : "Default"), "--app-id=" + app.Groups[1].Value });
            else if (s.AppId.Contains("_crx_")) return $"{s.Name}: open this web app yourself";
            else if (FindExe(s.Exe) is { } exe)
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
            else return $"{s.Name} was not found";
            return null;
        }
        catch (Exception e) { Log.Write($"start {s.Name}: {e.Message}"); return $"{s.Name} did not start"; }
    }

    public static void Run(string exe, IEnumerable<string> args)
    {
        var p = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) p.ArgumentList.Add(a);
        Process.Start(p)?.Dispose();
    }

    private static string? FindExe(string exe)
    {
        // Steam's windows belong to a helper of it.
        if (Path.GetFileName(exe).Equals("steamwebhelper.exe", StringComparison.OrdinalIgnoreCase))
        {
            for (var d = Path.GetDirectoryName(exe); d != null; d = Path.GetDirectoryName(d))
                if (File.Exists(Path.Combine(d, "steam.exe"))) return Path.Combine(d, "steam.exe");
            return null;
        }
        if (File.Exists(exe)) return exe;
        // Discord and others: a new folder for every version ("app-1.0.9200").
        var dir = Path.GetDirectoryName(exe);
        var parent = Path.GetDirectoryName(dir);
        if (parent == null || !Directory.Exists(parent) || !Regex.IsMatch(Path.GetFileName(dir)!, @"\d+(\.\d+)+")) return null;
        var pattern = Plain(Path.GetFileName(dir)!);
        return Directory.GetDirectories(parent).Where(x => Plain(Path.GetFileName(x)) == pattern)
            .Select(x => Path.Combine(x, Path.GetFileName(exe))).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    // ---------- moving ----------

    private const uint NoSize = 1, NoMove = 2, NoZ = 4, NoActivate = 0x10, NoOwnerZ = 0x200, Async = 0x4000;

    /// <summary>Where a place is on the screens now; null when its monitor is not connected.</summary>
    private static (Rect R, IntPtr Monitor)? Target(Place p)
    {
        var all = WindowPlacement.Monitors();
        var mon = all.FirstOrDefault(m => m.Id.Equals(p.Monitor, StringComparison.OrdinalIgnoreCase))
            ?? (p.MonitorName.Length > 0 && all.Count(m => m.Model == p.MonitorName) == 1 ? all.First(m => m.Model == p.MonitorName) : null);
        if (mon == null) return null;
        int mw = mon.Bounds.Right - mon.Bounds.Left, mh = mon.Bounds.Bottom - mon.Bounds.Top;
        double sx = p.MonitorW > 0 ? (double)mw / p.MonitorW : 1, sy = p.MonitorH > 0 ? (double)mh / p.MonitorH : 1;
        int x = mon.Bounds.Left + (int)Math.Round(p.X * sx), y = mon.Bounds.Top + (int)Math.Round(p.Y * sy);
        return (new Rect { Left = x, Top = y, Right = x + (int)Math.Round(p.W * sx), Bottom = y + (int)Math.Round(p.H * sy) }, mon.Handle);
    }

    public static bool InPlace(IntPtr h, Place p) => Win.Pixels(() =>
    {
        if (p.State == "min") return Win.IsIconic(h);
        if (Win.IsIconic(h) || Target(p) is not { } t) return false;
        if (p.State == "max") return Win.IsZoomed(h) && Win.MonitorFromWindow(h, 2) == t.Monitor;
        return !Win.IsZoomed(h) && Win.GetWindowRect(h, out var r)
            && Math.Abs(r.Left - t.R.Left) <= 2 && Math.Abs(r.Top - t.R.Top) <= 2 && Math.Abs(r.Right - t.R.Right) <= 2 && Math.Abs(r.Bottom - t.R.Bottom) <= 2;
    });

    /// <summary>Puts a window in its place. False when it did not get there (its monitor is off, or the app runs as administrator).</summary>
    public static async Task<bool> Put(IntPtr h, Place p)
    {
        if (!Win.IsWindow(h) || Win.IsHungAppWindow(h)) return false;
        if (InPlace(h, p)) return true;
        if (Win.Pixels(() => Protected(h))) return true;
        if (p.State == "min") { Win.ShowWindowAsync(h, 7); await Task.Delay(60); return true; }
        if (Win.Pixels(() => Target(p)) == null) return false;

        for (int i = 0; i < 10 && Win.IsIconic(h); i++) { Win.ShowWindowAsync(h, 4); await Task.Delay(80); }
        for (int i = 0; i < 10 && Win.IsZoomed(h); i++) { Win.ShowWindowAsync(h, 9); await Task.Delay(80); }
        // Twice: going to a monitor with another scale changes the size on the way.
        for (int i = 0; i < 2; i++)
        {
            Win.Pixels(() =>
            {
                var t = Target(p);
                return t != null && Win.SetWindowPos(h, IntPtr.Zero, t.Value.R.Left, t.Value.R.Top, t.Value.R.W, t.Value.R.H, NoZ | NoActivate | NoOwnerZ | Async);
            });
            await Task.Delay(80);
        }
        if (p.State == "max") { Win.ShowWindowAsync(h, 3); await Task.Delay(120); }
        return InPlace(h, p);
    }

    public static void Minimize(IntPtr h) => Win.ShowWindowAsync(h, 7);

    /// <summary>
    /// The windows on top of each other as they were, without taking the focus. Not on a monitor where a game or
    /// video is in fullscreen.
    /// </summary>
    public static void Stack(List<IntPtr> frontToBack) => Win.Pixels(() =>
    {
        var busy = new HashSet<IntPtr>();
        Win.EnumWindows((h, _) =>
        {
            if (Win.IsWindowVisible(h) && !Win.Cloaked(h) && !ShellClasses.Contains(Win.ClassOf(h)) && (Win.ExStyle(h) & 0x20) == 0
                && Win.TitleOf(h).Length > 0 && Protected(h)) busy.Add(Win.MonitorFromWindow(h, 2));
            return true;
        }, IntPtr.Zero);
        foreach (var h in Enumerable.Reverse(frontToBack))
            if (Win.IsWindow(h) && !Win.IsIconic(h) && !busy.Contains(Win.MonitorFromWindow(h, 2)))
                Win.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, NoSize | NoMove | NoActivate | NoOwnerZ | Async);
        return true;
    });
}
