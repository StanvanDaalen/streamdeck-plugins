using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace PcStats;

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

/// <summary>MSI Afterburner's monitoring: what is on in it.</summary>
internal static class Afterburner
{
    public readonly record struct Values(double? CpuTemp, double? GpuTemp = null);

    public static Values Read() => Shared.Read<Values>("MAHMSharedMemory", v =>
    {
        if (v.ReadUInt32(0) != 0x4D41484D) return null; // 'MAHM'
        uint head = v.ReadUInt32(8), count = v.ReadUInt32(12), size = v.ReadUInt32(16);
        if (count > 1024 || size < 1324) return null;
        double? cpu = null, gpu = null;
        for (long at = head, i = 0; i < count; i++, at += size)
        {
            if (v.ReadSingle(at + 1300) is not (> 0 and < 130 and var t)) continue;
            uint of = v.ReadUInt32(at + 1320);
            if (of == 0x80) cpu ??= t; else if (of == 0) gpu ??= t; // the temperature of the CPU, and of the first video card
        }
        return new Values(cpu, gpu);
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
