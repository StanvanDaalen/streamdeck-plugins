using System.Runtime.InteropServices;
using System.Text;

namespace VideoSnapKeys;

/// <summary>Brings the Chrome window with the video to the front and presses the key the extension waits for.</summary>
internal static class Windows
{
    private delegate bool EnumProc(IntPtr hwnd, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int how);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint how);

    public static IntPtr Front => GetForegroundWindow();

    /// <summary>Without what a window title leaves out or shows differently: direction marks and double spaces.</summary>
    private static string Plain(string s) =>
        string.Join(' ', new string(s.Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The browser window that shows the tab with this title; the topmost one when there are more.</summary>
    public static IntPtr Find(string title)
    {
        var wanted = Plain(title);
        var found = IntPtr.Zero;
        if (wanted.Length == 0) return found;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var s = new StringBuilder(1024);
            GetClassName(h, s, s.Capacity);
            if (s.ToString() != "Chrome_WidgetWin_1") return true;
            GetWindowText(h, s, s.Capacity);
            if (!Plain(s.ToString()).StartsWith(wanted, StringComparison.Ordinal)) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>In front within a second or so; false when Windows does not allow it.</summary>
    public static async Task<bool> Activate(IntPtr hwnd)
    {
        if (!IsWindow(hwnd)) return false;
        if (Front == hwnd) return true;
        bool minimized = IsIconic(hwnd);
        if (minimized) ShowWindowAsync(hwnd, 9);
        for (int i = 0; i < 24; i++)
        {
            if (Front == hwnd) { await Task.Delay(minimized ? 200 : 60); return true; }
            if (i % 8 == 0)
            {
                // Windows only allows this right after a key press. The unassigned key in between keeps Alt from opening a menu.
                keybd_event(0x12, 0, 0, UIntPtr.Zero);
                keybd_event(0xE8, 0, 0, UIntPtr.Zero);
                keybd_event(0xE8, 0, 2, UIntPtr.Zero);
                keybd_event(0x12, 0, 2, UIntPtr.Zero);
                SetForegroundWindow(hwnd);
            }
            await Task.Delay(50);
        }
        return false;
    }

    /// <summary>Ctrl+Shift+F24, the key for picture-in-picture and fullscreen that content.js of the extension listens to.</summary>
    public static void PressKey()
    {
        byte[] keys = [0x11, 0x10, 0x87];
        foreach (var k in keys) keybd_event(k, (byte)MapVirtualKey(k, 0), 0, UIntPtr.Zero);
        foreach (var k in keys.Reverse()) keybd_event(k, (byte)MapVirtualKey(k, 0), 2, UIntPtr.Zero);
    }
}
