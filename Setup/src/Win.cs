using System.Runtime.InteropServices;
using System.Text;

namespace SetupKey;

[StructLayout(LayoutKind.Sequential)]
internal struct Rect
{
    public int Left, Top, Right, Bottom;
    public readonly int W => Right - Left;
    public readonly int H => Bottom - Top;
}

/// <summary>The Windows calls for finding, reading and moving windows.</summary>
internal static class Win
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int InternalGetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetPropW(IntPtr h, string name);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect r, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref Placement p);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr m, ref MonitorInfo i);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr p, uint flags, StringBuilder s, ref uint n);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr p, ref uint n, StringBuilder s);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid iid, out IPropertyStore store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant v);

    [StructLayout(LayoutKind.Sequential)] private struct Placement { public int Length, Flags, ShowCmd, MinX, MinY, MaxX, MaxY; public Rect Normal; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct PropertyKey { public Guid Id; public uint Pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Ptr; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint n);
        [PreserveSig] int GetAt(uint i, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant v);
    }

    /// <summary>Everything in physical pixels, whatever the scale of a monitor is.</summary>
    public static T Pixels<T>(Func<T> f)
    {
        var old = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try { return f(); }
        finally { if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }

    public static int Style(IntPtr h) => GetWindowLong(h, -16);
    public static int ExStyle(IntPtr h) => GetWindowLong(h, -20);
    public static bool Cloaked(IntPtr h) => DwmGetWindowAttribute(h, 14, out int v, 4) == 0 && v != 0;
    public static bool Prop(IntPtr h, string name) => GetPropW(h, name) != IntPtr.Zero;
    public static string ClassOf(IntPtr h) { var s = new StringBuilder(256); GetClassNameW(h, s, 256); return s.ToString(); }
    public static string TitleOf(IntPtr h) { var s = new StringBuilder(1024); InternalGetWindowText(h, s, 1024); return s.ToString(); }

    public static (string Exe, string PackagedId) ProcessOf(IntPtr h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        var p = OpenProcess(0x1000, false, pid); // QUERY_LIMITED_INFORMATION
        if (p == IntPtr.Zero) return ("", "");
        try
        {
            var path = new StringBuilder(1024);
            uint n = 1024;
            string exe = QueryFullProcessImageNameW(p, 0, path, ref n) ? path.ToString() : "";
            var id = new StringBuilder(512);
            n = 512;
            return (exe, GetApplicationUserModelId(p, ref n, id) == 0 ? id.ToString() : "");
        }
        finally { CloseHandle(p); }
    }

    /// <summary>The app id a window gives itself: Chrome's says which profile it is ("Chrome.UserData.Profile10").</summary>
    public static string AppIdOf(IntPtr h)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(h, ref iid, out var store) != 0) return "";
        try
        {
            var key = new PropertyKey { Id = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = 5 };
            if (store.GetValue(ref key, out var v) != 0) return "";
            try { return v.Type == 31 ? Marshal.PtrToStringUni(v.Ptr) ?? "" : ""; }
            finally { PropVariantClear(ref v); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    /// <summary>Where the window is when it is neither maximized nor minimized, in screen pixels.</summary>
    public static Rect NormalRect(IntPtr h)
    {
        var p = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(h, ref p)) { GetWindowRect(h, out var r); return r; }
        // Windows counts these from the work area, which differs with a taskbar at the top or left.
        var n = p.Normal;
        var i = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (GetMonitorInfoW(MonitorFromRect(ref n, 2), ref i))
        {
            int dx = i.Work.Left - i.Monitor.Left, dy = i.Work.Top - i.Monitor.Top;
            n.Left += dx; n.Right += dx; n.Top += dy; n.Bottom += dy;
        }
        return n;
    }

    public static IntPtr MonitorAt(Rect r) => MonitorFromRect(ref r, 2);

    /// <summary>A window over the whole monitor without a title bar: a game, a video or a presentation in fullscreen.</summary>
    public static bool Fullscreen(IntPtr h)
    {
        if (IsIconic(h) || (Style(h) & 0x00C00000) == 0x00C00000) return false;
        var i = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetWindowRect(h, out var r) && GetMonitorInfoW(MonitorFromWindow(h, 2), ref i)
            && r.Left <= i.Monitor.Left && r.Top <= i.Monitor.Top && r.Right >= i.Monitor.Right && r.Bottom >= i.Monitor.Bottom;
    }
}
