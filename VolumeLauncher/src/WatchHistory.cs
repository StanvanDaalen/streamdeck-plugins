using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>What you last watched of one series, or a film or video.</summary>
public sealed class Watched
{
    public string Service { get; set; } = "";
    /// <summary>The series (YouTube: the channel); empty for a film.</summary>
    public string Series { get; set; } = "";
    public string Title { get; set; } = "";
    public int? Season { get; set; }
    public int? Episode { get; set; }
    public string Url { get; set; } = "";
    public string Art { get; set; } = "";
    /// <summary>The browser it played in ("chrome").</summary>
    public string App { get; set; } = "";
    /// <summary>In seconds; 0 when the site does not tell (Disney+).</summary>
    public double Position { get; set; }
    public double Duration { get; set; }
    public DateTime At { get; set; }
    /// <summary>Watched to the end and passed on to your trackers.</summary>
    public bool Marked { get; set; }
    /// <summary>When; also set after taking it back, so it is not marked once more by itself.</summary>
    public DateTime MarkedAt { get; set; }

    internal Watched Copy() => (Watched)MemberwiseClone();
    /// <summary>From your Trakt or Simkl list, not watched in this browser.</summary>
    internal bool FromTracker => Service is "trakt" or "simkl";

    internal StreamingService? Info => StreamingServices.All.FirstOrDefault(s => s.Id == Service);

    /// <summary>One entry per series, so a new episode takes the place of the one before.</summary>
    internal string Key => Service + "|" + (Series.Length > 0 && Info is { VideoSite: false } ? Series : Title).ToLowerInvariant();
}

/// <summary>
/// Remembers what you watch in the browser, for the Continue Watching key and dial. Fed by the Chrome extension
/// (BrowserVideos.cs); kept in %APPDATA%\StanGameVolume\watched.json on this PC only. Something counts after half a minute
/// of playing. Live TV, sport and TikTok have nothing to continue, so they are left out.
/// </summary>
internal static class WatchHistory
{
    private const int Most = 60;
    private static readonly TimeSpan Counts = TimeSpan.FromSeconds(30);
    private static string FilePath => Path.Combine(SettingsStore.Dir, "watched.json");

    private sealed class Seen { public string What = ""; public TimeSpan Played; public DateTime At; public bool Playing; }

    private static readonly object Lock = new();
    private static readonly Dictionary<string, Seen> Open = new();
    private static List<Watched> _all = new();
    private static DateTime _saved;

    /// <summary>Another series or episode came on top: the keys and dials draw again.</summary>
    public static event Action? Changed;

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                lock (Lock)
                {
                    _all = JsonSerializer.Deserialize<List<Watched>>(File.ReadAllText(FilePath)) ?? new();
                    // A trailer on a home page that an older version took for something you watched.
                    if (_all.RemoveAll(w => w.Info is { } s && PlayPage(s, w.Url) == null) > 0 | Repair()) Save();
                }
        }
        catch (Exception e)
        {
            SettingsStore.Log("watched load: " + e.Message);
            try { File.Copy(FilePath, FilePath + ".unreadable", true); } catch { } // never lost under a new, empty list
        }
    }

    /// <summary>A menu for subtitles that an older version took for the episode: the series stays, its episode is not known.</summary>
    private static bool Repair()
    {
        var wrong = _all.Where(w => w.Info is { VideoSite: false } && StreamingServices.MenuText(w.Title)).ToList();
        foreach (var w in wrong)
        {
            if (w.Series.Length == 0 || StreamingServices.MenuText(w.Series)) { _all.Remove(w); continue; } // names nothing at all
            (w.Title, w.Series, w.Season, w.Episode) = (w.Series, "", null, null);
        }
        return wrong.Count > 0;
    }

    /// <summary>Newest first. <paramref name="service"/>: one service, or empty for all (YouTube only when asked for).</summary>
    public static List<Watched> List(string service, bool youtube)
    {
        lock (Lock)
            return _all.Where(w => service.Length > 0 ? w.Service == service : youtube || w.Service != "youtube").OrderByDescending(w => w.At).ToList();
    }

    /// <summary>The same with the next episodes of your trackers, for series you did not watch in this browser.</summary>
    public static List<Watched> ListWithTrackers(string service, bool youtube)
    {
        var list = List(service, youtube);
        if (service.Length > 0) return list;
        var have = list.Select(w => w.Series).Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        list.AddRange(Trackers.UpNext().Where(w => !Hidden(w) && have.Add(w.Series)));
        return list.OrderByDescending(w => w.At).ToList();
    }

    private static bool Hidden(Watched w) => SettingsStore.Current.HiddenSeries.TryGetValue(w.Series.Trim().ToLowerInvariant(), out var since) && w.At <= since;

    /// <summary>The whole series goes from your keys, also when it comes from a tracker, until you watch it again. The tracker itself keeps it.</summary>
    public static void RemoveSeries(Watched w)
    {
        lock (Lock) { _all.RemoveAll(x => x.Key == w.Key || w.Series.Length > 0 && x.Series.Equals(w.Series, StringComparison.OrdinalIgnoreCase)); Save(); }
        if (w.Series.Length > 0) SettingsStore.Current.HiddenSeries = new(SettingsStore.Current.HiddenSeries) { [w.Series.Trim().ToLowerInvariant()] = DateTime.UtcNow };
        SettingsStore.MarkDirty();
        Changed?.Invoke();
    }

    public static void Remove(Watched w)
    {
        lock (Lock) { _all.RemoveAll(x => x.Key == w.Key); Save(); }
        Changed?.Invoke();
    }

    /// <summary>A tab told about its video (on every change, and every 15 seconds).</summary>
    public static void Saw(BrowserVideo v) => Saw(v, DateTime.UtcNow);

    /// <summary>Not live TV, sport or TikTok: those have nothing to continue.</summary>
    internal static bool Counted(StreamingService s) => !s.Motorsport && s.Id is not ("tiktok" or "ziggo" or "espn" or "kpn" or "odido");

    private static string? Address(BrowserVideo v) => v.Service is { } service && !v.Live && Counted(service) ? PlayPage(service, v.Url) : null;

    /// <summary>What this video is, as it would stand in the list; null for a trailer, live TV or a page that did not say.</summary>
    internal static Watched? Of(BrowserVideo v, DateTime now)
    {
        if (Address(v) is not { } url || v.Service is not { } service) return null;
        var told = new MediaInfo(v.Title, v.Artist.Length > 0 ? v.Artist : v.Album, v.Playing, TimeSpan.Zero, TimeSpan.Zero,
            null, null, null, false, false, false);
        // Paramount+ names only the series; its tab says "Watch FBI Season 5 Episode 10: Second Life".
        var m = StreamingServices.Tidy(service.VideoSite ? told : StreamingServices.FromPage(told, v.Page), service);
        // Only the service's name: the page did not say what plays.
        if (m.Title.Length == 0 || service.TitleNames.Any(n => n.Equals(m.Title, StringComparison.OrdinalIgnoreCase))) return null;
        // "S2:E5" also stands apart from the title (Netflix).
        var code = Regex.Match(v.Album, @"^S(\d+):E(\d+)$");
        return Named(new Watched
        {
            Service = service.Id, Series = v.Artist.Length == 0 && code.Success ? "" : m.Artist, Title = m.Title,
            Season = m.Season ?? (code.Success ? int.Parse(code.Groups[1].Value) : null),
            Episode = m.Episode ?? (code.Success ? int.Parse(code.Groups[2].Value) : null),
            Url = url, Art = v.Art, App = v.App, Position = v.Position, Duration = v.Duration, At = now,
        });
    }

    /// <summary>With the English name of its series. A page that only gave one name (SkyShowtime): a series when there is one with that name and it is no longer than an episode.</summary>
    private static Watched Named(Watched w)
    {
        if (w.Info is not { VideoSite: false }) return w;
        if (w.Series.Length > 0) { if (EpisodeArt.EnglishName(w.Series) is { } name) w.Series = name; }
        else if (w.Duration is > 300 and < 75 * 60 && EpisodeArt.EnglishName(w.Title) is { } series) (w.Series, w.Title) = (series, series);
        return w;
    }

    private static Watched? Same(Watched w) => _all.FirstOrDefault(x => x.Key == w.Key && x.Url == w.Url && x.Title == w.Title);

    /// <summary>Whether this episode was passed on to your trackers as watched.</summary>
    internal static bool IsMarked(Watched w) { lock (Lock) return Same(w) is { Marked: true }; }

    /// <summary>The Watched key: passes this episode on now, or takes that back. False when no tracker is connected.</summary>
    internal static bool Mark(Watched w, bool on)
    {
        if (!Trackers.Any) return false;
        lock (Lock)
        {
            if (Same(w) is not { } mine)
            {
                _all.RemoveAll(x => x.Key == w.Key);
                _all.Add(mine = w.Copy());
            }
            // The time it is marked with is how it is found again to take it back.
            if (on) { mine.MarkedAt = DateTime.UtcNow; Trackers.Watched(mine, true); }
            else if (mine.MarkedAt != default) Trackers.Watched(mine, false);
            else mine.MarkedAt = DateTime.UtcNow; // from before that time was kept: only here
            mine.Marked = on;
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    internal static void Saw(BrowserVideo v, DateTime now)
    {
        if (Address(v) is not { } url) return;
        bool news = false;
        lock (Lock)
        {
            if (Open.Count > 200) Open.Clear();
            var what = url + "|" + v.Title + "|" + v.Artist;
            if (!Open.TryGetValue(v.Key, out var seen) || seen.What != what) Open[v.Key] = seen = new Seen { What = what, At = now };
            // Told at least every 15 seconds while it plays; a longer gap (the PC slept) is not watching.
            else if (seen.Playing) seen.Played += TimeSpan.FromSeconds(Math.Min((now - seen.At).TotalSeconds, 20));
            (seen.At, seen.Playing) = (now, v.Playing);
            if (seen.Played < Counts) return;

            if (Of(v, now) is not { } w) return;
            // The same video, from before its English name was known.
            var old = _all.FirstOrDefault(x => x.Key == w.Key) ?? _all.FirstOrDefault(x => x.Url == w.Url && x.Service == w.Service);
            if (old != null && old.Url == w.Url && old.Title == w.Title) (w.Marked, w.MarkedAt) = (old.Marked, old.MarkedAt);
            var top = _all.MaxBy(x => x.At);
            // A paused video in another tab says something now and then: that does not bring it back on top.
            if (old != null && !v.Playing && old != top) return;
            news = old == null || old != top || old.Url != w.Url || old.Title != w.Title;
            if (old != null) _all.Remove(old);
            _all.Add(w);
            bool marked = w.Marked;
            if (!StreamingServices.MenuText(v.Title)) Trackers.Progress(w, seen.Played); // else the episode is not known
            if (_all.Count > Most) _all = _all.OrderByDescending(x => x.At).Take(Most).ToList();
            if (news || w.Marked != marked || !v.Playing || now - _saved > TimeSpan.FromMinutes(1)) Save();
        }
        if (news) Changed?.Invoke();
    }

    private static void Save()
    {
        _saved = DateTime.UtcNow;
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_all, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) { SettingsStore.Log("watched save: " + e.Message); }
    }

    // On these sites a trailer also plays on the home page: only the player's own address can be continued.
    private static readonly Dictionary<string, Regex> Players = new()
    {
        ["netflix"] = new(@"^/watch/\d+"), ["disney"] = new(@"/(play|video)/"), ["hbomax"] = new(@"/(video|watch|play)/"), ["youtube"] = new(@"^/watch$"),
        // Films play on their own page as well as on /movies/video/.
        ["paramount"] = new(@"/video/|/movies/[^/]+/[^/]+"),
    };
    // The first page of any other service.
    private static readonly Regex HomePage = new(@"/(home|browse)/?$");

    /// <summary>The address to open again, without what only counted for this visit; null when this page plays nothing to continue.</summary>
    internal static string? PlayPage(StreamingService service, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.UserInfo.Length > 0 || u.AbsolutePath.Length < 2) return null;
        if (StreamingServices.ForUrl(u.Host)?.Id != service.Id) return null;
        if ((Players.GetValueOrDefault(service.Id) ?? MoreServices.Players.GetValueOrDefault(service.Id)) is { } player && !player.IsMatch(u.AbsolutePath)) return null;
        if (HomePage.IsMatch(u.AbsolutePath)) return null;
        var page = $"https://{u.Host}{u.AbsolutePath}";
        if (service.Id != "youtube") return page;
        var id = Regex.Match(u.Query, @"[?&]v=([\w-]{11})(&|$)");
        return id.Success ? page + "?v=" + id.Groups[1].Value : null;
    }

    /// <summary>The address to go on: YouTube is told where you were, the other services remember that themselves.</summary>
    public static string ContinueUrl(Watched w) =>
        w.Service == "youtube" && w.Position > 10 && w.Position < w.Duration - 20 ? $"{w.Url}&t={(int)w.Position}s" : w.Url;

    /// <summary>The service and the page there of a series you did not watch in this browser yet, by its official site; null when that is no service here.</summary>
    internal static (string Service, string Url)? PageOf(string officialSite, bool american)
    {
        if (!Uri.TryCreate(officialSite, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http") || u.AbsolutePath.Length < 2) return null;
        // CBS series are on the American Paramount+, under the same name.
        if (Regex.Match(u.Host + u.AbsolutePath, @"^(?:www\.)?cbs\.com/shows/([\w-]+)/?$") is { Success: true } cbs)
            return american ? ("paramount", $"https://www.paramountplus.com/shows/{cbs.Groups[1].Value}/") : null;
        // Of the services that not everyone has: only one you use (a tile, a VPN country or something you watched there).
        return StreamingServices.ForUrl(u.Host) is { VideoSite: false } s && Home(s.Id) != null && (!s.ByAddress || Used(s.Id)) ? (s.Id, $"https://{u.Host}{u.PathAndQuery}") : null;
    }

    /// <summary>The services with a tile on one of the dials.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Tiles = new();

    private static bool Used(string service)
    {
        if (Tiles.ContainsKey(service) || SettingsStore.Current.ServiceVpn.ContainsKey(service)) return true;
        lock (Lock) return _all.Any(w => w.Service == service);
    }

    private static readonly Dictionary<string, string> Homes = new()
    {
        ["youtube"] = "www.youtube.com", ["netflix"] = "www.netflix.com/browse", ["hbomax"] = "play.hbomax.com", ["paramount"] = "www.paramountplus.com",
        ["viaplay"] = "viaplay.nl", ["videoland"] = "v2.videoland.com", ["skyshowtime"] = "www.skyshowtime.com/watch/home", ["disney"] = "www.disneyplus.com/home",
        ["appletv"] = "tv.apple.com", ["prime"] = "www.primevideo.com",
    };

    /// <summary>The services you can choose on a key.</summary>
    public static IEnumerable<StreamingService> Services => StreamingServices.All.Where(s => Home(s.Id) != null);
    /// <summary>Its first page; also of the services that have nothing to continue.</summary>
    public static string? Start(string service) => Home(service) ?? service switch
    {
        "twitch" => "https://www.twitch.tv", "tiktok" => "https://www.tiktok.com", "f1tv" => "https://f1tv.formula1.com", "motogp" => "https://www.motogp.com",
        "wec" => "https://fiawec.tv", "ziggo" => "https://www.ziggogo.tv", "espn" => "https://www.espn.nl", "kpn" => "https://tv.kpn.com", "odido" => "https://tv.odido.nl",
        _ => null,
    };
    public static string? Home(string service) => (Homes.GetValueOrDefault(service) ?? MoreServices.Start(service)) is { } h ? "https://" + h : null;
}
