namespace ObsControl;

internal static class Log
{
    // Next to the plugin itself: a folder that already exists, so a Store app (such as Claude) that
    // starts the plugin for testing does not get a private redirected copy of it.
    private static readonly string FilePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "plugin.log"));
    private static readonly object Lock = new();

    public static void Write(string msg)
    {
        lock (Lock)
            try
            {
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 300_000) File.Delete(FilePath);
                File.AppendAllText(FilePath, $"{DateTime.Now:dd-MM HH:mm:ss.fff} {msg}\n");
            }
            catch { }
    }
}
