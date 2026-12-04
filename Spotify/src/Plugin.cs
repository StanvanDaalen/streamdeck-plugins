using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Windows.Media;

namespace StanSpotify;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public JsonObject Settings { get; set; } = new();
    public readonly Dictionary<string, string> Sent = new();

    // Press detection
    public bool Pressed, HoldFired, Turned;
    public DateTime PressedAt = DateTime.MinValue;
    public int Count, Seq;
    public DateTime LastUp = DateTime.MinValue;

    // Screen taps (double tap waits a moment for a second tap)
    public int Taps, TapSeq;

    public DateTime VolumeUntil = DateTime.MinValue;

    // Hold + turn = seek: the screen shows where the track will be right away.
    public TimeSpan SeekTarget;
    public DateTime SeekUntil = DateTime.MinValue;

    public string? Layout;
}

internal sealed class Plugin
{
    private const string PlayerAction = "com.stan.spotify.player";
    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(360);
    private static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan VolumeShown = TimeSpan.FromMilliseconds(1500);
    /// <summary>Nobody holds the dial this long; a press without a release after this is a missed dialUp.</summary>
    private static readonly TimeSpan StuckPress = TimeSpan.FromSeconds(20);

    public static readonly Dictionary<string, string> Defaults = new()
    {
        ["press1"] = "playPause",
        ["press2"] = "next",
        ["press3"] = "previous",
        ["pressHold"] = "window",
        ["pressClickHold"] = "none",
        ["touch"] = "repeat",
        ["touch2"] = "none",
        ["touchHold"] = "like",
    };

    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly SpotifyMedia _media = new();
    private DateTime _lastSkip = DateTime.MinValue;
    private readonly GameDuck _duck = new();
    /// <summary>Plugin-wide "Lower Spotify while gaming" (off by default); null until Stream Deck sent the global settings.</summary>
    private JsonObject? _global;

    // Spotify account (optional, "Spotify account" switch in the settings)
    private readonly SpotifyApi _api = new();
    private string? _piContext;
    private string _likedKey = "";
    private string? _likedUri;
    private bool? _liked;
    private DateTime _likedAt = DateTime.MinValue;
    private bool _likedBusy;
    private static readonly TimeSpan LikedRecheck = TimeSpan.FromSeconds(20);

    public Plugin(int port, string uuid, string register) { _port = port; _uuid = uuid; _register = register; }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        await SendAsync(new JsonObject { ["event"] = "getGlobalSettings", ["context"] = _uuid });
        _ = Task.Run(TickLoop);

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
            await WithGate(() => HandleAsync(JsonNode.Parse(text)!.AsObject()));
        }
    }

    private async Task WithGate(Func<Task> f)
    {
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(10)))
        {
            Log.Write("gate busy for 10 s, skipped one event");
            return;
        }
        try { await f(); }
        catch (Exception e) { Log.Write("error: " + e); }
        finally { _gate.Release(); }
    }

    private async Task SendAsync(JsonObject msg)
    {
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    private async Task TickLoop()
    {
        while (_ws.State == WebSocketState.Open)
        {
            await WithGate(async () =>
            {
                if (_global != null) _duck.Update(DuckPercent());
                if (_contexts.Count == 0) return;
                await _media.RefreshAsync();
                CheckLiked();
                foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
            });
            await Task.Delay(500);
        }
    }

    // ---------- Spotify account ----------

    /// <summary>The account features only work with the switch on and a login.</summary>
    private bool AccountOn => _global?["account"] is JsonValue v && v.TryGetValue(out bool b) && b;
    private bool ApiOn => AccountOn && _api.LoggedIn;

    /// <summary>Looks up whether the current song is in Liked Songs: on a new song, and every 20 s for changes made in Spotify.</summary>
    private void CheckLiked(bool force = false)
    {
        var s = _media.State;
        if (!ApiOn || !SpotifyMedia.IsRunning || !s.HasSession || s.Title.Length == 0)
        {
            if (_liked != null || _likedUri != null) { _liked = null; _likedUri = null; _likedKey = ""; }
            return;
        }
        var key = s.Title + "\n" + s.Artist;
        bool changed = key != _likedKey;
        if (changed) { _likedKey = key; _liked = null; _likedUri = null; }
        if (_likedBusy || (!force && !changed && DateTime.UtcNow - _likedAt < LikedRecheck)) return;
        _likedBusy = true;
        _likedAt = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            try
            {
                if (changed) await Task.Delay(700); // Spotify's servers lag a little behind the app on a new song
                var uri = await _api.CurrentTrackUri();
                bool? liked = uri != null && uri.StartsWith("spotify:track:") ? await _api.IsSaved(uri) : null;
                await WithGate(async () =>
                {
                    if (_likedKey != key) return; // the song changed meanwhile
                    _likedUri = uri; _liked = liked;
                    foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
                });
            }
            finally { _likedBusy = false; }
        });
    }

    private async Task<bool> ToggleLikedAsync()
    {
        var uri = _likedUri ?? await _api.CurrentTrackUri();
        if (uri == null || !uri.StartsWith("spotify:track:")) return false;
        bool? now = _likedUri == uri ? _liked : await _api.IsSaved(uri);
        if (now == null) return false;
        if (!await _api.SetSaved(uri, !now.Value)) return false;
        _likedUri = uri; _liked = !now.Value; _likedAt = DateTime.UtcNow;
        Log.Write(_liked.Value ? "added to Liked Songs" : "removed from Liked Songs");
        return true;
    }

    /// <summary>Starts a playlist; without the account, or when Spotify has no active device, it is opened in Spotify instead.</summary>
    private async Task PlayPlaylistAsync(Ctx c, string uri)
    {
        if (ApiOn)
        {
            if (await _api.Play(uri)) return;
            if (_api.LastStatus == 404) // no active device: open Spotify on the playlist, then try once more
            {
                SpotifyWindow.Open(uri == "liked" ? "spotify:collection:tracks" : uri);
                await Task.Delay(2500);
                if (await _api.Play(uri)) return;
            }
        }
        SpotifyWindow.Open(uri == "liked" ? "spotify:collection:tracks" : uri);
    }

    /// <summary>The playlist of a gesture; older versions had one playlist link per dial.</summary>
    private static string PlaylistOf(Ctx c, string gesture)
    {
        if (c.Settings[gesture + "Playlist"] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
            return s.StartsWith("pending:") ? s["pending:".Length..] : s; // a link the settings window has not looked up yet
        var old = Str(c, "playlistUri").Trim();
        return old.Length > 0 ? old : "liked";
    }

    private async Task SendAccountAsync(string context, string? message = null, bool playlists = false)
    {
        var payload = new JsonObject
        {
            ["account"] = new JsonObject
            {
                ["loggedIn"] = _api.LoggedIn,
                ["loggingIn"] = _api.LoggingIn,
                ["name"] = _api.Name,
                ["clientId"] = _api.ClientId,
                ["message"] = message,
                ["redirectUri"] = SpotifyApi.RedirectUri,
            },
        };
        if (playlists && _api.LoggedIn)
        {
            var arr = new JsonArray();
            foreach (var (name, uri) in await _api.Playlists()) arr.Add(new JsonObject { ["name"] = name, ["uri"] = uri });
            payload["playlists"] = arr;
        }
        await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = context, ["action"] = PlayerAction, ["payload"] = payload });
    }

    private async Task OnPropertyInspectorMessage(string context, JsonObject p)
    {
        try { await OnPropertyInspectorMessageCore(context, p); }
        catch (Exception e) { Log.Write("settings window: " + e); }
    }

    private async Task OnPropertyInspectorMessageCore(string context, JsonObject p)
    {
        _piContext = context;
        switch ((string?)p["cmd"])
        {
            case "status":
                await SendAccountAsync(context, playlists: (bool?)p["playlists"] ?? false);
                break;
            case "login":
                var clientId = (string?)p["clientId"] ?? "";
                _ = Task.Run(async () =>
                {
                    var error = await _api.LoginAsync(clientId);
                    await SendAccountAsync(_piContext ?? context, error, playlists: error == null);
                    if (error == null) await WithGate(() => { CheckLiked(force: true); return Task.CompletedTask; });
                });
                await Task.Delay(300);
                await SendAccountAsync(context, "Log in in the browser window that opened.");
                break;
            case "logout":
                _api.Logout();
                await SendAccountAsync(context);
                await WithGate(async () =>
                {
                    _liked = null; _likedUri = null; _likedKey = "";
                    foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
                });
                break;
            case "resolve":
                var link = (string?)p["link"] ?? "";
                var uri = SpotifyWindow.ToUri(link);
                var name = uri == null ? null : await SpotifyApi.PublicName(uri);
                await SendAsync(new JsonObject
                {
                    ["event"] = "sendToPropertyInspector", ["context"] = context, ["action"] = PlayerAction,
                    ["payload"] = new JsonObject { ["resolved"] = new JsonObject { ["uri"] = uri, ["name"] = name ?? "Playlist", ["link"] = link } },
                });
                break;
        }
    }

    // ---------- settings ----------

    /// <summary>Spotify volume while gaming, as a share of its normal volume; null when the option is off.</summary>
    private int? DuckPercent()
    {
        if (_global?["duck"] is not JsonValue on || !on.TryGetValue(out bool b) || !b) return null;
        return _global["duckPercent"] is JsonValue p && p.TryGetValue(out int i) ? Math.Clamp(i, 0, 100) : 40;
    }

    private static string Str(Ctx c, string key) =>
        c.Settings[key] is JsonValue v && v.TryGetValue(out string? s) && s != null ? s : Defaults.GetValueOrDefault(key, "");

    /// <summary>Hold + turn: "seek" (default) or "other" (whatever plain turning does not do).</summary>
    private static bool PressSeeks(Ctx c) =>
        c.Settings["pressRotate"] is not JsonValue v || !v.TryGetValue(out string? s) || s != "other";

    private const string SpotifyGreen = "#1ED760";

    /// <summary>
    /// How the dial shows which app it is; any combination can be on. Older settings stored one choice in
    /// "accent" (play / timeline / logo / off): that choice is the starting point until a box is ticked.
    /// </summary>
    private static (bool Play, bool Timeline, bool Logo) Indicators(Ctx c)
    {
        var old = c.Settings["accent"] is JsonValue a && a.TryGetValue(out string? s) && s != null ? s : "play";
        bool Flag(string key, bool fallback) => c.Settings[key] is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;
        return (Flag("accentPlay", old == "play"), Flag("accentTimeline", old == "timeline"), Flag("accentLogo", old == "logo"));
    }

    /// <summary>The screen while Spotify runs: player (like the official dial), picture or compact.</summary>
    private static string Look(Ctx c) => Str(c, "look") switch { "picture" => "picture", "compact" => "compact", _ => "player" };

    private static bool PreferVolume(Ctx c) =>
        c.Settings["preferVolume"] is not JsonValue v || !v.TryGetValue(out bool b) || b; // default: rotate = volume

    /// <summary>Seconds per step of hold + turn: 5 (default), 10, 15, 30 or 60.</summary>
    private static int SeekStep(Ctx c)
    {
        var n = c.Settings["seekStep"];
        int s = n is JsonValue v && v.TryGetValue(out int i) ? i
              : n is JsonValue t && t.TryGetValue(out string? str) && int.TryParse(str, out var p) ? p : 5;
        return Math.Clamp(s, 1, 120);
    }

    private static int Step(Ctx c)
    {
        var n = c.Settings["volumeStep"];
        int step = n is JsonValue v && v.TryGetValue(out int i) ? i
                 : n is JsonValue s && s.TryGetValue(out string? t) && int.TryParse(t, out var p) ? p : 5;
        return Math.Clamp(step, 1, 10);
    }

    // ---------- events ----------

    private async Task HandleAsync(JsonObject msg)
    {
        var ev = (string?)msg["event"];
        var context = (string?)msg["context"];
        var payload = msg["payload"] as JsonObject;
        if (ev == "didReceiveGlobalSettings")
        {
            _global = payload?["settings"] as JsonObject ?? new();
            Log.Write("lower while gaming: " + (DuckPercent() is { } d ? d + "%" : "off"));
            return;
        }
        if (context == null) return;

        switch (ev)
        {
            case "sendToPlugin":
                // Off the gate: logging in and loading playlists wait for the network.
                if (payload != null) _ = Task.Run(() => OnPropertyInspectorMessage(context, payload));
                return;
            case "propertyInspectorDidAppear":
                _piContext = context;
                return;
            case "willAppear":
                if ((string?)msg["action"] != PlayerAction) return;
                var c = new Ctx { Id = context, Settings = payload?["settings"] as JsonObject ?? new() };
                _contexts[context] = c;
                await _media.RefreshAsync();
                await RenderAsync(c);
                return;
            case "willDisappear":
                if (_contexts.Remove(context, out var gone)) { gone.Seq++; gone.Pressed = false; } // cancels pending clicks/holds
                return;
        }

        if (!_contexts.TryGetValue(context, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"] as JsonObject ?? new();
                ctx.Sent.Clear();
                await RenderAsync(ctx);
                break;
            case "dialDown": OnDown(ctx); break;
            case "dialUp": await OnUp(ctx); break;
            case "dialRotate": await OnRotate(ctx, (int?)payload?["ticks"] ?? 0); break;
            case "touchTap":
                bool hold = (bool?)payload?["hold"] ?? false;
                int x = (int?)payload?["tapPos"]?[0] ?? 0;
                if (!hold) await OnTap(ctx);
                else if (Str(ctx, "touchHold") == "sides") await RunAsync(ctx, x > 100 ? "next" : "previous");
                else await RunAsync(ctx, Str(ctx, "touchHold"), "touchHold");
                break;
        }
    }

    private async Task OnTap(Ctx c)
    {
        if (Str(c, "touch2") == "none") { await RunAsync(c, Str(c, "touch"), "touch"); return; }
        int seq = ++c.TapSeq;
        if (++c.Taps >= 2) { c.Taps = 0; await RunAsync(c, Str(c, "touch2"), "touch2"); return; }
        _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(async () =>
        {
            if (c.TapSeq != seq || c.Taps != 1) return;
            c.Taps = 0;
            await RunAsync(c, Str(c, "touch"), "touch");
        }));
    }

    private void OnDown(Ctx c)
    {
        c.Pressed = true;
        c.PressedAt = DateTime.UtcNow;
        c.HoldFired = false;
        c.Turned = false;
        if (DateTime.UtcNow - c.LastUp > ClickWindow) c.Count = 0;
        c.Count++;
        int seq = ++c.Seq;
        bool clickHold = Str(c, "pressClickHold") != "none";
        if (c.Count == 1 || (c.Count == 2 && clickHold))
            _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(async () =>
            {
                if (c.Seq != seq || !c.Pressed || c.Turned) return;
                c.HoldFired = true;
                if (c.Count == 1 && Str(c, "pressHold") == "showVolume") { c.VolumeUntil = DateTime.MaxValue; await RenderAsync(c); }
            }));
    }

    private async Task OnUp(Ctx c)
    {
        c.Pressed = false;
        c.LastUp = DateTime.UtcNow;
        int seq = ++c.Seq;
        if (c.VolumeUntil == DateTime.MaxValue) { c.VolumeUntil = DateTime.UtcNow + VolumeShown; await RenderAsync(c); }

        if (c.Turned) { c.Count = 0; return; }           // press + turn is its own gesture
        if (c.HoldFired)
        {
            var gesture = c.Count >= 2 ? "pressClickHold" : "pressHold";
            c.Count = 0;
            await RunAsync(c, Str(c, gesture), gesture);
            return;
        }

        bool more2 = Str(c, "press2") != "none" || Str(c, "pressClickHold") != "none", more3 = Str(c, "press3") != "none";
        bool final = c.Count >= 3 || (c.Count == 2 && !more3) || (c.Count == 1 && !more2 && !more3);
        if (final) { await Fire(c); return; }

        _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Seq == seq && !c.Pressed) await Fire(c);
        }));
    }

    private async Task Fire(Ctx c)
    {
        var key = c.Count switch { 1 => "press1", 2 => "press2", _ => "press3" };
        c.Count = 0;
        await RunAsync(c, Str(c, key), key);
    }

    private async Task OnRotate(Ctx c, int ticks)
    {
        if (ticks == 0) return;
        if (c.Pressed && DateTime.UtcNow - c.PressedAt > StuckPress)
        {
            // Stream Deck lost the release: without this every turn would seek instead of change the volume.
            Log.Write("press without release for 20 s, treating the dial as released");
            c.Pressed = false;
            c.Count = 0;
            c.Seq++;
            if (c.VolumeUntil == DateTime.MaxValue) c.VolumeUntil = DateTime.UtcNow;
        }
        if (c.Pressed) c.Turned = true;
        if (c.Pressed && PressSeeks(c))
        {
            var s = _media.State;
            if (!SpotifyMedia.IsRunning || !s.HasSession || !s.CanSeek || s.Duration <= TimeSpan.Zero) return;
            var from = DateTime.UtcNow < c.SeekUntil ? c.SeekTarget : s.Position;
            var target = from + TimeSpan.FromSeconds(ticks * SeekStep(c));
            if (target < TimeSpan.Zero) target = TimeSpan.Zero;
            if (target > s.Duration) target = s.Duration - TimeSpan.FromSeconds(1);
            c.SeekTarget = target;
            c.SeekUntil = DateTime.UtcNow + TimeSpan.FromSeconds(1.5);
            Log.Write($"seek: {Clock(from)} -> {Clock(target)}");
            try { await _media.Seek(target); } catch (Exception e) { Log.Write("seek: " + e.Message); }
            await RenderAsync(c);
            return;
        }
        bool volume = PreferVolume(c) != c.Pressed;
        if (volume)
        {
            if (!SpotifyMedia.IsRunning) return;
            if (SpotifyAudio.Change(ticks * Step(c)) == null) return;
            if (c.VolumeUntil != DateTime.MaxValue) c.VolumeUntil = DateTime.UtcNow + VolumeShown;
            await RenderAsync(c);
            _ = Task.Delay(VolumeShown + TimeSpan.FromMilliseconds(50)).ContinueWith(_ => WithGate(() => RenderAsync(c)));
        }
        else
        {
            if (DateTime.UtcNow - _lastSkip < TimeSpan.FromMilliseconds(350)) return;
            _lastSkip = DateTime.UtcNow;
            await RunAsync(c, ticks > 0 ? "next" : "previous");
        }
    }

    // ---------- actions ----------

    private async Task RunAsync(Ctx c, string action, string gesture = "")
    {
        if (action is "" or "none" or "showVolume" or "sides") return;
        Log.Write("action: " + action);

        if (!SpotifyMedia.IsRunning)
        {
            // Like the official plugin: anything wakes Spotify up; play/pause also starts the music.
            SpotifyMedia.Launch();
            if (action is "playPause" or "playlist" && await _media.WaitForSessionAsync(TimeSpan.FromSeconds(12)))
            {
                await Task.Delay(1500);
                if (action == "playlist") await PlayPlaylistAsync(c, PlaylistOf(c, gesture));
                else await _media.Play();
            }
            return;
        }

        await _media.RefreshAsync();
        switch (action)
        {
            case "playPause": await _media.PlayPause(); break;
            case "next": await _media.Next(); break;
            case "previous": await _media.Previous(); break;
            case "shuffle": await _media.ToggleShuffle(); break;
            case "repeat": await _media.CycleRepeat(); break;
            case "like":
                // With the account: through the Web API. Without: Spotify's own shortcut for "Save to Liked Songs"
                // (it toggles: a second time removes the song again).
                bool liked = ApiOn ? await ToggleLikedAsync() : SpotifyWindow.SendShortcut(0x42, alt: true, shift: true);
                await SendAsync(new JsonObject { ["event"] = liked ? "showOk" : "showAlert", ["context"] = c.Id });
                break;
            case "volumeUp": SpotifyAudio.Change(Step(c)); c.VolumeUntil = DateTime.UtcNow + VolumeShown; break;
            case "volumeDown": SpotifyAudio.Change(-Step(c)); c.VolumeUntil = DateTime.UtcNow + VolumeShown; break;
            case "mute": SpotifyAudio.ToggleMute(); c.VolumeUntil = DateTime.UtcNow + VolumeShown; break;
            case "window": SpotifyWindow.Toggle(); break;
            case "playlist":
                await PlayPlaylistAsync(c, PlaylistOf(c, gesture));
                break;
        }
        await Task.Delay(150);
        await _media.RefreshAsync();
        await RenderAsync(c);
        if (c.VolumeUntil > DateTime.UtcNow && c.VolumeUntil != DateTime.MaxValue)
            _ = Task.Delay(VolumeShown + TimeSpan.FromMilliseconds(50)).ContinueWith(_ => WithGate(() => RenderAsync(c)));
    }

    // ---------- display ----------

    private static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private async Task RenderAsync(Ctx c)
    {
        if (!_contexts.ContainsKey(c.Id)) return; // action was removed while a timer was pending
        var s = _media.State;
        bool running = SpotifyMedia.IsRunning;
        bool showVolume = running && DateTime.UtcNow < c.VolumeUntil;
        int? volume = showVolume ? SpotifyAudio.Volume() : null;
        bool muted = showVolume && SpotifyAudio.Muted();
        showVolume &= volume != null;
        bool hasTrack = running && s.HasSession && s.Title.Length > 0;
        bool seeking = DateTime.UtcNow < c.SeekUntil;
        if (seeking) showVolume = false;
        var position = seeking ? c.SeekTarget : s.Position;
        int progress = s.Duration.TotalSeconds > 0 ? (int)Math.Round(100 * position.TotalSeconds / s.Duration.TotalSeconds) : 0;
        string titleText = hasTrack ? s.Title : running ? "Nothing playing" : "";

        var look = Look(c);
        var show = Indicators(c);
        var layout = look == "picture" && show.Logo ? "layouts/picture-logo.json" : $"layouts/{look}.json";
        if (c.Layout != layout)
        {
            c.Layout = layout;
            c.Sent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }

        var items = new Dictionary<string, JsonObject>
        {
            ["overlay"] = new() { ["value"] = Icons.Get("notRunning"), ["opacity"] = running ? 0 : 1 },
            ["time"] = new() { ["value"] = hasTrack ? Clock(position) : "", ["opacity"] = showVolume ? 0 : 1 },
            ["duration"] = new() { ["value"] = hasTrack ? Clock(s.Duration) : "", ["opacity"] = showVolume ? 0 : 1 },
            ["progress"] = new() { ["value"] = Math.Clamp(progress, 0, 100), ["bar_fill_c"] = show.Timeline ? SpotifyGreen : "#FFFFFF", ["opacity"] = showVolume ? 0 : (show.Timeline ? 1 : 0.8) },
            ["playIcon"] = new() { ["value"] = Icons.Get(s.Playing ? "pause" : "play", show.Play ? SpotifyGreen : null) },
            ["volumeIcon"] = new() { ["value"] = Icons.Volume(volume, muted), ["opacity"] = showVolume ? 1 : 0 },
            ["volumeLevel"] = new() { ["value"] = muted ? "Mute" : $"{volume ?? 0}%", ["opacity"] = showVolume ? 1 : 0 },
            // Colour is for the timeline; the volume bar is always white (grey when muted), like App Volume.
            ["volumeBar"] = new() { ["value"] = volume ?? 0, ["bar_fill_c"] = muted ? "#555555" : "#FFFFFF", ["opacity"] = showVolume ? 1 : 0 },
        };
        bool showLiked = ApiOn && hasTrack && _liked != null;
        items["liked"] = new() { ["value"] = Icons.Get(_liked == true ? "likedOn" : "likedOff"), ["opacity"] = showLiked ? 1 : 0 };
        if (look is "player" or "picture")
            items["badge"] = new() { ["value"] = "imgs/badge-spotify.svg", ["opacity"] = show.Logo && hasTrack ? 1 : 0 };
        if (look is "player" or "picture")
        {
            items["shuffleIcon"] = new() { ["value"] = Icons.Get(s.Shuffle == true ? "shuffleOn" : "shuffleOff") };
            items["autoRepeatIcon"] = new()
            {
                ["value"] = Icons.Get(s.Repeat switch
                {
                    MediaPlaybackAutoRepeatMode.Track => "repeatOne",
                    MediaPlaybackAutoRepeatMode.List => "repeatList",
                    _ => "repeatOff",
                })
            };
        }
        switch (look)
        {
            case "player":
                items["artwork"] = new() { ["value"] = hasTrack && s.Artwork != null ? s.Artwork : Icons.Get("noArtwork") };
                items["title"] = new() { ["value"] = titleText };
                items["artist"] = new() { ["value"] = hasTrack ? s.Artist : "" };
                break;
            case "picture":
                items["backdrop"] = new() { ["value"] = (hasTrack ? (showVolume ? s.BackdropDim : s.Backdrop) : null) ?? "imgs/black.svg" };
                items["volumePanel"] = new() { ["opacity"] = showVolume ? 1 : 0 }; // calm, dark base under the volume
                items["title"] = new() { ["value"] = titleText };
                items["artist"] = new() { ["value"] = hasTrack ? s.Artist : "" };
                break;
            default:
                items["icon"] = new() { ["value"] = "imgs/logo.svg" };
                items["title"] = new() { ["value"] = "Spotify" };
                items["track"] = new() { ["value"] = titleText };
                break;
        }

        var payload = new JsonObject();
        foreach (var (key, value) in items)
        {
            var json = value.ToJsonString();
            if (c.Sent.GetValueOrDefault(key) == json) continue;
            c.Sent[key] = json;
            payload[key] = value;
        }
        if (payload.Count > 0)
            await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }
}
