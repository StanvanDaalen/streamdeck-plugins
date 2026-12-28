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
    /// <summary>For tests: only the windows of this program exist, so nothing of yours moves.</summary>
    private static readonly string? TestOnly = Environment.GetEnvironmentVariable("STAN_SETUP_ONLY") is { Length: > 0 } only ? only : null;

    private static readonly Regex OwnPlaces = new("^(MultiViewer|Ultimate ?F1|SideVideoHost|PowerToys)", RegexOptions.IgnoreCase);

    /// <summary>The app windows as you see them in Alt+Tab, front to back. Windows of games in fullscreen and of Video Snap are left out.</summary>
    /// <param name="all">Also those; they are never moved.</param>
    public static List<OpenWindow> Windows(bool all = false) => Win.Pixels(() =>
    {
        var list = new List<OpenWindow>();
        Win.EnumWindows((h, _) =>
        {
            if (Read(h, all) is { } w) list.Add(w);
            return true;
        }, IntPtr.Zero);
        if (list.Any(w => w.Kind == "folder")) ReadFolders(list);
        return list;
    });

    private static OpenWindow? Read(IntPtr h, bool all)
    {
        if (!Win.IsWindowVisible(h) || Win.GetWindow(h, 4) != IntPtr.Zero || Win.Cloaked(h)) return null;
        int ex = Win.ExStyle(h);
        if ((ex & 0x80) != 0 || (ex & 0x08000000) != 0) return null; // tool window, or one that never takes the focus
        var title = Win.TitleOf(h);
        var cls = Win.ClassOf(h);
        if (title.Length == 0 || ShellClasses.Contains(cls)) return null;
        if (!Win.IsIconic(h) && Win.GetWindowRect(h, out var r) && (r.W < 160 || r.H < 100)) return null;
        if (!all && Protected(h)) return null;
        var (exe, packaged) = Win.ProcessOf(h);
        if (exe.Length == 0) return null;
        var w = new OpenWindow { H = h, Exe = exe, Class = cls, Title = title };
        if (OwnPlaces.IsMatch(w.ExeName) || title.StartsWith(Editor.Title)) return null;
        if (TestOnly != null && w.ExeName != TestOnly) return null;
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

    public static Place PlaceOf(IntPtr h) => Win.Pixels(() =>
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
    private static string Plain(string exe) => Regex.Replace(Regex.Replace(exe, @"\d+(\.\d+)+", "#").ToLowerInvariant(), @"\\bin\\cef\\.*\\steamwebhelper\.exe$", @"\steam.exe"); // Steam's windows belong to a helper of it

    public static bool PlacesItself(string exe) => OwnPlaces.IsMatch(Path.GetFileNameWithoutExtension(exe));

    private static int Score(SavedWindow s, OpenWindow w)
    {
        if (Files.Score(s, w) is > 0 and var file) return file;
        if (s.Kind != w.Kind || s.Kind == "chrome") return -1;
        bool same = s.AppId.Length > 0 && (s.Store || s.AppId.Contains("_crx_")) ? s.AppId == w.AppId : Plain(s.Exe) == Plain(w.Exe) && !w.AppId.Contains("_crx_");
        if (!same) return -1;
        if (s.Kind == "folder") return s.Folder.Equals(w.Folder, StringComparison.OrdinalIgnoreCase) ? 100 : -1;
        int score = s.Class == w.Class ? 20 : 0;
        if (s.Title == w.Title) score += 50;
        else score += 30 * s.Title.Split(' ').Intersect(w.Title.Split(' ')).Count() / Math.Max(1, s.Title.Split(' ').Length);
        return score;
    }

    /// <summary>This window can be one of what was saved here: of the same app, or showing that file.</summary>
    public static bool Belongs(SavedWindow s, OpenWindow w) => Score(s, w) >= 0 || StartKey(s) == StartKey(Save(w));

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
    public static string StartKey(SavedWindow s) => s.Kind == "folder" ? "folder:" + s.Folder : s.Kind == "code" ? "code:" + s.Folder : s.Kind == "file" ? "file:" + s.File : s.Store || s.AppId.Contains("_crx_") ? s.AppId : Plain(s.Exe);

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
            else if (s.Kind == "code") return Code.Start(s);
            else if (s.Kind == "file" || File.Exists(s.File)) return Files.Start(s);
            else if (s.Shortcut is { Length: > 0 } link) Run("explorer.exe", new[] { @"shell:AppsFolder\" + link });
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
    private static (Rect R, IntPtr Monitor)? Target(Place p, IntPtr h = 0)
    {
        var all = WindowPlacement.Monitors();
        var mon = all.FirstOrDefault(m => m.Id.Equals(p.Monitor, StringComparison.OrdinalIgnoreCase))
            ?? (p.MonitorName.Length > 0 && all.Count(m => m.Model == p.MonitorName) == 1 ? all.First(m => m.Model == p.MonitorName) : null);
        if (mon == null) return null;
        int mw = mon.Bounds.Right - mon.Bounds.Left, mh = mon.Bounds.Bottom - mon.Bounds.Top;
        double sx = p.MonitorW > 0 ? (double)mw / p.MonitorW : 1, sy = p.MonitorH > 0 ? (double)mh / p.MonitorH : 1;
        int x = mon.Bounds.Left + (int)Math.Round(p.X * sx), y = mon.Bounds.Top + (int)Math.Round(p.Y * sy);
        var rect = Share(p) is { } share ? PartOf(Work(mon), share)
            : new Rect { Left = x, Top = y, Right = x + (int)Math.Round(p.W * sx), Bottom = y + (int)Math.Round(p.H * sy) };
        if ((p.Frame || p.Part.Length > 0) && h != 0)
        {
            var b = Win.BorderOf(h, Win.DpiAt(mon.Handle));
            rect = new Rect { Left = rect.Left - b.Left, Top = rect.Top - b.Top, Right = rect.Right + b.Right, Bottom = rect.Bottom + b.Bottom };
        }
        return (rect, mon.Handle);
    }

    public static bool OnMonitor(IntPtr h, Place p) => Win.Pixels(() => Target(p) is { } t && Win.MonitorFromWindow(h, 2) == t.Monitor);

    public static bool InPlace(IntPtr h, Place p) => Win.Pixels(() =>
    {
        if (p.State == "min") return Win.IsIconic(h) && (p.Part.Length == 0 || Target(p) is not { } at || Win.MonitorAt(Win.NormalRect(h)) == at.Monitor);
        if (Win.IsIconic(h) || Target(p, h) is not { } t) return false;
        if (p.State == "max") return Win.IsZoomed(h) && Win.MonitorFromWindow(h, 2) == t.Monitor;
        return !Win.IsZoomed(h) && Win.GetWindowRect(h, out var r)
            && Math.Abs(r.Left - t.R.Left) <= 2 && Math.Abs(r.Top - t.R.Top) <= 2 && Math.Abs(r.Right - t.R.Right) <= 2 && Math.Abs(r.Bottom - t.R.Bottom) <= 2;
    });

    /// <summary>The parts of a monitor a window can be put on, as fractions of the space without the taskbar.</summary>
    public static readonly Dictionary<string, (double L, double T, double R, double B)> Parts = new()
    {
        ["max"] = (0, 0, 1, 1), ["left"] = (0, 0, .5, 1), ["right"] = (.5, 0, 1, 1), ["top"] = (0, 0, 1, .5), ["bottom"] = (0, .5, 1, 1),
        ["l3"] = (0, 0, 1 / 3.0, 1), ["c3"] = (1 / 3.0, 0, 2 / 3.0, 1), ["r3"] = (2 / 3.0, 0, 1, 1),
        ["l23"] = (0, 0, 2 / 3.0, 1), ["r23"] = (1 / 3.0, 0, 1, 1),
        ["t3"] = (0, 0, 1, 1 / 3.0), ["m3"] = (0, 1 / 3.0, 1, 2 / 3.0), ["b3"] = (0, 2 / 3.0, 1, 1), ["t23"] = (0, 0, 1, 2 / 3.0), ["b23"] = (0, 1 / 3.0, 1, 1),
        ["tl"] = (0, 0, .5, .5), ["tr"] = (.5, 0, 1, .5), ["bl"] = (0, .5, .5, 1), ["br"] = (.5, .5, 1, 1),
    };

    /// <summary>A part you made yourself in the layout window.</summary>
    public const string Free = "free";

    /// <summary>The part of the monitor a place stands for; null when it is a rectangle in pixels.</summary>
    public static (double L, double T, double R, double B)? Share(Place p) =>
        p.Part == Free ? p.Area is { Length: 4 } a && a.All(v => v is >= 0 and <= 1) && a[2] - a[0] >= .02 && a[3] - a[1] >= .02 ? (a[0], a[1], a[2], a[3]) : null
        : Parts.TryGetValue(p.Part, out var part) ? part : null;

    private static Rect PartOf(Rect w, (double L, double T, double R, double B) part)
    {
        var (l, t, r, b) = part;
        return new Rect { Left = w.Left + (int)Math.Round(w.W * l), Top = w.Top + (int)Math.Round(w.H * t), Right = w.Left + (int)Math.Round(w.W * r), Bottom = w.Top + (int)Math.Round(w.H * b) };
    }

    public static Rect Work(WindowPlacement.Mon m) => new() { Left = m.Work.Left, Top = m.Work.Top, Right = m.Work.Right, Bottom = m.Work.Bottom };

    /// <summary>A part of a connected monitor as a place; null when there is no such monitor or part.</summary>
    public static Place? PlaceFor(string monitor, string part, double[]? area = null, bool minimized = false)
    {
        if (Share(new Place { Part = part, Area = area }) is not { } share || WindowPlacement.Monitors().FirstOrDefault(m => m.Id == monitor) is not { } mon) return null;
        var p = FrameAt(mon, PartOf(Work(mon), share));
        p.Part = part;
        if (part == Free) p.Area = area;
        p.State = minimized ? "min" : part == "max" ? "max" : "normal";
        return p;
    }

    /// <summary>For the layout window: the monitor of a place and the part it takes there. Null when that monitor is off.</summary>
    public static (string Monitor, double[] Area)? AreaOf(Place p) => Win.Pixels(() =>
    {
        if (Target(p) is not { } t || WindowPlacement.Monitors().FirstOrDefault(m => m.Handle == t.Monitor) is not { } mon) return ((string, double[])?)null;
        if (p.State == "max") return (mon.Id, new double[] { 0, 0, 1, 1 });
        if (Share(p) is { } s) return (mon.Id, new[] { s.L, s.T, s.R, s.B });
        var w = Work(mon);
        double X(int v) => Math.Clamp((double)(v - w.Left) / w.W, 0, 1);
        double Y(int v) => Math.Clamp((double)(v - w.Top) / w.H, 0, 1);
        double l = Math.Min(X(t.R.Left), .95), top = Math.Min(Y(t.R.Top), .95);
        return (mon.Id, new[] { l, top, Math.Max(X(t.R.Right), l + .05), Math.Max(Y(t.R.Bottom), top + .05) });
    });

    /// <summary>The smallest part of each monitor that the app of this window accepts, as fractions.</summary>
    public static Dictionary<string, double[]> Least(SavedWindow w) => Win.Pixels(() => WindowPlacement.Monitors().ToDictionary(m => m.Id, m =>
    {
        var l = Limits.Of(Limits.Key(w), Win.DpiAt(m.Handle));
        return new[] { Math.Min(1, (double)l.MinW / Work(m).W), Math.Min(1, (double)l.MinH / Work(m).H) };
    }));

    /// <summary>Its monitor is off, or not connected.</summary>
    public static bool Away(Place p) => p.State != "min" && Win.Pixels(() => Target(p)) == null;

    /// <summary>In the middle of the main monitor: for what has no place yet.</summary>
    public static Place? Middle() => Win.Pixels(() => WindowPlacement.Monitors() is { Count: > 0 } all ? PlaceFor((all.FirstOrDefault(m => m.Primary) ?? all[0]).Id, Free, new[] { .2, .15, .8, .85 }) : null);

    /// <summary>Minimized on the main monitor: where a window goes while its own monitor is off.</summary>
    private static Place? Parked() => WindowPlacement.Monitors() is { Count: > 0 } all ? PlaceFor((all.FirstOrDefault(m => m.Primary) ?? all[0]).Id, Free, new[] { .2, .15, .8, .85 }, true) : null;

    /// <summary>
    /// Where each window of a setup goes, with the limits of the apps: one that needs more than its part takes that from the
    /// windows beside it. Null: it does not fit on that monitor.
    /// </summary>
    public static Dictionary<SavedWindow, Place?> Places(IEnumerable<SavedWindow> windows, IReadOnlyDictionary<SavedWindow, IntPtr> open) => Win.Pixels(() =>
    {
        var to = windows.ToDictionary(w => w, w => Away(w.At) ? Parked() : (Place?)w.At);
        foreach (var g in to.Keys.Where(w => w.At.State != "min" && Share(w.At) != null).GroupBy(w => Target(w.At)?.Monitor ?? 0).Where(g => g.Key != 0).ToList())
        {
            var mon = WindowPlacement.Monitors().First(m => m.Handle == g.Key);
            var work = Work(mon);
            int dpi = Win.DpiAt(mon.Handle);
            var list = g.ToList();
            var items = list.Select(w => new Layout.Item(PartOf(work, Share(w.At)!.Value), Limits.Of(Limits.Key(w), dpi, open.GetValueOrDefault(w)))).ToList();
            var rects = Layout.Solve(work, items);
            for (int i = 0; i < list.Count; i++)
            {
                if (rects[i] is not { } r) { to[list[i]] = null; continue; }
                bool whole = list[i].At.Part == "max" && !items[i].Limit.NoMax && r.Equals(work);
                if (!whole) to[list[i]] = FrameAt(mon, r);
            }
        }
        return to;
    });

    /// <summary>For the panel: what the limits of its app mean for a window, and the monitors it is too large for.</summary>
    public static (string Text, List<string> TooSmall) Fits(SavedWindow w) => Win.Pixels(() =>
    {
        var all = WindowPlacement.Monitors();
        Limit On(WindowPlacement.Mon m) => Limits.Of(Limits.Key(w), Win.DpiAt(m.Handle));
        var small = all.Where(m => On(m) is var l && (l.MinW > Work(m).W || l.MinH > Work(m).H)).Select(m => m.Id).ToList();
        if (w.Spot is not { State: not "min" } spot || Share(spot) is not { } share || Target(spot) is not { } t) return ("", small); // read once: a save may be busy
        var mon = all.First(m => m.Handle == t.Monitor);
        var (lim, part) = (On(mon), PartOf(Work(mon), share));
        string text = small.Contains(mon.Id) ? $"Too large for this screen: {w.Name} needs at least {lim.MinW} × {lim.MinH}. It stays where it is."
            : lim.MinW > part.W || lim.MinH > part.H ? $"{w.Name} needs at least {lim.MinW} × {lim.MinH}, so it takes more than this part."
            : lim.MaxW > 0 && lim.MaxW < part.W || lim.MaxH > 0 && lim.MaxH < part.H ? $"{w.Name} cannot get this large, so it stands in the middle."
            : "";
        return (text, small);
    });

    /// <summary>What you see of the window will fill this rectangle.</summary>
    public static Place FrameAt(WindowPlacement.Mon mon, Rect r) => new()
    {
        Monitor = mon.Id, MonitorName = mon.Model, MonitorW = mon.Bounds.Right - mon.Bounds.Left, MonitorH = mon.Bounds.Bottom - mon.Bounds.Top,
        X = r.Left - mon.Bounds.Left, Y = r.Top - mon.Bounds.Top, W = r.W, H = r.H, Frame = true,
    };

    public static bool HasMonitor(Place p) => p.State == "min" || Win.Pixels(() => Target(p)) != null;

    /// <summary>Where it goes on the desk; null when that shows nowhere.</summary>
    public static System.Drawing.RectangleF? Spot(Place p) => p.State == "min" || Win.Pixels(() => Target(p)) is not { } t ? null
        : WindowPlacement.Monitors().FirstOrDefault(m => m.Handle == t.Monitor) is not { } mon ? null
        : System.Drawing.RectangleF.Intersect(p.State == "max" ? Of(Work(mon)) : Of(t.R), Of(Work(mon))) is { Width: > 0, Height: > 0 } r ? r : null;

    public static System.Drawing.RectangleF Of(Rect r) => System.Drawing.RectangleF.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);

    /// <summary>The corner is right, but the app does not take the saved size: as good as it gets.</summary>
    private static bool Near(IntPtr h, Place p) => p.State == "normal" && Win.Pixels(() =>
        !Win.IsIconic(h) && !Win.IsZoomed(h) && Target(p, h) is { } t && Win.GetWindowRect(h, out var r)
        && Math.Abs(r.Left - t.R.Left) <= 2 && Math.Abs(r.Top - t.R.Top) <= 2);

    private static void Move(IntPtr h, Place p)
    {
        if (Target(p, h) is not { } t) return;
        bool scale = Win.DpiAt(t.Monitor) != Win.DpiOf(h);
        void Go() => Win.SetWindowPos(h, IntPtr.Zero, t.R.Left, t.R.Top, t.R.W, t.R.H, NoZ | NoActivate | NoOwnerZ | Async);
        if (Win.IsIconic(h) || Win.IsZoomed(h)) Win.Show(h, 4, t.R); else Go();
        if (scale) Go(); // another scale: the app changes its size on the way, so right behind it the real one
    }

    /// <summary>Maximized, and it really covers the monitor.</summary>
    private static bool Fills(IntPtr h) => Win.Pixels(() => Win.IsZoomed(h) && Win.GetWindowRect(h, out var r)
        && WindowPlacement.Monitors().FirstOrDefault(m => m.Handle == Win.MonitorFromWindow(h, 2)) is { } mon && Work(mon) is var w && r.W >= w.W - 40 && r.H >= w.H - 40);

    private static void Maximize(IntPtr h, Place p)
    {
        if (Target(p) is not { } t || WindowPlacement.Monitors().FirstOrDefault(m => m.Handle == t.Monitor) is not { } mon) return;
        var work = Work(mon);
        if (!Win.IsZoomed(h) || Win.IsIconic(h)) Win.Show(h, 3, work); // already as large as it will be: no small window first
        else if ((Win.MonitorFromWindow(h, 2) != t.Monitor || !Fills(h)) && Win.GetWindowRect(h, out var r)
            && WindowPlacement.Monitors().FirstOrDefault(m => m.Handle == Win.MonitorFromWindow(h, 2)) is { } from)
        {
            // From maximized to maximized, as Win+Shift+arrow does. The edge of a maximized window is just outside the monitor.
            var o = Work(from);
            double f = (double)Win.DpiAt(t.Monitor) / Win.DpiAt(from.Handle);
            int edge = (int)Math.Round(Math.Clamp(o.Left - r.Left, 0, 20) * f);
            Win.SetWindowPos(h, IntPtr.Zero, work.Left - edge, work.Top - edge, work.W + 2 * edge, work.H + 2 * edge, NoZ | NoActivate | NoOwnerZ | Async);
        }
    }

    /// <summary>
    /// The size a maximized window gets when you restore it. Only once it is maximized: right behind that, Windows would
    /// take it for the size it has now.
    /// </summary>
    private static void SetNormal(IntPtr h, Place p)
    {
        if (Target(p) is not { } t || WindowPlacement.Monitors().FirstOrDefault(m => m.Handle == t.Monitor) is not { } mon) return;
        var work = Work(mon);
        Win.Show(h, 3, p.Frame || p.Part.Length > 0 ? new Rect { Left = work.Left + work.W / 6, Top = work.Top + work.H / 6, Right = work.Right - work.W / 6, Bottom = work.Bottom - work.H / 6 } : t.R);
    }

    /// <summary>
    /// The window keeps another size than it got, and that will not change. An app that is still starting, or that just went to a
    /// monitor with another scale, has a wrong size for a moment: so it is asked again, and only the same answer three times counts.
    /// </summary>
    public static async Task<bool> Refused(IntPtr h, Place p, string key)
    {
        (Rect Wanted, Rect Got)? Off() => p.State != "normal" ? null : Win.Pixels(() =>
            !Win.IsIconic(h) && !Win.IsZoomed(h) && Target(p) is { } t && (p.Frame || p.Part.Length > 0) && Win.MonitorFromWindow(h, 2) == t.Monitor
            && Win.FrameOf(h) is { } f && Limits.Differs(t.R, f) ? (t.R, f) : ((Rect, Rect)?)null);
        if (Off() is not { } first) return false;
        foreach (int wait in new[] { 300, 700 })
        {
            Win.Pixels(() => { Move(h, p); return true; });
            await Task.Delay(wait);
            if (Off() is not { } now || now.Got.W != first.Got.W || now.Got.H != first.Got.H) return false;
        }
        return Limits.Learn(h, key, first.Wanted, first.Got);
    }

    /// <summary>As far as the app allows: at its corner, or exactly there.</summary>
    public static bool Settled(IntPtr h, Place p) => InPlace(h, p) || Near(h, p);
    public static bool Full(IntPtr h) => Win.Pixels(() => Win.Fullscreen(h));

    /// <summary>Puts a window in its place. False when it did not get there (its monitor is off, or the app runs as administrator).</summary>
    private static bool Close(Rect a, Rect b) => Math.Abs(a.Left - b.Left) <= 2 && Math.Abs(a.Top - b.Top) <= 2 && Math.Abs(a.Right - b.Right) <= 2 && Math.Abs(a.Bottom - b.Bottom) <= 2;

    /// <summary>The windows that were minimized since the last press: how often, and when.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, (int Times, DateTime At)> Down = new();
    public static void NewPress() => Down.Clear();

    /// <summary>
    /// It was minimized, and you opened it: it stays open. An app that does that by itself while it starts is minimized once more, never again and again.
    /// </summary>
    public static bool Opened(IntPtr h, Place p)
    {
        if (p.State != "min" || Win.IsIconic(h) || !Down.TryGetValue(h, out var d)) return false;
        return d.Times > 1 || Win.LastClick > d.At;
    }

    public static async Task<bool> Put(IntPtr h, Place p)
    {
        for (int i = 0; i < 20 && Win.IsWindow(h) && Win.IsHungAppWindow(h); i++) await Task.Delay(100); // busy: often just for a moment
        if (!Win.IsWindow(h) || Win.IsHungAppWindow(h)) return false;
        // Minimized already, but it would open somewhere else, or in another size.
        bool elsewhere = p.State == "min" && p.Part.Length > 0 && Win.Pixels(() => Win.IsIconic(h) && Target(p, h) is { } to && !Close(Win.NormalRect(h), to.R));
        if (!elsewhere && InPlace(h, p))
        {
            if (p.State == "min" && !Down.ContainsKey(h)) { Win.Listen(); Down.TryAdd(h, (1, DateTime.UtcNow)); }
            return true;
        }
        if (Win.Pixels(() => Protected(h))) return true;
        if (p.State == "min")
        {
            Win.Listen();
            Down.AddOrUpdate(h, _ => (1, DateTime.UtcNow), (_, d) => (elsewhere ? d.Times : d.Times + 1, DateTime.UtcNow));
            // With the place it opens at later, so its button is on the taskbar of that monitor.
            if (p.Part.Length == 0 || Win.Pixels(() => Target(p, h)) is not { } at) Minimize(h);
            else Win.Pixels(() => { Win.Show(h, 7, at.R, p.Part == "max"); return true; });
            for (int i = 0; i < 10 && !InPlace(h, p); i++) await Task.Delay(50);
            return Win.IsIconic(h);
        }
        if (Win.Pixels(() => Target(p)) == null) return false;

        // One move, straight to where it belongs. Again only when it did not get there: an app that is busy, or that
        // takes another size on a monitor with another scale.
        Rect last = default;
        for (int i = 0; i < 7; i++)
        {
            // It answers, and keeps the same other size: that is the app's own limit, and trying on does not help.
            if (p.State == "normal" && i > 0 && !Win.IsIconic(h) && !Win.IsZoomed(h))
            {
                var now = Win.Pixels(() => Win.GetWindowRect(h, out var r) ? r : default);
                if (i > 2 && now.Equals(last) && Win.LimitsOf(h) is { MinW: 0 }) break;
                last = now;
            }
            Win.Pixels(() => { if (p.State == "max") Maximize(h, p); else Move(h, p); return true; });
            for (int k = 0; k < (p.State == "max" ? 5 : 1) + i; k++)
            {
                await Task.Delay(50);
                if (!InPlace(h, p)) continue;
                await Task.Delay(80);
                if (!InPlace(h, p)) continue; // and it stays there
                if (p.State != "max") return true;
                Win.Pixels(() => { SetNormal(h, p); return true; });
                await Task.Delay(80);
                if (Fills(h)) return true;
                Win.Pixels(() => { Maximize(h, p); return true; });
                await Task.Delay(80);
                return InPlace(h, p);
            }
        }
        if (Near(h, p)) return true;
        Win.Pixels(() =>
        {
            Win.GetWindowRect(h, out var r);
            var t = Target(p, h)?.R ?? default;
            Log.Write($"not moved: {Win.ClassOf(h)}, {p.State} {t.Left},{t.Top} {t.W}x{t.H} wanted, {(Win.IsZoomed(h) ? "max" : Win.IsIconic(h) ? "min" : "normal")} {r.Left},{r.Top} {r.W}x{r.H} now");
            return true;
        });
        return false;
    }

    public static void Minimize(IntPtr h) => Win.ShowWindowAsync(h, 7);

    /// <summary>
    /// The windows on top of each other as they were, without taking the focus. Not on a monitor where a game or
    /// video is in fullscreen.
    /// </summary>
    public static void Stack(List<IntPtr> frontToBack) => Win.Pixels(() =>
    {
        var busy = Busy();
        foreach (var h in Enumerable.Reverse(frontToBack))
            if (Win.IsWindow(h) && !Win.IsIconic(h) && !busy.Contains(Win.MonitorFromWindow(h, 2)))
            {
                // Windows keeps the window you are working in on top of what another program puts "on top". Always on top
                // for a moment, and then not any more, does pass it.
                const uint how = NoSize | NoMove | NoActivate | NoOwnerZ | Async;
                if ((Win.ExStyle(h) & 8) != 0) continue; // you keep it always on top yourself
                Win.SetWindowPos(h, -1, 0, 0, 0, 0, how);
                Win.SetWindowPos(h, -2, 0, 0, 0, 0, how);
            }
        return true;
    });

    /// <summary>One of these windows is behind another one, so you do not see it.</summary>
    public static bool Hidden(HashSet<IntPtr> windows) => Win.Pixels(() =>
    {
        var front = new List<Rect>();
        foreach (var w in Windows().Where(w => !Win.IsIconic(w.H)))
        {
            if (Win.FrameOf(w.H) is not { } r) continue;
            if (!windows.Contains(w.H)) front.Add(r);
            else if (front.Any(f => Room.Covers(f, r))) return true;
        }
        return false;
    });

    /// <summary>Every window that hides what is behind it, front to back.</summary>
    private static List<(IntPtr H, Rect R)> Solid()
    {
        var all = new List<(IntPtr, Rect)>();
        Win.EnumWindows((h, _) =>
        {
            if (Win.IsWindowVisible(h) && !Win.IsIconic(h) && !Win.Cloaked(h) && !ShellClasses.Contains(Win.ClassOf(h)) && (Win.ExStyle(h) & 0x20) == 0
                && Win.TitleOf(h).Length > 0 && (Win.FrameOf(h) ?? (Win.GetWindowRect(h, out var o) ? o : null)) is { } r) all.Add((h, r));
            return true;
        }, IntPtr.Zero);
        return all;
    }

    /// <summary>The windows of these that are completely behind one of another app. Not behind one that is always on top, or a video in fullscreen: those stay.</summary>
    public static List<IntPtr> Behind(ICollection<IntPtr> windows) => Win.Pixels(() =>
    {
        var front = new List<Rect>();
        var behind = new List<IntPtr>();
        var busy = Busy();
        foreach (var (h, r) in Solid())
            if (windows.Contains(h)) { if (!busy.Contains(Win.MonitorFromWindow(h, 2)) && front.Any(f => Room.Covers(f, r))) behind.Add(h); }
            else if ((Win.ExStyle(h) & 8) == 0) front.Add(r);
        return behind;
    });

    /// <summary>The monitors with a game or video in fullscreen that you can see: one behind other windows does not count.</summary>
    public static HashSet<IntPtr> Busy() => Win.Pixels(() =>
    {
        var busy = new HashSet<IntPtr>();
        var front = new List<Rect>();
        foreach (var (h, r) in Solid())
        {
            if (Protected(h) && InSight(r, front)) busy.Add(Win.MonitorFromWindow(h, 2));
            front.Add(r);
        }
        return busy;
    });

    /// <summary>At least half of it is not behind these windows.</summary>
    private static bool InSight(Rect r, List<Rect> front)
    {
        const int n = 16;
        int seen = 0;
        for (int i = 0; i < n * n; i++)
        {
            int x = r.Left + r.W * (2 * (i % n) + 1) / (2 * n), y = r.Top + r.H * (2 * (i / n) + 1) / (2 * n);
            if (!front.Any(f => x >= f.Left && x < f.Right && y >= f.Top && y < f.Bottom)) seen++;
        }
        return seen * 2 >= n * n;
    }
}
