using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MonitorPlugin;

/// <summary>A display that Windows shows now. <see cref="Hdr"/> is null when it has no HDR.</summary>
public sealed record Screen(string Key, int Display, bool Primary, int X, int Y, bool? Hdr);

/// <summary>Brightness (DDC/CI), HDR and Night light of the displays.</summary>
public static class Screens
{
    /// <summary>The main display first, then from left to right.</summary>
    public static List<Screen> List()
    {
        var hdr = Fake.On ? Fake.Hdr() : ReadHdr();
        return Ddc.Placed().Select(p => new Screen(p.Key, p.Display, p.Primary, p.X, p.Y, hdr.GetValueOrDefault(p.Key)))
            .OrderByDescending(s => s.Primary).ThenBy(s => s.X).ThenBy(s => s.Y).ToList();
    }

    // ---------- HDR ----------

    private const int GetTargetName = 2, GetColor = 9, SetColor = 10, GetColor2 = 15, SetHdrState = 16;

    private static byte[]? Ask(int type, int size, byte[] path)
    {
        var b = Packet(type, size, path);
        return DisplayConfigGetDeviceInfo(b) == 0 ? b : null;
    }

    private static byte[] Packet(int type, int size, byte[] path)
    {
        var b = new byte[size];
        BitConverter.GetBytes(type).CopyTo(b, 0);
        BitConverter.GetBytes(size).CopyTo(b, 4);
        Array.Copy(path, 20, b, 8, 12); // the target: adapter and id
        return b;
    }

    private static IEnumerable<(string Key, byte[] Path)> Paths()
    {
        const uint active = 2;
        if (GetDisplayConfigBufferSizes(active, out uint paths, out uint modes) != 0) yield break;
        var p = new byte[paths * 72]; var m = new byte[modes * 64];
        if (QueryDisplayConfig(active, ref paths, p, ref modes, m, IntPtr.Zero) != 0) yield break;
        for (int i = 0; i < paths; i++)
        {
            var path = p[(i * 72)..((i + 1) * 72)];
            if (Ask(GetTargetName, 420, path) is { } name)
                yield return (Encoding.Unicode.GetString(name, 164, 256).Split('\0')[0], path);
        }
    }

    private static Dictionary<string, bool?> ReadHdr()
    {
        var found = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, path) in Paths()) found[key] = HdrOf(path);
        return found;
    }

    private static bool? HdrOf(byte[] path)
    {
        // Windows 11 24H2 tells HDR and wide color apart; before that there was one switch for both.
        if (Ask(GetColor2, 36, path) is { } two)
        {
            uint flags = BitConverter.ToUInt32(two, 20);
            return (flags & 0x10) == 0 ? null : BitConverter.ToInt32(two, 32) == 2 || (flags & 0x20) != 0;
        }
        if (Ask(GetColor, 32, path) is { } one)
        {
            uint flags = BitConverter.ToUInt32(one, 20);
            return (flags & 1) == 0 ? null : (flags & 2) != 0;
        }
        return null;
    }

    public static bool SetHdr(string key, bool on)
    {
        if (Fake.On) return Fake.SetHdr(key, on);
        foreach (var (k, path) in Paths())
        {
            if (!k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            var set = Packet(Ask(GetColor2, 36, path) != null ? SetHdrState : SetColor, 24, path);
            set[20] = (byte)(on ? 1 : 0);
            int error = DisplayConfigSetDeviceInfo(set);
            if (error != 0) Log.Write($"HDR: error {error}");
            return error == 0;
        }
        return false;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint np, byte[] paths, ref uint nm, byte[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(byte[] packet);
    [DllImport("user32.dll")] private static extern int DisplayConfigSetDeviceInfo(byte[] packet);
}

/// <summary>
/// Night light of Windows. There is no official switch for it; Windows keeps the state in the registry and follows a
/// change there. The value is a small package in a package: the inner one starts with 43 42 01 00, and "10 00" right
/// after that means on. Anything that does not look like that is left alone.
/// </summary>
public static class NightLight
{
    private const string Path = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\" +
        @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";
    private static readonly byte[] Head = [0x43, 0x42, 0x01, 0x00];

    /// <summary>On or off; null when Windows does not say.</summary>
    public static bool? Read()
    {
        if (Fake.On) return Fake.Night;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Path);
            return key?.GetValue("Data") is byte[] d ? IsOn(d) : null;
        }
        catch (Exception e) { Log.Write("night light: " + e.Message); return null; }
    }

    public static bool Set(bool on)
    {
        if (Fake.On) return Fake.SetNight(on);
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Path, writable: true);
            if (key?.GetValue("Data") is not byte[] d || Changed(d, on, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is not { } next) return false;
            if (!next.SequenceEqual(d)) key.SetValue("Data", next, Microsoft.Win32.RegistryValueKind.Binary);
            return true;
        }
        catch (Exception e) { Log.Write("night light: " + e.Message); return false; }
    }

    /// <summary>Where the inner package starts, or -1. The byte before it is its length.</summary>
    private static int Inner(byte[] d)
    {
        for (int i = 8; i + 5 < d.Length; i++)
            if (d.AsSpan(i, 4).SequenceEqual(Head)) return d[i - 1] >= 5 && d[i - 1] < 0x7E && i + d[i - 1] <= d.Length ? i : -1;
        return -1;
    }

    public static bool? IsOn(byte[] d) => Inner(d) is >= 0 and var i ? d[i + 4] == 0x10 && d[i + 5] == 0 : null;

    /// <summary>Tries the change on examples and on a copy of the value of this PC. Nothing is written to Windows.</summary>
    public static int Check(string file)
    {
        // Off, as on a PC where it was never on; and one with the extra fields Windows adds later.
        var examples = new List<string> { "43420100 0A020100 2A06 93AED6D306 2A2B0E 05 4342010000 00000000", "43420100 0A020100 2A06 F3AD84C706 2A2B0E 13 43420100 D00A02C614 F1E2D3C4B5A69701 00 00 00000000" };
        try { using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Path); if (key?.GetValue("Data") is byte[] own) examples.Add(Convert.ToHexString(own)); } catch { }
        var bad = new List<string>();
        foreach (var hex in examples)
        {
            var d = Convert.FromHexString(hex.Replace(" ", ""));
            bool? was = IsOn(d);
            var other = was is { } w ? Changed(d, !w, 1798500000) : null;
            var back = other != null ? Changed(other, was!.Value, 1798500001) : null;
            if (other == null || back == null || IsOn(other) == was || IsOn(back) != was || back.Length != d.Length || Math.Abs(other.Length - d.Length) != 2) bad.Add(hex);
        }
        foreach (var hex in new[] { "", "00", "4342010043420100", "43420100 0A020100 2A06 93AED6D306 2A2B0E FF 4342010000" })
        {
            var d = Convert.FromHexString(hex.Replace(" ", ""));
            if (Changed(d, true, 1798500000) != null) bad.Add("accepted: " + hex);
        }
        File.WriteAllText(file, bad.Count == 0 ? $"{examples.Count} values on and off and back, wrong ones refused" : "wrong: " + string.Join(" | ", bad));
        return bad.Count == 0 ? 0 : 1;
    }

    /// <summary>The same value with Night light on or off and a new time; null when it is not understood.</summary>
    public static byte[]? Changed(byte[] d, bool on, long now)
    {
        if (IsOn(d) is not { } was) return null;
        if (was == on) return d;
        int i = Inner(d);
        var next = d.ToList();
        if (on) next.InsertRange(i + 4, [0x10, 0x00]); else next.RemoveRange(i + 4, 2);
        next[i - 1] += (byte)(on ? 2 : 254);
        // The time of the change: 2A 06, then seconds in groups of 7 bits. Windows ignores a value that is not newer.
        for (int t = 4; t + 7 < i; t++)
        {
            if (next[t] != 0x2A || next[t + 1] != 0x06) continue;
            int end = t + 2;
            while (end < i - 1 && (next[end] & 0x80) != 0) end++;
            var time = new List<byte>();
            for (long v = now; ; v >>= 7) { if (v < 0x80) { time.Add((byte)v); break; } time.Add((byte)(v & 0x7F | 0x80)); }
            if (end - (t + 2) + 1 != time.Count) return null;
            for (int k = 0; k < time.Count; k++) next[t + 2 + k] = time[k];
            return next.ToArray();
        }
        return null;
    }
}

/// <summary>
/// Brightness per display in percent. Several displays keep the difference between them: a level can go below 0 or
/// above 100 here while the display stays at its limit, so turning back gives the same difference again.
/// </summary>
public static class Brightness
{
    private static readonly object Lock = new();
    private static readonly Dictionary<string, double> Level = new();
    private static readonly Dictionary<string, int> Pending = new(), Written = new();
    /// <summary>Displays that are getting a value now, and until when their answer can still be the old one.</summary>
    private static readonly HashSet<string> Writing = new();
    private static readonly Dictionary<string, DateTime> QuietUntil = new();
    /// <summary>Displays that do not tell their brightness. They can still take one, unless they refused that a moment ago.</summary>
    private static readonly HashSet<string> Silent = new();
    private static readonly Dictionary<string, DateTime> RefusedUntil = new();
    private static bool _reading, _again;

    /// <summary>Called (not on the plugin's own turn) after a display did not take a value.</summary>
    public static Action<string>? Failed;

    private static int Clamp(double v) => (int)Math.Round(Math.Clamp(v, 0, 100), MidpointRounding.AwayFromZero);

    public static int? Of(string key) { lock (Lock) return Level.TryGetValue(key, out var v) ? Clamp(v) : null; }

    /// <summary>One number for several displays: the average of what they show. Null when none is known.</summary>
    public static int? Of(IEnumerable<string> keys)
    {
        lock (Lock)
        {
            var all = keys.Where(Level.ContainsKey).Select(k => Math.Clamp(Level[k], 0, 100)).ToList();
            return all.Count == 0 ? null : Clamp(all.Average());
        }
    }

    private static double? Shared(IEnumerable<string> keys)
    {
        var all = keys.Where(Level.ContainsKey).Select(k => Level[k]).ToList();
        return all.Count == 0 ? null : all.Average();
    }

    /// <summary>A display that does not tell its brightness joins at the level of the others, or halfway when it is alone.</summary>
    private static void LetSilentJoin(IEnumerable<string> keys)
    {
        foreach (var k in keys.Where(k => !Level.ContainsKey(k) && Silent.Contains(k) && DateTime.UtcNow >= RefusedUntil.GetValueOrDefault(k)).ToList())
            Level[k] = Math.Clamp(Shared(keys) ?? 50, 0, 100);
    }

    /// <summary>
    /// Turns by steps, to whole steps: 66 goes to 70, then 75. Several displays go on until the last one is at its limit,
    /// so also one that was much darker than the others gets all the way up.
    /// </summary>
    public static bool Turn(IReadOnlyList<string> keys, int ticks, int step)
    {
        lock (Lock)
        {
            LetSilentJoin(keys);
            if (Shared(keys) is not { } now) return false;
            var all = keys.Where(Level.ContainsKey).Select(k => Level[k]).ToList();
            double low = now - all.Max(), high = now + 100 - all.Min();
            double at = Math.Clamp(now, low, high) / step;
            double next = ticks > 0 ? Math.Floor(at + 1e-6) + ticks : Math.Ceiling(at - 1e-6) + ticks;
            Shift(keys, Math.Clamp(next * step, low, high) - now);
        }
        return true;
    }

    /// <summary>Several displays to one level, with the difference between them.</summary>
    public static bool Together(IReadOnlyList<string> keys, double level)
    {
        lock (Lock)
        {
            LetSilentJoin(keys);
            if (Shared(keys) is not { } now) return false;
            Shift(keys, Math.Clamp(level, 0, 100) - now);
        }
        return true;
    }

    private static void Shift(IReadOnlyList<string> keys, double by)
    {
        foreach (var k in keys.Where(Level.ContainsKey)) Level[k] += by;
        Queue(keys);
    }

    /// <summary>Each display to its own level.</summary>
    public static void Set(IReadOnlyDictionary<string, double> levels)
    {
        lock (Lock)
        {
            foreach (var (k, v) in levels) Level[k] = v;
            Queue(levels.Keys);
        }
    }

    public static Dictionary<string, double> Save(IEnumerable<string> keys) { lock (Lock) return keys.Where(Level.ContainsKey).ToDictionary(k => k, k => Level[k]); }

    private static void Queue(IEnumerable<string> keys)
    {
        foreach (var k in keys.Where(Level.ContainsKey))
        {
            Pending[k] = Clamp(Level[k]);
            if (Writing.Add(k)) _ = Task.Run(() => Write(k));
        }
    }

    /// <summary>A display needs about 50 ms per value, some much more, so only the newest one is sent and none waits for another.</summary>
    private static void Write(string key)
    {
        while (true)
        {
            int level;
            lock (Lock)
            {
                if (!Pending.Remove(key, out level)) { Writing.Remove(key); QuietUntil[key] = DateTime.UtcNow.AddSeconds(2); return; }
                Written[key] = level;
            }
            bool taken;
            try { taken = Ddc.SetBrightness(key, level); }
            catch (Exception e) { Log.Write("brightness: " + e.Message); taken = false; }
            if (taken) continue;
            lock (Lock)
            {
                if (Pending.ContainsKey(key)) continue; // a newer value is waiting: that one is tried first
                RefusedUntil[key] = DateTime.UtcNow.AddMinutes(1);
                if (Silent.Contains(key)) Level.Remove(key); // that level was only a guess
            }
            Failed?.Invoke(key);
        }
    }

    /// <summary>
    /// Asks the displays; also their own buttons can have changed it. Slow, so not on the plugin's own turn. A display that
    /// misses a question keeps the level it had. While one round is busy, another call only makes it go round once more.
    /// </summary>
    public static void Refresh()
    {
        lock (Lock) { if (_reading) { _again = true; return; } _reading = true; }
        try
        {
            do
            {
                lock (Lock) _again = false;
                var here = Ddc.Placed().Select(p => p.Key).ToHashSet();
                lock (Lock) foreach (var gone in Level.Keys.Where(k => !here.Contains(k)).ToList()) Level.Remove(gone);
                Ddc.ReadBrightness(k => { lock (Lock) return Settled(k); }, Answer);
            }
            while (GoRoundAgain());
        }
        finally { lock (Lock) _reading = false; }
    }

    /// <summary>In one go with ending the round, so that a call in between is never lost.</summary>
    private static bool GoRoundAgain() { lock (Lock) { if (!_again) _reading = false; return _again; } }

    private static bool Settled(string key) => !Writing.Contains(key) && DateTime.UtcNow >= QuietUntil.GetValueOrDefault(key);

    private static void Answer(string key, int? read)
    {
        lock (Lock)
        {
            if (!Settled(key)) return; // turned in the meantime: that is newer
            if (read is not { } v)
            {
                Silent.Add(key);
                // It neither tells nor takes a brightness.
                if (DateTime.UtcNow < RefusedUntil.GetValueOrDefault(key)) Level.Remove(key);
                return;
            }
            Silent.Remove(key);
            if (Written.Remove(key, out int sent) && Math.Abs(sent - v) > 1) Log.Write($"brightness of {Ddc.EdidName(key) ?? key}: sent {sent}%, but the display says {v}%");
            if (!Level.TryGetValue(key, out var old) || Clamp(old) != v) Level[key] = v;
        }
    }
}

/// <summary>
/// Made up displays for tests, so that nothing on the desk changes: on with the environment variable STAN_MONITOR_TEST,
/// a folder with screens.json. Everything the plugin would do to a display is written to calls.log in that folder.
/// </summary>
public static class Fake
{
    public static readonly string? Dir = Environment.GetEnvironmentVariable("STAN_MONITOR_TEST") is { Length: > 0 } d ? d : null;
    public static bool On => Dir != null;

    private static readonly object Lock = new();
    private static JsonObject? _state;

    private static JsonObject State => _state ??= JsonNode.Parse(File.ReadAllText(Path.Combine(Dir!, "screens.json")))!.AsObject();
    private static IEnumerable<JsonObject> All => State["screens"]!.AsArray().Select(s => s!.AsObject()).Where(s => !File.Exists(Path.Combine(Dir!, "gone-" + (int)s["display"]!)));
    private static JsonObject? One(string key) => All.FirstOrDefault(s => (string)s["key"]! == key);

    public static void Call(string what) { lock (Lock) File.AppendAllText(Path.Combine(Dir!, "calls.log"), what + "\n"); }

    public static List<(string Key, int Display, bool Primary, int X, int Y)> Placed()
    { lock (Lock) return All.Select(s => ((string)s["key"]!, (int)s["display"]!, (bool?)s["primary"] ?? false, (int?)s["x"] ?? 0, (int?)s["y"] ?? 0)).ToList(); }

    public static MonitorCaps? Caps(string key)
    {
        if (Slow(key) is > 0 and var ms) { Call($"asked {Display(key)}"); Thread.Sleep(ms); return null; }
        lock (Lock) return One(key) is { } s ? new MonitorCaps { Model = (string)s["model"]!, Display = (int)s["display"]!, Inputs = s["inputs"]!.AsArray().Select(i => (int)i!).ToList() } : null;
    }

    /// <summary>A monitor that needs this many ms to say nothing about its inputs.</summary>
    private static int Slow(string key) { lock (Lock) return (int?)One(key)?["slow"] ?? 0; }

    public static int Input(string key) { lock (Lock) return One(key) is { } s ? (int)s["input"]! : -1; }

    public static bool SetInput(string key, int code)
    {
        lock (Lock) { if (One(key) is not { } s || (bool?)s["stuck"] == true) return false; s["input"] = code; }
        Call($"input {Display(key)} {code}");
        return true;
    }

    /// <summary>"mute": it takes a brightness but does not tell it; with "slow" that takes a while. "missed": the question goes wrong while the file missed is there.</summary>
    public static int? Light(string key)
    {
        Thread.Sleep(Slow(key));
        lock (Lock) return (bool?)One(key)?["mute"] == true || File.Exists(Path.Combine(Dir!, "missed")) ? null : (int?)One(key)?["brightness"];
    }

    public static bool SetLight(string key, int value)
    {
        Thread.Sleep(50); // as slow as a real display
        lock (Lock) { if (One(key) is not { } s || s["brightness"] == null || (bool?)s["stuck"] == true) return false; s["brightness"] = value; }
        Call($"brightness {Display(key)} {value}");
        return true;
    }

    public static Dictionary<string, bool?> Hdr() { lock (Lock) return All.ToDictionary(s => (string)s["key"]!, s => (bool?)s["hdr"]); }

    public static bool SetHdr(string key, bool on)
    {
        Thread.Sleep(300);
        lock (Lock) { if (One(key) is not { } s || s["hdr"] == null || (bool?)s["stuck"] == true) return false; s["hdr"] = on; }
        Call($"hdr {Display(key)} {(on ? "on" : "off")}");
        return true;
    }

    public static bool? Night { get { lock (Lock) return (bool?)State["night"]; } }

    public static bool SetNight(bool on)
    {
        lock (Lock) { if (State["night"] == null) return false; State["night"] = on; }
        Call("night " + (on ? "on" : "off"));
        return true;
    }

    private static int Display(string key) { lock (Lock) return (int?)One(key)?["display"] ?? 0; }
}
