using System.Runtime.InteropServices;

namespace MonitorPlugin;

/// <summary>
/// Keeps every window on its own screen when another monitor becomes the main display. That moves the origin of the whole
/// desktop, so all coordinates change. Windows takes ordinary windows along, but a program in fullscreen (a video in Chrome)
/// remembers where its window was in the old numbers, and jumps to another screen when you leave fullscreen, even hours later.
/// </summary>
public static partial class WindowMover
{
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    private const int WpfRestoreToMaximized = 2;
    private const uint PosNoZ = 4, PosNoActivate = 0x10, PosNoOwnerZ = 0x200, PosAsync = 0x4000;

    public readonly record struct Box(int L, int T, int R, int B)
    {
        public int W => R - L;
        public int H => B - T;
        public Box Move(int dx, int dy) => new(L + dx, T + dy, R + dx, B + dy);
        public bool Has(int x, int y) => x >= L && x < R && y >= T && y < B;
        public bool HasCenter(Box b) => Has((b.L + b.R) / 2, (b.T + b.B) / 2);
    }
    /// <summary>One display: its key, the whole of it and the part without the taskbar.</summary>
    public sealed record Display(string Key, Box Bounds, Box Work);

    /// <summary>Done when the windows are back on their own display after the last switch; only then others are moved on purpose.</summary>
    public static Task Settled { get; private set; } = Task.CompletedTask;

    private static Box Of(Rect r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private static List<(IntPtr Handle, Display D)> Displays()
    {
        var list = new List<(IntPtr, Display)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hmon, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(hmon, ref info)) list.Add((hmon, new(Ddc.Identify(hmon).Key, Of(info.Monitor), Of(info.Work))));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Over the whole display and without a title bar: a video, a game, a presentation.</summary>
    private static bool IsFull(IntPtr h, Box display) =>
        !IsIconic(h) && ((long)GetWindowLongPtr(h, GwlStyle) & 0x00C00000) != 0x00C00000 && GetWindowRect(h, out var r)
        && r.Left <= display.L && r.Top <= display.T && r.Right >= display.R && r.Bottom >= display.B;

    /// <summary>A window in fullscreen: the display it is on, and how far the numbers it remembers are off by now.</summary>
    private sealed class Watched { public required uint Pid; public required string Display; public int Dx, Dy, Tries; public DateTime? Left; }
    private static readonly Dictionary<IntPtr, Watched> Fulls = new();
    private static readonly object FullsLock = new();
    private static bool _watching;

    /// <summary>
    /// Where a window belongs that left fullscreen with old numbers: as far into its display as it was before. Null when it is on
    /// the right display already.
    /// </summary>
    public static Box? Correct(Box now, string home, int dx, int dy, IReadOnlyList<Display> displays)
    {
        if (displays.FirstOrDefault(d => d.Key == home) is not { } mine || mine.Bounds.HasCenter(now)) return null;
        var real = now.Move(dx, dy);
        if (mine.Bounds.HasCenter(real)) return Inside(real, mine.Work);
        // It moved to this display while in fullscreen (its own shows the console now): the same spot, in proportion.
        var from = displays.FirstOrDefault(d => d.Bounds.HasCenter(real)) ?? displays.First(d => d.Bounds.HasCenter(now) || d == displays[^1]);
        double fx = (double)mine.Work.W / from.Work.W, fy = (double)mine.Work.H / from.Work.H;
        int l = mine.Work.L + (int)Math.Round((real.L - from.Work.L) * fx), t = mine.Work.T + (int)Math.Round((real.T - from.Work.T) * fy);
        return Inside(new(l, t, l + (int)Math.Round(real.W * fx), t + (int)Math.Round(real.H * fy)), mine.Work);
    }

    /// <summary>Not outside the display, with room for the invisible border around a window.</summary>
    private static Box Inside(Box b, Box work)
    {
        const int border = 16;
        int w = Math.Min(b.W, work.W + 2 * border), h = Math.Min(b.H, work.H + border);
        int l = Math.Clamp(b.L, work.L - border, work.R - w + border), t = Math.Clamp(b.T, work.T, Math.Max(work.T, work.B - h + border));
        return new(l, t, l + w, t + h);
    }

    private enum Shape { Normal, Maximized, Full }

    /// <summary>
    /// Where a window has to be after the switch, decided before it. <paramref name="At"/> counts from the corner of the display;
    /// for a maximized or minimized window it is the spot it restores to.
    /// </summary>
    private sealed class Goal
    {
        public required IntPtr H; public required uint Pid; public required string Display; public required Box At; public required Shape Shape;
        public bool Moved, Tucked, Open; public int Rank; public DateTime? Since; public int Tries; public DateTime Last; public DateTime? Wrong; public string Name = "";
    }
    private static List<Goal> _goals = new();
    private static int _round;
    private static readonly object GoalsLock = new();
    private const int VkLeftButton = 1, VkLeftWin = 0x5B, VkRightWin = 0x5C;
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    private static Box BoxOf(IntPtr h, Placement p, Point off)
    {
        if (IsIconic(h) || IsZoomed(h)) return Of(Shift(p.Normal, off.X, off.Y));
        GetWindowRect(h, out var r);
        return Of(r);
    }

    /// <summary>Where a window was at some moment.</summary>
    private sealed record Spotted(uint Pid, string Display, Box At, Shape Shape);
    /// <summary>
    /// Every window as it was before the console came on, and as it was once everything had moved. Still the same when you come back
    /// means that you did not touch it: then it goes to exactly where it was. What you moved meanwhile stays where you put it.
    /// </summary>
    private static readonly Dictionary<IntPtr, Spotted> Before = new(), After = new();

    private static Spotted? Spotting(IntPtr h, uint pid, List<(IntPtr Handle, Display D)> displays, Point off)
    {
        var p = Get(h);
        return displays.FirstOrDefault(d => d.Handle == MonitorOf(h, p, off)).D is { } d
            ? new(pid, d.Key, BoxOf(h, p, off).Move(-d.Bounds.L, -d.Bounds.T), IsFull(h, d.Bounds) ? Shape.Full : IsZoomed(h) ? Shape.Maximized : Shape.Normal) : null;
    }

    private static bool Untouched(Spotted was, Spotted now, bool minimized) => was.Pid == now.Pid && was.Display == now.Display
        && (was.Shape == Shape.Full || minimized || was.Shape == now.Shape && (was.Shape != Shape.Normal
            || Math.Abs(was.At.L - now.At.L) <= 12 && Math.Abs(was.At.T - now.At.T) <= 12 && Math.Abs(was.At.W - now.At.W) <= 12 && Math.Abs(was.At.H - now.At.H) <= 12));

    private static bool HasTitleBar(IntPtr h) => ((long)GetWindowLongPtr(h, GwlStyle) & 0x00C00000) == 0x00C00000;

    private static string AppName(uint pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.ProcessName; } catch { return "?"; }
    }

    /// <summary>All displays have their new numbers, not just the first ones.</summary>
    private static bool Shifted(List<Display> before, List<Display> now)
    {
        var by = now.Select(d => before.FirstOrDefault(b => b.Key == d.Key) is { } b ? (d.Bounds.L - b.Bounds.L, d.Bounds.T - b.Bounds.T) : ((int, int)?)null).ToList();
        return by.Count == before.Count && by.All(x => x != null && x == by[0]) && by[0] != (0, 0);
    }

    /// <summary>
    /// Which windows go to another display on purpose: those of the monitor that shows a console, and later back again. With
    /// <paramref name="Tuck"/> they wait there minimized instead of on top of what is on that display.
    /// </summary>
    public sealed record Moving(List<Saved> Windows, string From, string To, bool Back, bool Tuck = false);

    /// <summary>The console comes on, or this PC is back.</summary>
    public enum Trip { None, Away, Back }

    private static List<Goal> Goals(List<(IntPtr Handle, Display D)> all, Moving? moving, HashSet<uint>? only, Trip trip)
    {
        var off = WorkspaceOffset();
        var list = new List<Goal>();
        List<Goal> before;
        lock (GoalsLock) before = _goals;
        if (trip == Trip.Away) { Before.Clear(); After.Clear(); }
        foreach (var h in AppWindows())
        {
            GetWindowThreadProcessId(h, out var pid);
            if (only != null && !only.Contains(pid)) continue;
            // Not there yet from the switch just before this one: what it was on its way to counts.
            var goal = before.FirstOrDefault(g => g.H == h && g.Pid == pid);
            var spotted = Spotting(h, pid, all, off);
            int rank = moving?.Windows.FindIndex(w => (IntPtr)w.Hwnd == h && w.Pid == pid) ?? -1;
            bool tucked = rank >= 0 && moving!.Windows[rank].Tuck, open = tucked && moving!.Back && IsIconic(h);
            if (trip == Trip.Away && (goal != null ? new Spotted(pid, goal.Display, goal.At, goal.Shape) : spotted) is { } first) Before[h] = first;
            if (trip == Trip.Back && Before.TryGetValue(h, out var old) && old.Pid == pid && all.Any(d => d.D.Key == old.Display))
            {
                bool same = goal != null || spotted != null && After.TryGetValue(h, out var settled)
                    && (tucked ? settled.Pid == pid && settled.Display == spotted.Display : Untouched(settled, spotted, IsIconic(h))); // opening it is not moving it
                if (!same) Log.Write($"windows: {AppName(pid)} stays where you put it");
                if (same && (old.Shape != Shape.Full || spotted?.Shape == Shape.Full || open && !HasTitleBar(h)))
                {
                    list.Add(new() { H = h, Pid = pid, Display = old.Display, At = old.At, Shape = old.Shape, Moved = spotted?.Display != old.Display, Tucked = tucked, Open = open, Rank = rank, Name = AppName(pid) });
                    continue;
                }
                if (!same)
                {
                    if (spotted != null) list.Add(new() { H = h, Pid = pid, Display = spotted.Display, At = spotted.At, Shape = spotted.Shape, Name = AppName(pid) });
                    continue;
                }
            }
            if (goal == null)
            {
                if (spotted == null) continue;
                goal = new() { H = h, Pid = pid, Display = spotted.Display, At = spotted.At, Shape = spotted.Shape };
            }
            else goal = new() { H = h, Pid = pid, Display = goal.Display, At = goal.At, Shape = goal.Shape };
            goal.Name = AppName(pid);
            if (moving != null && goal.Display == moving.From && moving.Windows.FirstOrDefault(w => (IntPtr)w.Hwnd == h && w.Pid == pid) is { } saved
                && all.FirstOrDefault(d => d.D.Key == moving.From).D is { } from && all.FirstOrDefault(d => d.D.Key == moving.To).D is { } to)
            {
                goal.Display = to.Key; goal.Moved = true; goal.Tucked = tucked; goal.Open = open; goal.Rank = rank;
                var work = to.Work.Move(-to.Bounds.L, -to.Bounds.T);
                if (moving.Back && !saved.Full) goal.At = Inside(new Box(saved.X, saved.Y, saved.X + saved.W, saved.Y + saved.H).Move(work.L, work.T), work);
                else if (goal.Shape != Shape.Full)
                {
                    // The same spot, in proportion to the other display.
                    var was = from.Work.Move(-from.Bounds.L, -from.Bounds.T);
                    double fx = (double)work.W / Math.Max(1, was.W), fy = (double)work.H / Math.Max(1, was.H);
                    int l = work.L + (int)Math.Round((goal.At.L - was.L) * fx), t = work.T + (int)Math.Round((goal.At.T - was.T) * fy);
                    goal.At = Inside(new(l, t, l + (int)Math.Round(goal.At.W * fx), t + (int)Math.Round(goal.At.H * fy)), work);
                }
            }
            list.Add(goal);
        }
        return list;
    }

    /// <summary>
    /// A video in fullscreen gets the numbers its display will have, just before the change. Afterwards is too late: Chrome is busy for
    /// a second then and first goes to another display. Until the change it is out of sight, a fraction of a second.
    /// </summary>
    private static void Ahead(List<Goal> goals, string main)
    {
        var displays = Displays().Select(d => d.D).ToList();
        if (displays.FirstOrDefault(d => string.Equals(d.Key, main, StringComparison.OrdinalIgnoreCase)) is not { } to || to.Bounds is { L: 0, T: 0 }) return;
        var sent = new List<(IntPtr H, Box To)>();
        foreach (var g in goals.Where(g => g.Shape == Shape.Full && !g.Moved && !IsIconic(g.H) && !HasTitleBar(g.H)))
        {
            if (displays.FirstOrDefault(d => d.Key == g.Display) is not { } home) continue;
            var next = home.Bounds.Move(-to.Bounds.L, -to.Bounds.T);
            // Where another display is now Chrome would take the size of that one.
            if (displays.Any(d => next.L < d.Bounds.R && next.R > d.Bounds.L && next.T < d.Bounds.B && next.B > d.Bounds.T)) continue;
            SetWindowPos(g.H, IntPtr.Zero, next.L, next.T, next.W, next.H, PosNoZ | PosNoActivate | PosNoOwnerZ | PosAsync);
            sent.Add((g.H, next));
        }
        for (int i = 0; i < 20 && sent.Any(s => GetWindowRect(s.H, out var r) && Of(r) != s.To); i++) Thread.Sleep(10);
    }

    /// <summary>
    /// Changes the main display with <paramref name="change"/> and sees to it that every window is on the display where it belongs.
    /// Windows and the apps themselves keep moving windows for seconds after a switch, so this keeps looking and corrects each time.
    /// </summary>
    public static bool Keeping(string main, Func<bool> change, Moving? moving = null, Trip trip = Trip.None, HashSet<uint>? only = null, bool wait = true)
    {
        var (before, goals) = Physical(() => { var all = Displays(); return (all.Select(x => x.D).ToList(), Goals(all, moving, only, trip)); });
        Physical(() => { Anchor(goals); return 0; });
        int round;
        // From here on nobody takes a video that Windows shoves aside for one that left fullscreen.
        lock (GoalsLock) { round = ++_round; _goals = goals; }
        if (moving is { Tuck: true, Back: false }) Physical(() => { Tuck(goals); return 0; });
        bool? changed = null;
        Settled = Task.Run(async () =>
        {
            try
            {
                // The moment the numbers change a video in fullscreen has to get its new ones: Chrome looks where it is right then, and
                // would go to another display. The change itself takes a while, so this looks meanwhile.
                var now = before;
                for (var until = DateTime.UtcNow.AddSeconds(6); wait && DateTime.UtcNow < until && changed != false && !Shifted(before, now);)
                {
                    await Task.Delay(10);
                    now = Physical(() => Displays().Select(x => x.D).ToList());
                }
                if (changed == false) return;
                if (round != _round) return;
                if (now.FirstOrDefault(d => before.Any(b => b.Key == d.Key)) is { } one)
                {
                    var old = before.First(b => b.Key == one.Key);
                    Follow(goals.Where(g => g.Shape == Shape.Full).Select(g => (g.H, g.Pid, g.Display)), one.Bounds.L - old.Bounds.L, one.Bounds.T - old.Bounds.T);
                }
                var corrected = new Dictionary<string, int>();
                var end = DateTime.UtcNow.AddSeconds(8);
                for (var from = DateTime.UtcNow; DateTime.UtcNow < end && round == _round;)
                {
                    foreach (var name in Physical(() => Pass(goals))) corrected[name] = corrected.GetValueOrDefault(name) + 1;
                    await Task.Delay(DateTime.UtcNow - from < TimeSpan.FromSeconds(3) ? 25 : 150);
                }
                if (round != _round) return;
                if (trip == Trip.Away) Physical(() => { var d = Displays(); var o = WorkspaceOffset(); foreach (var g in goals) if (IsWindow(g.H) && Spotting(g.H, g.Pid, d, o) is { } s) After[g.H] = s; return 0; });
                var wrong = Physical(() => { var d = Displays(); return goals.Where(g => IsWindow(g.H) && !Right(g, d, out _)).Select(g => g.Name).ToList(); });
                Log.Write($"windows: {goals.Count} kept in place, corrected: {(corrected.Count == 0 ? "none" : string.Join(", ", corrected.Select(c => $"{c.Key} {c.Value}x")))}" +
                    (wrong.Count == 0 ? "" : $"; NOT in place: {string.Join(", ", wrong)}"));
            }
            catch (Exception e) { Log.Write("keeper: " + e.Message); }
            finally { lock (GoalsLock) if (round == _round) _goals = new(); }
        });
        Physical(() => { Ahead(goals, main); return 0; });
        changed = change();
        if (changed == false && moving is { Tuck: true, Back: false }) Physical(() => { foreach (var g in goals.Where(g => g.Tucked).OrderByDescending(g => g.Rank)) Open(g, null); return 0; });
        if (changed == false) Physical(() => { var d = Displays(); foreach (var g in goals.Where(g => g.Shape == Shape.Full && !g.Moved && !IsIconic(g.H))) if (d.FirstOrDefault(x => x.D.Key == g.Display).D is { } home) Cover(g.H, home); return 0; });
        return changed == true;
    }

    /// <summary>Minimizes the windows of the monitor that shows the console, before anything moves.</summary>
    private static void Tuck(List<Goal> goals)
    {
        var tuck = goals.Where(g => g.Tucked && !IsIconic(g.H)).ToList();
        var front = GetForegroundWindow();
        // The one in front last: that hands the keyboard to another window.
        foreach (var g in tuck.OrderBy(g => g.H == front)) ShowWindowAsync(g.H, g.H == front ? SwMinimize : SwShowMinNoActive);
        for (int i = 0; i < 40 && tuck.Any(g => !IsIconic(g.H)); i++) Thread.Sleep(10);
    }

    private static bool Opening(IntPtr h) { lock (GoalsLock) return _goals.Any(g => g.H == h && g.Open); }

    /// <summary>Opens a minimized window as it was, on top of the others there.</summary>
    private static void Open(Goal g, Display? home)
    {
        g.Open = false;
        if (!IsIconic(g.H)) return;
        var p = Get(g.H);
        p.ShowCmd = (p.Flags & WpfRestoreToMaximized) != 0 ? SwShowMaximized : SwShowNoActivate;
        p.Flags = WpfAsync;
        if (home != null && g.Shape != Shape.Full)
        {
            // What it remembers can still have the numbers or the size of the other display.
            var b = g.At.Move(home.Bounds.L, home.Bounds.T);
            var off = WorkspaceOffset();
            p.Normal = new Rect { Left = b.L - off.X, Top = b.T - off.Y, Right = b.R - off.X, Bottom = b.B - off.Y };
        }
        var focus = GetForegroundWindow();
        SetWindowPlacement(g.H, ref p);
        SetWindowPos(g.H, IntPtr.Zero, 0, 0, 0, 0, 1 | 2 | PosNoActivate | PosAsync); // no size, no move: only to the top
        if (focus != IntPtr.Zero && GetForegroundWindow() != focus) SetForegroundWindow(focus);
        g.Last = DateTime.UtcNow; g.Wrong = null; g.Tries = 0;
    }

    /// <summary>
    /// A maximized window remembers a spot to restore to, and after a switch Windows puts it on the display of that spot. Chrome in
    /// fullscreen counts as maximized, often with a spot on another display: it would jump there again and again. So that spot goes to
    /// its own display first; nothing of this is visible.
    /// </summary>
    private static void Anchor(List<Goal> goals)
    {
        var off = WorkspaceOffset();
        var displays = Displays();
        foreach (var g in goals)
        {
            if (g.Moved || IsIconic(g.H) || !IsZoomed(g.H) || displays.FirstOrDefault(d => d.D.Key == g.Display).D is not { } home) continue;
            var p = Get(g.H);
            var spot = Of(Shift(p.Normal, off.X, off.Y));
            if (home.Bounds.HasCenter(spot)) continue;
            int w = Math.Min(spot.W, home.Work.W * 3 / 4), h = Math.Min(spot.H, home.Work.H * 3 / 4);
            int l = home.Work.L + (home.Work.W - w) / 2, t = home.Work.T + (home.Work.H - h) / 2;
            g.At = new Box(l, t, l + w, t + h).Move(-home.Bounds.L, -home.Bounds.T);
            Spot(g.H, new(l, t, l + w, t + h));
        }
    }

    /// <summary>Only the spot a maximized window restores to; what you see stays as it is.</summary>
    private static void Spot(IntPtr h, Box b)
    {
        var off = WorkspaceOffset();
        GetWindowRect(h, out var was);
        var p = Get(h);
        p.Normal = new Rect { Left = b.L - off.X, Top = b.T - off.Y, Right = b.R - off.X, Bottom = b.B - off.Y };
        p.ShowCmd = SwShowMaximized; p.Flags = 0;
        var focus = GetForegroundWindow();
        SetWindowPlacement(h, ref p);
        if (GetWindowRect(h, out var now) && Of(now) != Of(was)) SetWindowPos(h, IntPtr.Zero, was.Left, was.Top, was.Right - was.Left, was.Bottom - was.Top, PosNoZ | PosNoActivate | PosNoOwnerZ);
        if (focus != IntPtr.Zero && GetForegroundWindow() != focus) SetForegroundWindow(focus);
    }

    /// <summary>A maximized window to another display in one go, without getting small in between.</summary>
    private static void Across(IntPtr h, Box spot, Display home, List<(IntPtr Handle, Display D)> displays)
    {
        GetWindowRect(h, out var r);
        var work = displays.FirstOrDefault(d => d.Handle == MonitorFromWindow(h, 2)).D?.Work ?? Of(r);
        // The border of a maximized window falls just outside the display.
        int edge = Math.Clamp(work.L - r.Left, 0, 16);
        SetWindowPos(h, IntPtr.Zero, home.Work.L - edge, home.Work.T - edge, home.Work.W + 2 * edge, home.Work.H + 2 * edge, PosNoZ | PosNoActivate | PosNoOwnerZ);
        var off = WorkspaceOffset();
        var p = Get(h);
        p.Normal = new Rect { Left = spot.L - off.X, Top = spot.T - off.Y, Right = spot.R - off.X, Bottom = spot.B - off.Y };
        p.ShowCmd = SwShowMaximized; p.Flags = 0;
        var focus = GetForegroundWindow();
        SetWindowPlacement(h, ref p);
        if (focus != IntPtr.Zero && GetForegroundWindow() != focus) SetForegroundWindow(focus);
    }

    /// <summary>One look at all windows: puts back what is not where it belongs, and says which.</summary>
    private static List<string> Pass(List<Goal> goals)
    {
        var fixedNow = new List<string>();
        var displays = Displays();
        var front = GetForegroundWindow();
        bool yours = GetAsyncKeyState(VkLeftButton) < 0 || GetAsyncKeyState(VkLeftWin) < 0 || GetAsyncKeyState(VkRightWin) < 0;
        // The minimized ones open together, once they are on their own display again: so they lie on each other as before.
        var closed = goals.Where(g => g.Open && IsWindow(g.H)).ToList();
        if (closed.Count > 0 && closed.All(g => Right(g, displays, out _) || DateTime.UtcNow - (g.Since ??= DateTime.UtcNow) > TimeSpan.FromSeconds(1.5)))
            foreach (var g in closed.OrderByDescending(g => g.Rank)) Open(g, displays.FirstOrDefault(d => d.D.Key == g.Display).D);
        foreach (var g in goals.ToList())
        {
            if (!IsWindow(g.H) || GetWindowThreadProcessId(g.H, out var pid) == 0 || pid != g.Pid) { goals.Remove(g); continue; }
            if (g.Shape == Shape.Full && HasTitleBar(g.H) && !IsIconic(g.H)) { goals.Remove(g); continue; } // you left fullscreen: see WatchFulls
            if (Right(g, displays, out var home) || home == null) { g.Wrong = null; continue; }
            if (yours && g.H == front) { goals.Remove(g); continue; } // you are moving it yourself
            // Windows and the app are often still busy putting it right themselves; a second try on top of that is what you would see.
            g.Wrong ??= DateTime.UtcNow;
            bool here = displays.FirstOrDefault(d => d.Handle == MonitorFromWindow(g.H, 2)).D?.Key == g.Display;
            bool onlySpot = here && g.Shape == Shape.Maximized && IsZoomed(g.H) && !IsIconic(g.H);
            bool video = g.Shape == Shape.Full && !IsIconic(g.H);
            if (DateTime.UtcNow - g.Wrong < TimeSpan.FromMilliseconds(video ? 0 : onlySpot ? 2500 : g.Moved ? 100 : here ? 500 : 250)) continue;
            if (g.Tries >= (video ? 30 : 8) || DateTime.UtcNow - g.Last < TimeSpan.FromMilliseconds(video ? 250 : g.Shape == Shape.Maximized ? 900 : 450)) continue; // give it a moment
            g.Tries++; g.Last = DateTime.UtcNow;
            if (onlySpot) Spot(g.H, g.At.Move(home.Bounds.L, home.Bounds.T));
            else if (g.Shape == Shape.Full && !IsIconic(g.H))
            {
                if (IsZoomed(g.H) && !home.Bounds.HasCenter(BoxOf(g.H, Get(g.H), WorkspaceOffset()))) Spot(g.H, Middle(home));
                Cover(g.H, home);
            }
            else if (g.Tries <= 3 && IsZoomed(g.H) && !IsIconic(g.H) && !here) Across(g.H, g.At.Move(home.Bounds.L, home.Bounds.T), home, displays);
            else if (g.Shape == Shape.Full) Place(g.H, (Get(g.H).Flags & WpfRestoreToMaximized) != 0 ? Middle(home) : home.Bounds);
            else Place(g.H, g.At.Move(home.Bounds.L, home.Bounds.T), g.Shape == Shape.Maximized);
            fixedNow.Add(g.Name);
        }
        return fixedNow;
    }

    private static bool Fills(Box b, Box work) => Math.Abs(b.L - work.L) <= 20 && Math.Abs(b.T - work.T) <= 20 && Math.Abs(b.R - work.R) <= 20 && Math.Abs(b.B - work.B) <= 20;
    private static Box Middle(Display d) => new(d.Work.L + d.Work.W / 8, d.Work.T + d.Work.H / 8, d.Work.R - d.Work.W / 8, d.Work.B - d.Work.H / 8);

    private static bool Right(Goal g, List<(IntPtr Handle, Display D)> displays, out Display? home)
    {
        home = displays.FirstOrDefault(d => d.D.Key == g.Display).D;
        if (home == null) return false;
        var key = home.Key;
        bool on = displays.FirstOrDefault(d => d.Handle == MonitorFromWindow(g.H, 2)).D?.Key == key;
        var box = BoxOf(g.H, Get(g.H), WorkspaceOffset());
        if (IsIconic(g.H)) return g.Shape == Shape.Full ? !g.Tucked || home.Bounds.HasCenter(box) : home.Bounds.HasCenter(box) && (g.Tries >= 4 || Math.Abs(box.W - g.At.W) <= 3 && Math.Abs(box.H - g.At.H) <= 3);
        if (g.Shape == Shape.Full) return on && IsFull(g.H, home.Bounds);
        if (IsZoomed(g.H) && g.Tucked && g.Tries < 4 && (Math.Abs(box.W - g.At.W) > 3 || Math.Abs(box.H - g.At.H) > 3)) return false; // the size it gets when you make it smaller
        if (IsZoomed(g.H)) return on && home.Bounds.HasCenter(box) && (g.Tries is 0 or >= 4 || GetWindowRect(g.H, out var seen) && Fills(Of(seen), home.Work));
        if (g.Shape == Shape.Maximized) return on; // you made it smaller yourself
        // Some apps have a size of their own: after a few times the right display is enough.
        if (g.Tries >= 4) return on;
        var want = g.At.Move(home.Bounds.L, home.Bounds.T);
        return Math.Abs(box.L - want.L) <= 3 && Math.Abs(box.T - want.T) <= 3 && Math.Abs(box.R - want.R) <= 3 && Math.Abs(box.B - want.B) <= 3;
    }

    /// <summary>The display with its corner at "x,y", for a test.</summary>
    public static string KeyAt(string corner) => Physical(() => Displays().First(d => $"{d.D.Bounds.L},{d.D.Bounds.T}" == corner).D.Key);

    private static bool Guarded(IntPtr h) { lock (GoalsLock) return _goals.Any(g => g.H == h); }

    /// <summary>A window in fullscreen goes over the whole of a display.</summary>
    private static bool Cover(IntPtr h, Display d) => SetWindowPos(h, IntPtr.Zero, d.Bounds.L, d.Bounds.T, d.Bounds.W, d.Bounds.H, PosNoZ | PosNoActivate | PosNoOwnerZ | PosAsync);

    /// <summary>Puts a window there; maximized stays maximized and minimized stays minimized.</summary>
    private static void Place(IntPtr h, Box b, bool maximize = false)
    {
        var off = WorkspaceOffset();
        var p = Get(h);
        p.Normal = new Rect { Left = b.L - off.X, Top = b.T - off.Y, Right = b.R - off.X, Bottom = b.B - off.Y };
        maximize |= IsZoomed(h);
        // Minimized, and maximized again when you open it.
        p.ShowCmd = IsIconic(h) ? SwShowMinNoActive : maximize ? SwShowMaximized : SwShowNoActivate;
        p.Flags = WpfAsync | (IsIconic(h) ? p.Flags & WpfRestoreToMaximized : 0);
        var focus = GetForegroundWindow();
        if (maximize && !IsIconic(h)) { p.ShowCmd = SwShowNoActivate; SetWindowPlacement(h, ref p); p.ShowCmd = SwShowMaximized; }
        SetWindowPlacement(h, ref p);
        if (focus != IntPtr.Zero && GetForegroundWindow() != focus) SetForegroundWindow(focus);
    }

    private static void Follow(IEnumerable<(IntPtr H, uint Pid, string Display)> fulls, int dx, int dy)
    {
        lock (FullsLock)
        {
            // One that was in fullscreen during an earlier switch is off by both.
            foreach (var w in Fulls.Values) { w.Dx += dx; w.Dy += dy; }
            foreach (var (h, pid, display) in fulls)
                if (!Fulls.TryGetValue(h, out var w) || w.Pid != pid) Fulls[h] = new() { Pid = pid, Display = display, Dx = dx, Dy = dy };
            if (_watching || Fulls.Count == 0) return;
            _watching = true;
        }
        _ = Task.Run(WatchFulls);
    }

    /// <summary>For a test on this PC, without changing the displays: this window is in fullscreen and its numbers are off by this much.</summary>
    public static async Task FollowOnly(IntPtr h, int dx, int dy, int seconds)
    {
        var key = Physical(() => Displays().First(d => d.Handle == MonitorFromWindow(h, 2)).D.Key);
        GetWindowThreadProcessId(h, out var pid);
        Follow(new[] { (h, pid, key) }, dx, dy);
        await Task.Delay(seconds * 1000);
    }

    /// <summary>Looks at the windows in fullscreen until they left it. Reading a few windows three times a second costs nothing you notice.</summary>
    private static async Task WatchFulls()
    {
        while (true)
        {
            await Task.Delay(300);
            try
            {
                lock (FullsLock)
                {
                    if (Fulls.Count == 0) { _watching = false; return; }
                    Physical(() =>
                    {
                        var displays = Displays();
                        foreach (var (h, w) in Fulls.ToList())
                        {
                            if (!IsWindow(h) || GetWindowThreadProcessId(h, out var pid) == 0 || pid != w.Pid) { Fulls.Remove(h); continue; }
                            if (IsIconic(h)) continue;
                            var on = displays.FirstOrDefault(d => d.Handle == MonitorFromWindow(h, 2)).D;
                            if (on == null) continue;
                            if (!HasTitleBar(h))
                            {
                                // Still in fullscreen, also when Windows shoved it aside. You may have taken it to another display that way.
                                if (IsFull(h, on.Bounds) && !Guarded(h)) w.Display = on.Key;
                                w.Left = null;
                                continue;
                            }
                            w.Left ??= DateTime.UtcNow;
                            var out_ = DateTime.UtcNow - w.Left.Value;
                            if (out_ < TimeSpan.FromMilliseconds(250)) continue; // on its way
                            GetWindowRect(h, out var r);
                            var now = IsZoomed(h) ? Of(Shift(Get(h).Normal, WorkspaceOffset().X, WorkspaceOffset().Y)) : Of(r);
                            // A maximized window can stand on the right display and still have an old spot to restore to.
                            if (IsZoomed(h) && on.Key != w.Display && displays.First(d => d.D.Key == w.Display).D.Bounds.HasCenter(now)) now = on.Bounds;
                            if (Correct(now, w.Display, w.Dx, w.Dy, displays.Select(d => d.D).ToList()) is { } to)
                            {
                                Place(h, to);
                                Log.Write($"windows: {AppName(w.Pid)} left fullscreen at an old spot, back on its own screen");
                                w.Left = DateTime.UtcNow;
                                if (++w.Tries >= 4) Fulls.Remove(h);
                            }
                            else if (out_ > TimeSpan.FromSeconds(2)) Fulls.Remove(h); // it is where it belongs
                        }
                        return 0;
                    });
                }
            }
            catch (Exception e) { Log.Write("fullscreen: " + e.Message); lock (FullsLock) Fulls.Clear(); }
        }
    }
}
