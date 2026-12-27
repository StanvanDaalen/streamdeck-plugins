using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace PcStats;

/// <summary>One thing that is measured.</summary>
/// <param name="Max">The top of its graph; 0 = as high as its own last minute.</param>
internal sealed record Stat(string Id, string Name, string Short, string Unit, string Color, double Max, string Group)
{
    public bool Temp => Unit == "°";

    /// <summary>The top of its graph and gauge: fixed, or the highest of the last minute but never below a normal value (a ping of 6 ms is not a full gauge).</summary>
    public double Top(double[] values) => Max > 0 ? Max : Math.Max(values.Length > 0 ? values.Max() * 1.1 : 0,
        Id switch { "ping" => 50, "netDown" => 10, "netUp" => 5, "gpuPower" => 200, "gpuClock" => 2500, "cpuClock" => 5, "fps" => 60, _ => 1 });

    public static readonly Stat[] All =
    {
        new("cpuTemp", "CPU temperature", "CPU", "°", "#4C8DFF", 100, "cpu"),
        new("cpuLoad", "CPU load", "CPU", "%", "#4C8DFF", 100, "cpu"),
        new("cpuClock", "CPU speed", "CPU", "GHz", "#4C8DFF", 0, "cpu"),
        new("gpuTemp", "GPU temperature", "GPU", "°", "#43C463", 100, "gpu"),
        new("gpuLoad", "GPU load", "GPU", "%", "#43C463", 100, "gpu"),
        new("vram", "Video memory", "VRAM", "%", "#43C463", 100, "gpu"),
        new("gpuPower", "GPU power", "GPU", "W", "#43C463", 0, "gpu"),
        new("gpuFan", "GPU fan", "FAN", "%", "#43C463", 100, "gpu"),
        new("gpuClock", "GPU speed", "GPU", "MHz", "#43C463", 0, "gpu"),
        new("fps", "FPS", "FPS", "", "#FFD24A", 0, "fps"),
        new("ram", "Memory", "RAM", "%", "#A66BFF", 100, "ram"),
        new("netDown", "Download", "DOWN", "Mb", "#25BFD0", 0, "net"),
        new("netUp", "Upload", "UP", "Mb", "#25BFD0", 0, "net"),
        new("ping", "Ping", "PING", "ms", "#FF6FA5", 0, "ping"),
        new("disk", "Disk activity", "DISK", "%", "#FF8A3D", 100, "disk"),
    };

    /// <summary>The color on everything that came after 1.2.1: network stats alike, and no two that look the same beside each other. Older keys and dials keep theirs.</summary>
    public string NewColor => Id switch { "ping" => "#25BFD0", "disk" => "#FF6FA5", "fps" => "#FFB84D", _ => Color };

    public static Stat? Find(string? id) => All.FirstOrDefault(s => s.Id == id);

    /// <summary>The widest value there is room for: the size of the number follows this, so it never changes with the value.</summary>
    public string Widest => Unit switch { "GHz" => "0.0", "MHz" or "Mb" => "0000", _ => "000" };

    public string Text(double? v) => v is not { } x ? "–" : Unit switch
    {
        "GHz" => x.ToString("0.0"),
        "Mb" => x < 10 ? x.ToString("0.0") : x.ToString("0"),
        _ => Math.Round(x).ToString("0"),
    };
}

/// <summary>The last half hour of one stat, a value per second.</summary>
internal sealed class History
{
    public const int Seconds = 60, Longest = 30 * 60;
    private readonly List<(double At, double Value)> _values = new();
    private double _since; // of the row without a break that is going on
    public double? Now { get; private set; }
    /// <summary>The highest since the plugin started.</summary>
    public double? Top { get; private set; }

    public void Add(double? v, double? at = null)
    {
        double now = at ?? Environment.TickCount64 / 1000.0;
        Now = v;
        if (v is not { } x) { _since = now; return; }
        _values.Add((now, x));
        // Thrown away in batches, so the list does not move up every second.
        if (_values.Count > Longest + 300) _values.RemoveRange(0, _values.Count - Longest);
        Top = Math.Max(Top ?? x, x);
    }

    /// <summary>The last minute that was measured, without what came before a break.</summary>
    public double[] Values
    {
        get
        {
            if (Now == null) return Array.Empty<double>();
            int i = _values.Count, first = Math.Max(0, i - Seconds);
            while (i > first && _values[i - 1].At > _since) i--;
            return _values.Skip(i).Select(p => p.Value).ToArray();
        }
    }

    /// <summary>
    /// The last <paramref name="span"/> seconds as lines: X from 0 (then) to 1 (now). A longer time takes the average of a few seconds
    /// per point, always the same seconds, so the line slides along and does not flicker. Where nothing was measured the line stops.
    /// </summary>
    public List<List<(double X, double Value)>> Lines(double span, double now, int points = 110)
    {
        var lines = new List<List<(double, double)>>();
        double step = span / points, last = double.MinValue;
        void Point(double at, double value)
        {
            if (lines.Count == 0 || at - last > Math.Max(10, step * 3)) lines.Add(new());
            lines[^1].Add((Math.Min(1, 1 - (now - at) / span), value));
            last = at;
        }
        int i = _values.Count;
        while (i > 0 && _values[i - 1].At > now - span - step * 2) i--;
        if (step <= 1) { for (; i < _values.Count; i++) Point(_values[i].At, _values[i].Value); return lines; }
        while (i < _values.Count)
        {
            double part = Math.Floor(_values[i].At / step), sum = 0;
            int n = 0;
            for (; i < _values.Count && Math.Floor(_values[i].At / step) == part; i++, n++) sum += _values[i].Value;
            Point(i == _values.Count ? _values[^1].At : (part + .5) * step, sum / n);
        }
        return lines;
    }
}

/// <summary>Reads everything once a second. Only reads: no driver, no administrator rights.</summary>
internal sealed class Sensors
{
    private readonly Dictionary<string, History> _all = Stat.All.ToDictionary(s => s.Id, _ => new History());
    public History this[string id] => _all[id];

    /// <summary>Where the CPU temperature comes from ("Core Temp", "MSI Afterburner"), or null.</summary>
    public string? CpuTempFrom { get; private set; }
    public string? FpsFrom { get; private set; }
    public string GpuName => _gpu.Name;
    public bool HasGpu => _gpu.Ready;
    public ulong VramUsed => _gpu.MemUsed;
    public ulong VramTotal => _gpu.MemTotal;
    public ulong RamUsed { get; private set; }
    public ulong RamTotal { get; private set; }
    public double DiskMb { get; private set; }

    private readonly Gpu _gpu = new();
    internal readonly Counters _counters = new();
    private long _down = -1, _up, _adaptersUntil;
    private List<NetworkInterface>? _adapters;
    private DateTime _netAt;
    private volatile bool _pinging;
    private double? _ping;

    public void Read(bool ping, string pingHost)
    {
        Counters.Values c = _counters.Read();
        _all["cpuLoad"].Add(c.Load);
        _all["cpuClock"].Add(c.Ghz);
        _all["disk"].Add(c.Disk);
        DiskMb = c.DiskBytes / 1e6;

        var ab = Afterburner.Read();
        double? core = CoreTemp.Read();
        CpuTempFrom = core != null ? "Core Temp" : ab.CpuTemp != null ? "MSI Afterburner" : null;
        _all["cpuTemp"].Add(core ?? ab.CpuTemp);
        double? fps = Rtss.Read(out bool running);
        FpsFrom = running ? "RivaTuner" : null;
        _all["fps"].Add(fps);

        _gpu.Read();
        _all["gpuTemp"].Add(_gpu.Temp);
        _all["gpuLoad"].Add(_gpu.Load);
        _all["vram"].Add(_gpu.MemTotal > 0 ? 100.0 * _gpu.MemUsed / _gpu.MemTotal : null);
        _all["gpuPower"].Add(_gpu.Watt);
        _all["gpuFan"].Add(_gpu.Fan);
        _all["gpuClock"].Add(_gpu.Mhz);

        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref m))
        {
            (RamUsed, RamTotal) = (m.Total - m.Free, m.Total);
            _all["ram"].Add(100.0 * RamUsed / RamTotal);
        }
        ReadNetwork();
        if (!ping) _ping = null; else if (!_pinging) _ = Ping(pingHost);
        _all["ping"].Add(_ping);
    }

    private void ReadNetwork()
    {
        long down = 0, up = 0;
        try
        {
            // Only adapters with a router behind them: a VPN's traffic also goes through the real one.
            // Which those are is looked up now and then; the counters are read every time.
            if (_adapters == null || Environment.TickCount64 > _adaptersUntil)
            {
                var found = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType is (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)
                    && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.ToString() is not ("0.0.0.0" or "::"))).ToList();
                if (_adapters == null || !found.Select(n => n.Id).SequenceEqual(_adapters.Select(n => n.Id))) _down = -1; // others count from another number
                (_adapters, _adaptersUntil) = (found, Environment.TickCount64 + 15000);
            }
            foreach (var n in _adapters)
            {
                var s = n.GetIPStatistics();
                down += s.BytesReceived; up += s.BytesSent;
            }
        }
        catch (NetworkInformationException) { _adapters = null; return; }
        var now = DateTime.UtcNow;
        double sec = (now - _netAt).TotalSeconds;
        bool ok = _down >= 0 && down >= _down && up >= _up && sec is > 0.2 and < 10;
        _all["netDown"].Add(ok ? (down - _down) * 8 / 1e6 / sec : 0);
        _all["netUp"].Add(ok ? (up - _up) * 8 / 1e6 / sec : 0);
        (_down, _up, _netAt) = (down, up, now);
    }

    private async Task Ping(string host)
    {
        _pinging = true;
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync(host, 1500);
            _ping = r.Status == IPStatus.Success ? r.RoundtripTime : null;
        }
        catch (Exception e) when (e is PingException or ArgumentException) { _ping = null; }
        finally { _pinging = false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus m);

    // ---------- which apps use it ----------

    public readonly Apps Apps = new();

    /// <summary>The three apps that use the most: CPU in percent (over the time since the last call) or memory in GB.</summary>
    public List<(string Name, double Value)> TopApps(bool memory)
    {
        var top = Apps.Read().Select(a => (a.Name, Value: memory ? a.Memory / 1073741824.0 : a.Cpu)).OrderByDescending(a => a.Value).Take(3).ToList();
        return top.All(a => a.Value == 0) ? new() : top; // the first look only starts the measurement
    }
}

/// <summary>NVIDIA's own library, part of the driver.</summary>
internal sealed class Gpu
{
    private IntPtr _h;
    private DateTime _tryAt;
    public bool Ready => _h != IntPtr.Zero;
    public string Name { get; private set; } = "";
    public double? Temp, Load, Watt, Fan, Mhz;
    public ulong MemUsed, MemTotal;

    public void Read()
    {
        Temp = Load = Watt = Fan = Mhz = null;
        (MemUsed, MemTotal) = (0, 0);
        try
        {
            if (!Ready && !Open()) return;
            int first = nvmlDeviceGetTemperature(_h, 0, out uint t);
            if (first is not (0 or 3)) { _h = IntPtr.Zero; return; } // the driver was renewed: open it again later
            if (first == 0) Temp = t;
            if (nvmlDeviceGetUtilizationRates(_h, out var u) == 0) Load = u.Gpu;
            if (nvmlDeviceGetMemoryInfo(_h, out var m) == 0) (MemUsed, MemTotal) = (m.Used, m.Total);
            if (nvmlDeviceGetPowerUsage(_h, out uint w) == 0) Watt = w / 1000.0;
            if (nvmlDeviceGetFanSpeed(_h, out uint f) == 0) Fan = f;
            if (nvmlDeviceGetClockInfo(_h, 0, out uint c) == 0) Mhz = c;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { _tryAt = DateTime.MaxValue; } // no NVIDIA card
    }

    private bool Open()
    {
        if (DateTime.UtcNow < _tryAt) return false;
        _tryAt = DateTime.UtcNow.AddSeconds(30);
        if (nvmlInit_v2() != 0 || nvmlDeviceGetHandleByIndex_v2(0, out _h) != 0) { _h = IntPtr.Zero; return false; }
        var s = new byte[96];
        if (nvmlDeviceGetName(_h, s, 96) == 0) Name = Encoding.ASCII.GetString(s).TrimEnd('\0').Replace("NVIDIA ", "").Replace("GeForce ", "");
        return true;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rates { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct Memory { public ulong Total, Free, Used; }
    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr h);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetName(IntPtr h, byte[] name, uint n);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr h, int sensor, out uint t);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr h, out Rates u);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr h, out Memory m);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr h, out uint mw);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetFanSpeed(IntPtr h, out uint f);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetClockInfo(IntPtr h, int type, out uint mhz);
}

/// <summary>Windows' own counters, the same as in Task Manager. English names work in every language.</summary>
internal sealed class Counters
{
    public sealed record Values(double? Load, double? Ghz, double? Disk, double DiskBytes);

    private readonly IntPtr _query, _load, _time, _speed, _idle, _bytes;
    private readonly double _baseGhz;
    /// <summary>Since May 2025 (Windows 11 build 26100.4061) Task Manager shows plain processor time; before that a value that also counts turbo speed.</summary>
    private readonly bool _taskManagerCountsTime;

    public Counters()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) return;
        PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out _load);
        PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\% Processor Time", IntPtr.Zero, out _time);
        PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _speed);
        PdhAddEnglishCounterW(_query, @"\PhysicalDisk(_Total)\% Idle Time", IntPtr.Zero, out _idle);
        PdhAddEnglishCounterW(_query, @"\PhysicalDisk(_Total)\Disk Bytes/sec", IntPtr.Zero, out _bytes);
        PdhCollectQueryData(_query);
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        using (var version = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            _taskManagerCountsTime = Environment.OSVersion.Version.Build is var build && (build > 26100 || build == 26100 && version?.GetValue("UBR") is int update && update >= 4061);
        _baseGhz = key?.GetValue("~MHz") is int mhz ? mhz / 1000.0 : 0;
    }

    /// <summary>For --test: the two ways Windows counts processor load.</summary>
    public (double Utility, double Time) Both { get; private set; }

    public Values Read()
    {
        if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return new(null, null, null, 0);
        double? Get(IntPtr c) => c != IntPtr.Zero && PdhGetFormattedCounterValue(c, 0x8200, IntPtr.Zero, out var v) == 0 && v.Status <= 1 ? v.Double : null;
        double? idle = Get(_idle), speed = Get(_speed), utility = Get(_load), time = Get(_time);
        Both = (utility ?? -1, time ?? -1);
        double? load = _taskManagerCountsTime ? time : utility;
        return new(load is { } l ? Math.Clamp(l, 0, 100) : null, speed is { } s && _baseGhz > 0 ? s / 100 * _baseGhz : null,
            idle is { } i ? Math.Clamp(100 - i, 0, 100) : null, Get(_bytes) ?? 0);
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)] private struct Value { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Double; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out Value v);
}

/// <summary>Memory another program shares with whoever wants to read it.</summary>
internal static class Shared
{
    private static readonly Dictionary<string, long> NotThere = new();

    public static T? Read<T>(string name, Func<MemoryMappedViewAccessor, T?> read) where T : struct
    {
        // Looking for a program that does not run is the slow part: once every five seconds is enough.
        if (NotThere.TryGetValue(name, out long until) && Environment.TickCount64 < until) return null;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            return read(view);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { NotThere[name] = Environment.TickCount64 + 5000; return null; } // it does not run
    }
}

/// <summary>Windows gives no CPU temperature without a driver. Core Temp has one and shares what it reads.</summary>
internal static class CoreTemp
{
    public static double? Read() => Shared.Read<double>("CoreTempMappingObject", v =>
    {
        uint cores = v.ReadUInt32(1536);
        if (cores is 0 or > 256) return null;
        double hottest = double.MinValue;
        bool below = v.ReadByte(2685) != 0; // counts down from the highest allowed temperature
        for (int i = 0; i < cores; i++)
        {
            double t = v.ReadSingle(1544 + 4 * i);
            hottest = Math.Max(hottest, below ? v.ReadUInt32(1024) - t : t);
        }
        if (v.ReadByte(2684) != 0) hottest = (hottest - 32) / 1.8;
        return hottest is > 0 and < 130 ? hottest : null;
    });
}

/// <summary>MSI Afterburner's monitoring, when CPU temperature is on in it.</summary>
internal static class Afterburner
{
    public readonly record struct Values(double? CpuTemp);

    public static Values Read() => Shared.Read<Values>("MAHMSharedMemory", v =>
    {
        if (v.ReadUInt32(0) != 0x4D41484D) return null; // 'MAHM'
        uint head = v.ReadUInt32(8), count = v.ReadUInt32(12), size = v.ReadUInt32(16);
        if (count > 1024 || size < 1324) return null;
        for (long at = head, i = 0; i < count; i++, at += size)
            if (v.ReadUInt32(at + 1320) == 0x80 && v.ReadSingle(at + 1300) is > 0 and < 130 and var t) return new Values(t); // the CPU's temperature
        return new Values(null);
    }) ?? default;
}

/// <summary>Frames per second from RivaTuner Statistics Server, which comes with MSI Afterburner.</summary>
internal static class Rtss
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    public static double? Read(out bool running)
    {
        bool found = false;
        GetWindowThreadProcessId(GetForegroundWindow(), out uint front);
        var fps = Shared.Read<double>("RTSSSharedMemoryV2", v =>
        {
            if (v.ReadUInt32(0) != 0x52545353) return null; // 'RTSS'
            found = true;
            uint size = v.ReadUInt32(8), start = v.ReadUInt32(12), count = v.ReadUInt32(16), now = (uint)Environment.TickCount;
            if (size < 284 || count > 4096) return null;
            double best = 0;
            for (long at = start, i = 0; i < count; i++, at += size)
            {
                uint pid = v.ReadUInt32(at), t0 = v.ReadUInt32(at + 268), t1 = v.ReadUInt32(at + 272), frames = v.ReadUInt32(at + 276);
                if (pid == 0 || t1 <= t0 || now - t1 > 2000) continue; // draws nothing now
                double f = 1000.0 * frames / (t1 - t0);
                if (pid == front) return f;
                best = Math.Max(best, f);
            }
            return best > 0 ? best : null;
        });
        running = found;
        return fps;
    }
}
