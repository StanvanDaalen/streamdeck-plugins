using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace F1;

/// <summary>
/// MultiViewer's and Ultimate F1 Viewer's own main windows. Both apps sometimes hide them (an Electron window
/// that is hidden, not minimised: on no desktop and not in the taskbar). Before a session opens (Race, Quali,
/// Session), they are shown on F1's desktop in their saved place on your main screen, and only then does the
/// setup open its streams: moving MultiViewer's main window while a setup opened put every stream in one place.
/// </summary>
public static class MainWindows
{
    /// <summary>Shows both main windows (when hidden or minimised) and puts them in their saved place.
    /// <paramref name="mvMainTitles"/>: MultiViewer's main window titles (its session page or home). Returns how
    /// many were changed.</summary>
    public static int ShowAndPlace(ICollection<string> mvMainTitles)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        int n = 0;
        // one per app: the first main window found
        foreach (var (h, title, uf1, visible) in Mains(mvMainTitles).GroupBy(x => x.Uf1).Select(g => g.First()))
        {
            if (!visible) ShowWindow(h, SW_SHOWNOACTIVATE);
            else if (IsIconic(h)) ShowWindow(h, SW_SHOWNOACTIVATE_RESTORE);
            var place = SavedPlace(uf1);
            if (place is { } p)
            {
                if (IsZoomed(h)) ShowWindow(h, SW_SHOWNOACTIVATE_RESTORE);
                SetWindowPos(h, IntPtr.Zero, p.X, p.Y, p.W, p.H, SWP_NOZORDER | SWP_NOACTIVATE);
                if (p.Max) ShowWindow(h, SW_MAXIMIZE);
            }
            Store.Log($"hoofdvenster eerst: {title}{(visible ? "" : " (was verborgen)")}{(place is { } q ? $" op {q.X},{q.Y} {q.W}x{q.H}" : " (geen opgeslagen plek)")}");
            n++;
        }
        return n;
    }

    private static List<(IntPtr H, string Title, bool Uf1, bool Visible)> Mains(ICollection<string> mvMainTitles)
    {
        var pids = new Dictionary<uint, bool>();
        foreach (var (name, uf1) in new[] { (MultiViewer.Process, false), (Uf1.Process, true) })
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name)) { pids[(uint)p.Id] = uf1; p.Dispose(); }
        var list = new List<(IntPtr, string, bool, bool)>();
        if (pids.Count == 0) return list;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.TryGetValue(pid, out var uf1)) return true;
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, sb.Capacity);
            var t = sb.ToString();
            bool main = uf1 ? t == "Ultimate Formula 1 Viewer" : t == "MultiViewer" || mvMainTitles.Contains(t);
            if (main) list.Add((h, t, uf1, IsWindowVisible(h)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private readonly record struct Rect4(int X, int Y, int W, int H, bool Max);

    /// <summary>Where the window goes: this plugin's saved place ("Save current positions"), else F1 Party's
    /// (per monitor); null when none is saved or it is off every screen now.</summary>
    private static Rect4? SavedPlace(bool uf1)
    {
        var monitors = Monitors();
        if ((uf1 ? Store.Current.PlaceUf1 : Store.Current.PlaceMultiViewer) is { } own)
        {
            var r = new Rect4(own.X, own.Y, own.Width, own.Height, own.Maximized);
            if (OnScreen(r, monitors)) return r;
        }
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "f1party", "windows.json");
            if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file))?[uf1 ? "PlaceUf1" : "PlaceMultiViewer"] is JsonObject p
                && (int?)p["Width"] is > 0 and var w && (int?)p["Height"] is > 0 and var h)
            {
                var m = monitors.FirstOrDefault(x => x.Device == (string?)p["Monitor"]);
                if (m.Device != null)
                {
                    var r = new Rect4(m.L + ((int?)p["X"] ?? 0), m.T + ((int?)p["Y"] ?? 0), w, h, (bool?)p["Maximized"] ?? false);
                    if (OnScreen(r, monitors)) return r;
                }
            }
        }
        catch (Exception e) { Store.Log("hoofdvenster: plek uit F1 Party niet te lezen: " + e.Message); }
        return null;
    }

    /// <summary>Most of the window (its middle) is on a screen.</summary>
    private static bool OnScreen(Rect4 r, List<(string Device, int L, int T, int R, int B)> monitors)
    {
        int cx = r.X + r.W / 2, cy = r.Y + r.H / 2;
        return monitors.Any(m => cx >= m.L && cx < m.R && cy >= m.T && cy < m.B);
    }

    private static List<(string Device, int L, int T, int R, int B)> Monitors()
    {
        var list = new List<(string, int, int, int, int)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref RECT r, IntPtr d) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(m, ref info)) list.Add((info.szDevice, info.rcMonitor.L, info.rcMonitor.T, info.rcMonitor.R, info.rcMonitor.B));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    private delegate bool MonitorEnumProc(IntPtr m, IntPtr dc, ref RECT r, IntPtr d);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc cb, IntPtr d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    private const int SW_SHOWNOACTIVATE = 4, SW_MAXIMIZE = 3, SW_SHOWNOACTIVATE_RESTORE = 9;
    private const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
}
