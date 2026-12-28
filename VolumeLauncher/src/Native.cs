using System.Runtime.InteropServices;
using System.Text;

namespace GameVolume;

internal static class Native
{
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder sb, ref uint size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    // The app id a window shows itself under (taskbar grouping); Chrome names its media session after it.
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint count);
        int GetAt(uint index, out PROPERTYKEY key);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid Fmtid; public uint Pid; }
    [StructLayout(LayoutKind.Sequential)] private struct PROPVARIANT { public ushort Vt; ushort r1, r2, r3; public IntPtr Ptr; public IntPtr Ptr2; }

    /// <summary>The window's AppUserModelID, or null when it sets none.</summary>
    public static string? WindowAppId(IntPtr hwnd)
    {
        try
        {
            var iid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0 || store == null) return null;
            try
            {
                var key = new PROPERTYKEY { Fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = 5 };
                if (store.GetValue(ref key, out var pv) != 0) return null;
                try { return pv.Vt == 31 ? Marshal.PtrToStringUni(pv.Ptr) : null; } // VT_LPWSTR
                finally { PropVariantClear(ref pv); }
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }

    public static RECT? MonitorOf(IntPtr hwnd)
    {
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info) ? info.Monitor : null;
    }

    /// <summary>True when the window covers its whole monitor, like a video in fullscreen.</summary>
    public static bool FillsMonitor(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var r)) return false;
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) return false;
        var m = info.Monitor;
        // Exactly the monitor: a maximized window reaches a few pixels past every edge (its hidden borders), which on a
        // monitor without a taskbar also "covers" it, but it is not fullscreen. Chrome (since 159) stays maximized in
        // fullscreen, only without its title bar and with exactly the size of the monitor.
        if (IsZoomed(hwnd) && ((GetWindowLongPtr(hwnd, -16).ToInt64() & 0xC00000) == 0xC00000
            || r.Left != m.Left || r.Top != m.Top || r.Right != m.Right || r.Bottom != m.Bottom)) return false;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    /// <summary>Presses keys together (modifiers first) and lets go in reverse, e.g. Ctrl+Alt+Shift+M.</summary>
    public static void Chord(params byte[] keys)
    {
        foreach (var k in keys) Press(k, 0);
        for (int i = keys.Length - 1; i >= 0; i--) Press(keys[i], 2);
    }

    /// <summary>With the key's scan code: a web page gets an empty KeyboardEvent.code without it, so it cannot tell which key it was.</summary>
    private static void Press(byte vk, uint flags) => keybd_event(vk, (byte)MapVirtualKey(vk, 0), flags, UIntPtr.Zero);

    public static void Tap(byte vk)
    {
        Press(vk, 0);
        Press(vk, 2);
    }

    public static string? ProcessPath(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>
    /// A hidden OBS that another app brought along in its AppData folder (Clipper records with one). It is not the
    /// user's OBS: muting it in the volume mixer silences its recordings, and closing it stops them.
    /// Clipper calls it clipper-recorder.exe since 0.8.2.
    /// </summary>
    public static bool IsBundledObs(string? path) =>
        path != null && System.IO.Path.GetFileNameWithoutExtension(path) is var name && Recorders.Contains(name, StringComparer.OrdinalIgnoreCase)
        && new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }
            .Select(Environment.GetFolderPath)
            .Any(dir => dir.Length > 0 && path.StartsWith(dir + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] Recorders = { "obs64", "clipper-recorder" };

    /// <summary>The processes of an app, without an OBS that belongs to another app. The caller disposes them.</summary>
    public static System.Diagnostics.Process[] AppProcesses(string app)
    {
        var all = System.Diagnostics.Process.GetProcessesByName(app);
        if (!Recorders.Contains(app, StringComparer.OrdinalIgnoreCase)) return all;
        var own = new List<System.Diagnostics.Process>();
        foreach (var p in all)
            if (IsBundledObs(ProcessPath((uint)p.Id))) p.Dispose(); else own.Add(p);
        return own.ToArray();
    }

    public static string WindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, 14, out int v, sizeof(int)) == 0 && v != 0;

    public static long WindowArea(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var r)) return 0;
        return (long)(r.Right - r.Left) * (r.Bottom - r.Top);
    }
}
