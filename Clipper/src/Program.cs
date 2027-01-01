using System.Drawing;

namespace ClipperControl;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder; anything we launch would keep it locked. Work from the user folder.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        GameVolume.PanelArt.Log = Log.Write;
        GameVolume.DialSize.Logger = Log.Write;
        if (Arg("--assets") is { } dir) { Art.WriteAssets(dir); return 0; }
        // Diagnostics: every picture, from the real clips.
        if (Arg("--times") is { } times)
        {
            Directory.CreateDirectory(times);
            var blue = System.Drawing.ColorTranslator.FromHtml("#5cc8f5");
            void Save(string n, string url) => File.WriteAllBytes(Path.Combine(times, n + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            int i = 0;
            foreach (var t in new[] { 9, .06, .16, .28, .4, .52, .66, .76 }) { Save($"a{i}", Art.TimeKey(blue, "45", "sec", "2\u00d7 5 min", 1, true, t)); Save($"b{i}", Art.TimeKey(blue, "5", "min", null, .4, true, t)); Save($"c{i}", Art.RecordKey(blue, true, t)); Save($"d{i++}", Art.CopyKey(blue, null, true, t)); }
            return 0;
        }
        if (Arg("--art") is { } art) { await Pictures(art); return 0; }
        // --state "" says what the plugin sees in Clipper now; --do "copy|cut 15" does it with the newest clip.
        if (Arg("--state") != null) { State(); return 0; }
        if (Arg("--do") is { } what) return await Do(what, Arg("--clip"));

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }

    private static void State()
    {
        var c = new ClipperApp();
        c.Update();
        Console.WriteLine($"installed={c.Installed} running={c.Running} enabled={c.Enabled} editing={c.Editing} buffer={c.BufferSince} recording={c.RecordingSince} game={c.Game} ({c.GamePid}) seconds={c.Seconds} short={c.Length("short")} long={c.Length("long")} accent={ColorTranslator.ToHtml(c.Accent)} sound={(c.SoundProblem ? "problem" : "ok")} clips={c.ClipsDir}");
        foreach (var k in new[] { "hotkey", "record_hotkey", "master_hotkey", "screenshot_hotkey" }) Console.WriteLine($"{k}: {c.HasKey(k)}");
        foreach (var x in ClipList.Scan(c.ClipsDir ?? "").Take(6)) Console.WriteLine($"{x.Time:yyyy-MM-dd HH:mm} {x.Name} | {x.Age(DateTime.Now)} | {x.Path}");
    }

    private static async Task<int> Do(string what, string? file)
    {
        var app = new ClipperApp();
        app.Update();
        var clip = file != null ? new Clip(file, File.GetLastWriteTime(file), new FileInfo(file).Length) : ClipList.Scan(app.ClipsDir ?? "").First();
        if (what == "copy") Console.WriteLine(FileClipboard.Copy(clip.Path));
        if (what == "bin") Console.WriteLine(Shell.Recycle(clip.Path));
        if (what.StartsWith("cut ")) Console.WriteLine(await ClipList.Cut(clip, int.Parse(what[4..])));
        if (what.StartsWith("press ")) Console.WriteLine(app.Press(what[6..]));
        return 0;
    }

    private static async Task Pictures(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, string url) => File.WriteAllBytes(Path.Combine(dir, name + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        var app = new ClipperApp();
        app.Update();
        var clips = new ClipList();
        var all = ClipList.Scan(app.ClipsDir ?? "");
        var c = app.Accent;
        foreach (var x in all.Take(6)) clips.End(x);
        for (int i = 0; i < 100 && all.Take(6).Any(x => clips.Length(x) == null); i++) await Task.Delay(100);
        foreach (var x in all.Take(6)) for (int k = 0; k < 4; k++) clips.Moment(x, k);
        for (int i = 0; i < 200 && all.Take(6).Any(x => clips.Moment(x, 3) == null || clips.Moment(x, 2) == null); i++) await Task.Delay(100);
        var logo = GameLogo.Of("Raft", 0);
        Save("key-ready", Art.ClipKey(c, 1, true, null, null, null));
        Save("key-game", Art.ClipKey(c, 1, true, logo, null, null));
        Save("key-fill", Art.ClipKey(c, .62, true, logo, null, null));
        Save("key-wait", Art.ClipKey(c, null, true, null, null, null));
        Save("key-off", Art.ClipKey(c, null, false, null, null, null));
        Save("key-forgot", Art.ClipKey(c, null, false, logo, .9f, null));
        Save("key-sweep", Art.ClipKey(c, 1, true, logo, null, .5f));
        Save("key-rec", Art.Recording("2:14"));
        Save("key-sound", Art.IconKey("sound", Art.Orange, true));
        Save("key-closed", Art.IconKey("power", c, false));
        Save("key-short", Art.ClipKey(c, 1, true, null, null, null, "15 s"));
        Save("key-long", Art.ClipKey(c, .4, true, null, null, null, "5 min"));
        Save("key-long-off", Art.ClipKey(c, null, false, null, null, null, "1:30"));
        Save("key-editing", Art.IconKey("edit", c, true));
        Save("key-none", Art.Picture(c, null, null, "No clips", null));
        for (int i = 0; i < Math.Min(6, all.Count); i++)
        {
            Save("last-" + i, Art.Picture(c, clips.End(all[i]), all[i].Name, all[i].Age(DateTime.Now), i == 1 ? "copy" : i == 2 ? "check" : null, i == 3 ? .6 : 0));
            Save("dial-clip-" + i, Art.Browse(c, all[i], clips.End(all[i]), Plugin.Time(clips.Length(all[i]) ?? 0), all[i].Age(DateTime.Now), i == 1 ? "Copied" : null, i, all.Count, i % 2 == 0));
        }
        for (int i = 0; i < Math.Min(3, all.Count); i++) Save("copy-" + i, Art.CopyKey(c, clips.End(all[i]), true, i == 1 ? .2 : 9));
        // As the left one of two keys with one rim.
        using (GameVolume.Block.Use(new GameVolume.BlockPlace(false, false, true, false, 0, 0, 2, 1)))
        {
            if (all.Count > 0) Save("copy-block", Art.CopyKey(c, clips.End(all[0]), true, 9));
            Save("copy-none", Art.CopyKey(c, null, false, 9));
        }
        foreach (var (name, m) in new (string, GameVolume.BoldModel)[]
        {
            ("game", Bold.Status(c, "Raft", "Clip of 45 s", "28 s", GameVolume.BoldArt.Copy(logo) ?? GameVolume.BoldArt.AppIcon(ClipperApp.Exe), .6, false)), ("off", Bold.Status(c, "Clipper", "Clipping is off", "", GameVolume.BoldArt.AppIcon(ClipperApp.Exe), null, true)),
            ("closed", GameVolume.BoldDial.Closed("Clipper", GameVolume.BoldArt.AppIcon(ClipperApp.Exe))), ("opening", GameVolume.BoldDial.Closed("Clipper", GameVolume.BoldArt.AppIcon(ClipperApp.Exe), opening: true)),
            ("trim", Bold.Trim(c, Enumerable.Range(0, 4).Select(k => all.Count > 0 ? GameVolume.BoldArt.Copy(clips.Moment(all[0], k)) : null).ToList(), .4, 15)), ("clip", Bold.Browse(c, "Raft 4", all.Count > 0 ? GameVolume.BoldArt.Copy(clips.End(all[0])) : null, "0:45 · 2 min", 1, 5, "x")),
        }) { using var b = GameVolume.BoldDial.Still(null, m); b.Save(Path.Combine(dir, "bold-" + name + ".png")); }
        if (all.Count > 0) Save("dial-trim", Art.Trim(c, Enumerable.Range(0, 4).Select(k => clips.Moment(all[0], k)).ToList(), .4, "Last 15 s", true));
        Save("dial-ready", Art.Status(c, "film", true, "Desktop", "45 s ready", null, 1, c, true));
        Save("dial-game", Art.Status(c, "film", true, "Raft", "28 s ready", logo, .6, c, true));
        Save("dial-off", Art.Status(c, "film", false, "Off", "Raft is running", null, 0, c, true));
        Save("dial-rec", Art.Status(c, "record", true, "Recording", "2:14", null, 1, Art.Red, true));
        Save("dial-sound", Art.Status(Art.Orange, "sound", true, "Raft", "Sound problem", null, 1, c, false));
        Save("dial-closed", Art.Status(c, "power", false, "Clipper", "Press to start", null, 0, c, true));
    }
}

internal static class Log
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanClipper");
    private static readonly object Lock = new();

    public static void Write(string msg)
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
