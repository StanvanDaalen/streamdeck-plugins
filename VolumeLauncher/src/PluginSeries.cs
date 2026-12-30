using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// The keys for watching series: a key per series (Series Key), the green block that controls what plays (Video Control),
/// the episodes that come out soon (Upcoming Key), Trakt, and what is open now (PluginNowOpen.cs). Drawn by SeriesArt.
/// Everything here runs inside the gate.
/// </summary>
internal sealed partial class Plugin
{
    private const string SeriesKey = "com.stan.gamevolume.serieskey", ControlKey = "com.stan.gamevolume.control",
        UpcomingKey = "com.stan.gamevolume.upcoming", TraktKey = "com.stan.gamevolume.trakt", NowOpenKey = "com.stan.gamevolume.nowopen";

    private sealed class SKey
    {
        public required string Id, Action, Device;
        public int Row, Column;
        public JsonObject Settings = new();
        public string? Sent;
        public bool Down;
        public CancellationTokenSource? Hold;
        /// <summary>Several quick presses count from where the one before went to.</summary>
        public TimeSpan JumpTo;
        public DateTime JumpUntil;
        /// <summary>Held: until then a press takes the series away.</summary>
        public DateTime AskUntil;
        /// <summary>A key that shows a part (PluginBlocks.cs): waits for a second press, and what its block was drawn from.</summary>
        public CancellationTokenSource? Click;
        public string? Drawn;

        public string Str(string key, string fallback) => Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;
        public SeriesArt.Look Look => SeriesArt.Look.Of(Str("look", "border"), Str("color", ""));
        public bool Flag(string key) => Settings[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    }

    private readonly Dictionary<string, SKey> _keys = new();
    private bool _keysSoon;

    private static bool IsSeriesPart(string? action) => action is SeriesKey or ControlKey or UpcomingKey or TraktKey or NowOpenKey || IsBlock(action);

    private async Task OnSeriesPart(string ev, string id, string action, JsonObject m)
    {
        var payload = m["payload"] as JsonObject;
        if (ev == "willAppear")
        {
            // A page that comes up shows what you watched last first; while it stays, every series keeps its key.
            if (action == SeriesKey && !_keys.Values.Any(k => k.Action == SeriesKey)) _order.Clear();
            _keys[id] = new SKey
            {
                Id = id, Action = action, Device = (string?)m["device"] ?? "", Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(),
                Row = (int?)payload?["coordinates"]?["row"] ?? (IsBlock(action) ? -1 : 0), // -1: in a multi action
                Column = (int?)payload?["coordinates"]?["column"] ?? 0,
            };
            RenderKeysSoon();
            if (IsBlock(action)) JoinSoon();
            return;
        }
        if (!_keys.TryGetValue(id, out var k)) return;
        switch (ev)
        {
            case "willDisappear":
                k.Hold?.Cancel();
                k.Click?.Cancel();
                _keys.Remove(id);
                if (IsBlock(action)) RenderKeysSoon(); // the others have another place now
                break;
            case "didReceiveSettings":
                k.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (IsBlock(action)) await ShareWithBlock(k);
                // How an episode to come is shown counts for all of them on the page.
                if (action == UpcomingKey && k.Settings["coming"] is { } how)
                    foreach (var o in _keys.Values.Where(o => o != k && o.Action == UpcomingKey && o.Device == k.Device && !JsonNode.DeepEquals(o.Settings["coming"], how)).ToList())
                    {
                        o.Settings["coming"] = how.DeepClone();
                        await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = o.Id, ["payload"] = o.Settings.DeepClone() });
                    }
                await RenderKeys();
                break;
            case "propertyInspectorDidAppear" or "propertyInspectorDidDisappear": await _watch.Panel(id, ev == "propertyInspectorDidAppear"); break;
            case "sendToPlugin" when payload != null && action == PictureKey: await TellPlace(k); break;
            case "sendToPlugin" when payload != null: await _watch.FromPi(payload); break;
            case "keyDown":
                k.Down = true;
                k.Hold?.Cancel();
                var timer = k.Hold = new CancellationTokenSource();
                _ = Task.Delay(600, timer.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : WithGate(async () =>
                {
                    if (!k.Down || timer.IsCancellationRequested) return;
                    k.Down = false;
                    await HoldKey(k);
                }));
                break;
            case "keyUp":
                k.Hold?.Cancel();
                if (!k.Down) break;
                k.Down = false;
                await PressKey(k);
                break;
        }
    }

    /// <summary>All keys of a page come one by one: drawn once they are all there, as they look at each other.</summary>
    private void RenderKeysSoon()
    {
        if (_keysSoon) return;
        _keysSoon = true;
        _ = Task.Delay(40).ContinueWith(_ => WithGate(() => { _keysSoon = false; return RenderKeys(); }));
    }

    private Task PressKey(SKey k) => k.Action switch
    {
        SeriesKey => PressSeries(k),
        ControlKey => PressControl(k),
        UpcomingKey => PressUpcoming(k),
        TraktKey => PressTrakt(k),
        _ when IsBlock(k.Action) => PressBlock(k),
        _ => PressNowOpen(k),
    };

    private async Task HoldKey(SKey k)
    {
        if (k.Action == SeriesKey)
        {
            if (k.Str("hold", "service") == "remove")
            {
                if (SeriesOn(k) is null) return;
                k.AskUntil = DateTime.UtcNow.AddSeconds(4);
                await RenderKeys();
                _ = Task.Delay(4100).ContinueWith(_ => WithGate(RenderKeys));
            }
            else if (k.Str("hold", "service") is not "none" and var what) await _watch.Do(SeriesOn(k)?.Item, what, "", k.Id);
        }
        else if (k.Action == UpcomingKey)
        {
            if (ComingOn(k) is { } c) _ = Task.Run(() => _watch.Open(c.Url, SeriesBrowser()));
        }
        else if (IsBlock(k.Action)) await RunOnSubject(BlockGesture(k, "hold"), k.Id);
        else await PressKey(k);
    }

    private Task Alert(SKey k) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = k.Id });

    /// <summary>The keys of this kind that fill themselves, in reading order.</summary>
    private List<SKey> Row(string action) => _keys.Values.Where(k => k.Action == action && k.Str("series", "").Length == 0)
        .OrderBy(k => k.Device, StringComparer.Ordinal).ThenBy(k => k.Row).ThenBy(k => k.Column).ToList();

    // ---------- a key per series ----------

    /// <summary>The order of the series on the keys. Fixed while they are in view: what you watch would otherwise jump to the first key.</summary>
    private List<string> _order = new();
    /// <summary>What was pressed and does not play yet: until when that shows, and what it says.</summary>
    private readonly Dictionary<string, (DateTime Until, string Say)> _opening = new();
    /// <summary>What is open in the browser, with its video.</summary>
    private List<(Watched Item, BrowserVideo Video)> _open = new();

    private static string SeriesId(Watched w) => (w.Series.Length > 0 ? w.Series : w.Title).Trim().ToLowerInvariant();

    private void LookAtVideos()
    {
        _open = _videos.All().Select(v => (Item: WatchHistory.Of(v, DateTime.UtcNow), Video: v)).Where(x => x.Item != null).Select(x => (x.Item!, x.Video)).OrderByDescending(x => x.Video.Playing).ToList();
        foreach (var x in _open.Where(x => x.Video.Playing)) _opening.Remove(SeriesId(x.Item));
    }

    private BrowserVideo? VideoOf(Watched w) => _open.FirstOrDefault(x => SeriesId(x.Item) == SeriesId(w)).Video;

    private List<Watched> SeriesInOrder(int shown)
    {
        var now = WatchHistory.ListWithTrackers("", false).DistinctBy(SeriesId).ToDictionary(SeriesId);
        var newest = now.Keys.FirstOrDefault();
        if (_order.Count == 0 || newest != null && !_order.Take(shown).Contains(newest)) _order = now.Keys.ToList();
        else
        {
            _order.RemoveAll(x => !now.ContainsKey(x));
            _order.AddRange(now.Keys.Except(_order).ToList());
        }
        // The episode that is open now, instead of the one that stands in the list until half a minute of it has played.
        return _order.Select(x => _open.FirstOrDefault(o => SeriesId(o.Item) == x).Item is { } open && open.Service != "youtube" ? open : now[x]).ToList();
    }

    private (Watched Item, BrowserVideo? Video)? SeriesOn(SKey k)
    {
        var row = Row(SeriesKey);
        // A series with a key of its own does not show on the others as well.
        var own = _keys.Values.Where(x => x.Action == SeriesKey).Select(x => x.Str("series", "").Trim().ToLowerInvariant()).Where(x => x.Length > 0).ToHashSet();
        var all = SeriesInOrder(row.Count + own.Count);
        var mine = k.Str("series", "").Trim().ToLowerInvariant();
        var item = mine.Length > 0 ? all.FirstOrDefault(w => SeriesId(w) == mine) : all.Where(w => !own.Contains(SeriesId(w))).ElementAtOrDefault(row.IndexOf(k));
        return item == null ? null : (item, VideoOf(item));
    }

    private string SeriesBrowser() => WatchHistory.List("", true).Select(w => w.App).FirstOrDefault(a => a.Length > 0) ?? "chrome";

    private async Task PressSeries(SKey k)
    {
        if (SeriesOn(k) is not { } on) { await Alert(k); return; }
        if (DateTime.UtcNow < k.AskUntil)
        {
            k.AskUntil = default;
            WatchHistory.RemoveSeries(on.Item);
            await RenderKeys();
            return;
        }
        if (on.Video is { Playing: true } playing) { _videos.Hold(playing); _videos.Play(playing, false); return; }
        OpenSeries(on.Item, k.Id);
        await RenderKeys();
    }

    /// <summary>Goes on with this series and says so on its key; <paramref name="done"/> hears whether it opened.</summary>
    private void OpenSeries(Watched w, string id, Func<bool, Task>? done = null)
    {
        var name = SeriesId(w);
        bool vpn = WatchKeys.ServiceOf(w) is { } s && WatchKeys.NeedsVpn(s.Id);
        _opening[name] = (DateTime.UtcNow.AddSeconds(vpn ? 95 : 15), vpn ? "VPN first\u2026" : "Opening\u2026");
        _ = Task.Run(async () => // finding the tab or connecting takes a while: the keys keep answering
        {
            bool opened = await _watch.Continue(w, id);
            await WithGate(async () =>
            {
                if (!opened) _opening.Remove(name);
                else if (_opening.ContainsKey(name)) _opening[name] = (DateTime.UtcNow.AddSeconds(15), "Opening\u2026");
                if (done != null) await done(opened);
                await RenderKeys();
            });
        });
    }

    private string SeriesLine(Watched w, BrowserVideo? v)
    {
        if (v is { Playing: true } && w.Episode == null) return "Playing"; // else which episode, also while it plays
        if (_opening.TryGetValue(SeriesId(w), out var o) && DateTime.UtcNow < o.Until) return o.Say;
        if (w.Marked || v != null && WatchHistory.IsMarked(w)) return "Watched";
        if (w.Episode is { } e) return w.Season is { } s ? $"S{s} E{e}" : $"E{e}";
        return w.Duration > 60 ? $"{Math.Max(1, (int)((w.Duration - w.Position) / 60))} min left" : w.Series.Length > 0 ? w.Title : "";
    }

    private static double? DonePart(Watched w, BrowserVideo? v)
    {
        double length = v is { Duration: > 1 } ? v.Duration : w.Duration;
        return length > 1 ? Math.Clamp((v != null ? BrowserVideos.At(v).TotalSeconds : w.Position) / length, 0, 1) : null;
    }

    private string SeriesImage(SKey k)
    {
        if (SeriesOn(k) is not var (w, v)) return SeriesArt.Nothing(k.Look);
        if (DateTime.UtcNow < k.AskUntil) return SeriesArt.AskRemove(k.Look, w.Series.Length > 0 ? w.Series : w.Title);
        var service = WatchKeys.ServiceOf(w);
        bool plays = v is { Playing: true };
        return SeriesArt.Series(k.Look, w.Series.Length > 0 ? w.Series : w.Title, service?.Id, k.Look.IsBorder ? default : SeriesArt.ColorsOf(w.Series, w.Art, service?.Color),
            SeriesLine(w, v), DonePart(w, v), plays, Trackers.IsNew(w), k.Flag("corner") ? plays ? "pause" : "play" : null, k.Look.IsBorder ? BigArt.OnKey(w) : null,
            w.Series.Length > 0 ? EpisodeArt.Minutes(w.Series, w.Season, w.Episode, w.Title) : null);
    }

    // ---------- the block that controls what plays ----------

    private static int JumpSeconds(SKey k) => int.TryParse(k.Str("seconds", "10"), out var s) && s is > 0 and <= 600 ? s : 10;

    private async Task PressControl(SKey k)
    {
        var what = k.Str("button", "play");
        if (_videos.Watching() is not { } v)
        {
            // Nothing open: play goes on with what you watched last.
            if (what == "play" && WatchHistory.ListWithTrackers("", false).FirstOrDefault() is { } last) OpenSeries(last, k.Id);
            else await Alert(k);
            return;
        }
        _videos.Hold(v);
        switch (what)
        {
            case "play": _videos.Play(v, !v.Playing); break;
            case "next": _videos.Act(v, "next"); break;
            case "back" or "forward":
                int by = what == "back" ? -JumpSeconds(k) : JumpSeconds(k);
                if (!v.CanSeek) { _videos.Jump(v, by); break; }
                var to = (DateTime.UtcNow < k.JumpUntil ? k.JumpTo : BrowserVideos.At(v)) + TimeSpan.FromSeconds(by);
                var end = TimeSpan.FromSeconds(Math.Max(0, v.Duration - 1));
                (k.JumpTo, k.JumpUntil) = (to < TimeSpan.Zero ? TimeSpan.Zero : to > end ? end : to, DateTime.UtcNow.AddSeconds(1.5));
                _videos.Seek(v, k.JumpTo);
                break;
            case "fullscreen":
                var info = BrowserVideos.Info(v) with { Service = v.Service };
                await OnWindow(() => ToggleFullscreen(v.App, info));
                break;
            case "watched":
                if (WatchHistory.Of(v, DateTime.UtcNow) is not { Service: not "youtube" } w || !WatchHistory.Mark(w, !WatchHistory.IsMarked(w))) await Alert(k);
                break;
        }
        await RenderKeys();
    }

    /// <summary>A key with a film of its own (Movement.cs): that draws it.</summary>
    private bool ControlMoves(SKey k)
    {
        var what = k.Str("button", "play");
        var v = what is "play" or "watched" ? _videos.Watching() : null;
        bool on = what == "play" ? v is { Playing: true } : what == "watched" && v != null && WatchHistory.Of(v, DateTime.UtcNow) is { } w && WatchHistory.IsMarked(w);
        return Movement.Show(k.Id, on ? "on" : "off", "#35b27a", SendAsync, 1, on && what == "watched");
    }

    private string ControlImage(SKey k)
    {
        // Only when both want it, else one of them would miss its edge. Only a border can go on over two keys.
        static bool Joins(SKey x) => x.Action == ControlKey && x.Look.IsBorder && x.Str("block", "off") == "on";
        bool Beside(int by) => Joins(k) && _keys.Values.Any(x => Joins(x) && x.Device == k.Device && x.Row == k.Row && x.Column == k.Column + by);
        var what = k.Str("button", "play");
        var v = what is "play" or "watched" ? _videos.Watching() : null;
        return SeriesArt.Control(k.Look, what, JumpSeconds(k), v is { Playing: true }, what == "watched" && v != null && WatchHistory.Of(v, DateTime.UtcNow) is { } w && WatchHistory.IsMarked(w), Beside(-1), Beside(1));
    }

    // ---------- episodes that come out soon ----------

    private Trackers.Coming? ComingOn(SKey k) => Trackers.Upcoming().ElementAtOrDefault(Row(UpcomingKey).IndexOf(k));

    private async Task PressUpcoming(SKey k)
    {
        if (ComingOn(k) is not { } c) { await Alert(k); return; }
        Reminders.Toggle(c);
        await RenderKeys();
    }

    /// <summary>Where you watch it: the service you saw it on last, else the one of its page.</summary>
    private static StreamingService? ServiceOf(Trackers.Coming c) =>
        !SettingsStore.Current.SeriesService.ContainsKey(c.Series) && WatchHistory.ListWithTrackers("", false).FirstOrDefault(w => !w.FromTracker && w.Series.Equals(c.Series, StringComparison.OrdinalIgnoreCase)) is { Info: { } seen }
            ? seen : WhereToWatch.Of(c.Series);

    /// <summary>The pictures of your series and of what comes out soon, before you open their page.</summary>
    private void Prefetch()
    {
        foreach (var w in WatchHistory.ListWithTrackers("", false).DistinctBy(SeriesId).Take(14)) BigArt.OnKey(w);
        foreach (var c in Trackers.Upcoming().Take(14)) { BigArt.Scene(c.Series, under: true); ServiceOf(c); }
    }

    private string UpcomingImage(SKey k)
    {
        if (ComingOn(k) is { } c) return SeriesArt.Upcoming(k.Look, c.Series, k.Look.IsBorder ? default : SeriesArt.ColorsOf(c.Series, "", null), c.Airs, $"S{c.Season} E{c.Episode}", Reminders.Has(c.Key), ServiceOf(c)?.Id, BigArt.Scene(c.Series, under: k.Look.IsBorder && k.Str("coming", "band") != "grey"), k.Str("coming", "band") == "grey");
        // Once, on the first one: why there is nothing.
        return SeriesArt.Nothing(k.Look, Row(UpcomingKey).IndexOf(k) > 0 ? "" : Trackers.TraktOn ? "None soon" : "Connect Trakt");
    }

    // ---------- Trakt ----------

    private Task PressTrakt(SKey k)
    {
        _ = Task.Run(() =>
        {
            var app = SeriesBrowser();
            // Windows lists the one you used last first; a new page goes to that window too.
            if (SettingsStore.Testing || !BrowserTabs.Show(app, "trakt.tv", ["Trakt", "Trakt.tv", "Trakt Web"])) _watch.Open("https://trakt.tv", app);
        });
        return Task.CompletedTask;
    }

    // ---------- drawing ----------

    /// <summary>Every second, and at once when a video starts or stops.</summary>
    private async Task RenderKeys()
    {
        LookAtVideos();
        foreach (var k in _keys.Values.Where(k => !IsBlock(k.Action)).ToList())
        {
            if (k.Action == ControlKey && ControlMoves(k) || k.Action == TraktKey && Movement.Show(k.Id, "off", "#6236cc", SendAsync)) { k.Sent = ""; continue; }
            using var block = Block.Use(Block.Of(k.Id));
            var image = k.Action switch
            {
                SeriesKey => SeriesImage(k), ControlKey => ControlImage(k), UpcomingKey => UpcomingImage(k), TraktKey => SeriesArt.Trakt(k.Look), _ => NowOpenImage(k),
            };
            if (image == k.Sent) continue;
            k.Sent = image;
            await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = k.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
        }
        await RenderBlocks();
        await RenderSeek();
        RenderSpread();
    }
}
