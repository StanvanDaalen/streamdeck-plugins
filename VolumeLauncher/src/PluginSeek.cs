using System.Drawing;
using System.Globalization;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// The Seek dial: the timeline of what you watch, with when it ends. Turn to go back or on, click to pause, twice for the
/// next chapter, hold for the next episode or video. While nothing plays you turn through the episodes that come out soon. Everything here runs inside the gate.
/// </summary>
internal sealed partial class Plugin
{
    private const string SeekAction = "com.stan.gamevolume.seek";

    private sealed class SeekDial
    {
        public required string Id;
        public JsonObject Settings = new();
        public bool Down, Turned, Bold;
        public CancellationTokenSource? Hold, Click;
        /// <summary>Turning counts on from where the turn before went to; sent now and then, not for every step.</summary>
        public double JumpTo;
        public int Jump;
        public DateTime JumpUntil;
        public BrowserVideo? JumpIn;
        public bool Sending;
        /// <summary>The episode that comes out you turned to, until when.</summary>
        public string? At;
        public DateTime AtUntil;
        public string Say = "";
        public DateTime SayUntil;
        /// <summary>What the last press did, for a moment (Bold look).</summary>
        public SeekAct? Act;
        public DateTime ActUntil;
        public SeekPress Press = new();
        public readonly Dictionary<string, string> Sent = new();
        public string Str(string key, string fallback) => Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;
        public int Seconds(string key, int fallback) => int.TryParse(Str(key, ""), out var s) && s is > 0 and <= 600 ? s : fallback;
    }

    private readonly Dictionary<string, SeekDial> _seeks = new();
    private string? _seekPi;
    private int _seekLooks;

    // Keep in step with DEFAULTS in seek.html.
    private static string SeekGesture(SeekDial d, string gesture) => d.Str(gesture, gesture switch { "click" or "tap" => "playpause", "double" => "chapter", "hold" => "next", _ => "restart" });

    private async Task OnSeek(string ev, string id, JsonObject m)
    {
        var payload = m["payload"] as JsonObject;
        if (ev == "willAppear")
        {
            var added = _seeks[id] = new SeekDial { Id = id, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            await AdoptSeek(added);
            RenderKeysSoon();
            return;
        }
        if (!_seeks.TryGetValue(id, out var d)) return;
        switch (ev)
        {
            case "willDisappear": d.Hold?.Cancel(); d.Click?.Cancel(); _seeks.Remove(id); break;
            case "didReceiveSettings":
                d.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                await AdoptSeek(d);
                await RenderKeys();
                await TellSeekPi();
                break;
            case "propertyInspectorDidAppear": _seekPi = id; await TellSeekPi(); break;
            case "propertyInspectorDidDisappear": if (_seekPi == id) _seekPi = null; break;
            case "dialRotate":
                bool pressed = payload?["pressed"]?.GetValue<bool>() == true;
                if (pressed) { d.Turned = true; d.Hold?.Cancel(); }
                d.ActUntil = default;
                await TurnSeek(d, payload?["ticks"]?.GetValue<int>() ?? 0, pressed);
                break;
            case "dialDown":
                (d.Down, d.Turned, d.Press) = (true, false, new());
                d.Hold?.Cancel();
                var timer = d.Hold = new CancellationTokenSource();
                _ = Task.Delay(600, timer.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : WithGate(async () =>
                {
                    if (!d.Down || timer.IsCancellationRequested) return;
                    d.Down = false;
                    await RunSeek(d, "hold");
                }));
                await RenderSeek();
                break;
            case "dialUp":
                d.Hold?.Cancel();
                if (!d.Down) break;
                d.Down = false;
                if (!d.Turned) await ClickSeek(d);
                await RenderSeek();
                break;
            case "touchTap": await RunSeek(d, payload?["hold"]?.GetValue<bool>() == true ? "touchHold" : "tap"); break;
        }
    }

    private async Task ClickSeek(SeekDial d)
    {
        if (SeekGesture(d, "double") == "none") { await RunSeek(d, "click"); return; }
        if (d.Click != null)
        {
            d.Click.Cancel();
            d.Click = null;
            await RunSeek(d, "double");
            return;
        }
        var wait = d.Click = new CancellationTokenSource();
        _ = Task.Delay(300, wait.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : WithGate(async () =>
        {
            if (d.Click != wait) return;
            d.Click = null;
            await RunSeek(d, "click");
        }));
    }

    /// <summary>Its own id, and the look picked on another dial with "Same look on".</summary>
    private async Task AdoptSeek(SeekDial d)
    {
        bool changed = DialSize.EnsureId(d.Settings);
        if (DialSize.TakeLook(d.Settings) is { } look)
        {
            changed = true;
            if (DialSize.Text(look, "ring") is { } ring) d.Settings[PanelArt.RingKey] = ring;
        }
        if (changed) await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = d.Id, ["payload"] = d.Settings.DeepClone() });
    }

    private async Task TellSeekPi()
    {
        if (_seekPi != null && _seeks.TryGetValue(_seekPi, out var d))
            await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = _seekPi, ["payload"] = new JsonObject { ["dialSize"] = DialSize.Effective(d.Settings), ["trakt"] = Trackers.TraktOn } });
    }

    // ---------- what it is about ----------

    /// <summary>What plays, or was paused not long ago.</summary>
    private (Watched Item, BrowserVideo Video)? Seekable() =>
        Subject() is ({ } w, { } v) && (v.Playing || v.Stopped > 0 && StoppedFor(v) < StaysPaused) ? (w, v) : null;

    private static (Trackers.Coming? Item, int Index, int Count) ComingFor(SeekDial d)
    {
        var all = Trackers.Upcoming();
        int i = d.At != null && DateTime.UtcNow < d.AtUntil ? Math.Max(0, all.FindIndex(c => c.Key == d.At)) : 0;
        return (all.ElementAtOrDefault(i), i, all.Count);
    }

    private async Task TurnSeek(SeekDial d, int ticks, bool pressed)
    {
        if (ticks == 0) return;
        LookAtVideos();
        if (Seekable() is not var (w, v))
        {
            var (_, index, count) = ComingFor(d);
            if (count == 0) return;
            d.At = Trackers.Upcoming()[Math.Clamp(index + ticks, 0, count - 1)].Key;
            d.AtUntil = DateTime.UtcNow.AddSeconds(20); // then back to the first
            await RenderSeek();
            return;
        }
        int by = ticks * (pressed ? d.Seconds("pressStep", 60) : d.Seconds("step", 10));
        if (TimeOf(w, v) is { } time)
        {
            double from = d.JumpIn == v && DateTime.UtcNow < d.JumpUntil ? d.JumpTo : time.At;
            double to = Math.Clamp(from + by, 0, Math.Max(0, time.Length - 1));
            by = (int)Math.Round(to - from);
            d.JumpTo = to;
        }
        if (d.JumpIn != v) d.Jump = 0;
        (d.JumpIn, d.JumpUntil) = (v, DateTime.UtcNow.AddSeconds(1.5));
        d.Jump += by;
        _videos.Hold(v);
        if (!d.Sending) SendSeek(d);
        await RenderSeek();
    }

    private void SendSeek(SeekDial d)
    {
        d.Sending = d.Jump != 0;
        if (d.Jump == 0 || d.JumpIn is not { } v) return;
        if (v.CanSeek && v.Duration > 1) _videos.Seek(v, TimeSpan.FromSeconds(d.JumpTo));
        else _videos.Jump(v, d.Jump); // Netflix and Disney+
        d.Jump = 0;
        _ = Task.Delay(180).ContinueWith(_ => WithGate(() => { SendSeek(d); return Task.CompletedTask; }));
    }

    private async Task RunSeek(SeekDial d, string gesture)
    {
        var what = SeekGesture(d, gesture);
        if (what == "none") return;
        LookAtVideos();
        var now = Seekable();
        if (now == null && gesture is "click" or "hold" or "touchHold" && ComingFor(d).Item is { } c)
        {
            // Nothing plays: these are for the episode that comes out.
            if (d.At != null) d.AtUntil = DateTime.UtcNow.AddSeconds(20);
            if (gesture != "click") _ = Task.Run(() => _watch.Open(c.Url, SeriesBrowser()));
            else
            {
                Reminders.Toggle(c);
                (d.Say, d.SayUntil) = (Reminders.Has(c.Key) ? "Reminder on" : "Reminder off", DateTime.UtcNow.AddSeconds(2));
                await RenderKeys();
            }
            return;
        }
        if (what == "chapter") { await NextChapter(d, now); return; }
        if (now == null && what is "next" or "restart") { await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = d.Id }); return; }
        if (now is var (w, v))
        {
            SeekAct? act = what switch
            {
                "playpause" => v.Playing ? new(SeekColor(d, w), Glyph.Paused, "Paused") : new(SeekColor(d, w), Glyph.Playing, "Playing"),
                "next" => new(SeekColor(d, w), Glyph.Next, VideoSite(w) ? "Next video" : "Skip / next", Slide: true),
                "restart" => new(SeekColor(d, w), Glyph.Start, "From the start"),
                _ => null,
            };
            if (act != null) Tell(d, act);
        }
        if (what == "next") (d.Say, d.SayUntil) = ("Skip / next", DateTime.UtcNow.AddSeconds(1.5));
        if (what == "restart") d.JumpUntil = default;
        await RunOnSubject(what, d.Id);
        await RenderSeek();
    }

    private static Color SeekColor(SeekDial d, Watched w) => d.Str(PanelArt.RingKey, "app") is { Length: 7 } own ? BoldArt.Hex(own) : Seen(WatchKeys.ServiceOf(w)?.Color, BoldArt.Hex(SeriesArt.Gold));

    /// <summary>A second and a half, and then back to the time.</summary>
    private void Tell(SeekDial d, SeekAct act)
    {
        (d.Act, d.ActUntil) = (act, DateTime.UtcNow.AddSeconds(1.5));
        _ = Task.Delay(1520).ContinueWith(_ => WithGate(RenderSeek));
    }

    /// <summary>On to the next chapter of a YouTube video, with its name for a moment.</summary>
    private async Task NextChapter(SeekDial d, (Watched Item, BrowserVideo Video)? now)
    {
        if (now is not var (w, v) || TimeOf(w, v) is not { } time) { await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = d.Id }); return; }
        var facts = VideoFacts.Get(w);
        // A second time soon after: on from the chapter it is on its way to.
        bool jumping = d.JumpIn == v && DateTime.UtcNow < d.JumpUntil;
        if (v.CanSeek && facts?.After(jumping ? d.JumpTo : time.At) is { } next)
        {
            (d.JumpTo, d.Jump, d.JumpIn, d.JumpUntil) = (next.At, 0, v, DateTime.UtcNow.AddSeconds(1.5));
            _videos.Hold(v);
            _videos.Seek(v, TimeSpan.FromSeconds(next.At));
            (d.Say, d.SayUntil) = (next.Title, DateTime.UtcNow.AddSeconds(2.5));
            Tell(d, new(SeekColor(d, w), Glyph.Bookmark, next.Title, facts.Playing(next.At) is var (number, _) ? $"Chapter {number} / {facts.Chapters!.Length}" : "", Slide: true));
        }
        else
        {
            (d.Say, d.SayUntil) = (facts == null && VideoSite(w) ? "Chapters not loaded" : facts?.Chapters is { Length: > 0 } ? "Last chapter" : "No chapters", DateTime.UtcNow.AddSeconds(1.5));
            Tell(d, new(SeekColor(d, w), Glyph.Bookmark, d.Say, Stuck: true));
        }
        await RenderKeys();
    }

    // ---------- drawing ----------

    private async Task RenderSeek()
    {
        if (_seeks.Count == 0) return;
        DialSize.Refresh();
        bool looks = _seekLooks != DialSize.Version;
        _seekLooks = DialSize.Version;
        var now = Seekable();
        if (now is var (watched, _) && _seeks.Values.Any(d => SeekGesture(d, "double") == "chapter")) VideoFacts.Get(watched); // its chapters, ready for a double-click
        foreach (var d in _seeks.Values.ToList())
        {
            if (looks) await AdoptSeek(d);
            if (BoldDial.On(d.Id, d.Settings)) { d.Sent.Clear(); d.Bold = true; BoldDial.Show(d.Id, d.Settings, SendAsync, BoldSeek(d)); continue; }
            if (d.Bold) { d.Bold = false; await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = d.Id, ["payload"] = new JsonObject { ["layout"] = "layouts/seek.json" } }); }
            bool panel = DialSize.IsPanel(d.Settings);
            string icon = "clock", color, top, below, left = "", right = "";
            double? done = null;
            if (now is var (w, v))
            {
                color = WatchKeys.ServiceOf(w)?.Color is { } own && own != "#FFFFFF" ? own : SeriesArt.Gold;
                var (name, title) = WatchKeys.Names(w);
                var code = EpisodeCode(w);
                below = code.Length > 0 ? code : title.Length > 0 && !VideoSite(w) ? title : name;
                top = name;
                if (TimeOf(w, v) is { } time)
                {
                    double at = d.JumpIn == v && DateTime.UtcNow < d.JumpUntil ? d.JumpTo : time.At, rest = Math.Max(0, time.Length - at);
                    top = "Ends at " + BlockArt.TimeOfDay(DateTime.Now.AddSeconds(rest / time.Rate));
                    (left, right, done) = (BlockArt.Clock(TimeSpan.FromSeconds(at)), "\u2212" + BlockArt.Clock(TimeSpan.FromSeconds(rest)), at / time.Length);
                }
            }
            else if (ComingFor(d) is ({ } c, var index, var count))
            {
                (icon, color, top, below) = (Reminders.Has(c.Key) ? "bell" : "calendar", SeriesArt.Gold, c.Series, $"S{c.Season} E{c.Episode}");
                var airs = c.Airs.ToLocalTime();
                int days = (airs.Date - DateTime.Today).Days;
                left = (days <= 0 ? "Today" : days == 1 ? "Tomorrow" : airs.ToString("ddd d MMM", CultureInfo.InvariantCulture)) + " " + BlockArt.TimeOfDay(airs);
                (right, done) = ($"{index + 1}/{count}", (index + 1.0) / count);
            }
            else (icon, color, top, below) = ("calendar", "#6B7280", "Nothing playing", Trackers.TraktOn ? "No episodes soon" : "Connect Trakt");
            if (DateTime.UtcNow < d.SayUntil) below = d.Say;
            JsonObject Small(string text) => new() { ["value"] = text, ["font"] = new JsonObject { ["size"] = now == null || text.Length > 6 ? 14 : 16, ["weight"] = 400 } };
            var items = new Dictionary<string, JsonObject>
            {
                ["base"] = new() { ["opacity"] = panel ? 0 : 1 },
                ["tile"] = new() { ["value"] = BlockArt.Tile(icon, color) },
                ["top"] = new() { ["value"] = top }, ["below"] = new() { ["value"] = below },
                ["left"] = Small(left), ["right"] = Small(right),
                ["bar"] = new() { ["value"] = (int)Math.Round(100 * (done ?? 0)), ["bar_fill_c"] = color, ["opacity"] = done == null ? 0 : 1 },
                ["ring"] = new() { ["value"] = PanelArt.Ring(PanelArt.RingColor(d.Str(PanelArt.RingKey, "app"), color), panel) },
            };
            var news = new JsonObject();
            foreach (var (key, value) in items)
            {
                var json = value.ToJsonString();
                if (d.Sent.GetValueOrDefault(key) == json) continue;
                d.Sent[key] = json;
                news[key] = value;
            }
            if (news.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = d.Id, ["payload"] = news });
        }
    }
}
