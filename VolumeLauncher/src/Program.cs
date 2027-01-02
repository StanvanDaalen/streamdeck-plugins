using System.Text;

namespace GameVolume;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder. Anything we launch (Steam, a game, Spotify, Chrome)
        // inherits that working folder and keeps it locked for as long as it runs, so Stream Deck can then
        // neither remove nor update the plugin. Work from the user folder instead (all our files use full paths).
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        PanelArt.Log = SettingsStore.Log;
        TouchStrip.Log = SettingsStore.Log;
        WindowPlacement.Logger = SettingsStore.Log;
        DialSize.Logger = SettingsStore.Log;
        if (Arg("--assets") is { } dir) { Glyphs.WriteAssets(dir, SeriesArt.ListAssets); return 0; }
        if (args.Contains("--monitors")) // diagnostics: the monitors the Window setting offers
        {
            foreach (var m in WindowPlacement.Monitors())
                Console.WriteLine($"{m.Label} | {m.Bounds.Left},{m.Bounds.Top} {m.Bounds.Right - m.Bounds.Left}x{m.Bounds.Bottom - m.Bounds.Top} | {m.Id}");
            return 0;
        }
        if (args.Length == 4 && args[0] == "--place") // diagnostics: --place <process> <main|mouse|model> <max|left|…>
        {
            var mon = WindowPlacement.Monitors().FirstOrDefault(m => m.Model == args[2])?.Id ?? args[2];
            var spot = new WindowPlacement.Spot(mon, args[2], args[3], false);
            if (WindowControl.FindApp(args[1]) is { } w) WindowPlacement.Place(w.Window, spot);
            return 0;
        }
        SettingsStore.Load();
        if (!SettingsStore.Testing) ChromeExtension.Sync();
        if (Arg("--closed-test") is { } closedPng)
        {
            // Diagnostic: the "Open <app>" cover a closed App Volume app shows.
            var app = Arg("--app") ?? "chrome";
            var exe = SettingsStore.Current.AppExes.GetValueOrDefault(app);
            var art = new ArtworkService(new GameLibrary());
            var a = art.ForExe("app:" + app, exe) ?? art.NoGame;
            var url = art.ClosedCover(a, Arg("--name") ?? "Chrome");
            File.WriteAllBytes(closedPng, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            return 0;
        }
        if ((Arg("--system-look") ?? Arg("--app-look")) is { } lookDir)
        {
            // Diagnostic: the System Volume dial's Look previews, with the settings given as JSON (--settings).
            Directory.CreateDirectory(lookDir);
            var settings = System.Text.Json.Nodes.JsonNode.Parse(Arg("--settings") ?? "{}")!.AsObject();
            int n = 0;
            foreach (var (title, image) in await new Plugin(0, "", "").SystemLookTest(settings, Arg("--app-look") != null))
                File.WriteAllBytes(Path.Combine(lookDir, $"{++n} {title}.png"), Convert.FromBase64String(image[(image.IndexOf(',') + 1)..]));
            return 0;
        }
        if (Arg("--watch-test") is { } watchDir)
        {
            // Diagnostic: the Continue Watching dial in every look, on a copy of the touch strip background (--strip).
            Directory.CreateDirectory(watchDir);
            await WatchKeys.LookTest(watchDir, Arg("--strip"));
            return 0;
        }
        if (Arg("--framing-find") is { } findIn) { await Framing.Find(findIn); return 0; }
        if (Arg("--framing-look") is { } framingDir)
        {
            // Diagnostic: the PNG files in a folder on the keys, with where Windows sees faces and words.
            foreach (var png in Directory.GetFiles(framingDir, "*.png").Where(f => !Path.GetFileName(f).StartsWith('_')).ToList())
            {
                using var read = new System.Drawing.Bitmap(png);
                double scale = Math.Min(1, 640.0 / read.Height);
                var art = new System.Drawing.Bitmap(read, (int)(read.Width * scale), (int)(read.Height * scale));
                await Framing.Look(art);
                var seen = Framing.Of(art);
                Console.WriteLine($"{Path.GetFileName(png)}: {seen.Faces.Length} faces, {seen.Words.Length} words, cuts {Framing.Choose(art.Size, seen, 3, 3).Cuts}");
                var service = Path.GetFileNameWithoutExtension(png).Split('-')[0];
                File.WriteAllBytes(Path.Combine(framingDir, "_" + Path.GetFileNameWithoutExtension(png) + "-key.svg"), Convert.FromBase64String(SeriesArt.Series(SeriesArt.Look.Border,
                    service == "netflix" ? "Unforgettable" : service == "disney" ? "Only Murders in the Building" : service == "youtube" ? "Medieval Marty" : "FBI", service, default, "S5 E17", .4, false, false, null, BlockArt.Single(art, service == "youtube")).Split(',')[1]));
                foreach (bool plays in new[] { false, true })
                {
                    var scene = new BlockArt.Scene(service == "youtube" ? "Medieval Marty" : service == "disney" ? "Only Murders in the Building" : "FBI", service == "youtube" ? "How to build a steering wheel in Raft" : "S5 E17  Imminent Threat \u2013 Part Two", service, ("#334455", "#111827"), .4, "43 min left", plays ? "Ends at 21:40" : "", plays, "");
                    for (int i = 0; i < 40 && SeriesArt.LogoPicture(service) == null; i++) await Task.Delay(100);
                    var name = Path.Combine(framingDir, "_" + Path.GetFileNameWithoutExtension(png) + (plays ? "-plays" : ""));
                    using (var b = BlockArt.Picture(scene, art, 3)) b.Save(name + "-large.png");
                    using (var b = BlockArt.Picture(scene, art, 3))
                    using (var words = Arg("--ids") is { } about && service == "youtube" && await VideoFacts.Load(about) is { } facts ? BlockArt.About(facts, scene.Episode, 3, System.Drawing.ColorTranslator.FromHtml(SeriesArt.ServiceColor(service))) : null)
                        for (int i = 0; i < 9; i++)
                            File.WriteAllBytes($"{name}-piece{i}.jpg", Convert.FromBase64String(BlockArt.Piece(b, null, 1, i % 3, i / 3, true, i > 5 ? words : null, (System.Drawing.ColorTranslator.FromHtml(SeriesArt.ServiceColor(service)), 3)).Split(',')[1]));
                    using (var b = BlockArt.Continue(scene, art, SeriesArt.Look.Border, 2)) b.Save(name + "-continue.png");
                    using (var b = BlockArt.Title(scene, SeriesArt.Look.Border, 3)) b.Save(name + "-title.png");
                }
            }
            return 0;
        }
        if (Arg("--info-look") is { } infoDir)
        {
            // Diagnostic: a picture (--art) with text on its keys, in each size and place, playing and paused; --ids: with what YouTube tells about that video.
            Directory.CreateDirectory(infoDir);
            using var art = new System.Drawing.Bitmap(Arg("--art")!);
            await Framing.Look(art);
            var facts = Arg("--ids") is { } id ? await VideoFacts.Load(id) : null;
            var scene = facts != null ? new BlockArt.Scene(Arg("--title") ?? "How to build a steering wheel in Raft without losing your mind", Arg("--name") ?? "Medieval Marty", "youtube", ("#333333", "#111111"), .4, "23 min left", "Ends at 23:45", true, "")
                : new BlockArt.Scene("Only Murders in the Building", "S5 E17  Imminent Threat \u2013 Part Two", "disney", ("#333333", "#111111"), .4, "23 min left", "Ends at 23:45", true, "");
            for (int i = 0; i < 40 && SeriesArt.LogoPicture(scene.Service) == null; i++) await Task.Delay(100);
            InfoLook.Draw(infoDir, art, scene, facts, args.Contains("--likes") && Arg("--ids") is { } voted ? await VideoFacts.LoadDislikes(voted) : "");
            Console.WriteLine(await new Plugin(0, "", "").ShareTest());
            return 0;
        }
        if (Arg("--series-look") is { } seriesDir)
        {
            // Diagnostic: every key for series and the opened dials, as SVG and PNG files.
            Directory.CreateDirectory(seriesDir);
            await SeriesArt.LookTest(seriesDir);
            return 0;
        }
        if (Arg("--seek-acts") is { } actsDir)
        {
            // Diagnostic: what the Seek dial shows after a press and while you hold it, as the pictures of its movement in one PNG file.
            var red = BoldArt.Hex("#FF0033"); var look = new System.Text.Json.Nodes.JsonObject { ["dialLook"] = "bold", ["rim"] = "on" };
            BoldModel Time(bool plays, Plugin.SeekPress? held = null) => new() { Color = red, Key = "seek", Icon = plays ? Glyph.Clock : Glyph.Paused, IconKey = plays ? "" : "paused", Label = plays ? "Ends at 18:31" : "Paused", Word = "\u221214:36", Fill = .43, Behind = held == null ? null : Plugin.HoldRing(held) };
            var acts = new (Plugin.SeekAct Act, bool After)[] { (new(red, Glyph.Paused, "Paused"), false), (new(red, Glyph.Playing, "Playing"), true), (new(red, Glyph.Bookmark, "Ddakji and prep", "Chapter 5 / 7", true), true), (new(red, Glyph.Bookmark, "Counting weights and biases", "Chapter 7 / 12", true), true),
                (new(red, Glyph.Bookmark, "No chapters", Stuck: true), true), (new(red, Glyph.Next, "Next video", Slide: true), true), (new(red, Glyph.Next, "Skip / next", Slide: true), true), (new(red, Glyph.Start, "From the start"), true) };
            using var sheet = new System.Drawing.Bitmap(8 * 210, (acts.Length + 1) * 105);
            using (var g = System.Drawing.Graphics.FromImage(sheet))
            {
                void Line(int row, IEnumerable<(BoldModel, int)> steps) { int at = 0; foreach (var b in BoldDial.Steps(look, steps)) using (b) g.DrawImage(b, at++ * 210, row * 105, 200, 100); }
                for (int i = 0; i < acts.Length; i++)
                {
                    BoldModel Now() => Plugin.BoldAct(acts[i].Act, .55);
                    Line(i, [(Time(true), 0), (Now(), 60), (Now(), 60), (Now(), 100), (Now(), 200), (Now(), 900), (Time(acts[i].After), 90), (Time(acts[i].After), 400)]);
                }
                var held = new Plugin.SeekPress();
                Line(acts.Length, [(Time(true, held), 0), (Time(true, held), 200), (Time(true, held), 100), (Time(true, held), 100), (Time(true, held), 100), (Time(true, held), 100)]);
            }
            Directory.CreateDirectory(actsDir); sheet.Save(Path.Combine(actsDir, "acts.png"));
            return 0;
        }
        if (Arg("--scores") is { } scoresDir)
        {
            // Diagnostic: the scores of films (--films "Dune=155|…", with the minutes) and series (--series "FBI|…"), and Series Title with them as a PNG file.
            Directory.CreateDirectory(scoresDir);
            foreach (var (film, ask) in (Arg("--films") ?? "").Split('|').Select(a => (true, a)).Concat((Arg("--series") ?? "").Split('|').Select(a => (false, a))).Where(a => a.Item2.Length > 0))
            {
                var name = ask.Split('=')[0];
                var found = await Scores.Load(name, film, film && ask.Contains('=') ? int.Parse(ask.Split('=')[1]) : 0);
                Console.WriteLine($"{ask}: {found}");
                var scene = new BlockArt.Scene(name, film ? "" : Arg("--title") ?? "S5 E17  Imminent Threat \u2013 Part Two", "netflix", ("#333333", "#111111"), .4, "", "Ends at 23:45", true, "");
                SeriesArt.LogoPicture(scene.Service); await Task.Delay(300);
                using var b = BlockArt.Title(scene, SeriesArt.Look.Border, 3, "14:37", null, found);
                b.Save(Path.Combine(scoresDir, string.Concat(name.Where(char.IsLetterOrDigit)) + ".png"));
            }
            return 0;
        }
        if (Arg("--video-facts") is { } factsDir)
        {
            // Diagnostic: what YouTube tells about these videos (--ids a|b), and the row for it as a PNG file.
            foreach (var id in (Arg("--ids") ?? "").Split('|'))
            {
                var f = await VideoFacts.Load(id);
                Console.WriteLine(f == null ? id + ": nothing" : $"{id}: {f.Followers} subs, {f.Views} views, {f.Likes} likes, live {f.Live}, {f.Out:yyyy-MM-dd} = {f.Age()}, picture {f.Channel?.Length}, chapters: {string.Join(" | ", f.Chapters?.Select(c => $"{c.At:0} {c.Title}") ?? [])}; after 0: {f.After(0)?.Title}, after the last: {f.After(f.Chapters?.LastOrDefault()?.At ?? 0)?.Title ?? "nothing"}");
                if (f == null) continue;
                foreach (int keys in new[] { 3, 4 }) using (var b = BlockArt.About(f, Arg("--name") ?? "Medieval Marty", keys, System.Drawing.ColorTranslator.FromHtml(SeriesArt.ServiceColor("youtube")))) b.Save(Path.Combine(factsDir, $"{id}-{keys}.png"));
            }
            return 0;
        }
        if (Arg("--pair-look") is { } pairDir)
        {
            // Diagnostic: the same series as you can watch them and as they come out, in each way to tell them apart (--series "FBI|NCIS").
            await SeriesArt.PairTest(pairDir, (Arg("--series") ?? "").Split('|'));
            return 0;
        }
        if (Arg("--page-test") is { } pageOut)
        {
            // Diagnostic: where series from a tracker open (--series "FBI|NCIS"), with Paramount+ through the United States.
            var pages = new List<string>();
            foreach (var x in (Arg("--series") ?? "").Split('|')) pages.Add($"{x}: {WatchHistory.PageOf(await EpisodeArt.OfficialSite(x), true)}");
            File.WriteAllLines(pageOut, pages);
            return 0;
        }
        if (Arg("--game-look") is { } bigDir)
        {
            // Diagnostic: Game Picture for every installed game, with what is known about it; no window is touched.
            Directory.CreateDirectory(bigDir);
            var library = new GameLibrary();
            library.Reload();
            await LauncherKeys.LookTest(bigDir, library, Arg("--only"), Arg("--settings") is { } look ? System.Text.Json.Nodes.JsonNode.Parse(look)!.AsObject() : null, !args.Contains("--no-fps"));
            return 0;
        }
        if (Arg("--game-art") is { } artDir)
        {
            // Diagnostic: every installed game in both styles, closed, and the first ones running too.
            var library = new GameLibrary();
            GameArt.WithoutHints = args.Contains("--no-hints");
            library.Reload();
            Directory.CreateDirectory(artDir);
            int n = 0;
            foreach (var game in library.Entries)
            {
                foreach (var style in new[] { "art", "color" })
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    GameArt.Made? made = null;
                    while ((made = GameArt.TryGet(game, library.SteamRoot, style, -1)) == null && clock.Elapsed.TotalSeconds < 1.5) await Task.Delay(10);
                    Console.WriteLine($"{n:00} {game.Id} {game.Name}: {style} {(made == null ? "none" : made.Color)} {clock.ElapsedMilliseconds} ms");
                    if (made != null) File.WriteAllBytes(Path.Combine(artDir, $"{style}{n:00}.png"), Convert.FromBase64String(GameArt.Key(made.Picture, made.Color, n < 4 && style == "art" ? "1h 12m" : "").Split(',')[1]));
                }
                n++;
            }
            return 0;
        }
        if (Arg("--where-test") is { } names)
        {
            // Diagnostic: the service of each series in your country, e.g. --where-test "Chicago Fire|The Pitt".
            foreach (var name in names.Split('|'))
            {
                await EpisodeArt.OfficialSite(name);
                WhereToWatch.Of(name);
                await WhereToWatch.Ready(name);
                Console.WriteLine($"{name}: {WhereToWatch.Of(name)?.Name ?? "-"} {(WhereToWatch.Of(name) is { } s ? WhereToWatch.Page(name, s.Id) : "")}");
            }
            return 0;
        }
        if (Arg("--series-test") is { } called)
        {
            // Diagnostic: the English name of a series and how long its picture takes, e.g. --series-test "Avatar: Zeven Havens".
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string? english = null;
            while ((english = EpisodeArt.EnglishName(called)) == null && clock.Elapsed.TotalSeconds < 10) await Task.Delay(20);
            var picture = BigArt.Scene(english ?? called);
            while (picture == null && clock.Elapsed.TotalSeconds < 20) { await Task.Delay(20); picture = BigArt.Scene(english ?? called); }
            Console.WriteLine($"{called} -> {english ?? "(not found)"}, picture {(picture != null ? "ready" : "missing")} after {clock.ElapsedMilliseconds} ms");
            return 0;
        }
        if (Arg("--logos-test") is { } logoDir) { await ServiceLogos.WriteAll(logoDir); return 0; }
        if (Arg("--muted-test") is { } mutedOut)
        {
            // Diagnostic: the muted race stream the dial would show for this browser, read from its windows.
            var found = Plugin.MutedRace(Arg("--app") ?? "chrome", null);
            var svc = found == null ? null : StreamingServices.Detect(Arg("--app") ?? "chrome", found);
            var shown = found != null && svc != null ? StreamingServices.Tidy(found, svc) : found;
            File.WriteAllText(mutedOut, found == null ? "none" : $"{found.Title}  =>  {shown?.Title} / {shown?.Artist}  ({svc?.Name})");
            return 0;
        }
        if (Arg("--tidy-test") is { } tidyOut)
        {
            // Diagnostic: how titles of a service come out on the dial ("--service f1tv", then one title per line on stdin-like args).
            var svc = StreamingServices.All.First(x => x.Id == (Arg("--service") ?? "f1tv"));
            var lines = (Arg("--titles") ?? "").Split('|').Select(t => t.Replace("~", " | "));
            File.WriteAllLines(tidyOut, lines.Select(t =>
            {
                var m = StreamingServices.Tidy(new MediaInfo(t, "", true, TimeSpan.Zero, TimeSpan.Zero, null, null, null, false, false, false), svc);
                return $"{t}  =>  {m.Title}  /  {m.Artist}  ({m.Country})";
            }));
            return 0;
        }
        if (Arg("--now-playing") is { } nowOut)
        {
            // Diagnostic: what the app reports now, the service, the tidied text and the match found in it.
            var app = Arg("--app") ?? "chrome";
            var lines = new List<string>();
            for (int i = 0, n = int.Parse(Arg("--count") ?? "10"); i < n; i++)
            {
                var m = await MediaControl.GetAsync(app);
                var svc = m == null ? null : StreamingServices.Detect(app, m);
                var tidy = m != null && svc != null ? StreamingServices.Tidy(StreamingServices.FromTab(app, m, svc), svc) : m;
                var match = m == null ? null : Matches.Parse(tidy?.Title, tidy?.Artist, m.Title) ?? Matches.Parse(BrowserTabs.ActivePages(app).Where(p => StreamingServices.ForUrl(p.Url) == svc).Select(p => p.Title).ToArray())
                    ?? Matches.NationalMatch(tidy?.Title, tidy?.Artist, m.Title) ?? Matches.LeagueMatch(tidy?.Title, tidy?.Artist, m.Title);
                var clock = match is { } mm ? Matches.Score(mm.Home, mm.Away) : null;
                if (match is { } named) match = Matches.ShortNames(named.Home, named.Away);
                lines.Add($"{DateTime.Now:HH:mm:ss} raw=[{m?.Title}] / [{m?.Artist}] playing={m?.Playing} pos={m?.Position} dur={m?.Duration} src={m?.Source} ext={ChromeExtension.InstalledFor(m?.Source)} svc={svc?.Name} tidy=[{tidy?.Title}] / [{tidy?.Artist}] match={match} clock={clock} windows=[{string.Join(" || ", WindowControl.WindowTitles(app))}]");
                await Task.Delay(1000);
            }
            File.WriteAllLines(nowOut, lines);
            return 0;
        }
        if (Arg("--score-check") is { } scoreOut)
        {
            // Diagnostic: the settings' "Check score" report, without Stream Deck (its own log: the plugin's stays).
            SettingsStore.LogFile = "scorecheck.log";
            SettingsStore.Load();
            File.WriteAllText(scoreOut, ScoreCheck.Text(await ScoreCheck.RunAsync(), ScoreCheck.Version()));
            return 0;
        }
        if (Arg("--espn-fallback-test") is { } espnOut)
        {
            // Diagnostic: a connection where ESPN's first address refuses (403) still gets its answer from the second.
            SettingsStore.LogFile = "scorecheck.log";
            SettingsStore.Load();
            using var http = new HttpClient(new RefuseFirstHost());
            var report = new List<string>();
            for (int i = 0; i < 2; i++)
            {
                using var r = await Espn.GetAsync(http, "/apis/site/v2/sports/soccer/all/scoreboard?limit=500");
                report.Add($"try {i + 1}: {(int)r.StatusCode} from {r.RequestMessage?.RequestUri?.Host}, preferred now {Espn.Host}");
            }
            File.WriteAllLines(espnOut, report);
            return 0;
        }
        if (Arg("--team-test") is { } teamOut)
        {
            // Diagnostic: which catalogue team each name (separated by '|') is taken for.
            await TeamCatalog.WaitReady();
            File.WriteAllLines(teamOut, (Arg("--names") ?? "").Split('|').Select(n =>
                $"{n} => {(TeamCatalog.Find(n) is { } t ? $"{t.Name} ({(t.Country ? "country" : "club")}) {t.Logo}" : "NONE")}"));
            return 0;
        }
        if (Arg("--guide-test") is { } guideOut)
        {
            // Diagnostic: the match that ran over into a TV guide's programme ("ESPN 2|21:55").
            await TeamCatalog.WaitReady();
            (string, string)? ranOver = null;
            for (int i = 0; i < 20 && (ranOver = Matches.RanOverInto(Arg("--guide") ?? "")) == null; i++) await Task.Delay(500);
            File.WriteAllText(guideOut, ranOver?.ToString() ?? "none");
            return 0;
        }
        if (Arg("--match-test") is { } matchDir)
        {
            // Diagnostic: which clubs titles name, and their match picture (cover, key, backdrop) as PNGs in a folder.
            Directory.CreateDirectory(matchDir);
            var report = new List<string>();
            int n = 0;
            foreach (var t in (Arg("--titles") ?? "").Split('|').Select(t => t.Replace("~", " | ")))
            {
                var match = Matches.Parse(t);
                EpisodeArt.Art? art = null;
                for (int i = 0; i < 40 && match is { } m && (art = Matches.TryGet(m.Home, m.Away)) == null; i++) await Task.Delay(500);
                string? clock = null;
                for (int i = 0; i < 10 && match is { } m2 && (clock = Matches.Score(m2.Home, m2.Away)) == null; i++) await Task.Delay(500);
                (string? Home, string? Away) colors = (null, null);
                for (int i = 0; i < 20 && match is { } m3 && (colors = Matches.MatchColors(m3.Home, m3.Away)).Home == null; i++) await Task.Delay(500);
                await Task.Delay(1500);
                if (match is { } m4) colors = Matches.MatchColors(m4.Home, m4.Away);
                var shown = match is { } m5 ? Matches.ShortNames(m5.Home, m5.Away) : default;
                report.Add($"{t}  =>  {match?.Home} {colors.Home} | {match?.Away} {colors.Away}  =>  {(art != null ? "badges" : "no picture")}  {clock}  shown: {shown.Home} v {shown.Away}");
                if (art == null) continue;
                n++;
                void Save(string? url, string name) { if (url != null) File.WriteAllBytes(Path.Combine(matchDir, $"{n}-{name}.png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])); }
                Save(art.Cover, "cover"); Save(art.Backdrop, "backdrop"); Save(MediaControl.KeyArtFor(art.Cover), "key");
            }
            File.WriteAllLines(Path.Combine(matchDir, "report.txt"), report);
            return 0;
        }
        ServiceLogos.Prepare(SettingsStore.Current.EpisodeArt);
        if (Arg("--dump") is { } file) { Dump(file); return 0; }
        if (Arg("--media-list") is { } mediaOut)
        {
            var manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var lines = manager.GetSessions().Select(s => $"{s.SourceAppUserModelId} | {s.GetPlaybackInfo().PlaybackStatus}").ToList();
            foreach (var browser in new[] { "chrome", "msedge", "brave", "firefox" })
                lines.Add($"{browser} windows: {string.Join(", ", MediaControl.WindowAppIds(browser))}");
            File.WriteAllLines(mediaOut, lines);
            return 0;
        }
        if (Arg("--system-test") is { } systemOut)
        {
            // Diagnostic: the output devices, the default one, its level, the microphone, and setting the
            // current default again (changes nothing, but proves switching works).
            var lines = SystemAudio.Outputs().Select(d => $"{d.Name} | {d.Adapter} | headphones={d.Headphones} | {d.Id}").ToList();
            var current = SystemAudio.DefaultId();
            lines.Add("default: " + current);
            lines.Add("level: " + SystemAudio.Level(null));
            lines.Add("microphone: " + SystemAudio.Microphone());
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 20; i++) { SystemAudio.Outputs(); SystemAudio.Device(null); }
            lines.Add($"devices asked 20 times: {timer.ElapsedMilliseconds} ms");
            lines.Add("set default again: " + (current != null && SystemAudio.SetDefault(current)));
            lines.Add("current app: " + await MediaControl.CurrentAppAsync(new[] { "spotify", "chrome", "msedge", "firefox" }));
            File.WriteAllLines(systemOut, lines);
            return 0;
        }
        if (Arg("--close-test") is { } closeName)
        {
            var found = WindowControl.FindApp(closeName);
            SettingsStore.Log($"close-test {closeName}: window={(found != null)} pids={(found == null ? "" : string.Join(',', found.Pids))}");
            if (found != null) WindowControl.CloseWindows(found.Pids);
            return 0;
        }
        if (Arg("--key-test") is { } keyOut)
        {
            // Diagnostic: the App Key while something plays (SVG), for a title and series with this much left.
            var left = TimeSpan.FromSeconds(double.Parse(Arg("--left") ?? "208", System.Globalization.CultureInfo.InvariantCulture));
            var total = TimeSpan.FromSeconds(2662);
            var m = new MediaInfo(Arg("--title") ?? "Intern in the Incinerator", Arg("--series") ?? "Bones", Arg("--paused") == null, total - left, total,
                null, null, null, true, true, true) { Live = Arg("--live") != null };
            var url = KeyMedia.Render(m, null, "", "#1F80E0", null, false);
            File.WriteAllBytes(keyOut, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            return 0;
        }
        if (Arg("--gamekey-test") is { } gameKeyOut)
        {
            // Diagnostic: the Game Key with a color ring (--ring "#RRGGBB"), the game running unless --closed 1.
            using var icon = new System.Drawing.Bitmap(Arg("--icon")!);
            var url = LauncherKeys.KeyImage(icon, Arg("--name") ?? "Fortnite", Arg("--closed") == null ? "1h 12m" : "", Arg("--closed") == null, Arg("--ring"), Arg("--closed") == null ? 1f : 0.4f, Arg("--logo-only") != null);
            File.WriteAllBytes(gameKeyOut, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            return 0;
        }
        if (Arg("--icon-test") is { } testOut)
        {
            var packs = ArtworkService.IconLibrary();
            var url = ArtworkService.FileImage(Arg("--icon")!)!;
            File.WriteAllBytes(testOut, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            File.WriteAllText(testOut + ".txt",
                $"payload={packs.ToJsonString().Length}\n" +
                string.Join("\n", packs.Select(p => $"{p!["name"]}: {p["icons"]!.AsArray().Count} | {p["dir"]} | {p["icons"]![0]!["n"]} | {p["icons"]![0]!["f"]}")));
            return 0;
        }

        var port = Arg("-port");
        var uuid = Arg("-pluginUUID");
        var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;

        try
        {
            await new Plugin(int.Parse(port), uuid, register).RunAsync();
        }
        catch (Exception e)
        {
            SettingsStore.Log("fatal: " + e);
            return 1;
        }
        return 0;
    }

    /// <summary>Diagnostic output: what the library and detector currently see.</summary>
    private static void Dump(string file)
    {
        var sb = new StringBuilder();
        var lib = new GameLibrary();
        lib.Reload();
        sb.AppendLine("LIBRARY");
        foreach (var e in lib.Entries.OrderBy(x => x.Name)) sb.AppendLine($"  {e.Name} | {e.Id} | {e.InstallDir}");

        sb.AppendLine("PROGRAMS");
        foreach (var e in lib.Entries.OrderBy(x => x.Name)) sb.AppendLine($"  {e.Name} -> {GameLibrary.GuessExe(e)}");

        var audio = new AudioSessions();
        audio.Refresh();
        sb.AppendLine("AUDIO");
        foreach (var s in audio.All) sb.AppendLine($"  {s.Process} pid={s.Pid} vol={AudioSessions.Volume(new[] { s })} path={s.Path}");

        var cur = new GameDetector(lib).FindCurrent(null);
        sb.AppendLine("CURRENT");
        if (cur == null) sb.AppendLine("  (none)");
        else
        {
            sb.AppendLine($"  {cur.Entry.Name} | exe={cur.ExePath} | pids={string.Join(',', cur.Pids)} | sessions={audio.ForGame(cur).Count()}");
            var art = new ArtworkService(lib).ForGame(cur);
            sb.AppendLine($"  accent={art.Accent} iconBytes={art.IconUrl.Length} bgBytes={art.BackgroundUrl.Length}");
        }
        File.WriteAllText(file, sb.ToString());
    }
}

/// <summary>For --espn-fallback-test: answers 403 for ESPN's first address, like a connection ESPN blocks there.</summary>
internal sealed class RefuseFirstHost : DelegatingHandler
{
    public RefuseFirstHost() : base(new HttpClientHandler()) { }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        request.RequestUri?.Host == "site.api.espn.com"
            ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { RequestMessage = request })
            : base.SendAsync(request, token);
}
