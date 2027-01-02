using System.Text.Json.Nodes;
using GameVolume;

namespace StanSpotify;

/// <summary>What was added for large decks: the cover and the title over several keys, the volume dial and the dial with all playlists.</summary>
internal sealed partial class Plugin
{
    private const string CoverAction = Prefix + "cover", TitleAction = Prefix + "title", PlaylistsAction = Prefix + "playlists";

    private static bool InBlock(Ctx c) => c.IsKey && c.Action is CoverAction or TitleAction;

    private Task SendImageAsync(Ctx c, string image) =>
        SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });

    /// <summary>What is a key too has a key's picture as its own; in the round under a dial the plain white icon belongs. Sent before the
    /// dial is drawn. In a Hold Dial Stack the image would land on the screen of the dial, and the round is the stack's.</summary>
    private async Task SendDialIcon(Ctx c)
    {
        var file = Path.Combine(PluginDir, "imgs", "dial", c.Action[Prefix.Length..] + "@2x.png");
        if (!c.IsKey && !DialStack.StackLink.Stacked(c.Id) && File.Exists(file)) await SendImageAsync(c, "data:image/png;base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(file)));
    }

    // ---------- which key shows what ----------

    /// <summary>2, 3 (the default) or 4 keys wide and high.</summary>
    private static int CoverSize(Ctx c) => Math.Clamp(Number(c, "coverSize", 3), 2, 4);

    private int _layoutSeq;

    /// <summary>The keys of a page come one by one: places are given once they are all there.</summary>
    private void LayoutSoon()
    {
        int seq = ++_layoutSeq;
        _ = Task.Delay(60).ContinueWith(_ => WithGate(async () => { if (seq == _layoutSeq) await LayoutBlocks(); }));
    }

    private static Blocks.Cell CellOf(Ctx c) => new(c.Id, c.Column, c.Row);

    private async Task LayoutBlocks()
    {
        var covers = new List<CoverKey>();
        foreach (var device in _contexts.Values.Where(InBlock).ToList().GroupBy(c => (c.Device, c.Action)))
        {
            // A key in a multi action has no place: it shows the whole cover on its own.
            var keys = device.Where(c => c.Row >= 0).ToList();
            var cells = keys.Select(CellOf).ToList();
            // A key put beside a block that is already set up joins it.
            foreach (var c in keys.Where(c => !IsSet(c)))
            {
                var near = Blocks.Touching(cells, c.Id);
                if (keys.FirstOrDefault(o => near.Contains(o.Id) && IsSet(o)) is { } example)
                    await CopySettings(example, c);
            }
            if (device.Key.Action == TitleAction)
            {
                foreach (var (id, place) in Blocks.Rows(cells)) (_contexts[id].PlaceColumn, _contexts[id].PlaceCount) = place;
                continue;
            }
            foreach (var same in keys.GroupBy(CoverSize))
                foreach (var (id, place) in Blocks.Squares(same.Select(CellOf), same.Key))
                    covers.Add(new CoverKey(_contexts[id], same.Key, place.Column, place.Row));
            covers.AddRange(device.Where(c => c.Row < 0).Select(c => new CoverKey(c, 1, 0, 0)));
        }
        _coverKeys = covers.ToArray();
        foreach (var c in _contexts.Values.Where(InBlock).ToList()) await RenderAsync(c);
    }

    private static bool IsSet(Ctx c) => c.Settings.Count > 0;

    private async Task CopySettings(Ctx from, Ctx to)
    {
        to.Settings = (JsonObject)from.Settings.DeepClone();
        await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = to.Id, ["payload"] = to.Settings.DeepClone() });
    }

    /// <summary>The settings of one key count for its whole block. <paramref name="size"/>: how large that was before the change.</summary>
    private async Task ShareWithBlock(Ctx c, int size)
    {
        if (c.Row < 0) return;
        var keys = _contexts.Values.Where(o => o.IsKey && o.Action == c.Action && o.Device == c.Device && o.Row >= 0
            && (o == c || c.Action == TitleAction && o.Row == c.Row || c.Action == CoverAction && CoverSize(o) == size)).ToList();
        var block = Blocks.Touching(keys.Select(CellOf).ToList(), c.Id);
        foreach (var o in keys.Where(o => o != c && block.Contains(o.Id) && !JsonNode.DeepEquals(o.Settings, c.Settings))) await CopySettings(c, o);
    }

    // ---------- the cover ----------

    private sealed record CoverKey(Ctx C, int Size, int Column, int Row);

    private volatile CoverKey[] _coverKeys = Array.Empty<CoverKey>();
    private readonly object _coverLock = new();
    private CoverArt? _coverNow, _coverBefore;
    private DateTime _coverSince = DateTime.MinValue, _dimSince = DateTime.MinValue, _coverMissing;
    private bool _coverDim, _coverStarted, _coverLoop;
    private int _coverVersion;
    private (string Song, string Url)? _sharp;
    private static (string Song, string? Year) _year;

    /// <summary>The line below the title: the artist, with more or something else when you chose that.</summary>
    private string Below(Ctx c, MediaState s) => string.Join(" \u00b7 ", (Str(c, "below") switch
    {
        "none" => new string?[0], "year" => [YearNow(s)], "album" => [AboutNow(s)?.Album], "artistYear" => [s.Artist, YearNow(s)], "artistAlbum" => [s.Artist, AboutNow(s)?.Album],
        _ => [s.Artist],
    }).Where(x => x is { Length: > 0 }));

    /// <summary>What is known about the song that plays, only asked for when something shows it.</summary>
    private SongFacts.Song? AboutNow(MediaState s) => SongFacts.Get(s.Title, s.Artist, () => WithGate(RenderAll)).Song;

    /// <summary>The year the song first came out. Spotify knows only that of the album, which is right when it is older, or all there is.</summary>
    private string? YearNow(MediaState s)
    {
        var album = _year.Song == SongKey(s) ? _year.Year : null;
        if (AboutNow(s)?.Year is { } first) return album != null && string.CompareOrdinal(album, first) < 0 ? album : first;
        return SongFacts.Looking(s.Title, s.Artist) ? null : album;
    }

    // ---------- what you put on the cover ----------

    /// <summary>What a key of the cover shows: chosen by you for its place ("info": {"0,2": {"big": "year", "small": "ago", "at": "bottom", "side": "left"}}),
    /// else about the song on the bottom row. A top or bottom row where one key has something gets its shadow over all of it.</summary>
    private static BlockArt.Told? ToldOn(Ctx c, int size, int column, int row, string song)
    {
        if (size < 2 || !Flag(c, "facts", false)) return null;
        if (c.Settings["info"] is not JsonObject info)
            return row != size - 1 ? null : FactOn(column, size, song) is { } f ? new(f.Big, f.Small, "bottom", size > 2 ? column == 0 : column == 1, size == 2 && column == 0) : new("", "", "bottom");
        static string S(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        JsonObject? At(int x) => info[$"{x},{row}"] is JsonObject o && (S(o, "big") is not ("" or "none") || S(o, "small") is not ("" or "none")) ? o : null;
        var own = At(column);
        if ((own ?? Enumerable.Range(0, size).Select(At).FirstOrDefault(o => o != null)) is not { } any) return null;
        var at = S(any, "at") is "top" or "middle" ? S(any, "at") : "bottom";
        if (own == null) return at == "middle" ? null : new("", "", at);
        return new(FieldOf(S(own, "big"), song), FieldOf(S(own, "small"), song), at, S(own, "big") is "year", S(own, "big") is "title", S(own, "side"));
    }

    private static string FieldOf(string field, string song)
    {
        var name = song.Split('\u0001');
        var (of, about, artist) = _facts;
        if (field == "title") return BlockArt.Short(name[0]);
        if (field == "artist") return name.ElementAtOrDefault(1) ?? "";
        if (of != song) return "";
        return field switch
        {
            "year" => about?.Year ?? "",
            "ago" => Ago(about?.Year),
            "genre" => about?.Genre ?? "",
            "album" => about?.Album ?? "",
            "country" => artist?.Country ?? "",
            "since" => artist?.Since == null ? "" : (artist.Person ? "Born " : "Since ") + artist.Since,
            _ => "",
        };
    }

    private static string Ago(string? year) => int.TryParse(year, out var y) ? (DateTime.Now.Year - y) switch { <= 0 => "This year", 1 => "1 year ago", var n => $"{n} years ago" } : "";

    /// <summary>What is known of the song on the cover (Cover → About the song).</summary>
    private static (string Song, SongFacts.Song? About, SongFacts.Artist? Artist) _facts = ("", null, null);

    private bool FactsShown => _coverKeys.Any(k => k.Size > 1 && k.Row == k.Size - 1 && Flag(k.C, "facts", false));

    private string _factsAhead = "";
    private static bool _noArtist;

    private void LookUpFacts(MediaState s)
    {
        if (!FactsShown) return;
        var (song, artist) = SongFacts.Get(s.Title, s.Artist, () => WithGate(RenderAll));
        var year = _year.Song == SongKey(s) ? _year.Year : null;
        // An album can not be older than its songs: when Spotify's is, that one is right.
        if (song != null && year != null && string.CompareOrdinal(year, song.Year) < 0) song = song with { Year = year };
        song ??= year != null && !SongFacts.Looking(s.Title, s.Artist) ? new(year, null, null) : null;
        var now = (s.Cover?.Song ?? SongKey(s), song, artist);
        bool none = artist == null && !SongFacts.LookingFor(s.Artist);
        // The next songs already, so it is there at once when they start.
        if (song != null && (artist != null || none) && _factsAhead != now.Item1 && ApiOn && QueueList().Items is { Count: > 1 } queue && SpotifyApi.Same(queue[0].Name, s.Title))
        {
            _factsAhead = now.Item1;
            foreach (var next in queue.Skip(1).Take(2)) SongFacts.Get(next.Name, next.Sub, () => Task.CompletedTask);
        }
        if (_facts == now && _noArtist == none) return;
        lock (_coverLock) { (_facts, _noArtist) = (now, none); _coverVersion++; }
    }

    /// <summary>On the bottom row, over nine keys or more: the year with how long ago, where the artist is from and since when, the genre with the album.</summary>
    private static (string Big, string Small)? FactOn(int column, int size, string song)
    {
        // Over four keys: the song itself on the left, its year on the right.
        if (size == 2 && column == 0) return song.Split('\u0001') is [{ Length: > 0 } title, var by] ? (BlockArt.Short(title), by) : null;
        var (of, about, artist) = _facts;
        if (of != song) return null;
        if (column == (size == 2 ? 1 : 0) && about?.Year is { } year)
            return (year, Ago(year));
        if (column == 1 && size > 2 && artist != null && (artist.Country ?? artist.Since) != null)
            return artist.Country == null ? (artist.Since!, artist.Person ? "Born" : "Since") : (artist.Country, artist.Since == null ? "" : (artist.Person ? "Born " : "Since ") + artist.Since);
        // Nothing known about the artist: the album goes there.
        bool album = size > 2 && _noArtist && artist == null && about?.Album != null;
        if (column == 1 && album) return (about!.Album!, "Album");
        if (column == size - 1 && about?.Genre is { } genre) return (genre, album ? "" : about.Album ?? "");
        return null;
    }

    /// <summary>What all cover keys should show now. A new cover flows over the old one; paused it gets darker.</summary>
    private void ShowCover(MediaState s, bool track)
    {
        if (_coverKeys.Length == 0) return;
        if (track) LookUpFacts(s);
        if (track && _sharp is { } sharp && sharp.Song == SongKey(s))
        {
            _sharp = null;
            _ = Task.Run(async () =>
            {
                if (await SpotifyApi.Download(sharp.Url) is not { } bytes) return;
                await WithGate(() => { if (_media.Sharpen(s.Title, s.Artist, bytes)) ShowCover(_media.State, true); return Task.CompletedTask; });
            });
        }
        var art = track ? s.Cover : null;
        if (track && art == null)
        {
            // Windows names the song before it has the cover: the old one stays for a moment.
            if (_coverMissing == default) _coverMissing = DateTime.UtcNow;
            if (_coverNow != null && DateTime.UtcNow - _coverMissing < TimeSpan.FromSeconds(3)) art = _coverNow;
        }
        else _coverMissing = default;
        bool dim = track && !s.Playing;
        lock (_coverLock)
        {
            var now = DateTime.UtcNow;
            if (art?.Id != _coverNow?.Id || !_coverStarted)
            {
                // The same cover, but sharper, just takes its place.
                bool flows = _coverStarted && art?.Song != _coverNow?.Song;
                if (flows) (_coverBefore, _coverSince) = (_coverNow, now);
                _coverNow = art;
                _coverVersion++;
            }
            if (dim != _coverDim)
            {
                _coverDim = dim;
                _dimSince = _coverStarted ? now : DateTime.MinValue;
                _coverVersion++;
            }
            _coverStarted = true;
            if (_coverLoop) return;
            _coverLoop = true;
        }
        _ = Task.Run(CoverLoop);
    }

    /// <summary>
    /// Draws the cover keys until they are still. The more keys, the fewer pictures: 16 keys go to a new song in two steps,
    /// 4 keys in five.
    /// </summary>
    private async Task CoverLoop()
    {
        while (true)
        {
            var started = DateTime.UtcNow;
            var keys = _coverKeys;
            int version;
            double mix, dim;
            CoverArt? now, before;
            var (frame, time) = keys.Length switch { <= 2 => (40, 300.0), <= 6 => (60, 300.0), <= 9 => (100, 300.0), _ => (140, 280.0) };
            lock (_coverLock)
            {
                version = _coverVersion;
                mix = Math.Clamp((started - _coverSince).TotalMilliseconds / time, 0, 1);
                double d = Math.Clamp((started - _dimSince).TotalMilliseconds / time, 0, 1);
                dim = _coverDim ? d : 1 - d;
                if (mix >= 1) _coverBefore = null;
                (now, before) = (_coverNow, _coverBefore);
            }
            bool moving = mix < 1 || dim is > 0 and < 1;
            // The first step of a change already shows some of it.
            if (mix < 1) mix = Math.Max(mix, frame / time * 0.7);
            foreach (var (c, size, column, row) in keys)
            {
                var words = now == null ? null : ToldOn(c, size, column, row, now.Song);
                bool framed = size > 1 && Flag(c, "frame", false);
                bool logo = framed && Flag(c, "logo", true), rim = framed && !Block.NoRim(c.Settings);
                var sig = $"{logo}{framed}{Block.NoRim(c.Settings)}{Block.ThinRim(c.Settings, c.Device)}|{words}|{now?.Id}|{(mix < 1 ? before?.Id + mix.ToString("0.00") : "")}|{dim:0.00}|{size}|{column}|{row}";
                if (c.Gone || c.Picture == sig) continue;
                c.Picture = sig;
                try
                {
                    using var place = Block.Use(BlockPlace.Alone with { Thin = Block.ThinRim(c.Settings, c.Device) });
                    using var bmp = BlockArt.Piece(now, before, mix, dim, size, column, row, words, logo, rim);
                    // A JPEG smears the green over the cover: only while it moves.
                    await SendImageAsync(c, rim && !moving ? SpotifyMedia.DataUrl(bmp) : BlockArt.JpegUrl(bmp));
                }
                catch (Exception e) { Log.Write("cover: " + e.Message); }
            }
            lock (_coverLock)
                if (!moving && version == _coverVersion && keys == _coverKeys) { _coverLoop = false; return; }
            var rest = TimeSpan.FromMilliseconds(frame) - (DateTime.UtcNow - started);
            if (rest > TimeSpan.Zero) await Task.Delay(rest);
        }
    }

    // ---------- title and artist ----------

    private static readonly Dictionary<string, BlockArt.Lines> _fits = new();

    private static BlockArt.Lines Fit(string text, float most, float least, int rows, bool bold)
    {
        var key = $"{most}|{least}|{rows}|{bold}|{text}";
        if (_fits.TryGetValue(key, out var lines)) return lines;
        if (_fits.Count > 40) _fits.Clear();
        return _fits[key] = BlockArt.Fit(text, most, least, rows, bold);
    }

    private static BlockArt.Lines Large(string text, float most, float high, int key, int keys)
    {
        var id = $"large|{most}|{high}|{key}|{keys}|{text}";
        if (_fits.TryGetValue(id, out var lines)) return lines;
        if (_fits.Count > 40) _fits.Clear();
        return _fits[id] = BlockArt.Large(text, most, 17, high, key, keys);
    }

    /// <summary>A title in large letters.</summary>
    private static BlockArt.Lines TitleFit(string title, int keys)
    {
        return Large(title, 35, 82, 0, keys);
    }

    /// <summary>The title on the first key, the artist with the year below on the second, the time on the third.</summary>
    internal static BlockArt.Words SongWords(int key, int keys, string title, string artist, string? year, TimeSpan now, TimeSpan length) => key switch
    {
        0 => new(TitleFit(title, keys), BlockArt.Lines.None),
        1 => new(Large(artist, 30, year == null ? 88 : 64, key, keys), year == null ? BlockArt.Lines.None : Fit(year, 19, 15, 1, false)),
        2 when length > TimeSpan.Zero => new(Fit(Clock(now), 30, 20, 1, true), new([Clock(length)], 19)),
        _ => new(BlockArt.Lines.None, BlockArt.Lines.None),
    };

    /// <summary>On one key the title and artist together; on more a text of its own on each.</summary>
    private BlockArt.Words WordsOn(Ctx c, int key, int keys, MediaState s, bool running, bool track)
    {
        var none = BlockArt.Lines.None;
        if (!track) return key == 0 ? new(Fit(running ? "Nothing playing" : "Spotify is closed", 24, 18, 2, true), none) : new(none, none);
        var title = BlockArt.Short(s.Title);
        if (keys == 1) return new(Fit(title, 24, 17, 2, true), Fit(Below(c, s), 17, 15, 1, false));
        return SongWords(key, keys, title, s.Artist, key != 1 ? null : Str(c, "below") switch { "artistYear" => YearNow(s), "artistAlbum" => AboutNow(s)?.Album, _ => null }, s.Now, s.Duration);
    }

    private KeyLook TitleLook(Ctx c, MediaState s, bool running, bool track)
    {
        int keys = Math.Max(1, c.PlaceCount), key = Math.Clamp(c.PlaceColumn, 0, keys - 1);
        bool framed = LookOf(c) != "icon";
        var back = BackOf(c);
        double? played = track && Flag(c, "showTimeline", true) && s.Duration > TimeSpan.Zero ? s.Now / s.Duration : null;
        var words = WordsOn(c, key, keys, s, running, track);
        // The timeline only changes the key where it ends.
        const int step = BlockArt.Side + BlockArt.Gap;
        int end = played is { } p ? Math.Clamp(BlockArt.BarEnd(p, keys), key * step - 8, key * step + BlockArt.Side + 8) : -1;
        return new KeyLook($"{words.Id}|{end}|{framed}|{back?.ToArgb()}|{running}|{key}|{keys}",
            () => BlockArt.Title(words, played, framed, running, key, keys, back), Fade: SongKey(s) + running);
    }

    // ---------- one block ----------

    private BlockPlace BlockOf(Ctx c) => !c.IsKey || LookOf(c) != "border" ? BlockPlace.Alone
        : c.Action is CoverAction or TitleAction ? BlockPlace.Alone with { Bare = Block.NoRim(c.Settings), Thin = Block.ThinRim(c.Settings, c.Device) } // these have a frame of their own
        : Block.Find(CellIn(c), _contexts.Values.Where(k => k.IsKey && k.Action is not (CoverAction or TitleAction) && LookOf(k) == "border").Select(CellIn));

    private static Block.Key CellIn(Ctx c) => new(c.Settings, c.Device, c.Column, c.Row);

    private int _blockSeq;

    /// <summary>A key came or went: the keys beside it may be drawn differently. Once, when all keys of a page are there.</summary>
    private void BlocksChanged(Ctx c)
    {
        if (!c.IsKey || !Block.Wants(c.Settings)) return;
        int seq = ++_blockSeq;
        _ = Task.Delay(60).ContinueWith(_ => WithGate(async () =>
        {
            if (seq != _blockSeq) return;
            foreach (var k in _contexts.Values.Where(k => k.IsKey && Block.Wants(k.Settings)).ToList()) await RenderAsync(k);
        }));
    }

    // ---------- keys: the look ----------

    /// <summary>"border", "icon" (only the icon or the picture) or "color" (a background of your own).</summary>
    private static string LookOf(Ctx c) => Str(c, "look") switch { "border" => "border", "color" => "color", _ => "icon" };

    /// <summary>The background, when the key has one of its own.</summary>
    private static System.Drawing.Color? BackOf(Ctx c)
    {
        if (LookOf(c) != "color") return null;
        var color = Str(c, "color");
        return color.Length == 7 && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit)
            ? System.Drawing.ColorTranslator.FromHtml(color) : System.Drawing.ColorTranslator.FromHtml("#14623A");
    }

    /// <summary>
    /// What a new key or dial starts with. It is written in its settings: whatever is not there is how it was before
    /// version 2.2, so a key from before that keeps its look and what it does, also when nothing was ever set on it.
    /// </summary>
    private static JsonObject? Newest(Ctx c) => InBlock(c) ? null
        : c.IsKey ? new() { ["look"] = "border", ["moves"] = true }
        : c.Action == LyricsAction ? new() { ["lines"] = "three", ["align"] = "center", ["turn"] = "auto" } : null;

    private static readonly TimeSpan JustAdded = TimeSpan.FromSeconds(1.5), Settled = TimeSpan.FromSeconds(3);
    private readonly DateTime _startedAt = DateTime.UtcNow;
    private DateTime _piAt = DateTime.MinValue;
    private readonly List<(string Id, string Place, DateTime At)> _moved = new();

    /// <summary>A key came or went.</summary>
    private void Moved(string id, string place)
    {
        _moved.RemoveAll(m => DateTime.UtcNow - m.At > Settled);
        _moved.Add((id, place, DateTime.UtcNow));
    }

    private static string PlaceOf(Ctx c) => $"{c.Device}|{c.IsKey}|{c.Column}|{c.Row}";

    /// <summary>
    /// Stream Deck does not say that a key was just added. It is, when it is empty, came by itself (so not with a page) and
    /// Stream Deck opened its settings right away. In doubt it is an old one, which stays as it is.
    /// </summary>
    private async Task TakeNew(Ctx c)
    {
        var now = DateTime.UtcNow;
        if (!c.Blank || _piContext != c.Id || now - c.CameAt > JustAdded || now - _piAt > JustAdded || c.CameAt - _startedAt < Settled) return;
        if (_moved.Any(m => m.Id != c.Id && m.Place != PlaceOf(c) && (m.At - c.CameAt).Duration() < JustAdded)) return;
        c.Blank = false;
        if (Newest(c) is not { } fresh) return;
        foreach (var (name, value) in fresh) c.Settings[name] ??= value?.DeepClone();
        await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
        if (LyricsRow(c).FirstOrDefault(o => o != c) is { } beside) await CopyRowLook(beside, c);
        c.Sent.Clear();
        await RenderAsync(c);
    }

    // ---------- the volume dial ----------

    private static bool IsVolumeDial(Ctx c) => !c.IsKey && c.Action == VolumeAction;

    /// <summary>Pressed and turned: the next songs go by, and letting go plays the one you see. False: not for this dial (or no login).</summary>
    private async Task<bool> PickSong(Ctx c, int ticks)
    {
        if (!c.Picking)
        {
            if (!IsVolumeDial(c) || !c.Pressed || !ApiOn || Str(c, "pressTurn") != "queue" || !SpotifyRuns()) return false;
            c.Picking = c.Browse = c.Turned = true;
            c.BrowseKind = "queue";
            c.BrowseIndex = 0;
            c.PickUri = "";
        }
        var list = ListOf(c).Items;
        FollowPick(c, list);
        c.BrowseIndex = Math.Clamp(c.BrowseIndex + ticks, 0, Math.Max(0, list.Count - 1));
        c.PickUri = list.Count > 0 ? list[c.BrowseIndex].Uri : "";
        await RenderAsync(c);
        return true;
    }

    /// <summary>Another song began while you were choosing: the list moved up, your choice stays the same song.</summary>
    private static void FollowPick(Ctx c, List<ListItem> list)
    {
        if (c.PickUri.Length == 0 || c.BrowseIndex < list.Count && list[Math.Max(0, c.BrowseIndex)].Uri == c.PickUri) return;
        int i = list.FindIndex(x => x.Uri == c.PickUri);
        if (i >= 0) c.BrowseIndex = i;
    }

    private async Task PlayPick(Ctx c)
    {
        var list = ListOf(c).Items;
        FollowPick(c, list);
        int index = c.BrowseIndex;
        EndPick(c);
        await RenderAsync(c);
        if (index > 0 && index < list.Count)
        {
            await PlayItemAsync(c, list, index);
            await _media.RefreshAsync();
            await RenderAll();
        }
    }

    private static void EndPick(Ctx c)
    {
        c.Picking = c.Browse = c.Pressed = c.Turned = c.HoldFired = false;
        c.Count = 0;
        c.Seq++;
        c.PickUri = "";
        c.BrowseIndex = -1;
        c.LastUp = DateTime.UtcNow;
    }

    private DateTime _appVolumeTried = DateTime.MinValue;
    private int _volumeTries; // without an answer
    private bool _volumePlayed;

    private async Task RenderVolumeDial(Ctx c)
    {
        var s = _media.State;
        bool running = SpotifyRuns(), track = running && s.HasSession && s.Title.Length > 0, app = UsesAppVolume(c);
        if (running && app && !(Direct(c) && _sonos != null) && !_api.RateLimited)
        {
            // Turned here it is known at once. For the slider in the Spotify app itself: soon after that was in front, else now and then.
            if (s.Playing && !_volumePlayed) _volumeTries = 0;
            _volumePlayed = s.Playing;
            var age = _appVolume == null ? TimeSpan.FromSeconds(Math.Min(60, 5 << Math.Min(_volumeTries, 4))) : DateTime.UtcNow - _spotifyFrontAt < SpotifyFrontRecent ? LikedRecheck : TimeSpan.FromMinutes(5);
            var last = _appVolumeAt > _appVolumeTried ? _appVolumeAt : _appVolumeTried;
            if ((s.Playing || _appVolume == null) && DateTime.UtcNow - last > age) { _appVolumeTried = DateTime.UtcNow; RefreshAppVolume(); }
        }
        int? volume = !running ? null : VolumeNow(c);
        bool muted = running && MutedNow(c);
        string below;
        if (!running) below = "Spotify is closed";
        else if (DateTime.UtcNow < c.SeekUntil) below = Clock(c.SeekTarget) + " / " + Clock(s.Duration);
        else if (DateTime.UtcNow < c.VolumeUntil && Direct(c) && _sonos != null) below = "On Sonos";
        else if (Str(c, "showNext") == "none") below = "";
        else if (Str(c, "showNext") == "song" || !ApiOn || !track) below = track ? BlockArt.Short(s.Title) : "";
        else below = QueueList().Items is { Count: > 1 } next ? "Up next: " + BlockArt.Short(next[1].Name) : "";

        if (BoldDial.On(c.Id, c.Settings))
        {
            var bold = BoldModel.Volume(BoldColor(c), below, volume ?? 0, muted);
            if (volume == null && !muted) (bold.Value, bold.Word, bold.Unit, bold.Fill) = (null, "–", "", 0);
            BoldDial.Show(c.Id, c.Settings, SendAsync, bold);
            return;
        }
        await UseLayout(c, "layouts/volume.json");
        bool panel = DialSize.IsPanel(c.Settings);
        await SendChanged(c, new()
        {
            ["base"] = new() { ["opacity"] = panel ? 0 : 1 },
            ["icon"] = new() { ["value"] = Icons.Volume(volume ?? (muted ? 0 : 100), muted), ["opacity"] = running ? 1 : 0.4 },
            ["level"] = new() { ["value"] = muted ? "Mute" : volume is { } v ? v + "%" : "", ["opacity"] = muted ? 0.6 : 1 },
            ["bar"] = new() { ["value"] = volume ?? 0, ["bar_fill_c"] = muted ? "#555555" : "#FFFFFF", ["opacity"] = running ? 1 : 0.4 },
            ["below"] = new() { ["value"] = below },
            ["ring"] = new() { ["value"] = PanelArt.Ring(RingColor(c), panel, running ? 1f : 0.4f) },
        });
    }

    // ---------- the dial with all playlists ----------

    /// <summary>Liked Songs and every playlist in your library; without the login the ones chosen in the settings.</summary>
    private ListState Library()
    {
        if (ApiOn)
        {
            var mine = Load("library", TimeSpan.FromHours(6), async () =>
            {
                var all = await _api.Playlists();
                return all.Count == 0 && _api.LastStatus != 200 ? null
                    : all.Select(p => new ListItem(p.Uri, p.Name, "", p.Image)).Prepend(new ListItem("liked", "Liked Songs")).ToList();
            });
            if (mine.Items != null || mine.Loading) return mine;
        }
        return new ListState { Items = PlaylistList().Select(p => new ListItem(p.Uri, p.Name, "", p.Image)).ToList() };
    }

    private async Task RenderLibrary(Ctx c)
    {
        await UseLayout(c, "layouts/playlists.json");
        var (list, empty) = ListOf(c);
        int i = IndexOf(c, list);
        bool any = list.Count > 0, panel = DialSize.IsPanel(c.Settings);
        string name = any ? list[i].Name : empty;
        var rows = PlaylistName(name);
        bool plays = any && SpotifyRuns() && _media.State.HasSession && list[i].Uri == _api.PlayingFrom;
        var cover = any ? PlaylistCovers.Get(list[i], () => WithGate(() => RenderAsync(c)), 84) : null;
        await SendChanged(c, new()
        {
            ["base"] = new() { ["opacity"] = panel ? 0 : 1 },
            ["cover"] = new() { ["value"] = cover ?? Icons.Get("noArtwork") },
            ["name"] = new() { ["value"] = rows.Count > 1 ? rows[0] : "" },
            ["name2"] = new() { ["value"] = rows.Count > 1 ? rows[1] : "" },
            ["single"] = new() { ["value"] = rows.Count > 1 ? "" : name },
            ["state"] = new() { ["value"] = !any ? "" : plays ? _media.State.Playing ? "Playing" : "Paused" : "Playlist", ["color"] = plays ? SpotifyGreen : "#B3B3B3" },
            ["position"] = new() { ["value"] = any ? $"{i + 1}/{list.Count}" : "" },
            ["bar"] = new() { ["value"] = list.Count > 1 ? (int)Math.Round(100.0 * (i + 1) / list.Count) : 0, ["opacity"] = any ? 1 : 0 },
            ["ring"] = new() { ["value"] = PanelArt.Ring(RingColor(c), panel, 1f) },
        });
    }

    private readonly Dictionary<string, List<string>> _names = new();

    /// <summary>A name on one or two rows; the second is cut off when it is longer still.</summary>
    private List<string> PlaylistName(string name)
    {
        if (_names.TryGetValue(name, out var known)) return known;
        if (_names.Count > 400) _names.Clear();
        using var bmp = new System.Drawing.Bitmap(1, 1);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        using var font = new System.Drawing.Font("Segoe UI Semibold", 16, System.Drawing.GraphicsUnit.Pixel);
        var rows = LyricsArt.Wrap(g, name, font, 124);
        if (rows.Count > 2) rows = new() { rows[0], LyricsArt.Cut(g, string.Join(' ', rows.Skip(1)), font, 124) };
        return _names[name] = rows;
    }
}
