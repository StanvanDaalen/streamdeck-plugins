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

        if (Arg("--title") is { } titles) { foreach (var x in titles.Split('|')) Console.WriteLine($"{x} => {BlockArt.Short(x)}"); return 0; }
        if (Arg("--facts") is { } about)
        {
            // --facts "title|artist|seconds": what is found, and how long it takes.
            var p = about.Split('|');
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var who = await SongFacts.FindArtist(p[1]); long one = clock.ElapsedMilliseconds;
            var what = await SongFacts.FindSong(p[0], p[1]); long two = clock.ElapsedMilliseconds;
            var text = await new LyricsFinder().Find(p[0], p[1], TimeSpan.FromSeconds(double.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture)));
            Console.WriteLine($"{about}: {who} {one} ms, {what} {two - one} ms, words {text?.Words != null}");
            foreach (var l in text?.Lines.Where(l => l.Text.Length > 0).Take(4) ?? []) Console.WriteLine($"  {l.At.TotalSeconds:0.00} {l.Text}");
            return 0;
        }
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
