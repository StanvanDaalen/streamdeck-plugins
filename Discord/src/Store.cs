namespace DiscordControl;

/// <summary>The plugin's folder in %APPDATA% (login, profile pictures) and its log.</summary>
public static class Store
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanDiscord");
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
