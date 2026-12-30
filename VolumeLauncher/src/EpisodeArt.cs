using System.Collections.Concurrent;
using System.Drawing;
using System.Text.Json;

namespace GameVolume;

/// <summary>
/// Pictures for series episodes whose service gives the browser none (Paramount+, Netflix, …). Looks the series up
/// on TVmaze, a free public TV database without an account: only the series name is sent. Uses the episode's own
/// still, or the series poster when the episode has none. Every answer, also "not found", is asked once per run.
/// </summary>
public static class EpisodeArt
{
    public sealed record Art(string? Cover, string? Backdrop, string? BackdropDim);

    private static readonly HttpClient Http = CreateClient();
    private static readonly ConcurrentDictionary<string, Task<JsonElement?>> Shows = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<Art?>> Pictures = new(StringComparer.OrdinalIgnoreCase);

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("StreamDeck-VolumeLauncher/3.1");
        return http;
    }

    /// <summary>The picture when it is ready; otherwise starts looking it up and returns null for now.</summary>
    public static Art? TryGet(string series, int? season, int? episode, string title)
    {
        if (series.Length == 0) return null;
        var key = $"{series}\u0001{season}\u0001{episode}\u0001{title}";
        var task = Pictures.GetOrAdd(key, _ => Task.Run(() => Load(series, season, episode, title)));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    /// <summary>
    /// The episode's original name as TVmaze lists it (in the series' own language), when the series is known and its
    /// answer is in; otherwise starts looking it up and returns null for now. Services such as Disney+ and Netflix
    /// show episode names in the language of the account ("Stagiaire in de verbrandingsoven").
    /// </summary>
    public static string? OriginalName(string series, int season, int episode)
    {
        if (series.Length == 0) return null;
        var task = Shows.GetOrAdd(series, FindShowSafe);
        if (!task.IsCompletedSuccessfully || task.Result is not { } show) return null;
        if (!show.TryGetProperty("_embedded", out var embedded) || !embedded.TryGetProperty("episodes", out var episodes)) return null;
        var match = episodes.EnumerateArray().FirstOrDefault(e => Int(e, "season") == season && Int(e, "number") == episode);
        return match.ValueKind == JsonValueKind.Object && Text(match, "name") is { Length: > 0 } name
            && !name.Equals("TBA", StringComparison.OrdinalIgnoreCase) ? name : null; // "TBA": not known there yet
    }

    public sealed record Known(int Maze, string Name, string Imdb, int Tvdb, int Season, int Number);

    // By season and number when they are known, else by the episode's name.
    private static JsonElement? EpisodeOf(JsonElement show, int? season, int? episode, string title)
    {
        if (!show.TryGetProperty("_embedded", out var embedded) || !embedded.TryGetProperty("episodes", out var episodes)) return null;
        var match = episodes.EnumerateArray().FirstOrDefault(e => season != null && episode != null
            ? Int(e, "season") == season && Int(e, "number") == episode : Text(e, "name").Equals(title, StringComparison.OrdinalIgnoreCase));
        return match.ValueKind == JsonValueKind.Object ? match : null;
    }

    /// <summary>The series and episode with their ids at other sites (Trackers.cs); null when TVmaze does not know them. Throws without a connection.</summary>
    public static async Task<Known?> Lookup(string series, int? season, int? episode, string title)
    {
        if ((Shows.TryGetValue(series, out var known) && known.IsCompletedSuccessfully ? known.Result : null) is not { } show)
        {
            if (await FindShow(series) is not { } found) return null;
            show = found;
        }
        if (EpisodeOf(show, season, episode, title) is not { } e || Int(e, "season") is not { } s || Int(e, "number") is not { } n) return null;
        var ids = show.TryGetProperty("externals", out var x) && x.ValueKind == JsonValueKind.Object ? x : default;
        return new Known(Int(show, "id") ?? 0, Text(show, "name"), ids.ValueKind == JsonValueKind.Object ? Text(ids, "imdb") : "",
            ids.ValueKind == JsonValueKind.Object ? Int(ids, "thetvdb") ?? 0 : 0, s, n);
    }

    /// <summary>The series' own page, as TVmaze lists it ("https://www.cbs.com/shows/fbi/"); empty when it has none or there is no connection.</summary>
    public static async Task<string> OfficialSite(string series) =>
        series.Length > 0 && await Shows.GetOrAdd(series, FindShowSafe) is { } show ? Text(show, "officialSite") : "";

    /// <summary>The same when it is in already; otherwise starts looking it up and returns an empty text for now.</summary>
    public static string TryOfficialSite(string series) =>
        series.Length > 0 && Shows.GetOrAdd(series, FindShowSafe) is { IsCompletedSuccessfully: true, Result: { } show } ? Text(show, "officialSite") : "";

    /// <summary>
    /// The English name of a series that its site calls by a Dutch one ("Avatar: Zeven Havens"), once it is looked up; null when it
    /// is not known, or something else was found.
    /// </summary>
    public static string? EnglishName(string name)
    {
        if (name.Length == 0 || !SettingsStore.Current.EpisodeArt || Shows.GetOrAdd(name, FindShowSafe) is not { IsCompletedSuccessfully: true, Result: { } show }) return null;
        static HashSet<string> Words(string s) => System.Text.RegularExpressions.Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value).ToHashSet();
        var (mine, found) = (Words(name), Words(Text(show, "name")));
        return found.Count > 0 && mine.Intersect(found).Count() * 2 >= Math.Max(mine.Count, found.Count) ? Text(show, "name") : null;
    }

    /// <summary>
    /// Where the series comes out, when its answer is in (Trakt gives this only to its own apps); otherwise starts looking it up.
    /// The streaming service itself, or the one that has the series of that TV channel.
    /// </summary>
    public static StreamingService? TryService(string series)
    {
        if (series.Length == 0 || Shows.GetOrAdd(series, FindShowSafe) is not { IsCompletedSuccessfully: true, Result: { } show }) return null;
        string From(string what) => show.TryGetProperty(what, out var x) && x.ValueKind == JsonValueKind.Object ? Text(x, "name") : "";
        foreach (var name in new[] { From("webChannel"), From("network") })
        {
            if (name.Length == 0) continue;
            var id = name.ToLowerInvariant() switch
            {
                "hulu" or "abc" or "fx" or "fxx" or "freeform" or "disney channel" or "national geographic" => "disney",
                "cbs" or "showtime" or "paramount+ with showtime" or "comedy central" or "mtv" => "paramount",
                "hbo" or "max" or "tnt" or "the cw" => "hbomax",
                "nbc" or "usa network" or "bravo" or "syfy" => "peacock",
                "amc" => "amcplus",
                "prime video" or "amazon prime video" => "prime",
                _ => null,
            };
            if ((id != null ? StreamingServices.All.FirstOrDefault(s => s.Id == id) : StreamingServices.All.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) is { } found) return found;
        }
        return StreamingServices.ForUrl(Text(show, "officialSite"));
    }

    /// <summary>The number of the series at IMDb; empty when it is not known.</summary>
    internal static async Task<string> Imdb(string series) =>
        await Shows.GetOrAdd(series, FindShowSafe) is { } show && show.TryGetProperty("externals", out var x) && x.ValueKind == JsonValueKind.Object ? Text(x, "imdb") : "";

    /// <summary>How long the episode is, once known.</summary>
    public static int? Minutes(string series, int? season, int? episode, string title)
    {
        var task = Shows.GetOrAdd(series, FindShowSafe);
        if (!task.IsCompletedSuccessfully || task.Result is not { } show) return null;
        var minutes = (EpisodeOf(show, season, episode, title) is { } e ? Int(e, "runtime") : null) ?? Int(show, "averageRuntime");
        return minutes > 0 ? minutes : null;
    }

    /// <summary>The largest pictures TVmaze has: of the episode itself, and the poster of the series.</summary>
    internal static async Task<(string? Still, string? Poster)> LargeUrls(string series, int? season, int? episode, string title) =>
        series.Length > 0 && await Shows.GetOrAdd(series, FindShowSafe) is { } show
            ? (EpisodeOf(show, season, episode, title) is { } e ? Image(e, "original") : null, Image(show, "original")) : default;

    /// <summary>The widest picture of the series itself, without its name on it; else its poster.</summary>
    internal static async Task<string?> SceneUrl(string series)
    {
        if (series.Length == 0 || await Shows.GetOrAdd(series, FindShowSafe) is not { } show) return null;
        if (Int(show, "id") is { } id)
            try
            {
                await Turn();
                using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://api.tvmaze.com/shows/{id}/images"));
                var scenes = doc.RootElement.EnumerateArray().Where(p => Text(p, "type") == "background").ToList();
                var best = scenes.FirstOrDefault(p => p.TryGetProperty("main", out var m) && m.ValueKind == JsonValueKind.True);
                if (best.ValueKind == JsonValueKind.Undefined) best = scenes.FirstOrDefault();
                if (best.ValueKind == JsonValueKind.Object && best.TryGetProperty("resolutions", out var sizes) && sizes.TryGetProperty("original", out var o) && Text(o, "url") is { Length: > 0 } url)
                    return url.Replace("http://", "https://");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { SettingsStore.Log("series scene: " + e.Message); }
        return Image(show, "original");
    }

    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Posters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The series' poster, or for a film the page's own picture; null until it has loaded. Lock it while drawing.</summary>
    public static Bitmap? Poster(string series, string url)
    {
        var key = series.Length > 0 ? series : url;
        if (key.Length == 0) return null;
        var task = Posters.GetOrAdd(key, k => Task.Run(async () =>
        {
            try
            {
                var picture = series.Length > 0 && await Shows.GetOrAdd(series, FindShowSafe) is { } show ? Image(show) : null;
                picture ??= url;
                if (!picture.StartsWith("https://", StringComparison.Ordinal)) return null;
                using var read = new Bitmap(new MemoryStream(await Http.GetByteArrayAsync(picture)));
                double scale = Math.Min(1, 160.0 / read.Height); // drawn small
                return new Bitmap(read, Math.Max(1, (int)(read.Width * scale)), Math.Max(1, (int)(read.Height * scale)));
            }
            catch (Exception e)
            {
                SettingsStore.Log("poster: " + e.Message);
                _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => Posters.TryRemove(k, out var _));
                return null;
            }
        }));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    // FindShow for a lookup that nobody awaits: a failed one is forgotten after a minute, so it is asked again.
    private static readonly SemaphoreSlim Asking = new(1);

    /// <summary>TVmaze answers 20 questions in 10 seconds: a page full of series waits its turn.</summary>
    private static async Task Turn()
    {
        await Asking.WaitAsync();
        _ = Task.Delay(600).ContinueWith(_ => Asking.Release());
    }

    private static async Task<JsonElement?> FindShowSafe(string series)
    {
        try { return await FindShow(series); }
        catch (Exception e)
        {
            SettingsStore.Log("episode name: " + e.Message);
            _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => Shows.TryRemove(series, out var _));
            return null;
        }
    }

    private static async Task<Art?> Load(string series, int? season, int? episode, string title)
    {
        try
        {
            if (await Shows.GetOrAdd(series, FindShowSafe) is not { } show) return null;
            string? url = null;
            if (show.TryGetProperty("_embedded", out var embedded) && embedded.TryGetProperty("episodes", out var episodes))
            {
                // By season and number when the title names them, else by the episode's name.
                var match = episodes.EnumerateArray().FirstOrDefault(e =>
                    episode != null && Int(e, "number") == episode && (season == null || Int(e, "season") == season)
                    || episode == null && Text(e, "name").Equals(title, StringComparison.OrdinalIgnoreCase));
                if (match.ValueKind == JsonValueKind.Object) url = Image(match);
            }
            url ??= Image(show);
            if (url == null) return null;
            await using var stream = await Http.GetStreamAsync(url);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            memory.Position = 0;
            using var bitmap = new Bitmap(memory);
            var (cover, backdrop, dim) = MediaControl.RenderArt(bitmap);
            return cover == null ? null : new Art(cover, backdrop, dim);
        }
        catch (Exception e)
        {
            // No connection: try again on a later episode change instead of remembering "nothing".
            SettingsStore.Log("episode art: " + e.Message);
            Shows.TryRemove(series, out _);
            _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(t => Pictures.TryRemove($"{series}\u0001{season}\u0001{episode}\u0001{title}", out _));
            return null;
        }
    }

    private static async Task<JsonElement?> FindShow(string series)
    {
        if (Kept.Read("show", series) is { } kept && kept.Age < TimeSpan.FromDays(30))
            try
            {
                using var there = JsonDocument.Parse(kept.Text);
                // Shown at once; an older one is asked again meanwhile, for new episodes.
                if (kept.Age > TimeSpan.FromHours(12))
                    _ = Task.Run(async () => { try { var now = await AskShow(series); Shows[series] = Task.FromResult(now); } catch (Exception e) { SettingsStore.Log("episode name: " + e.Message); } });
                return there.RootElement.ValueKind == JsonValueKind.Object ? there.RootElement.Clone() : null;
            }
            catch (JsonException) { }
        return await AskShow(series);
    }

    private static async Task<JsonElement?> AskShow(string series)
    {
        var url = "https://api.tvmaze.com/singlesearch/shows?embed=episodes&q=" + Uri.EscapeDataString(series);
        await Turn();
        using var response = await Http.GetAsync(url);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) { Kept.Write("show", series, "null"); return null; } // not a known series (sport, films, …)
        response.EnsureSuccessStatusCode(); // too many questions, or down: asked again in a minute
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        Kept.Write("show", series, text);
        return doc.RootElement.Clone();
    }

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";

    private static string? Image(JsonElement e, string size = "medium") =>
        e.TryGetProperty("image", out var img) && img.ValueKind == JsonValueKind.Object
            ? Text(img, size) is { Length: > 0 } m ? m : Text(img, size == "medium" ? "original" : "medium") is { Length: > 0 } o ? o : null
            : null;
}
