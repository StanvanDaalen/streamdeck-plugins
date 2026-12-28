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

    /// <summary>A window as it was before the switch.</summary>
    private sealed record Seen(IntPtr H, uint Pid, string Display, Box Rect, Box Origin, bool Full);

    /// <summary>A window in fullscreen: the display it is on, and how far the numbers it remembers are off by now.</summary>
    private sealed class Watched { public required uint Pid; public required string Display; public int Dx, Dy; public DateTime? Left; }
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

    /// <summary>Changes the main display with <paramref name="change"/> and sees to it that every window stays on its own display.</summary>
    public static bool Keeping(Func<bool> change)
    {
        var (before, seen) = Physical(() =>
        {
            var all = Displays();
            var off = WorkspaceOffset();
            var list = new List<Seen>();
            foreach (var h in AppWindows())
            {
                var p = Get(h);
                if (all.FirstOrDefault(d => d.Handle == MonitorOf(h, p, off)) is not { D: { } d }) continue;
                GetWindowThreadProcessId(h, out var pid);
                GetWindowRect(h, out var r);
                list.Add(new(h, pid, d.Key, IsIconic(h) || IsZoomed(h) ? Of(Shift(p.Normal, off.X, off.Y)) : Of(r), d.Bounds, IsFull(h, d.Bounds)));
            }
            return (all.Select(x => x.D).ToList(), list);
        });
        if (!change()) return false;
        Settled = Task.Run(async () =>
        {
            try
            {
                // Wait for the new numbers, and until they stay.
                var now = before;
                for (int i = 0, same = 0; i < 25 && same < 3; i++)
                {
                    await Task.Delay(100);
                    var next = Physical(() => Displays().Select(x => x.D).ToList());
                    same = next.SequenceEqual(now) && !next.SequenceEqual(before) ? same + 1 : 0;
                    now = next;
                }
                if (seen.Count == 0 || now.FirstOrDefault(d => before.Any(b => b.Key == d.Key)) is not { } one) return;
                var old = before.First(b => b.Key == one.Key);
                int dx = one.Bounds.L - old.Bounds.L, dy = one.Bounds.T - old.Bounds.T;
                if (dx == 0 && dy == 0) return;
                Follow(seen.Where(s => s.Full).Select(s => (s.H, s.Pid, s.Display)), dx, dy);
                await Task.Delay(400);
                int back = Physical(() => seen.Count(s => PutBack(s, now)));
                Log.Write($"windows: {seen.Count} looked at, {seen.Count(s => s.Full)} in fullscreen, {back} put back on their own screen");
            }
            catch (Exception e) { Log.Write("keeper: " + e.Message); }
        });
        return true;
    }

    /// <summary>Puts a window that ended up on another display back; one that is still on its own is left alone.</summary>
    private static bool PutBack(Seen s, List<Display> now)
    {
        if (!IsWindow(s.H) || GetWindowThreadProcessId(s.H, out var pid) == 0 || pid != s.Pid) return false;
        var off = WorkspaceOffset();
        var p = Get(s.H);
        var mon = MonitorOf(s.H, p, off);
        if (Displays().FirstOrDefault(d => d.Handle == mon) is { D: { } on } && on.Key == s.Display) return false;
        if (now.FirstOrDefault(d => d.Key == s.Display) is not { } home) return false;
        if (s.Full) return Cover(s.H, home);
        Place(s.H, Inside(s.Rect.Move(home.Bounds.L - s.Origin.L, home.Bounds.T - s.Origin.T), home.Work));
        return true;
    }

    /// <summary>A window in fullscreen goes over the whole of a display.</summary>
    private static bool Cover(IntPtr h, Display d) => SetWindowPos(h, IntPtr.Zero, d.Bounds.L, d.Bounds.T, d.Bounds.W, d.Bounds.H, PosNoZ | PosNoActivate | PosNoOwnerZ | PosAsync);

    /// <summary>Puts a window there; maximized stays maximized and minimized stays minimized.</summary>
    private static void Place(IntPtr h, Box b)
    {
        var off = WorkspaceOffset();
        var p = Get(h);
        p.Normal = new Rect { Left = b.L - off.X, Top = b.T - off.Y, Right = b.R - off.X, Bottom = b.B - off.Y };
        p.ShowCmd = IsIconic(h) ? SwShowMinNoActive : IsZoomed(h) ? SwShowMaximized : SwShowNoActivate;
        p.Flags = WpfAsync;
        var focus = GetForegroundWindow();
        if (IsZoomed(h) && !IsIconic(h)) { p.ShowCmd = SwShowNoActivate; SetWindowPlacement(h, ref p); p.ShowCmd = SwShowMaximized; }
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
                            // Still in fullscreen; you may have taken it to another display that way.
                            if (IsFull(h, on.Bounds)) { w.Display = on.Key; w.Left = null; continue; }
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
                                Log.Write($"windows: one left fullscreen at an old spot, back on its own screen");
                                Fulls.Remove(h);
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
