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

    /// <summary>The country the VPN should be on in, also after a restart; "" when it is off.</summary>
    public static string On
    {
        get { try { return File.ReadAllText(Path.Combine(Dir, "on.txt")).Trim(); } catch { return ""; } }
        set { try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "on.txt"), value); } catch (Exception e) { Log("on: " + e.Message); } }
    }

    /// <summary>The country that comes back by itself, and when; also after a restart. Null when the VPN is not paused.</summary>
    public static (string Code, DateTimeOffset Until)? Pause
    {
        get
        {
            if (_pauseRead) return _pause;
            _pauseRead = true;
            try
            {
                var parts = File.ReadAllText(Path.Combine(Dir, "pause.txt")).Trim().Split(' ');
                if (parts.Length == 2 && parts[0].Length == 2) _pause = (parts[0], DateTimeOffset.FromUnixTimeSeconds(long.Parse(parts[1])));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or OverflowException or ArgumentException) { }
            return _pause;
        }
        set
        {
            if (Pause == value) return;
            _pause = value;
            try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "pause.txt"), value is { } p ? $"{p.Code} {p.Until.ToUnixTimeSeconds()}" : ""); } catch (Exception e) { Log("pause: " + e.Message); }
        }
    }
    private static (string Code, DateTimeOffset Until)? _pause;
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
