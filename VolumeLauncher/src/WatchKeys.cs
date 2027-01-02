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
internal sealed partial class WatchKeys(Func<JsonObject, Task> send, Func<Func<Task>, Task> withGate, BrowserVideos videos, Func<string, string?> exeOf)
{
    public const string DialAction = "com.stan.gamevolume.watch";
    private const string KeyAction = "com.stan.gamevolume.watchkey";

    public static bool Handles(string? action) => action is KeyAction or DialAction;

    private sealed class Ctx
    {
        public required string Id { get; init; }
        public bool Dial;
        public JsonObject Settings = new();
        public string? Sent;
        /// <summary>It had the Bold look: its own needs its layout again.</summary>
        public bool Bold;
        /// <summary>The row of posters: the one at the left, and what is drawn now.</summary>
        public int First;
        public string? Drawn;
        public readonly RowMotion Motion = new();
        /// <summary>The dial: the series it stands on (by its key, so a new one on top does not move it), and until when.</summary>
        public string? At;
        public DateTime AtUntil;
        public CancellationTokenSource? Hold;
        public bool Down;
        /// <summary>The Plugin shows what plays on this dial now, as on an App Volume dial (PluginWatch.cs).</summary>
        public bool Now;
        /// <summary>Something plays that this dial could show.</summary>
        public bool Plays;
        /// <summary>Your series instead of what plays, until then.</summary>
        public DateTime BrowseUntil;
        /// <summary>You opened another series: what played then. Something else that plays ends the list at once.</summary>
        public string? Waiting;
        public DateTime? PausedAt;
        /// <summary>What plays (title and series).</summary>
        public string? Playing;
        /// <summary>The same as the extension knows it, and whether it stood still since you opened a series.</summary>
        public BrowserVideo? Video;
        public bool Stopped;
        /// <summary>An App Volume dial that shows your series for a while (PluginApps.cs): what holding it does, and until when.</summary>
        public Func<Task>? Back;
        public DateTime LentUntil;
    }

    private readonly Dictionary<string, Ctx> _all = new();

    // Keep in step with DEFAULTS in watch.html.
    private static string Str(Ctx c, string key) => c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s
        : key switch { "click" => "continue", "hold" => "service", "look" => "row", PanelArt.RingKey => "app", "now" => "on", _ => "" };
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
            if (added.Dial && Adopt(added)) await Save(added);
            if (!added.Dial) await Render(added); // a dial first hears whether something plays: Appeared
            return;
        }
        if (!_all.TryGetValue(id, out var c)) return;
        if (c.Back != null) c.LentUntil = DateTime.UtcNow + LentFor;
        switch (ev)
        {
            case "willDisappear": c.Hold?.Cancel(); _all.Remove(id); break;
            case "didReceiveSettings":
                c.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                (c.At, c.Drawn, c.Sent) = (null, null, null);
                if (c.Dial && Adopt(c)) await Save(c);
                await Render(c);
                if (_pi == id) await TellPi();
                break;
            case "propertyInspectorDidAppear" or "propertyInspectorDidDisappear": await Panel(id, ev == "propertyInspectorDidAppear"); break;
            case "sendToPlugin" when payload is not null: await FromPi(payload); break;
            case "dialRotate":
                if (payload?["pressed"]?.GetValue<bool>() == true) { c.Hold?.Cancel(); c.Down = false; } // no click after it
                await Turn(c, payload?["ticks"]?.GetValue<int>() ?? 0);
                break;
            case "dialDown" or "keyDown": Press(c); break;
            case "dialUp" or "keyUp":
                c.Hold?.Cancel();
                if (c.Down) { c.Down = false; await Do(c, Str(c, "click")); }
                break;
            case "stackCancel": c.Hold?.Cancel(); c.Down = false; break; // this press went to the next dial of a stack
            case "touchTap" when c.Back is { } back && (payload?["hold"]?.GetValue<bool>() ?? false): await back(); break;
            case "touchTap" when c.Plays && (payload?["hold"]?.GetValue<bool>() ?? false): (c.BrowseUntil, c.Waiting) = (default, null); await Follow(); break;
            case "touchTap": await Do(c, payload?["hold"]?.GetValue<bool>() == true ? Str(c, "hold") : c.Back == null && Str(c, "tap") == "spread" ? "spread" : Str(c, "click")); break;
        }
    }

    /// <summary>Your trackers and the VPN countries, set in the settings of any key or dial with series.</summary>
    internal async Task FromPi(JsonObject payload)
    {
        if ((string?)payload["tracker"] is { } tracker)
        {
            if ((string?)payload["login"] is { } login) Trackers.Login(tracker, login);
            else Trackers.Logout(tracker);
        }
        else if ((string?)payload["vpn"] is { } service)
        {
            if ((string?)payload["country"] is { Length: 2 } country) SettingsStore.Current.ServiceVpn[service] = country;
            else SettingsStore.Current.ServiceVpn.Remove(service);
            SettingsStore.MarkDirty();
            await TellPi();
        }
    }

    /// <summary>The settings page of this key or dial opened or closed.</summary>
    internal async Task Panel(string id, bool open)
    {
        if (!open) { if (_pi == id) _pi = null; return; }
        _pi = id;
        await TellPi();
        _ = Task.Run(AskCountries);
    }

    /// <summary>Its own id, and the look picked on another dial with "Same look on". True when the settings changed.</summary>
    private static bool Adopt(Ctx c)
    {
        bool changed = DialSize.EnsureId(c.Settings);
        if (DialSize.TakeLook(c.Settings) is not { } look) return changed;
        if (DialSize.Text(look, "ring") is { } ring) c.Settings[PanelArt.RingKey] = ring;
        if (DialSize.Text(look, "style") is { } style) c.Settings["nowStyle"] = style == "picture" ? "background" : "player";
        foreach (var k in new[] { "accentPlay", "accentTimeline", "accentLogo" })
            if (DialSize.Flag(look, k) is { } b) c.Settings[k] = b;
        return true;
    }

    private Task Save(Ctx c) => send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });

    private string? _pi;
    /// <summary>The countries VPN Control offers; null when it does not run.</summary>
    private JsonArray? _countries;

    private async Task AskCountries()
    {
        try
        {
            var found = (await StanVpnLink.VpnLink.Ask(new JsonObject { ["countries"] = true }, 5))?["countries"]?.DeepClone() as JsonArray;
            await withGate(async () => { _countries = found; await TellPi(); });
        }
        catch (Exception e) { SettingsStore.Log("vpn countries: " + e.Message); }
    }

    public async Task TrackersChanged() { await TellPi(); await RenderAll(); }

    private async Task TellPi()
    {
        if (_pi != null) await send(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = _pi, ["payload"] = new JsonObject { ["trackers"] = Trackers.State(), ["mySeries"] = new JsonArray(WatchHistory.ListWithTrackers("", false).Select(w => (JsonNode)(w.Series.Length > 0 ? w.Series : w.Title)).ToArray()), ["dialSize"] = DialSize.Effective(_all.GetValueOrDefault(_pi)?.Settings), ["vpn"] = new JsonObject
        {
            ["countries"] = _countries?.DeepClone(),
            ["services"] = new JsonObject(SettingsStore.Current.ServiceVpn.Select(x => KeyValuePair.Create(x.Key, (JsonNode?)x.Value))),
        } } });
    }

    private async Task Turn(Ctx c, int ticks)
    {
        var (_, index, count) = Current(c);
        if (count == 0) return;
        c.At = ListFor(c)[Math.Clamp(index + ticks, 0, count - 1)].Key;
        c.AtUntil = DateTime.UtcNow.AddSeconds(20); // then back to what you watched last
        if (c.BrowseUntil > DateTime.UtcNow) (c.BrowseUntil, c.Waiting) = (c.AtUntil, null);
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
            if (c.Back is { } back) { await back(); return; }
            // Your series while something plays: holding goes back to that.
            if (c.Plays) { (c.BrowseUntil, c.Waiting) = (default, null); await Follow(); return; }
            await Do(c, Str(c, "hold"));
        }));
    }

    private async Task Do(Ctx c, string what)
    {
        var (item, _, _) = Current(c);
        if (what == "spread") { Spread(c.Id); return; }
        if (c.Dial && item != null && what is ("continue" or "service"))
        {
            // Stays on the series you chose until it plays.
            c.At = item.Key;
            c.AtUntil = c.BrowseUntil = DateTime.UtcNow.AddMinutes(2);
            (c.Waiting, c.Stopped) = (c.Playing ?? "", !c.Plays);
            if (c.Back != null) c.LentUntil = c.AtUntil;
        }
        if (what == "remove") c.At = null;
        await Do(item, what, Str(c, "service"), c.Id);
    }

    /// <summary>Opens all dials (PluginSpread.cs); set by the Plugin.</summary>
    public Action<string> Spread { get; set; } = _ => { };

    /// <summary>One of the gestures for this series; <paramref name="id"/> is the key or dial that shows it when it fails.</summary>
    internal async Task Do(Watched? item, string what, string service, string id)
    {
        switch (what)
        {
            case "continue" when item != null:
                _ = Task.Run(() => Continue(item, id)); // finding the tab may take a second: keys keep answering
                break;
            case "imdb" when item != null:
                _ = Task.Run(async () =>
                {
                    string? imdb = null;
                    try { if (item.Series.Length > 0) imdb = (await EpisodeArt.Lookup(item.Series, item.Season, item.Episode, item.Title))?.Imdb; } catch (Exception e) { SettingsStore.Log("imdb: " + e.Message); }
                    Open(imdb is { Length: > 0 } ? $"https://www.imdb.com/title/{imdb}/episodes/?season={item.Season ?? 1}"
                        : "https://www.imdb.com/find/?s=tt&q=" + Uri.EscapeDataString(item.Series.Length > 0 ? item.Series : item.Title), item.App);
                });
                break;
            case "service" when item is { FromTracker: true }: _ = Task.Run(() => OpenTracked(item, true, id)); break;
            case "service" or "continue":
                // Nothing watched there yet: the service itself.
                if (WatchHistory.Start(item?.Service ?? service) is { } home) _ = Task.Run(() => OpenService(home, item?.Service ?? service, item?.App, id));
                else await send(new JsonObject { ["event"] = "showAlert", ["context"] = id });
                break;
            case "remove" when item is { FromTracker: false }:
                WatchHistory.Remove(item);
                break;
        }
    }

    /// <summary>The series that plays pauses when you open another one.</summary>
    private void PauseOthers(BrowserVideo? not)
    {
        foreach (var v in videos.Playing()) if (v.Key != not?.Key && v.Service is { VideoSite: false }) videos.Act(v, "playpause");
    }

    // ---------- what plays now, shown by the Plugin (PluginWatch.cs) ----------

    /// <summary>Looks again whether a dial shows your series or what plays; set by the Plugin.</summary>
    public Func<Task> Follow { get; set; } = () => Task.CompletedTask;

    public bool Any => _all.Values.Any(c => c.Dial && Str(c, "now") == "on");

    /// <summary>Per dial: what plays that it may show (null: nothing), and then whether it should.</summary>
    public IEnumerable<(string Id, JsonObject Settings, string? App)> Dials(Func<string, bool, (string App, MediaInfo Info)?> find)
    {
        foreach (var c in _all.Values.Where(c => c.Dial && c.Back == null).ToList())
        {
            var found = Str(c, "now") == "on" ? find(Str(c, "service"), YouTube(c)) : null;
            // Paused for long: you stopped watching.
            c.PausedAt = found is { Info.Playing: false } ? c.PausedAt ?? DateTime.UtcNow : null;
            if (c.PausedAt is { } since && DateTime.UtcNow - since > TimeSpan.FromMinutes(10)) found = null;
            c.Plays = found != null;
            c.Playing = found is { } f ? f.Info.Title + "|" + f.Info.Artist : null;
            c.Video = found?.Info.Video;
            // Something else plays, or the same again: what you opened may be what was paused.
            if (found is not { Info.Playing: true }) c.Stopped = true;
            else if (c.Waiting != null && (c.Stopped || c.Playing != c.Waiting)) (c.BrowseUntil, c.Waiting) = (default, null);
            yield return (c.Id, c.Settings, c.BrowseUntil > DateTime.UtcNow ? null : found?.App);
        }
    }

    /// <summary>A dial that came, once it is known what plays: your series, unless the Plugin took it over.</summary>
    public async Task Appeared(string id) { if (_all.TryGetValue(id, out var c) && c.Dial) await Render(c); }

    /// <summary>The Plugin takes the dial over.</summary>
    public void Hand(string id)
    {
        if (!_all.TryGetValue(id, out var c)) return;
        c.Hold?.Cancel();
        (c.Now, c.Down, c.At, c.Waiting) = (true, false, null, null);
    }

    /// <summary>And gives it back: your series again.</summary>
    public async Task Back(string id)
    {
        if (!_all.TryGetValue(id, out var c)) return;
        (c.Now, c.Drawn, c.Sent) = (false, null, null);
        c.Motion.Reset();
        if (!BoldDial.On(id, c.Settings)) await send(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = id, ["payload"] = new JsonObject { ["layout"] = "layouts/watch.json" } });
        await Render(c);
    }

    /// <summary>Your series while something plays: the dial goes back to that after a while without turning.</summary>
    public void Browse(string id)
    {
        if (_all.TryGetValue(id, out var c)) (c.BrowseUntil, c.Waiting) = (DateTime.UtcNow.AddSeconds(20), null);
    }

    // ---------- your series on an App Volume dial, from its app row (PluginApps.cs) ----------

    private static readonly TimeSpan LentFor = TimeSpan.FromSeconds(30);

    /// <summary>Shows your series on this dial and takes its turns and presses, until <see cref="Return"/>.</summary>
    public async Task Lend(string id, JsonObject settings, Func<Task> back)
    {
        var c = _all[id] = new Ctx { Id = id, Dial = true, Settings = settings, Back = back, LentUntil = DateTime.UtcNow + LentFor };
        await Back(id);
        await Render(c);
    }

    public void Return(string id)
    {
        if (!_all.Remove(id, out var c)) return;
        c.Hold?.Cancel();
        c.Down = false;
    }

    /// <summary>Used not long ago, or opening a series.</summary>
    public bool Lent(string id) => _all.TryGetValue(id, out var c) && DateTime.UtcNow < c.LentUntil;

    public static bool NeedsVpn(string service) => SettingsStore.Current.ServiceVpn.ContainsKey(service);

    /// <summary>An app of the row: its tab when it has one open, else its page; the VPN first when that is set for it.</summary>
    public async Task<bool> OpenTile(string service, string url, string app, Func<bool> toTab, string id)
    {
        try
        {
            if (!await VpnFirst(service, id)) return false;
            PauseOthers(null);
            if (!toTab()) Open(url, NeedsVpn(service) ? "chrome" : app);
            return true;
        }
        catch (Exception e) { SettingsStore.Log("open app: " + e.Message); return false; }
    }

    private int _connecting;

    /// <summary>The VPN on in the country set for this service. False when that failed: the service would not work, so it stays closed.</summary>
    private async Task<bool> VpnFirst(string service, string id)
    {
        if (SettingsStore.Current.ServiceVpn.GetValueOrDefault(service) is not { Length: 2 } country)
        {
            // VPN Control may turn off a VPN that was on for another service, if you chose that there. Opening does not wait
            // for it. A test never asks the real one.
            if (service.Length > 0 && (!SettingsStore.Testing || Environment.GetEnvironmentVariable("STAN_VPN_PIPE") is { Length: > 0 }))
                _ = StanVpnLink.VpnLink.Ask(new JsonObject { ["free"] = service }, 5);
            return true;
        }
        if (Interlocked.Exchange(ref _connecting, 1) == 1) return false; // a second press while it connects
        try
        {
            var answer = await StanVpnLink.VpnLink.Ask(new JsonObject { ["use"] = country }, 90);
            var error = answer == null ? "VPN Control does not answer" : (string?)answer["error"];
            if (error == null) return true;
            SettingsStore.Log($"vpn {country} for {service}: {error}");
            if (id.Length > 0) await send(new JsonObject { ["event"] = "showAlert", ["context"] = id });
            return false;
        }
        finally { _connecting = 0; }
    }

    private async Task<bool> OpenService(string url, string service, string? app, string id)
    {
        try
        {
            if (!await VpnFirst(service, id)) return false;
            PauseOthers(null);
            // The VPN is for Chrome only.
            Open(url, SettingsStore.Current.ServiceVpn.ContainsKey(service) ? "chrome" : app);
            return true;
        }
        catch (Exception e) { SettingsStore.Log("open service: " + e.Message); return false; }
    }

    /// <summary>A series from your tracker: its page at the streaming service (or that service itself), else the tracker's page.</summary>
    private async Task<bool> OpenTracked(Watched w, bool home, string id)
    {
        string site = "";
        try { site = await EpisodeArt.OfficialSite(w.Series); } catch (Exception e) { SettingsStore.Log("site: " + e.Message); }
        var own = WatchHistory.PageOf(site, SettingsStore.Current.ServiceVpn.GetValueOrDefault("paramount") == "US");
        // The service that has it in your country: its page of the series, else its first page.
        if (WhereToWatch.Of(w.Series) is { } there && there.Id != own?.Service && (WhereToWatch.Page(w.Series, there.Id) ?? WatchHistory.Home(there.Id)) is { } url) own = (there.Id, url);
        if (own is not { } page) { Open(w.Url, null); return true; }
        return await OpenService(home ? WatchHistory.Home(page.Service)! : page.Url, page.Service, null, id);
    }

    /// <summary>False when it did not open.</summary>
    internal async Task<bool> Continue(Watched w, string id)
    {
        if (w.FromTracker) return await OpenTracked(w, false, id);
        try
        {
            if (videos.At(w.App, w.Url) is { } open && w.Info is { } service)
            {
                // The one the dial can show already: back to it at once.
                await withGate(() =>
                {
                    if (_all.TryGetValue(id, out var c) && c.Video?.Key == open.Key) (c.BrowseUntil, c.Waiting) = (default, null);
                    return Follow();
                });
                var info = new MediaInfo(open.Title, open.Artist, open.Playing, TimeSpan.Zero, TimeSpan.Zero, null, null, null, false, false, false)
                    { PageTitle = open.Page, Service = service };
                if (!SettingsStore.Testing && BrowserTabs.Find(w.App, info) is { } tab)
                {
                    if (!open.Playing && !await VpnFirst(w.Service, id)) return false;
                    PauseOthers(open);
                    WindowControl.Activate(tab.Window);
                    if (!tab.Selected) tab.Select();
                    if (!open.Playing) videos.Act(open, "playpause");
                    return true;
                }
                if (open.Playing) return true; // its tab can't be found, but it plays: no second one
            }
        }
        catch (Exception e) { SettingsStore.Log("continue: " + e.Message); }
        return await OpenService(WatchHistory.ContinueUrl(w), w.Service, w.App, id);
    }

    /// <summary>In the browser it was watched in, as you are logged in there; otherwise the default one.</summary>
    internal void Open(string url, string? app)
    {
        if (SettingsStore.Testing) { SettingsStore.Log($"open {url} in {app}"); return; } // a test never opens your browser
        try
        {
            if (app is { Length: > 0 } && exeOf(app) is { } exe && File.Exists(exe))
                Process.Start(new ProcessStartInfo(exe) { ArgumentList = { url }, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" });
            else if (app == "chrome") Process.Start(new ProcessStartInfo("chrome.exe") { ArgumentList = { url }, UseShellExecute = true });
            else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e) { SettingsStore.Log("open page: " + e.Message); }
    }

    // ---------- drawing ----------

    /// <summary>Now and then: how far you are, pictures that have loaded, and the dial back to the first.</summary>
    public async Task RenderAll()
    {
        bool looks = _looks != DialSize.Version; // the size or look was set for all dials, here or in another plugin
        _looks = DialSize.Version;
        foreach (var c in _all.Values.ToList())
        {
            if (looks && c.Dial && c.Back == null && Adopt(c)) await Save(c);
            await Render(c);
        }
        if (looks) await TellPi();
    }

    private int _looks;

    /// <summary>The service it plays on; for a series from your tracker by its official site, once that is known.</summary>
    internal static StreamingService? ServiceOf(Watched? w)
    {
        if (w is not { FromTracker: true }) return w?.Info;
        return WhereToWatch.Of(w.Series);
    }

    private static readonly string PluginDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    private static readonly Rectangle FullScreen = new(0, 0, 200, 100);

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

    private static string ServiceColorOf(Ctx c) => SeriesArt.ServiceColor(Str(c, "service") is { Length: > 0 } s ? s : null);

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
        if (c.Now) return;
        var (w, index, count) = Current(c);
        if (!c.Dial)
        {
            // A film of its own: the logo of the service, that plays its intro at a press (Movement.cs).
            if (Movement.Show(c.Id, "", ServiceColorOf(c), send)) { c.Sent = null; return; }
            var image = KeyImage(w, Str(c, "service"));
            if (image == c.Sent) return;
            c.Sent = image;
            await send(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
            return;
        }
        if (BoldDial.On(c.Id, c.Settings)) { c.Sent = c.Drawn = null; c.Bold = true; BoldDial.Show(c.Id, c.Settings, send, BoldOf(c, w, index, count)); return; }
        if (c.Bold) { c.Bold = false; await send(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = "layouts/watch.json" } }); }
        bool panel = DialSize.IsPanel(c.Settings);
        var ring = PanelArt.RingColor(Str(c, PanelArt.RingKey), ServiceOf(w)?.Color ?? "#FFFFFF");
        if (Str(c, "look") == "row")
        {
            var list = ListFor(c);
            int fits = Shown(panel);
            c.First = Math.Clamp(c.First, Math.Max(0, index - fits + 1), index); // the frame walks; the row only moves at its ends
            c.First = Math.Clamp(c.First, 0, Math.Max(0, count - fits));
            c.Motion.Aim(index, c.First, ring);
            c.Motion.Run(withGate, async () =>
            {
                if (_all.GetValueOrDefault(c.Id) != c || c.Now || BoldDial.On(c.Id, c.Settings)) return false;
                await Render(c);
                return true;
            });
            // Those in view, and while the row moves the ones that come and go.
            int from = (int)MathF.Floor(c.Motion.First), to = Math.Min(count, (int)MathF.Ceiling(c.Motion.First) + fits);
            var posters = list.Select((x, i) => i >= from && i < to ? EpisodeArt.Poster(x.Series, x.Art) : null).ToList();
            var now = string.Join("|", list.Select((x, i) => i >= from && i < to ? x.Key + (posters[i] != null) : "")) + $"|{panel}|{c.Motion.State}|{index}|{c.First}|{count}|{w?.Position:0}|{string.Join("/", w == null ? default : Names(w))}";
            if (now == c.Drawn) return;
            c.Drawn = now;
            await send(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = RowFeedback(list, posters, index, c.First, c.Motion, panel) });
            return;
        }
        var feedback = DialFeedback(w, index, count, panel, ring);
        var json = feedback.ToJsonString();
        if (json == c.Sent) return;
        c.Sent = json;
        await send(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = feedback });
    }

    /// <summary>Diagnostic (--watch-test): both looks, in the panel and on the whole screen.</summary>
    internal static async Task LookTest(string dir, string? strip)
    {
        var list = new List<Watched>
        {
            new() { Service = "trakt", Series = "FBI", Title = "Pilot", Season = 1, Episode = 1 },
            new() { Service = "paramount", Series = "NCIS: Origins", Title = "Enter Sandman", Season = 1, Episode = 1, Position = 1500, Duration = 2600 },
            new() { Service = "trakt", Series = "Ghosts", Title = "Hello!", Season = 1, Episode = 2 },
            new() { Service = "netflix", Series = "Stranger Things", Title = "Holly Jolly", Season = 1, Episode = 3, Position = 700, Duration = 3000 },
            new() { Service = "trakt", Series = "NCIS", Title = "Yankee White", Season = 1, Episode = 1 },
        };
        for (int i = 0; i < 60 && list.Any(w => EpisodeArt.Poster(w.Series, w.Art) == null || EpisodeArt.TryGet(w.Series, w.Season, w.Episode, w.Title) == null || Badge(ServiceOf(w)) == null); i++) await Task.Delay(250);
        using var back = strip == null ? null : new Bitmap(strip);
        using var sized = back == null ? null : new Bitmap(back, 800, 100);
        foreach (int at in new[] { 0, 1 })
            foreach (bool panel in new[] { true, false })
                foreach (bool row in new[] { true, false })
                {
                    var ring = PanelArt.RingColor("app", ServiceOf(list[at])?.Color ?? "#FFFFFF");
                    var six = panel ? list.Append(list[3]).ToList() : list;
                    var items = row ? RowFeedback(six, six.Select(w => EpisodeArt.Poster(w.Series, w.Art)).ToList(), at, 0, Still(at, ring), panel) : DialFeedback(list[at], at, list.Count, panel, ring);
                    using var dial = LayoutPainter.Paint(Environment.GetEnvironmentVariable("GAMEVOLUME_PLUGIN") ?? PluginDir, "layouts/watch.json", items.ToDictionary(x => x.Key, x => x.Value));
                    using var sheet = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
                    using (var g = ArtworkService.HighQuality(sheet))
                    {
                        g.Clear(Color.FromArgb(20, 20, 20));
                        if (sized != null) g.DrawImage(sized, new Rectangle(0, 0, 400, 200), new Rectangle(0, 0, 200, 100), GraphicsUnit.Pixel);
                        g.DrawImage(dial, new Rectangle(0, 0, 400, 200));
                    }
                    sheet.Save(Path.Combine(dir, $"{at}-{(row ? "row" : "large")}-{(panel ? "panel" : "full")}.png"), ImageFormat.Png);
                }
    }

    /// <summary>How many posters fill the width.</summary>
    private static int Shown(bool panel) => panel ? 6 : 5;

    private static RowMotion Still(int at, string? ring)
    {
        var m = new RowMotion();
        m.Aim(at, 0, ring);
        return m;
    }

    internal static JsonObject RowFeedback(List<Watched> list, List<Bitmap?> posters, int at, int first, RowMotion motion, bool panel) => new()
    {
        ["backdrop"] = new JsonObject { ["value"] = Row(list, posters, at, first, motion, panel) },
        ["name"] = new JsonObject { ["value"] = "" }, ["below"] = new JsonObject { ["value"] = "" }, ["place"] = new JsonObject { ["value"] = "" },
        ["left"] = new JsonObject { ["value"] = "" }, ["badge"] = new JsonObject { ["opacity"] = 0 }, ["progress"] = new JsonObject { ["opacity"] = 0 },
        ["ring"] = new JsonObject { ["value"] = PanelArt.Ring(null, panel) }, // part of the row itself, as its color fades
    };

    /// <summary>Posters next to each other with a frame around the chosen one, and its name and episode below. In the panel of the
    /// touch strip background (which shows through), or on the whole screen.</summary>
    private static string Row(List<Watched> list, List<Bitmap?> posters, int at, int first, RowMotion motion, bool panel)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb); // twice the size: sharp on the screen
        using (var g = ArtworkService.HighQuality(b))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(panel ? Color.Transparent : Color.Black);
            // Twice the screen: the panel is x 12-388, y 16-184.
            // The posters keep the same distance to the edge at the left, the top and the right; nothing sticks out of them.
            float x0 = panel ? 24 : 16, top0 = panel ? 28 : 16, wide = panel ? 54 : 66, high = panel ? 80 : 98;
            float step = (400 - 2 * x0 - wide) / (Shown(panel) - 1), middleY = top0 + high / 2, textX = x0, textEnd = 400 - x0, topY = panel ? 112 : 120, lineY = panel ? 145 : 156;
            using var fit = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
            using var middle = new StringFormat(fit) { Alignment = StringAlignment.Center, FormatFlags = 0, Trimming = StringTrimming.EllipsisWord };
            using var small = new Font("Segoe UI Semibold", 15, GraphicsUnit.Pixel);
            int fits = Shown(panel);
            g.SetClip(new RectangleF(x0 - 1, 0, 402 - 2 * x0, 200));
            for (int i = (int)MathF.Floor(motion.First); i < Math.Min(list.Count, (int)MathF.Ceiling(motion.First) + fits); i++)
            {
                var r = new RectangleF(x0 + (i - motion.First) * step, top0, wide, high);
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
                    g.DrawString(list[i].Series.Length > 0 ? list[i].Series : list[i].Title, small, Brushes.Gainsboro, RectangleF.Inflate(r, -4, -4), middle);
                }
                using var dim = new SolidBrush(Color.FromArgb((int)(140 * (1 - motion.Chosen(i))), 0, 0, 0));
                g.FillPath(dim, shape);
                if (list[i] is { Duration: > 1 } w)
                {
                    float done = (float)Math.Clamp(w.Position / w.Duration, 0, 1);
                    using var back = new SolidBrush(Color.FromArgb(200, 40, 40, 40));
                    using var bar = new SolidBrush(ColorTranslator.FromHtml(ServiceOf(w)?.Color ?? "#FFFFFF"));
                    g.FillRectangle(back, r.X + 6, r.Bottom - 12, r.Width - 12, 6);
                    g.FillRectangle(bar, r.X + 6, r.Bottom - 12, (r.Width - 12) * done, 6);
                }
            }
            if (list.Count > 0)
            {
                // Inside the poster's own edge.
                using var frame = Box(new RectangleF(x0 + (motion.At - motion.First) * step + 2, top0 + 2, wide - 4, high - 4), 6.5f);
                using var pen = new Pen(Color.White, 4);
                g.DrawPath(pen, frame);
            }
            g.ResetClip();
            motion.DrawRing(g, panel);
            // More to the left or right.
            if (first > 0 && at > first) g.FillPolygon(Brushes.White, new[] { new PointF(x0 + 7, middleY), new PointF(x0 + 16, middleY - 9), new PointF(x0 + 16, middleY + 9) });
            if (first + fits < list.Count && at < first + fits - 1) g.FillPolygon(Brushes.White, new[] { new PointF(393 - x0, middleY), new PointF(384 - x0, middleY - 9), new PointF(384 - x0, middleY + 9) });
            using var big = new Font("Segoe UI Semibold", panel ? 28 : 30, GraphicsUnit.Pixel);
            using var line = new Font("Segoe UI", panel ? 23 : 25, GraphicsUnit.Pixel);
            using var grey = new SolidBrush(Color.FromArgb((int)(255 * motion.Text), 185, 185, 185));
            using var white = new SolidBrush(Color.FromArgb((int)(255 * motion.Text), Color.White));
            if (list.Count == 0) { g.DrawString("Nothing watched yet", big, Brushes.White, new RectangleF(0, 0, 400, 200), new StringFormat(fit) { Alignment = StringAlignment.Center }); return ArtworkService.DataUrl(b); }
            var item = list[at];
            var (top, below) = Names(item);
            g.DrawString(top, big, white, new RectangleF(textX, topY, textEnd - textX, 38), fit);
            var left = item.Duration > 1 ? KeyMedia.TimeLeft(new MediaInfo("", "", true, TimeSpan.FromSeconds(item.Position), TimeSpan.FromSeconds(item.Duration), null, null, null, false, false, false)) ?? "" : "";
            float space = left.Length > 0 ? g.MeasureString(left, line, 400, fit).Width : 0;
            if (space > 0) g.DrawString(left, line, white, new RectangleF(textEnd - space, lineY, space + 4, 32), fit);
            if (item is { Series.Length: > 0, Episode: { } e } && SettingsStore.Current.EpisodeNumber) below = (item.Season is { } s ? $"S{s}\u00B7E{e}" : $"E{e}") + "  " + below;
            g.DrawString(below, line, grey, new RectangleF(textX, lineY, textEnd - textX - 12 - space, 32), fit);
        }
        return ArtworkService.DataUrl(b);
    }

    internal static GraphicsPath Box(RectangleF r, float radius)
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

    internal static JsonObject DialFeedback(Watched? w, int index, int count, bool panel, string? ring)
    {
        var (top, below) = w == null ? ("Nothing watched yet", "") : Names(w);
        if (w is { Series.Length: > 0, Episode: { } e } && SettingsStore.Current.EpisodeNumber) below = (w.Season is { } s ? $"S{s}\u00B7E{e}" : $"E{e}") + "  " + below;
        bool timeline = w is { Duration: > 1 };
        var left = !timeline ? "" : KeyMedia.TimeLeft(new MediaInfo("", "", true, TimeSpan.FromSeconds(w!.Position), TimeSpan.FromSeconds(w.Duration), null, null, null, false, false, false)) ?? "";
        var backdrop = (w == null ? null : Picture(w).Backdrop) ?? "images/black.svg";
        return new JsonObject
        {
            ["ring"] = new JsonObject { ["value"] = PanelArt.Ring(ring, panel) },
            ["backdrop"] = new JsonObject { ["value"] = panel ? PanelArt.Cut(backdrop, FullScreen, PluginDir) : backdrop },
            ["name"] = new JsonObject { ["value"] = top },
            ["below"] = new JsonObject { ["value"] = below },
            ["badge"] = new JsonObject { ["value"] = Badge(ServiceOf(w)) ?? "", ["opacity"] = ServiceOf(w) == null ? 0 : 1 },
            ["place"] = new JsonObject { ["value"] = count > 1 ? $"{index + 1} / {count}" : "" },
            ["left"] = new JsonObject { ["value"] = left },
            ["progress"] = new JsonObject
            {
                ["value"] = timeline ? (int)Math.Clamp(w!.Position / w.Duration * 100, 0, 100) : 0,
                ["bar_fill_c"] = ServiceOf(w)?.Color ?? "#FFFFFF", ["opacity"] = timeline ? 1 : 0,
            },
        };
    }
}
