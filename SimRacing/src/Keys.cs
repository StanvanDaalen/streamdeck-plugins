using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace SimRacing;

/// <summary>Presses keys for the game, as a button box would: one key at a time, held long enough for a game to see it.</summary>
internal static class Keys
{
    // Name → scan code (games read those, not letters). Keep in step with KEYS in pi.html.
    private static readonly Dictionary<string, (ushort Scan, bool Extended)> Codes = new()
    {
        ["Num0"] = (0x52, false), ["Num1"] = (0x4F, false), ["Num2"] = (0x50, false), ["Num3"] = (0x51, false), ["Num4"] = (0x4B, false),
        ["Num5"] = (0x4C, false), ["Num6"] = (0x4D, false), ["Num7"] = (0x47, false), ["Num8"] = (0x48, false), ["Num9"] = (0x49, false),
        ["NumPoint"] = (0x53, false), ["NumPlus"] = (0x4E, false), ["NumMinus"] = (0x4A, false), ["NumTimes"] = (0x37, false), ["NumDivide"] = (0x35, true),
        ["Insert"] = (0x52, true), ["Delete"] = (0x53, true), ["Home"] = (0x47, true), ["End"] = (0x4F, true), ["PageUp"] = (0x49, true), ["PageDown"] = (0x51, true),
        ["Up"] = (0x48, true), ["Down"] = (0x50, true), ["Left"] = (0x4B, true), ["Right"] = (0x4D, true),
    };

    // Keep in step with DEFAULT_KEYS in pi.html.
    public static readonly Dictionary<string, string> Defaults = new()
    {
        ["limiter"] = "F13", ["pit"] = "F14", ["lights"] = "F15", ["wipers"] = "F22",
        ["biasDown"] = "Num1", ["biasUp"] = "Num2", ["migrationDown"] = "F16", ["migrationUp"] = "F17",
        ["tcDown"] = "Num4", ["tcUp"] = "Num5", ["tcCutDown"] = "Num7", ["tcCutUp"] = "Num8", ["tcSlipDown"] = "Num3", ["tcSlipUp"] = "Num6",
        ["absDown"] = "NumMinus", ["absUp"] = "NumPlus", ["mapDown"] = "Num0", ["mapUp"] = "NumPoint",
        ["barFrontDown"] = "F18", ["barFrontUp"] = "F19", ["barRearDown"] = "F20", ["barRearUp"] = "F21",
    };

    static Keys()
    {
        for (int i = 1; i <= 10; i++) Codes["F" + i] = ((ushort)(0x3A + i), false);
        Codes["F11"] = (0x57, false); Codes["F12"] = (0x58, false);
        for (int i = 13; i <= 23; i++) Codes["F" + i] = ((ushort)(0x64 + i - 13), false);
        Codes["F24"] = (0x76, false);
        // By place on the keyboard (US names).
        foreach (var (row, first) in new[] { ("1234567890", 0x02), ("QWERTYUIOP", 0x10), ("ASDFGHJKL", 0x1E), ("ZXCVBNM", 0x2C) })
            for (int i = 0; i < row.Length; i++) Codes[row[i].ToString()] = ((ushort)(first + i), false);
    }

    public static IEnumerable<string> Names => Codes.Keys;

    [StructLayout(LayoutKind.Sequential)] private struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] private struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public KeyInput Key; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    private static readonly Channel<string> Queue = Channel.CreateBounded<string>(new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropWrite });

    static bool Press(string key, bool down)
    {
        var (scan, extended) = Codes[key];
        var input = new Input { Type = 1, Key = new KeyInput { Scan = scan, Flags = 8u | (extended ? 1u : 0) | (down ? 0u : 2u) } };
        return SendInput(1, [input], Marshal.SizeOf<Input>()) == 1;
    }

    public static async Task RunAsync()
    {
        await foreach (var key in Queue.Reader.ReadAllAsync())
        {
            if (!Press(key, true)) { Log.Write($"key {key}: Windows refused ({Marshal.GetLastWin32Error()})"); continue; }
            try { await Task.Delay(45); } finally { Press(key, false); }
            await Task.Delay(35);
        }
    }

    /// <summary>For the self-test: gets the keys instead of Windows.</summary>
    public static Action<string>? Pretend;

    /// <summary>Whether Windows takes our input at all: lets go of a key that is not down.</summary>
    public static bool Check() => Press("F24", false);

    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);
    public static uint VirtualKey(string key) => MapVirtualKeyW(Codes[key].Scan | (Codes[key].Extended ? 0xE000u : 0), 3);

    /// <summary>False when the key is unknown or the game is not the window in front (then nothing is pressed).</summary>
    public static bool Send(string? key, string process)
    {
        if (key == null || !Codes.ContainsKey(key)) return false;
        if (Pretend != null) { Pretend(key); return true; }
        return InFront(process) && Queue.Writer.TryWrite(key);
    }

    public static bool InFront(string process)
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName.Equals(process, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}
