using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MonitorPlugin;

public sealed class MonitorCaps
{
    public string Model { get; set; } = "";
    /// <summary>The user's own name for this monitor, such as "Main" or "Left".</summary>
    public string Name { get; set; } = "";
    public int Display { get; set; }
    public List<int> Inputs { get; set; } = new();
}

public sealed record OpenMonitor(string Key, int Display, string Description, IntPtr Handle);

/// <summary>Monitor input control over DDC/CI (VCP code 0x60), the same channel PowerDisplay uses.</summary>
public static class Ddc
{
    private const byte InputSelect = 0x60, Luminance = 0x10;
    /// <summary>One conversation with the monitors at a time: they get confused by two.</summary>
    private static readonly object Bus = new();
    private static readonly string CachePath = Path.Combine(Log.Dir, "monitors.json");

    public static Dictionary<string, MonitorCaps> Known { get; private set; } = new();

    public static void LoadCache()
    {
        try { if (File.Exists(CachePath)) Known = JsonSerializer.Deserialize<Dictionary<string, MonitorCaps>>(File.ReadAllText(CachePath)) ?? new(); }
        catch (Exception e) { Log.Write("cache: " + e.Message); }
        // Older caches hold the model from the capabilities string; prefer the EDID name where there is one.
        bool fixedAny = false;
        foreach (var (key, caps) in Known)
            if (EdidName(key) is { } name && name != caps.Model) { caps.Model = name; fixedAny = true; }
        if (fixedAny) SaveCache();
    }

    /// <summary>
    /// The monitor name from its EDID. Some firmware (LG among others) reports a wrong model in the
    /// DDC/CI capabilities string, while the EDID name matches the monitor.
    /// </summary>
    public static string? EdidName(string key)
    {
        // Key: \\?\DISPLAY#GSM5C7C#5&24873784&0&UID4355#{guid} -> Enum\DISPLAY\GSM5C7C\5&24873784&0&UID4355
        var parts = key.Split('#');
        if (parts.Length < 3) return null;
        try
        {
            using var reg = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
            if (reg?.GetValue("EDID") is not byte[] edid || edid.Length < 128) return null;
            for (int d = 54; d + 18 <= 126; d += 18)
                if (edid[d] == 0 && edid[d + 1] == 0 && edid[d + 3] == 0xFC)
                {
                    var name = Encoding.ASCII.GetString(edid, d + 5, 13).Split('\n')[0].Trim();
                    return name.Length > 0 ? name : null;
                }
        }
        catch (Exception e) { Log.Write("edid: " + e.Message); }
        return null;
    }

    private static void SaveCache()
    {
        try { File.WriteAllText(CachePath, JsonSerializer.Serialize(Known, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) { Log.Write("cache save: " + e.Message); }
    }

    public static void SetName(string key, string name)
    {
        if (!Known.TryGetValue(key, out var caps)) return;
        caps.Name = name;
        SaveCache();
    }

    public static string DefaultInputName(int code) => code switch
    {
        0x01 => "VGA 1", 0x02 => "VGA 2", 0x03 => "DVI 1", 0x04 => "DVI 2",
        0x0F => "DisplayPort 1", 0x10 => "DisplayPort 2",
        0x11 => "HDMI 1", 0x12 => "HDMI 2",
        0x1B => "USB-C",
        _ => $"Input {code:X2}",
    };

    /// <summary>Opens every physical monitor for the duration of the callback.</summary>
    public static T WithMonitors<T>(Func<List<OpenMonitor>, T> use)
    {
        if (Fake.On) return use(Fake.Placed().Select(p => new OpenMonitor(p.Key, p.Display, "test", IntPtr.Zero)).ToList());
        lock (Bus) return Open(use);
    }

    private static T Open<T>(Func<List<OpenMonitor>, T> use)
    {
        var groups = new List<(uint Count, PHYSICAL_MONITOR[] Items)>();
        var open = new List<OpenMonitor>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hmon, _, _, _) =>
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out uint n) || n == 0) return true;
            var items = new PHYSICAL_MONITOR[n];
            if (!GetPhysicalMonitorsFromHMONITOR(hmon, n, items)) return true;
            groups.Add((n, items));
            var (key, display) = Identify(hmon);
            for (int i = 0; i < n; i++)
                open.Add(new OpenMonitor(n > 1 ? $"{key}#{i}" : key, display, items[i].Description, items[i].Handle));
            return true;
        }, IntPtr.Zero);
        try { return use(open); }
        finally { foreach (var (n, items) in groups) DestroyPhysicalMonitors(n, items); }
    }

    /// <summary>The displays of the Windows desktop and where they are, without talking to them.</summary>
    public static List<(string Key, int Display, bool Primary, int X, int Y)> Placed()
    {
        if (Fake.On) return Fake.Placed();
        var found = new List<(string, int, bool, int, int)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hmon, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            GetMonitorInfo(hmon, ref info);
            var (key, display) = Identify(hmon);
            found.Add((key, display, (info.dwFlags & 1) != 0, info.l1, info.t1));
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Brightness in percent of every monitor that tells it.</summary>
    public static Dictionary<string, int> ReadBrightness() => WithMonitors(list =>
    {
        var found = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        Parallel.ForEach(list, m =>
        {
            if (Fake.On) { if (Fake.Light(m.Key) is { } light) found[m.Key] = light; return; }
            // Some monitors (Alienware AW2521HFA) can answer with the reply to the question before this one, so the second answer counts.
            int good = 0;
            for (int attempt = 0; attempt < 4 && good < 2; attempt++)
            {
                if (GetVCPFeatureAndVCPFeatureReply(m.Handle, Luminance, IntPtr.Zero, out uint now, out uint max) && max > 0 && now <= max)
                {
                    good++;
                    found[m.Key] = (int)Math.Round(100.0 * now / max);
                    Max[m.Key] = max;
                }
                else Thread.Sleep(60);
            }
        });
        return new Dictionary<string, int>(found);
    });

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, uint> Max = new();

    /// <summary>Sets brightness in percent; returns the monitors that did not take it.</summary>
    public static List<string> SetBrightness(IReadOnlyDictionary<string, int> levels) => WithMonitors(list =>
    {
        var done = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(list.Where(m => levels.ContainsKey(m.Key)), m =>
        {
            if (Fake.On) { if (Fake.SetLight(m.Key, levels[m.Key])) done.Add(m.Key); return; }
            uint value = (uint)Math.Round(levels[m.Key] * Max.GetValueOrDefault(m.Key, 100u) / 100.0);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (SetVCPFeature(m.Handle, Luminance, value)) { done.Add(m.Key); return; }
                Thread.Sleep(60);
            }
        });
        return levels.Keys.Except(done).ToList();
    });

    // The device interface path stays the same across reboots and tells two identical models apart.
    internal static (string Key, int Display) Identify(IntPtr hmon)
    {
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        GetMonitorInfo(hmon, ref info);
        var device = info.szDevice ?? "";
        int.TryParse(Regex.Match(device, @"\d+$").Value, out int display);
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(device, i, ref dd, 1); i++)
            if ((dd.StateFlags & 1) != 0 && !string.IsNullOrEmpty(dd.DeviceID)) return (dd.DeviceID, display);
        return (device, display);
    }

    /// <summary>Reads capabilities for monitors not seen before; this is slow, so results are cached on disk.</summary>
    public static void RefreshCaps(bool force = false)
    {
        var changed = WithMonitors(list =>
        {
            bool any = false;
            foreach (var m in list)
            {
                if (Known.TryGetValue(m.Key, out var old) && !force)
                {
                    if (old.Display != m.Display) { old.Display = m.Display; any = true; }
                    continue;
                }
                var caps = ReadCaps(m);
                if (caps == null) { Log.Write("no capabilities: " + m.Description); continue; }
                caps.Name = Known.GetValueOrDefault(m.Key)?.Name ?? "";
                Known[m.Key] = caps;
                any = true;
            }
            return any;
        });
        if (changed) SaveCache();
    }

    private static MonitorCaps? ReadCaps(OpenMonitor m)
    {
        if (Fake.On) return Fake.Caps(m.Key);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (!GetCapabilitiesStringLength(m.Handle, out uint len) || len == 0) { Thread.Sleep(100); continue; }
            var sb = new StringBuilder((int)len + 1);
            if (!CapabilitiesRequestAndCapabilitiesReply(m.Handle, sb, len)) { Thread.Sleep(100); continue; }
            var text = sb.ToString();
            var inputs = Regex.Match(text, @"\b60\s*\(([^)]*)\)").Groups[1].Value
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(h => int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out int v) ? v : -1)
                .Where(v => v > 0).Distinct().ToList();
            if (inputs.Count == 0) continue;
            var model = Regex.Match(text, @"model\(([^)]*)\)").Groups[1].Value;
            var edidName = EdidName(m.Key);
            return new MonitorCaps { Model = edidName ?? (model.Length > 0 ? model : m.Description), Display = m.Display, Inputs = inputs };
        }
        return null;
    }

    /// <summary>Current input per connected monitor. Some monitors repeat the value in the high byte, so only the low byte counts.</summary>
    public static Dictionary<string, int> ReadCurrent(IEnumerable<string> keys)
    {
        var wanted = keys.ToHashSet();
        return WithMonitors(list =>
        {
            var result = new Dictionary<string, int>();
            foreach (var m in list.Where(m => wanted.Contains(m.Key)))
                result[m.Key] = ReadInput(m);
            return result;
        });
    }

    private static int ReadInput(OpenMonitor m)
    {
        if (Fake.On) return Fake.Input(m.Key);
        // LG always reports the same input over 0x60, so trust the last input this plugin switched to.
        if (LgInput.IsLg(m.Key) && LgInput.Last.TryGetValue(m.Key, out int last)) return last;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (GetVCPFeatureAndVCPFeatureReply(m.Handle, InputSelect, IntPtr.Zero, out uint current, out _))
                return (int)(current & 0xFF);
            Thread.Sleep(60);
        }
        return -1; // connected, but no answer right now
    }

    public static bool SetInput(string key, int code) => WithMonitors(list =>
    {
        var m = list.FirstOrDefault(x => x.Key == key);
        if (m == null) return false;
        if (Fake.On) return Fake.SetInput(key, code);
        if (LgInput.IsLg(key) && LgInput.TrySet(m.Display, code))
        {
            LgInput.Last[key] = code;
            return true;
        }
        return SetVCPFeature(m.Handle, InputSelect, (uint)code);
    });

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize; public int l1, t1, r1, b1, l2, t2, r2, b2; public uint dwFlags;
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

    private delegate bool MonitorEnumProc(IntPtr hmon, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr hmon, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplayDevicesW")] private static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hmon, out uint count);
    [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hmon, uint count, [Out] PHYSICAL_MONITOR[] items);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] items);
    [DllImport("dxva2.dll")] private static extern bool GetCapabilitiesStringLength(IntPtr h, out uint length);
    [DllImport("dxva2.dll", CharSet = CharSet.Ansi)] private static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr h, StringBuilder text, uint length);
    [DllImport("dxva2.dll")] private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint current, out uint maximum);
    [DllImport("dxva2.dll")] private static extern bool SetVCPFeature(IntPtr h, byte code, uint value);
}

public static class Log
{
    public static readonly string Dir = Fake.Dir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanMonitor");
    private static readonly string FilePath = Path.Combine(Dir, "plugin.log");
    private static readonly object Lock = new();

    public static void Reset()
    {
        Directory.CreateDirectory(Dir);
        try { File.WriteAllText(FilePath, ""); } catch { }
    }

    public static void Write(string msg)
    {
        lock (Lock) { try { File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss} {msg}\n"); } catch { } }
    }
}
