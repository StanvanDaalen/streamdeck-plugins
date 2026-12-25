using System.Text.Json.Nodes;
using GameVolume;

namespace StanSpotify;

/// <summary>Everything besides the player dial: the lists (queue, songs, search, devices), lyrics, the sleep timer and the keys.</summary>
internal sealed partial class Plugin
{
    private const string Prefix = "com.stan.spotify.";
    private const string LyricsAction = Prefix + "lyrics", QueueAction = Prefix + "queue", CollectionAction = Prefix + "collection",
        SearchAction = Prefix + "search", DeviceAction = Prefix + "device", PlaybackAction = Prefix + "playback",
        NowPlayingAction = Prefix + "nowplaying", ShuffleAction = Prefix + "shuffle", RepeatAction = Prefix + "repeat",
        VolumeAction = Prefix + "volume", LikeAction = Prefix + "like", AddToAction = Prefix + "addto",
        SleepAction = Prefix + "sleep", WindowAction = Prefix + "window";

    /// <summary>Defaults of the other actions, before <see cref="Defaults"/>. Keep in step with DEFAULTS in extra.html.</summary>
    private static readonly Dictionary<string, Dictionary<string, string>> ActionDefaults = new()
    {
        [LyricsAction] = new()
        {
            ["press1"] = "playPause", ["press2"] = "next", ["press3"] = "previous", ["pressHold"] = "none",
            ["touch"] = "playPause", ["touch2"] = "none", ["touchHold"] = "like", ["turn"] = "scroll", ["align"] = "left", ["look"] = "player",
        },
        [NowPlayingAction] = new() { ["press1"] = "playPause", ["press2"] = "next", ["press3"] = "previous", ["pressHold"] = "window" },
        [PlaybackAction] = new() { ["command"] = "playPause" },
        [VolumeAction] = new() { ["command"] = "volumeUp" },
        [SearchAction] = new() { ["searchType"] = "track" },
        [SleepAction] = new() { ["whileRunning"] = "stop" },
    };

    private static bool Flag(Ctx c, string key, bool fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;

    private static int Number(Ctx c, string key, int fallback) =>
        c.Settings[key] is JsonValue v ? v.TryGetValue(out int i) ? i : v.TryGetValue(out string? s) && int.TryParse(s, out var p) ? p : fallback : fallback;

    // ---------- lists ----------

    /// <summary>The list a dial of its own always shows; null for the other dials and for keys.</summary>
    private static string? FixedList(Ctx c) => c.IsKey ? null : c.Action switch
    {
        QueueAction => "queue", CollectionAction => "songs", SearchAction => "search", DeviceAction => "devices", _ => null,
    };

    private sealed class ListState
    {
        public List<ListItem>? Items;
        public DateTime At = DateTime.MinValue;
        public bool Loading;
        public string Song = ""; // the queue: the song it was read at
    }

    private readonly Dictionary<string, ListState> _lists = new();
    private static readonly TimeSpan ListRetry = TimeSpan.FromSeconds(45);

    /// <summary>A list from Spotify as it is known now; asked again in the background when it is older than <paramref name="maxAge"/>.</summary>
    private ListState Load(string key, TimeSpan maxAge, Func<Task<List<ListItem>?>> fetch)
    {
        if (!_lists.TryGetValue(key, out var state)) _lists[key] = state = new();
        if (state.Loading || !ApiOn || _api.RateLimited || DateTime.UtcNow - state.At < (state.Items == null ? ListRetry : maxAge)) return state;
        state.Loading = true;
        state.At = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            List<ListItem>? items = null;
            try { items = await fetch(); }
            catch (Exception e) { Log.Write($"list {key}: {e.Message}"); }
            await WithGate(async () =>
            {
                state.Loading = false;
                if (items != null) state.Items = items;
                else Log.Write($"list {key}: no answer (status {_api.LastStatus})");
                await RenderAll();
            });
        });
        return state;
    }

    private async Task RenderAll() { foreach (var c in _contexts.Values.ToList()) await RenderAsync(c); }

    private static string SongKey(MediaState s) => s.Title + "\n" + s.Artist;

    private bool _queuePlaying;

    /// <summary>What plays, then the queue. Read again at every new song, and now and then (sooner after Spotify was in front).</summary>
    private ListState QueueList()
    {
        var s = _media.State;
        if (!_lists.TryGetValue("queue", out var state)) _lists["queue"] = state = new();
        var song = SongKey(s);
        if (state.Song != song && !state.Loading)
        {
            state.Song = song;
            // The new song is usually next in the list: show that at once, Spotify's answer follows.
            int i = state.Items?.FindIndex(x => SpotifyApi.Same(x.Name, s.Title)) ?? -1;
            if (i > 0) state.Items = state.Items!.Skip(i).ToList();
            state.At = DateTime.MinValue;
        }
        // Paused for a while Spotify knows no queue; it does again once the music plays.
        if (s.Playing && !_queuePlaying && !state.Loading) state.At = DateTime.MinValue;
        _queuePlaying = s.Playing;
        var age = !s.Playing ? TimeSpan.FromMinutes(10) : state.Items is { Count: 0 } ? TimeSpan.FromSeconds(30) : DateTime.UtcNow - _spotifyFrontAt < SpotifyFrontRecent ? LikedRecheck : LikedRecheckIdle;
        var title = s.Title;
        return Load("queue", age, async () =>
        {
            (ListItem? Now, List<ListItem> Next)? answer = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Task.Delay(700); // Spotify's servers run a little behind the app
                answer = await _api.Queue();
                if (answer?.Now is not { } now || SpotifyApi.Same(now.Name, title)) break;
            }
            if (answer is not { } q) return null;
            return q.Now == null && q.Next.Count == 0 ? new() : q.Next.Prepend(q.Now ?? new ListItem("", "Nothing playing")).ToList();
        });
    }

    private ListState SongList(string uri) => Load("songs:" + uri, TimeSpan.FromMinutes(20), () => _api.Songs(uri));

    private ListState SearchList(Ctx c)
    {
        string text = Str(c, "searchText").Trim(), type = Str(c, "searchType");
        return text.Length == 0 ? new ListState() : Load($"search:{type}:{text}", TimeSpan.FromHours(12), () => _api.Search(text, type));
    }

    private ListState DeviceList() => Load("devices", _media.State.Playing ? TimeSpan.FromSeconds(60) : TimeSpan.FromMinutes(5), async () =>
        (await _api.Devices())?.Select(d => new ListItem(d.Id, d.Name, d.Active ? "Playing here" : d.Type)).ToList());

    /// <summary>The playlist, album, … chosen for a Play playlist key or dial.</summary>
    private static string CollectionOf(Ctx c) => Str(c, "uri") is { Length: > 0 } uri ? uri : "liked";

    /// <summary>The list on this dial, and what to say when it is empty.</summary>
    private (List<ListItem> Items, string Empty) ListOf(Ctx c)
    {
        if (c.BrowseKind == "playlists")
            return (PlaylistList().Select(p => new ListItem(p.Uri, p.Name, "", p.Image)).ToList(), "");
        if (!ApiOn) return (new(), "Log in to Spotify first");
        if (c.BrowseKind == "search" && Str(c, "searchText").Trim().Length == 0) return (new(), "Choose a search");
        var state = c.BrowseKind switch
        {
            "queue" => QueueList(),
            "devices" => DeviceList(),
            "search" => SearchList(c),
            _ => SongList(c.BrowseUri),
        };
        if (state.Items is { Count: > 0 } items) return (items, "");
        string empty = _api.RateLimited ? "Spotify is paused for now"
            : state.Loading ? "Loading…"
            : c.BrowseKind switch
            {
                "queue" => "Nothing playing",
                "devices" => "No devices found",
                "search" => state.Items == null ? "No answer from Spotify" : "Nothing found",
                _ => state.Items == null ? "Press to play" : "No songs",
            };
        return (new(), empty);
    }

    /// <summary>Where a list starts: the queue at the next song, the devices at the one in use.</summary>
    private static int StartOf(Ctx c, List<ListItem> list) => c.BrowseKind switch
    {
        "queue" => Math.Min(1, list.Count - 1),
        "devices" => Math.Max(0, list.FindIndex(d => d.Sub == "Playing here")),
        _ => 0,
    };

    private static int IndexOf(Ctx c, List<ListItem> list) =>
        list.Count == 0 ? 0 : c.BrowseIndex < 0 ? StartOf(c, list) : Math.Clamp(c.BrowseIndex, 0, list.Count - 1);

    private async Task PlayItemAsync(Ctx c, List<ListItem> list, int index)
    {
        if (list.Count == 0)
        {
            // Songs Spotify does not give (a playlist of someone else, an artist): play it from the start.
            if (c.BrowseKind == "songs" && ApiOn) await PlayPlaylistAsync(c, c.BrowseUri);
            return;
        }
        var item = list[index];
        Log.Write($"list {c.BrowseKind}: play {index}");
        bool ok = true;
        switch (c.BrowseKind)
        {
            case "playlists": await PlayPlaylistAsync(c, item.Uri); break;
            case "queue": ok = await PlayQueueAsync(list, index); break;
            case "songs": ok = await _api.PlayFrom(c.BrowseUri, item.Uri); break;
            case "search":
                ok = item.Uri.StartsWith("spotify:track:") || item.Uri.StartsWith("spotify:episode:")
                    ? await _api.PlayTracks(list.Skip(index).Select(i => i.Uri)) : await _api.Play(item.Uri);
                break;
            case "devices":
                ok = await _api.Transfer(item.Uri);
                if (ok && _lists.TryGetValue("devices", out var state) && state.Items != null)
                    state.Items = state.Items.Select(d => d with { Sub = d.Uri == item.Uri ? "Playing here" : d.Sub == "Playing here" ? "" : d.Sub }).ToList();
                break;
        }
        if (!ok) await AlertAsync(c);
    }

    /// <summary>
    /// Plays a song from the queue. Spotify has no "go to" for it: a song close by is reached by skipping, one further
    /// on by starting the playlist or album at that song; if it is not from there, by skipping after all.
    /// </summary>
    private async Task<bool> PlayQueueAsync(List<ListItem> list, int index)
    {
        if (index == 0) { await _media.PlayPause(); return true; }
        if (index > 3 && await _api.PlayingContext() is { } context && await _api.PlayFrom(context, list[index].Uri)) return true;
        for (int i = 0; i < index; i++)
        {
            await _media.Next();
            if (i < index - 1) await Task.Delay(300);
        }
        return true;
    }

    private Task AlertAsync(Ctx c) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    // ---------- add to playlist ----------

    private readonly Dictionary<string, (HashSet<string>? Uris, DateTime At, bool Loading)> _inPlaylist = new();

    /// <summary>Whether the song that plays is in this playlist; null when not known (yet).</summary>
    private bool? InPlaylist(string playlist)
    {
        if (!ApiOn || playlist.Length == 0) return null;
        var known = _inPlaylist.GetValueOrDefault(playlist);
        if (!known.Loading && !_api.RateLimited && DateTime.UtcNow - known.At > (known.Uris == null ? TimeSpan.FromMinutes(10) : TimeSpan.FromHours(3)))
        {
            _inPlaylist[playlist] = (known.Uris, DateTime.UtcNow, true);
            _ = Task.Run(async () =>
            {
                var set = await _api.PlaylistUris(playlist);
                await WithGate(async () => { _inPlaylist[playlist] = (set ?? known.Uris, DateTime.UtcNow, false); await RenderAll(); });
            });
        }
        return known.Uris == null || _likedUris.Count == 0 ? null : _likedUris.Any(known.Uris.Contains);
    }

    /// <summary>Adds the song that plays to a playlist, or takes it out when it is in there.</summary>
    private async Task<bool> ToggleInPlaylistAsync(string playlist)
    {
        if (!ApiOn || playlist is "" or "liked") return false;
        if (_likedUris.Count == 0) { CheckLiked(force: true); return false; } // the song is not known yet: the next press works
        bool inside = InPlaylist(playlist) == true;
        var set = _inPlaylist.GetValueOrDefault(playlist).Uris;
        var remove = inside ? _likedUris.Where(set!.Contains).ToList() : new();
        bool ok = inside ? await _api.RemoveFromPlaylist(playlist, remove) : await _api.AddToPlaylist(playlist, _likedUris[0]);
        Log.Write($"playlist: {(inside ? "remove" : "add")} {(ok ? "done" : "failed, status " + _api.LastStatus)}");
        if (!ok) { if (_piContext is { } pi) await SendAccountAsync(pi); return false; }
        if (inside) set!.ExceptWith(remove); else set?.Add(_likedUris[0]);
        return true;
    }

    // ---------- sleep timer ----------

    private DateTime? _sleepAt; // one timer for all keys and dials

    private void ToggleSleep(int minutes, string whileRunning)
    {
        var add = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 600));
        _sleepAt = _sleepAt is not { } at ? DateTime.UtcNow + add : whileRunning switch
        {
            "restart" => DateTime.UtcNow + add,
            "add" => at + add,
            _ => null,
        };
        Log.Write("sleep timer: " + (_sleepAt == null ? "stopped" : "until " + _sleepAt.Value.ToLocalTime().ToString("HH:mm")));
    }

    private async Task CheckSleep()
    {
        if (_sleepAt is not { } at || DateTime.UtcNow < at) return;
        _sleepAt = null;
        await _media.RefreshAsync();
        if (_media.State.Playing) await _media.Pause();
        Log.Write("sleep timer: paused Spotify");
    }

    // ---------- lyrics ----------

    private readonly LyricsFinder _finder = new();
    /// <summary>Player dials that show the lyrics instead (Show lyrics); kept while you look at another page.</summary>
    private readonly HashSet<string> _lyricsOn = new();
    private volatile Lyrics? _lyricsNow;
    private volatile int _lyricsLine = -1;
    private volatile bool _lyricsShown;
    private readonly Dictionary<string, string[]> _lyricsPictures = new();
    /// <summary>The picture takes a moment to reach the dial: the next line is sent this much early.</summary>
    private static readonly TimeSpan LyricsLead = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ScrollShown = TimeSpan.FromSeconds(5);

    private bool ShowsLyrics(Ctx c) => c.Action == LyricsAction || _lyricsOn.Contains(c.Id);

    /// <summary>Follows the song ten times a second, but only draws when the next line starts.</summary>
    private async Task LyricsLoop()
    {
        while (_ws.State == System.Net.WebSockets.WebSocketState.Open)
        {
            await Task.Delay(100);
            if (!_lyricsShown || _lyricsNow is not { } lyrics || !_media.State.Playing) continue;
            if (lyrics.IndexAt(_media.State.Now + LyricsLead) == _lyricsLine) continue;
            await WithGate(async () => { foreach (var c in _contexts.Values.Where(ShowsLyrics).ToList()) await RenderAsync(c); });
        }
    }

    /// <summary>The Lyrics dials next to each other that make one wide display, from left to right.</summary>
    private List<Ctx> LyricsRow(Ctx c)
    {
        if (c.Action != LyricsAction || c.IsKey || DialStack.StackLink.Stacked(c.Id)) return new() { c };
        var all = _contexts.Values.Where(o => o.Action == LyricsAction && !o.IsKey && o.Device == c.Device && !DialStack.StackLink.Stacked(o.Id))
            .GroupBy(o => o.Column).ToDictionary(g => g.Key, g => g.First());
        int from = c.Column, to = c.Column;
        while (all.ContainsKey(from - 1)) from--;
        while (all.ContainsKey(to + 1)) to++;
        return Enumerable.Range(from, to - from + 1).Select(i => i == c.Column ? c : all[i]).ToList();
    }

    /// <summary>Turning: moves through the lyrics on every dial of the row; a click then goes there.</summary>
    private async Task ScrollLyrics(Ctx c, int ticks)
    {
        if (_lyricsNow is not { } lyrics) return;
        int now = c.ScrollLine is { } line && DateTime.UtcNow < c.ScrollUntil ? line : Math.Max(0, _lyricsLine);
        foreach (var o in LyricsRow(c))
        {
            o.ScrollLine = Math.Clamp(now + ticks, 0, lyrics.Lines.Count - 1);
            o.ScrollUntil = DateTime.UtcNow + ScrollShown;
            await RenderAsync(o);
        }
    }

    /// <summary>A click after scrolling: the song goes to that line. False when nothing was scrolled.</summary>
    private async Task<bool> JumpToLine(Ctx c)
    {
        if (c.ScrollLine is not { } line || DateTime.UtcNow >= c.ScrollUntil || _lyricsNow is not { } lyrics || line >= lyrics.Lines.Count) return false;
        foreach (var o in LyricsRow(c)) o.ScrollLine = null;
        await _media.Seek(lyrics.Lines[line].At);
        await Task.Delay(150);
        await _media.RefreshAsync();
        foreach (var o in LyricsRow(c)) await RenderAsync(o);
        return true;
    }

    /// <summary>The line to show with the ones around it, and whether it is really sung now (else plain text or a message).</summary>
    private (string Previous, string Current, string Next, bool Highlight) LyricsText(Ctx c)
    {
        var s = _media.State;
        _lyricsNow = null;
        if (!SpotifyMedia.IsRunning) return ("", "Spotify is closed", "", false);
        if (!s.HasSession || s.Title.Length == 0) return ("", "Nothing playing", "", false);
        var (lyrics, loading) = _finder.Get(s.Title, s.Artist, s.Duration, () => WithGate(RenderAll));
        _lyricsNow = lyrics;
        if (lyrics == null) return (s.Title, loading ? "Looking for lyrics…" : "No lyrics found", "", false);
        _lyricsLine = lyrics.IndexAt(s.Now + LyricsLead);
        int i = c.ScrollLine is { } scroll && DateTime.UtcNow < c.ScrollUntil ? scroll : _lyricsLine;
        string Text(int n) => n < 0 || n >= lyrics.Lines.Count ? "" : lyrics.Lines[n].Text.Length == 0 ? "♪" : lyrics.Lines[n].Text;
        return (Text(i - 1), i < 0 ? "♪" : Text(i), Text(i + 1), lyrics.Synced);
    }

    private async Task RenderLyrics(Ctx c)
    {
        var (previous, current, next, highlight) = LyricsText(c);
        bool running = SpotifyMedia.IsRunning;
        var row = LyricsRow(c);
        int? volume = null;
        bool muted = false;
        if (running && DateTime.UtcNow < c.VolumeUntil)
        {
            bool app = UsesAppVolume(c);
            if (app && DateTime.UtcNow - _appVolumeAt > AppVolumeFresh) RefreshAppVolume();
            volume = app ? _appVolume : SpotifyAudio.Volume();
            muted = app ? _appVolume == 0 : SpotifyAudio.Muted();
        }
        if (volume != null) row = new() { c }; // the dial being turned shows the volume, the others keep the lyrics
        // Side by side the first dial decides how the text stands.
        var options = new LyricsArt.Options(Str(row[0], "align"), Flag(row[0], "spread", false), volume, muted);
        var key = $"{previous}\n{current}\n{next}\n{highlight}|{row.Count}|{options}";
        if (!_lyricsPictures.TryGetValue(key, out var pictures))
        {
            if (_lyricsPictures.Count > 12) _lyricsPictures.Clear();
            _lyricsPictures[key] = pictures = LyricsArt.Dials(previous, current, next, highlight, row.Count, options);
        }

        await UseLayout(c, "layouts/lyrics.json");
        bool picture = Look(c) == "picture" && row.Count == 1 && _media.State.BackdropDim != null && running;
        await SendChanged(c, new()
        {
            ["base"] = new() { ["opacity"] = DialSize.IsPanel(c.Settings) ? 0 : 1 },
            ["backdrop"] = new() { ["value"] = picture ? Fit(c, _media.State.BackdropDim!, FullScreen) : "imgs/black.svg", ["opacity"] = picture ? 1 : 0 },
            ["canvas"] = new() { ["value"] = pictures[Math.Max(0, row.IndexOf(c))] },
            ["ring"] = new() { ["value"] = PanelArt.Ring(RingColor(c), DialSize.IsPanel(c.Settings), running ? 1f : 0.4f) },
        });
    }

    private async Task UseLayout(Ctx c, string layout)
    {
        if (c.Layout == layout) return;
        c.Layout = layout;
        c.Sent.Clear();
        await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
    }

    // ---------- keys ----------

    private static bool HasGestures(Ctx c) => c.Action is NowPlayingAction or LyricsAction;

    private async Task KeyDown(Ctx c)
    {
        if (HasGestures(c)) { OnDown(c); return; }
        c.Pressed = true;
        c.PressedAt = DateTime.UtcNow;
        int seq = ++c.Seq;
        switch (c.Action)
        {
            case SleepAction: return; // on release: holding stops the timer
            case VolumeAction:
                await RunAsync(c, Str(c, "command"));
                if (Str(c, "command") != "mute")
                    _ = Task.Run(async () =>
                    {
                        // Held down: the volume keeps going.
                        await Task.Delay(HoldTime);
                        for (int i = 0; i < 100 && c.Pressed && c.Seq == seq; i++)
                        {
                            await WithGate(async () => { if (c.Pressed && c.Seq == seq) await RunAsync(c, Str(c, "command")); });
                            await Task.Delay(60);
                        }
                    });
                return;
            case PlaybackAction: await RunAsync(c, Str(c, "command")); return;
            case ShuffleAction: await RunAsync(c, "shuffle"); return;
            case RepeatAction: await RunAsync(c, "repeat"); return;
            case LikeAction: await RunAsync(c, "like"); return;
            case WindowAction: await RunAsync(c, "window"); return;
            case AddToAction: await RunAsync(c, "addTo"); return;
            case CollectionAction: await RunAsync(c, "collection"); return;
            case QueueAction or SearchAction or DeviceAction: await RunAsync(c, "item"); return;
        }
    }

    private async Task KeyUp(Ctx c)
    {
        if (HasGestures(c)) { await OnUp(c); return; }
        c.Pressed = false;
        c.Seq++;
        if (c.Action != SleepAction) return;
        bool held = DateTime.UtcNow - c.PressedAt >= HoldTime;
        if (!held) ToggleSleep(Number(c, "minutes", 30), Str(c, "whileRunning"));
        else if (_sleepAt != null) ToggleSleep(1, "stop");
        await RenderAll();
    }

    /// <summary>The list item a key stands for: its place in the queue, the first search result, or its device.</summary>
    private (List<ListItem> List, int Index, ListItem? Item, string Empty) KeyItem(Ctx c)
    {
        c.BrowseKind = c.Action switch { QueueAction => "queue", SearchAction => "search", _ => "devices" };
        var (list, empty) = ListOf(c);
        int index = c.Action switch
        {
            QueueAction => Math.Clamp(Number(c, "position", 1), 1, 20),
            SearchAction => 0,
            _ => list.FindIndex(d => d.Uri == Str(c, "deviceId") || d.Name == Str(c, "deviceName") && d.Name.Length > 0),
        };
        return (list, index, index >= 0 && index < list.Count ? list[index] : null, empty);
    }

    private async Task PressItemAsync(Ctx c)
    {
        var (list, index, item, _) = KeyItem(c);
        if (item == null && c.Action == DeviceAction && ApiOn && Str(c, "deviceId").Length > 0)
        {
            // Not in the list a moment ago; it may have been turned on since.
            if (!await _api.Transfer(Str(c, "deviceId"))) await AlertAsync(c);
            return;
        }
        if (item == null) { await AlertAsync(c); return; }
        await PlayItemAsync(c, list, index);
    }

    private async Task RenderKey(Ctx c)
    {
        var s = _media.State;
        bool running = SpotifyMedia.IsRunning, track = running && s.HasSession && s.Title.Length > 0;
        var white = running ? System.Drawing.Color.White : KeyArt.Dim;
        string Cover(ListItem item) => PlaylistCovers.Get(item, () => WithGate(() => RenderAsync(c)), 144) ?? "";
        // What the key shows, as one line of text: only a change is drawn and sent.
        string sig;
        Func<string> draw;
        void Icon(string glyph, System.Drawing.Color color, string text = "", System.Drawing.Color? textColor = null)
        {
            sig = $"{glyph}|{color.ToArgb()}|{text}|{textColor?.ToArgb()}";
            draw = () => KeyArt.Icon(glyph, color, text, textColor);
        }
        void Picture(string? cover, string glyph, string title, string sub, double? progress = null, string? corner = null, System.Drawing.Color? cornerColor = null)
        {
            if (cover == "") cover = null;
            if (progress is { } p) progress = Math.Round(p * 128) / 128; // a pixel of the timeline
            sig = $"{cover?.GetHashCode()}|{glyph}|{title}|{sub}|{progress}|{corner}|{cornerColor?.ToArgb()}";
            draw = () => KeyArt.Cover(cover, glyph, title, sub, progress, corner, cornerColor);
        }
        Icon("window", white);
        switch (c.Action)
        {
            case PlaybackAction:
                var command = Str(c, "command");
                Icon(command switch
                {
                    "playPause" => s.Playing ? "pause" : "play",
                    "play" or "pause" or "next" or "previous" or "seekForward" or "seekBack" => command,
                    _ => "play",
                }, white, command is "seekForward" or "seekBack" ? SeekStep(c) + " sec" : "");
                break;
            case ShuffleAction: Icon("shuffle", s.Shuffle == true ? KeyArt.Green : KeyArt.Dim); break;
            case RepeatAction:
                Icon(s.Repeat == Windows.Media.MediaPlaybackAutoRepeatMode.Track ? "repeatOne" : "repeat",
                    s.Repeat is Windows.Media.MediaPlaybackAutoRepeatMode.Track or Windows.Media.MediaPlaybackAutoRepeatMode.List ? KeyArt.Green : KeyArt.Dim);
                break;
            case VolumeAction:
                var volume = !running ? null : UsesAppVolume(c) ? _appVolume : SpotifyAudio.Volume();
                bool muted = running && (UsesAppVolume(c) ? _appVolume == 0 : SpotifyAudio.Muted());
                bool mute = Str(c, "command") == "mute";
                Icon(mute ? muted ? "volumeOff" : "volumeUp" : Str(c, "command") == "volumeDown" ? "softer" : "louder", mute && muted ? KeyArt.Dim : white,
                    DateTime.UtcNow < c.VolumeUntil && volume != null ? muted ? "Mute" : volume + "%" : "");
                break;
            case LikeAction:
                bool liked = ApiOn && _liked == true && track;
                Icon(liked ? "liked" : "like", liked ? KeyArt.Green : track ? white : KeyArt.Dim);
                break;
            case AddToAction:
                var list = Str(c, "playlist");
                string listName = Flag(c, "showName", true) ? Str(c, "playlistName") : "";
                if (!ApiOn || _api.CanEditPlaylists == false) Icon("addTo", KeyArt.Dim, "Log in");
                else if (list.Length == 0) Icon("addTo", KeyArt.Dim, "Playlist?");
                else if (track && InPlaylist(list) == true) Icon("added", KeyArt.Green, listName);
                else Icon("addTo", track ? white : KeyArt.Dim, listName);
                break;
            case SleepAction:
                if (_sleepAt is { } at)
                {
                    var left = at - DateTime.UtcNow;
                    if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                    Icon("sleep", KeyArt.Green, Clock(left));
                }
                else Icon("sleep", System.Drawing.Color.White, Number(c, "minutes", 30) + " min");
                break;
            case NowPlayingAction:
                if (!track) { Icon("nowPlaying", KeyArt.Dim); break; }
                Picture(s.KeyCover, "nowPlaying", Flag(c, "showName", true) ? s.Title : "", Flag(c, "showName", true) ? s.Artist : "",
                    Flag(c, "showTimeline", true) && s.Duration > TimeSpan.Zero ? s.Now / s.Duration : null,
                    !s.Playing ? "pause" : ApiOn && _liked == true && Flag(c, "showLiked", true) ? "liked" : null, s.Playing ? KeyArt.Green : null);
                break;
            case CollectionAction:
                var uri = CollectionOf(c);
                var name = uri == "liked" ? "Liked Songs" : Str(c, "uriName");
                Picture(Cover(new ListItem(uri, name, "", Str(c, "uriImage") is { Length: > 0 } image ? image : null)), "playlist", Flag(c, "showName", true) ? name : "", "");
                break;
            case QueueAction or SearchAction:
                var glyph = c.Action == QueueAction ? "queue" : "search";
                if (!ApiOn) { Icon(glyph, KeyArt.Dim, "Log in"); break; }
                var item = KeyItem(c).Item;
                if (item == null) { Icon(glyph, c.Action == SearchAction ? white : KeyArt.Dim); break; }
                bool names = Flag(c, "showName", true);
                Picture(Cover(item), glyph, names ? item.Name : "", names ? item.Sub : "", corner: glyph);
                break;
            case DeviceAction:
                if (!ApiOn) { Icon("device", KeyArt.Dim, "Log in"); break; }
                var device = KeyItem(c).Item;
                var label = device?.Name ?? Str(c, "deviceName");
                Icon("device", device?.Sub == "Playing here" ? KeyArt.Green : device != null ? System.Drawing.Color.White : KeyArt.Dim, label.Length > 0 ? label : "Device?");
                break;
            case LyricsAction:
                var (previous, current, next, highlight) = LyricsText(c);
                if (!track) { Icon("lyrics", KeyArt.Dim); break; }
                sig = $"{previous}\n{current}\n{next}\n{highlight}";
                draw = () => LyricsArt.Key(previous, current, next, highlight);
                break;
        }
        if (c.Sent.GetValueOrDefault("key") == sig) return;
        c.Sent["key"] = sig;
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = draw(), ["target"] = 0 } });
    }
}
