using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Windows.Media;
using GameVolume;

namespace StanSpotify;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Action { get; init; }
    public bool IsKey { get; init; }
    public string Device { get; init; } = "";
    public JsonObject Settings { get; set; } = new();
    public readonly Dictionary<string, string> Sent = new();

    // Press detection
    public bool Pressed, HoldFired, Turned, Woke;
    public DateTime ShiftUntil;
    public DateTime PressedAt = DateTime.MinValue;
    public int Count, Seq;
    public DateTime LastUp = DateTime.MinValue;

    // Screen taps (double tap waits a moment for a second tap)
    public int Taps, TapSeq;

    // "Show playlists": the dial shows the playlist list until a choice, hold, or 15 s without use.
    public bool Browse;
    /// <summary>The list: playlists, queue, songs (of <see cref="BrowseUri"/>), search or devices.</summary>
    public string BrowseKind = "playlists", BrowseUri = "";
    /// <summary>The chosen line; -1: where the list starts.</summary>
    public int BrowseIndex = -1;
    public DateTime BrowseUntil;
    /// <summary>The gesture that opened "Show playlists": doing it again closes the list without playing.</summary>
    public string BrowseGesture = "";

    public DateTime VolumeUntil = DateTime.MinValue;
    /// <summary>Play on Device key: the device of the double-click, while the music goes there.</summary>
    public string? Second;
    /// <summary>The same key: whether the music goes to its device (true) or back (false), until Spotify says where it is.</summary>
    public bool? Going;
    public DateTime GoingUntil;

    // Hold + turn = seek: the screen shows where the track will be right away.
    public TimeSpan SeekTarget;
    public DateTime SeekUntil = DateTime.MinValue;

    // Lyrics: the line turned to, until a moment after the last turn.
    public int? ScrollLine;
    public DateTime ScrollUntil;
    /// <summary>Lyrics glide from one line to the next, and fade in with a new song.</summary>
    public double GlideFrom;
    public int GlideTo;
    public DateTime GlideStart, FadeStart;
    /// <summary>When it came on the page, and whether it waits for its list (Bold look).</summary>
    public readonly DateTime Came = DateTime.UtcNow;
    public bool JustCame => DateTime.UtcNow - Came < TimeSpan.FromSeconds(.8);
    public bool Waits;
    public string LyricsOf = "";

    public string? Layout;
    /// <summary>The dial's place on the touch strip (0–3), for the Look window's previews on your own background.</summary>
    public int Column;

    /// <summary>The key's row on the device; -1: none (in a multi action).</summary>
    public int Row = -1;
    /// <summary>It came without any setting; perhaps it was added just now.</summary>
    public bool Blank;
    public DateTime CameAt = DateTime.UtcNow;
    /// <summary>The place in a row of Title and Artist keys, and how many there are.</summary>
    public int PlaceColumn, PlaceCount = 1;
    /// <summary>The piece of the cover this key shows; anything else is sent.</summary>
    public volatile string Picture = "";
    public (string Sig, string Url) ListPicture = ("", "");
    /// <summary>Where the chosen song is in the list; a tap above or below it goes there.</summary>
    public (float Top, float Bottom) Band;
    /// <summary>The page went away: nothing is sent to it any more.</summary>
    public volatile bool Gone;
    /// <summary>The pictures of a key, with their movement.</summary>
    public KeyMotion? Motion;

    /// <summary>Volume dial: pressed and turned, the next songs go by; letting go plays <see cref="PickUri"/>.</summary>
    public bool Picking;
    public string PickUri = "";
}

internal sealed partial class Plugin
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
        ["pressHold"] = "repeat",
        ["pressClickHold"] = "none",
        ["touch"] = "shuffle",
        ["touch2"] = "like",
        ["touchHold"] = "showPlaylists",
        ["volumeOf"] = "spotify",
        ["look"] = "picture",
        [PanelArt.RingKey] = "app",
        // Look → Size is not here: DialSize decides it (this dial's own choice or "All dials"), Panel by default.
    };

    /// <summary>Settings version: dials set up before 1.4.1 ran on other defaults; before version 3 Player was the default style.</summary>
    private const int DefaultsVersion = 3;

    /// <summary>The defaults before 1.4.1, for keys whose default changed.</summary>
    private static readonly Dictionary<string, string> OldDefaults = new()
    {
        ["pressHold"] = "window",
        ["touch"] = "repeat",
        ["touch2"] = "none",
        ["touchHold"] = "like",
        ["volumeOf"] = "windows",
    };

    /// <summary>
    /// Stamps a dial with the settings version. A dial someone already set up (any setting stored) keeps
    /// working as before: the old defaults of untouched keys are written into its settings. A new dial gets
    /// the current defaults. Returns true when the settings changed and must be saved.
    /// </summary>
    private static bool PinDefaults(JsonObject s)
    {
        int version = s["defaults"] is JsonValue dv && dv.TryGetValue(out int n) ? n : 0;
        if (version >= DefaultsVersion) return false;
        // A dial that already existed keeps the Player style it showed; new dials start with Picture.
        bool setUpBefore1_4_1 = version == 0 && s.Count > 0;
        if ((version > 0 || s.Count > 0) && s["look"] == null) s["look"] = "player";
        if (setUpBefore1_4_1)
        {
            foreach (var (key, value) in OldDefaults)
                if (s[key] == null) s[key] = value;
            var old = s["accent"] is JsonValue a && a.TryGetValue(out string? acc) && acc != null ? acc : "play";
            foreach (var (key, choice) in new[] { ("accentPlay", "play"), ("accentTimeline", "timeline"), ("accentLogo", "logo") })
                if (s[key] == null) s[key] = old == choice;
        }
        s["defaults"] = DefaultsVersion;
        return true;
    }

    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly SpotifyMedia _media = new();
    private DateTime _lastSkip = DateTime.MinValue;
    /// <summary>Plugin-wide settings (the Spotify account); null until Stream Deck sent them.</summary>
    private JsonObject? _global;

    // Spotify account (optional, "Spotify account" switch in the settings)
    private readonly SpotifyApi _api = new();
    private readonly LikedIndex _index = new();
    private string? _piContext;
    private string _likedKey = "";
    /// <summary>The current song on Spotify's servers; several versions when it was found by searching.</summary>
    private List<string> _likedUris = new();
    private bool[] _likedFlags = Array.Empty<bool>();
    private bool? _liked;
    private DateTime _likedAt = DateTime.MinValue;
    private bool _likedBusy;
    private int _likedIndexVersion;
    private static readonly TimeSpan LikedRetry = TimeSpan.FromSeconds(60);
    /// <summary>A known answer is asked again this often, so a heart set or removed in the Spotify app shows on the dial:
    /// often right after Spotify was in front (where the heart is set by hand), seldom otherwise (a heart from the phone).</summary>
    private static readonly TimeSpan LikedRecheck = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LikedRecheckIdle = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SpotifyFrontRecent = TimeSpan.FromSeconds(60);
    private DateTime _spotifyFrontAt = DateTime.MinValue;
    private bool _likedWasPlaying;

    private readonly DialStack.StackLink _stack;
    private readonly StanDialCover.CoverHost _cover;

    public Plugin(int port, string uuid, string register)
    {
        _port = port; _uuid = uuid; _register = register;
        _stack = new("com.stan.spotify", m => WithGate(() => HandleAsync(m)), Log.Write);
        _cover = new("com.stan.spotify", SendAsync, Log.Write);
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        await SendAsync(new JsonObject { ["event"] = "getGlobalSettings", ["context"] = _uuid });
        _ = Task.Run(TickLoop);
        _ = Task.Run(LyricsLoop);
        _ = _stack.RunAsync();
        _ = _cover.RunAsync();
        _ = Task.Run(SonosLoop);
        _ = StanRemote.Remote.Serve(RemoteName, OnRemote, Log.Write);

        var inbox = System.Threading.Channels.Channel.CreateUnbounded<JsonObject>();
        _ = Task.Run(() => Work(inbox.Reader));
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
            var m = JsonNode.Parse(text)!.AsObject();
            await GameVolume.Block.Heard(m, SendAsync);
            inbox.Writer.TryWrite(m); // a key that takes long does not keep the picture of the next ones waiting
        }
    }

    private async Task Work(System.Threading.Channels.ChannelReader<JsonObject> inbox)
    {
        await foreach (var m in inbox.ReadAllAsync())
            try
            {
                if (_cover.Take(m)) continue; // the dial is lent to another plugin
                await WithGate(() => HandleAsync(m));
            }
            catch (Exception e) { Log.Write("message: " + e); }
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
        if (_stack.Route(msg)) return;
        if (_cover.Holds(msg)) return;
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
            await WithGate(async () =>
            {
                DuckLeftover.Check();
                await CheckSleep();
                _lyricsShown = _contexts.Values.Any(ShowsLyrics);
                if (_contexts.Count == 0) return;
                await _media.RefreshAsync();
                CheckMoved();
                CheckLiked();
                foreach (var c in _contexts.Values)
                    if (c.Browse && !c.Pressed && DateTime.UtcNow > c.BrowseUntil)
                    {
                        // A dial that always shows a list goes back to its start; the others back to the player.
                        if (FixedList(c) != null) { if (c.BrowseKind is "queue" or "devices" || c.BrowseKind == "library" && _api.PlayingFrom != null) c.BrowseIndex = -1; }
                        else { c.Browse = false; c.Seq++; }
                    }
                foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
                // Size set for all dials (here or in another plugin): the open settings page shows it too.
                DialSize.Refresh();
                if (DialSize.Version != _dialSizeSeen)
                {
                    _dialSizeSeen = DialSize.Version;
                    foreach (var d in _contexts.Values.ToList())
                        if (!d.IsKey && TakeLook(d))
                        {
                            await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = d.Id, ["payload"] = d.Settings.DeepClone() });
                            d.Sent.Clear();
                            await RenderAsync(d);
                        }
                    if (_piContext != null) await SendSizeAsync(_piContext);
                }
            });
            await Task.Delay(500);
        }
    }

    // ---------- Spotify account ----------

    /// <summary>The account features only work with the switch on and a login.</summary>
    private bool AccountOn => _global?["account"] is JsonValue v && v.TryGetValue(out bool b) && b;
    private bool ApiOn => AccountOn && _api.LoggedIn;

    /// <summary>Looks up Liked Songs for the song that plays, again every 20 s (a heart in the Spotify app); failed checks retry after a minute. Dial actions update the state directly.</summary>
    private void CheckLiked(bool force = false)
    {
        var s = _media.State;
        if (!ApiOn || !SpotifyMedia.IsRunning || !s.HasSession || s.Title.Length == 0)
        {
            if (_liked != null || _likedUris.Count > 0) { _liked = null; _likedUris = new(); _likedKey = ""; }
            return;
        }
        var key = s.Title + "\n" + s.Artist;
        var title = s.Title;
        var artist = s.Artist;
        bool changed = key != _likedKey;
        if (changed) { _likedKey = key; _liked = null; _likedUris = new(); _likedAt = DateTime.MinValue; } // a check still busy for the old song: the next tick looks at once
        // Paused: nothing is asked (a heart set meanwhile shows once it plays again); a new song is still looked up.
        bool resumed = s.Playing && !_likedWasPlaying;
        _likedWasPlaying = s.Playing;
        if (SpotifyWindow.IsForeground()) _spotifyFrontAt = DateTime.UtcNow;
        if (_api.RateLimited || _likedBusy) return;
        if (!s.Playing && !force && !changed && _likedAt != DateTime.MinValue) return;
        var recheck = DateTime.UtcNow - _spotifyFrontAt < SpotifyFrontRecent ? LikedRecheck : LikedRecheckIdle;
        if (resumed && _liked != null && DateTime.UtcNow - _likedAt >= LikedRecheck) force = true;
        if (_index.Version != _likedIndexVersion && _likedUris.Count > 0)
        {
            // Liked Songs was (re)read since this song was looked up: look it up again, now with that list.
            _likedIndexVersion = _index.Version;
            _likedUris = new();
            force = true;
        }
        if (!force && DateTime.UtcNow - _likedAt < (_liked != null ? recheck : LikedRetry)) return;
        _likedIndexVersion = _index.Version;
        var knownUris = new List<string>(_likedUris);
        _likedBusy = true;
        _likedAt = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            try
            {
                // Spotify's servers can lag behind the app on a new song: wait until they name the same song.
                // The same song exists several times (single, album, remaster, a "linked" release in your country);
                // it counts as liked when any of them is in Liked Songs, like Spotify shows it in a playlist.
                // The one that plays comes first: liking saves that one.
                var uris = knownUris;
                bool resolve = uris.Count == 0;
                string? isrc = null;
                for (int attempt = 0; resolve && attempt < 2; attempt++)
                {
                    if (changed || attempt > 0) await Task.Delay(attempt == 0 ? 500 : 1000);
                    var (u, linked, name) = await _api.CurrentTrackFull();
                    // The same answer holds Spotify's volume: kept, so turning the dial needs no request for it.
                    if (_api.PlayerVolumeSeen is int seenVolume && !_appVolumeSending && _appVolumeWanted == null)
                    { _appVolume = seenVolume; _appVolumeAt = DateTime.UtcNow; }
                    if (_likedKey != key) return;
                    Log.Write($"liked: playing on Spotify's servers: {name ?? "-"} {u ?? "-"} (linked {linked ?? "-"}, status {_api.LastStatus})");
                    if (u != null && SpotifyApi.Same(name, title))
                    {
                        // The same answer has a sharper cover, for the cover over several keys.
                        _year = (key, _api.PlayingYear);
                        if (_api.PlayingCover is { } picture) _sharp = (key, picture);
                        uris.Add(u);
                        if (linked != null && linked != u) uris.Add(linked);
                        isrc = _api.PlayingIsrc;
                        break;
                    }
                    if (_api.LastStatus is 0 or 204 or 401 or 403 or 429 || _api.LastStatus >= 500) break; // nothing on the servers (paused a while, private session)
                }
                if (_api.RateLimited) return;
                if (resolve)
                {
                    // Liked Songs read ahead of time finds the liked release however many releases there are;
                    // only while that list is not read yet, searching finds the first few releases.
                    await _index.SyncAsync(_api);
                    foreach (var u in _index.Matches(title, artist, isrc))
                        if (!uris.Contains(u)) uris.Add(u);
                    if (!_index.Complete && artist.Length > 0)
                        foreach (var u in await _api.FindTracks(title, artist))
                            if (!uris.Contains(u)) uris.Add(u);
                    if (uris.Count > 40) uris = uris.GetRange(0, 40); // the most Spotify checks in one request
                    if (_likedKey != key) return;
                }
                var flags = uris.Count > 0 ? await _api.AreSaved(uris) : null;
                bool? liked = flags?.Any(f => f);
                await WithGate(async () =>
                {
                    if (_likedKey != key) return; // the song changed meanwhile
                    if (liked != _liked || resolve)
                        Log.Write($"liked: {title} = {(liked?.ToString() ?? "unknown")} ({uris.Count} version(s), status {_api.LastStatus}): " +
                            string.Join(", ", uris.Select((u, i) => u.Replace("spotify:track:", "") + "=" + (flags != null && i < flags.Length ? (flags[i] ? "yes" : "no") : "?"))));
                    _likedUris = uris; _likedFlags = flags ?? Array.Empty<bool>(); _liked = liked;
                    foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
                });
            }
            finally
            {
                _likedBusy = false;
                if (_api.RateLimited && _piContext is { } context) await SendAccountAsync(context);
            }
        });
    }

    /// <summary>Likes the song, or takes every liked version of it out of Liked Songs.</summary>
    private async Task<bool> ToggleLikedAsync()
    {
        if (_likedUris.Count == 0 || _liked == null)
        {
            CheckLiked(force: true); // not known yet: look it up, the next press works
            return false;
        }
        bool ok;
        if (_liked == true)
        {
            ok = true;
            for (int i = 0; i < _likedUris.Count; i++)
                if (i < _likedFlags.Length && _likedFlags[i])
                {
                    bool removed = await _api.SetSaved(_likedUris[i], false);
                    if (removed) _index.Removed(_likedUris[i]);
                    ok &= removed;
                }
            if (ok) _likedFlags = new bool[_likedUris.Count];
        }
        else
        {
            ok = await _api.SetSaved(_likedUris[0], true);
            if (ok)
            {
                _likedFlags = new bool[_likedUris.Count]; _likedFlags[0] = true;
                var parts = _likedKey.Split('\n');
                _index.Added(_likedUris[0], parts[0], parts.Length > 1 ? parts[1] : "");
            }
        }
        if (!ok)
        {
            // Some versions may already have been removed before a request failed.
            _liked = null;
            _likedAt = DateTime.UtcNow;
            if (_piContext is { } context) await SendAccountAsync(context);
            return false;
        }
        _liked = !_liked; _likedAt = DateTime.UtcNow;
        Log.Write(_liked == true ? "added to Liked Songs" : "removed from Liked Songs");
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
                ["canEdit"] = _api.CanEditPlaylists,
                ["name"] = _api.Name,
                ["clientId"] = _api.ClientId,
                ["message"] = _api.StatusMessage ?? message,
                ["redirectUri"] = SpotifyApi.RedirectUri,
            },
        };
        if (playlists && _api.LoggedIn)
        {
            var arr = new JsonArray();
            foreach (var (name, uri, image, own) in await _api.Playlists()) arr.Add(new JsonObject { ["name"] = name, ["uri"] = uri, ["image"] = image, ["own"] = own });
            payload["playlists"] = arr;
        }
        await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = context, ["payload"] = payload });
    }

    private int _dialSizeSeen;

    /// <summary>The size this dial has now (its own choice or "All dials"), for the Size switch in the settings.</summary>
    private async Task SendSizeAsync(string context)
    {
        if (!_contexts.TryGetValue(context, out var c)) return;
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = context,
            ["payload"] = new JsonObject { ["dialSize"] = DialSize.Effective(c.Settings), ["monitors"] = WindowPlacement.Panel(c.Settings)["monitors"]!.DeepClone() },
        });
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
                await SendSizeAsync(context);
                break;
            case "devices":
                var devices = new JsonArray();
                var found = ApiOn ? await AllDevices() : null;
                foreach (var d in found ?? new()) devices.Add(new JsonObject { ["id"] = d.Uri, ["name"] = d.Name });
                await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = context, ["payload"] = new JsonObject { ["devices"] = devices } });
                if (found != null) await SendTvs(context);
                break;
            case "tvConnect" or "tvCode" or "tvForget":
                await OnTvMessage(context, p);
                break;
            case "sizeAll":
                if (_contexts.TryGetValue(context, out var from))
                {
                    DialSize.SetAll((string?)p["size"] ?? "panel", (string?)p["scope"], from.Settings, SharedLook(from, p["look"] as JsonObject));
                    await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = context, ["payload"] = from.Settings.DeepClone() });
                }
                else DialSize.SetAll((string?)p["size"] ?? "panel", (string?)p["scope"]);
                await WithGate(async () => { foreach (var c in _contexts.Values.ToList()) await RenderAsync(c); });
                await SendSizeAsync(context);
                break;
            case "lookPreview":
                if (p["draft"] is not JsonObject draft || !_contexts.TryGetValue(context, out var dial)) break;
                await SendAsync(new JsonObject
                {
                    ["event"] = "sendToPropertyInspector", ["context"] = context,
                    ["payload"] = new JsonObject { ["lookPreviews"] = await LookPreviews(dial, draft) },
                });
                break;
            case "login":
                var clientId = (string?)p["clientId"] ?? "";
                _ = Task.Run(async () =>
                {
                    var error = await _api.LoginAsync(clientId,
                        () => SendAccountAsync(_piContext ?? context, "Log in in the browser window that opened."));
                    await SendAccountAsync(_piContext ?? context, error, playlists: error == null);
                    if (error == null) await WithGate(() => { CheckLiked(force: true); return Task.CompletedTask; });
                });
                break;
            case "logout":
                _api.Logout();
                _index.Clear(); // another account may log in
                await WithGate(() => { _lists.Clear(); _inPlaylist.Clear(); return Task.CompletedTask; });
                await SendAccountAsync(context);
                await WithGate(async () =>
                {
                    _liked = null; _likedUris = new(); _likedKey = "";
                    foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
                });
                break;
            case "resolve":
                var link = (string?)p["link"] ?? "";
                var uri = SpotifyWindow.ToUri(link);
                var (name, image) = uri == null ? (null, null) : await SpotifyApi.PublicInfo(uri);
                await SendAsync(new JsonObject
                {
                    ["event"] = "sendToPropertyInspector", ["context"] = context,
                    ["payload"] = new JsonObject { ["resolved"] = new JsonObject { ["uri"] = uri, ["name"] = name ?? "Playlist", ["image"] = image, ["link"] = link } },
                });
                break;
        }
    }

    // ---------- volume: Windows mixer or Spotify's own slider ----------

    // Spotify's own slider, through the account; Windows' mixer for Spotify can then stay at 100%.
    private int? _appVolume { get => _appVolumeNow; set { _appVolumeNow = value; if (value is { } v && !_api.Restricted) KeepVolume(v); } }
    private int? _appVolumeNow;
    // Without a device that plays Spotify names no volume, as after a pause or a start of this plugin: then the last one, which it goes on with.
    private static string VolumeFile => Path.Combine(Log.Dir, "volume.txt");
    private int? _volumeKept = ReadVolume();
    private int _volumeSaves;
    private static int? ReadVolume() { try { return int.TryParse(File.ReadAllText(VolumeFile), out var v) && v is >= 0 and <= 100 ? v : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }
    private void KeepVolume(int v)
    {
        if (v == _volumeKept) return;
        _volumeKept = v;
        int turn = ++_volumeSaves;
        _ = Task.Delay(2000).ContinueWith(_ => { if (turn == _volumeSaves) try { File.WriteAllText(VolumeFile, v.ToString()); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } });
    }
    private DateTime _appVolumeAt = DateTime.MinValue;
    private int _appVolumeBeforeMute = 50;
    private int? _appVolumeWanted;
    private bool _appVolumeSending, _appVolumeLoading;
    private int _slack;
    private DateTime _slackAt = DateTime.MinValue;
    private readonly object _appVolumeLock = new();
    private static readonly TimeSpan AppVolumeFresh = TimeSpan.FromSeconds(30);

    /// <summary>"Volume of: Spotify app" needs the account; without it the dial uses the Windows mixer.</summary>
    private bool UsesAppVolume(Ctx c) => ApiOn && (Str(c, "volumeOf") == "spotify" || _api.Restricted); // the mixer of this PC does nothing for a speaker elsewhere

    private async Task<int?> ChangeVolume(Ctx c, int delta)
    {
        if (Direct(c) && await OnSonos() && await AskSonos(new JsonObject { ["cmd"] = "turn", ["by"] = delta / Step(c) * SonosStep(c) })) return _sonos?.Level;
        if (!UsesAppVolume(c)) return SpotifyAudio.Change(delta);
        int? now = _appVolumeWanted ?? (DateTime.UtcNow - _appVolumeAt < (_api.Restricted ? TimeSpan.FromSeconds(3) : AppVolumeFresh) ? _appVolume : null);
        now ??= await _api.PlayerVolume();
        if (now == null) return null; // no active Spotify device
        int target = Math.Clamp(now.Value + delta, 0, 100);
        if (_api.Restricted)
        {
            // Spotify's own slider goes per 10%: smaller steps add up until there is one, and the dial shows what it really is.
            if (Math.Sign(delta) != Math.Sign(_slack) || DateTime.UtcNow - _slackAt > TimeSpan.FromSeconds(2)) _slack = 0;
            _slackAt = DateTime.UtcNow;
            _slack += delta;
            if (Math.Abs(_slack) < 10) return now;
            int steps = _slack / 10;
            _slack %= 10;
            target = Math.Clamp(((int)Math.Round(now.Value / 10.0) + steps) * 10, 0, 100);
        }
        SetAppVolume(target);
        return target;
    }

    private async Task ToggleMute(Ctx c)
    {
        if (Direct(c) && await OnSonos() && await AskSonos(new JsonObject { ["cmd"] = "mute" })) return;
        if (!UsesAppVolume(c)) { SpotifyAudio.ToggleMute(); return; }
        var now = _appVolumeWanted ?? _appVolume ?? await _api.PlayerVolume();
        if (now == null) return;
        if (now > 0) { _appVolumeBeforeMute = now.Value; SetAppVolume(0); }
        else SetAppVolume(_appVolumeBeforeMute > 0 ? _appVolumeBeforeMute : 50);
    }

    /// <summary>Shows the new volume at once and sends it; while a request is under way only the last value goes next.</summary>
    private void SetAppVolume(int target)
    {
        _appVolume = target;
        _appVolumeAt = DateTime.UtcNow;
        lock (_appVolumeLock)
        {
            _appVolumeWanted = target;
            if (_appVolumeSending) return;
            _appVolumeSending = true;
        }
        _ = Task.Run(async () =>
        {
            while (true)
            {
                int v;
                lock (_appVolumeLock)
                {
                    if (_appVolumeWanted is not int w) { _appVolumeSending = false; return; }
                    v = w;
                    _appVolumeWanted = null;
                }
                bool set = !_api.Restricted && await _api.SetPlayerVolume(v);
                if (!set && !_api.Restricted && _api.LastStatus == 403)
                {
                    // The music went to such a speaker. This number was meant for where it played before, and could be far too loud there.
                    _api.Restricted = true;
                    lock (_appVolumeLock) _appVolumeWanted = null;
                    _appVolume = await _api.PlayerVolume();
                    _api.Restricted = true;
                    _appVolumeAt = DateTime.UtcNow;
                    await WithGate(RenderAll);
                    continue;
                }
                if (!set && _api.Restricted)
                {
                    int ten = (int)Math.Round(v / 10.0, MidpointRounding.AwayFromZero) * 10;
                    set = Slider.Set(ten);
                    if (_appVolumeWanted == null) _appVolume = ten;
                }
                if (!set)
                {
                    Log.Write("spotify volume: not set (status " + _api.LastStatus + (_api.Restricted ? ", and the Spotify window is not open" : "") + ")");
                    if (_appVolumeWanted == null) { _appVolume = null; _appVolumeAt = DateTime.MinValue; } // not a number that is not true
                }
                _appVolumeAt = DateTime.UtcNow;
            }
        });
    }

    /// <summary>Reads Spotify's slider in the background (it may have been moved in the app).</summary>
    private void RefreshAppVolume()
    {
        if (_appVolumeLoading || _appVolumeSending) return;
        _appVolumeLoading = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var v = await _api.PlayerVolume();
                _volumeTries = v == null ? _volumeTries + 1 : 0;
                if (v != null && !_appVolumeSending)
                {
                    bool news = v != _appVolume;
                    _appVolume = v; _appVolumeAt = DateTime.UtcNow;
                    if (news) await WithGate(async () => { foreach (var c in _contexts.Values.Where(IsVolumeDial).ToList()) await RenderAsync(c); });
                }
            }
            finally { _appVolumeLoading = false; }
        });
    }

    // ---------- Show playlists ----------

    private static readonly TimeSpan BrowseIdle = TimeSpan.FromSeconds(15);

    /// <summary>Liked Songs first, then the playlists chosen in the settings (shared by all dials).</summary>
    private List<(string Uri, string Name, string? Image)> PlaylistList()
    {
        var list = new List<(string, string, string?)> { ("liked", "Liked Songs", null) };
        if (_global?["playlists"] is JsonArray arr)
            foreach (var p in arr)
                if ((string?)p?["uri"] is { Length: > 0 } uri)
                    list.Add((uri, (string?)p["name"] ?? "Playlist", (string?)p["image"]));
        return list;
    }

    private async Task StartBrowse(Ctx c, string kind = "playlists", string uri = "")
    {
        if (kind != "playlists" || c.BrowseKind != kind) c.BrowseIndex = -1;
        c.Browse = true;
        c.BrowseKind = kind;
        c.BrowseUri = uri;
        c.Seq++; c.Count = 0; c.Taps = 0;
        c.BrowseUntil = DateTime.UtcNow + BrowseIdle;
        await RenderAsync(c);
    }

    private async Task EndBrowse(Ctx c, bool play)
    {
        if (!c.Browse) return;
        bool closed = play && SaysClosed(c);
        c.Seq++;
        var list = ListOf(c).Items;
        int index = IndexOf(c, list);
        if (FixedList(c) == null) c.Browse = false;
        else if (!play && c.BrowseKind != "library" || c.BrowseKind is "queue" or "devices") c.BrowseIndex = -1;
        await RenderAsync(c);
        if (!play) return;
        // It said "Press to open", so that is all it does.
        if (closed) { SpotifyMedia.Launch(SpotOf(c)); return; }
        if (!SpotifyMedia.IsRunning && c.BrowseKind != "devices")
        {
            SpotifyMedia.Launch(SpotOf(c));
            if (!await _media.WaitForSessionAsync(TimeSpan.FromSeconds(12))) return;
            await Task.Delay(1500);
        }
        await PlayItemAsync(c, list, index);
        await Task.Delay(400);
        await _media.RefreshAsync();
        await RenderAsync(c);
    }

    private async Task BrowseRotate(Ctx c, int ticks)
    {
        if (c.BrowseKind == "devices") _devicesUsed = DateTime.UtcNow;
        var list = ListOf(c).Items;
        if (list.Count == 0) return;
        c.BrowseIndex = Math.Clamp(IndexOf(c, list) + ticks, 0, list.Count - 1);
        c.BrowseUntil = DateTime.UtcNow + BrowseIdle;
        await RenderAsync(c);
    }

    private void BrowseDown(Ctx c)
    {
        c.Pressed = true;
        c.PressedAt = DateTime.UtcNow;
        c.HoldFired = false;
        c.BrowseUntil = DateTime.UtcNow + BrowseIdle;
        int seq = ++c.Seq;
        if (DialStack.StackLink.Stacked(c.Id)) return;
        _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Seq != seq || !c.Pressed) return;
            c.HoldFired = true;
            await EndBrowse(c, play: false); // hold = back without a choice
        }));
    }

    private async Task BrowseUp(Ctx c)
    {
        c.Pressed = false;
        bool quick = DateTime.UtcNow - c.LastUp <= ClickWindow;
        c.LastUp = DateTime.UtcNow;
        if (c.HoldFired) { c.HoldFired = false; c.Count = 0; return; }
        switch (c.BrowseGesture)
        {
            case "press1": // opened with a click: a click closes, the screen plays
                c.Count = 0;
                await EndBrowse(c, play: false);
                return;
            case "press2" or "press3": // opened with a double-click: a double-click closes, a single click plays
                c.Count = quick ? c.Count + 1 : 1;
                if (c.Count >= 2) { c.Count = 0; await EndBrowse(c, play: false); return; }
                int seq = ++c.Seq;
                _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(async () =>
                {
                    if (c.Seq != seq || c.Pressed || !c.Browse) return;
                    c.Count = 0;
                    await EndBrowse(c, play: true);
                }));
                return;
            default:
                c.Count = 0;
                await EndBrowse(c, play: true);
                return;
        }
    }

    /// <summary>A tap while the list shows: plays, unless taps opened the list; then the same tap(s) close it.</summary>
    private async Task BrowseTap(Ctx c, bool hold)
    {
        if (hold) { await EndBrowse(c, play: false); return; } // long touch = back
        c.BrowseUntil = DateTime.UtcNow + BrowseIdle;
        switch (c.BrowseGesture)
        {
            case "touch": // opened with a tap: a tap closes, a click plays
                await EndBrowse(c, play: false);
                return;
            case "touch2": // opened with a double tap: a double tap closes, a single tap plays
                int seq = ++c.TapSeq;
                if (++c.Taps >= 2) { c.Taps = 0; await EndBrowse(c, play: false); return; }
                _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(async () =>
                {
                    if (c.TapSeq != seq || c.Taps != 1 || !c.Browse) return;
                    c.Taps = 0;
                    await EndBrowse(c, play: true);
                }));
                return;
            default:
                await EndBrowse(c, play: true);
                return;
        }
    }

    // ---------- settings ----------

    private static string Str(Ctx c, string key) =>
        c.Settings[key] is JsonValue v && v.TryGetValue(out string? s) && s != null ? s
        : ActionDefaults.GetValueOrDefault(c.Action)?.GetValueOrDefault(key) ?? Defaults.GetValueOrDefault(key, "");

    /// <summary>Hold + turn: "seek" (default) or "other" (whatever plain turning does not do).</summary>
    private static bool PressSeeks(Ctx c) =>
        c.Settings["pressRotate"] is not JsonValue v || !v.TryGetValue(out string? s) || s != "other";

    private const string SpotifyGreen = "#1ED760";

    /// <summary>"Same look on": this dial's look (with the Look window's draft over it) in the shared words of <see cref="DialSize.Shared"/>.</summary>
    private static JsonObject SharedLook(Ctx c, JsonObject? draft)
    {
        var t = new Ctx { Id = c.Id, Action = c.Action, Settings = (JsonObject)c.Settings.DeepClone() };
        if (draft != null) foreach (var (k, v) in draft) if (v is JsonValue) t.Settings[k] = v.DeepClone();
        var (play, timeline, logo, _) = Indicators(t);
        return new JsonObject
        {
            ["style"] = Str(t, "look") == "player" ? "player" : "picture",
            ["ring"] = Str(t, "ring"), ["accentPlay"] = play, ["accentTimeline"] = timeline, ["accentLogo"] = logo,
        };
    }

    /// <summary>Takes a "Same look on" from another dial into this one's settings; true when they changed (save them).</summary>
    private static bool TakeLook(Ctx c)
    {
        var before = c.Settings[DialSize.LookSyncKey]?.ToJsonString();
        if (DialSize.TakeLook(c.Settings) is not { } look) return c.Settings[DialSize.LookSyncKey]?.ToJsonString() != before;
        if (DialSize.Text(look, "style") is { } style) c.Settings["look"] = style == "picture" ? "picture" : "player";
        if (DialSize.Text(look, "ring") is { } ring)
        {
            c.Settings["ring"] = ring;
            // Picture: the color ring and a Liked frame don't go together, the badge then. Player keeps its ring around the cover.
            if (ring != "off" && Look(c) == "picture" && Str(c, "likedMark") == "ring") c.Settings["likedMark"] = "badge";
        }
        foreach (var k in new[] { "accentPlay", "accentTimeline", "accentLogo" })
            if (DialSize.Flag(look, k) is { } b) c.Settings[k] = b;
        return true;
    }

    /// <summary>
    /// How the dial shows which app it is; any combination can be on. Older settings stored one choice in
    /// "accent" (play / timeline / logo / off): that choice is the starting point until a box is ticked.
    /// </summary>
    private static (bool Play, bool Timeline, bool Logo, bool LogoGreen) Indicators(Ctx c)
    {
        var old = c.Settings["accent"] is JsonValue a && a.TryGetValue(out string? s) && s != null ? s : null;
        bool Flag(string key, string choice) =>
            c.Settings[key] is JsonValue v && v.TryGetValue(out bool b) ? b : old == null || old == choice; // new dials: all on
        bool green = c.Settings["accentLogoColor"] is JsonValue g && g.TryGetValue(out bool gb) && gb; // off: a white logo, as before
        return (Flag("accentPlay", "play"), Flag("accentTimeline", "timeline"), Flag("accentLogo", "logo"), green);
    }

    /// <summary>The screen while Spotify runs: picture (the default) or player (like the official dial). Compact (gone) shows the player.</summary>
    private static string Look(Ctx c) => Str(c, "look") == "picture" ? "picture" : "player";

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

    /// <summary>Settings a dial needs before it is used; true when they changed and must be saved.</summary>
    /// <summary>Until 2.8.2 "showNext" was on or off; off had the song.</summary>
    private static bool AboveVolume(JsonObject s)
    {
        if (s["showNext"] is not JsonValue v || !v.TryGetValue<bool>(out var on)) return false;
        s["showNext"] = on ? "next" : "song";
        return true;
    }

    private static bool Prepare(Ctx c) => !c.IsKey && ((c.Action == VolumeAction && AboveVolume(c.Settings)) | (c.Action == PlayerAction && PinDefaults(c.Settings)) | DialSize.EnsureId(c.Settings));

    private async Task HandleAsync(JsonObject msg)
    {
        var ev = (string?)msg["event"];
        var context = (string?)msg["context"];
        var payload = msg["payload"] as JsonObject;
        if (ev == "didReceiveGlobalSettings")
        {
            _global = payload?["settings"] as JsonObject ?? new();
            Log.Write("account: " + (!AccountOn ? "off" : _api.LoggedIn ? "on, " + _api.Name : "on, not logged in"));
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
                (_piContext, _piAt) = (context, DateTime.UtcNow);
                if (_contexts.TryGetValue(context, out var shown))
                {
                    await TakeNew(shown);
                    await CopyRowLook(LyricsRow(shown)[0], shown); // the panel shows what you see on the dials
                }
                return;
            // The settings of a dial in a Hold Dial Stack: Stream Deck keeps the account settings for this plugin only,
            // so they are read and saved here. Nothing is sent before Stream Deck gave them.
            case "getGlobalSettings" when _global != null:
                await SendAsync(new JsonObject { ["event"] = "didReceiveGlobalSettings", ["context"] = context, ["payload"] = new JsonObject { ["settings"] = _global.DeepClone() } });
                return;
            case "setGlobalSettings" when _global != null && payload != null:
                _global = (JsonObject)payload.DeepClone();
                await SendAsync(new JsonObject { ["event"] = "setGlobalSettings", ["context"] = _uuid, ["payload"] = payload.DeepClone() });
                return;
            case "willAppear":
                if ((string?)msg["action"] is not { } action || !action.StartsWith(Prefix, StringComparison.Ordinal)) return;
                bool key = (string?)payload?["controller"] == "Keypad";
                var c = new Ctx { Id = context, Action = action, IsKey = key, Device = (string?)msg["device"] ?? "", Settings = payload?["settings"] as JsonObject ?? new(), Column = (int?)payload?["coordinates"]?["column"] ?? 0, Row = (int?)payload?["coordinates"]?["row"] ?? -1 };
                if (_contexts.TryGetValue(context, out var before)) { before.Gone = true; before.Motion?.Stop(); }
                _contexts[context] = c;
                KeepSpot(c);
                c.Blank = c.Settings.Count == 0;
                Moved(context, PlaceOf(c));
                if (FixedList(c) is { } kind) { c.Browse = true; c.BrowseKind = kind; c.BrowseUri = CollectionOf(c); }
                if (Prepare(c) | (!key && TakeLook(c)))
                    await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = context, ["payload"] = c.Settings.DeepClone() });
                await SendDialIcon(c);
                if (InBlock(c)) { LayoutSoon(); return; } // drawn when the others of its block are there too
                // Once for a whole page: it takes some 10 ms, and the last of 30 keys would wait for all before it.
                if (DateTime.UtcNow - _freshAt > TimeSpan.FromSeconds(.4)) { await _media.RefreshAsync(); _freshAt = DateTime.UtcNow; }
                if (c.Action == LyricsAction && !key && BoldDial.On(c.Id, c.Settings)) LyricsSoon(); // together with the one beside it, as the words run on
                else await RenderAsync(c);
                BlocksChanged(c);
                await TakeNew(c);
                return;
            case "willDisappear":
                if (_contexts.Remove(context, out var gone))
                {
                    gone.Seq++; gone.TapSeq++; gone.Pressed = false; gone.Gone = true; // cancels pending clicks/holds
                    gone.Motion?.Stop();
                    Moved(context, PlaceOf(gone));
                    if (InBlock(gone)) LayoutSoon();
                    BlocksChanged(gone);
                }
                return;
        }

        if (!_contexts.TryGetValue(context, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                int size = CoverSize(ctx);
                var was = ctx.Settings;
                ctx.Settings = payload?["settings"] as JsonObject ?? new();
                KeepSpot(ctx);
                if (FixedList(ctx) != null) { ctx.BrowseUri = CollectionOf(ctx); ctx.BrowseIndex = -1; }
                if (Prepare(ctx))
                    await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = context, ["payload"] = ctx.Settings.DeepClone() });
                ctx.Sent.Clear();
                ctx.Picture = "";
                ctx.Motion?.Forget();
                if (InBlock(ctx)) { await ShareWithBlock(ctx, size); await LayoutBlocks(); }
                else
                {
                    await ShareWithRow(ctx, was);
                    await RenderAsync(ctx);
                }
                if (context == _piContext) await SendSizeAsync(context);
                break;
            case "keyDown": await KeyDown(ctx); break;
            case "keyUp": await KeyUp(ctx); break;
            case "dialDown": if (ctx.Browse) BrowseDown(ctx); else OnDown(ctx); break;
            case "dialUp": if (ctx.Picking) await PlayPick(ctx); else if (ctx.Browse) await BrowseUp(ctx); else await OnUp(ctx); break;
            case "stackCancel":
                // In a Hold Dial Stack: this press became the hold that goes to the next dial.
                if (ctx.Picking) EndPick(ctx);
                ctx.Pressed = false; ctx.HoldFired = false; ctx.Turned = false; ctx.Count = 0; ctx.Seq++;
                break;
            case "dialRotate":
                if (await PickSong(ctx, (int?)payload?["ticks"] ?? 0)) break;
                if (ctx.Browse) await BrowseRotate(ctx, (int?)payload?["ticks"] ?? 0);
                else await OnRotate(ctx, (int?)payload?["ticks"] ?? 0);
                break;
            case "touchTap" when ctx.Browse:
                int tapped = (int?)payload?["tapPos"]?[1] ?? 50;
                if (ctx.Band.Bottom > 0 && (bool?)payload?["hold"] != true && (tapped < ctx.Band.Top || tapped > ctx.Band.Bottom)) { await BrowseRotate(ctx, tapped < ctx.Band.Top ? -1 : 1); break; }
                await BrowseTap(ctx, (bool?)payload?["hold"] ?? false);
                break;
            case "touchTap":
                bool hold = (bool?)payload?["hold"] ?? false;
                int x = (int?)payload?["tapPos"]?[0] ?? 0;
                if (hold) { ctx.Taps = 0; ctx.TapSeq++; } // a tap that still waits for a second one does nothing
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
        if (DialStack.StackLink.Stacked(c.Id)) return; // in a Hold Dial Stack a hold goes to the next dial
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

        bool more2 = Str(c, "press2") != "none" || (Str(c, "pressClickHold") != "none" && !DialStack.StackLink.Stacked(c.Id)), more3 = Str(c, "press3") != "none";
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
        var turn = c.Action == LyricsAction && !c.Pressed ? TurnOf(c) : "";
        if (c.Action == LyricsAction && c.Pressed) { await ShiftLyrics(c, ticks); return; }
        if (turn == "scroll") { await ScrollLyrics(c, ticks); return; }
        if (turn == "seek" || c.Pressed && (IsVolumeDial(c) ? Str(c, "pressTurn") == "seek" : PressSeeks(c)))
        {
            var s = _media.State;
            if (!SpotifyMedia.IsRunning || !s.HasSession || !s.CanSeek || s.Duration <= TimeSpan.Zero) return;
            var from = DateTime.UtcNow < c.SeekUntil ? c.SeekTarget : s.Position;
            var target = from + TimeSpan.FromSeconds(ticks * SeekStep(c));
            if (target < TimeSpan.Zero) target = TimeSpan.Zero;
            if (target > s.Duration) target = s.Duration - TimeSpan.FromSeconds(1);
            c.SeekTarget = target;
            c.SeekUntil = DateTime.UtcNow + TimeSpan.FromSeconds(1.5);
            var row = ShowsSeek(c) ? LyricsRow(c) : new() { c };
            if (ShowsSeek(c)) foreach (var o in row) (o.SeekTarget, o.SeekUntil, o.ScrollLine) = (c.SeekTarget, c.SeekUntil, null);
            Log.Write($"seek: {Clock(from)} -> {Clock(target)}");
            try { await _media.Seek(target); } catch (Exception e) { Log.Write("seek: " + e.Message); }
            await InOneFrame(async () => { foreach (var o in row) await RenderAsync(o); });
            return;
        }
        bool volume = turn.Length > 0 ? turn == "volume" : PreferVolume(c) != c.Pressed;
        if (volume)
        {
            if (!SpotifyMedia.IsRunning) return;
            if (await ChangeVolume(c, ticks * Step(c)) == null) return;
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
        if (gesture is "press1" or "touch" && ShowsLyrics(c) && await JumpToLine(c)) return;
        switch (action)
        {
            case "showPlaylists" or "showQueue" or "showSongs" or "showDevices" when !c.IsKey:
                c.BrowseGesture = gesture;
                await StartBrowse(c, action switch { "showQueue" => "queue", "showSongs" => "songs", "showDevices" => "devices", _ => "playlists" }, PlaylistOf(c, gesture));
                return;
            case "showLyrics" when c.Action == PlayerAction:
                if (!_lyricsOn.Remove(c.Id)) { _lyricsOn.Add(c.Id); c.LyricsOf = ""; }
                _lyricsShown = _contexts.Values.Any(ShowsLyrics);
                await RenderAsync(c);
                return;
            case "page":
                int page = Number(c, gesture + "Page", 1);
                _ = Task.Run(async () =>
                {
                    try { await StanRemote.Remote.Ask("pages", new JsonObject { ["cmd"] = "go", ["page"] = page }, 4); }
                    catch (Exception e) { Log.Write("page: " + e.Message); await AlertAsync(c); }
                });
                return;
            case "sleep":
                ToggleSleep(Number(c, gesture + "Minutes", 30), "stop");
                await RenderAll();
                return;
            case "item" when c.Action == DeviceAction:
                if (c.IsKey && Str(c, "device2Id").Length > 0) { await PressDevice(c); return; }
                await PressItemAsync(c);
                await RenderAsync(c);
                return;
        }

        if (!SpotifyMedia.IsRunning)
        {
            // Like the official plugin: anything wakes Spotify up; play/pause also starts the music.
            SpotifyMedia.Launch(SpotOf(c));
            if (action is "playPause" or "play" or "playlist" or "collection" && await _media.WaitForSessionAsync(TimeSpan.FromSeconds(12)))
            {
                await Task.Delay(1500);
                if (action == "playlist") await PlayPlaylistAsync(c, PlaylistOf(c, gesture));
                else if (action == "collection") await PlayPlaylistAsync(c, CollectionOf(c));
                else await _media.Play();
            }
            return;
        }

        await _media.RefreshAsync();
        switch (action)
        {
            case "playPause": await _media.PlayPause(); break;
            case "play": await _media.Play(); break;
            case "pause": await _media.Pause(); break;
            case "seekForward" or "seekBack":
                var at = _media.State;
                if (!at.CanSeek || at.Duration <= TimeSpan.Zero) break;
                var to = at.Now + TimeSpan.FromSeconds(action == "seekBack" ? -SeekStep(c) : SeekStep(c));
                await _media.Seek(to < TimeSpan.Zero ? TimeSpan.Zero : to >= at.Duration ? at.Duration - TimeSpan.FromSeconds(1) : to);
                break;
            case "addTo":
                bool added = await ToggleInPlaylistAsync(c.Action == AddToAction ? Str(c, "playlist") : Str(c, gesture + "Playlist"));
                if (!added) await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });
                break;
            case "collection": await PlayPlaylistAsync(c, CollectionOf(c)); break;
            case "item": await PressItemAsync(c); break;
            case "next": await _media.Next(); break;
            case "previous": await _media.Previous(); break;
            case "shuffle": await _media.ToggleShuffle(); break;
            case "repeat": await _media.CycleRepeat(); break;
            case "like":
                // With the account: through the Web API. Without: Spotify's own shortcut for "Save to Liked Songs"
                // (it toggles: a second time removes the song again).
                bool liked = ApiOn ? await ToggleLikedAsync() : SpotifyWindow.SendShortcut(0x42, alt: true, shift: true);
                if (!liked) await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });
                break;
            case "volumeUp": await ChangeVolume(c, Step(c)); c.VolumeUntil = DateTime.UtcNow + VolumeShown; break;
            case "volumeDown": await ChangeVolume(c, -Step(c)); c.VolumeUntil = DateTime.UtcNow + VolumeShown; break;
            case "mute": await ToggleMute(c); c.VolumeUntil = DateTime.UtcNow + VolumeShown; break;
            case "window": SpotifyWindow.Toggle(SpotOf(c)); break;
            case "playlist":
                await PlayPlaylistAsync(c, PlaylistOf(c, gesture));
                break;
        }
        if (c.IsKey) await RenderAll(); // the press shows at once on every key
        await Task.Delay(150);
        await _media.RefreshAsync();
        await RenderAll();
        if (c.VolumeUntil > DateTime.UtcNow && c.VolumeUntil != DateTime.MaxValue)
            _ = Task.Delay(VolumeShown + TimeSpan.FromMilliseconds(50)).ContinueWith(_ => WithGate(() => RenderAsync(c)));
    }

    // ---------- display ----------

    private static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private async Task RenderBrowse(Ctx c)
    {
        if (c.Action == QueueAction && c.BrowseKind == "queue" && Str(c, "show") != "wheel") { await RenderComing(c); return; }
        await UseLayout(c, "layouts/browse.json");
        var (list, empty) = ListOf(c);
        int i = IndexOf(c, list);
        Func<Task> loaded = () => WithGate(async () => { if (c.Browse) await RenderAsync(c); });
        string Cover(int n) => c.BrowseKind == "devices" ? "imgs/glyphs/device.svg" : PlaylistCovers.Get(list[n], loaded) ?? Icons.Get("noArtwork");
        string sub = list.Count == 0 ? c.BrowseKind == "songs" ? Str(c, "uriName") : ""
            : c.BrowseKind == "queue" && i == 0 ? c.Picking ? "Keep playing" : "Playing now"
            : c.BrowseKind == "devices" && DeviceSub(list[i]) is { Length: > 0 } about ? about
            : list[i].Sub.Length > 0 ? list[i].Sub : $"{i + 1} / {list.Count}";
        // A wheel: the previous one small above, the chosen one larger in the middle, the next one small below.
        bool hasPrev = i > 0, hasNext = i < list.Count - 1;
        var items = new Dictionary<string, JsonObject>
        {
            ["base"] = new() { ["opacity"] = DialSize.IsPanel(c.Settings) ? 0 : 1 },
            ["prevCover"] = new() { ["value"] = hasPrev ? Cover(i - 1) : "imgs/black.svg", ["opacity"] = hasPrev ? 0.45 : 0 },
            ["prevName"] = new() { ["value"] = hasPrev ? NameOf(c, list[i - 1]) : "" },
            ["cover"] = new() { ["value"] = list.Count > 0 ? Cover(i) : Icons.Get("noArtwork") },
            ["name"] = new() { ["value"] = list.Count > 0 ? NameOf(c, list[i]) : empty },
            ["position"] = new() { ["value"] = sub },
            ["nextCover"] = new() { ["value"] = hasNext ? Cover(i + 1) : "imgs/black.svg", ["opacity"] = hasNext ? 0.45 : 0 },
            ["nextName"] = new() { ["value"] = hasNext ? NameOf(c, list[i + 1]) : "" },
            ["ring"] = new() { ["value"] = PanelArt.Ring(FixedList(c) != null ? RingColor(c) : null, DialSize.IsPanel(c.Settings), 1f) },
        };
        await SendChanged(c, items);
    }

    /// <summary>The queue as a list: the next song large, the two after it below. Turning moves the list up.</summary>
    private async Task RenderComing(Ctx c)
    {
        await UseLayout(c, "layouts/lyrics.json");
        var (list, empty) = ListOf(c);
        int i = IndexOf(c, list);
        Func<Task> loaded = () => WithGate(async () => { if (c.Browse) await RenderAsync(c); });
        bool panel = DialSize.IsPanel(c.Settings);
        if (list.Count > 1 && Str(c, "show") is not ("cover" or "covers"))
        {
            // What plays is on the keys and the other dials already: the list starts at the next song.
            int at = Math.Max(1, i) - 1, first = Math.Clamp(at - 1, 0, Math.Max(0, list.Count - 4));
            var all = list.Skip(1).Select((x, n) => new QueueArt.Row(BlockArt.Short(x.Name), x.Sub, n >= first && n < first + 3 ? PlaylistCovers.Get(x, loaded) : null)).ToList();
            var now = $"{at}/{all.Count}|{string.Join('|', all.Skip(first).Take(3).Select(r => $"{r.Name}/{r.Sub}/{r.Cover?.GetHashCode()}"))}|{panel}";
            if (c.ListPicture.Sig != now) (c.ListPicture, c.Band) = QueueArt.Scroll(all, at, panel) is var p ? ((now, p.Url), (p.Top, p.Bottom)) : default;
            await SendQueue(c, panel);
            return;
        }
        c.Band = default;
        var rows = list.Skip(i).Take(3).Select((x, n) => new QueueArt.Row(BlockArt.Short(x.Name), i + n == 0 ? "Playing now" : x.Sub, PlaylistCovers.Get(x, loaded))).ToList();
        var sig = $"{string.Join('|', rows.Select(r => $"{r.Name}/{r.Sub}/{r.Cover?.GetHashCode()}"))}|{empty}|{panel}|{Str(c, "show")}";
        if (c.ListPicture.Sig != sig) c.ListPicture = (sig, QueueArt.Draw(rows, empty, panel, Str(c, "show")));
        await SendQueue(c, panel);
    }

    private async Task SendQueue(Ctx c, bool panel)
    {
        await SendChanged(c, new()
        {
            ["base"] = new() { ["opacity"] = panel ? 0 : 1 },
            ["canvas"] = new() { ["value"] = c.ListPicture.Url },
            ["ring"] = new() { ["value"] = PanelArt.Ring(RingColor(c), panel, 1f) },
        });
    }

    private async Task SendChanged(Ctx c, Dictionary<string, JsonObject> items)
    {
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

    private const string LikedGreen = "#1ED760";

    /// <summary>
    /// How a liked song shows (Look → Liked mark), in both styles:
    /// ring: Player a green edge on the cover (on it, not around it: clear of the color ring), Picture a green frame around the picture (the panel's shape in
    /// Size Panel, the screen's edge in Full); badge and dot: Player on the cover's top corner, Picture after the
    /// title (the small Spotify logo sits after the artist, the shorter line); check before the artist;
    /// artist in green; or nothing.
    /// </summary>
    private const string SpotifyRing = "#1DB954";

    /// <summary>Look → Color ring: Spotify green (the default), off or your own color.</summary>
    private static string? RingColor(Ctx c) => PanelArt.RingColor(Str(c, PanelArt.RingKey), SpotifyRing);

    private static void AddLikedMark(Ctx c, Dictionary<string, JsonObject> items, string look, bool liked)
    {
        var mark = Str(c, "likedMark");
        if (mark is not ("badge" or "ring" or "dot" or "check" or "artist" or "logo" or "off")) mark = "ring";
        // Picture with the color ring on: a frame along the edge says "this is Spotify", not "liked", so the liked song
        // gets the badge (a green check). Player's ring sits around the small cover, apart from the color ring: it stays.
        if (mark == "ring" && look == "picture" && RingColor(c) != null) mark = "badge";
        const string textKey = "artist";
        double textOpacity = look == "picture" ? 0.75 : 0.7;
        var text = items.TryGetValue(textKey, out var t) ? (string?)t["value"] ?? "" : "";

        items["liked"] = new() { ["value"] = "imgs/liked-badge.svg", ["opacity"] = liked && mark == "badge" ? 1 : 0 };
        items["likedRing"] = look == "picture"
            ? new() { ["value"] = DialSize.IsPanel(c.Settings) ? "imgs/liked-frame-panel.svg" : "imgs/liked-frame-full.svg", ["opacity"] = liked && mark == "ring" ? 1 : 0 }
            : new() { ["opacity"] = liked && mark == "ring" ? 1 : 0 };
        items["likedDot"] = new() { ["opacity"] = liked && mark == "dot" ? 1 : 0 };
        // Logo: the small white Spotify logo (App indicator) turns green for a liked song.
        if (liked && mark == "logo" && items.TryGetValue("badge", out var logo)) logo["value"] = "imgs/badge-spotify-green.svg";
        bool check = liked && mark == "check";
        bool green = liked && mark == "artist";
        items["likedCheck"] = new() { ["opacity"] = check ? 1 : 0 };
        items[textKey] = new()
        {
            ["value"] = text,
            ["opacity"] = check ? 0 : green ? 1 : textOpacity,
            ["color"] = green ? LikedGreen : "#FFFFFF",
        };
        // The check needs the text a little to the right: a second, shifted copy takes over.
        items[textKey + "Liked"] = new() { ["value"] = check ? text : "", ["opacity"] = check ? textOpacity : 0 };
    }

    private static readonly System.Drawing.Rectangle FullScreen = new(0, 0, 200, 100), VolumePanelRect = new(0, 52, 200, 48);
    private static readonly string PluginDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));

    /// <summary>
    /// A picture for an item that reaches the screen's edge. Look → Size Panel cuts it to the touch-strip
    /// background's rounded panel; Full leaves it whole. <paramref name="opaque"/>: black under it (the
    /// "not running" cover), since the layout no longer paints a black background there.
    /// </summary>
    private static string? Fit(Ctx c, string image, System.Drawing.Rectangle item, bool opaque = false)
    {
        var fill = opaque ? System.Drawing.Color.Black : (System.Drawing.Color?)null;
        if (DialSize.IsPanel(c.Settings)) return PanelArt.Cut(image, item, PluginDir, fill);
        return opaque ? PanelArt.Flatten(image, item, PluginDir, System.Drawing.Color.Black) : image;
    }

    private DateTime _freshAt;

    /// <summary>What a dial shows: Spotify now, or made up for a preview in the Look window.</summary>
    private sealed record View(bool Running, MediaState S, TimeSpan Position, bool ShowVolume, int? Volume, bool Muted, bool Liked);

    private async Task RenderAsync(Ctx c)
    {
        if (!_contexts.ContainsKey(c.Id)) return; // action was removed while a timer was pending
        if (c.IsKey) { await RenderKey(c); return; }
        if (BoldDial.On(c.Id, c.Settings))
        {
            c.Layout = null; c.Sent.Clear(); // for when it gets its own look back
            if (c.Browse && c.JustCame && !SaysClosed(c) && ListOf(c) is { Item1.Count: 0, Item2: "Loading…" })
            {
                // Most often it is there in a moment: what the dial showed stays until then.
                if (!c.Waits) { c.Waits = true; _ = Task.Delay(850).ContinueWith(_ => WithGate(() => RenderAsync(c))); }
                return;
            }
            if (SaysClosed(c)) BoldDial.Show(c.Id, c.Settings, SendAsync, BoldClosed);
            else if (c.Browse) BoldDial.Show(c.Id, c.Settings, SendAsync, c.BrowseKind == "library" ? BoldLibrary(c) : BoldList(c));
            else if (IsVolumeDial(c)) await RenderVolumeDial(c);
            else if (ShowsLyrics(c)) await RenderLyrics(c);
            else BoldDial.Show(c.Id, c.Settings, SendAsync, BoldSong(c));
            return;
        }
        if (c.Browse) { await (c.BrowseKind == "library" ? RenderLibrary(c) : RenderBrowse(c)); return; }
        if (IsVolumeDial(c)) { await RenderVolumeDial(c); return; }
        if (ShowsLyrics(c)) { await RenderLyrics(c); return; }
        var s = _media.State;
        bool running = SpotifyRuns();
        bool showVolume = running && DateTime.UtcNow < c.VolumeUntil;
        bool appVolume = UsesAppVolume(c);
        if (showVolume && appVolume && !(Direct(c) && _sonos != null) && DateTime.UtcNow - _appVolumeAt > AppVolumeFresh) RefreshAppVolume();
        int? volume = !showVolume ? null : VolumeNow(c);
        bool muted = showVolume && MutedNow(c);
        showVolume &= volume != null;
        bool seeking = DateTime.UtcNow < c.SeekUntil;
        if (seeking) showVolume = false;
        var view = new View(running, s, seeking ? c.SeekTarget : s.Position, showVolume, volume, muted, ApiOn && _liked == true);

        var (layout, items) = Draw(c, view);
        if (c.Layout != layout)
        {
            c.Layout = layout;
            c.Sent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }
        await SendChanged(c, items);
    }

    /// <summary>The layout and items for a dial with these settings showing <paramref name="v"/>.</summary>
    private (string Layout, Dictionary<string, JsonObject> Items) Draw(Ctx c, View v)
    {
        var s = v.S;
        bool running = v.Running, showVolume = v.ShowVolume, muted = v.Muted;
        int? volume = v.Volume;
        bool hasTrack = running && s.HasSession && s.Title.Length > 0;
        var position = v.Position;
        int progress = s.Duration.TotalSeconds > 0 ? (int)Math.Round(100 * position.TotalSeconds / s.Duration.TotalSeconds) : 0;
        string titleText = hasTrack ? BlockArt.Short(s.Title) : running ? "Nothing playing" : "";

        var look = Look(c);
        var show = Indicators(c);
        var layout = look == "picture" && show.Logo ? "layouts/picture-logo.json" : $"layouts/{look}.json";

        var items = new Dictionary<string, JsonObject>
        {
            ["overlay"] = new() { ["value"] = Fit(c, Icons.Get("notRunning"), FullScreen, opaque: true), ["opacity"] = running ? 0 : 1 },
            ["time"] = new() { ["value"] = hasTrack ? Clock(position) : "", ["opacity"] = showVolume ? 0 : 1 },
            ["duration"] = new() { ["value"] = hasTrack ? Clock(s.Duration) : "", ["opacity"] = showVolume ? 0 : 1 },
            ["progress"] = new() { ["value"] = Math.Clamp(progress, 0, 100), ["bar_fill_c"] = show.Timeline ? SpotifyGreen : "#FFFFFF", ["opacity"] = showVolume ? 0 : (show.Timeline ? 1 : 0.8) },
            ["playIcon"] = new() { ["value"] = Icons.Get(s.Playing ? "pause" : "play", show.Play ? SpotifyGreen : null) },
            ["volumeIcon"] = new() { ["value"] = Icons.Volume(volume, muted), ["opacity"] = showVolume ? 1 : 0 },
            ["volumeLevel"] = new() { ["value"] = muted ? "Mute" : $"{volume ?? 0}%", ["opacity"] = showVolume ? 1 : 0 },
            // Colour is for the timeline; the volume bar is always white (grey when muted), like App Volume.
            ["volumeBar"] = new() { ["value"] = volume ?? 0, ["bar_fill_c"] = muted ? "#555555" : "#FFFFFF", ["opacity"] = showVolume ? 1 : 0 },
        };
        // The small logo: white like the other icons, or in Spotify green (App indicator → Logo in Spotify green).
        items["badge"] = new() { ["value"] = show.LogoGreen ? "imgs/badge-spotify-green.svg" : "imgs/badge-spotify.svg", ["opacity"] = show.Logo && hasTrack ? 1 : 0 };
        // Size Full: black under the player, so nothing of the touch-strip background shows through.
        if (look == "player") items["base"] = new() { ["opacity"] = DialSize.IsPanel(c.Settings) ? 0 : 1 };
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
        switch (look)
        {
            case "player":
                items["artwork"] = new() { ["value"] = hasTrack && s.Artwork != null ? s.Artwork : Icons.Get("noArtwork") };
                items["title"] = new() { ["value"] = titleText };
                items["artist"] = new() { ["value"] = hasTrack ? Below(c, s) : "" };
                break;
            case "picture":
                items["backdrop"] = new() { ["value"] = Fit(c, (hasTrack ? (showVolume ? s.BackdropDim : s.Backdrop) : null) ?? "imgs/black.svg", FullScreen) };
                // Calm, dark base under the volume.
                items["volumePanel"] = new() { ["value"] = Fit(c, "imgs/panel.svg", VolumePanelRect), ["opacity"] = showVolume ? 1 : 0 };
                items["title"] = new() { ["value"] = titleText };
                items["artist"] = new() { ["value"] = hasTrack ? Below(c, s) : "" };
                break;
        }
        AddLikedMark(c, items, look, v.Liked && hasTrack);
        // Look → Color ring: Spotify green around the dial (faint while Spotify is closed), your own color, or none.
        items["ring"] = new() { ["value"] = PanelArt.Ring(RingColor(c), DialSize.IsPanel(c.Settings), v.Running ? 1f : 0.4f) };
        return (layout, items);
    }
}
