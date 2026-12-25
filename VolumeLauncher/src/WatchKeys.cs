using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Continue Watching: a key with what you watched last (of one service, or of all), and a dial that goes through your
/// series. Click opens it where you left off, or goes to its tab when that is still open.
/// </summary>
internal sealed class WatchKeys(Func<JsonObject, Task> send, Func<Func<Task>, Task> withGate, BrowserVideos videos, Func<string, string?> exeOf)
{
    private const string KeyAction = "com.stan.gamevolume.watchkey", DialAction = "com.stan.gamevolume.watch";

    public static bool Handles(string? action) => action is KeyAction or DialAction;

    private sealed class Ctx
    {
        public required string Id { get; init; }
        public bool Dial;
        public JsonObject Settings = new();
        public string? Sent;
        /// <summary>The row of posters: the one at the left, and what is drawn now.</summary>
        public int First;
        public string? Drawn;
        /// <summary>The dial: the series it stands on (by its key, so a new one on top does not move it), and until when.</summary>
        public string? At;
        public DateTime AtUntil;
        public CancellationTokenSource? Hold;
        public bool Down;
    }

    private readonly Dictionary<string, Ctx> _all = new();

    // Keep in step with DEFAULTS in watch.html.
    private static string Str(Ctx c, string key) => c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s
        : key switch { "click" => "continue", "hold" => "service", "look" => "row", _ => "" };
    private static bool YouTube(Ctx c) => c.Settings["youtube"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static List<Watched> ListFor(Ctx c) => c.Settings["trackers"] is JsonValue v && v.TryGetValue<bool>(out var b) && !b
        ? WatchHistory.List(Str(c, "service"), YouTube(c)) : WatchHistory.ListWithTrackers(Str(c, "service"), YouTube(c));

    private static (Watched? Item, int Index, int Count) Current(Ctx c)
    {
        var list = ListFor(c);
        if (list.Count == 0) return (null, 0, 0);
        if (c.Dial && c.At != null && DateTime.UtcNow < c.AtUntil && list.FindIndex(w => w.Key == c.At) is >= 0 and var i) return (list[i], i, list.Count);
        return (list[0], 0, list.Count);
    }

    public async Task Handle(string ev, string id, string action, JsonObject? payload)
    {
        if (ev == "willAppear")
        {
            var added = _all[id] = new Ctx { Id = id, Dial = action == DialAction, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            await Render(added);
            return;
        }
        if (!_all.TryGetValue(id, out var c)) return;
        switch (ev)
        {
            case "willDisappear": c.Hold?.Cancel(); _all.Remove(id); break;
            case "didReceiveSettings":
                c.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                (c.At, c.Drawn) = (null, null);
                await Render(c);
                break;
            case "propertyInspectorDidAppear": _pi = id; await TellPi(); break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin" when payload is not null && (string?)payload["tracker"] is { } tracker:
                if ((string?)payload["login"] is { } login) Trackers.Login(tracker, login);
                else Trackers.Logout(tracker);
                break;
            case "dialRotate": await Turn(c, payload?["ticks"]?.GetValue<int>() ?? 0); break;
            case "dialDown" or "keyDown": Press(c); break;
            case "dialUp" or "keyUp":
                c.Hold?.Cancel();
                if (c.Down) { c.Down = false; await Do(c, Str(c, "click")); }
                break;
            case "stackCancel": c.Hold?.Cancel(); c.Down = false; break; // this press went to the next dial of a stack
            case "touchTap": await Do(c, Str(c, payload?["hold"]?.GetValue<bool>() == true ? "hold" : "click")); break;
        }
    }

    private string? _pi;

    public async Task TrackersChanged() { await TellPi(); await RenderAll(); }

    private async Task TellPi()
    {
        if (_pi != null) await send(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = _pi, ["payload"] = new JsonObject { ["trackers"] = Trackers.State() } });
    }

    private async Task Turn(Ctx c, int ticks)
    {
        var (_, index, count) = Current(c);
        if (count == 0) return;
        c.At = ListFor(c)[Math.Clamp(index + ticks, 0, count - 1)].Key;
        c.AtUntil = DateTime.UtcNow.AddSeconds(20); // then back to what you watched last
        await Render(c);
    }

    private void Press(Ctx c)
    {
        c.Down = true;
        c.Hold?.Cancel();
        var timer = c.Hold = new CancellationTokenSource();
        _ = Task.Delay(600, timer.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : withGate(async () =>
        {
            if (!c.Down || timer.IsCancellationRequested) return;
            c.Down = false;
            await Do(c, Str(c, "hold"));
        }));
    }

    private async Task Do(Ctx c, string what)
    {
        var (item, _, _) = Current(c);
        switch (what)
        {
            case "continue" when item != null:
                _ = Task.Run(() => Continue(item)); // finding the tab may take a second: keys keep answering
                break;
            case "imdb" when item != null:
                _ = Task.Run(async () =>
                {
                    string? id = null;
                    try { if (item.Series.Length > 0) id = (await EpisodeArt.Lookup(item.Series, item.Season, item.Episode, item.Title))?.Imdb; } catch (Exception e) { SettingsStore.Log("imdb: " + e.Message); }
                    Open(id is { Length: > 0 } ? $"https://www.imdb.com/title/{id}/episodes/?season={item.Season ?? 1}"
                        : "https://www.imdb.com/find/?s=tt&q=" + Uri.EscapeDataString(item.Series.Length > 0 ? item.Series : item.Title), item.App);
                });
                break;
            case "service" when item is { FromTracker: true }: Open(item.Url, null); break;
            case "service" or "continue":
                // Nothing watched there yet: the service itself.
                if (WatchHistory.Home(item?.Service ?? Str(c, "service")) is { } home) Open(home, item?.App);
                else await send(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });
                break;
            case "remove" when item is { FromTracker: false }:
                WatchHistory.Remove(item);
                c.At = null;
                break;
        }
    }

    private void Continue(Watched w)
    {
        try
        {
            if (videos.At(w.App, w.Url) is { } open && w.Info is { } service)
            {
                var info = new MediaInfo(open.Title, open.Artist, open.Playing, TimeSpan.Zero, TimeSpan.Zero, null, null, null, false, false, false)
                    { PageTitle = open.Page, Service = service };
                if (BrowserTabs.Find(w.App, info) is { } tab)
                {
                    WindowControl.Activate(tab.Window);
                    if (!tab.Selected) tab.Select();
                    if (!open.Playing) videos.Act(open, "playpause");
                    return;
                }
            }
        }
        catch (Exception e) { SettingsStore.Log("continue: " + e.Message); }
        Open(WatchHistory.ContinueUrl(w), w.App);
    }

    /// <summary>In the browser it was watched in, as you are logged in there; otherwise the default one.</summary>
    private void Open(string url, string? app)
    {
        try
        {
            if (app is { Length: > 0 } && exeOf(app) is { } exe && File.Exists(exe))
                Process.Start(new ProcessStartInfo(exe) { ArgumentList = { url }, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" });
            else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e) { SettingsStore.Log("open page: " + e.Message); }
    }

    // ---------- drawing ----------

    /// <summary>Now and then: how far you are, pictures that have loaded, and the dial back to the first.</summary>
    public async Task RenderAll() { foreach (var c in _all.Values.ToList()) await Render(c); }

    private static (string? Cover, string? Backdrop) Picture(Watched w)
    {
        if (!SettingsStore.Current.EpisodeArt) return default;
        var (cover, backdrop, _) = BrowserVideos.Picture(w.Art);
        if (cover != null || w.Info is not { VideoSite: false } && !w.FromTracker) return (cover, backdrop);
        // The page gave no picture: the episode's still from TVmaze, by the name of the series.
        return EpisodeArt.TryGet(w.Series, w.Season, w.Episode, w.Title) is { } art ? (art.Cover, art.Backdrop) : default;
    }

    /// <summary>The names as shown: the series on top, the episode below (a film: only its title).</summary>
    internal static (string Top, string Below) Names(Watched w)
    {
        if (w.Info is { VideoSite: true } || w.Series.Length == 0) return (w.Title, w.Series);
        var title = w.Title;
        var g = SettingsStore.Current;
        if (g.OriginalTitles && g.EpisodeArt && w is { Season: { } s, Episode: { } e } && EpisodeArt.OriginalName(w.Series, s, e) is { } original) title = original;
        return (w.Series, title);
    }

    internal static string KeyImage(Watched? w, string? service)
    {
        if (w == null) return Empty(service);
        var (top, below) = Names(w);
        var info = new MediaInfo(top, below, true, TimeSpan.FromSeconds(w.Position), TimeSpan.FromSeconds(w.Duration), null, null, null, false, false, false)
            { Service = w.Info, Season = w.Season, Episode = w.Episode };
        return KeyMedia.Render(info, MediaControl.KeyArtFor(Picture(w).Cover), Svg(Screen("#707070")), w.Info?.Color, Badge(w.Info), false);
    }

    private static string? Badge(StreamingService? s) => s == null ? null : ServiceLogos.TryGet(s.Id, SettingsStore.Current.EpisodeArt) ?? s.Badge;

    // A screen with a play button, in a 144x144 box.
    private static string Screen(string color) =>
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"144\" height=\"144\" viewBox=\"0 0 144 144\"><g fill=\"none\" stroke=\"{color}\" stroke-width=\"8\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><rect x=\"24\" y=\"34\" width=\"96\" height=\"64\" rx=\"10\"/><path d=\"M52 114h40\"/></g><path d=\"M62 51v30l26-15z\" fill=\"{color}\"/></svg>";

    private static string Svg(string svg) => "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));

    private static string Empty(string? service)
    {
        var s = StreamingServices.All.FirstOrDefault(x => x.Id == service);
        if (s == null) return Svg(Screen("#707070"));
        // One service and nothing watched yet: its name, as the key then opens the service.
        var name = System.Net.WebUtility.HtmlEncode(KeyMedia.Fit(s.Name, 20, true));
        return Svg(Screen(s.Color ?? "#FFFFFF").Replace("</svg>", $"<text x=\"72\" y=\"138\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"20\" font-weight=\"600\" fill=\"#FFFFFF\">{name}</text></svg>"));
    }

    private async Task Render(Ctx c)
    {
        var (w, index, count) = Current(c);
        if (!c.Dial)
        {
            var image = KeyImage(w, Str(c, "service"));
            if (image == c.Sent) return;
            c.Sent = image;
            await send(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
            return;
        }
        if (Str(c, "look") == "row")
        {
            var list = ListFor(c);
            c.First = Math.Clamp(c.First, Math.Max(0, index - Shown + 1), index); // the frame walks; the row only moves at its ends
            c.First = Math.Clamp(c.First, 0, Math.Max(0, count - Shown));
            var shown = list.Skip(c.First).Take(Shown).ToList();
            var posters = shown.Select(x => EpisodeArt.Poster(x.Series, x.Art)).ToList();
            var now = string.Join("|", shown.Select((x, i) => x.Key + (posters[i] != null))) + $"|{index}|{c.First}|{count}|{w?.Position:0}|{string.Join("/", w == null ? default : Names(w))}";
            if (now == c.Drawn) return;
            c.Drawn = now;
            await send(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject
            {
                ["backdrop"] = new JsonObject { ["value"] = Row(shown, posters, index - c.First, c.First > 0, c.First + Shown < count) },
                ["title"] = new JsonObject { ["value"] = "" }, ["below"] = new JsonObject { ["value"] = "" }, ["place"] = new JsonObject { ["value"] = "" },
                ["left"] = new JsonObject { ["value"] = "" }, ["badge"] = new JsonObject { ["opacity"] = 0 }, ["progress"] = new JsonObject { ["opacity"] = 0 },
            } });
            return;
        }
        var feedback = DialFeedback(w, index, count);
        var json = feedback.ToJsonString();
        if (json == c.Sent) return;
        c.Sent = json;
        await send(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = feedback });
    }

    private const int Shown = 5;

    /// <summary>Posters next to each other with a frame around the chosen one, and its name and episode below.</summary>
    private static string Row(List<Watched> shown, List<Bitmap?> posters, int at, bool before, bool after)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb); // twice the size: sharp on the screen
        using (var g = ArtworkService.HighQuality(b))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Black);
            using var fit = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
            using var middle = new StringFormat(fit) { Alignment = StringAlignment.Center, FormatFlags = 0, Trimming = StringTrimming.EllipsisWord };
            using var small = new Font("Segoe UI Semibold", 15, GraphicsUnit.Pixel);
            for (int i = 0; i < shown.Count; i++)
            {
                var r = new RectangleF(14 + i * 76, 8, 68, 104);
                using var shape = Box(r, 8);
                if (posters[i] is { } p)
                    lock (p)
                    {
                        float scale = Math.Max(r.Width / p.Width, r.Height / p.Height), pw = r.Width / scale, ph = r.Height / scale;
                        using var fill = new TextureBrush(p, WrapMode.TileFlipXY);
                        fill.TranslateTransform(r.X - (p.Width - pw) / 2 * scale, r.Y - (p.Height - ph) / 2 * scale);
                        fill.ScaleTransform(scale, scale);
                        g.FillPath(fill, shape);
                    }
                else
                {
                    using var dark = new SolidBrush(Color.FromArgb(48, 48, 48));
                    g.FillPath(dark, shape);
                    g.DrawString(shown[i].Series.Length > 0 ? shown[i].Series : shown[i].Title, small, Brushes.Gainsboro, RectangleF.Inflate(r, -4, -4), middle);
                }
                if (i != at)
                {
                    using var dim = new SolidBrush(Color.FromArgb(140, 0, 0, 0));
                    g.FillPath(dim, shape);
                }
                else
                {
                    using var frame = Box(RectangleF.Inflate(r, 4, 4), 11);
                    using var pen = new Pen(Color.White, 4);
                    g.DrawPath(pen, frame);
                }
                if (shown[i] is { Duration: > 1 } w)
                {
                    float done = (float)Math.Clamp(w.Position / w.Duration, 0, 1);
                    using var back = new SolidBrush(Color.FromArgb(200, 40, 40, 40));
                    using var bar = new SolidBrush(ColorTranslator.FromHtml(w.Info?.Color ?? "#FFFFFF"));
                    g.FillRectangle(back, r.X + 6, r.Bottom - 12, r.Width - 12, 6);
                    g.FillRectangle(bar, r.X + 6, r.Bottom - 12, (r.Width - 12) * done, 6);
                }
            }
            // More to the left or right.
            if (before) g.FillPolygon(Brushes.White, new[] { new PointF(1, 60), new PointF(7, 53), new PointF(7, 67) });
            if (after) g.FillPolygon(Brushes.White, new[] { new PointF(399, 60), new PointF(393, 53), new PointF(393, 67) });
            using var big = new Font("Segoe UI Semibold", 30, GraphicsUnit.Pixel);
            using var line = new Font("Segoe UI", 25, GraphicsUnit.Pixel);
            using var grey = new SolidBrush(Color.FromArgb(185, 185, 185));
            if (shown.Count == 0) { g.DrawString("Nothing watched yet", big, Brushes.White, new RectangleF(0, 0, 400, 200), new StringFormat(fit) { Alignment = StringAlignment.Center }); return ArtworkService.DataUrl(b); }
            var item = shown[at];
            var (top, below) = Names(item);
            g.DrawString(top, big, Brushes.White, new RectangleF(12, 122, 378, 38), fit);
            var left = item.Duration > 1 ? KeyMedia.TimeLeft(new MediaInfo("", "", true, TimeSpan.FromSeconds(item.Position), TimeSpan.FromSeconds(item.Duration), null, null, null, false, false, false)) ?? "" : "";
            float space = left.Length > 0 ? g.MeasureString(left, line, 400, fit).Width : 0;
            if (space > 0) g.DrawString(left, line, Brushes.White, new RectangleF(388 - space, 160, space + 4, 34), fit);
            if (item is { Series.Length: > 0, Episode: { } e } && SettingsStore.Current.EpisodeNumber) below = (item.Season is { } s ? $"S{s}\u00B7E{e}" : $"E{e}") + "  " + below;
            g.DrawString(below, line, grey, new RectangleF(12, 160, 364 - space, 34), fit);
        }
        return ArtworkService.DataUrl(b);
    }

    private static GraphicsPath Box(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    internal static JsonObject DialFeedback(Watched? w, int index, int count)
    {
        var (top, below) = w == null ? ("Nothing watched yet", "") : Names(w);
        if (w is { Series.Length: > 0, Episode: { } e } && SettingsStore.Current.EpisodeNumber) below = (w.Season is { } s ? $"S{s}\u00B7E{e}" : $"E{e}") + "  " + below;
        bool timeline = w is { Duration: > 1 };
        var left = !timeline ? "" : KeyMedia.TimeLeft(new MediaInfo("", "", true, TimeSpan.FromSeconds(w!.Position), TimeSpan.FromSeconds(w.Duration), null, null, null, false, false, false)) ?? "";
        return new JsonObject
        {
            ["backdrop"] = new JsonObject { ["value"] = w == null ? "images/black.svg" : Picture(w).Backdrop ?? "images/black.svg" },
            ["title"] = new JsonObject { ["value"] = top },
            ["below"] = new JsonObject { ["value"] = below },
            ["badge"] = new JsonObject { ["value"] = Badge(w?.Info) ?? "", ["opacity"] = w == null ? 0 : 1 },
            ["place"] = new JsonObject { ["value"] = count > 1 ? $"{index + 1} / {count}" : "" },
            ["left"] = new JsonObject { ["value"] = left },
            ["progress"] = new JsonObject
            {
                ["value"] = timeline ? (int)Math.Clamp(w!.Position / w.Duration * 100, 0, 100) : 0,
                ["bar_fill_c"] = w?.Info?.Color ?? "#FFFFFF", ["opacity"] = timeline ? 1 : 0,
            },
        };
    }
}
