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
            ["touch"] = "playPause", ["touch2"] = "none", ["touchHold"] = "like", ["turn"] = "scroll", ["align"] = "left", ["lines"] = "all",
        },
        [NowPlayingAction] = new() { ["press1"] = "playPause", ["press2"] = "next", ["press3"] = "previous", ["pressHold"] = "window" },
        [PlaybackAction] = new() { ["command"] = "playPause" },
        [VolumeAction] = new()
        {
            ["command"] = "volumeUp", // the key; the rest is for the dial
            ["press1"] = "mute", ["press2"] = "none", ["press3"] = "none", ["pressHold"] = "none", ["pressTurn"] = "queue",
            ["touch"] = "playPause", ["touch2"] = "none", ["touchHold"] = "none",
        },
        [CoverAction] = new() { ["press1"] = "playPause", ["press2"] = "none", ["press3"] = "none", ["pressHold"] = "none" },
        [TitleAction] = new() { ["look"] = "border", ["press1"] = "playPause", ["press2"] = "none", ["press3"] = "none", ["pressHold"] = "none" },
        [QueueAction] = new() { ["show"] = "next" },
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
        QueueAction => "queue", CollectionAction => "songs", SearchAction => "search", DeviceAction => "devices", PlaylistsAction => "library", _ => null,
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

    /// <summary>The playlist, album, … chosen for a Play playlist key or dial.</summary>
    private static string CollectionOf(Ctx c) => Str(c, "uri") is { Length: > 0 } uri ? uri : "liked";

    /// <summary>The list on this dial, and what to say when it is empty.</summary>
    private (List<ListItem> Items, string Empty) ListOf(Ctx c)
    {
        if (c.BrowseKind == "playlists")
            return (PlaylistList().Select(p => new ListItem(p.Uri, p.Name, "", p.Image)).ToList(), "");
        if (c.BrowseKind == "library") return Library() is { Items: { } own } ? (own, "") : (new(), "Loading…");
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

    /// <summary>Where a list starts: the queue at the next song, the devices at the one in use, the playlists at the one that plays.</summary>
    private int StartOf(Ctx c, List<ListItem> list) => c.BrowseKind switch
    {
        "library" => Math.Max(0, list.FindIndex(p => p.Uri == _api.PlayingFrom)),
        "queue" => Math.Min(1, list.Count - 1),
        "devices" => DeviceStart(list),
        _ => 0,
    };

    private int IndexOf(Ctx c, List<ListItem> list) =>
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
            case "playlists" or "library": await PlayPlaylistAsync(c, item.Uri); break;
            case "queue": ok = await PlayQueueAsync(list, index); break;
            case "songs": ok = await _api.PlayFrom(c.BrowseUri, item.Uri); break;
            case "search":
                ok = item.Uri.StartsWith("spotify:track:") || item.Uri.StartsWith("spotify:episode:")
                    ? await _api.PlayTracks(list.Skip(index).Select(i => i.Uri)) : await _api.Play(item.Uri);
                break;
            case "devices":
                ok = await MoveTo(c, item.Uri, item.Name);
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

    /// <summary>A song without what is no part of its title; a playlist as you called it.</summary>
    private static string NameOf(Ctx c, ListItem item) => c.BrowseKind is "queue" or "songs" or "search" ? BlockArt.Short(item.Name) : item.Name;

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
    /// <summary>The next line starts to glide in this much early, so it stands there when it is sung.</summary>
    private static readonly TimeSpan LyricsLead = TimeSpan.FromMilliseconds(150);
    /// <summary>A line that lights up as a whole glides in before it is sung, so it stands there when it starts.</summary>
    private static readonly TimeSpan WholeLead = TimeSpan.FromMilliseconds(500);

    private TimeSpan LeadOf(Ctx c, Lyrics lyrics)
    {
        var first = LyricsRow(c)[0];
        return c.IsKey || !Flag(first, "glide", true) || Flag(first, "words", true) && lyrics.Words != null ? LyricsLead : WholeLead;
    }
    private static readonly TimeSpan GlideTime = TimeSpan.FromMilliseconds(450), FadeTime = TimeSpan.FromMilliseconds(300), Frame = TimeSpan.FromMilliseconds(50);
    /// <summary>A picture takes a moment to reach the dial: the words light up this much ahead.</summary>
    private static readonly TimeSpan WordsLead = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ScrollShown = TimeSpan.FromSeconds(5);

    private bool ShowsLyrics(Ctx c) => c.Action == LyricsAction || _lyricsOn.Contains(c.Id);

    /// <summary>
    /// Follows the song: draws when the next line starts, and the frames in between while lines glide or fade in.
    /// Between lines nothing is sent.
    /// </summary>
    private async Task LyricsLoop()
    {
        Lyrics? drawn = null;
        int drawnLine = -2, drawnNext = -2, drawnDots = 0;
        double drawnSung = 0;
        using var timer = new PeriodicTimer(Frame);
        while (_ws.State == System.Net.WebSockets.WebSocketState.Open && await timer.WaitForNextTickAsync())
        {
            if (!_lyricsShown) continue;
            var lyrics = _lyricsNow;
            int line = -1, next = -1, dots = 0;
            double sung = 0;
            if (lyrics != null)
            {
                var now = _media.State.Now + LyricsLead;
                line = lyrics.IndexAt(now);
                next = lyrics.IndexAt(_media.State.Now + WholeLead);
                dots = Dots(lyrics, line, now);
                // The line before is still being finished while this one glides in.
                now = _media.State.Now + WordsLead;
                if (lyrics.Words != null && _lyricsWords) sung = Math.Round(lyrics.SungAt(line, now) + lyrics.SungAt(line - 1, now), 2);
            }
            if (!_lyricsMoving && (lyrics == null || !_media.State.Playing || (ReferenceEquals(lyrics, drawn) && line == drawnLine && next == drawnNext && dots == drawnDots && sung == drawnSung))) continue;
            (drawn, drawnLine, drawnNext, drawnDots, drawnSung) = (lyrics, line, next, dots, sung);
            await WithGate(() => InOneFrame(async () =>
            {
                bool moving = false;
                var shown = _contexts.Values.Where(ShowsLyrics).ToList();
                _lyricsWords = shown.Any(c => Flag(c, "words", true));
                foreach (var c in shown) { await RenderAsync(c); moving |= Moving(c); }
                _lyricsMoving = moving;
            }));
        }
    }

    private DateTime? _frameAt;

    /// <summary>One clock for all dials drawn together, so side by side they show the same moment. Only used within the gate.</summary>
    private DateTime FrameNow => _frameAt ?? DateTime.UtcNow;

    private async Task InOneFrame(Func<Task> draw)
    {
        _frameAt = DateTime.UtcNow;
        try { await draw(); }
        finally { _frameAt = null; }
    }

    private DateTime _runningAt;
    private bool _running;

    /// <summary>Is Spotify open? Looking through all processes takes too long for every picture, so twice a second.</summary>
    private bool SpotifyRuns()
    {
        if (DateTime.UtcNow - _runningAt > TimeSpan.FromMilliseconds(500)) { _running = SpotifyMedia.IsRunning; _runningAt = DateTime.UtcNow; }
        return _running;
    }

    private volatile bool _lyricsMoving, _lyricsWords;
    private volatile int _lyricsDots;

    /// <summary>The dots during a break fill in this many steps.</summary>
    private static int Dots(Lyrics lyrics, int line, TimeSpan now) => (int)(lyrics.BreakAt(line, now) * 12);

    private bool Moving(Ctx c) => !c.IsKey && (FrameNow < c.GlideStart + GlideTime || FrameNow < c.FadeStart + FadeTime);

    private double Ease(DateTime start, TimeSpan time)
    {
        double t = Math.Clamp((FrameNow - start) / time, 0, 1);
        return 1 - Math.Pow(1 - t, 3); // quick at first, then gently to a stop
    }

    /// <summary>Where the text of this dial stands (in lines), gliding there from where it stood.</summary>
    private double PositionOf(Ctx c, int line)
    {
        if (c.GlideTo != line)
        {
            double from = c.GlideFrom + (c.GlideTo - c.GlideFrom) * Ease(c.GlideStart, GlideTime);
            // One or two lines glide; a jump through the song goes there at once.
            bool glide = Flag(c, "glide", true) && Math.Abs(line - from) <= 3;
            c.GlideFrom = glide ? from : line;
            c.GlideStart = glide ? FrameNow : DateTime.MinValue;
            c.GlideTo = line;
            _lyricsMoving |= glide;
        }
        return Math.Round(c.GlideFrom + (c.GlideTo - c.GlideFrom) * Ease(c.GlideStart, GlideTime), 3);
    }

    /// <summary>All Lyrics dials that just came at once.</summary>
    private int _lyricsSeq;
    private void LyricsSoon()
    {
        int seq = ++_lyricsSeq;
        _ = Task.Delay(20).ContinueWith(_ => WithGate(() => InOneFrame(async () =>
        {
            if (seq == _lyricsSeq) foreach (var o in _contexts.Values.Where(o => o.Action == LyricsAction && !o.IsKey).ToList()) await RenderAsync(o);
        })));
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

    /// <summary>What the first dial of a row decides for all of them.</summary>
    private static readonly string[] RowLook = { "lines", "align", "textSize", "background", "words", "glide" };

    /// <summary>Takes over how the lyrics look (or only <paramref name="names"/>); every dial keeps its own turning and pressing.</summary>
    private async Task CopyRowLook(Ctx from, Ctx to, IEnumerable<string>? names = null)
    {
        var differ = (names ?? RowLook).Where(n => !JsonNode.DeepEquals(from.Settings[n], to.Settings[n])).ToList();
        if (from == to || differ.Count == 0) return;
        foreach (var n in differ)
            if (from.Settings[n] is { } value) to.Settings[n] = value.DeepClone(); else to.Settings.Remove(n);
        await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = to.Id, ["payload"] = to.Settings.DeepClone() });
    }

    /// <summary>What you change about the look of one Lyrics dial counts for the whole row. Only what changed: the rest of this dial may be from before they stood together.</summary>
    private async Task ShareWithRow(Ctx c, JsonObject was)
    {
        var changed = RowLook.Where(n => !JsonNode.DeepEquals(was[n], c.Settings[n])).ToList();
        if (changed.Count == 0) return;
        foreach (var o in LyricsRow(c).Where(o => o != c)) { await CopyRowLook(c, o, changed); await RenderAsync(o); }
    }

    /// <summary>Going through the song shows the time on the lyrics. Dials that only seek with press and turn never did, unless they have the three lines.</summary>
    private bool ShowsSeek(Ctx c) => c.Action == LyricsAction && !c.IsKey && (TurnOf(c) == "seek" || Str(c, "lines") is "three" or "two");

    /// <summary>What turning does. Automatic: the last of the Lyrics dials next to each other goes through the song, the others through the lyrics.</summary>
    private string TurnOf(Ctx c)
    {
        var turn = Str(c, "turn");
        if (turn != "auto") return turn;
        var row = LyricsRow(c);
        return row.Count > 1 && row[^1] == c ? "seek" : "scroll";
    }

    /// <summary>Turning: moves through the lyrics on every dial of the row; a click then goes there.</summary>
    private async Task ScrollLyrics(Ctx c, int ticks)
    {
        if (_lyricsNow is not { } lyrics) return;
        int now = c.ScrollLine is { } line && DateTime.UtcNow < c.ScrollUntil ? line : Math.Max(0, _lyricsLine);
        var row = LyricsRow(c);
        foreach (var o in row)
        {
            o.ScrollLine = Math.Clamp(now + ticks, 0, lyrics.Lines.Count - 1);
            o.ScrollUntil = DateTime.UtcNow + ScrollShown;
        }
        await InOneFrame(async () => { foreach (var o in row) await RenderAsync(o); });
    }

    /// <summary>Pressed and turned: the lyrics of this song a quarter of a second later (right) or earlier (left), remembered.</summary>
    private async Task ShiftLyrics(Ctx c, int ticks)
    {
        var s = _media.State;
        if (_lyricsNow is not { Synced: true }) return;
        LyricsShift.Add(SongKey(s), s.Duration, ticks * .25);
        var row = LyricsRow(c);
        foreach (var o in row) (o.ShiftUntil, o.ScrollLine) = (DateTime.UtcNow + TimeSpan.FromSeconds(2), null);
        await InOneFrame(async () => { foreach (var o in row) await RenderAsync(o); });
        _ = Task.Delay(2050).ContinueWith(_ => WithGate(() => InOneFrame(async () => { foreach (var o in row) if (!o.Gone) await RenderAsync(o); })));
    }

    /// <summary>A click after scrolling: the song goes to that line. False when nothing was scrolled.</summary>
    private async Task<bool> JumpToLine(Ctx c)
    {
        if (c.ScrollLine is not { } line || DateTime.UtcNow >= c.ScrollUntil || _lyricsNow is not { } lyrics || line >= lyrics.Lines.Count) return false;
        foreach (var o in LyricsRow(c)) o.ScrollLine = null;
        if (lyrics.Synced) await _media.Seek(lyrics.Lines[line].At);
        await Task.Delay(150);
        await _media.RefreshAsync();
        foreach (var o in LyricsRow(c)) await RenderAsync(o);
        return true;
    }

    /// <summary>The lyrics of the song that plays, the line now (or the one turned to), and what to say without lyrics.</summary>
    private (Lyrics? Lyrics, int Line, string Message) LyricsState(Ctx c)
    {
        var s = _media.State;
        if (!SpotifyRuns()) { _lyricsNow = null; return (null, 0, "Spotify is closed"); }
        if (!s.HasSession || s.Title.Length == 0) { _lyricsNow = null; return (null, 0, "Nothing playing"); }
        var (lyrics, loading) = _finder.Get(s.Title, s.Artist, s.Duration, () => WithGate(RenderAll));
        if (lyrics is { Synced: true }) lyrics = LyricsShift.Apply(lyrics, SongKey(s), s.Duration);
        // Three lines: one row each, so a long line comes by in pieces. For all dials and keys the same, they share where the song is.
        var three = _contexts.Values.Where(o => o.Action == LyricsAction && !o.IsKey && Str(o, "lines") is "three" or "two").Select(LyricsRow).MinBy(r => r.Count);
        if (lyrics != null && three != null) lyrics = LyricsArt.Pieces(lyrics, three.Count, Str(three[0], "textSize"));
        _lyricsNow = lyrics;
        if (lyrics == null) return (null, 0, loading ? "" : "No lyrics for this song");
        var now = s.Now + LeadOf(c, lyrics);
        _lyricsLine = lyrics.IndexAt(now);
        // Without the moments of the lines they would never be in step with the song: only shown while you turn through them.
        if (!lyrics.Synced && !(c.ScrollLine != null && DateTime.UtcNow < c.ScrollUntil)) return (null, 0, "No timing \u00b7 turn to read");
        _lyricsDots = Dots(lyrics, _lyricsLine, now);
        return (lyrics, c.ScrollLine is { } scroll && DateTime.UtcNow < c.ScrollUntil ? scroll : _lyricsLine, "");
    }

    private async Task RenderLyrics(Ctx c)
    {
        var s = _media.State;
        var (lyrics, line, message) = LyricsState(c);
        bool running = SpotifyRuns(), track = running && s.HasSession && s.Title.Length > 0;
        var row = LyricsRow(c);
        int? volume = null;
        bool muted = false;
        if (running && DateTime.UtcNow < c.VolumeUntil)
        {
            bool app = UsesAppVolume(c);
            if (app && !(Direct(c) && _sonos != null) && DateTime.UtcNow - _appVolumeAt > AppVolumeFresh) RefreshAppVolume();
            volume = VolumeNow(c);
            muted = MutedNow(c);
        }

        // Another song, or the lyrics just came on or were found: they fade in.
        var showing = lyrics == null ? "" : SongKey(s);
        if (c.LyricsOf != showing)
        {
            c.LyricsOf = showing;
            c.GlideFrom = c.GlideTo = line;
            c.GlideStart = DateTime.MinValue;
            c.FadeStart = c.JustCame ? DateTime.MinValue : FrameNow; // not on a page you just opened: it would start empty
            _lyricsMoving = true;
        }
        // Side by side the first dial decides how the text looks and where it stands, so the dials move as one.
        var first = row[0];
        int at = row.IndexOf(c);
        double position = PositionOf(first, line), fade = Math.Round(Ease(c.FadeStart, FadeTime), 2);
        var options = new LyricsArt.Options(row.Count, Str(first, "align") is { Length: > 0 } align ? align : "left", Str(first, "textSize"), volume, muted, Str(first, "lines"));
        if (track && FrameNow < c.SeekUntil && (Str(first, "lines") is "three" or "two" || LyricsRow(c).Any(ShowsSeek)) && s.Duration > TimeSpan.Zero)
            options = options with { Volume = null, Seek = c.SeekTarget / s.Duration, Time = Clock(c.SeekTarget) + " / " + Clock(s.Duration) };
        if (track && FrameNow < first.ShiftUntil)
        {
            double by = LyricsShift.Of(SongKey(s), s.Duration);
            options = options with { Volume = null, Seek = .5 + by / 20, Time = by == 0 ? "In time" : FormattableString.Invariant($"{Math.Abs(by):0.00} s ") + (by > 0 ? "later" : "earlier") };
        }
        // Turned to another line: that one is white as a whole, to see where a click goes.
        bool scrolled = first.ScrollLine != null && DateTime.UtcNow < first.ScrollUntil;
        // Only with the real moment of every word: estimated ones are never quite in step.
        TimeSpan? sung = Flag(first, "words", true) && lyrics?.Words != null && !scrolled ? s.NowAt(FrameNow) + WordsLead : null;
        var cover = track ? s.KeyCover : null;
        var background = Str(first, "background") is { Length: > 0 } b ? b : "color";

        if (row.Count > 1 ? BoldDial.On(first.Id, first.Settings) : BoldDial.On(c.Id, c.Settings))
        {
            var bold = volume is { } v && row.Count == 1 ? BoldModel.Volume(BoldColor(c), "", v, muted) : lyrics != null ? BoldWords(first, at, row.Count, LyricsArt.Text(lyrics, position, sung, _lyricsDots, fade, at, options))
                : row.Count > 1 ? BoldWords(first, at, row.Count, LyricsArt.Card(cover, track ? BlockArt.Short(s.Title) : message, track ? s.Artist : "", track ? message : "", at, options))
                : new BoldModel { Kind = BoldModel.Kinds.Media, Color = BoldColor(c), Title = track ? BlockArt.Short(s.Title) : message, Below = track ? s.Artist : "", Left = track ? message : "", PictureKey = SongKey(s), Picture = BoldDial.Photo(BoldArt.Copy(s.Cover?.Picture), BoldColor(c)) };
            BoldDial.Show(c.Id, first.Settings, SendAsync, bold); // side by side it is one panel
            return;
        }
        await UseLayout(c, "layouts/lyrics.json");
        bool panel = DialSize.IsPanel(c.Settings);
        // Side by side it is one panel, so the background and the ring are those of the first dial too.
        var ring = Str(first, PanelArt.RingKey) == "app" && background != "none" ? LyricsArt.RingColor(cover) ?? RingColor(first) : RingColor(first);
        string canvas = lyrics != null
            ? LyricsArt.Text(lyrics, position, sung, _lyricsDots, fade, at, options)
            : LyricsArt.Card(cover, track ? BlockArt.Short(s.Title) : message, track ? s.Artist : "", track ? message : "", at, options);
        await SendChanged(c, new()
        {
            ["base"] = new() { ["opacity"] = panel ? 0 : 1 },
            ["backdrop"] = new() { ["value"] = LyricsArt.Background(cover, background, at, row.Count, panel), ["opacity"] = 1 },
            ["canvas"] = new() { ["value"] = canvas },
            // On a background from the cover the ring takes its color too, unless you chose one of your own.
            ["ring"] = new() { ["value"] = panel && row.Count > 1 && ring != null ? LyricsArt.Wide(ring, at, row.Count, running ? 1f : 0.4f) : PanelArt.Ring(ring, panel, running ? 1f : 0.4f) },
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

    private static bool HasGestures(Ctx c) => c.Action is NowPlayingAction or LyricsAction or CoverAction or TitleAction;

    private WindowPlacement.Spot? _spot;

    /// <summary>Where the window opens: as chosen for this key or dial, else as chosen for another one. So you choose it once.</summary>
    private WindowPlacement.Spot SpotOf(Ctx c)
    {
        var own = WindowPlacement.From(c.Settings);
        if (own.On) return own;
        return _contexts.Values.Select(o => WindowPlacement.From(o.Settings)).FirstOrDefault(s => s.On) ?? _spot ?? own;
    }

    /// <summary>Remembered for the pages where nobody has one.</summary>
    private void KeepSpot(Ctx c) { if (WindowPlacement.From(c.Settings) is { On: true } spot) _spot = spot; }

    private async Task KeyDown(Ctx c)
    {
        c.Woke = (c.Action == SleepAction || c.Action == DeviceAction && !ForThisPc(c)) && !SpotifyMedia.IsRunning;
        // The other keys do this themselves, in RunAsync.
        if (c.Woke) SpotifyMedia.Launch(SpotOf(c));
        if (HasGestures(c)) { OnDown(c); return; }
        c.Pressed = true;
        c.PressedAt = DateTime.UtcNow;
        int seq = ++c.Seq;
        // Moves at once, whatever Spotify still has to do.
        c.Motion?.Press(c.Action != PlaybackAction ? 0 : Str(c, "command") switch { "next" => 1, "previous" => -1, _ => 0 });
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
        if (c.Action != SleepAction || c.Woke) return;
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
            _ when ForThisPc(c) => list.FindIndex(d => IsThisPc(d.Name)),
            _ => list.FindIndex(d => d.Uri == Str(c, "deviceId") || d.Name == Str(c, "deviceName") && d.Name.Length > 0),
        };
        return (list, index, index >= 0 && index < list.Count ? list[index] : null, empty);
    }

    private async Task PressItemAsync(Ctx c)
    {
        if (ForThisPc(c)) { BringHere(c); return; }
        var (list, index, item, _) = KeyItem(c);
        if (item == null && c.Action == DeviceAction && ApiOn && Str(c, "deviceId").Length > 0)
        {
            // Not in the list a moment ago; it may have been turned on since.
            if (!await MoveTo(c, Str(c, "deviceId"), Str(c, "deviceName"))) await AlertAsync(c);
            return;
        }
        if (item == null) { await AlertAsync(c); return; }
        await PlayItemAsync(c, list, index);
    }

    private async Task RenderKey(Ctx c)
    {
        var s = _media.State;
        bool running = SpotifyRuns(), track = running && s.HasSession && s.Title.Length > 0, framed = LookOf(c) != "icon";
        var back = BackOf(c);
        if (c.Action == CoverAction) { ShowCover(s, track); return; }
        c.Motion ??= new KeyMotion(image => SendImageAsync(c, image));
        c.Motion.Moves = c.Action == TitleAction || Flag(c, "moves", false);
        if (c.Action == TitleAction) { c.Motion.Show(TitleLook(c, s, running, track), BlockOf(c)); return; }
        var white = running ? System.Drawing.Color.White : KeyArt.Dim;
        string Cover(ListItem item) => PlaylistCovers.Get(item, () => WithGate(() => RenderAsync(c)), 144) ?? "";
        // What the key shows, as one line of text: only a change is drawn and sent.
        KeyLook look;
        // In a frame an icon is white; faint only when it can do nothing now. dot: on, like in Spotify.
        void Icon(string glyph, System.Drawing.Color color, string text = "", System.Drawing.Color? textColor = null, bool? dot = null)
        {
            bool one = framed && glyph == "repeatOne", asleep = framed && color == KeyArt.Dim && (dot == null || !running);
            bool on = color == KeyArt.Green;
            if (back is { } b) (color, textColor) = (KeyArt.Ink(b), KeyArt.Ink(b));
            else if (framed && color == KeyArt.Dim) color = System.Drawing.Color.White;
            var icon = new IconLook(one ? "repeat" : glyph, color, text, textColor, framed, framed && dot == true, one, asleep, on, back);
            look = new KeyLook(icon.ToString(), () => KeyArt.Icon(icon), icon);
        }
        void Sleeve(string cover, string glyph, string title, bool rim) =>
            look = new KeyLook($"{cover.GetHashCode()}|{glyph}|{title}|{rim}|{running}|{back?.ToArgb()}", () => back != null
                ? KeyArt.Dress(() => KeyArt.Sleeve(cover == "" ? null : cover, glyph, title, "", false, !running), back, !running)
                : KeyArt.Sleeve(cover == "" ? null : cover, glyph, title, "", rim, !running), Fade: cover.GetHashCode().ToString());
        void Picture(string? cover, string glyph, string title, string sub, double? progress = null, string? corner = null, System.Drawing.Color? cornerColor = null)
        {
            if (cover == "") cover = null;
            if (progress is { } p) progress = Math.Round(p * 128) / 128; // a pixel of the timeline
            look = new KeyLook($"{cover?.GetHashCode()}|{glyph}|{title}|{sub}|{progress}|{corner}|{cornerColor?.ToArgb()}",
                () => KeyArt.Cover(cover, glyph, title, sub, progress, corner, cornerColor), Fade: $"{cover?.GetHashCode()}");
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
            case ShuffleAction: Icon("shuffle", s.Shuffle == true ? KeyArt.Green : KeyArt.Dim, dot: s.Shuffle == true); break;
            case RepeatAction:
                Icon(s.Repeat == Windows.Media.MediaPlaybackAutoRepeatMode.Track ? "repeatOne" : "repeat",
                    s.Repeat is Windows.Media.MediaPlaybackAutoRepeatMode.Track or Windows.Media.MediaPlaybackAutoRepeatMode.List ? KeyArt.Green : KeyArt.Dim,
                    dot: s.Repeat is Windows.Media.MediaPlaybackAutoRepeatMode.Track or Windows.Media.MediaPlaybackAutoRepeatMode.List);
                break;
            case VolumeAction:
                var volume = !running ? null : VolumeNow(c);
                bool muted = running && MutedNow(c);
                bool mute = Str(c, "command") == "mute";
                Icon(mute ? muted ? "volumeOff" : "volumeUp" : Str(c, "command") == "volumeDown" ? "softer" : "louder", mute && muted ? KeyArt.Dim : white,
                    DateTime.UtcNow < c.VolumeUntil && volume != null && !(framed && mute) ? muted ? "Mute" : volume + "%" : "", dot: mute ? false : null);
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
                    Icon("sleep", KeyArt.Green, Clock(left), System.Drawing.Color.White);
                }
                else Icon("sleep", System.Drawing.Color.White, Number(c, "minutes", 30) + " min");
                break;
            case NowPlayingAction:
                if (!track) { Icon("nowPlaying", KeyArt.Dim); break; }
                Picture(s.KeyCover, "nowPlaying", Flag(c, "showName", true) ? BlockArt.Short(s.Title) : "", Flag(c, "showName", true) ? s.Artist : "",
                    Flag(c, "showTimeline", true) && s.Duration > TimeSpan.Zero ? s.Now / s.Duration : null,
                    !s.Playing ? "pause" : ApiOn && _liked == true && Flag(c, "showLiked", true) ? "liked" : null, s.Playing ? KeyArt.Green : null);
                break;
            case CollectionAction:
                var uri = CollectionOf(c);
                var name = uri == "liked" ? "Liked Songs" : Str(c, "uriName");
                if (framed)
                {
                    Sleeve(Cover(new ListItem(uri, name, "", Str(c, "uriImage") is { Length: > 0 } own ? own : null)), "playlist", Flag(c, "showName", true) ? name : "", rim: true);
                    break;
                }
                Picture(Cover(new ListItem(uri, name, "", Str(c, "uriImage") is { Length: > 0 } image ? image : null)), "playlist", Flag(c, "showName", true) ? name : "", "");
                break;
            case QueueAction or SearchAction:
                var glyph = c.Action == QueueAction ? "queue" : "search";
                if (!ApiOn) { Icon(glyph, KeyArt.Dim, "Log in"); break; }
                var item = KeyItem(c).Item;
                if (item == null) { Icon(glyph, c.Action == SearchAction ? white : KeyArt.Dim); break; }
                bool names = Flag(c, "showName", true);
                if (framed) { Sleeve(Cover(item), glyph, names ? NameOf(c, item) : "", rim: true); break; }
                Picture(Cover(item), glyph, names ? NameOf(c, item) : "", names ? item.Sub : "", corner: glyph);
                break;
            case DeviceAction:
                if (!ApiOn) { Icon("device", KeyArt.Dim, "Log in"); break; }
                var device = KeyItem(c).Item;
                var label = device != null && _opening == device.Uri || OpeningSecond(c) ? "Wait…" : ForThisPc(c) ? "This PC" : device?.Name ?? Str(c, "deviceName");
                Icon("device", device?.Sub == Here ? KeyArt.Green : device != null || ForThisPc(c) ? System.Drawing.Color.White : KeyArt.Dim, label.Length > 0 ? label : "Device?");
                break;
            case LyricsAction:
                if (!track) { Icon("lyrics", KeyArt.Dim); break; }
                var (lyrics, line, message) = LyricsState(c);
                if (lyrics == null) { Picture(s.KeyCover, "lyrics", BlockArt.Short(s.Title), message.Length > 0 ? "No lyrics" : ""); break; }
                int dots = _lyricsDots;
                look = new KeyLook($"{SongKey(s)}|{line}|{dots}|{s.KeyCover?.Length}", () => LyricsArt.Key(lyrics, line, dots, s.KeyCover));
                break;
        }
        // The picture of a song or its lyrics gets the border or the background around it.
        if (framed && look.Icon == null && (c.Action is NowPlayingAction or LyricsAction))
        {
            var plain = look;
            look = plain with { Sig = $"{plain.Sig}|border|{back?.ToArgb()}", Paint = () => KeyArt.Dress(plain.Paint, back, false) };
        }
        // A film of its own (Movement.cs); the sleep timer writes the time that is left under it.
        bool one = c.Action == RepeatAction && s.Repeat == Windows.Media.MediaPlaybackAutoRepeatMode.Track;
        bool turned = c.Action switch
        {
            PlaybackAction => s.Playing, ShuffleAction => s.Shuffle == true, LikeAction => ApiOn && _liked == true && track,
            RepeatAction => s.Repeat == Windows.Media.MediaPlaybackAutoRepeatMode.List, SleepAction => _sleepAt != null, DeviceAction => Away(c), _ => false,
        };
        // Such a film can have a word of its own in it ("PC"): not while the music goes to the other device.
        if (c.Action == DeviceAction && OpeningSecond(c)) GameVolume.Movement.Stop(c.Id);
        else if (c.IsKey && GameVolume.Movement.Show(c.Id, one ? "one" : turned ? "on" : "off", "#1ed760", SendAsync, c.Action == SleepAction || running ? 1 : .4,
            text: c.Action == SleepAction && _sleepAt is { } ends ? Clock(ends - DateTime.UtcNow) : "")) { c.Motion.Forget(); return; }
        c.Motion.Show(look, BlockOf(c));
    }
}
