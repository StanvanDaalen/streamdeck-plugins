namespace DiscordControl;

/// <summary>The plugin's folder in %APPDATA% (login, profile pictures) and its log.</summary>
public static class Store
{
    // Another folder for tests, so they never touch your login.
    public static readonly string Dir = Environment.GetEnvironmentVariable("STAN_DISCORD_DIR") is { Length: > 0 } test ? test : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanDiscord");
    private static readonly string LogPath = Path.Combine(Dir, "plugin.log");
    private static readonly object Lock = new();

    public static void ResetLog()
    {
        Directory.CreateDirectory(Dir);
        try { File.WriteAllText(LogPath, ""); } catch { }
    }

    public static void Log(string msg)
    {
        lock (Lock) { try { File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss} {msg}\n"); } catch { } }
    }
}
