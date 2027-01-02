using System.Drawing;
using System.Text.Json.Nodes;
using StanSpotify;

namespace GameVolume;

/// <summary>
/// What you watch over several keys: the picture of the episode (Series Picture, 2x2 to 4x4), its title with the timeline
/// (Series Title) and what you watched last (Continue Watching Wide). Every key finds its own part by its place, and the
/// settings of one key count for its whole block. Drawn by BlockArt. Everything here runs inside the gate.
/// </summary>
internal sealed partial class Plugin
{
    private const string PictureKey = "com.stan.gamevolume.seriespicture", TitleKey = "com.stan.gamevolume.seriestitle", WideKey = "com.stan.gamevolume.watchwide";

    private static bool IsBlock(string? action) => action is PictureKey or TitleKey or WideKey;

    // ---------- what all of this is about ----------

    private static bool VideoSite(Watched w) => w.Info is { VideoSite: true };
    private static readonly TimeSpan StaysPaused = TimeSpan.FromMinutes(10);
    private static TimeSpan StoppedFor(BrowserVideo v) => DateTime.UtcNow - DateTime.UnixEpoch.AddMilliseconds(v.Stopped);

    /// <summary>What plays, else what you just chose, else what you paused or watched last. YouTube only while you watch it.</summary>
    private (Watched Item, BrowserVideo? Video)? Subject()
    {
        var history = WatchHistory.ListWithTrackers("", false);
        var heard = _open.Where(x => !x.Video.Muted).ToList();
        if (heard.Where(x => x.Video.Playing).OrderByDescending(x => x.Video.Used).FirstOrDefault() is { Video: not null } playing) return playing;
        var chosen = _opening.Where(o => o.Value.Until > DateTime.UtcNow).OrderByDescending(o => o.Value.Until).Select(o => o.Key).FirstOrDefault();
        if (chosen != null && history.FirstOrDefault(w => SeriesId(w) == chosen) is { } opening) return (opening, VideoOf(opening));
        var last = history.FirstOrDefault();
        var paused = heard.Where(x => x.Video.Stopped > 0 && (!VideoSite(x.Item) || StoppedFor(x.Video) < StaysPaused)).OrderByDescending(x => x.Video.Stopped).FirstOrDefault();
        // A tab that was left open is no reason to go back to it: you watched something else since.
        if (paused.Video != null && (last == null || SeriesId(last) == SeriesId(paused.Item) || last.At < DateTime.UnixEpoch.AddMilliseconds(paused.Video.Stopped).AddMinutes(1))) return paused;
        if (last == null) return null;
        var open = _open.FirstOrDefault(x => SeriesId(x.Item) == SeriesId(last));
        return open.Video != null ? open : (last, null);
    }

    /// <summary>Where it is and how long it is, in seconds. Disney+ tells that only to Windows.</summary>
    private (double At, double Length, double Rate)? TimeOf(Watched w, BrowserVideo? v)
    {
        if (v is { Duration: > 1 }) return (BrowserVideos.At(v).TotalSeconds, v.Duration, v.Rate > 0 ? v.Rate : 1);
        if (v != null && _media.GetValueOrDefault(v.App) is { HasTimeline: true, Live: false } m && m.Video == v) return (m.Position.TotalSeconds, m.Duration.TotalSeconds, 1);
        return w.Duration > 1 ? (w.Position, w.Duration, 1) : null;
    }

    /// <summary>Browsers whose video does not tell its length to the extension: then Windows is asked.</summary>
    private IEnumerable<string> TimelineApps() => _seeks.Count > 0 || _keys.Values.Any(k => IsBlock(k.Action))
        ? _videos.All().Where(v => v is { Duration: <= 1, Live: false }).Select(v => v.App).ToList() : [];

    private static string EpisodeCode(Watched w) => w.Episode is not { } e ? "" : w.Season is { } s ? $"S{s} E{e}" : $"E{e}";

    private BlockArt.Scene SceneOf(Watched w, BrowserVideo? v)
    {
        var (name, title) = WatchKeys.Names(w);
        var code = EpisodeCode(w);
        var service = WatchKeys.ServiceOf(w);
        var time = TimeOf(w, v);
        double left = time is { } t ? Math.Max(0, t.Length - t.At) : 0;
        bool plays = v is { Playing: true };
        return new BlockArt.Scene(name, code.Length > 0 && title.Length > 0 ? code + "  " + title : code + title, service?.Id, SeriesArt.ColorsOf(w.Series, w.Art, service?.Color),
            time is { } d ? d.At / d.Length : null, time == null ? "" : $"{Math.Max(1, (int)Math.Ceiling(left / 60))} min left",
            time is { } r && v != null ? "Ends at " + BlockArt.TimeOfDay(DateTime.Now.AddSeconds(left / r.Rate)) : "", plays,
            !plays && _opening.TryGetValue(SeriesId(w), out var o) && DateTime.UtcNow < o.Until ? o.Say : "");
    }

    // ---------- pressing ----------

    // Keep in step with DEFAULTS in series.html.
    private static string BlockGesture(SKey k, string gesture)
    {
        var what = k.Str(gesture, gesture switch
        {
            "click" => "playpause",
            "double" => k.Action == TitleKey ? "none" : "fullscreen",
            _ => k.Action == TitleKey ? "none" : "service",
        });
        return what == "page" ? $"page {(int.TryParse(k.Settings[gesture + "Page"]?.ToString(), out var page) && page > 0 ? page : 1)}" : what;
    }

    /// <summary>A page of the profile, through the Pages plugin.</summary>
    private void OpenPage(int page, string id) => _ = Task.Run(async () =>
    {
        bool went = false;
        try { went = (bool?)(await StanRemote.Remote.Ask("pages", new JsonObject { ["cmd"] = "go", ["page"] = page }, 4))?["ok"] == true; }
        catch (Exception e) { SettingsStore.Log("page: " + e.Message); }
        if (!went) await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = id });
    });

    private async Task PressBlock(SKey k)
    {
        if (BlockGesture(k, "double") == "none") { await RunOnSubject(BlockGesture(k, "click"), k.Id); return; }
        if (k.Click != null)
        {
            k.Click.Cancel();
            k.Click = null;
            await RunOnSubject(BlockGesture(k, "double"), k.Id);
            return;
        }
        var wait = k.Click = new CancellationTokenSource();
        _ = Task.Delay(300, wait.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : WithGate(async () =>
        {
            if (k.Click != wait) return; // a second press came just now
            k.Click = null;
            await RunOnSubject(BlockGesture(k, "click"), k.Id);
        }));
    }

    /// <summary>One of the gestures, for what you watch; with nothing open, play and fullscreen go on with what you watched last.</summary>
    private async Task RunOnSubject(string what, string id)
    {
        if (what == "none") return;
        if (what.StartsWith("page ")) { OpenPage(int.Parse(what[5..]), id); return; }
        LookAtVideos();
        if (Subject() is not var (w, v)) { await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = id }); return; }
        if (what == "service") { await _watch.Do(w, "service", "", id); return; }
        if (v == null)
        {
            if (what is "playpause" or "fullscreen") OpenSeries(w, id);
            else await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = id });
            await RenderKeys();
            return;
        }
        _videos.Hold(v);
        _opening.Clear(); // you are busy with this one, not with what you wanted to open
        switch (what)
        {
            case "playpause": _videos.Play(v, !v.Playing); break;
            case "next": _videos.Act(v, "next"); break;
            case "restart": if (v.CanSeek) _videos.Seek(v, TimeSpan.Zero); else _videos.Act(v, "previous"); break;
            case "fullscreen":
                var info = BrowserVideos.Info(v) with { Service = v.Service };
                await OnWindow(() => ToggleFullscreen(v.App, info, any: false));
                break;
        }
        await RenderKeys();
    }

    // ---------- which key shows what ----------

    private static Blocks.Cell CellOf(SKey k) => new(k.Id, k.Column, k.Row);

    /// <summary>The keys of the same kind on the same device that touch this one, with itself.</summary>
    private List<SKey> BlockOf(SKey k)
    {
        if (k.Row < 0) return [k];
        // A title goes on in its own row only.
        var near = _keys.Values.Where(o => o.Action == k.Action && o.Device == k.Device && o.Row >= 0 && (k.Action == PictureKey || o.Row == k.Row)).ToList();
        var touching = Blocks.Touching(near.Select(CellOf).ToList(), k.Id);
        return near.Where(o => touching.Contains(o.Id)).ToList();
    }

    private bool _joinSoon;

    /// <summary>A key put beside a block that is already set up joins it.</summary>
    private void JoinSoon()
    {
        if (_joinSoon) return;
        _joinSoon = true;
        _ = Task.Delay(80).ContinueWith(_ => WithGate(async () =>
        {
            _joinSoon = false;
            foreach (var k in _keys.Values.Where(k => IsBlock(k.Action) && k.Settings.Count == 0).ToList())
                if (BlockOf(k).FirstOrDefault(o => o.Settings.Count > 0) is { } example) await TakeSettings(k, example);
            await RenderKeys();
        }));
    }

    /// <summary>For the settings of a Series Picture: how large its block is and where this key is in it.</summary>
    private async Task TellPlace(SKey k)
    {
        int size = PictureSize(k);
        var (column, row, _) = k.Row < 0 ? default : Blocks.Squares(_keys.Values.Where(o => o.Action == PictureKey && o.Device == k.Device && o.Row >= 0 && PictureSize(o) == size).Select(CellOf), size).GetValueOrDefault(k.Id);
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = k.Id, ["action"] = k.Action,
            ["payload"] = new JsonObject { ["place"] = new JsonObject { ["size"] = size, ["column"] = column, ["row"] = row, ["video"] = Subject() is var (w, _) && VideoSite(w) } },
        });
    }

    private Task TakeSettings(SKey k, SKey from)
    {
        k.Settings = (JsonObject)from.Settings.DeepClone();
        return SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = k.Id, ["payload"] = k.Settings.DeepClone() });
    }

    private async Task ShareWithBlock(SKey k)
    {
        foreach (var o in BlockOf(k).Where(o => o != k && !JsonNode.DeepEquals(o.Settings, k.Settings))) await TakeSettings(o, k);
    }

    // ---------- drawing ----------

    /// <summary>The large picture in one size. A new one, or paused, flows over the one before.</summary>
    private sealed class Large
    {
        public string Id = "";
        public Bitmap Now = null!;
        public Bitmap? Before;
        public DateTime Since, Waiting;
    }

    private readonly Dictionary<(int Size, bool Logo, bool Sign, bool Apart), Large> _large = new();
    private bool _flowing;
    private const double FlowMs = 320;

    private async Task RenderBlocks()
    {
        var keys = _keys.Values.Where(k => IsBlock(k.Action)).ToList();
        if (keys.Count == 0)
        {
            foreach (var x in _large.Values) { x.Now.Dispose(); x.Before?.Dispose(); }
            _large.Clear();
            return;
        }
        var subject = Subject();
        var scene = subject is var (w, v) ? SceneOf(w, v) : null;
        var (art, loading) = subject is { } a && keys.Any(k => k.Action != TitleKey) ? BigArt.Get(a.Item) : default;
        var artId = subject is { } b ? $"{BigArt.KeyOf(b.Item)}|{art != null}|{(art == null ? scene!.Colors.Light : "")}|{SeriesArt.LogoPicture(scene!.Service) != null}" : "";
        try
        {
            var about = subject is { } seen && art != null ? VideoFacts.Get(seen.Item) : null;
            // The devices where a Series Picture tells whose video it is.
            var told = keys.Where(k => k.Action == PictureKey && Apart(k, PictureSize(k), about)).Select(k => k.Device).ToHashSet();
            // Where Series Title tells the likes, the picture beside it does not.
            var liked = keys.Where(k => k.Action == TitleKey && told.Contains(k.Device) && MiddleOf(k) != "none" && BlockOf(k).Count > 1).Select(k => k.Device).ToHashSet();
            double rest = subject is var (item, playing) && TimeOf(item, playing) is { } time ? Math.Max(0, time.Length - time.At) : -1;
            bool runs = false;
            await RenderPictures(keys.Where(k => k.Action == PictureKey).ToList(), scene, art, artId, loading, subject, liked);
            foreach (var k in keys.Where(k => k.Action != PictureKey))
            {
                // Its place in the row; Continue Watching Wide takes two keys at a time.
                var row = BlockOf(k).OrderBy(o => o.Column).ToList();
                int at = row.IndexOf(k), count = row.Count;
                if (k.Action == WideKey) (at, count) = (at % 2, Math.Min(2, count - at / 2 * 2));
                count = Math.Min(count, 9);
                if (scene == null) { await SendKey(k, "none" + k.Look, () => SeriesArt.Nothing(k.Look)); continue; }
                bool title = k.Action == TitleKey;
                BlockArt.Beside? middle = null;
                var clock = "";
                if (title && told.Contains(k.Device))
                {
                    var show = MiddleOf(k);
                    var chapter = show == "chapter" && rest >= 0 && TimeOf(subject!.Value.Item, subject.Value.Video) is { } moment ? about!.Playing(moment.At) : null;
                    // On two keys "Ends at" stands where the likes would be.
                    if (show == "chapter" && count < 3) show = "likes";
                    middle = show == "none" ? new(show) : new(show, about!.Likes, VideoFacts.Dislikes(subject!.Value.Item), chapter is var (number, _) ? $"Chapter {number} / {about.Chapters!.Length}" : "", chapter?.Title ?? "");
                }
                var scores = title && count > 2 && middle == null ? Scores.Of(subject!.Value.Item) : null;
                if (title && rest >= 0)
                {
                    // The seconds are no reason to draw the other keys.
                    bool here = at == 0;
                    clock = here ? BlockArt.Clock(TimeSpan.FromSeconds(Math.Floor(rest))) : "0:00";
                    runs |= here && rest > 0 && scene.Playing;
                }
                var bar = scene.Done is { } done ? Math.Round(BlockArt.Wide(count) * done / 2) : -1;
                var from = $"{at}/{count}|{middle}|{scores}|{clock}|{k.Look}|{(title ? scene.Service + (SeriesArt.LogoPicture(scene.Service) != null) : artId)}|{scene with { Colors = default, Done = bar, Ends = title ? scene.Ends : "" }}";
                await SendKey(k, from, () =>
                {
                    using var whole = title ? BlockArt.Title(scene, k.Look, count, clock, middle, scores) : BlockArt.Continue(scene, art, k.Look, count);
                    return BlockArt.Piece(whole, null, 1, at, 0, false);
                });
            }
            if (runs) NextSecond(rest, subject!.Value.Video is { Rate: > 0 } v1 ? v1.Rate : 1);
        }
        catch (Exception e) { SettingsStore.Log("series block: " + e.Message); }
    }

    /// <summary>What stands on Series Title where the channel would be, beside a picture that tells it already. Keep in step with series.html.</summary>
    private static string MiddleOf(SKey k) => k.Str("middle", "chapter") switch { "likes" => "likes", "none" => "none", _ => "chapter" };

    private bool _ticking;

    /// <summary>Draws again right when the clock goes to its next second; the loop of the plugin is slower than that.</summary>
    private void NextSecond(double rest, double rate)
    {
        if (_ticking) return;
        _ticking = true;
        _ = Task.Delay(TimeSpan.FromSeconds(Math.Clamp((rest - Math.Floor(rest)) / rate + .02, .05, 1.1))).ContinueWith(_ => WithGate(() => { _ticking = false; return RenderBlocks(); }));
    }

    /// <summary>Only drawn when something changed, and only sent when that is on this key.</summary>
    private async Task SendKey(SKey k, string from, Func<string> draw)
    {
        using var block = Block.Use(Block.Of(k.Id));
        from += Block.Now;
        if (k.Drawn == from) return;
        var image = draw();
        k.Drawn = from;
        if (k.Sent == image) return;
        k.Sent = image;
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = k.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    /// <summary>As many keys wide and high as there are together: 2, 3 or 4. A single key shows all of it.</summary>
    private int PictureSize(SKey k)
    {
        if (k.Row < 0) return 1;
        var block = BlockOf(k);
        int wide = block.Max(o => o.Column) - block.Min(o => o.Column) + 1, high = block.Max(o => o.Row) - block.Min(o => o.Row) + 1;
        return Math.Clamp(Math.Min(wide, high), 1, 4);
    }

    /// <summary>What is told about a video stands apart from its picture, unless you chose what is on the keys.</summary>
    private static bool Apart(SKey k, int size, VideoFacts.Facts? about) => size > 2 && about != null && PictureInfo.Of(k.Settings, true) == null;

    private async Task RenderPictures(List<SKey> keys, BlockArt.Scene? scene, Bitmap? art, string artId, bool loading, (Watched Item, BrowserVideo? Video)? subject, HashSet<string> liked)
    {
        bool moving = false;
        var now = DateTime.UtcNow;
        bool video = subject is var (seen, _) && VideoSite(seen);
        var about = subject is var (watched, _) ? VideoFacts.Get(watched) : null;
        foreach (var same in keys.GroupBy(k =>
        {
            int size = PictureSize(k), sign = size % 2 == 1 ? size / 2 : size - 1;
            var spots = scene == null ? null : PictureInfo.Of(k.Settings, video);
            return (Size: size, Logo: PictureInfo.On(spots, 0, 0) == null, Sign: PictureInfo.On(spots, sign, sign) == null, Apart: art != null && Apart(k, size, about));
        }).ToList())
        {
            int size = same.Key.Size;
            var id = scene == null ? "none" : $"{artId}|{scene.Playing}|{scene.Busy.Length > 0}";
            var large = _large.GetValueOrDefault(same.Key);
            if (large == null) _large[same.Key] = large = new Large { Id = id, Now = BlockArt.Picture(scene, art, size, same.Key.Logo, same.Key.Sign, same.Key.Apart) };
            else if (large.Id != id)
            {
                // The picture of the next episode is on its way: the old one stays for a moment.
                if (loading && large.Waiting == default) large.Waiting = now;
                if (!loading || now - large.Waiting > TimeSpan.FromSeconds(3))
                {
                    large.Before?.Dispose();
                    (large.Id, large.Before, large.Now, large.Since, large.Waiting) = (id, large.Now, BlockArt.Picture(scene, art, size, same.Key.Logo, same.Key.Sign, same.Key.Apart), now, default);
                }
            }
            double mix = large.Before == null ? 1 : Math.Clamp(.3 + (now - large.Since).TotalMilliseconds / FlowMs, 0, 1);
            if (mix >= 1) { large.Before?.Dispose(); large.Before = null; } else moving = true;
            // Several of them can touch each other.
            var places = same.Where(k => k.Row >= 0).GroupBy(k => k.Device).SelectMany(d => Blocks.Squares(d.Select(CellOf), size)).ToDictionary(x => x.Key, x => x.Value);
            foreach (var k in same)
            {
                var (column, row, _) = places.GetValueOrDefault(k.Id);
                (Color, int)? rim = size > 1 && scene != null ? (ColorTranslator.FromHtml(SeriesArt.ServiceColor(scene.Service)), size) : null;
                var spots = scene == null ? null : PictureInfo.Of(k.Settings, video);
                if (PictureInfo.On(spots, column, row) is { } spot)
                {
                    var (item, playing) = subject!.Value;
                    double length = TimeOf(item, playing) is { } time ? time.Length : 0;
                    string Say(string field) => PictureInfo.Say(field, scene!, WatchKeys.ServiceOf(item), length, about);
                    int middle = size % 2 == 1 ? size / 2 : size - 1;
                    var text = new PictureInfo.Text(spot.Channel ? "" : Say(spot.Big), Say(spot.Small), spot.Place, PictureInfo.SmallInRow(spots!, row, spot.Place),
                        spot.Channel ? about?.Channel : null, !scene!.Playing && scene.Busy.Length == 0 && (column, row) == (middle, middle));
                    await SendKey(k, $"info|{spot.Side}|{text with { Channel = null }}|{text.Channel?.Length}|{rim}|{large.Id}|{mix:0.00}|{size}|{column}|{row}", () =>
                    {
                        using var words = BlockArt.Info(text, PictureInfo.EdgesOf(spot.Side, column, size, rim != null && !Block.Now.Bare));
                        return BlockArt.Piece(large.Now, large.Before, mix, column, row, true, null, rim, words);
                    });
                    continue;
                }
                bool apart = same.Key.Apart;
                if (apart && row == size - 1)
                {
                    bool likes = size > 3 || !liked.Contains(k.Device);
                    await SendKey(k, $"about|{likes}|{scene!.Episode}|{rim}|{large.Id}|{mix:0.00}|{size}|{column}|{about!.Followers}|{about.Views}|{about.Likes}|{about.Live}|{about.Age()}|{about.Out}|{about.Channel?.Length}", () =>
                    {
                        using var words = BlockArt.About(about, scene!.Episode, size, ColorTranslator.FromHtml(SeriesArt.ServiceColor(scene.Service)), !Block.Now.Bare, likes);
                        return BlockArt.Piece(large.Now, large.Before, mix, column, row, true, words, rim, null, true);
                    });
                    continue;
                }
                await SendKey(k, $"{rim}|{size}|{column}|{row}|{large.Id}|{mix:0.00}|{apart}", () => BlockArt.Piece(large.Now, large.Before, mix, column, row, true, null, rim, null, apart));
            }
        }
        if (!moving || _flowing) return;
        _flowing = true;
        _ = Task.Delay(80).ContinueWith(_ => WithGate(() => { _flowing = false; return RenderBlocks(); }));
    }
}
