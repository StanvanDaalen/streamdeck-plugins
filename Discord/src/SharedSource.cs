using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DiscordControl;

/// <summary>
/// What you share now, so the Away key can share the same again. Discord's link says which game it is, but of a screen or a
/// window only that you share something. Which one it is stands in Discord's own log: a line for every share that starts.
/// </summary>
internal static class SharedSource
{
    /// <summary>Another folder for tests.</summary>
    private static string LogDir => Environment.GetEnvironmentVariable("STAN_DISCORD_LOGS") is { Length: > 0 } test ? test
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "discord", "logs");

    /// <summary>kind "game" (pid, process), "screen" (device, number, of) or "window" (title). A screen without a device is the main screen.</summary>
    public static JsonObject Now(int? pid)
    {
        if (pid is > 0) return Game(pid.Value);
        var line = "";
        try { line = LastStart(); }
        catch (Exception e) { Store.Log("share: Discord's log: " + e.Message); }
        if (Regex.Match(line, @"running game (?:source )?pid (\d+)") is { Success: true } game) return Game(int.Parse(game.Groups[1].Value));
        var source = Regex.Match(line, @"for source id (\S+) and name (.*) and pid \S+$");
        var id = source.Groups[1].Value;
        if (id.StartsWith("window:") && long.TryParse(id.Split(':')[1], out var hwnd))
            return new JsonObject { ["kind"] = "window", ["title"] = Title((IntPtr)hwnd) is { Length: > 0 } now ? now : source.Groups[2].Value };
        var screen = new JsonObject { ["kind"] = "screen" };
        if (id.StartsWith("screen-handle:") && long.TryParse(id.Split(':')[1], out var handle) && Device((IntPtr)handle) is { } device)
        {
            screen["device"] = device;
            screen["of"] = ScreenPicker.Screens().Count;
            // The number Discord itself gave it: "Screen 2".
            if (Regex.Match(source.Groups[2].Value, @"(\d+)$") is { Success: true } n) screen["number"] = int.Parse(n.Value);
        }
        else Store.Log("share: which screen is not known, so it will be the main screen");
        return screen;
    }

    /// <summary>The number Discord gives this screen now; null when it is not there.</summary>
    public static int? Number(JsonObject screen)
    {
        var all = ScreenPicker.Screens();
        if ((string?)screen["device"] is not { } device) return all.FindIndex(s => s.Main) + 1;
        int at = all.FindIndex(s => s.Device == device) + 1;
        if (at == 0) return null;
        return (int?)screen["of"] == all.Count && (int?)screen["number"] is { } own ? own : at;
    }

    /// <summary>The game, also when it was started again meanwhile; null when it is closed.</summary>
    public static int? Running(JsonObject game)
    {
        var name = (string?)game["process"] ?? "";
        if (name.Length == 0) return null;
        var same = System.Diagnostics.Process.GetProcessesByName(name);
        var pids = same.Select(p => p.Id).ToList();
        foreach (var p in same) p.Dispose();
        return (int?)game["pid"] is { } pid && pids.Contains(pid) ? pid : pids.Count == 1 ? pids[0] : null;
    }

    private static JsonObject Game(int pid)
    {
        var name = "";
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); name = p.ProcessName; } catch { }
        return new JsonObject { ["kind"] = "game", ["pid"] = pid, ["process"] = name };
    }

    /// <summary>The last line about a share that started, also when Discord began a new log since then.</summary>
    private static string LastStart()
    {
        var mark = "[startStreamWithSource] Starting stream for "u8;
        foreach (var name in new[] { "renderer_js.log", "renderer_js.old.log" })
        {
            var path = Path.Combine(LogDir, name);
            if (!File.Exists(path)) continue;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[file.Length];
            int read = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            var text = bytes.AsSpan(0, read);
            int at = text.LastIndexOf(mark);
            if (at < 0) continue;
            text = text[at..];
            int end = text.IndexOf((byte)'\n');
            return Encoding.UTF8.GetString(end < 0 ? text : text[..end]).TrimEnd();
        }
        return "";
    }

    private static string? Device(IntPtr monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(monitor, ref info) ? info.Device : null;
    }

    private static string Title(IntPtr window)
    {
        var text = new StringBuilder(512);
        GetWindowTextW(window, text, text.Capacity);
        return text.ToString();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr window, StringBuilder text, int size);
}
