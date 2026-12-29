namespace VpnControl;

/// <summary>Files in %APPDATA%\StanVpn: the country used last, the list of countries, flags and the log.</summary>
internal static class Store
{
    /// <summary>A test beside the installed plugin, in its own folder (STAN_VPN_DIR).</summary>
    public static readonly bool Testing = Environment.GetEnvironmentVariable("STAN_VPN_DIR") is { Length: > 0 };
    public static readonly int? TestPort = Testing && int.TryParse(Environment.GetEnvironmentVariable("STAN_VPN_PORT"), out var port) ? port : null;
    public static readonly string Dir = Environment.GetEnvironmentVariable("STAN_VPN_DIR") is { Length: > 0 } test ? test
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanVpn");
    private static readonly object Lock = new();
    private static string LastFile => Path.Combine(Dir, "last.txt");
    private static string? _last;

    public static string Last
    {
        get
        {
            if (_last != null) return _last;
            try { _last = File.ReadAllText(LastFile).Trim(); } catch { }
            return _last = _last is { Length: 2 } ? _last : "NL";
        }
        set
        {
            if (_last == value) return;
            _last = value;
            try { Directory.CreateDirectory(Dir); File.WriteAllText(LastFile, value); } catch (Exception e) { Log("last: " + e.Message); }
        }
    }

    /// <summary>The five countries used last, the newest first.</summary>
    public static IReadOnlyList<string> Recent
    {
        get
        {
            if (_recent != null) return _recent;
            try { _recent = File.ReadAllText(Path.Combine(Dir, "recent.txt")).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(x => x.Length == 2).Distinct().Take(5).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (_recent is { Count: > 0 }) return _recent;
            // Not kept before 1.6.1: the servers that worked tell it too.
            try { _recent = new DirectoryInfo(Dir).GetFiles("server-??.txt").OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.Name.Substring(7, 2)).Take(5).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _recent = new(); }
            return _recent;
        }
    }
    private static List<string>? _recent;

    public static void Used(string code)
    {
        if (Recent.FirstOrDefault() == code) return;
        _recent = Recent.Where(x => x != code).Prepend(code).Take(5).ToList();
        try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "recent.txt"), string.Join(' ', _recent)); } catch (Exception e) { Log("recent: " + e.Message); }
    }

    /// <summary>
    /// What a tap on a dial from before the choice does. Until 1.6.1 that was the same as a click and it stays so. Only
    /// where 1.7 already ran (its extension is still there at the first start) a tap keeps opening the countries.
    /// </summary>
    public static string OldTap { get; private set; } = "";

    /// <param name="extension">The version of the extension in its folder, before this plugin renews it; null without one.</param>
    public static void ReadOldTap(string? extension)
    {
        var file = Path.Combine(Dir, "tap.txt");
        try
        {
            if (File.Exists(file)) { OldTap = File.ReadAllText(file).Trim() == "pick" ? "pick" : ""; return; }
            OldTap = extension == "2.1.2" ? "pick" : "";
            Directory.CreateDirectory(Dir);
            File.WriteAllText(file, OldTap);
        }
        catch (Exception e) { Log("tap: " + e.Message); }
    }

    /// <summary>The country the VPN should be on in, also after a restart; "" when it is off.</summary>
    public static string On
    {
        get { try { return File.ReadAllText(Path.Combine(Dir, "on.txt")).Trim(); } catch { return ""; } }
        set { try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "on.txt"), value); } catch (Exception e) { Log("on: " + e.Message); } }
    }

    /// <summary>The country that Volume &amp; Launcher turned on for a service ("VPN first"); "" once you chose something yourself.</summary>
    public static string Auto { get => _auto ??= Read("auto.txt") is { Length: 2 } s ? s : ""; set { if (Auto != value) Write("auto.txt", _auto = value); } }
    private static string? _auto;

    /// <summary>Off again when the next service does not need the VPN. Only when it was turned on for a service.</summary>
    public static bool AutoOff { get => _autoOff ??= Read("auto-off.txt") == "on"; set { _autoOff = value; Write("auto-off.txt", value ? "on" : ""); } }
    private static bool? _autoOff;

    private static string Read(string name) { try { return File.ReadAllText(Path.Combine(Dir, name)).Trim(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; } }
    private static void Write(string name, string text) { try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, name), text); } catch (Exception e) { Log(name + ": " + e.Message); } }

    /// <summary>The country that comes back by itself, when, and how long the pause was; also after a restart. Null when the VPN is not paused.</summary>
    public static (string Code, DateTimeOffset Until, int Minutes)? Pause
    {
        get
        {
            if (_pauseRead) return _pause;
            _pauseRead = true;
            try
            {
                var parts = File.ReadAllText(Path.Combine(Dir, "pause.txt")).Trim().Split(' ');
                if (parts.Length is 2 or 3 && parts[0].Length == 2) _pause = (parts[0], DateTimeOffset.FromUnixTimeSeconds(long.Parse(parts[1])), parts.Length == 3 ? int.Parse(parts[2]) : 0); // no length before 1.10
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or OverflowException or ArgumentException) { }
            return _pause;
        }
        set
        {
            if (Pause == value) return;
            _pause = value;
            try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "pause.txt"), value is { } p ? $"{p.Code} {p.Until.ToUnixTimeSeconds()} {p.Minutes}" : ""); } catch (Exception e) { Log("pause: " + e.Message); }
        }
    }
    private static (string Code, DateTimeOffset Until, int Minutes)? _pause;
    private static bool _pauseRead;

    /// <summary>The server that last worked, per country. Used again, as every other server counts as one more device at NordVPN.</summary>
    public static string? Server(string code)
    {
        try { return File.ReadAllText(Path.Combine(Dir, "server-" + code + ".txt")).Trim() is { Length: > 0 } s && s.EndsWith(".proxy.nordvpn.com", StringComparison.Ordinal) ? s : null; } catch { return null; }
    }

    public static void SetServer(string code, string? host)
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "server-" + code + ".txt"), host ?? ""); } catch (Exception e) { Log("server: " + e.Message); }
    }

    public static void Log(string msg)
    {
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var path = Path.Combine(Dir, "plugin.log");
                if (new FileInfo(path) is { Exists: true, Length: > 1_000_000 }) File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
            }
            catch { }
        }
    }
}
