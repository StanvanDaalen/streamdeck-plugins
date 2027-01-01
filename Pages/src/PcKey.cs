using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Pages;

/// <summary>
/// The PC Key: one thing of Windows itself (lock, take a screenshot, show the desktop) with an icon that moves when you press it.
/// Settings: "does", and "keys", "keys2", "keysHold" for other keys at a press, a double press and a hold, such as "Win+Shift+S".
/// The films are in the "motion" folder of this plugin.
/// </summary>
internal static class PcKey
{
    public const string Action = "com.stan.pages.pc";
    private const int Double = 300, Hold = 500;

    // what it does: the name of its film, and the keys Windows has for it
    private static readonly Dictionary<string, string> Does = new()
    {
        ["lock"] = "", ["screenshot"] = "Win+Shift+S", ["text"] = "Win+Shift+T", ["clipboard"] = "Win+V", ["downloads"] = "", ["tasks"] = "Ctrl+Shift+Esc", ["desktop"] = "Win+D",
    };

    private sealed class Press { public long Down; public int Count; public bool Held; public int Turn; }
    private static readonly Dictionary<string, Press> Presses = [];

    private static string Text(JsonObject? s, string name) => s?[name]?.ToString() ?? "";
    private static string What(JsonObject? s) => Does.ContainsKey(Text(s, "does")) ? Text(s, "does") : "lock";

    /// <summary>Tells the shared code which film belongs to this key, before it hears the settings.</summary>
    public static void Name(JsonObject m)
    {
        if ((string?)m["action"] != Action || m["payload"] is not JsonObject payload) return;
        if (payload["settings"] is not JsonObject s) payload["settings"] = s = new();
        if (Text(s, "motion").Length == 0) s["motion"] = "pc." + What(s);
    }

    public static async Task Handle(JsonObject m, Func<JsonObject, Task> send)
    {
        var id = (string)m["context"]!;
        var s = m["payload"]?["settings"] as JsonObject;
        switch ((string?)m["event"])
        {
            case "willAppear" or "didReceiveSettings":
                if (!GameVolume.Movement.Show(id, "off", "#9aa3b2", send)) Log.Write("pc key: no film for " + Text(s, "motion"));
                break;
            case "willDisappear": lock (Presses) Presses.Remove(id); break;
            case "keyDown": Down(id, s!, send); break;
            case "keyUp": Up(id, s!, send); break;
        }
        await Task.CompletedTask;
    }

    private static void Down(string id, JsonObject s, Func<JsonObject, Task> send)
    {
        bool two = Text(s, "keys2").Length > 0, hold = Text(s, "keysHold").Length > 0;
        if (!two && !hold) { Do(id, What(s), Text(s, "keys"), send); return; } // nothing to wait for
        int turn;
        lock (Presses)
        {
            if (!Presses.TryGetValue(id, out var p)) Presses[id] = p = new();
            (p.Down, p.Held, turn) = (Environment.TickCount64, false, ++p.Turn);
        }
        if (hold) _ = Later(Hold, id, turn, p => { p.Held = true; p.Count = 0; return Text(s, "keysHold"); }, s, send);
    }

    private static void Up(string id, JsonObject s, Func<JsonObject, Task> send)
    {
        int turn; string? now = null;
        lock (Presses)
        {
            if (!Presses.TryGetValue(id, out var p) || p.Held) return;
            turn = ++p.Turn;
            if (Text(s, "keys2").Length == 0) now = Text(s, "keys");
            else if (++p.Count == 2) (now, p.Count) = (Text(s, "keys2"), 0);
        }
        if (now != null) Do(id, What(s), now, send);
        else _ = Later(Double, id, turn, p => { p.Count = 0; return Text(s, "keys"); }, s, send);
    }

    /// <summary>After a while, unless the key was touched again.</summary>
    private static async Task Later(int ms, string id, int turn, Func<Press, string> keys, JsonObject s, Func<JsonObject, Task> send)
    {
        await Task.Delay(ms);
        string which;
        lock (Presses) { if (!Presses.TryGetValue(id, out var p) || p.Turn != turn) return; which = keys(p); }
        Do(id, What(s), which, send);
    }

    private static void Do(string id, string what, string keys, Func<JsonObject, Task> send)
    {
        bool ok;
        try
        {
            if (keys.Length > 0) ok = Keys.Send(keys);
            else if (what == "lock") ok = LockWorkStation();
            else if (what == "downloads") { using var p = Process.Start(new ProcessStartInfo("explorer.exe", "shell:Downloads")); ok = true; }
            else ok = Keys.Send(Does[what]);
        }
        catch (Exception e) { Log.Write("pc key: " + e.Message); ok = false; }
        Log.Write($"pc key: {what} {keys}: {(ok ? "ok" : "failed")}");
        if (!ok) _ = send(new JsonObject { ["event"] = "showAlert", ["context"] = id });
    }

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
}

/// <summary>Presses keys written as "Ctrl+Shift+Esc".</summary>
internal static class Keys
{
    private static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = 0x11, ["Control"] = 0x11, ["Shift"] = 0x10, ["Alt"] = 0x12, ["Win"] = 0x5B, ["Windows"] = 0x5B, ["Esc"] = 0x1B, ["Escape"] = 0x1B, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Space"] = 0x20,
        ["Backspace"] = 0x08, ["Delete"] = 0x2E, ["Del"] = 0x2E, ["Insert"] = 0x2D, ["Ins"] = 0x2D, ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28, ["PrintScreen"] = 0x2C, ["PrtSc"] = 0x2C, ["Pause"] = 0x13,
    };

    /// <summary>The keys in the order they go down; null when one of them has no such name.</summary>
    public static ushort[]? Read(string text)
    {
        var keys = new List<ushort>();
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (Names.TryGetValue(part, out var known)) keys.Add(known);
            else if (part.Length == 1 && char.IsAsciiLetterOrDigit(part[0])) keys.Add(char.ToUpperInvariant(part[0]));
            else if (part[0] is 'F' or 'f' && int.TryParse(part.AsSpan(1), out int f) && f is >= 1 and <= 24) keys.Add((ushort)(0x6F + f));
            else return null;
        return keys.Count == 0 ? null : [.. keys];
    }

    // These are on the extra part of the keyboard; without that mark Windows takes them for the number pad.
    private static bool Extended(ushort k) => k is >= 0x21 and <= 0x28 or 0x2C or 0x2D or 0x2E or 0x5B;

    public static bool Send(string text)
    {
        if (Read(text) is not { } keys) return false;
        Input One(ushort k, bool up) => new() { Type = 1, Key = new() { Code = k, Scan = (ushort)MapVirtualKey(k, 0), Flags = (up ? 2u : 0) | (Extended(k) ? 1u : 0) } };
        Input[] all = [.. keys.Select(k => One(k, false)), .. keys.Reverse().Select(k => One(k, true))];
        return SendInput((uint)all.Length, all, Marshal.SizeOf<Input>()) == all.Length;
    }

    [StructLayout(LayoutKind.Sequential)] private struct KeyInput { public ushort Code, Scan; public uint Flags, Time; public nint Extra; private readonly long _size; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public KeyInput Key; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
}
