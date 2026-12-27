namespace StanSpotify;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder. Anything we launch (Steam, a game, Spotify, Chrome)
        // inherits that working folder and keeps it locked for as long as it runs, so Stream Deck can then
        // neither remove nor update the plugin. Work from the user folder instead (all our files use full paths).
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        GameVolume.PanelArt.Log = Log.Write;
        GameVolume.TouchStrip.Log = Log.Write;
        GameVolume.DialSize.Logger = Log.Write;
        GameVolume.WindowPlacement.Logger = Log.Write;
        string? Arg(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

#if TEST
        if (Arg("--paint") is { } list) { TestPaint.Run(list); return 0; }
#endif

        if (Arg("--nearby") is { } near)
        {
            // Diagnostic output: the devices on the home network.
            File.WriteAllLines(near, (await Nearby.Scan()).Select(d => d.ToString()));
            return 0;
        }

        if (Arg("--dump") is { } file)
        {
            // Diagnostic output: what the plugin sees of Spotify right now.
            var media = new SpotifyMedia();
            await media.RefreshAsync();
            var s = media.State;
            File.WriteAllText(file,
                $"running={SpotifyMedia.IsRunning} session={s.HasSession} playing={s.Playing} title={s.Title} artist={s.Artist}\n" +
                $"position={s.Position} duration={s.Duration} shuffle={s.Shuffle} repeat={s.Repeat} art={s.Artwork?.Length ?? 0}\n" +
                $"volume={SpotifyAudio.Volume()} muted={SpotifyAudio.Muted()}\n");
            return 0;
        }

        var port = Arg("-port");
        var uuid = Arg("-pluginUUID");
        var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;

        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (System.Net.WebSockets.WebSocketException) { Log.Write("Stream Deck closed the connection"); } // it quit or restarted
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }
}

internal static class Log
{
#if TEST
    // The test build never touches your login, log or lists.
    public static readonly string Dir = Path.Combine(Path.GetTempPath(), "StanSpotifyTest");
#else
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanSpotify");
#endif

    public static void Write(string line)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var path = Path.Combine(Dir, "plugin.log");
            if (File.Exists(path) && new FileInfo(path).Length > 512_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}\n");
        }
        catch { }
    }
}
