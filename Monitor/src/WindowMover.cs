using System.Runtime.InteropServices;
using System.Text;

namespace MonitorPlugin;

/// <summary>
/// Moves the app windows off a monitor that switched to another device (a console), onto the new main display, and
/// back again later. Only ordinary app windows move (what Alt+Tab shows): no tool windows, no taskbar or desktop,
/// nothing on another virtual desktop. Position and size are kept relative to the work area, maximized windows stay
/// maximized and minimized windows stay minimized (they restore on the new display).
/// </summary>
public static partial class WindowMover
{
    /// <summary>A window that was moved: where it was on the monitor it came from, relative to that monitor's work area.</summary>
    public sealed class Saved
    {
        public long Hwnd { get; set; }
        public uint Pid { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int W { get; set; }
        public int H { get; set; }
        public int SrcW { get; set; }   // size of the work area it came from
        public int SrcH { get; set; }
        public bool Full { get; set; }  // it was in fullscreen: that stays, on the other display
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Placement { public int Length; public int Flags; public int ShowCmd; public Point Min; public Point Max; public Rect Normal; }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    private delegate bool EnumMonitorsProc(IntPtr hmon, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, EnumMonitorsProc proc, IntPtr data);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hmon, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect rect, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point pt, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref Placement p);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hwnd, ref Placement p);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    private const uint MonitorDefaultToNull = 0, MonitorDefaultToPrimary = 1, GwOwner = 4;
    private const int GwlStyle = -16, GwlExStyle = -20, DwmaCloaked = 14;
    private const long WsChild = 0x40000000, WsExToolWindow = 0x80, WsExAppWindow = 0x40000, WsExNoActivate = 0x08000000;
    private const int SwShowNoActivate = 4, SwShowMaximized = 3, SwShowMinNoActive = 7, WpfAsync = 4;
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
        { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow" };

    /// <summary>Runs with real (physical) pixel coordinates, whatever the plugin's own DPI mode is.</summary>
    private static T Physical<T>(Func<T> action)
    {
        var old = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        try { return action(); }
        finally { if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }

    /// <summary>Monitor handle and work area of the display with this key (device path, as used for DDC).</summary>
    private static (IntPtr Handle, Rect Work)? Find(string key)
    {
        (IntPtr, Rect)? found = null;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hmon, _, _, _) =>
        {
            if (!string.Equals(Ddc.Identify(hmon).Key, key, StringComparison.OrdinalIgnoreCase)) return true;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(hmon, ref info)) found = (hmon, info.Work);
            return found == null;
        }, IntPtr.Zero);
        return found;
    }

    // Window placement uses workspace coordinates: screen coordinates shifted by the main display's taskbar (when it is on the left or top).
    private static Point WorkspaceOffset()
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromPoint(default, MonitorDefaultToPrimary), ref info);
        return new Point { X = info.Work.Left - info.Monitor.Left, Y = info.Work.Top - info.Monitor.Top };
    }

    /// <summary>The windows Alt+Tab would show on this desktop: visible, not cloaked, no tool windows, no shell.</summary>
    private static List<IntPtr> AppWindows()
    {
        var shell = GetShellWindow();
        uint self = (uint)Environment.ProcessId;
        var list = new List<IntPtr>();
        var cls = new StringBuilder(64);
        EnumWindows((h, _) =>
        {
            if (h == shell || !IsWindowVisible(h)) return true;
            long style = (long)GetWindowLongPtr(h, GwlStyle), ex = (long)GetWindowLongPtr(h, GwlExStyle);
            if ((style & WsChild) != 0 || (ex & WsExToolWindow) != 0) return true;
            if ((ex & WsExNoActivate) != 0 && (ex & WsExAppWindow) == 0) return true;
            if (GetWindow(h, GwOwner) != IntPtr.Zero && (ex & WsExAppWindow) == 0) return true;
            if (DwmGetWindowAttribute(h, DwmaCloaked, out int cloaked, 4) == 0 && cloaked != 0) return true;
            if (GetWindowTextLength(h) == 0) return true;
            cls.Clear(); GetClassName(h, cls, cls.Capacity);
            if (ShellClasses.Contains(cls.ToString())) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (pid == self) return true;
            list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    /// <summary>Window title, for the --windows-info check only (never logged during normal use).</summary>
    public static string Title(Saved w)
    {
        var sb = new StringBuilder(256);
        GetWindowText((IntPtr)w.Hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static Placement Get(IntPtr h)
    {
        var p = new Placement { Length = Marshal.SizeOf<Placement>() };
        GetWindowPlacement(h, ref p);
        return p;
    }

    /// <summary>The monitor a window is on; for a minimized window, the one it restores to.</summary>
    private static IntPtr MonitorOf(IntPtr h, Placement p, Point off)
    {
        if (!IsIconic(h)) return MonitorFromWindow(h, MonitorDefaultToNull);
        var r = Shift(p.Normal, off.X, off.Y);
        return MonitorFromRect(ref r, MonitorDefaultToNull);
    }

    private static Rect Shift(Rect r, int dx, int dy) => new() { Left = r.Left + dx, Top = r.Top + dy, Right = r.Right + dx, Bottom = r.Bottom + dy };

    /// <summary>Notes every app window on the monitor with this key, before the main display changes.</summary>
    public static List<Saved> Capture(string sourceKey) => Physical(() =>
    {
        var result = new List<Saved>();
        if (Find(sourceKey) is not { } src) return result;
        var off = WorkspaceOffset();
        foreach (var h in AppWindows())
        {
            var p = Get(h);
            if (MonitorOf(h, p, off) != src.Handle) continue;
            var n = Shift(p.Normal, off.X, off.Y);   // screen coordinates
            GetWindowThreadProcessId(h, out var pid);
            result.Add(new Saved
            {
                Hwnd = (long)h, Pid = pid,
                X = n.Left - src.Work.Left, Y = n.Top - src.Work.Top, W = n.Right - n.Left, H = n.Bottom - n.Top,
                SrcW = src.Work.Right - src.Work.Left, SrcH = src.Work.Bottom - src.Work.Top,
                Full = Displays().FirstOrDefault(d => d.Handle == src.Handle).D is { } on && IsFull(h, on.Bounds),
            });
        }
        Log.Write($"windows: {result.Count} on the switched monitor");
        return result;
    });

    /// <summary>
    /// Moves the saved windows that are still on <paramref name="fromKey"/> to <paramref name="toKey"/>. Forward the
    /// spot is scaled to the new work area; back (<paramref name="back"/>) each window returns to its exact old spot.
    /// </summary>
    public static int Move(List<Saved> windows, string fromKey, string toKey, bool back) => Physical(() =>
    {
        if (windows.Count == 0 || Find(fromKey) is not { } from || Find(toKey) is not { } to) return 0;
        var off = WorkspaceOffset();
        var focus = GetForegroundWindow();
        int moved = 0;
        foreach (var w in windows)
        {
            var h = (IntPtr)w.Hwnd;
            if (!IsWindow(h) || GetWindowThreadProcessId(h, out var pid) == 0 || pid != w.Pid) continue;   // closed, or a new window with the old handle
            var p = Get(h);
            if (MonitorOf(h, p, off) != from.Handle) continue;   // the user moved it elsewhere already

            if (Displays() is var all && all.FirstOrDefault(d => d.Handle == from.Handle).D is { } was && IsFull(h, was.Bounds)
                && all.FirstOrDefault(d => d.Handle == to.Handle).D is { } next)
            {
                // Leaving fullscreen later, it still knows its old spot: the keeper sees to that.
                if (Cover(h, next)) moved++;
                continue;
            }

            int tw = to.Work.Right - to.Work.Left, th = to.Work.Bottom - to.Work.Top;
            int x, y, width, height;
            if (back && !w.Full) (x, y, width, height) = (w.X, w.Y, w.W, w.H);
            else if (back)
            {
                // It went over in fullscreen and left that there: the spot it has now, in proportion.
                var n = Shift(p.Normal, off.X, off.Y);
                double fx = (double)tw / Math.Max(1, from.Work.Right - from.Work.Left), fy = (double)th / Math.Max(1, from.Work.Bottom - from.Work.Top);
                (x, y, width, height) = ((int)Math.Round((n.Left - from.Work.Left) * fx), (int)Math.Round((n.Top - from.Work.Top) * fy), (int)Math.Round((n.Right - n.Left) * fx), (int)Math.Round((n.Bottom - n.Top) * fy));
            }
            else
            {
                double fx = w.SrcW > 0 ? (double)tw / w.SrcW : 1, fy = w.SrcH > 0 ? (double)th / w.SrcH : 1;
                (x, y, width, height) = ((int)Math.Round(w.X * fx), (int)Math.Round(w.Y * fy), (int)Math.Round(w.W * fx), (int)Math.Round(w.H * fy));
            }
            // Keep it inside the new work area, so no title bar ends up out of reach (with room for the invisible resize border).
            const int border = 16;
            width = Math.Clamp(width, 1, tw + 2 * border); height = Math.Clamp(height, 1, th + border);
            x = Math.Clamp(x, -border, tw - width + border); y = Math.Clamp(y, 0, th - height + border);
            var screen = new Rect { Left = to.Work.Left + x, Top = to.Work.Top + y, Right = to.Work.Left + x + width, Bottom = to.Work.Top + y + height };

            p.Normal = Shift(screen, -off.X, -off.Y);
            p.ShowCmd = IsIconic(h) ? SwShowMinNoActive : IsZoomed(h) ? SwShowMaximized : SwShowNoActivate;
            p.Flags = WpfAsync;   // a hung app never blocks the plugin
            if (SetWindowPlacement(h, ref p)) moved++;
        }
        // Maximizing activates a window; give the focus back to whatever had it.
        if (focus != IntPtr.Zero && GetForegroundWindow() != focus) SetForegroundWindow(focus);
        Log.Write($"windows: {moved} of {windows.Count} moved {(back ? "back" : "to the main display")}");
        return moved;
    });
}
