using System.Runtime.InteropServices;

namespace GameVolume;

/// <summary>
/// Windows of the Video Snap extension: a browser window in fullscreen with its video on one side of the monitor and
/// another window over the rest. Video Snap marks them, so they are known here.
/// </summary>
internal static class SideVideo
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string name);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    public static bool IsOn(IntPtr hwnd) => hwnd != IntPtr.Zero && GetProp(hwnd, "SideVideoHelper") != IntPtr.Zero;

    /// <summary>Its video is in sight, also while the window beside it has the focus.</summary>
    public static bool InSight(IntPtr hwnd)
    {
        if (!IsOn(hwnd) || Native.IsIconic(hwnd) || Native.MonitorOf(hwnd) is not { } m) return false;
        int w = m.Right - m.Left, h = m.Bottom - m.Top, side = (int)GetProp(hwnd, "SideVideoSide"); // 1 left or top, 2 right or bottom, 3 whole, 4 middle of three
        var p = new POINT { X = m.Left + w / 2, Y = m.Top + h / 2 };
        if (side != 3 && w > h) p.X = side == 2 ? m.Right - h * 8 / 9 : m.Left + h * 8 / 9;
        else if (side is not (3 or 4)) p.Y = side == 2 ? m.Bottom - w * 9 / 32 : m.Top + w * 9 / 32;
        return GetAncestor(WindowFromPoint(p), 2) == hwnd; // GA_ROOT
    }
}
