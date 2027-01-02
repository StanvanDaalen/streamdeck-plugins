using System.Drawing;
using System.Drawing.Imaging;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameVolume;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Action { get; init; }
    public JsonObject Settings { get; set; } = new();
    public string? Layout, ArtId, LastJson, KeyHash;
    public bool RotatedWhilePressed, Encoder, HoldFired;
    /// <summary>The window this App Volume dial minimized last, so the next press brings back that same one.</summary>
    public IntPtr MinimizedWindow;
    public CancellationTokenSource? HoldTimer, ClickTimer, TapTimer;
    public string? Overlay;
    public DateTime OverlayUntil, VolumeUntil, SeekUntil, MicUntil;
    public readonly Dictionary<string, string> MediaSent = new();
    public int Clicks;
    /// <summary>Game Volume with My games: which game of the list the dial offers while none of them runs.</summary>
    public int GamePick;
    /// <summary>Game Volume's list of games (GameShelf.cs): shown now, the game being started and until when, and where the chosen row is.</summary>
    public bool ShelfShown;
    public string? ShelfStarting;
    public DateTime ShelfStartUntil;
    public float ShelfBandTop, ShelfBandBottom;
    /// <summary>Which dial this is (0 = left), for the Look previews on that part of the touch strip background.</summary>
    public int Column;
    /// <summary>Only for a Look preview: the situation it shows (what plays, or that the app is closed).</summary>
    public LookSituation? Preview;
    public TimeSpan SeekTarget;
    public bool SeekSending, SeekPending;
    /// <summary>System Volume, Tiles: how far the tiles have slid up (0 at rest, 1 while turning), where to, until when, and which slide is the latest.</summary>
    public float Up, UpTarget;
    public DateTime UpUntil = DateTime.MinValue;
    public int UpSeq;
    /// <summary>Color ring: what was last sent for the "ring" item, and for which layout.</summary>
    public string? RingSent, RingLayout;
    /// <summary>A Continue Watching dial that shows what plays (PluginWatch.cs); its settings are not these.</summary>
    public bool Guest;
    /// <summary>The app row of App Volume (PluginApps.cs): the tile it stands on and until when.</summary>
    public string? Tile;
    public DateTime TileUntil;
    public readonly RowMotion Motion = new();
    /// <summary>Your apps, or your series, although something plays or is paused: until when, and what that was.</summary>
    public DateTime BrowseUntil;
    public string? BrowsePlayed;
    public bool BrowseStopped;
    /// <summary>Your series are on this dial now: WatchKeys draws it and takes its turns and presses.</summary>
    public bool Series;
}

internal sealed partial class Plugin
{
    private const string GameAction = "com.stan.gamevolume.game";
    private const string AppAction = "com.stan.gamevolume.app";
    private const string Standard = "#FFFFFF", Dim = "#777777", MutedBar = "#555555";

    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();

    private readonly GameLibrary _library = new();
    private readonly GameDetector _detector;
    private readonly ArtworkService _art;
    private readonly AudioSessions _audio = new();
    private readonly LauncherKeys _launcher;
    private readonly WatchKeys _watch;

    private RunningGame? _game;
    private int _missedScans;
    private readonly HashSet<string> _appliedSessions = new();
    private readonly HashSet<string> _appSessionsSeen = new();
    private bool _appSessionsSeeded;
    private DateTime _libraryLoaded = DateTime.MinValue;
    private readonly Dictionary<string, string> _knownAppExe = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MediaInfo?> _media = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan VolumeShown = TimeSpan.FromMilliseconds(1500);

    private string? _piContext;
    private readonly DialStack.StackLink _stack;
    private int _dialSizeSeen;

    private static GlobalSettings G => SettingsStore.Current;

    private void ToggleApp(Ctx c)
    {
        var app = Str(c, "app", "");
        if (app.Length == 0) return;
        // A browser has many windows and tabs: aim at the one with the playing video, and bring back exactly the
        // window this dial minimized, not whichever window of the app is in front.
        bool restore = c.MinimizedWindow != IntPtr.Zero && Native.IsWindow(c.MinimizedWindow) && Native.IsIconic(c.MinimizedWindow);
        var playing = _media.GetValueOrDefault(app);
        var tab = !restore && playing != null ? BrowserTabs.Find(app, playing) : null;
        if (tab is { Selected: false })
        {
            // The video plays in a tab behind another one: bring its window forward and switch to that tab.
            WindowControl.Activate(tab.Window);
            tab.Select();
            c.MinimizedWindow = IntPtr.Zero;
            return;
        }
        var hwnd = restore ? c.MinimizedWindow
            : tab?.Window ?? (playing != null ? WindowControl.FindWindow(app, playing.WindowText) : IntPtr.Zero);
        if (hwnd != IntPtr.Zero)
        {
            // A video beside another window (Video Snap) is in sight without the focus.
            if ((Native.GetForegroundWindow() == hwnd || SideVideo.InSight(hwnd)) && !Native.IsIconic(hwnd)) { WindowControl.Minimize(hwnd); c.MinimizedWindow = hwnd; }
            else { WindowControl.Activate(hwnd); c.MinimizedWindow = IntPtr.Zero; }
            return;
        }
        if (WindowControl.FindApp(app) is { } window) { WindowControl.ToggleApp(window); return; }
        var exe = _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app) ?? Str(c, "appExe", "");
        if (exe.Length == 0 || !File.Exists(exe)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" }); }
        catch (Exception e) { SettingsStore.Log("start app: " + e.Message); }
    }

    public Plugin(int port, string uuid, string register)
    {
        _port = port; _uuid = uuid; _register = register;
        _stack = new("com.stan.gamevolume", m => WithGate(() => HandleAsync(m)), SettingsStore.Log);
        _cover = new("com.stan.gamevolume", SendAsync, SettingsStore.Log);
        _detector = new GameDetector(_library);
        _art = new ArtworkService(_library);
        _launcher = new LauncherKeys(_library, _detector, _art, SendAsync, WithGate, OnLauncherLogo,
            app => _media.GetValueOrDefault(app), app => _audio.ForProcess(app).ToList() is { Count: > 0 } s && AudioSessions.Muted(s), KeyAppAction);
        _watch = new WatchKeys(SendAsync, WithGate, _videos, app => _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app));
        _watch.Follow = FollowWatch;
        _watch.Spread = id => _ = WithGate(() => OpenSpread(id, "series"));
        _videos.Changed += () => _ = WithGate(RenderKeys);
        WatchHistory.Load();
        Trackers.Start();
        Prefetch();
        Trackers.Changed += () => _ = WithGate(async () => { Reminders.Follow(Trackers.Upcoming()); await _watch.TrackersChanged(); await RenderKeys(); Prefetch(); });
        WatchHistory.Changed += () => _ = WithGate(async () => { await _watch.RenderAll(); await RenderKeys(); });
    }

    /// <summary>A launcher key set a game's logo: every dial and key of that game shows it.</summary>
    private async Task OnLauncherLogo(string gameId)
    {
        _art.Invalidate(gameId);
        foreach (var x in _contexts.Values) { x.ArtId = null; x.KeyHash = null; x.LastJson = null; }
        await RenderAllAsync();
        await _launcher.Redraw();
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = Task.Run(TickLoop);
        _ = _videos.RunAsync();
        _ = _cover.RunAsync();
        _ = Task.Run(MediaLoop);
        if (!SettingsStore.Testing) _ = _stack.RunAsync();
        _ = StanRemote.Remote.Serve(SettingsStore.Testing ? "volume.test" : "volume", OnRemote, SettingsStore.Log);

        var buffer = new byte[1 << 16];
        using var ms = new MemoryStream();
        while (_ws.State == WebSocketState.Open)
        {
            ms.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                r = await _ws.ReceiveAsync(buffer, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close) return;
                ms.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);

            var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            var message = JsonNode.Parse(text)!.AsObject();
            await Block.Heard(message, SendAsync);
            if (!_cover.Take(message)) await WithGate(() => HandleAsync(message));
        }
    }

    private async Task WithGate(Func<Task> f)
    {
        await _gate.WaitAsync();
        try { await f(); }
        catch (Exception e) { SettingsStore.Log("error: " + e); }
        finally { _gate.Release(); }
    }

    private async Task SendAsync(JsonObject msg)
    {
        if (Captured(msg) || _stack.Route(msg) || _cover.Holds(msg) || GameVolume.Turn.Take(msg, SendAsync)) return;
        if (GameVolume.Block.Inks(msg)) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    private async Task TickLoop()
    {
        while (_ws.State == WebSocketState.Open)
        {
            await WithGate(TickAsync);
            await Task.Delay(2000);
        }
    }

    /// <summary>Once a second: what each App Volume dial's app is playing, for its media screen.</summary>
    private async Task MediaLoop()
    {
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(1000);
            List<string> apps = new();
            List<string> audible = new();
            bool system = false;
            await WithGate(() =>
            {
                apps = _contexts.Values.Where(c => c.Action == AppAction && MediaStyle(c) != "off")
                    .Select(c => Str(c, "app", "")).Where(a => a.Length > 0)
                    .Concat(_launcher.MediaApps()).Concat(WatchApps()).Concat(TimelineApps()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                system = _contexts.Values.Any(c => IsVolumeSystem(c) && MediaStyle(c) != "off");
                audible = _audio.All.Select(x => x.Process).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return Task.CompletedTask;
            });
            // The System Volume dial shows whatever Windows shows as playing (outside the gate: never holds up presses).
            var systemApp = system ? await MediaControl.CurrentAppAsync(audible) : null;
            if (systemApp != null && !apps.Contains(systemApp, StringComparer.OrdinalIgnoreCase)) apps.Add(systemApp);
            await WithGate(() =>
            {
                // An app that had no audio yet: pick up its new audio quickly, so the chosen level applies at once.
                if (_contexts.Values.Any(c => c.Action == AppAction && Str(c, "app", "") is { Length: > 0 } a
                                              && G.AppVolumes.ContainsKey(a) && !_audio.ForProcess(a).Any()))
                {
                    _audio.Refresh();
                    ApplyAppPresets();
                }
                return Task.CompletedTask;
            });
            foreach (var app in apps)
            {
                var info = await FetchMedia(app); // outside the gate: never holds up dial presses
                await WithGate(async () =>
                {
                    _media[app] = info;
                    foreach (var c in _contexts.Values.Where(c => c.Action == AppAction && Str(c, "app", "").Equals(app, StringComparison.OrdinalIgnoreCase)).ToList())
                        await RenderDial(c);
                    await _launcher.MediaChanged(app);
                });
            }
            await WithGate(async () =>
            {
                _systemApp = systemApp;
                await RenderSystemAll();
                await FollowWatch();
                LookAtFront();
                Reminders.Tick();
                await RenderKeys();
            });
        }
    }

    /// <summary>Seconds per tick while the dial is held and turned, chosen per dial (5 by default).</summary>
    private static int SeekStep(Ctx c) => int.TryParse(Str(c, "seekStep", "5"), out var s) && s > 0 ? s : 5;

    private async Task Seek(Ctx c, MediaInfo m, int ticks)
    {
        var from = DateTime.UtcNow < c.SeekUntil ? c.SeekTarget : m.Position;
        var target = from + TimeSpan.FromSeconds(ticks * SeekStep(c));
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        if (target > m.Duration) target = m.Duration - TimeSpan.FromSeconds(1);
        c.SeekTarget = target;
        c.SeekUntil = DateTime.UtcNow + TimeSpan.FromSeconds(1.5);
        // One request at a time per dial, always to the newest target: fast turning never lands on an older spot.
        bool start;
        lock (c) { c.SeekPending = true; start = !c.SeekSending; c.SeekSending = true; }
        if (start)
        {
            var app = DialApp(c);
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TimeSpan next;
                    lock (c)
                    {
                        if (!c.SeekPending) { c.SeekSending = false; return; }
                        c.SeekPending = false;
                        next = c.SeekTarget;
                    }
                    if (_media.GetValueOrDefault(app)?.Video is { OwnTime: true } own) _videos.Seek(own, next);
                    else if (await OtherVideo(app) is { } video) _videos.Seek(video, next);
                    else await MediaControl.SeekAsync(app, next); // outside the gate; never throws
                }
            });
        }
        await RenderDial(c);
    }

    /// <summary>How a media dial shows which app it is: "play" (coloured play button), "timeline", "logo" or "off".</summary>
    /// <summary>
    /// How the dial shows which app it is; any combination can be on. Older settings stored one choice in
    /// "accent" (play / timeline / logo / off): that choice is the starting point until a box is ticked.
    /// </summary>
    private static (bool Play, bool Timeline, bool Logo) Indicators(Ctx c)
    {
        // All three are on for a new dial.
        var old = c.Settings["accent"] is JsonValue a && a.TryGetValue<string>(out var s) ? s : null;
        bool Flag(string key, string choice) => c.Settings[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : old == null || old == choice;
        return (Flag("accentPlay", "play"), Flag("accentTimeline", "timeline"), Flag("accentLogo", "logo"));
    }

    /// <summary>
    /// Settings version 2 changed defaults: volume step 5% (was 2%) and all three app identifiers on (was only the play
    /// button). Version 3 made the user's own setup the default: App Volume gestures (click play/pause, double-click next,
    /// hold mute, tap fullscreen, long touch minimize/open), the System extras off except the microphone, and the System
    /// key showing only its icon. A dial or key set up before keeps how it worked: its missing values get the old
    /// defaults, written once. Keep the defaults in step with GestureDefault, Feature and KeyStyle (PluginSystem.cs);
    /// the settings pages show what SendPi reports, so they hold no copy.
    /// Version 4 made Picture the System Volume dial's default style (SystemStyle); a System dial set up before keeps the
    /// style it had (Player, or Picture when Playing was Picture).
    /// </summary>
    private const int SettingsVersion = 5;

    private static bool UpgradeSettings(Ctx c)
    {
        int version = c.Settings["v"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        if (version >= SettingsVersion) return false;
        if (c.Settings.Count > 0 && version < 3)
        {
            if (version < 2)
            {
                if (c.Settings["step"] == null) c.Settings["step"] = "2";
                var old = c.Settings["accent"] is JsonValue a && a.TryGetValue<string>(out var s) ? s : "play";
                foreach (var (key, choice) in new[] { ("accentPlay", "play"), ("accentTimeline", "timeline"), ("accentLogo", "logo") })
                    if (c.Settings[key] == null) c.Settings[key] = old == choice;
            }
            if (c.Action == AppAction)
                foreach (var (key, value) in new[] { ("singleAction", "mute"), ("doubleAction", "window"), ("tripleAction", "previous"),
                                                      ("holdAction", "close"), ("tapAction", "dial"), ("touchHoldAction", "dial") })
                    c.Settings[key] ??= value;
            if (c.Action is SystemAction or SystemKeyAction)
                foreach (var key in new[] { "featureMedia", "featureSwitch", "featureLimit", "featurePreset" })
                    c.Settings[key] ??= true;
            if (c.Action == SystemKeyAction) c.Settings["keyStyle"] ??= "full";
        }
        if (c.Settings.Count > 0 && version < 4 && c.Action == SystemAction && c.Settings["systemStyle"] == null)
            c.Settings["systemStyle"] = Str(c, "mediaStyle", "player") == "background" ? "picture" : "player";
        // v5: a new Game Volume dial lists your games while none runs; one from before keeps its No game screen.
        if (c.Settings.Count > 0 && version < 5 && c.Action == GameAction) c.Settings[NoGameKey] ??= "controller";
        c.Settings["v"] = SettingsVersion;
        return true;
    }

    // Reset to defaults: the keys of each part of the settings pages. Clearing them brings back the defaults; "v" stays,
    // so no old default is written back. Shared settings (game library, favorites, device names, limits) never reset.
    private static readonly string[] ResetControls = { "step", "seekStep", "singleAction", "doubleAction", "tripleAction", "holdAction",
        "tapAction", "doubleTapAction", "touchHoldAction", "featureSwitch", "featureLimit", "featurePreset", "featureMic", "presetLevel", "switchDevices" };
    private static readonly string[] ResetLook = { "ring", "display", "theme", "mediaStyle", "idleStyle", "idleBefore", "appTiles", "gameStyle", "systemStyle", "pictureLayout", "glow", "glowLevel", "accent", "accentPlay", "accentTimeline",
        "accentLogo", "titleMode", "customTitle", "showAdapter", "featureMedia", "keyStyle", "keyName", DialSize.Key, DialSize.AtKey };

    private static bool ResetPart(JsonObject settings, string part)
    {
        bool changed = false;
        foreach (var key in part == "controls" ? ResetControls : part == "look" ? ResetLook : part == "all" ? ResetControls.Concat(ResetLook) : [])
            changed |= settings.Remove(key);
        return changed;
    }

    /// <summary>
    /// The colour and black-and-white logo of what is playing: the video service (YouTube, Netflix, Disney+, …)
    /// or Spotify. Apple TV has a logo but no colour, so its play button and timeline stay white.
    /// </summary>
    private static (string? Color, string? Badge) AppIdentity(string app, MediaInfo m) =>
        // F2 and F3 on F1 TV show their own colour and logo instead of F1 TV's.
        m.Service is { } s ? StreamingServices.Series(s, m) is { } series
            ? (StreamingServices.SeriesColor(s, m), ServiceLogos.TryGet(series, G.EpisodeArt) ?? $"images/media/badge-{series}.svg")
            : (s.Color, ServiceLogos.TryGet(s.Id, G.EpisodeArt) ?? s.Badge)
        : app.Equals("spotify", StringComparison.OrdinalIgnoreCase) ? ("#1ED760", ServiceLogos.TryGet("spotify", G.EpisodeArt) ?? "images/media/badge-spotify.svg")
        : (null, null);

    /// <summary>
    /// App Volume while the app plays nothing, built like the media dials and the PS5 dial: logo, name and
    /// status on top, then "Volume" with the level and a volume bar. The Classic style keeps the old look.
    /// With Not playing → Picture the dial keeps a picture while nothing plays: the app's colours as a soft wash behind
    /// the text and its logo at the top right, so it does not jump back to the player look between songs.
    /// </summary>
    private async Task RenderIdle(Ctx c)
    {
        bool picture = IdleStyle(c) == "picture";
        var layout = picture ? "layouts/app-picture.json" : "layouts/app-player.json";
        if (c.Layout != layout)
        {
            c.Layout = layout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }
        var app = Str(c, "app", "");
        var exe = _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app);
        var art = _art.ForExe("app:" + app.ToLowerInvariant(), exe) ?? _art.NoGame;
        var sessions = SessionsFor(c);
        bool audio = sessions.Count > 0;
        // Without audio, show the level the app will start at (chosen on this dial), so it can be set in advance.
        float? level = audio ? AudioSessions.Volume(sessions) : G.AppVolumes.TryGetValue(app, out var preset) ? preset : null;
        int volume = (int)Math.Round((level ?? 0f) * 100f);
        bool muted = audio && AudioSessions.Muted(sessions);

        var name = AppName(app, exe);
        if (Str(c, "titleMode", "app") == "custom" && Str(c, "customTitle", "").Trim() is { Length: > 0 } custom) name = custom;
        string status = audio ? "Nothing playing" : "No audio";
        if (c.Overlay != null)
        {
            if (DateTime.UtcNow < c.OverlayUntil) status = c.Overlay; else c.Overlay = null;
        }

        var items = new Dictionary<string, JsonObject>
        {
            ["icon"] = new() { ["value"] = art.IconUrl },
            ["name"] = new() { ["value"] = name },
            ["status"] = new() { ["value"] = status },
            ["volumeIcon"] = new() { ["value"] = Icons.Volume(volume, muted), ["opacity"] = level == null ? 0.4 : 1 },
            ["percent"] = new() { ["value"] = level == null ? "—" : muted ? "Mute" : $"{volume}%", ["color"] = level != null && !muted ? Standard : "#8C8C8C" },
            ["progress"] = new() { ["value"] = level == null ? 0 : volume, ["bar_fill_c"] = Standard, ["opacity"] = muted ? 0.3 : level == null ? 0.4 : picture ? 1 : 0.8 },
        };
        if (picture) items["backdrop"] = new() { ["value"] = InPanel(c) ? PanelArt.Cut(art.BackgroundUrl, FullScreen, PluginDir) : art.BackgroundUrl };
        else items["base"] = Base(c);
        var payload = new JsonObject();
        foreach (var (key, value) in items)
        {
            var json = value.ToJsonString();
            if (c.MediaSent.GetValueOrDefault(key) == json) continue;
            c.MediaSent[key] = json;
            payload[key] = value;
        }
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    /// <summary>What a Game Volume dial looks like: "picture" (default), "player" or "classic" (the old look).</summary>
    private static string GameStyle(Ctx c) => Str(c, "gameStyle", "picture") switch { var s when s is "player" or "classic" => s, _ => "picture" };

    /// <summary>
    /// Game Volume in the Player and Picture looks, built like App Volume while nothing plays: the game's icon, its
    /// name and a status on top, the volume below. Picture puts the game's artwork (Steam header) across the screen.
    /// Without a game it shows a controller and "No game".
    /// </summary>
    private async Task RenderGame(Ctx c)
    {
        bool picture = GameStyle(c) == "picture";
        var game = DialGame(c);
        var fixedGame = game == null && c.Preview == null ? FixedEntry(c) : null;
        if (fixedGame != null) { await RenderGameClosed(c, fixedGame); return; }
        var layout = picture ? "layouts/app-picture.json" : "layouts/app-player.json";
        if (c.Layout != layout)
        {
            c.Layout = layout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }
        Art art;
        string name, status;
        if (game != null) { art = _art.ForGame(game); name = DisplayName(game); status = PlayingStatus(game); }
        else { art = _art.NoGame; name = "No game"; status = "Start a game"; }
        if (game != null || fixedGame != null)
            if (Str(c, "titleMode", "app") == "custom" && Str(c, "customTitle", "").Trim() is { Length: > 0 } custom) name = custom;
        if (c.Overlay != null)
        {
            if (DateTime.UtcNow < c.OverlayUntil) status = c.Overlay; else c.Overlay = null;
        }

        var sessions = game != null ? SessionsFor(c) : new List<Session>();
        bool audio = sessions.Count > 0;
        int volume = audio ? (int)Math.Round((AudioSessions.Volume(sessions) ?? 0f) * 100f) : 0;
        bool muted = audio && AudioSessions.Muted(sessions);
        bool themed = Str(c, "theme", "standard") == "game";
        var barColor = muted ? MutedBar : themed && game != null ? art.Accent : Standard;

        var items = new Dictionary<string, JsonObject>
        {
            // The controller of "No game" is as bright as the icons of the other dials; a chosen game that is not running stays faint.
            ["icon"] = new() { ["value"] = art.IconUrl, ["opacity"] = picture ? 0 : game != null || fixedGame == null ? 1 : 0.6 },
            ["name"] = new() { ["value"] = name, ["color"] = game != null ? Standard : "#9A9A9A" },
            ["status"] = new() { ["value"] = status },
            ["volumeIcon"] = new() { ["value"] = Icons.Volume(volume, muted), ["opacity"] = audio ? 1 : 0.4 },
            ["percent"] = new() { ["value"] = !audio ? "—" : muted ? "Mute" : $"{volume}%", ["color"] = audio && !muted ? Standard : "#8C8C8C" },
            ["progress"] = new() { ["value"] = volume, ["bar_fill_c"] = barColor, ["opacity"] = !audio ? 0.4 : muted ? 0.3 : picture ? 1 : 0.8 },
        };
        if (picture)
        {
            // Like Scarlett Switch's Picture: the game's icon large and faint at the right, in the chosen glow.
            var glow = PictureArt.Glow(Str(c, PictureArt.GlowKey, "white"), game != null || fixedGame != null ? HtmlColor(art.Accent) : null);
            var backdrop = game == null && fixedGame == null
                ? PictureArt.Backdrop("game|none", _art.ControllerWhite, null, glow, false)
                : PictureArt.Backdrop("game|" + art.Id, art.KeyIcon, null, glow, game == null);
            items["backdrop"] = new() { ["value"] = InPanel(c) ? PanelArt.Cut(backdrop, FullScreen, PluginDir) : backdrop };
        }
        else items["base"] = Base(c);
        var payload = new JsonObject();
        foreach (var (key, value) in items)
        {
            var json = value.ToJsonString();
            if (c.MediaSent.GetValueOrDefault(key) == json) continue;
            c.MediaSent[key] = json;
            payload[key] = value;
        }
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    /// <summary>
    /// Game Volume while its chosen game is closed, like App Volume's closed app (Chrome, Spotify): the game's logo at
    /// the top in the middle, its name and "Click to play" below it ("Starting…" for a moment after a click).
    /// </summary>
    private async Task RenderGameClosed(Ctx c, GameEntry entry)
    {
        const string layout = "layouts/app-closed.json";
        if (c.Layout != layout)
        {
            c.Layout = layout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }
        var closed = new RunningGame
        {
            Entry = entry, Window = IntPtr.Zero, ExePath = entry.ExactExe ?? GameLibrary.GuessExe(entry), Pids = new(), Started = DateTime.Now,
        };
        var art = _art.ForGame(closed);
        var name = DisplayName(entry);
        if (Str(c, "titleMode", "app") == "custom" && Str(c, "customTitle", "").Trim() is { Length: > 0 } custom) name = custom;
        var status = "Click to play";
        if (c.Overlay != null)
        {
            if (DateTime.UtcNow < c.OverlayUntil) status = c.Overlay; else c.Overlay = null;
        }
        var cover = _art.GameCover(art, _art.LargeIcon(closed), name, status);
        if (InPanel(c)) cover = PanelArt.Cut(cover, FullScreen, PluginDir) ?? cover;
        if (c.LastJson == cover) return;
        c.LastJson = cover;
        await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject { ["cover"] = cover } });
    }

    private static System.Drawing.Color? HtmlColor(string? html)
    {
        try { return string.IsNullOrEmpty(html) ? null : System.Drawing.ColorTranslator.FromHtml(html); } catch { return null; }
    }

    /// <summary>
    /// New audio of an App Volume app starts at the level chosen on its dial, also when that level was set while
    /// nothing played. Audio that already ran when the plugin started is left alone.
    /// </summary>
    private void ApplyAppPresets()
    {
        var apps = _contexts.Values.Where(c => c.Action == AppAction).Select(c => Str(c, "app", ""))
            .Where(a => a.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _audio.All)
        {
            if (!apps.Contains(s.Process) || !_appSessionsSeen.Add(s.Id) || !_appSessionsSeeded) continue;
            if (G.AppVolumes.TryGetValue(s.Process, out var level)) AudioSessions.SetVolume(new[] { s }, level);
        }
        _appSessionsSeeded = true;
    }

    /// <summary>A Game Volume dial on one chosen game (or My games) that is not running.</summary>
    private bool GameClosed(Ctx c) => c.Action == GameAction && c.Preview == null && DialGame(c) == null && FixedEntry(c) != null;

    /// <summary>An App Volume dial whose app is not running at all.</summary>
    private static bool AppClosed(Ctx c)
    {
        if (c.Preview is { } look) return look.Closed;
        if (c.Action != AppAction) return false;
        var app = Str(c, "app", "");
        if (app.Length == 0) return false;
        var procs = Native.AppProcesses(app);
        foreach (var p in procs) p.Dispose();
        return procs.Length == 0;
    }

    private async Task RenderClosed(Ctx c)
    {
        const string layout = "layouts/app-closed.json";
        if (c.Layout != layout)
        {
            c.Layout = layout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }
        var app = Str(c, "app", "");
        var exe = _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app);
        var art = _art.ForExe("app:" + app.ToLowerInvariant(), exe) ?? _art.NoGame;
        var cover = _art.ClosedCover(art, AppName(app, exe));
        if (InPanel(c)) cover = PanelArt.Cut(cover, FullScreen, PluginDir) ?? cover;
        if (c.LastJson == cover) return;
        c.LastJson = cover;
        await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject { ["cover"] = cover } });
    }

    /// <summary>Starts the closed app, like tapping "Open Spotify" on the Spotify dial.</summary>
    private async Task OpenApp(Ctx c)
    {
        var app = Str(c, "app", "");
        var exe = _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app) ?? Str(c, "appExe", "");
        if (exe.Length == 0 || !File.Exists(exe)) { await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id }); return; }
        BoldDial.Opens(AppName(app, exe));
        ToggleApp(c);
        _ = Task.Delay(1500).ContinueWith(_ => WithGate(() => _contexts.ContainsKey(c.Id) ? RenderDial(c) : Task.CompletedTask));
    }

    /// <summary>
    /// What a media dial shows while something plays: "player" or "background" (Picture); "off" only for a System dial
    /// without "Show what's playing". The Compact and Off styles are gone: dials set to them show the player.
    /// </summary>
    private static string MediaStyle(Ctx c) => IsSystem(c) && (!IsVolumeSystem(c) || !Feature(c, "featureMedia")) ? "off"
        : Str(c, "mediaStyle", "player") == "background" ? "background" : "player";

    /// <summary>What an App Volume dial shows while its app plays nothing: "player", "picture" or "classic".
    /// Without a choice it follows Playing: Picture there gives a picture here too.</summary>
    private static string IdleStyle(Ctx c) => Str(c, "idleStyle", "") switch
    {
        var s when s is "player" or "picture" or "classic" => s,
        "apps" when StreamingServices.IsBrowser(Str(c, "app", "")) => "apps",
        _ => Str(c, "mediaStyle", "player") == "background" ? "picture" : "player",
    };

    /// <summary>Look → Size: Panel (default) keeps full-screen pictures inside the touch-strip background's panel.</summary>
    private static bool InPanel(Ctx c) => DialSize.IsPanel(c.Settings);

    /// <summary>The black layer under a dial without a full-screen picture: shown in Size Full, so nothing of the
    /// touch-strip background shows through; hidden in Panel, which keeps the real background.</summary>
    private static JsonObject Base(Ctx c) => new() { ["opacity"] = InPanel(c) ? 0 : 1 };

    private static readonly System.Drawing.Rectangle FullScreen = new(0, 0, 200, 100), VolumePanelRect = new(0, 52, 200, 48);
    private const string VolumePanelSvg = "images/media/panel.svg";
    /// <summary>The plugin folder (the exe runs from its bin folder); layout images are relative to it.</summary>
    private static readonly string PluginDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));

    private MediaInfo? MediaFor(Ctx c) => c.Preview is { } look ? (MediaStyle(c) != "off" ? look.Media : null) :
        IsMediaDial(c) && MediaStyle(c) != "off" && DialApp(c) is { Length: > 0 } app ? _media.GetValueOrDefault(app) : null;

    private void ShowVolumeBriefly(Ctx c)
    {
        if (MediaFor(c) == null && !(c.Encoder && BoldDial.On(c.Id, c.Settings))) return;
        c.VolumeUntil = DateTime.UtcNow + VolumeShown;
        _ = Task.Delay(VolumeShown + TimeSpan.FromMilliseconds(60)).ContinueWith(_ => WithGate(() =>
            _contexts.ContainsKey(c.Id) && DateTime.UtcNow >= c.VolumeUntil ? RenderDial(c) : Task.CompletedTask));
    }

    private const string LiveRed = "#FF3B30", TimeWhite = "#FFFFFF";

    /// <summary>The time's letter: 16 like the rest, 13 once it shows hours (the field is 50 pixels wide).</summary>
    private static JsonObject TimeFont(TimeSpan t) => new() { ["size"] = t.TotalHours >= 1 ? 13 : 16, ["weight"] = 400 };

    private static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private async Task RenderMedia(Ctx c, MediaInfo m)
    {
        var style = MediaStyle(c);
        var show = Indicators(c);
        var (appColor, appBadge) = AppIdentity(DialApp(c), m);
        var layout = style == "background" && show.Logo && appBadge != null ? "layouts/media-background-logo.json" : $"layouts/media-{style}.json";
        // Stream Deck hides an item called "title" where the title of the action is off, as for Continue Watching. Its
        // layouts/watch-*.json are the same as media-*.json with that item called "episode": change both.
        if (c.Guest) layout = layout.Replace("media-", "watch-");
        if (c.Layout != layout)
        {
            c.Layout = layout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }

        var app = DialApp(c);
        var exe = _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app);
        var art = _art.ForExe("app:" + app.ToLowerInvariant(), exe) ?? _art.NoGame;
        var (volume, muted) = DialVolume(c);
        bool seeking = DateTime.UtcNow < c.SeekUntil;
        bool showVolume = !seeking && (muted || DateTime.UtcNow < c.VolumeUntil);
        bool timeline = (m.HasTimeline || m.Live) && !showVolume;
        var position = seeking ? c.SeekTarget : m.Position;
        int progress = m.HasTimeline ? (int)Math.Round(100 * position.TotalSeconds / m.Duration.TotalSeconds) : m.Live ? 100 : 0;
        var behind = seeking && m.Live ? (m.Duration > position ? m.Duration - position : TimeSpan.Zero) : m.BehindLive;
        double timeOpacity = timeline ? 1 : 0;

        string line = m.Title;
        if (c.Overlay != null)
        {
            if (DateTime.UtcNow < c.OverlayUntil) line = c.Overlay; else c.Overlay = null;
        }
        var lineText = new JsonObject { ["value"] = line, ["opacity"] = 1 };
        // LIVE in the timeline's colour; a service without a colour of its own (Odido, Apple TV) has a white
        // timeline, so its LIVE is white too. Red is for apps that are no known service.
        var liveColor = show.Timeline && m.Service != null ? appColor ?? TimeWhite : show.Timeline && appColor != null ? appColor : LiveRed;
        // Live football: LIVE at the left and the service it is on at the right (instead of Muted or the time behind).
        bool liveMatch = m.Live && m.Service != null && (m.MatchArt || m.Scoreboard != null) && style is "player" or "background";

        var items = new Dictionary<string, JsonObject>
        {
            ["playIcon"] = new() { ["value"] = Icons.Get(m.Playing ? "pause" : "play", show.Play ? appColor : null) },
            // Live: "LIVE" while it plays (nothing while paused: the play icon already says so), and how far
            // behind live you watch once you rewound. It takes the timeline's colour (F2 blue, F3 orange, WEC
            // blue, …) when the timeline is coloured, and red otherwise.
            // A time of an hour or more gets a smaller letter, so "1:23:45" fits instead of being cut off.
            // Live football: how far behind live you watch replaces LIVE once you rewound (the right holds the service).
            ["time"] = liveMatch && behind >= TimeSpan.FromSeconds(30)
                ? new() { ["value"] = "−" + Clock(behind), ["color"] = TimeWhite, ["font"] = TimeFont(behind), ["opacity"] = timeOpacity }
                : m.Live
                ? new() { ["value"] = m.Playing ? "● LIVE" : "", ["color"] = liveColor, ["font"] = new JsonObject { ["size"] = 13, ["weight"] = 600 }, ["opacity"] = timeOpacity }
                : new() { ["value"] = m.HasTimeline ? Clock(position) : "", ["color"] = TimeWhite, ["font"] = TimeFont(m.Duration), ["opacity"] = timeOpacity },
            ["duration"] = liveMatch ? new() { ["value"] = "", ["opacity"] = 0 }
                : m.Live
                ? new() { ["value"] = m.Muted ? "Muted" : behind >= TimeSpan.FromSeconds(30) ? "−" + Clock(behind) : "", ["color"] = m.Muted ? "#9A9A9A" : TimeWhite, ["font"] = TimeFont(behind), ["opacity"] = timeOpacity }
                : new() { ["value"] = m.HasTimeline ? Clock(m.Duration) : "", ["font"] = TimeFont(m.Duration), ["opacity"] = timeOpacity },
            ["progress"] = new()
            {
                ["value"] = Math.Clamp(progress, 0, 100),
                ["bar_fill_c"] = show.Timeline && appColor != null ? appColor : Standard,
                ["opacity"] = timeline ? (style == "background" || (show.Timeline && appColor != null) ? 1 : 0.8) : 0,
            },
            ["volumeIcon"] = new() { ["value"] = Icons.Volume(volume, muted), ["opacity"] = showVolume ? 1 : 0 },
            ["volumeLevel"] = new() { ["value"] = muted ? "Mute" : $"{volume}%", ["opacity"] = showVolume ? 1 : 0 },
            ["volumeBar"] = new() { ["value"] = volume, ["bar_fill_c"] = muted ? MutedBar : Standard, ["opacity"] = showVolume ? 1 : 0 },
        };
        if (style == "player") items["base"] = Base(c);
        if (style is "player" or "background")
            items["service"] = new() { ["value"] = liveMatch ? m.Service!.Name : "", ["color"] = appColor ?? TimeWhite, ["opacity"] = liveMatch ? timeOpacity : 0 };
        if (style is "player" or "background")
            items["badge"] = new() { ["value"] = appBadge ?? "images/media/panel.svg", ["opacity"] = show.Logo && appBadge != null && !(style == "player" && m.MatchArt) ? 1 : 0 };
        if (style is "player" or "background")
        {
            // A live stream has nothing before or after it: no previous and next there.
            items["prevIcon"] = new() { ["value"] = Icons.Get("previous"), ["opacity"] = m.Live ? 0 : m.CanPrevious ? 1 : 0.35 };
            items["nextIcon"] = new() { ["value"] = Icons.Get("next"), ["opacity"] = m.Live ? 0 : m.CanNext ? 1 : 0.35 };
        }
        // Football with a score: a small scoreboard, goals in a bold column and both clubs in white, instead of title
        // and grey subtitle. A short message (Paused, Next, …) still takes the top line.
        if (style is "player" or "background")
        {
            var board = c.Overlay == null ? m.Scoreboard : null;
            // The goals in the service's colour (Prime blue, …), so they stand apart from the names.
            var goalColor = G.ScoreColor && appColor != null ? appColor : "#FFFFFF";
            items["scoreHome"] = new() { ["value"] = board?.HomeGoals ?? "", ["color"] = goalColor, ["opacity"] = board != null ? 1 : 0 };
            // Optionally each club's name in its own colour (from its badge).
            // The kit each club wears today (AZ red, PSV blue), else the club's colour.
            var (homeColor, awayColor) = G.TeamColors && board is { } b ? Matches.MatchColors(b.Home, b.Away) : (null, null);
            string NameColor(string? club) => (club == board?.Home ? homeColor : awayColor) ?? "#FFFFFF";
            items["homeName"] = new() { ["value"] = board?.Home ?? "", ["color"] = NameColor(board?.Home), ["opacity"] = board != null ? 1 : 0 };
            items["scoreAway"] = new() { ["value"] = board?.AwayGoals ?? "", ["color"] = goalColor, ["opacity"] = board != null ? 1 : 0 };
            items["awayName"] = new() { ["value"] = board?.Away ?? "", ["color"] = NameColor(board?.Away), ["opacity"] = board != null ? 1 : 0 };
            if (board != null)
            {
                lineText = new JsonObject { ["value"] = " ", ["opacity"] = 0 }; // empty would show the action's name ("App Volume")
                m = m with { Artist = "" };
            }
        }
        switch (style)
        {
            case "player":
                items["title"] = lineText;
                items["artist"] = new() { ["value"] = m.Artist };
                items["cover"] = new() { ["value"] = m.Cover ?? art.IconUrl };
                break;
            case "background":
                items["title"] = lineText;
                items["artist"] = new() { ["value"] = m.Artist };
                var backdrop = (showVolume ? m.BackdropDim : m.Backdrop) ?? art.BackgroundUrl;
                bool panel = InPanel(c);
                items["backdrop"] = new() { ["value"] = panel ? PanelArt.Cut(backdrop, FullScreen, PluginDir) : backdrop };
                // Calm, dark base under the volume; with Size Panel cut to the panel's rounded bottom corners.
                items["volumePanel"] = new()
                {
                    ["value"] = panel ? PanelArt.Cut(VolumePanelSvg, VolumePanelRect, PluginDir) : VolumePanelSvg,
                    ["opacity"] = showVolume ? 1 : 0,
                };
                break;
        }
        // Series: season and episode. Picture: before the episode name in the service's colour, drawn as one
        // picture (a text item has one colour). Player: a small label over the top of the cover. Not while a short
        // message (Paused, …) or a scoreboard takes the top line.
        var code = c.Overlay == null && m.Scoreboard == null ? KeyMedia.EpisodeCode(m) : null;
        if (style == "background")
        {
            if (code != null)
            {
                items["title"] = new() { ["value"] = " ", ["opacity"] = 0 };
                items["titleArt"] = new() { ["value"] = KeyMedia.EpisodeTitle(code, m.Title, appColor), ["opacity"] = 1 };
            }
            else items["titleArt"] = new() { ["value"] = "images/media/panel.svg", ["opacity"] = 0 };
        }
        else if (style == "player")
            items["episodeTag"] = code != null
                ? new() { ["value"] = KeyMedia.EpisodeTag(code), ["opacity"] = 1 }
                : new() { ["value"] = "images/media/panel.svg", ["opacity"] = 0 };

        if (c.Guest && items.Remove("title", out var episode)) items["episode"] = episode;
        var payload = new JsonObject();
        foreach (var (key, value) in items)
        {
            var json = value.ToJsonString();
            if (c.MediaSent.GetValueOrDefault(key) == json) continue;
            c.MediaSent[key] = json;
            payload[key] = value;
        }
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private DateTime _counted;
    private string? _countedGame;

    /// <summary>The time of the open game, for Game Picture and Game Sort (GameFacts.cs). A longer gap is a PC that slept.</summary>
    private void CountPlayed()
    {
        var now = DateTime.UtcNow;
        if (_game != null && _game.Entry.Id == _countedGame && now - _counted is { TotalSeconds: < 30 } gone)
        {
            if (gone.TotalSeconds < 10) return;
            GameFacts.Count(_game.Entry, gone.TotalMinutes, _library.SteamRoot);
            SettingsStore.MarkDirty();
        }
        (_counted, _countedGame) = (now, _game?.Entry.Id);
    }

    private async Task TickAsync()
    {
        if (DateTime.UtcNow - _libraryLoaded > TimeSpan.FromMinutes(5)) ReloadLibrary();
        _audio.Refresh();
        foreach (var s in _audio.All)
        {
            if (s.Path == null || s.Process.Length == 0) continue;
            _knownAppExe[s.Process] = s.Path;
            if (G.AppExes.GetValueOrDefault(s.Process) != s.Path)
            {
                G.AppExes[s.Process] = s.Path;
                SettingsStore.MarkDirty();
            }
        }

        ApplyAppPresets();
        EnforceLimits();

        var found = _detector.FindCurrent(_game);
        if (found == null && _game != null && ++_missedScans < 2) found = _game; // ride out a brief window swap
        else if (found != null) _missedScans = 0;

        bool gameChanged = found?.Entry.Id != _game?.Entry.Id;
        if (gameChanged)
        {
            // When each game was last played, for the list of games on Game Volume (GameShelf.cs).
            if (_game != null) G.LastPlayed[_game.Entry.Id] = DateTime.Now;
            if (found != null) G.LastPlayed[found.Entry.Id] = DateTime.Now;
            SettingsStore.MarkDirty();
            _appliedSessions.Clear();
            SettingsStore.Log("game: " + (found?.Entry.Name ?? "(none)"));
        }
        _game = found;
        // An open settings panel jumps to the game that just started, so its logo can be set right away.
        if (gameChanged) foreach (var x in _contexts.Values.ToList()) await SendPi(x);

        CountPlayed();
        if (_game != null)
        {
            var sessions = _audio.ForGame(_game).ToList();
            var initial = InitialVolume(_game.Entry.Id);
            foreach (var s in sessions)
                if (_appliedSessions.Add(s.Id) && initial != null)
                    AudioSessions.SetVolume(new[] { s }, initial.Value);

            if (G.LastGameId != _game.Entry.Id || G.LastGameExe != _game.ExePath)
            {
                G.LastGameId = _game.Entry.Id;
                G.LastGameExe = _game.ExePath;
                SettingsStore.MarkDirty();
            }
        }

        RestoreOldDuck();
        if (SettingsStore.SaveIfDirty())
        {
            // Names or images changed in a settings panel
            _art.Clear(); _smallIcons.Clear();
            foreach (var x in _contexts.Values) { x.ArtId = null; x.KeyHash = null; x.LastJson = null; }
            await _launcher.Redraw();
        }
        // Size set for all dials (here or in another plugin): the open settings page shows it too.
        DialSize.Refresh();
        if (DialSize.Version != _dialSizeSeen)
        {
            _dialSizeSeen = DialSize.Version;
            foreach (var d in _contexts.Values.Where(x => x.Encoder && !x.Guest).ToList())
                if (TakeLook(d))
                {
                    await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = d.Id, ["payload"] = d.Settings.DeepClone() });
                    d.LastJson = null;
                }
            if (_piContext != null && _contexts.TryGetValue(_piContext, out var shown)) await SendPi(shown);
        }
        await RenderAllAsync();
        await _launcher.Tick(_game, gameChanged);
        await _watch.RenderAll();
    }

    /// <summary>"Same look on": this dial's look (with the Look window's draft over it) in the shared words of
    /// <see cref="DialSize.Shared"/>. A glow in the game's own color is "app".</summary>
    private static JsonObject SharedLook(Ctx c, JsonObject? draft)
    {
        var t = new Ctx { Id = c.Id, Action = c.Action, Encoder = true, Settings = (JsonObject)c.Settings.DeepClone() };
        if (draft != null) foreach (var (k, v) in draft) if (v is JsonValue) t.Settings[k] = v.DeepClone();
        var look = new JsonObject
        {
            ["style"] = t.Action == GameAction ? GameStyle(t) : IsSystem(t) ? SystemStyle(t)
                : MediaStyle(t) == "background" ? "picture" : IdleStyle(t) == "classic" ? "classic" : "player",
            ["ring"] = Str(t, "ring", "app"),
            ["glow"] = Str(t, PictureArt.GlowKey, "white") switch { "auto" => "app", var s => s },
            ["glowLevel"] = Str(t, PictureArt.GlowLevelKey, "medium"),
        };
        if (t.Action == AppAction)
        {
            var (play, timeline, logo) = Indicators(t);
            look["accentPlay"] = play; look["accentTimeline"] = timeline; look["accentLogo"] = logo;
        }
        return look;
    }

    /// <summary>Takes a "Same look on" from another dial into this one's settings; true when they changed (save them).</summary>
    private static bool TakeLook(Ctx c)
    {
        var before = c.Settings[DialSize.LookSyncKey]?.ToJsonString();
        if (DialSize.TakeLook(c.Settings) is not { } look) return c.Settings[DialSize.LookSyncKey]?.ToJsonString() != before;
        if (DialSize.Text(look, "style") is { } style)
        {
            if (c.Action == GameAction) c.Settings["gameStyle"] = DeviceLook.Style(style);
            else if (IsSystem(c)) c.Settings["systemStyle"] = DeviceLook.Style(style);
            else
            {
                c.Settings["mediaStyle"] = style == "picture" ? "background" : "player";
                if (Str(c, "idleStyle", "") != "apps") c.Settings["idleStyle"] = DeviceLook.Style(style);
            }
        }
        if (DialSize.Text(look, "ring") is { } ring) c.Settings["ring"] = ring;
        if (DialSize.Text(look, "glow") is { } glow && !(glow == "app" && IsSystem(c)))
            c.Settings[PictureArt.GlowKey] = glow == "app" ? "auto" : glow;
        if (DialSize.Text(look, "glowLevel") is { } level) c.Settings[PictureArt.GlowLevelKey] = level;
        if (c.Action == AppAction)
            foreach (var k in new[] { "accentPlay", "accentTimeline", "accentLogo" })
                if (DialSize.Flag(look, k) is { } b) c.Settings[k] = b;
        SettingsStore.Log("same look: " + look.ToJsonString());
        return true;
    }

    private static float? InitialVolume(string gameId)
    {
        if (G.StartOnFavorite && G.Favorites.TryGetValue(gameId, out var favorite)) return favorite;
        return G.RememberVolume && G.GameVolumes.TryGetValue(gameId, out var saved) ? saved : null;
    }

    // ---------- gestures: the physical press and the touch strip behave identically ----------

    private const string Closing = "Closing…";

    private void Schedule(Ctx c, CancellationTokenSource cts, int ms, Func<Task> action) =>
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(ms, cts.Token); } catch (OperationCanceledException) { return; }
            await WithGate(() => cts.IsCancellationRequested || !_contexts.ContainsKey(c.Id) ? Task.CompletedTask : action());
        });

    private void OnDialDown(Ctx c)
    {
        c.RotatedWhilePressed = false;
        c.HoldFired = false;
        c.HoldTimer?.Cancel();
        var hold = Gesture(c, "holdAction");
        if (hold == "none" || ShelfMode(c)) return;

        var cts = c.HoldTimer = new CancellationTokenSource();
        if (hold == "close")
            Schedule(c, cts, 300, () =>
            {
                c.Overlay = Closing;
                c.OverlayUntil = DateTime.UtcNow.AddSeconds(2);
                return RenderDial(c);
            });
        Schedule(c, cts, 1000, () =>
        {
            c.HoldTimer = null;
            c.HoldFired = true;
            c.Overlay = null;
            return Perform(c, hold);
        });
    }

    private async Task OnDialUp(Ctx c)
    {
        c.HoldTimer?.Cancel();
        c.HoldTimer = null;
        if (c.Overlay == Closing) { c.Overlay = null; await RenderDial(c); }
        if (!c.RotatedWhilePressed && !c.HoldFired) await OnClick(c);
    }

    private async Task OnClick(Ctx c)
    {
        if (ShelfMode(c))
        {
            c.ClickTimer?.Cancel();
            c.ClickTimer = null;
            c.Clicks = 0;
            await ShelfStart(c);
            return;
        }
        if (AppsMode(c))
        {
            c.ClickTimer?.Cancel();
            c.ClickTimer = null;
            c.Clicks = 0;
            await OpenTile(c);
            return;
        }
        if (AppClosed(c))
        {
            c.ClickTimer?.Cancel();
            c.ClickTimer = null;
            c.Clicks = 0;
            await OpenApp(c);
            return;
        }
        // Game Volume with its game closed says "Click to play": a click (or tap) starts it, like App Volume's closed app.
        if (GameClosed(c))
        {
            c.ClickTimer?.Cancel();
            c.ClickTimer = null;
            c.Clicks = 0;
            BoldDial.Opens(OwnTitle(c) ?? DisplayName(FixedEntry(c)!));
            await ToggleWindow(c);
            await ShowOverlay(c, "Starting…");
            return;
        }
        var actions = new[] { Gesture(c, "singleAction"), Gesture(c, "doubleAction"), Gesture(c, "tripleAction") };        int most = actions[2] != "none" ? 3 : actions[1] != "none" ? 2 : 1;
        c.ClickTimer?.Cancel();
        c.ClickTimer = null;
        c.Clicks = Math.Min(c.Clicks + 1, most);
        if (c.Clicks >= most)
        {
            // Nothing more can follow: act now instead of waiting.
            var n = c.Clicks;
            c.Clicks = 0;
            await Perform(c, actions[n - 1]);
            return;
        }
        var cts = c.ClickTimer = new CancellationTokenSource();
        Schedule(c, cts, 300, () =>
        {
            c.ClickTimer = null;
            var n = c.Clicks;
            c.Clicks = 0;
            return Perform(c, actions[n - 1]);
        });
    }


    private Task Perform(Ctx c, string action) => action == "spread" ? OpenSpread(c.Id, c.Guest ? "series" : "apps") : action == "series" ? c.Guest ? BrowseWatch(c) : ShowSeries(c) : action == "apps" ? BrowseApps(c) : IsSystem(c) ? PerformSystem(c, action)
        : action == "deafen" ? Task.CompletedTask
        : action == "micmute" ? ToggleMic(c) : AppClosed(c) ? OpenApp(c) : action switch
    {
        "mute" => ToggleMute(c),
        "window" => ToggleWindow(c),
        "close" => CloseTarget(c),
        "favorite" => GoToFavorite(c),
        "nextgame" => NextGame(c),
        "playpause" or "next" or "previous" => RunMedia(c, action),
        "fullscreen" => ToggleFullscreen(Str(c, "app", "")),
        "sidevideo" => ToggleSideVideo(c),
        _ => Task.CompletedTask,
    };

    private Task PerformSystem(Ctx c, string action)
    {
        switch (action)
        {
            case "mute": return ToggleSystemMute(c);
            case "micmute": return ToggleMicFor(c);
            case "device": return SwitchOutput(c);
            case "preset": return GoToPreset(c);
            case "soundsettings": OpenSoundSettings(); return Task.CompletedTask;
            case "playpause" or "next" or "previous": return IsVolumeSystem(c) && Feature(c, "featureMedia") ? RunMedia(c, action) : Task.CompletedTask;
            default: return Task.CompletedTask;
        }
    }

    /// <summary>Mutes or unmutes the Windows microphone; the dial confirms with a check mark (or an alert without a microphone).</summary>
    private async Task ToggleMic(Ctx c)
    {
        var muted = Microphone.ToggleMute();
        if (muted == null) await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });
    }

    private int _windowBusy;

    /// <summary>
    /// Work on a window that waits for the app to react: beside the gate, so the dials keep turning meanwhile. A second
    /// press during it is left out, as it would only undo the first.
    /// </summary>
    private Task OnWindow(Func<Task> work)
    {
        if (Interlocked.Exchange(ref _windowBusy, 1) == 1) return Task.CompletedTask;
        _ = Task.Run(async () =>
        {
            try { await work(); }
            catch (Exception e) { SettingsStore.Log("window: " + e.Message); }
            finally { Volatile.Write(ref _windowBusy, 0); }
        });
        return Task.CompletedTask;
    }

    /// <summary>Fullscreen on/off for what the app plays: the window (browser tab) showing it, otherwise the app's window.</summary>
    private Task ToggleFullscreen(string app)
    {
        var playing = _media.GetValueOrDefault(app);
        return app.Length == 0 ? Task.CompletedTask : OnWindow(() => ToggleFullscreen(app, playing));
    }

    /// <summary><paramref name="any"/>: another window of the app will do when the one that plays it is not found.</summary>
    private static async Task ToggleFullscreen(string app, MediaInfo? playing, bool any = true)
    {
        if (SettingsStore.Testing) { SettingsStore.Log("fullscreen"); return; } // a test leaves your windows alone
        var tab = playing != null ? BrowserTabs.Find(app, playing) : null;
        if (tab is { Selected: false })
        {
            // The video plays in a tab behind another one: switch to it first, then it goes fullscreen.
            WindowControl.Activate(tab.Window);
            tab.Select();
            await Task.Delay(250);
            await WindowControl.ToggleFullscreen(tab.Window, refocus: true, browser: true);
            return;
        }
        // The tab's title carries what the service reported (before tidying), e.g. "FBI" in "Watch FBI Season 5 …".
        var hwnd = tab?.Window ?? WindowControl.FindWindow(app, playing?.WindowText ?? "", any);
        if (hwnd == IntPtr.Zero) SettingsStore.Log("fullscreen: no window found");
        else await WindowControl.ToggleFullscreen(hwnd, browser: StreamingServices.IsBrowser(app));
    }

    private async Task ToggleSideVideo(Ctx c)
    {
        var app = Str(c, "app", "");
        if (!StreamingServices.IsBrowser(app)) { await ShowOverlay(c, "Browser only"); return; }
        var playing = _media.GetValueOrDefault(app);
        await OnWindow(async () =>
        {
            if (await ToggleSideVideo(app, playing) is { } problem)
                await WithGate(() => _contexts.ContainsKey(c.Id) ? ShowOverlay(c, problem) : Task.CompletedTask);
        });
    }

    /// <summary>The Video Snap extension for what the browser plays; the problem when nothing came of it.</summary>
    private static async Task<string?> ToggleSideVideo(string app, MediaInfo? playing)
    {
        var tab = playing != null ? BrowserTabs.Find(app, playing) : null;
        if (tab is { Selected: false })
        {
            WindowControl.Activate(tab.Window);
            tab.Select();
            await Task.Delay(250);
        }
        var title = playing?.WindowText ?? "";
        // Without a window with that title: the one that has its video on the side already.
        var hwnd = tab?.Window ?? WindowControl.FindWindow(app, title);
        if (tab == null && (title.Length < 2 || !Native.WindowTitle(hwnd).Contains(title, StringComparison.OrdinalIgnoreCase))
            && WindowControl.AppWindows(app).FirstOrDefault(SideVideo.IsOn) is var on && on != IntPtr.Zero) hwnd = on;
        if (hwnd == IntPtr.Zero) return "No video";
        if (await WindowControl.ToggleSideVideo(hwnd)) return null;
        // Video Snap refuses a second video where there is no room for it.
        return WindowControl.AppWindows(app).Any(w => w != hwnd && SideVideo.IsOn(w)) ? "No room" : "No Video Snap";
    }

    // ---------- the game a Game Volume dial controls: its chosen game, or the game in front ----------

    /// <summary>The Game choice "My games": the dial uses its own list of games, in the user's order (setting gameList).</summary>
    private const string ListChoice = "@list";

    private string FixedId(Ctx c) => c.Action == GameAction && Str(c, "gameId", "") is var id && id != ListChoice ? id : "";

    /// <summary>The games of this dial's own list, in the user's order; empty when Game is not "My games".</summary>
    private List<GameEntry> GameList(Ctx c)
    {
        if (c.Action != GameAction || Str(c, "gameId", "") != ListChoice) return new();
        return Str(c, "gameList", "").Split('|', StringSplitOptions.RemoveEmptyEntries).Distinct()
            .Select(id => _library.Entries.FirstOrDefault(e => e.Id == id)).OfType<GameEntry>().ToList();
    }

    /// <summary>
    /// The game the dial shows while it does not run: the chosen game, or with My games the one of the list the dial
    /// offers now (Next game in my list steps through them).
    /// </summary>
    private GameEntry? FixedEntry(Ctx c)
    {
        if (FixedId(c) is { Length: > 0 } id) return _library.Entries.FirstOrDefault(e => e.Id == id);
        var list = GameList(c);
        return list.Count == 0 ? null : list[Math.Abs(c.GamePick) % list.Count];
    }

    /// <summary>
    /// The running game the dial controls: the chosen game, the first game of My games that runs (in the user's order),
    /// or the game in front. My games without any game in it works like Current game.
    /// </summary>
    private RunningGame? DialGame(Ctx c)
    {
        // Look window previews: "Game running" shows this dial's game (or the last one played), "No game" none.
        if (c.Preview is { } look)
        {
            if (look.Closed) return null;
            var entry = FixedEntry(c) ?? (_game?.Entry) ?? _library.Entries.FirstOrDefault(e => e.Id == G.LastGameId) ?? _library.Entries.FirstOrDefault();
            if (entry == null) return null;
            return _game?.Entry.Id == entry.Id ? _game : new RunningGame
            {
                Entry = entry, Window = IntPtr.Zero, ExePath = entry.ExactExe ?? GameLibrary.GuessExe(entry), Pids = new(), Started = DateTime.Now,
            };
        }
        var id = FixedId(c);
        if (id.Length > 0) return _game?.Entry.Id == id ? _game : _detector.FindById(id);
        var list = GameList(c);
        if (list.Count == 0) return _game;
        Dictionary<string, RunningGame>? running = null;
        foreach (var e in list)
        {
            if (_game?.Entry.Id == e.Id) return _game;
            running ??= _detector.FindAll();
            if (running.TryGetValue(e.Id, out var g)) return g;
        }
        return null;
    }

    /// <summary>My games: offer the next game of the list while none of them runs.</summary>
    private async Task NextGame(Ctx c)
    {
        var list = GameList(c);
        if (list.Count < 2) { await ShowOverlay(c, list.Count == 0 ? "No games in list" : "Only one game"); return; }
        if (DialGame(c) != null) { await ShowOverlay(c, "Game running"); return; }
        if (FixedEntry(c) is { } now) c.GamePick = list.IndexOf(now);
        c.GamePick = (c.GamePick + 1) % list.Count;
        c.LastJson = null;
        await RenderDial(c);
    }

    private void RememberVolume(Ctx c, float volume)
    {
        if (c.Action != GameAction || !G.RememberVolume || DialGame(c) is not { } g) return;
        G.GameVolumes[g.Entry.Id] = volume;
        SettingsStore.MarkDirty();
    }

    // Per app: the media last seen and its service, so a service stays the same while the same thing plays
    // (also while paused or when another tab is in front).
    private readonly Dictionary<string, (string Key, StreamingService Service, string? Tab)> _services = new(StringComparer.OrdinalIgnoreCase);
    // Per app: the last match it showed, on which service (a TV guide moves on when the match runs over).
    private readonly Dictionary<string, (string Service, string Home, string Away)> _lastMatch = new(StringComparer.OrdinalIgnoreCase);

    // Per app: the timeline length last seen, to tell a live stream (whose length grows with the clock) from a video.
    // Per app: the timeline last measured, to tell a live stream from a video, and the title known to be live.
    private readonly Dictionary<string, (string Title, TimeSpan Duration, TimeSpan Remaining, bool Playing, DateTime At)> _timelines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _liveTitles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A live stream, seen in one of three ways: an endless length (Chrome reports it as negative, F1 TV while paused),
    /// a length that grows with the clock (MotoGP), or a rewind window of fixed length that moves along (F1 TV while
    /// playing): then the time left does not shrink while it plays, where a video loses a second every second.
    /// Once seen live, the same stream stays live while paused, until its timeline shows it is a video after all: a
    /// fixed length whose time left runs down while it plays (YouTube shows the video's title during an advert first).
    /// </summary>
    private bool IsLive(string app, MediaInfo info, StreamingService? service)
    {
        var now = DateTime.UtcNow;
        lock (_timelines)
        {
            if (_liveTitles.TryGetValue(app, out var liveTitle) && liveTitle != info.Title) _liveTitles.Remove(app);
            if (service is { NeverLive: true }) { _liveTitles.Remove(app); _timelines.Remove(app); return false; }
            if (info.Duration < TimeSpan.Zero) { _liveTitles[app] = info.Title; _timelines.Remove(app); return true; }
            bool known = _liveTitles.ContainsKey(app);
            // A race service playing without any timeline (F1 TV live reports none while it plays) is live.
            if (!info.HasTimeline && info.Playing && service is { Motorsport: true }) { _liveTitles[app] = info.Title; _timelines.Remove(app); return true; }
            if (!info.HasTimeline) { _timelines.Remove(app); return known; }

            var remaining = info.Duration - info.Position;
            if (!_timelines.TryGetValue(app, out var seen) || seen.Title != info.Title)
            {
                _timelines[app] = (info.Title, info.Duration, remaining, info.Playing, now);
                return known;
            }
            var waited = now - seen.At;
            if (waited < TimeSpan.FromSeconds(4)) return known;
            bool grew = info.Duration - seen.Duration >= waited * 0.6;
            bool sameLength = (info.Duration - seen.Duration).Duration() < TimeSpan.FromSeconds(1);
            bool playedThrough = seen.Playing && info.Playing;
            var shrunk = seen.Remaining - remaining;
            // A jump (a seek) says nothing: only a steady stretch counts.
            bool steady = shrunk > -TimeSpan.FromSeconds(10) && shrunk < waited + TimeSpan.FromSeconds(10);
            // Time left that stands still while it plays: a rewind window moving along (F1 TV), or an advert on a
            // service that is mostly on demand, which is no live stream.
            bool keepsLeft = playedThrough && steady && shrunk < waited * 0.4 && service is not { MostlyOnDemand: true };
            bool runsDown = playedThrough && steady && sameLength && shrunk >= waited * 0.7;
            _timelines[app] = (info.Title, info.Duration, remaining, info.Playing, now);
            if (grew || keepsLeft) { _liveTitles[app] = info.Title; return true; }
            if (runsDown)
            {
                if (known) SettingsStore.Log($"{app}: not live after all ({info.Title})");
                _liveTitles.Remove(app);
                return false;
            }
            return known;
        }
    }

    // Pages of a race service's player: F1 TV's video pages, MotoGP's race centre and VideoPass, WEC TV.
    private static readonly System.Text.RegularExpressions.Regex RacePlayer = new(
        @"f1tv\.formula1\.com/detail/|motogp\.com/.*(?:race-centre|videopass/(?:watch|video))|fiawec\.tv/.*(?:watch|live)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// A race stream that plays muted (F1 TV and MotoGP start that way). Chrome tells Windows only about video with
    /// sound, so it is read from the browser window that shows the player: its title, and for MotoGP the race from
    /// its address ("/event/valencia/" -> Valencia GP).
    /// </summary>
    internal static MediaInfo? MutedRace(string app, MediaInfo? reported)
    {
        foreach (var page in BrowserTabs.ActivePages(app))
        {
            if (!RacePlayer.IsMatch(page.Url)) continue;
            var title = System.Text.RegularExpressions.Regex.Replace(page.Title, @"\s+[-–—]\s+(?:Google Chrome|Microsoft\s?Edge|Brave|Opera|Vivaldi)\s*$", "").Trim();
            // The paused video Windows knows is this same stream (paused with sound on): that one is right.
            if (reported != null && reported.Title.Length > 3
                && (title.Contains(reported.Title, StringComparison.OrdinalIgnoreCase) || reported.Title.Contains(title, StringComparison.OrdinalIgnoreCase)))
                return null;
            if (System.Text.RegularExpressions.Regex.Match(page.Url, @"motogp\.com/.*/event/(?<e>[a-z-]+)/", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } ev)
            {
                // "Race Centre | MotoGP™" is only the page's name, and its "Race" is no session.
                title = System.Text.RegularExpressions.Regex.Replace(title, @"^\s*Race\s*Cent(?:re|er)\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                title = $"{System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(ev.Groups["e"].Value.Replace('-', ' '))} GP - {title}";
            }
            return new MediaInfo(title, "", true, TimeSpan.Zero, TimeSpan.Zero, null, null, null, false, false, false)
            { Muted = true, Window = page.Window };
        }
        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex JunkTitle = new(
        @"^\s*(?:undefined|null|nan|untitled)\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>What the app plays, with its video service, tidied text and picture (episode still or flag).</summary>
    private async Task<MediaInfo?> FetchMedia(string app)
    {
        // A test beside the installed plugin says itself what plays: "title|playing" or "title|paused" in media.txt.
        if (SettingsStore.Testing && Path.Combine(SettingsStore.Dir, "media.txt") is var fake && File.Exists(fake))
            return (await File.ReadAllTextAsync(fake)).Trim().Split('|') is [{ Length: > 0 } title, var how] ? SampleMedia with { Title = title, Playing = how == "playing" } : null;
        var info = await MediaControl.GetAsync(app);
        BrowserVideo? video = null;
        if (StreamingServices.IsBrowser(app)) (info, video) = _videos.Choose(app, info);
        // Nothing playing with sound, but a race player open in front: that muted stream is what you watch.
        if (G.MutedRaces && StreamingServices.IsBrowser(app) && info is not { Playing: true } && MutedRace(app, info) is { } muted) (info, video) = (muted, null);
        // A player that names its stream "undefined" (MotoGP's Race Centre): the race from the page that plays it.
        else if (StreamingServices.IsBrowser(app) && info != null && JunkTitle.IsMatch(info.Title) && MutedRace(app, null) is { } page)
            info = info with { Title = page.Title, Artist = "", Window = page.Window };
        if (info == null) return null;
        info = info with { RawTitle = info.Title };
        var key = info.Title + "|" + info.Artist;
        StreamingService? service;
        string? tabName = null;
        bool knownKey;
        lock (_services)
        {
            knownKey = _services.TryGetValue(app, out var known) && known.Key == key;
            if (knownKey) { service = known.Service; tabName = known.Tab; }
            else service = null;
        }
        // The page said where it is: no guessing between the open tabs.
        if (video?.Service is { } told) (service, tabName) = (told, video.Page.Length > 0 ? video.Page : null);
        else if (!knownKey)
        {
            // Looked up once per thing that plays: the browser tab that plays it (by its name), wherever it is.
            if (StreamingServices.IsBrowser(app)) tabName = BrowserTabs.Find(app, info)?.Name;
            service = StreamingServices.Detect(app, info, tabName);
            if (service != null) lock (_services) _services[app] = (key, service, tabName);
        }
        info = info with { Live = IsLive(app, info, service) };
        if (service == null) return info;
        // A browser that reports only the service's name ("Netflix", "(3) Disney+") is a sign the Chrome extension is
        // not loaded in that browser profile; anything else playing clears the sign.
        if (StreamingServices.IsBrowser(app))
            ChromeExtension.Report(video == null && !service.VideoSite && !service.Motorsport && info.Artist.Length == 0
                && service.TitleNames.Any(n => n.Equals(StreamingServices.WithoutCount(info.Title), StringComparison.OrdinalIgnoreCase)), info.Source);
        info = StreamingServices.Tidy(StreamingServices.FromTab(app, info, service, tabName), service) with { Service = service };
        // The episode's original name instead of the service's translation (Disney+ in Dutch: "Stagiaire in de
        // verbrandingsoven" -> "Intern in the Incinerator").
        if (G.OriginalTitles && G.EpisodeArt && info is { Season: { } sn, Episode: { } en } && info.Artist.Length > 0
            && EpisodeArt.OriginalName(info.Artist, sn, en) is { } original)
            info = info with { Title = original };
        // Football: both clubs' badges, once both names are known clubs (until then the service's own picture), and
        // the score below the clubs ("1-0", or the kick-off time before it starts).
        bool sport = !service.Motorsport && !service.VideoSite && G.EpisodeArt && info.Season == null;
        var match = sport ? Matches.Parse(info.Title, info.Artist, info.RawTitle) : null;
        // The site may report no match name at all (Prime Video's player menus), while its tab does: "Chelsea v Liverpool kijken".
        bool fromTab = false;
        string[] tabs = sport && match == null && StreamingServices.IsBrowser(app) && service.Id is "prime" or "viaplay" or "videoland" or "ziggo" or "espn" or "kpn" or "odido"
            ? BrowserTabs.ActivePages(app).Where(p => StreamingServices.ForUrl(p.Url) == service).Select(p => p.Title).ToArray() : Array.Empty<string>();
        if (tabs.Length > 0)
        {
            // Only believed once it is a real match: ESPN has it, or both names turned out to be clubs. A tab title
            // such as "TV kijken met Odido | Odido" names none.
            match = Matches.Parse(tabs);
            fromTab = match is { } t && (Matches.Score(t.Home, t.Away) != null || Matches.TryGet(t.Home, t.Away) != null);
            if (!fromTab) match = null;
        }
        // A programme that names only the competition ("NOS WK-kwalificatie Voetbal" on Odido): the national team's
        // match on now.
        if (sport && match == null && Matches.NationalMatch(new[] { info.Title, info.Artist, info.RawTitle }.Concat(tabs).ToArray()) is { } national)
        {
            match = national;
            fromTab = true;
        }
        // A programme named only after its league ("VriendenLoterij Eredivisie 26-27" on Odido): that league's one
        // match on now.
        if (sport && match == null && Matches.LeagueMatch(new[] { info.Title, info.Artist, info.RawTitle }.Concat(tabs).ToArray()) is { } league)
        {
            match = league;
            fromTab = true;
        }
        // Extra time, injury time, penalties: a TV guide (Ziggo GO, Odido) already names the next programme at the match's
        // planned end ("VriendenLoterij Eretribune", S8 E38). While ESPN still has that match live, it stays on the dial.
        if (match is { } seen) { lock (_lastMatch) _lastMatch[app] = (service.Id, seen.Home, seen.Away); }
        else if (!service.Motorsport && !service.VideoSite && G.EpisodeArt)
        {
            (string Service, string Home, string Away) last;
            bool had;
            lock (_lastMatch) had = _lastMatch.TryGetValue(app, out last);
            if (had && last.Service == service.Id && Matches.Overrunning(last.Home, last.Away))
            {
                match = (last.Home, last.Away);
                fromTab = true;
                info = info with { Season = null, Episode = null };
            }
            // Tuned in only after the guide moved on: the match that ran over into this programme.
            else if (info.Guide is { } guide && Matches.RanOverInto(guide) is { } ranOver)
            {
                match = ranOver;
                fromTab = true;
                info = info with { Season = null, Episode = null };
                lock (_lastMatch) _lastMatch[app] = (service.Id, ranOver.Home, ranOver.Away);
            }
            else if (had) lock (_lastMatch) _lastMatch.Remove(app);
        }
        // The same match reads the same on every service: ESPN's short names ("SC Cambuur" on Ziggo GO is "Cambuur").
        if (match is { } named) match = Matches.ShortNames(named.Home, named.Away);
        string sawTitle = info.Title, sawArtist = info.Artist;
        if (match is { } teams && (G.ShowScore ? Matches.Score(teams.Home, teams.Away) : null) is var score && (score != null || fromTab))
            // With a score the clubs go one above the other, each behind its goals ("1 Chelsea" / "0 Liverpool").
            info = System.Text.RegularExpressions.Regex.Match(score ?? "", @"^(\d+)-(\d+)$") is { Success: true } goals
                ? info with { Title = $"{goals.Groups[1].Value} {teams.Home}", Artist = $"{goals.Groups[2].Value} {teams.Away}",
                              Scoreboard = (goals.Groups[1].Value, teams.Home, goals.Groups[2].Value, teams.Away) }
                : info with { Title = $"{teams.Home} v {teams.Away}", Artist = score ?? "" };
        // For "Check score" in the settings: what was read and what came of it.
        if (sport || match != null)
            ScoreCheck.Saw(service.Name, sawTitle, sawArtist, match, info.Scoreboard is { } sb ? $"{sb.HomeGoals}-{sb.AwayGoals}" : null);
        if (match is { } m && Matches.TryGet(m.Home, m.Away) is { } badges)
            info = info with { Cover = badges.Cover, Backdrop = badges.Backdrop, BackdropDim = badges.BackdropDim, MatchArt = true };
        // Motorsport: the flag of the race weekend's country.
        else if (service.Motorsport && G.EpisodeArt && G.RaceFlag && info.Country is { } country && Flags.TryGet(country) is { } flag)
            info = info with { Cover = flag.Cover, Backdrop = flag.Backdrop, BackdropDim = flag.BackdropDim };
        // No picture from the service (Paramount+, …): the episode's still from TVmaze.
        else if (info.Cover == null && !service.Motorsport && G.EpisodeArt && !service.VideoSite
            && EpisodeArt.TryGet(info.Artist, info.Season, info.Episode, info.Title) is { } still)
            info = info with { Cover = still.Cover, Backdrop = still.Backdrop, BackdropDim = still.BackdropDim };
        return info;
    }

    private readonly BrowserVideos _videos = new();

    /// <summary>The browser video the dial shows when Windows' controls are for another one; null when they are for this one.</summary>
    private async Task<BrowserVideo?> OtherVideo(string app)
    {
        if (_media.GetValueOrDefault(app)?.Video is not { } video) return null;
        _videos.Hold(video);
        return video.Is(await MediaControl.TitleAsync(app)) ? null : video;
    }

    /// <summary>Play/pause, next or previous for what the dial shows; null when there is nothing.</summary>
    private async Task<string?> RunOn(string app, string action)
    {
        if (await OtherVideo(app) is not { } video) return await MediaControl.RunAsync(app, action);
        _videos.Act(video, action);
        return "";
    }

    /// <summary>An App Key's gesture: play/pause, next, previous, mute or fullscreen for its app. Its dials follow at once.</summary>
    private async Task KeyAppAction(string app, string action)
    {
        if (action == "fullscreen") { await ToggleFullscreen(app); return; }
        if (action == "sidevideo") { var playing = _media.GetValueOrDefault(app); if (StreamingServices.IsBrowser(app)) await OnWindow(() => ToggleSideVideo(app, playing)); return; }
        if (action == "mute")
        {
            var sessions = _audio.ForProcess(app).ToList();
            if (sessions.Count > 0) AudioSessions.SetMute(sessions, !AudioSessions.Muted(sessions));
        }
        else if (await RunOn(app, action) != null)
        {
            await Task.Delay(250);
            _media[app] = await FetchMedia(app);
        }
        foreach (var c in _contexts.Values.Where(c => c.Action == AppAction && Str(c, "app", "").Equals(app, StringComparison.OrdinalIgnoreCase)).ToList())
            await RenderDial(c);
        await _launcher.MediaChanged(app);
    }

    private async Task RunMedia(Ctx c, string action)
    {
        var process = IsMediaDial(c) ? DialApp(c) : DialGame(c)?.ExePath is { } exe ? Path.GetFileNameWithoutExtension(exe) : "";
        if (process.Length == 0) return;
        if (_media.GetValueOrDefault(process) is { Muted: true } muted)
        {
            // A muted race stream has no media session for play/pause: the Now Playing extension's own key
            // (Ctrl+Alt+Shift+K) pauses or plays it in its window.
            if (action == "playpause") await MutedStreamKey(c, process, muted, 0x4B);
            return;
        }
        var status = await RunOn(process, action);
        if (status != null && IsMediaDial(c) && MediaStyle(c) != "off")
        {
            // The media screen shows the result itself (play/pause icon, new title): refresh it right away.
            await Task.Delay(250);
            _media[process] = await FetchMedia(process);
            if (_media[process] != null) { await RenderDial(c); return; }
        }
        await ShowOverlay(c, status ?? "No media");
    }

    private static void Launch(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = File.Exists(target) ? Path.GetDirectoryName(target) ?? "" : "" }); }
        catch (Exception e) { SettingsStore.Log("launch: " + e.Message); }
    }

    private string? LastGameTarget() => G.LastGameId == null ? null : LaunchTarget(G.LastGameId, G.LastGameExe);

    private string? LaunchTarget(string id, string? exe)
    {
        if (id.StartsWith("steam:")) return "steam://rungameid/" + id[6..];
        if (id.StartsWith("epic:")) return _library.EpicLaunchTarget(id);
        if (id == GameLibrary.Minecraft.Id) return GameLibrary.Minecraft.IconExe;
        if (id == GameLibrary.MinecraftJava.Id) return GameLibrary.MinecraftJava.IconExe;
        return exe;
    }

    private async Task ToggleWindow(Ctx c)
    {
        if (c.Action == AppAction) { ToggleApp(c); return; }
        if (DialGame(c) is { } game)
        {
            if (WindowControl.IsForeground(game)) WindowControl.Minimize(game.Window);
            else WindowControl.Activate(game.Window);
            return;
        }
        var target = FixedEntry(c) is { } fixedGame ? LaunchTarget(fixedGame.Id, fixedGame.ExactExe ?? GameLibrary.GuessExe(fixedGame)) : LastGameTarget();
        if (target != null) Launch(target);
        else await ShowOverlay(c, "No game yet");
    }

    private Task CloseTarget(Ctx c)
    {
        if (c.Action == GameAction)
        {
            if (DialGame(c) is { } game) WindowControl.CloseWindows(game.Pids);
            return Task.CompletedTask;
        }
        var app = Str(c, "app", "");
        if (app.Length == 0) return Task.CompletedTask;
        if (WindowControl.FindApp(app) is { } window) WindowControl.CloseWindows(window.Pids);

        // Apps such as Discord keep running in the tray once their window is gone.
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000);
            if (WindowControl.FindApp(app) != null) return; // a window remains, for example a save prompt
            foreach (var p in Native.AppProcesses(app))
                try { p.Kill(); } catch (Exception e) { SettingsStore.Log("close: " + e.Message); } finally { p.Dispose(); }
        });
        return Task.CompletedTask;
    }

    private string? FavoriteKey(Ctx c)
    {
        if (c.Action == GameAction) return FixedId(c) is { Length: > 0 } id ? id : GameList(c).Count > 0 ? DialGame(c)?.Entry.Id ?? FixedEntry(c)?.Id : _game?.Entry.Id;
        var app = Str(c, "app", "");
        return app.Length > 0 ? "app:" + app.ToLowerInvariant() : null;
    }

    private async Task GoToFavorite(Ctx c)
    {
        var key = FavoriteKey(c);
        if (key == null || !G.Favorites.TryGetValue(key, out var favorite)) { await ShowOverlay(c, "No favorite"); return; }
        var sessions = SessionsFor(c);
        if (sessions.Count == 0) return;
        AudioSessions.SetVolume(sessions, favorite);
        RememberVolume(c, favorite);
        await RenderDial(c);
    }

    private void ReloadLibrary()
    {
        _library.Reload();
        _libraryLoaded = DateTime.UtcNow;
    }

    /// <summary>
    /// "Lower Spotify while gaming" moved to the Spotify plugin. Spotify may still be lowered from before that
    /// update: put it back once at its normal volume.
    /// </summary>
    private void RestoreOldDuck()
    {
        if (G.DuckRestore == null) return;
        var spotify = _audio.ForProcess("spotify").ToList();
        if (spotify.Count == 0) return;
        AudioSessions.SetVolume(spotify, G.DuckRestore.Value);
        G.DuckRestore = null;
        SettingsStore.MarkDirty();
    }

    private async Task HandleAsync(JsonObject m)
    {
        var ev = m["event"]?.GetValue<string>();
        var id = m["context"]?.GetValue<string>();
        var action = m["action"]?.GetValue<string>();
        var payload = m["payload"] as JsonObject;

        if (ev == "willAppear" && id != null) _devices[id] = (string?)m["device"] ?? "";
        else if (ev == "willDisappear" && id != null) _devices.Remove(id);
        if (ev != null && id != null && IsSeriesPart(action))
        {
            await OnSeriesPart(ev, id, action!, m);
            return;
        }

        if (ev != null && id != null && action == SeekAction)
        {
            await OnSeek(ev, id, m);
            return;
        }

        if (ev != null && id != null && LauncherKeys.Handles(action))
        {
            await _launcher.Handle(ev, id, action!, payload, m);
            return;
        }

        if (ev != null && id != null && _contexts.GetValueOrDefault(id) is { Series: true } lent)
        {
            if (ev is "dialRotate" or "dialDown" or "dialUp" or "touchTap" or "stackCancel") { await _watch.Handle(ev, id, WatchKeys.DialAction, payload); return; }
            if (ev is "willAppear" or "willDisappear") _watch.Return(id);
            else if (ev == "didReceiveSettings") LeaveSeries(lent); // drawn again with the new settings
        }

        if (ev != null && id != null && WatchKeys.Handles(action))
        {
            if (ev is "dialRotate" or "dialDown" or "dialUp" or "touchTap" or "stackCancel" && _contexts.GetValueOrDefault(id) is { Guest: true }) { }
            else
            {
                if (ev is "willAppear" or "willDisappear") _contexts.Remove(id);
                await _watch.Handle(ev, id, action!, payload);
                await FollowWatch();
                if (ev == "willAppear") await _watch.Appeared(id);
                return;
            }
        }

        if (ev == "willAppear" && id != null && action != null)
        {
            var c = new Ctx
            {
                Id = id, Action = action, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(),
                Encoder = payload?["controller"]?.GetValue<string>() == "Encoder",
                Column = payload?["coordinates"]?["column"] is JsonValue col && col.TryGetValue<int>(out var cn) ? cn : 0,
            };
            _contexts[id] = c;
            if (UpgradeSettings(c) | DialSize.EnsureId(c.Settings) | (c.Encoder && TakeLook(c)))
                await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
            await RenderAsync(c);
            return;
        }
        if (ev == "willDisappear" && id != null) { _contexts.Remove(id); return; }

        if (id == null || !_contexts.TryGetValue(id, out var ctx)) return;

        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (UpgradeSettings(ctx) | DialSize.EnsureId(ctx.Settings))
                    await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = ctx.Id, ["payload"] = ctx.Settings.DeepClone() });
                await RenderAsync(ctx);
                break;
            case "dialRotate":
                await OnRotate(ctx, payload!["ticks"]!.GetValue<int>(), payload["pressed"]?.GetValue<bool>() ?? false);
                break;
            case "dialDown":
                OnDialDown(ctx);
                break;
            case "dialUp":
                await OnDialUp(ctx);
                break;
            case "stackCancel":
                // In a Hold Dial Stack: this press became the hold that goes to the next dial.
                ctx.HoldTimer?.Cancel(); ctx.HoldTimer = null;
                ctx.ClickTimer?.Cancel(); ctx.ClickTimer = null; ctx.Clicks = 0;
                ctx.TapTimer?.Cancel(); ctx.TapTimer = null;
                break;
            case "keyDown":
                OnDialDown(ctx);
                break;
            case "keyUp":
                await OnDialUp(ctx);
                break;
            case "touchTap":
                bool second = ctx.TapTimer != null; // a first tap still waits for this one
                ctx.TapTimer?.Cancel(); ctx.TapTimer = null;
                // The screen has its own gestures, or ("dial", the default) does what pressing the dial does.
                if (ShelfMode(ctx)) { if (payload?["hold"]?.GetValue<bool>() != true) await ShelfTap(ctx, payload); }
                else if (payload?["hold"]?.GetValue<bool>() == true)
                    await Perform(ctx, Gesture(ctx, "touchHoldAction") is var th && th != "dial" ? th : Gesture(ctx, "holdAction"));
                else if (AppsMode(ctx) && Gesture(ctx, "tapAction") != "spread") await OnClick(ctx);
                else if (Gesture(ctx, "doubleTapAction") is var twice && twice == "none") await Tap(ctx, payload, false);
                else if (second) await Perform(ctx, twice);
                else
                {
                    // Only with a double tap chosen does a single one wait to see whether another follows.
                    var cts = ctx.TapTimer = new CancellationTokenSource();
                    Schedule(ctx, cts, 300, () => { ctx.TapTimer = null; return Tap(ctx, payload, true); });
                }
                break;
            case "propertyInspectorDidAppear":
                _piContext = ctx.Id;
                if (IsSystem(ctx)) SystemAudio.Forget(); // the settings show the names Windows has now
                await SendPi(ctx);
                break;
            case "propertyInspectorDidDisappear":
                if (_piContext == ctx.Id) _piContext = null;
                break;
            case "sendToPlugin":
                await OnPiMessage(ctx, payload ?? new());
                break;
        }
    }

    /// <summary>One tap on the screen. <paramref name="alone"/>: it already waited for a second one, so "Same as the dial"
    /// is a single click at once, without waiting for a double-click as well.</summary>
    private async Task Tap(Ctx c, JsonObject? payload, bool alone)
    {
        if (AppsMode(c) && Gesture(c, "tapAction") != "spread") await OnClick(c); // the row of apps came up while it waited
        else if (await SystemSplitTap(c, payload)) { }
        else if (Gesture(c, "tapAction") is var tap && tap != "dial") await Perform(c, tap);
        else if (alone && !AppClosed(c) && !GameClosed(c)) await Perform(c, Gesture(c, "singleAction"));
        else await OnClick(c);
    }

    private static string Str(Ctx c, string key, string fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;

    private static int Step(Ctx c) => int.TryParse(Str(c, "step", "5"), out var s) ? s : 5;

    private List<Session> SessionsFor(Ctx c)
    {
        if (c.Action == GameAction) return DialGame(c) is { } game ? _audio.ForGame(game).ToList() : new();
        var app = Str(c, "app", "");
        return app.Length > 0 ? _audio.ForProcess(app).ToList() : new();
    }

    private async Task OnRotate(Ctx c, int ticks, bool pressed)
    {
        if (pressed)
        {
            c.RotatedWhilePressed = true;
            c.HoldTimer?.Cancel();
            c.HoldTimer = null;
            if (c.Overlay == Closing) c.Overlay = null;
        }

        if (IsVolumeSystem(c)) { await RotateSystem(c, ticks, pressed); return; }
        if (ShelfMode(c)) { await ShelfTurn(c, ticks); return; }
        bool apps = AppsMode(c);
        if (apps && !pressed) { await TurnApps(c, ticks); return; }

        if (pressed && !apps && MediaFor(c) is { CanSeek: true, HasTimeline: true } playing)
        {
            await Seek(c, playing, ticks);
            return;
        }

        if (pressed && c.Action == GameAction && G.Balance)
        {
            await OnBalance(c, ticks);
            return;
        }

        var sessions = SessionsFor(c);
        if (sessions.Count == 0)
        {
            // Nothing playing yet: choose the level the app's audio will start at.
            if (c.Action != AppAction || Str(c, "app", "") is not { Length: > 0 } quietApp) return;
            var preset = Math.Clamp(G.AppVolumes.GetValueOrDefault(quietApp, 1f) + ticks * Step(c) / 100f, 0f, 1f);
            G.AppVolumes[quietApp] = MathF.Round(preset * 100f) / 100f;
            SettingsStore.MarkDirty();
            if (apps) c.VolumeUntil = DateTime.UtcNow + VolumeShown;
            await RenderDial(c);
            return;
        }
        var v = Math.Clamp((AudioSessions.Volume(sessions) ?? 1f) + ticks * Step(c) / 100f, 0f, 1f);
        v = MathF.Round(v * 100f) / 100f;
        AudioSessions.SetVolume(sessions, v);
        if (AudioSessions.Muted(sessions) && ticks > 0) AudioSessions.SetMute(sessions, false);
        RememberVolume(c, v);
        if (c.Action == AppAction && Str(c, "app", "") is { Length: > 0 } turnedApp) { G.AppVolumes[turnedApp] = v; SettingsStore.MarkDirty(); }
        ShowVolumeBriefly(c);
        if (apps) c.VolumeUntil = DateTime.UtcNow + VolumeShown;
        await RenderDial(c);
    }

    private async Task OnBalance(Ctx c, int ticks)
    {
        var game = SessionsFor(c);
        var discord = _audio.ForProcess("discord").ToList();
        if (game.Count == 0) return;
        if (discord.Count == 0) { await ShowOverlay(c, "No Discord"); return; }

        float delta = ticks * Step(c) / 100f;
        var gv = Math.Clamp((AudioSessions.Volume(game) ?? 1f) + delta, 0f, 1f);
        var dv = Math.Clamp((AudioSessions.Volume(discord) ?? 1f) - delta, 0f, 1f);
        AudioSessions.SetVolume(game, gv);
        AudioSessions.SetVolume(discord, dv);
        RememberVolume(c, gv);
        await ShowOverlay(c, $"G{Math.Round(gv * 100)} · D{Math.Round(dv * 100)}");
    }

    private async Task ShowOverlay(Ctx c, string text)
    {
        c.Overlay = text;
        c.OverlayUntil = DateTime.UtcNow.AddMilliseconds(1500);
        await RenderDial(c);
        _ = Task.Delay(1600).ContinueWith(_ => WithGate(() =>
            _contexts.ContainsKey(c.Id) && DateTime.UtcNow >= c.OverlayUntil ? RenderDial(c) : Task.CompletedTask));
    }

    /// <summary>
    /// Sends one of the Now Playing extension's keys (Ctrl+Alt+Shift+M = sound on/off, +K = pause/play) to the window
    /// of a muted race stream. A key press counts as you using the page, so Chrome allows its sound; once it plays
    /// with sound, Chrome reports it to Windows and the dial controls it as usual.
    /// </summary>
    private async Task MutedStreamKey(Ctx c, string process, MediaInfo muted, byte key)
    {
        if (muted.Window == IntPtr.Zero) return;
        WindowControl.Activate(muted.Window);
        await Task.Delay(150);
        if (Native.GetForegroundWindow() != muted.Window) return; // never send keys to another window
        Native.Chord(0x11, 0x12, 0x10, key);
        await Task.Delay(700);
        _media[process] = await FetchMedia(process);
        if (c.Action == AppAction) await RenderDial(c);
    }

    private async Task ToggleMute(Ctx c)
    {
        if (IsSystem(c)) { await ToggleSystemMute(c); return; }
        var app = c.Action == AppAction ? Str(c, "app", "") : "";
        if (app.Length > 0 && _media.GetValueOrDefault(app) is { Muted: true } muted)
        {
            await MutedStreamKey(c, app, muted, 0x4D); // the player itself is muted, not the app: sound on there
            return;
        }
        var sessions = SessionsFor(c);
        if (sessions.Count == 0) return;
        AudioSessions.SetMute(sessions, !AudioSessions.Muted(sessions));
        ShowVolumeBriefly(c);
        await RenderDial(c);
    }

    private async Task RenderAllAsync()
    {
        foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
    }

    private Task RenderAsync(Ctx c) => RenderDial(c);

    private string DisplayName(RunningGame g) => DisplayName(g.Entry);

    private static string DisplayName(GameEntry e)
    {
        var custom = G.Overrides.GetValueOrDefault(e.Id)?.Name;
        return string.IsNullOrWhiteSpace(custom) ? e.Name : custom;
    }

    /// <summary>Draws a dial, then its color ring (Look → Color ring) over whatever look it has.</summary>
    private async Task RenderDial(Ctx c)
    {
        if (c.Guest && MediaFor(c) == null) return; // FollowWatch gives the dial back
        if (c.Series && SeriesStay(c)) return;
        if (c.Encoder && c.Preview == null && BoldDial.On(c.Id, c.Settings))
        {
            if (!_contexts.ContainsKey(c.Id)) return;
            (c.Layout, c.LastJson, c.ArtId, c.RingSent, c.RingLayout) = (null, null, null, null, null); c.MediaSent.Clear(); // for when it gets its own look back
            BoldDial.Show(c.Id, c.Settings, SendAsync, BoldOf(c));
            return;
        }
        await RenderDialLook(c);
        if (!_contexts.ContainsKey(c.Id) && c.Preview == null) return;
        await SendRing(c);
    }

    /// <summary>
    /// The color ring: a layout item over the whole dial, in the color of the app or of what plays (Spotify green,
    /// Netflix red, …), your own color, or none. Side by side and Tiles draw one ring per tile in their picture instead.
    /// </summary>
    private async Task SendRing(Ctx c)
    {
        if (c.Layout is null or "layouts/device-split.json" or "layouts/device-tiles.json") return;
        var (color, opacity) = RingFor(c);
        var value = PanelArt.Ring(color, InPanel(c), opacity);
        if (c.RingLayout == c.Layout && c.RingSent == value) return;
        c.RingLayout = c.Layout; c.RingSent = value;
        await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject { ["ring"] = value } });
    }

    private const string SpotifyRing = "#1DB954";

    /// <summary>The ring's color and strength for a dial: what plays, else the app's (or game's) own color; System Volume
    /// without anything playing: white. A closed app: 40%.</summary>
    private (string? Color, float Opacity) RingFor(Ctx c)
    {
        var setting = Str(c, PanelArt.RingKey, "app");
        if (setting == "off") return (null, 1);
        if (AppsMode(c)) return (null, 1); // part of the row itself, as its color fades (RowMotion)
        string? app = IsSystem(c) ? DialApp(c) : c.Action == AppAction ? Str(c, "app", "") : null;
        string? appColor = null;
        if (MediaFor(c) is { } m && app is { Length: > 0 })
            // A service without a colour of its own (Odido, Apple TV) is white like its text and timeline, not the
            // browser's colour (Chrome's yellow).
            appColor = app.Equals("spotify", StringComparison.OrdinalIgnoreCase) && m.Service == null ? SpotifyRing
                : AppIdentity(app, m).Color ?? (m.Service != null ? "#FFFFFF" : null);
        if (appColor == null)
        {
            if (IsSystem(c)) appColor = "#FFFFFF";
            else if (c.Action == AppAction && app is { Length: > 0 })
            {
                if (app.Equals("spotify", StringComparison.OrdinalIgnoreCase)) appColor = SpotifyRing;
                else
                {
                    var exe = _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app);
                    appColor = _art.ForExe("app:" + app.ToLowerInvariant(), exe)?.Accent;
                }
            }
            // Game Volume: the game's own color while it runs, white while no game runs.
            else if (c.Action == GameAction) appColor = DialGame(c) is { } game ? _art.ForGame(game).Accent : "#FFFFFF";
        }
        return (PanelArt.RingColor(setting, appColor), !IsSystem(c) && AppClosed(c) ? 0.4f : 1f);
    }

    /// <summary>The look itself, without the ring.</summary>
    private async Task RenderDialLook(Ctx c)
    {
        if (!_contexts.ContainsKey(c.Id) && c.Preview == null) return;
        if (IsSystem(c)) { await RenderSystem(c); return; }
        if (AppsMode(c)) { await RenderApps(c); return; }
        if (AppClosed(c)) { await RenderClosed(c); return; }
        if (MediaFor(c) is { } media) { await RenderMedia(c, media); return; }
        if (c.Action == AppAction && IdleStyle(c) != "classic" && Str(c, "app", "").Length > 0) { await RenderIdle(c); return; }
        if (ShelfMode(c)) { await RenderShelf(c); return; }
        c.ShelfShown = false;
        if (c.Action == GameAction && GameStyle(c) != "classic") { await RenderGame(c); return; }
        string title, value;
        int bar;
        string titleColor = Standard, barColor = Standard;
        Art art;
        bool themed = Str(c, "theme", "standard") == "game";

        if (c.Action == GameAction)
        {
            var game = DialGame(c);
            var fixedGame = FixedEntry(c);
            if (game != null)
            {
                art = _art.ForGame(game);
                title = DisplayName(game);
                (value, bar, barColor) = VolumeText(SessionsFor(c), themed ? art.Accent : Standard);
            }
            else if (fixedGame != null)
            {
                // The chosen game is closed: show it dimmed, so the dial still says which game it belongs to.
                art = _art.ForGame(new RunningGame
                {
                    Entry = fixedGame, Window = IntPtr.Zero, ExePath = fixedGame.ExactExe ?? GameLibrary.GuessExe(fixedGame), Pids = new(), Started = DateTime.Now,
                });
                (title, value, bar, titleColor) = (DisplayName(fixedGame), "", 0, Dim);
            }
            else
            {
                (title, value, bar, titleColor, art) = ("No game", "", 0, Dim, _art.NoGame);
            }
        }
        else
        {
            var app = Str(c, "app", "");
            var sessions = SessionsFor(c);
            var exe = _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app);
            art = (app.Length > 0 ? _art.ForExe("app:" + app.ToLowerInvariant(), exe) : null) ?? _art.NoGame;
            if (app.Length == 0) (title, value, bar, titleColor) = ("Choose an app", "", 0, Dim);
            else
            {
                title = AppName(app, exe);
                if (sessions.Count == 0) { (value, bar) = ("", 0); titleColor = Dim; }
                else (value, bar, barColor) = VolumeText(sessions, themed ? art.Accent : Standard);
            }
        }

        // "No game" and "Choose an app" are status messages, so a custom title never hides them.
        bool hasTarget = c.Action == GameAction ? DialGame(c) != null || FixedEntry(c) != null : Str(c, "app", "").Length > 0;
        if (hasTarget && Str(c, "titleMode", "app") == "custom")
        {
            var custom = Str(c, "customTitle", "").Trim();
            if (custom.Length > 0) title = custom;
        }

        if (c.Overlay != null)
        {
            if (DateTime.UtcNow < c.OverlayUntil) value = c.Overlay; else c.Overlay = null;
        }

        var background = Str(c, "display", "icon") == "background";
        var layout = background ? "layouts/background.json" : "layouts/icon.json";
        if (c.Layout != layout)
        {
            c.Layout = layout; c.ArtId = null; c.LastJson = null;
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }

        var payload = new JsonObject
        {
            ["title"] = new JsonObject { ["value"] = title, ["color"] = titleColor },
            ["value"] = new JsonObject { ["value"] = value, ["color"] = Standard },
            ["indicator"] = new JsonObject { ["value"] = bar, ["bar_fill_c"] = barColor },
        };
        bool panelArt = InPanel(c);
        var artId = art.Id + (panelArt ? "|panel" : "");
        var state = payload.ToJsonString() + artId;
        if (state == c.LastJson) return;
        c.LastJson = state;
        if (c.ArtId != artId)
        {
            c.ArtId = artId;
            if (background) payload["background"] = panelArt ? PanelArt.Cut(art.BackgroundUrl, FullScreen, PluginDir) : art.BackgroundUrl;
            else { payload["icon"] = art.IconUrl; payload["base"] = Base(c); }
        }
        await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private static (string, int, string) VolumeText(List<Session> sessions, string color)
    {
        if (sessions.Count == 0) return ("—", 0, color);
        int pct = (int)Math.Round((AudioSessions.Volume(sessions) ?? 0f) * 100f);
        return AudioSessions.Muted(sessions) ? ("Mute", pct, MutedBar) : ($"{pct}%", pct, color);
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

    private async Task OnPiMessage(Ctx c, JsonObject p)
    {
        if (p["openExtension"] != null) { ChromeExtension.OpenFolder(); return; }
        if (p["gameIcons"] != null) { await SendGameIcons(c); return; }
        if (p["openSites"] != null) { await SendOpenSites(c); return; }
        if (p["checkScore"] != null)
        {
            var lines = await ScoreCheck.RunAsync();
            var report = ScoreCheck.Text(lines, ScoreCheck.Version());
            SettingsStore.Log("score check:\n" + report);
            await SendAsync(new JsonObject
            {
                ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
                ["payload"] = new JsonObject
                {
                    ["scoreCheck"] = new JsonArray(lines.Select(l => (JsonNode)new JsonObject
                    {
                        ["ok"] = l.Ok, ["label"] = l.Label, ["detail"] = l.Detail,
                    }).ToArray()),
                    ["scoreReport"] = report,
                },
            });
            return;
        }
        if (p["lookPreview"] is JsonObject draft)
        {
            await SendAsync(new JsonObject
            {
                ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
                ["payload"] = new JsonObject { ["lookPreviews"] = await LookPreviews(c, draft) },
            });
            return;
        }
        if (p["iconLib"] != null)
        {
            await SendAsync(new JsonObject
            {
                ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
                ["payload"] = new JsonObject { ["iconLibrary"] = ArtworkService.IconLibrary() },
            });
            return;
        }
        bool perAction = p["reset"]?.GetValue<string>() is { } part && ResetPart(c.Settings, part), library = false, artChanged = false;
        var editId = p["editId"]?.GetValue<string>() ?? _game?.Entry.Id;
        foreach (var (key, node) in p.ToList())
        {
            if (node is not JsonValue v) continue;
            switch (key)
            {
                case "reset": break;
                case DialSize.AllKey: DialSize.SetAll((string?)v ?? "panel", (string?)p[DialSize.ScopeKey], c.Settings, SharedLook(c, p["look"] as JsonObject)); perAction = true; break;
                case DialSize.ScopeKey: break; // every dial re-renders on the next tick
                case "ring" or "display" or "theme" or "step" or "seekStep" or "app" or "gameId" or "gameList" or "noGame" or "mediaStyle" or "idleStyle" or "idleBefore" or "appTiles" or "gameStyle" or "systemStyle" or "pictureLayout" or "glow" or "glowLevel" or "accentPlay" or "accentTimeline" or "accentLogo" or "titleMode" or "customTitle" or "singleAction" or "doubleAction" or "tripleAction" or "holdAction" or "tapAction" or "doubleTapAction" or "touchHoldAction"
                    or "device" or "target" or "featureMedia" or "featureSwitch" or "featureLimit" or "featurePreset" or "featureMic"
                    or "showAdapter" or "keyStyle" or "keyName" or "presetLevel" or "switchDevices" or DialSize.Key or DialSize.AtKey:
                    c.Settings[key] = node.DeepClone();
                    perAction = true;
                    break;
                case "piLog": SettingsStore.Log("pi file: " + v); break;
                case "limit": SetLimit(c, v.ToString()); break;
                case "deviceLabel" or "deviceKind" or "deviceIcon" or "deviceLogo" when p["renameId"]?.GetValue<string>() is { Length: > 0 } labelId:
                    SetDevice(labelId, key, v.GetValue<string>());
                    foreach (var x in _contexts.Values) { x.KeyHash = null; x.MediaSent.Clear(); }
                    break;
                case "startFavorite": G.StartOnFavorite = v.GetValue<bool>(); break;
                case "favorite":
                    if (FavoriteKey(c) is { } favKey)
                    {
                        if (int.TryParse(v.ToString(), out int percent)) G.Favorites[favKey] = Math.Clamp(percent, 0, 100) / 100f;
                        else G.Favorites.Remove(favKey);
                    }
                    break;
                case "favoriteCurrent":
                    if (FavoriteKey(c) is { } curKey && AudioSessions.Volume(SessionsFor(c)) is { } now) G.Favorites[curKey] = now;
                    break;
                case "rememberVolume": G.RememberVolume = v.GetValue<bool>(); break;
                case "balance": G.Balance = v.GetValue<bool>(); break;
                case "episodeArt": G.EpisodeArt = v.GetValue<bool>(); break;
                case "originalTitles": G.OriginalTitles = v.GetValue<bool>(); break;
                case "episodeNumber": G.EpisodeNumber = v.GetValue<bool>(); break;
                case "showScore": G.ShowScore = v.GetValue<bool>(); break;
                case "scoreColor": G.ScoreColor = v.GetValue<bool>(); break;
                case "teamColors": G.TeamColors = v.GetValue<bool>(); break;
                case "raceFlag": G.RaceFlag = v.GetValue<bool>(); break;
                case "seriesColors": G.SeriesColors = v.GetValue<bool>(); break;
                case "mutedRaces": G.MutedRaces = v.GetValue<bool>(); break;
                case "customName" when editId != null:
                    Override(editId).Name = v.GetValue<string>();
                    break;
                case "customImage" when editId != null:
                    var image = v.GetValue<string>();
                    Override(editId).Image = image.Length > 0 ? SettingsStore.KeepLogo(editId, image) : null;
                    _art.Invalidate(editId);
                    artChanged = true;
                    break;
                case "hidden" when editId != null:
                    if (v.GetValue<bool>()) G.HiddenGames.Add(editId); else G.HiddenGames.Remove(editId);
                    break;
                case "removeGame":
                    G.CustomGames.RemoveAll(g => g.Exe.Equals(v.GetValue<string>(), StringComparison.OrdinalIgnoreCase));
                    library = true;
                    break;
            }
        }
        if (p["addExe"] is JsonValue exe && p["addName"] is JsonValue name)
        {
            var e = exe.GetValue<string>();
            var n = name.GetValue<string>().Trim();
            if (e.Length > 0 && n.Length > 0)
            {
                G.CustomGames.RemoveAll(g => g.Exe.Equals(e, StringComparison.OrdinalIgnoreCase));
                G.CustomGames.Add(new CustomGame { Exe = e, Name = n });
                library = true;
            }
        }

        // Choosing My games: a tap on the screen steps through the list, unless the touch screen or a press already does something else.
        if (p["gameId"]?.GetValue<string>() == ListChoice && Gesture(c, "tapAction") == "dial"
            && !new[] { "singleAction", "doubleAction", "tripleAction", "holdAction", "doubleTapAction", "touchHoldAction" }.Any(g => Gesture(c, g) == "nextgame"))
            c.Settings["tapAction"] = "nextgame";
        if (library) ReloadLibrary();
        if (p.Count > 0) SettingsStore.MarkDirty();
        if (perAction)
            await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });

        if (artChanged) foreach (var x in _contexts.Values) { x.ArtId = null; x.KeyHash = null; x.LastJson = null; }
        c.LastJson = null; c.KeyHash = null;
        if (perAction && c.Series) LeaveSeries(c);
        await RenderAllAsync();
        await SendPi(c);
    }

    private GameOverride Override(string id)
    {
        if (!G.Overrides.TryGetValue(id, out var o)) G.Overrides[id] = o = new GameOverride();
        SettingsStore.TouchOverride(id);
        return o;
    }

    private async Task SendPi(Ctx c)
    {
        if (IsSystem(c)) { await SendSystemPi(c); return; }
        var apps = new JsonArray();
        var appNames = new SortedSet<string>(_knownAppExe.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var a in appNames) apps.Add(a);
        var library = new JsonArray();
        foreach (var e in _library.Entries.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            var o = G.Overrides.GetValueOrDefault(e.Id);
            library.Add(new JsonObject
            {
                // A game installed more than once says which one: "Minecraft (Lunar Client)".
                ["id"] = e.Id, ["name"] = e.Edition == null ? e.Name : $"{e.Name} ({e.Edition})",
                ["customName"] = o?.Name ?? "", ["customImage"] = o?.Image ?? "",
                ["hidden"] = G.HiddenGames.Contains(e.Id),
                ["exe"] = e.ExactExe,
            });
        }

        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
            ["payload"] = new JsonObject
            {
                ["display"] = Str(c, "display", "icon"),
                [PanelArt.SettingKey] = InPanel(c) ? "panel" : "full",
                ["mediaStyle"] = MediaStyle(c),
                ["idleStyle"] = IdleStyle(c),
                ["idleBefore"] = Str(c, "idleBefore", ""),
                ["tiles"] = TilesForPi(c),
                ["browser"] = StreamingServices.IsBrowser(Str(c, "app", "")),
                ["gameStyle"] = GameStyle(c),
                ["glow"] = Str(c, PictureArt.GlowKey, "white"),
                [PanelArt.RingKey] = Str(c, PanelArt.RingKey, "app"),
                ["accentPlay"] = Indicators(c).Play,
                ["accentTimeline"] = Indicators(c).Timeline,
                ["accentLogo"] = Indicators(c).Logo,
                ["theme"] = Str(c, "theme", "standard"),
                ["step"] = Str(c, "step", "5"),
                ["seekStep"] = SeekStep(c).ToString(),
                ["singleAction"] = Gesture(c, "singleAction"),
                ["doubleAction"] = Gesture(c, "doubleAction"),
                ["tripleAction"] = Gesture(c, "tripleAction"),
                ["holdAction"] = Gesture(c, "holdAction"),
                ["tapAction"] = Gesture(c, "tapAction"),
                ["doubleTapAction"] = Gesture(c, "doubleTapAction"),
                ["touchHoldAction"] = Gesture(c, "touchHoldAction"),
                ["startFavorite"] = G.StartOnFavorite,
                ["favorite"] = FavoriteKey(c) is { } fav && G.Favorites.TryGetValue(fav, out var favValue) ? (int)Math.Round(favValue * 100) : null,
                ["gameId"] = Str(c, "gameId", ""),
                ["gameList"] = Str(c, "gameList", ""),
                ["noGame"] = Str(c, NoGameKey, "list"),
                ["favoriteFor"] = c.Action == GameAction ? (DialGame(c) is { } dialGame ? DisplayName(dialGame) : FixedEntry(c) is { } fixedGame ? DisplayName(fixedGame) : null) : (Str(c, "app", "") is { Length: > 0 } dialApp ? AppName(dialApp, _knownAppExe.GetValueOrDefault(dialApp) ?? G.AppExes.GetValueOrDefault(dialApp)) : null),
                ["titleMode"] = Str(c, "titleMode", "app"),
                ["customTitle"] = Str(c, "customTitle", ""),
                ["app"] = Str(c, "app", ""),
                ["rememberVolume"] = G.RememberVolume,
                ["balance"] = G.Balance,
                ["episodeArt"] = G.EpisodeArt,
                ["originalTitles"] = G.OriginalTitles,
                ["episodeNumber"] = G.EpisodeNumber,
                ["showScore"] = G.ShowScore,
                ["scoreColor"] = G.ScoreColor,
                ["teamColors"] = G.TeamColors,
                ["raceFlag"] = G.RaceFlag,
                ["seriesColors"] = G.SeriesColors,
                ["mutedRaces"] = G.MutedRaces,
                ["extensionFolder"] = ChromeExtension.Folder,
                ["extensionNeeded"] = ChromeExtension.NeedsLoading,
                ["currentId"] = _game?.Entry.Id,
                ["apps"] = apps,
                ["library"] = library,
            },
        });
    }
}
