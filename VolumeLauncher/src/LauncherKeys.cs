using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// The launcher keys: Game Key and App Key. They used to be a separate Launcher plugin; they now run in this
/// plugin and share its game library, game detection and artwork, so a name or logo set anywhere shows everywhere.
/// </summary>
internal sealed partial class LauncherKeys
{
    public const string GameKey = "com.stan.gamevolume.gamekey";
    public const string AppKey = "com.stan.gamevolume.appkey";
    private const string Dim = "#777777";

    public static bool Handles(string? action) => action is GameKey or AppKey or PictureKey or SortKey;

    private sealed class Key
    {
        public required string Id { get; init; }
        public required string Action { get; init; }
        public string Device = "";
        public int Column = -1, Row = -1;
        public JsonObject Settings { get; set; } = new();
        public string? Hash;
        /// <summary>The art of its game was not ready the first time.</summary>
        public bool Waited;
        public bool HoldFired;
        public CancellationTokenSource? HoldTimer;
        public int Clicks;
        public CancellationTokenSource? ClickTimer;
    }

    private static readonly string ExesPath = Path.Combine(SettingsStore.Dir, "launcher.json");

    private readonly GameLibrary _library;
    private readonly GameDetector _detector;
    private readonly ArtworkService _art;
    private readonly Func<JsonObject, Task> _send;
    private readonly Func<Func<Task>, Task> _withGate;
    private readonly Func<string, Task> _logoChanged;
    private readonly Func<string, MediaInfo?> _media;
    private readonly Func<string, bool> _muted;
    private readonly Func<string, string, Task> _appAction;
    private readonly Dictionary<string, Key> _keys = new();
    private RunningGame? _game;
    private Dictionary<string, string> _gameExes = new();
    private bool _exesDirty;

    private static GlobalSettings G => SettingsStore.Current;

    public LauncherKeys(GameLibrary library, GameDetector detector, ArtworkService art,
        Func<JsonObject, Task> send, Func<Func<Task>, Task> withGate, Func<string, Task> logoChanged,
        Func<string, MediaInfo?> media, Func<string, bool> muted, Func<string, string, Task> appAction)
    {
        _library = library; _detector = detector; _art = art;
        _send = send; _withGate = withGate; _logoChanged = logoChanged;
        _media = media; _muted = muted; _appAction = appAction;
        try { if (File.Exists(ExesPath)) _gameExes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ExesPath)) ?? new(); }
        catch (Exception e) { SettingsStore.Log("launcher exes: " + e.Message); }
    }

    private void SaveExes()
    {
        if (!_exesDirty) return;
        _exesDirty = false;
        try { File.WriteAllText(ExesPath, JsonSerializer.Serialize(_gameExes)); }
        catch (Exception e) { SettingsStore.Log("launcher exes save: " + e.Message); }
    }

    // ---------- called by the plugin ----------

    /// <summary>Every tick, with the game the plugin detected.</summary>
    public async Task Tick(RunningGame? game, bool gameChanged)
    {
        _game = game;
        if (_game != null) Remember(_game);
        // The game key's panel follows the game that is running, so its logo can be set right away.
        if (gameChanged) foreach (var k in _keys.Values.Where(k => k.Action == GameKey && !IsFixed(k)).ToList()) await SendPi(k);
        foreach (var k in _keys.Values.ToList()) await Render(k);
        SaveExes();
    }

    /// <summary>Apps whose App Key shows what they play, so the plugin keeps track of their media.</summary>
    public IEnumerable<string> MediaApps() =>
        _keys.Values.Where(k => k.Action == AppKey && Bool(k, "showMedia", true)).Select(k => Str(k, "app", "")).Where(a => a.Length > 0);

    /// <summary>What an app plays (or its mute) changed: draw its App Keys again.</summary>
    public async Task MediaChanged(string app)
    {
        foreach (var k in _keys.Values.Where(k => k.Action == AppKey && Str(k, "app", "").Equals(app, StringComparison.OrdinalIgnoreCase)).ToList())
            await RenderApp(k);
    }

    /// <summary>Names or logos changed: draw every key again.</summary>
    public async Task Redraw()
    {
        foreach (var k in _keys.Values) k.Hash = null;
        foreach (var k in _keys.Values.ToList()) await Render(k);
    }

    public async Task Handle(string ev, string id, string action, JsonObject? payload, JsonObject? message = null)
    {
        if (ev == "willAppear")
        {
            var added = new Key { Id = id, Action = action, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            if (message != null) (added.Device, added.Column, added.Row) = Block.Where(message);
            _keys[id] = added;
            if (action == PictureKey && added.Settings.Count == 0 && BlockOf(added).FirstOrDefault(o => o.Settings.Count > 0) is { } example) await ShareWithBlock(example);
            // The keys around it tell where in the picture each one is.
            if (action == PictureKey)
            {
                PictureSoon();
                if (_keys.Values.Any(IsFixed)) SortSoon(); // one of them can be the game of the picture
            }
            // Which game takes the place of the one in the picture depends on all the others.
            else if (IsSorted(added) && Order != "own" || IsFixed(added) && _keys.Values.Any(o => o.Action == PictureKey && o.Device == added.Device)) SortSoon();
            else await Render(added);
            return;
        }
        if (ev == "willDisappear") { if (_keys.Remove(id, out var gone) && gone.Action == PictureKey) PictureSoon(); return; }
        if (!_keys.TryGetValue(id, out var k)) return;

        switch (ev)
        {
            case "didReceiveSettings":
                k.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (k.Action == PictureKey) await ShareWithBlock(k);
                if (k.Action == PictureKey) foreach (var o in BlockOf(k)) await Render(o);
                else await Render(k);
                break;
            case "keyDown": KeyDown(k); break;
            case "keyUp": KeyUp(k); break;
            case "propertyInspectorDidAppear" or "sendToPlugin" when k.Action == PictureKey: await TellPlace(k); break;
            case "propertyInspectorDidAppear" or "sendToPlugin" when k.Action == SortKey: break;
            case "propertyInspectorDidAppear": await SendPi(k); break;
            case "sendToPlugin": await OnPi(k, payload ?? new()); break;
        }
    }

    private static string Str(Key k, string key, string fallback) =>
        k.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;

    private static bool Bool(Key k, string key, bool fallback) =>
        k.Settings[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    // ---------- press and hold ----------

    private void KeyDown(Key k)
    {
        k.HoldFired = false;
        k.HoldTimer?.Cancel();
        k.HoldTimer = null;
        if (k.Action == SortKey || k.Action == AppKey && Str(k, "holdAction", "close") == "none") return;
        var cts = k.HoldTimer = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(1000, cts.Token); } catch (OperationCanceledException) { return; }
            await _withGate(async () =>
            {
                if (cts.IsCancellationRequested || !_keys.ContainsKey(k.Id)) return;
                k.HoldTimer = null;
                k.HoldFired = true;
                k.ClickTimer?.Cancel();
                k.Clicks = 0;
                if (k.Action == PictureKey) { Gesture(k, "hold"); return; }
                if (k.Action == AppKey && Str(k, "holdAction", "close") != "close") { await RunApp(k, Str(k, "holdAction", "close")); return; }
                Close(k);
            });
        });
    }

    private void KeyUp(Key k)
    {
        k.HoldTimer?.Cancel();
        k.HoldTimer = null;
        if (k.HoldFired) return;
        if (k.Action == SortKey) _ = _withGate(NextOrder);
        else if (k.Action == PictureKey) Gesture(k, "click");
        else if (k.Action == AppKey) ClickApp(k);
        else if (IsFixed(k)) PressFixed(k);
        else if (_game != null) ToggleGame(_game, WindowPlacement.From(k.Settings));
    }

    /// <summary>A Game Key set to one game; without a game it follows the game that is open.</summary>
    private static bool IsFixed(Key k) => k.Action == GameKey && Str(k, "gameId", "").Length > 0;

    private static void ToggleGame(RunningGame g, WindowPlacement.Spot spot)
    {
        if (WindowControl.IsForeground(g)) WindowControl.Minimize(g.Window);
        else { WindowControl.Activate(g.Window); WindowPlacement.AfterShow(g.Window, spot, game: true); }
    }

    private static void Start(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = File.Exists(target) ? Path.GetDirectoryName(target) ?? "" : "" }); }
        catch (Exception e) { SettingsStore.Log("start: " + e.Message); }
    }

    private string? LaunchTarget(GameEntry e)
    {
        if (e.Id.StartsWith("steam:")) return "steam://rungameid/" + e.Id[6..];
        if (e.Id.StartsWith("epic:")) return _library.EpicLaunchTarget(e.Id);
        if (e.Id == GameLibrary.Minecraft.Id) return GameLibrary.Minecraft.IconExe;
        if (e.Id == GameLibrary.MinecraftJava.Id) return GameLibrary.MinecraftJava.IconExe;
        return KnownExe(e);
    }

    private void PressFixed(Key k)
    {
        k = Source(k);
        if (int.TryParse(k.Settings["openPage"]?.ToString(), out var page) && page > 0) { OpenPage(k, page); return; }
        // A game that starts can bring you to another page, such as back from a page with more games.
        if (ShownEntry(k) is { } entry && Play(entry, WindowPlacement.From(k.Settings)) && int.TryParse(k.Settings["afterPage"]?.ToString(), out var after) && after > 0) OpenPage(k, after);
    }

    /// <summary>Starts a game, or shows or minimizes it when it is open. True when it starts now.</summary>
    private bool Play(GameEntry entry, WindowPlacement.Spot spot)
    {
        if (Running(entry) is { } running) ToggleGame(running, spot);
        else if (LaunchTarget(entry) is { } target)
        {
            Start(target);
            // A game can take a while (launcher, updates).
            var id = entry.Id;
            WindowPlacement.AfterLaunch(() => _detector.FindById(id)?.Window ?? IntPtr.Zero, spot, seconds: 180, game: true, everyMs: 1000);
            return true;
        }
        return false;
    }

    private static string? AppExe(Key k, AppWindow? window)
    {
        var app = Str(k, "app", "");
        return window?.ExePath ?? G.AppExes.GetValueOrDefault(app) ?? (Str(k, "appExe", "") is { Length: > 0 } saved ? saved : null);
    }

    /// <summary>Click and double-click on an App Key, each with its own action (like the App Volume dial).</summary>
    private void ClickApp(Key k)
    {
        var single = Str(k, "singleAction", "window");
        var dbl = Str(k, "doubleAction", "playpause");
        k.ClickTimer?.Cancel();
        k.ClickTimer = null;
        if (dbl == "none") { _ = _withGate(() => RunApp(k, single)); return; }
        if (++k.Clicks >= 2) { k.Clicks = 0; _ = _withGate(() => RunApp(k, dbl)); return; }
        var cts = k.ClickTimer = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(300, cts.Token); } catch (OperationCanceledException) { return; }
            await _withGate(async () =>
            {
                if (cts.IsCancellationRequested || !_keys.ContainsKey(k.Id)) return;
                k.ClickTimer = null;
                k.Clicks = 0;
                await RunApp(k, single);
            });
        });
    }

    private async Task RunApp(Key k, string action)
    {
        var app = Str(k, "app", "");
        if (action == "deafen") return;
        if (action == "micmute")
        {
            var muted = Microphone.ToggleMute();
            if (muted == null) await _send(new JsonObject { ["event"] = "showAlert", ["context"] = k.Id });
            return;
        }
        if (app.Length == 0 || action == "none") return;
        // A closed app opens first, whatever the gesture would do.
        var procs = Native.AppProcesses(app);
        bool running = procs.Length > 0;
        foreach (var p in procs) p.Dispose();
        if (!running && action != "close") { PressApp(k); return; }
        switch (action)
        {
            case "window": PressApp(k); break;
            case "close":
                Close(k);
                break;
            default: await _appAction(app, action); break; // playpause, next, previous, mute, fullscreen
        }
    }

    private static void PressApp(Key k)
    {
        var app = Str(k, "app", "");
        if (app.Length == 0) return;
        var spot = WindowPlacement.From(k.Settings);
        if (WindowControl.FindApp(app) is { } window)
        {
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint front);
            bool showing = !window.Pids.Contains((int)front);
            WindowControl.ToggleApp(window);
            if (showing) WindowPlacement.AfterShow(window.Window, spot);
            return;
        }
        // Not running, or only in the tray (Discord): starting the exe again shows its window.
        if (AppExe(k, null) is { } exe && File.Exists(exe))
        {
            Start(exe);
            WindowPlacement.AfterLaunch(() => WindowControl.FindApp(app)?.Window ?? IntPtr.Zero, spot);
        }
    }

    private void Close(Key k)
    {
        if (IsFixed(k))
        {
            if (FixedEntry(k) is { } entry && Running(entry) is { } running) WindowControl.CloseWindows(running.Pids);
            return;
        }
        if (k.Action == GameKey)
        {
            if (_game != null) WindowControl.CloseWindows(_game.Pids);
            return;
        }
        var app = Str(k, "app", "");
        if (app.Length == 0) return;
        if (WindowControl.FindApp(app) is { } window) WindowControl.CloseWindows(window.Pids);

        // Apps such as Discord keep running in the tray once their window is gone.
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000);
            if (WindowControl.FindApp(app) != null) return; // a window remains, for example a save prompt
            foreach (var p in Native.AppProcesses(app))
                try { p.Kill(); } catch (Exception e) { SettingsStore.Log("close: " + e.Message); } finally { p.Dispose(); }
        });
    }

    // ---------- games ----------

    /// <summary>The game this key shows now.</summary>
    private GameEntry? FixedEntry(Key k) => ShownEntry(Source(k));

    /// <summary>The game chosen for this key.</summary>
    private GameEntry? OwnEntry(Key k)
    {
        var id = Str(k, "gameId", "");
        return id.Length == 0 ? null : _library.Entries.FirstOrDefault(e => e.Id == id);
    }

    /// <summary>
    /// The game chosen for this key, unless a Game Picture beside it shows that one already: then the game you played last of those that
    /// are not on this page.
    /// </summary>
    private GameEntry? ShownEntry(Key k)
    {
        var own = OwnEntry(k);
        if (own == null || k.Row < 0 || !Bool(k, "standIn", true) || !_keys.Values.Any(o => o.Action == PictureKey && o.Device == k.Device && o.Row >= 0)) return own;
        if (Subject() is not { } big || !GameFacts.Same(big.Id, own.Id)) return own;
        var here = _keys.Values.Where(o => IsFixed(o) && o.Device == k.Device).Select(o => Str(o, "gameId", "")).Append(big.Id).ToList();
        return _library.Entries.Where(e => !G.HiddenGames.Contains(e.Id) && !here.Any(id => GameFacts.Same(id, e.Id)))
            .Select(e => (Entry: e, GameFacts.Of(e, _library.SteamRoot).Last)).Where(x => x.Last != null).MaxBy(x => x.Last).Entry ?? own;
    }

    private RunningGame? Running(GameEntry e) => _game != null && GameFacts.Same(_game.Entry.Id, e.Id) ? _game : _detector.FindById(e.Id);

    private void Remember(RunningGame g)
    {
        if (g.ExePath == null || _gameExes.GetValueOrDefault(g.Entry.Id) == g.ExePath) return;
        _gameExes[g.Entry.Id] = g.ExePath;
        _exesDirty = true;
    }

    private string? KnownExe(GameEntry e)
    {
        // A path remembered by an older version can be an anti-cheat helper, whose icon is not the game's.
        if (_gameExes.TryGetValue(e.Id, out var known) && !GameLibrary.IsHelper(known)) return known;
        var guess = GameLibrary.GuessExe(e);
        if (guess != null)
        {
            _gameExes[e.Id] = guess;
            _exesDirty = true;
        }
        return guess;
    }

    private static string DisplayName(GameEntry e)
    {
        var custom = G.Overrides.GetValueOrDefault(e.Id)?.Name;
        return string.IsNullOrWhiteSpace(custom) ? e.Name : custom;
    }

    private static string Playtime(RunningGame g)
    {
        var t = DateTime.Now - g.Started;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{(int)t.TotalMinutes}m";
    }

    // ---------- rendering ----------

    private Task Render(Key k) => k.Action == PictureKey ? RenderPicture(k) : k.Action == SortKey ? RenderSort(k) : k.Action == AppKey ? RenderApp(k) : IsFixed(k) ? RenderFixed(k) : RenderCurrent(k);

    private async Task SetImage(Key k, string hash, Bitmap icon, string name, string time, bool active, string? ring = null, GameEntry? game = null)
    {
        var own = Source(k); // whose settings count
        var style = k.Action == GameKey ? Str(own, "keyStyle", "name") : "name";
        if (GameArt.Is(style) && game != null)
        {
            var made = GameArt.TryGet(game, _library.SteamRoot, style, int.TryParse(Str(own, "artAt", ""), out var at) ? Math.Clamp(at, 0, 100) : -1);
            // Nothing yet: what the key shows stays for a moment, so there is no other picture in between.
            if (made == null && k.Hash == null && !k.Waited) { k.Waited = true; return; }
            var color = Str(own, "ring", "game") == "game" ? made?.Color ?? ring : ring;
            var look = $"{game.Id}|{style}|{Str(own, "artAt", "")}|{made != null}|{(made == null ? hash : "")}|{time}|{active}|{color}";
            if (look == k.Hash) return;
            k.Hash = look;
            using var place = Block.Use(Block.Of(k.Id)); // the version without rims
            using var drawn = made == null ? GameArt.OnColor(icon, ring ?? "#5b6472") : null;
            await _send(new JsonObject
            {
                ["event"] = "setImage", ["context"] = k.Id, ["payload"] = new JsonObject { ["image"] = GameArt.Key(drawn ?? made!.Picture, color, time), ["target"] = 0 },
            });
            return;
        }
        bool logoOnly = style == "logo";
        if (logoOnly) name = "";
        hash += "|" + ring + "|" + logoOnly;
        if (hash == k.Hash) return;
        k.Hash = hash;
        await _send(new JsonObject
        {
            ["event"] = "setImage", ["context"] = k.Id,
            ["payload"] = new JsonObject { ["image"] = KeyImage(icon, name, time, active, ring, active ? 1f : 0.4f, logoOnly), ["target"] = 0 },
        });
    }

    /// <summary>Game Key → Color ring: the game's own color ("game", the default), white, off, or a color of your own.</summary>
    private static string? KeyRing(Key k, string gameColor) => Str(k, "ring", "game") switch
    {
        "off" => null,
        "white" => "#FFFFFF",
        { Length: 7 } own when own[0] == '#' => own,
        _ => gameColor,
    };

    private Task RenderCurrent(Key k)
    {
        var name = _game == null ? "No game" : Bool(k, "showNamePlaying", true) ? DisplayName(_game.Entry) : "";
        var time = _game != null && Bool(k, "showPlaytime", true) ? Playtime(_game) : "";
        var art = _game != null ? _art.ForGame(_game) : _art.NoGame;
        return SetImage(k, $"{art.Id}|{name}|{time}", art.KeyIcon, name, time, _game != null, KeyRing(k, art.Accent), _game?.Entry);
    }

    private Task RenderFixed(Key k)
    {
        if (_sortSoon) return Task.CompletedTask; // it comes when all keys of the page are there
        var source = Source(k);
        var entry = ShownEntry(source);
        RunningGame? running = entry != null ? Running(entry) : null;
        if (running != null) Remember(running);

        var art = _art.NoGame;
        if (entry != null)
            art = _art.ForGame(running ?? new RunningGame
            {
                Entry = entry, Window = IntPtr.Zero, ExePath = KnownExe(entry), Pids = new(), Started = DateTime.Now,
            });

        bool showName = Bool(source, running != null ? "showNamePlaying" : "showName", true);
        var name = entry == null ? "Choose a game" : showName ? DisplayName(entry) : "";
        var time = running != null && Bool(source, "showPlaytime", true) ? Playtime(running) : "";
        return SetImage(k, $"{art.Id}|{name}|{time}|{running != null}", art.KeyIcon, name, time, running != null, KeyRing(source, art.Accent), entry);
    }

    private async Task RenderApp(Key k)
    {
        var app = Str(k, "app", "");
        if (app.Length > 0 && Bool(k, "showMedia", true) && _media(app) is { } m)
        {
            await RenderPlaying(k, app, m);
            return;
        }
        var window = app.Length > 0 ? WindowControl.FindApp(app) : null;
        if (window?.ExePath != null && window.ExePath != Str(k, "appExe", ""))
        {
            k.Settings["appExe"] = window.ExePath;
            await _send(new JsonObject { ["event"] = "setSettings", ["context"] = k.Id, ["payload"] = k.Settings.DeepClone() });
        }
        var exe = AppExe(k, window);
        var art = (app.Length > 0 && exe != null ? _art.ForExe("app:" + app.ToLowerInvariant(), exe) : null) ?? _art.NoGame;
        var name = app.Length == 0 ? "Choose an app" : Bool(k, "showName", true) ? AppName(app, exe) : "";
        await SetImage(k, $"{art.Id}|{name}|{window != null}", art.KeyIcon, name, "", window != null);
    }

    private static string AppName(string process, string? exe)
    {
        try
        {
            if (exe != null)
            {
                var d = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription;
                if (!string.IsNullOrWhiteSpace(d) && d.Length <= 18)
                {
                    d = d.Trim();
                    return d.StartsWith("Google ", StringComparison.OrdinalIgnoreCase) ? d[7..] : d;
                }
            }
        }
        catch { }
        return process.Length > 0 ? char.ToUpperInvariant(process[0]) + process[1..] : process;
    }

    /// <summary>The App Key while its app plays something: picture, title, series, timeline and service logo.</summary>
    private async Task RenderPlaying(Key k, string app, MediaInfo m)
    {
        var exe = AppExe(k, null);
        var art = (exe != null ? _art.ForExe("app:" + app.ToLowerInvariant(), exe) : null) ?? _art.NoGame;
        string? color = null, badge = null;
        if (m.Service is { } s)
        {
            // F2 and F3 on F1 TV: their own colour and logo.
            var series = StreamingServices.Series(s, m);
            color = StreamingServices.SeriesColor(s, m) ?? s.Color;
            // The service's real logo, like on the dial; the plugin's own drawing until it is ready.
            var online = SettingsStore.Current.EpisodeArt;
            badge = series != null ? ServiceLogos.TryGet(series, online) ?? $"images/media/badge-{series}.svg"
                : ServiceLogos.TryGet(s.Id, online) ?? s.Badge;
        }
        else if (app.Equals("spotify", StringComparison.OrdinalIgnoreCase))
        {
            color = "#1ED760";
            badge = ServiceLogos.TryGet("spotify", SettingsStore.Current.EpisodeArt) ?? "images/media/badge-spotify.svg";
        }
        if (!Bool(k, "accentTimeline", true)) color = null;
        if (!Bool(k, "accentLogo", true)) badge = null;
        bool muted = _muted(app);
        // The timeline moves in tenths of a percent, so the key is redrawn at most about once a second.
        // Redrawn when the timeline or the time left (in whole seconds) changes.
        int part = m.HasTimeline ? (int)(1000 * m.Position.TotalSeconds / m.Duration.TotalSeconds) : -1;
        var left = KeyMedia.TimeLeft(m);
        var hash = $"media|{m.Title}|{m.Artist}|{m.Playing}|{part}|{left}|{m.Cover?.Length}|{color}|{badge?.GetHashCode()}|{muted}|{KeyMedia.EpisodeCode(m)}";
        if (hash == k.Hash) return;
        k.Hash = hash;
        var image = KeyMedia.Render(m, MediaControl.KeyArtFor(m.Cover), art.IconUrl, color, badge, muted);
        await _send(new JsonObject { ["event"] = "setImage", ["context"] = k.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    private const int NameLeft = 4, NameWidth = 136;
    private const float LargestName = 19f, SmallestName = 15f;

    /// <summary>Key layout: optional name on top, optional large playtime at the bottom, and the logo fills whatever is left;
    /// optionally a color ring on the edge (at <paramref name="ringOpacity"/>, 40% while the game is closed).
    /// <paramref name="logoOnly"/>: the logo fills the whole key, no name; the playtime (if any) over a dark fade at the bottom.</summary>
    public static string KeyImage(Bitmap icon, string name, string subtitle, bool active, string? ring = null, float ringOpacity = 1f, bool logoOnly = false)
    {
        using var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            g.Clear(Color.Black);
            using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            using var subFont = new Font("Segoe UI Semibold", 31f, GraphicsUnit.Pixel);
            using var main = new SolidBrush(active ? Color.White : ColorTranslator.FromHtml(Dim));

            bool timed = subtitle.Length > 0;
            if (logoOnly)
            {
                using (var shape = PanelArt.Rounded(new RectangleF(0, 0, 144, 144), 18))
                {
                    var state = g.Save();
                    g.SetClip(shape);
                    using var attrs = new ImageAttributes();
                    attrs.SetColorMatrix(new ColorMatrix { Matrix33 = active ? 1f : 0.55f });
                    g.DrawImage(icon, new Rectangle(0, 0, 144, 144), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
                    if (timed)
                        using (var fade = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(0, 80, 144, 64), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(220, 0, 0, 0), 90f))
                            g.FillRectangle(fade, 0, 80.5f, 144, 64);
                    g.Restore(state);
                }
                if (timed) g.DrawString(subtitle, subFont, Brushes.White, new RectangleF(2, 100, 140, 40), fmt);
            }
            else
            {
                int top = 6;
                if (name.Length > 0) top = DrawName(g, name, main, fmt) + 3;
                int bottom = timed ? 98 : 138;
                int size = Math.Min(bottom - top, 128);
                g.DrawImage(icon, (144 - size) / 2, top + (bottom - top - size) / 2, size, size);
                if (timed) g.DrawString(subtitle, subFont, Brushes.White, new RectangleF(2, 100, 140, 40), fmt);
            }
            if (ring != null)
            {
                // One line, no glow, on the edge of the key; drawn over the logo, so nothing shows outside it.
                using var pen = new Pen(Color.FromArgb((int)(255 * ringOpacity), ColorTranslator.FromHtml(ring)), 4f) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
                using var path = PanelArt.Rounded(new RectangleF(2, 2, 140, 140), 18);
                g.DrawPath(pen, path);
            }
        }
        return ArtworkService.DataUrl(bmp);
    }

    /// <summary>Shrinks a long name to fit, then wraps it onto two lines. Returns the bottom of the text.</summary>
    private static int DrawName(Graphics g, string name, Brush brush, StringFormat singleLine)
    {
        for (float size = LargestName; size >= SmallestName; size--)
        {
            using var font = new Font("Segoe UI Semibold", size, GraphicsUnit.Pixel);
            if (g.MeasureString(name, font, int.MaxValue, singleLine).Width > NameWidth) continue;
            g.DrawString(name, font, brush, new RectangleF(NameLeft, 3, NameWidth, 26), singleLine);
            return 29;
        }
        using var small = new Font("Segoe UI Semibold", SmallestName, GraphicsUnit.Pixel);
        using var wrapped = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord };
        g.DrawString(name, small, brush, new RectangleF(NameLeft, 2, NameWidth, 38), wrapped);
        return 40;
    }

    // ---------- settings panel ----------

    private async Task OnPi(Key k, JsonObject p)
    {
        if (p["iconLib"] != null)
        {
            await _send(new JsonObject
            {
                ["event"] = "sendToPropertyInspector", ["context"] = k.Id, ["action"] = k.Action,
                ["payload"] = new JsonObject { ["iconLibrary"] = ArtworkService.IconLibrary() },
            });
            return;
        }
        bool changed = false;
        // Reset to defaults: clear the keys of that part; the game or app and the logo (shared by every key) stay.
        if (p["reset"]?.GetValue<string>() is { } part)
        {
            string[] controls = { "singleAction", "doubleAction", "holdAction" };
            string[] look = { "showPlaytime", "showName", "showNamePlaying", "showMedia", "accentTimeline", "accentLogo", "ring", "keyStyle", "artAt" };
            var window = WindowPlacement.Keys;
            foreach (var key in part == "controls" ? controls : part == "look" ? look : part == "window" ? window : part == "all" ? controls.Concat(look).Concat(window) : [])
                changed |= k.Settings.Remove(key);
        }
        foreach (var field in new[] { "app", "gameId", "sorted", "openPage", "afterPage", "ring", "keyStyle", "artAt", "showPlaytime", "showName", "showNamePlaying", "showMedia", "accentTimeline", "accentLogo", "singleAction", "doubleAction", "holdAction" })
            if (p[field] is { } value) { k.Settings[field] = value.DeepClone(); changed = true; }
        changed |= WindowPlacement.Take(p, k.Settings);
        if (changed)
            await _send(new JsonObject { ["event"] = "setSettings", ["context"] = k.Id, ["payload"] = k.Settings.DeepClone() });

        // The logo is stored per game in the shared game library, so every key and dial shows it too.
        if (p["customImage"] is JsonValue image && LogoTarget(k) is { } gameId)
        {
            if (!G.Overrides.TryGetValue(gameId, out var o)) G.Overrides[gameId] = o = new GameOverride();
            var path = image.GetValue<string>();
            o.Image = path.Length > 0 ? SettingsStore.KeepLogo(gameId, path) : null;
            SettingsStore.TouchOverride(gameId);
            SettingsStore.SaveIfDirty();
            await _logoChanged(gameId);
        }
        k.Hash = null;
        await Render(k);
        await SendPi(k);
    }

    /// <summary>The game whose logo this key's panel edits: the chosen game, or for a following key the one running now.</summary>
    private string? LogoTarget(Key k) =>
        k.Action == AppKey ? null : IsFixed(k) ? Str(k, "gameId", "") : _game?.Entry.Id;

    private async Task SendPi(Key k)
    {
        var names = new SortedSet<string>(G.AppExes.Keys, StringComparer.OrdinalIgnoreCase);
        names.UnionWith(WindowControl.ProcessesWithWindows());
        var apps = new JsonArray();
        foreach (var a in names) apps.Add(a);

        var games = new JsonArray();
        foreach (var e in _library.Entries.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            games.Add(new JsonObject { ["id"] = e.Id, ["name"] = DisplayName(e), ["original"] = e.Name });

        var target = LogoTarget(k);
        await _send(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = k.Id,
            ["payload"] = new JsonObject
            {
                ["window"] = WindowPlacement.Panel(k.Settings),
                ["app"] = Str(k, "app", ""), ["gameId"] = Str(k, "gameId", ""),
                ["logoFor"] = target != null && _library.Entries.FirstOrDefault(e => e.Id == target) is { } t ? DisplayName(t) : "",
                ["customImage"] = target != null ? G.Overrides.GetValueOrDefault(target)?.Image ?? "" : "",
                ["showPlaytime"] = Bool(k, "showPlaytime", true),
                ["ring"] = Str(k, "ring", "game"), ["sorted"] = Bool(k, "sorted", false), ["openPage"] = k.Settings["openPage"]?.ToString() ?? "", ["afterPage"] = k.Settings["afterPage"]?.ToString() ?? "",
                ["keyStyle"] = Str(k, "keyStyle", "name"), ["artAt"] = Str(k, "artAt", ""),
                ["showName"] = Bool(k, "showName", true),
                ["showNamePlaying"] = Bool(k, "showNamePlaying", true),
                ["showMedia"] = Bool(k, "showMedia", true),
                ["accentTimeline"] = Bool(k, "accentTimeline", true),
                ["accentLogo"] = Bool(k, "accentLogo", true),
                ["singleAction"] = Str(k, "singleAction", "window"),
                ["doubleAction"] = Str(k, "doubleAction", "playpause"),
                ["holdAction"] = Str(k, "holdAction", "close"),
                ["apps"] = apps, ["games"] = games,
            },
        });
    }
}
