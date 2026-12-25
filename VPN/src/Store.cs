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
