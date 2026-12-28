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
    [DllImport("user32.dll", EntryPoint = "GetSystemMetrics")] private static extern int Metric(int index);
    /// <summary>Where the desktop starts, counted from the main display: other numbers mean another main display.</summary>
    public static (int X, int Y) Origin() => Pixels(() => (Metric(76), Metric(77)));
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
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr h, ref Placement p);
    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")] public static extern int DpiOf(IntPtr h);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr m, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, ref MinMax l, uint flags, uint ms, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr m, ref MonitorInfo i);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int a, out Rect v, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr p, uint flags, StringBuilder s, ref uint n);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr p, ref uint n, StringBuilder s);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid iid, out IPropertyStore store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant v);

    [StructLayout(LayoutKind.Sequential)] private struct Placement { public int Length, Flags, ShowCmd, MinX, MinY, MaxX, MaxY; public Rect Normal; }
    [StructLayout(LayoutKind.Sequential)] private struct MinMax { public int A, B, SizeX, SizeY, PosX, PosY, MinX, MinY, MaxX, MaxY; }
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
    /// <summary>What you see of a window: its rectangle without the invisible borders.</summary>
    public static Rect? FrameOf(IntPtr h) => DwmGetWindowAttribute(h, 9, out Rect r, 16) == 0 ? r : null;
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

    /// <summary>
    /// Shows a window as maximized (3) or normal without the focus (4), with this as its normal place, in one go: it is not
    /// seen anywhere in between.
    /// </summary>
    /// <param name="full">Minimized: it opens maximized.</param>
    public static void Show(IntPtr h, int how, Rect n, bool full = false)
    {
        var i = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (GetMonitorInfoW(MonitorFromRect(ref n, 2), ref i))
        {
            int dx = i.Work.Left - i.Monitor.Left, dy = i.Work.Top - i.Monitor.Top;
            n.Left -= dx; n.Right -= dx; n.Top -= dy; n.Bottom -= dy;
        }
        var p = new Placement { Length = Marshal.SizeOf<Placement>(), Flags = full ? 6 : 4, ShowCmd = how, MinX = -1, MinY = -1, MaxX = -1, MaxY = -1, Normal = n }; // 4: do not wait for the app
        SetWindowPlacement(h, ref p);
    }

    public static int DpiAt(IntPtr monitor) => GetDpiForMonitor(monitor, 0, out uint x, out _) == 0 ? (int)x : 96;

    // The invisible borders of windows, at 100%, to know them while a window is maximized or minimized.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, Rect> Borders = new();

    /// <summary>The invisible borders on each side of a window that is, or will be, on a monitor with this scale.</summary>
    public static Rect BorderOf(IntPtr h, int dpi)
    {
        if (!IsIconic(h) && !IsZoomed(h) && GetWindowRect(h, out var o) && FrameOf(h) is { } f)
        {
            var now = new Rect { Left = f.Left - o.Left, Top = f.Top - o.Top, Right = o.Right - f.Right, Bottom = o.Bottom - f.Bottom };
            Borders[h] = Times(now, 96.0 / DpiOf(h));
            if (DpiOf(h) == dpi) return now;
        }
        if (!Borders.TryGetValue(h, out var b)) b = (Style(h) & 0x00C40000) == 0x00C40000 ? new Rect { Left = 7, Right = 7, Bottom = 7 } : default;
        return Times(b, dpi / 96.0);
        static Rect Times(Rect r, double f) => new() { Left = (int)Math.Round(r.Left * f), Top = (int)Math.Round(r.Top * f), Right = (int)Math.Round(r.Right * f), Bottom = (int)Math.Round(r.Bottom * f) };
    }

    /// <summary>What the app answers when Windows asks how small and large its window may be. Null when it is busy.</summary>
    public static Limit? LimitsOf(IntPtr h)
    {
        var m = new MinMax();
        if (SendMessageTimeoutW(h, 0x24, IntPtr.Zero, ref m, 2, 200, out _) == IntPtr.Zero) return null; // WM_GETMINMAXINFO
        var b = BorderOf(h, DpiOf(h));
        int bw = b.Left + b.Right, bh = b.Top + b.Bottom, style = Style(h);
        bool caption = (style & 0x00C00000) == 0x00C00000, noMax = caption && (style & 0x00010000) == 0;
        // A title bar without an edge to drag: one size only.
        if (noMax && (style & 0x00040000) == 0)
        {
            var r = IsIconic(h) ? NormalRect(h) : GetWindowRect(h, out var now) ? now : default;
            return new(r.W - bw, r.H - bh, r.W - bw, r.H - bh, true);
        }
        static int Max(int v) => v is <= 0 or > 15000 ? 0 : v;
        return new(Math.Max(0, m.MinX - bw), Math.Max(0, m.MinY - bh), Math.Max(0, Max(m.MaxX) - bw), Math.Max(0, Max(m.MaxY) - bh), noMax);
    }

    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo i);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [StructLayout(LayoutKind.Sequential)] private struct GuiInfo { public int Size, Flags; public IntPtr Active, Focus, Capture, Menu, MoveSize, Caret; public Rect CaretRect; }

    /// <summary>You are moving this window yourself: dragging it, clicking in it, or with a Windows key shortcut.</summary>
    public static bool InYourHands(IntPtr h)
    {
        var i = new GuiInfo { Size = Marshal.SizeOf<GuiInfo>() };
        if (GetGUIThreadInfo(GetWindowThreadProcessId(h, out _), ref i) && (i.Flags & 2) != 0) return true;
        return GetForegroundWindow() == h && (GetAsyncKeyState(1) != 0 || GetAsyncKeyState(0x5B) != 0 || GetAsyncKeyState(0x5C) != 0);
    }

    /// <summary>When you last clicked, or used Alt or the Windows key, as far as <see cref="Listen"/> was on.</summary>
    public static DateTime LastClick { get; private set; }
    private static long _until;
    private static int _listening;

    /// <summary>
    /// Looks for a minute whether you click. Windows does not tell afterwards that a key was down (the "pressed since the last
    /// time" of GetAsyncKeyState stays empty), so it is asked more often than a click is short.
    /// </summary>
    public static void Listen()
    {
        Interlocked.Exchange(ref _until, DateTime.UtcNow.AddMinutes(1).Ticks);
        if (Interlocked.Exchange(ref _listening, 1) == 1) return;
        new Thread(() =>
        {
            while (DateTime.UtcNow.Ticks < Interlocked.Read(ref _until))
            {
                if (new[] { 1, 0x12, 0x5B, 0x5C }.Any(k => GetAsyncKeyState(k) < 0)) LastClick = DateTime.UtcNow;
                Thread.Sleep(15);
            }
            Interlocked.Exchange(ref _listening, 0);
        }) { IsBackground = true }.Start();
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
