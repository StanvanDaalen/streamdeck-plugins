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
        public bool Exact = true; public int Tries; public DateTime Last; public string Name = "";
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

    private static bool HasTitleBar(IntPtr h) => ((long)GetWindowLongPtr(h, GwlStyle) & 0x00C00000) == 0x00C00000;

    private static string AppName(uint pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.ProcessName; } catch { return "?"; }
    }

    /// <summary>Which windows go to another display on purpose: those of the monitor that shows a console, and later back again.</summary>
    public sealed record Moving(List<Saved> Windows, string From, string To, bool Back);

    private static List<Goal> Goals(List<(IntPtr Handle, Display D)> all, Moving? moving, HashSet<uint>? only)
    {
        var off = WorkspaceOffset();
        var list = new List<Goal>();
        List<Goal> before;
        lock (GoalsLock) before = _goals;
        foreach (var h in AppWindows())
        {
            GetWindowThreadProcessId(h, out var pid);
            if (only != null && !only.Contains(pid)) continue;
            var p = Get(h);
            // Not there yet from the switch just before this one: what it was on its way to counts.
            var goal = before.FirstOrDefault(g => g.H == h && g.Pid == pid);
            if (goal == null)
            {
                if (all.FirstOrDefault(d => d.Handle == MonitorOf(h, p, off)) is not { D: { } d }) continue;
                goal = new() { H = h, Pid = pid, Display = d.Key, At = BoxOf(h, p, off).Move(-d.Bounds.L, -d.Bounds.T), Shape = IsFull(h, d.Bounds) ? Shape.Full : IsZoomed(h) ? Shape.Maximized : Shape.Normal };
            }
            else goal = new() { H = h, Pid = pid, Display = goal.Display, At = goal.At, Shape = goal.Shape, Exact = goal.Exact };
            goal.Name = AppName(pid);
            if (moving != null && goal.Display == moving.From && moving.Windows.FirstOrDefault(w => (IntPtr)w.Hwnd == h && w.Pid == pid) is { } saved
                && all.FirstOrDefault(d => d.D.Key == moving.From).D is { } from && all.FirstOrDefault(d => d.D.Key == moving.To).D is { } to)
            {
                goal.Display = to.Key;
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
    /// Changes the main display with <paramref name="change"/> and sees to it that every window is on the display where it belongs.
    /// Windows and the apps themselves keep moving windows for seconds after a switch, so this keeps looking and corrects each time.
    /// </summary>
    public static bool Keeping(Func<bool> change, Moving? moving = null, HashSet<uint>? only = null, bool wait = true)
    {
        var (before, goals) = Physical(() => { var all = Displays(); return (all.Select(x => x.D).ToList(), Goals(all, moving, only)); });
        int round;
        // From here on nobody takes a video that Windows shoves aside for one that left fullscreen.
        lock (GoalsLock) { round = ++_round; _goals = goals; }
        if (!change()) { lock (GoalsLock) if (round == _round) _goals = new(); return false; }
        Settled = Task.Run(async () =>
        {
            try
            {
                // Wait for the new numbers, and until they stay.
                var now = before;
                for (int i = 0, same = 0; wait && i < 25 && same < 2; i++)
                {
                    await Task.Delay(100);
                    var next = Physical(() => Displays().Select(x => x.D).ToList());
                    same = next.SequenceEqual(now) && !next.SequenceEqual(before) ? same + 1 : 0;
                    now = next;
                }
                if (round != _round) return;
                if (now.FirstOrDefault(d => before.Any(b => b.Key == d.Key)) is { } one)
                {
                    var old = before.First(b => b.Key == one.Key);
                    Follow(goals.Where(g => g.Shape == Shape.Full).Select(g => (g.H, g.Pid, g.Display)), one.Bounds.L - old.Bounds.L, one.Bounds.T - old.Bounds.T);
                }
                var corrected = new Dictionary<string, int>();
                var end = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < end && round == _round)
                {
                    foreach (var name in Physical(() => Pass(goals))) corrected[name] = corrected.GetValueOrDefault(name) + 1;
                    await Task.Delay(200);
                }
                if (round != _round) return;
                var wrong = Physical(() => { var d = Displays(); return goals.Where(g => IsWindow(g.H) && !Right(g, d, out _)).Select(g => g.Name).ToList(); });
                Log.Write($"windows: {goals.Count} kept in place, corrected: {(corrected.Count == 0 ? "none" : string.Join(", ", corrected.Select(c => $"{c.Key} {c.Value}x")))}" +
                    (wrong.Count == 0 ? "" : $"; NOT in place: {string.Join(", ", wrong)}"));
            }
            catch (Exception e) { Log.Write("keeper: " + e.Message); }
            finally { lock (GoalsLock) if (round == _round) _goals = new(); }
        });
        return true;
    }

    /// <summary>One look at all windows: puts back what is not where it belongs, and says which.</summary>
    private static List<string> Pass(List<Goal> goals)
    {
        var fixedNow = new List<string>();
        var displays = Displays();
        var front = GetForegroundWindow();
        bool yours = GetAsyncKeyState(VkLeftButton) < 0 || GetAsyncKeyState(VkLeftWin) < 0 || GetAsyncKeyState(VkRightWin) < 0;
        foreach (var g in goals.ToList())
        {
            if (!IsWindow(g.H) || GetWindowThreadProcessId(g.H, out var pid) == 0 || pid != g.Pid) { goals.Remove(g); continue; }
            if (g.Shape == Shape.Full && HasTitleBar(g.H) && !IsIconic(g.H)) { goals.Remove(g); continue; } // you left fullscreen: see WatchFulls
            if (Right(g, displays, out var home) || home == null) continue;
            if (yours && g.H == front) { goals.Remove(g); continue; } // you are moving it yourself
            if (g.Tries >= 8 || DateTime.UtcNow - g.Last < TimeSpan.FromMilliseconds(450)) continue; // give it a moment
            g.Tries++; g.Last = DateTime.UtcNow;
            if (g.Shape == Shape.Full && !IsIconic(g.H)) Cover(g.H, home);
            else Place(g.H, g.At.Move(home.Bounds.L, home.Bounds.T), g.Shape == Shape.Maximized);
            fixedNow.Add(g.Name);
        }
        return fixedNow;
    }

    private static bool Right(Goal g, List<(IntPtr Handle, Display D)> displays, out Display? home)
    {
        home = displays.FirstOrDefault(d => d.D.Key == g.Display).D;
        if (home == null) return false;
        var key = home.Key;
        bool on = displays.FirstOrDefault(d => d.Handle == MonitorFromWindow(g.H, 2)).D?.Key == key;
        var box = BoxOf(g.H, Get(g.H), WorkspaceOffset());
        if (IsIconic(g.H)) return g.Shape == Shape.Full || home.Bounds.HasCenter(box);
        if (g.Shape == Shape.Full) return on && IsFull(g.H, home.Bounds);
        if (IsZoomed(g.H)) return on && home.Bounds.HasCenter(box);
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
