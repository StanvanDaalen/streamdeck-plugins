using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Where a window opens: on which monitor, and on which part of it (full screen, a half or a quarter). Shared by
/// Volume &amp; Launcher (App Key, Game Key), Better Spotify Dial and Discord Control.
///
/// Settings of an action (all optional; without winMonitor nothing changes):
///   winMonitor      ""  = don't change, "main" = the Windows main display, "mouse" = where the mouse is,
///                   otherwise the monitor's device path (stays the same across reboots)
///   winMonitorName  the monitor's model, to find it again when Windows gives it a new device path
///   winPos          max | left | right | top | bottom | tl | tr | bl | br
///   winWhen         launch (only when the app starts) | always (also when the key brings it back)
/// </summary>
internal static class WindowPlacement
{
    public static Action<string> Logger = _ => { };

    public sealed record Spot(string Monitor, string MonitorName, string Pos, bool Always)
    {
        public bool On => Monitor.Length > 0;
    }

    /// <summary>The setting keys, for the settings panel and Reset to defaults.</summary>
    public static readonly string[] Keys = { "winMonitor", "winMonitorName", "winPos", "winWhen" };

    public static Spot From(JsonObject s)
    {
        static string S(JsonObject o, string k, string d) =>
            o[k] is JsonValue v && v.TryGetValue<string>(out var x) ? x : d;
        return new Spot(S(s, "winMonitor", ""), S(s, "winMonitorName", ""), S(s, "winPos", "max"), S(s, "winWhen", "launch") == "always");
    }

    /// <summary>Copies the window settings the panel sent into the action's settings; true when something changed.</summary>
    public static bool Take(JsonObject payload, JsonObject settings)
    {
        bool changed = false;
        foreach (var k in Keys)
            if (payload[k] is { } v) { settings[k] = v.DeepClone(); changed = true; }
        return changed;
    }

    public static bool Reset(JsonObject settings)
    {
        bool changed = false;
        foreach (var k in Keys) changed |= settings.Remove(k);
        return changed;
    }

    /// <summary>The settings for the panel: the chosen values and the monitors that are connected now.</summary>
    public static JsonObject Panel(JsonObject s)
    {
        var spot = From(s);
        var list = new JsonArray();
        foreach (var m in Monitors())
            list.Add(new JsonObject { ["id"] = m.Id, ["model"] = m.Model, ["name"] = m.Label });
        return new JsonObject
        {
            ["winMonitor"] = spot.Monitor, ["winMonitorName"] = spot.MonitorName, ["winPos"] = spot.Pos,
            ["winWhen"] = spot.Always ? "always" : "launch", ["monitors"] = list,
        };
    }

    // ---------- placing ----------

    /// <summary>
    /// After starting an app: waits for its window and puts it in place. Each new window of the app is placed once
    /// (Discord shows an update window first), until things are quiet for a few seconds or the time is up.
    /// </summary>
    public static void AfterLaunch(Func<IntPtr> find, Spot spot, int seconds = 30, bool game = false, int everyMs = 150)
    {
        if (!spot.On) return;
        var before = find(); // a window that was already there (an app in the tray) also counts once it shows
        _ = Task.Run(async () =>
        {
            var placed = new HashSet<IntPtr>();
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            DateTime? last = null;
            while (DateTime.UtcNow < deadline && (last == null || DateTime.UtcNow - last < TimeSpan.FromSeconds(4)))
            {
                await Task.Delay(everyMs);
                IntPtr h;
                try { h = find(); } catch { continue; }
                if (h == IntPtr.Zero || placed.Contains(h) || !Ready(h)) continue;
                await Task.Delay(250); // let the app finish putting itself where it was last time
                if (!Ready(h)) continue;
                Place(h, spot, game);
                placed.Add(h);
                last = DateTime.UtcNow;
                // Some apps move themselves back to their saved spot right after showing: place once more.
                await Task.Delay(900);
                if (IsWindow(h) && !IsIconic(h) && !Where(h, spot)) { Logger("window: placed again"); Place(h, spot, game); }
            }
            if (placed.Count == 0) Logger($"window: no window to place (had {(before == IntPtr.Zero ? "none" : "one")} before)");
        });
    }

    /// <summary>A window brought back by a key: put in place too when the setting says "every time".</summary>
    public static void AfterShow(IntPtr hwnd, Spot spot, bool game = false)
    {
        if (!spot.On || !spot.Always || hwnd == IntPtr.Zero) return;
        _ = Task.Run(async () =>
        {
            // A minimized window takes a moment to come back.
            for (int i = 0; i < 20 && IsIconic(hwnd); i++) await Task.Delay(50);
            if (!Where(hwnd, spot)) Place(hwnd, spot, game);
        });
    }

    /// <summary>
    /// A shown window big enough to be the app itself: a splash or update window (Discord's) is smaller. The frame
    /// style says nothing here, since Discord draws its own frame and has none for Windows.
    /// </summary>
    private static bool Ready(IntPtr h) =>
        IsWindow(h) && IsWindowVisible(h) && !IsCloaked(h) &&
        GetWindowRect(h, out var r) && r.Right - r.Left >= 420 && r.Bottom - r.Top >= 300;

    /// <summary>Puts the window on the chosen monitor and part of it.</summary>
    /// <param name="game">A game: when it has no title bar (borderless), Full screen covers the whole monitor, taskbar too.</param>
    public static void Place(IntPtr hwnd, Spot spot, bool game = false)
    {
        if (!spot.On || hwnd == IntPtr.Zero) return;
        var old = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        try
        {
            if (Resolve(spot, hwnd) is not { } mon) { Logger($"window: monitor '{spot.MonitorName}' not connected"); return; }
            if (IsIconic(hwnd) || IsZoomed(hwnd)) { ShowWindow(hwnd, 9); } // restore, so it can move
            bool borderless = game && (GetWindowLong(hwnd, GwlStyle) & WsCaption) != WsCaption;
            if (spot.Pos == "max" && borderless)
            {
                // A borderless game or app: cover the whole monitor, like its own fullscreen.
                Move(hwnd, mon.Bounds, false);
                return;
            }
            if (spot.Pos == "max")
            {
                // On the monitor first, then maximized there.
                var w = mon.Work;
                Move(hwnd, new RECT { Left = w.Left + 40, Top = w.Top + 40, Right = w.Left + (w.Right - w.Left) * 2 / 3, Bottom = w.Top + (w.Bottom - w.Top) * 2 / 3 }, false);
                ShowWindow(hwnd, 3); // SW_MAXIMIZE
                return;
            }
            var target = Part(mon.Work, spot.Pos);
            Move(hwnd, target, true);
            Move(hwnd, target, true); // again: moving to a monitor with another scale can change the size
        }
        catch (Exception e) { Logger("window: " + e.Message); }
        finally { if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }

    private static RECT Part(RECT w, string pos)
    {
        int mx = w.Left + (w.Right - w.Left) / 2, my = w.Top + (w.Bottom - w.Top) / 2;
        return pos switch
        {
            "left" => new RECT { Left = w.Left, Top = w.Top, Right = mx, Bottom = w.Bottom },
            "right" => new RECT { Left = mx, Top = w.Top, Right = w.Right, Bottom = w.Bottom },
            "top" => new RECT { Left = w.Left, Top = w.Top, Right = w.Right, Bottom = my },
            "bottom" => new RECT { Left = w.Left, Top = my, Right = w.Right, Bottom = w.Bottom },
            "tl" => new RECT { Left = w.Left, Top = w.Top, Right = mx, Bottom = my },
            "tr" => new RECT { Left = mx, Top = w.Top, Right = w.Right, Bottom = my },
            "bl" => new RECT { Left = w.Left, Top = my, Right = mx, Bottom = w.Bottom },
            "br" => new RECT { Left = mx, Top = my, Right = w.Right, Bottom = w.Bottom },
            _ => w,
        };
    }

    /// <summary>Moves the window so its visible edge lands on the rectangle (Windows 10/11 windows have invisible borders).</summary>
    private static void Move(IntPtr hwnd, RECT r, bool fitBorders)
    {
        int l = r.Left, t = r.Top, rr = r.Right, b = r.Bottom;
        if (fitBorders && GetWindowRect(hwnd, out var outer) &&
            DwmGetWindowAttribute(hwnd, 9, out RECT frame, Marshal.SizeOf<RECT>()) == 0) // DWMWA_EXTENDED_FRAME_BOUNDS
        {
            l -= frame.Left - outer.Left; t -= frame.Top - outer.Top;
            rr += outer.Right - frame.Right; b += outer.Bottom - frame.Bottom;
        }
        SetWindowPos(hwnd, IntPtr.Zero, l, t, rr - l, b - t, 0x0004 | 0x0010 | 0x0200); // NOZORDER | NOACTIVATE | NOOWNERZORDER
    }

    /// <summary>Whether the window is already where the setting puts it (a few pixels off is fine).</summary>
    private static bool Where(IntPtr hwnd, Spot spot)
    {
        var old = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        try
        {
            if (Resolve(spot, hwnd) is not { } mon) return true;
            if (spot.Pos == "max")
                return MonitorFromWindow(hwnd, 2) == mon.Handle && (IsZoomed(hwnd) || Covers(hwnd, mon.Bounds));
            if (IsZoomed(hwnd)) return false;
            var want = Part(mon.Work, spot.Pos);
            if (DwmGetWindowAttribute(hwnd, 9, out RECT f, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(hwnd, out f)) return true;
            return Math.Abs(f.Left - want.Left) <= 8 && Math.Abs(f.Top - want.Top) <= 8 &&
                   Math.Abs(f.Right - want.Right) <= 8 && Math.Abs(f.Bottom - want.Bottom) <= 8;
        }
        finally { if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }

    private static bool Covers(IntPtr hwnd, RECT m) =>
        GetWindowRect(hwnd, out var r) && r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;

    // ---------- monitors ----------

    public sealed record Mon(string Id, string Model, string Label, IntPtr Handle, RECT Bounds, RECT Work, bool Primary);

    private static Mon? Resolve(Spot spot, IntPtr hwnd)
    {
        var all = Monitors();
        if (all.Count == 0) return null;
        switch (spot.Monitor)
        {
            case "main": return all.FirstOrDefault(m => m.Primary) ?? all[0];
            case "mouse":
                GetCursorPos(out var pt);
                var under = MonitorFromPoint(pt, 2);
                return all.FirstOrDefault(m => m.Handle == under) ?? all[0];
        }
        return all.FirstOrDefault(m => m.Id.Equals(spot.Monitor, StringComparison.OrdinalIgnoreCase))
            // Windows can give a monitor a new device path (another port, a driver update): the same model, if only one.
            ?? (spot.MonitorName.Length > 0 && all.Count(m => m.Model == spot.MonitorName) == 1 ? all.First(m => m.Model == spot.MonitorName) : null);
    }

    /// <summary>The connected monitors, with a name like "AW3423DWF · main" or "AW2521HFA · left" (in physical pixels).</summary>
    public static List<Mon> Monitors()
    {
        var old = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        try
        {
            var names = FriendlyNames();
            var raw = new List<(IntPtr H, string Device, RECT B, RECT W, bool P)>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(h, ref info)) raw.Add((h, info.szDevice ?? "", info.rcMonitor, info.rcWork, (info.dwFlags & 1) != 0));
                return true;
            }, IntPtr.Zero);
            var primary = raw.FirstOrDefault(r => r.P);
            var list = new List<Mon>();
            foreach (var r in raw)
            {
                var (path, model) = names.TryGetValue(r.Device, out var n) ? n : (DevicePath(r.Device), "");
                if (model.Length == 0) model = "Display " + System.Text.RegularExpressions.Regex.Match(r.Device, @"\d+$").Value;
                list.Add(new Mon(path.Length > 0 ? path : r.Device, model, model, r.H, r.B, r.W, r.P));
            }
            // A word for where it is (seen from the main display), so two monitors of the same model can be told apart.
            var result = new List<Mon>();
            foreach (var m in list.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top))
            {
                string where = m.Primary ? "main" : Side(m.Bounds, primary.B);
                bool twin = list.Count(x => x.Model == m.Model) > 1;
                string size = $"{m.Bounds.Right - m.Bounds.Left}×{m.Bounds.Bottom - m.Bounds.Top}";
                result.Add(m with { Label = $"{m.Model} · {where}" + (twin || list.Count > 1 ? $" · {size}" : "") });
            }
            return result;
        }
        catch (Exception e) { Logger("monitors: " + e.Message); return new(); }
        finally { if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }

    private static string Side(RECT m, RECT p)
    {
        int dx = (m.Left + m.Right) / 2 - (p.Left + p.Right) / 2, dy = (m.Top + m.Bottom) / 2 - (p.Top + p.Bottom) / 2;
        string h = dx < 0 ? "left" : "right", v = dy < 0 ? "top" : "bottom";
        if (Math.Abs(dx) >= Math.Abs(dy) * 2) return h;
        if (Math.Abs(dy) >= Math.Abs(dx) * 2) return v;
        return v + " " + h;
    }

    private static string DevicePath(string device)
    {
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(device, i, ref dd, 1); i++)
            if ((dd.StateFlags & 1) != 0 && !string.IsNullOrEmpty(dd.DeviceID)) return dd.DeviceID;
        return "";
    }

    /// <summary>GDI device name (\\.\DISPLAY1) → the monitor's device path and model name, from the display configuration.</summary>
    private static Dictionary<string, (string Path, string Model)> FriendlyNames()
    {
        var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        if (GetDisplayConfigBufferSizes(2, out uint np, out uint nm) != 0) return map;
        var paths = new PathInfo[np];
        var modes = new byte[nm * 64];
        var hModes = GCHandle.Alloc(modes, GCHandleType.Pinned);
        try
        {
            if (QueryDisplayConfig(2, ref np, paths, ref nm, hModes.AddrOfPinnedObject(), IntPtr.Zero) != 0) return map;
        }
        finally { hModes.Free(); }
        for (int i = 0; i < np; i++)
        {
            var src = new SourceName { Header = new Header { Type = 1, Size = (uint)Marshal.SizeOf<SourceName>(), Adapter = paths[i].SourceAdapter, Id = paths[i].SourceId } };
            var tgt = new TargetName { Header = new Header { Type = 2, Size = (uint)Marshal.SizeOf<TargetName>(), Adapter = paths[i].TargetAdapter, Id = paths[i].TargetId } };
            if (DisplayConfigGetDeviceInfo(ref src) != 0 || DisplayConfigGetDeviceInfo(ref tgt) != 0) continue;
            map[src.Name] = (tgt.DevicePath ?? "", tgt.FriendlyName ?? "");
        }
        return map;
    }

    // ---------- Windows ----------

    private const int GwlStyle = -16;
    private const int WsCaption = 0x00C00000;
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }

    // DISPLAYCONFIG_PATH_INFO (72 bytes): only the adapter and id of source and target are read.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct PathInfo
    {
        [FieldOffset(0)] public Luid SourceAdapter;
        [FieldOffset(8)] public uint SourceId;
        [FieldOffset(20)] public Luid TargetAdapter;
        [FieldOffset(28)] public uint TargetId;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Header { public uint Type; public uint Size; public Luid Adapter; public uint Id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName { public Header Header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public Header Header; public uint Flags; public uint Tech; public ushort Manufacturer; public ushort Product; public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    private delegate bool MonitorEnumProc(IntPtr hmon, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr hmon, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplayDevicesW")] private static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint np, [In, Out] PathInfo[] paths, ref uint nm, IntPtr modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceName request);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName request);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    private static bool IsCloaked(IntPtr hwnd) => DwmGetWindowAttribute(hwnd, 14, out int v, sizeof(int)) == 0 && v != 0;
}
