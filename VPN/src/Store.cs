namespace VpnControl;

/// <summary>Files in %APPDATA%\StanVpn: the country used last, the list of countries, flags and the log.</summary>
internal static class Store
{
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
