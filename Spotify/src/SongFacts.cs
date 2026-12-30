using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StanSpotify;

/// <summary>
/// The year a song first came out, its genre and album (iTunes), and where its artist is from and since when (Wikidata, else MusicBrainz).
/// Spotify only knows when the album came out, which for a remaster or a collection is much later. Kept on disk.
/// </summary>
internal static class SongFacts
{
    public sealed record Song(string? Year, string? Genre, string? Album);
    public sealed record Artist(string? Country, string? Since, bool Person);

    private static readonly object Lock = new();
    private static readonly string PathOf = Path.Combine(Log.Dir, "facts.json");
    private static readonly HashSet<string> Busy = new();
    private static readonly Dictionary<string, DateTime> Later = new();
    private static readonly SemaphoreSlim OneArtist = new(1);
    private static readonly HttpClient Http = Client();
    private static Store? _store;

    private sealed class Store
    {
        /// <summary>How the year was chosen: what another way found is looked up again.</summary>
        public int Way { get; set; }
        public Dictionary<string, Song> Songs { get; set; } = new();
        public Dictionary<string, Artist> Artists { get; set; } = new();
    }

#if TEST
    private static readonly string Test = Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_API") ?? "";
    private static readonly string Songs = Test + "/itunes/search", Artists = Test + "/mb/artist", Wiki = Test + "/wiki";
#else
    private const string Songs = "https://itunes.apple.com/search", Artists = "https://musicbrainz.org/ws/2/artist", Wiki = "https://www.wikidata.org/w/api.php";
#endif

    private static HttpClient Client()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "StreamDeckSongFacts/1.0");
        return c;
    }

    /// <summary>What is known now; <paramref name="loaded"/> runs when there is more.</summary>
    public static (Song? Song, Artist? Artist) Get(string title, string artist, Func<Task> loaded)
    {
        string songKey = Norm(title) + "|" + Norm(artist), artistKey = Norm(artist);
        Song? song;
        Artist? who;
        lock (Lock)
        {
            _store ??= Read();
            if (_store.Way != 2) { _store.Way = 2; _store.Songs.Clear(); }
            song = _store.Songs.GetValueOrDefault(songKey);
            who = _store.Artists.GetValueOrDefault(artistKey);
            if (song == null) Start("s" + songKey, async () => await FindSong(title, artist) is { } f ? () => _store.Songs[songKey] = f : null, loaded);
            if (who == null) Start("a" + artistKey, async () => await FindArtist(artist) is { } f ? () => _store.Artists[artistKey] = f : null, loaded);
        }
        return (song, who);
    }

    /// <summary>Still being looked up.</summary>
    public static bool Looking(string title, string artist) { lock (Lock) return Busy.Contains("s" + Norm(title) + "|" + Norm(artist)); }
    public static bool LookingFor(string artist) { lock (Lock) return Busy.Contains("a" + Norm(artist)); }

    private static void Start(string key, Func<Task<Action?>> find, Func<Task> loaded)
    {
        if (artistless(key) || Later.TryGetValue(key, out var at) && DateTime.UtcNow < at || !Busy.Add(key)) return;
        _ = Task.Run(async () =>
        {
            Action? found = null;
            var again = TimeSpan.FromSeconds(30); // a hiccup of the network
            try
            {
                await Task.Delay(300); // skipping through songs
                found = await find();
                if (found == null) again = TimeSpan.FromHours(12);
            }
            catch (Exception e) { Log.Write("song facts: " + key + ": " + e.Message + " " + e.InnerException?.Message); }
            lock (Lock)
            {
                Busy.Remove(key);
                if (found == null) { Later[key] = DateTime.UtcNow + again; return; }
                found();
                Save();
            }
            await loaded();
        });
        static bool artistless(string k) => k.Length < 2 || k.EndsWith('|');
    }

    private static Store Read()
    {
        try { if (File.Exists(PathOf)) return JsonSerializer.Deserialize<Store>(File.ReadAllText(PathOf)) ?? new(); }
        catch (Exception e) { Log.Write("song facts: " + e.Message + " " + e.InnerException?.Message); }
        return new();
    }

    private static void Save()
    {
        if (_store!.Songs.Count > 4000) _store.Songs.Clear();
        try { File.WriteAllText(PathOf, JsonSerializer.Serialize(_store)); }
        catch (Exception e) { Log.Write("song facts: " + e.Message + " " + e.InnerException?.Message); }
    }

    /// <summary>Letters and digits only, without what is behind the title.</summary>
    private static string Norm(string s)
    {
        s = Regex.Replace(s.ToLowerInvariant(), @"^the\s+", "");
        var bare = Regex.Replace(s, @"(?<=.)\s*[\(\[].*$|\s+-\s.*$", "");
        return Regex.Replace(bare.Length > 0 ? bare : s, @"[^\p{L}\p{Nd}]", "");
    }

    private static readonly Regex Other = new(@"\blive\b|karaoke|tribute|\bremix|\bmixed\b", RegexOptions.IgnoreCase);

    internal static async Task<Song?> FindSong(string title, string artist)
    {
        string first = artist.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries)[0], bare = Norm(title), by = Norm(first);
        foreach (var country in new[] { "US", Here() }.Distinct())
        {
            var url = $"{Songs}?term={Uri.EscapeDataString(first + " " + LyricsFinder.Bare(title))}&entity=song&limit=200&country={country}";
            var n = JsonNode.Parse(await Text(url));
            var all = (n?["results"] as JsonArray ?? new()).OfType<JsonNode>().Select(r => (Year: ((string?)r["releaseDate"] ?? "").PadRight(4)[..4], Name: (string?)r["trackName"] ?? "",
                Artist: (string?)r["artistName"] ?? "", Album: (string?)r["collectionName"] ?? "", Genre: (string?)r["primaryGenreName"]))
                .Where(r => Norm(r.Name) == bare && Norm(r.Artist).StartsWith(by, StringComparison.Ordinal) && !Other.IsMatch(r.Name + " " + r.Album) && r.Year.All(char.IsDigit)).ToList();
            if (all.Count == 0) continue;
            // The first year that many releases have: a collection that sold well has many too, but later; a year far too early only a few.
            var years = all.GroupBy(r => r.Year).ToList();
            int most = years.Max(g => g.Count());
            var year = years.Where(g => g.Count() * 2 >= most && (g.Count() > 1 || most == 1)).MinBy(g => g.Key)!;
            var genre = all.Where(r => r.Genre != null).GroupBy(r => r.Genre).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            var album = year.Select(r => Regex.Replace(r.Album, @"\s*[\(\[].*$|\s+-\s+(Single|EP)$", "")).Where(a => a.Length > 0 && Norm(a) != bare && !Regex.IsMatch(a, @"\bhits\b|best of|greatest|collection|essential|anthology|now that|'s\b.*\d0s|\d0s", RegexOptions.IgnoreCase))
                .GroupBy(a => a).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            Log.Write($"song facts: {title} = {year.Key} ({year.Count()} of {all.Count} releases), {genre}, {album ?? "-"}");
            return new(year.Key, genre, album);
        }
        Log.Write($"song facts: {title} = nothing found");
        return null;
    }

    private static async Task<string> Text(string url)
    {
        try { return await Http.GetStringAsync(url); }
        catch (HttpRequestException) { await Task.Delay(1000); return await Http.GetStringAsync(url); }
    }

    /// <summary>The country of this PC, for songs that are only sold there.</summary>
    private static string Here() => Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\International\Geo", "Name", null) is string { Length: 2 } c ? c : "US";

    internal static async Task<Artist?> FindArtist(string artist)
    {
        await OneArtist.WaitAsync();
        try
        {
            foreach (var name in new[] { artist, artist.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries)[0] }.Distinct())
            {
                Artist? found = null;
                try { found = await AtWikidata(name); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Log.Write("artist: " + e.Message); }
                found ??= await AtMusicBrainz(name);
                if (found != null) { Log.Write($"artist: {name} = {found.Country ?? "-"}, {(found.Person ? "born" : "since")} {found.Since ?? "-"}"); return found; }
            }
            return null;
        }
        finally { OneArtist.Release(); }
    }

    /// <summary>Wikidata: quick and always there. An item with a number at MusicBrainz is an artist, not a town of the same name.</summary>
    private static async Task<Artist?> AtWikidata(string name)
    {
        static IEnumerable<JsonNode> Values(JsonNode? claims, string property) => (claims?[property] as JsonArray ?? new()).OfType<JsonNode>()
            .Where(c => (string?)c["rank"] != "deprecated" && c["mainsnak"]?["datavalue"]?["value"] != null).OrderBy(c => (string?)c["rank"] == "preferred" ? 0 : 1).Select(c => c["mainsnak"]!["datavalue"]!["value"]!);
        var search = JsonNode.Parse(await Text($"{Wiki}?action=wbsearchentities&format=json&type=item&language=en&limit=8&search={Uri.EscapeDataString(name)}"));
        var ids = (search?["search"] as JsonArray ?? new()).Select(x => (string?)x?["id"]).Where(x => x != null).ToList();
        if (ids.Count == 0) return null;
        var items = JsonNode.Parse(await Text($"{Wiki}?action=wbgetentities&format=json&props=claims&ids={string.Join('|', ids)}"))?["entities"];
        foreach (var id in ids)
        {
            var claims = items?[id!]?["claims"];
            if (claims?["P434"] == null) continue;
            bool person = Values(claims, "P31").Any(v => (string?)v["id"] == "Q5");
            var land = (person ? new[] { "P27", "P495", "P17" } : new[] { "P495", "P17" }).SelectMany(p => Values(claims, p)).Select(v => (string?)v["id"]).FirstOrDefault();
            var begin = (person ? new[] { "P569" } : new[] { "P571", "P2031" }).SelectMany(p => Values(claims, p)).Select(v => (string?)v["time"]).Where(v => v is { Length: > 5 }).Order(StringComparer.Ordinal).FirstOrDefault();
            string? country = null;
            if (land != null && !Lands.TryGetValue(land, out country))
                country = Lands[land] = (string?)JsonNode.Parse(await Http.GetStringAsync($"{Wiki}?action=wbgetentities&format=json&props=labels&languages=en&ids={land}"))?["entities"]?[land]?["labels"]?["en"]?["value"] ?? "";
            if (country is not { Length: > 0 }) country = null;
            if (country != null || begin != null) return new(country, begin?[1..5], person);
        }
        return null;
    }

    private static readonly Dictionary<string, string> Lands = new() { ["Q30"] = "United States", ["Q145"] = "United Kingdom", ["Q174193"] = "United Kingdom", ["Q55"] = "Netherlands", ["Q29999"] = "Netherlands", ["Q31"] = "Belgium", ["Q183"] = "Germany", ["Q142"] = "France", ["Q34"] = "Sweden", ["Q16"] = "Canada", ["Q408"] = "Australia", ["Q27"] = "Ireland" };

    private static async Task<Artist?> AtMusicBrainz(string name)
    {
        for (int go = 0; ; go++)
        {
            using var r = await Http.GetAsync($"{Artists}?query={Uri.EscapeDataString($"artist:\"{name.Replace("\"", "")}\"")}&fmt=json&limit=5");
            if (r.StatusCode == HttpStatusCode.ServiceUnavailable && go < 2) { await Task.Delay(1500); continue; } // it is often busy
            r.EnsureSuccessStatusCode();
            var hit = (JsonNode.Parse(await r.Content.ReadAsStringAsync())?["artists"] as JsonArray)?.OfType<JsonNode>().FirstOrDefault(a => ((int?)a["score"] ?? 0) >= 90 && Norm((string?)a["name"] ?? "") == Norm(name));
            await Task.Delay(1100); // at most one request a second
            if (hit == null) return null;
            var begin = (string?)hit["life-span"]?["begin"];
            return new(CountryName((string?)hit["country"]), begin is { Length: >= 4 } ? begin[..4] : null, (string?)hit["type"] == "Person");
        }
    }

    private static readonly Dictionary<string, string> Names = new()
    {
        ["US"] = "United States", ["GB"] = "United Kingdom", ["NL"] = "Netherlands", ["BE"] = "Belgium", ["DE"] = "Germany", ["FR"] = "France", ["SE"] = "Sweden", ["NO"] = "Norway", ["DK"] = "Denmark", ["FI"] = "Finland",
        ["IS"] = "Iceland", ["IE"] = "Ireland", ["IT"] = "Italy", ["ES"] = "Spain", ["PT"] = "Portugal", ["CH"] = "Switzerland", ["AT"] = "Austria", ["CA"] = "Canada", ["AU"] = "Australia", ["NZ"] = "New Zealand", ["JM"] = "Jamaica",
        ["BB"] = "Barbados", ["CO"] = "Colombia", ["BR"] = "Brazil", ["MX"] = "Mexico", ["AR"] = "Argentina", ["CU"] = "Cuba", ["PR"] = "Puerto Rico", ["JP"] = "Japan", ["KR"] = "South Korea", ["ZA"] = "South Africa",
        ["NG"] = "Nigeria", ["PL"] = "Poland", ["RO"] = "Romania", ["RU"] = "Russia", ["UA"] = "Ukraine", ["GR"] = "Greece", ["TR"] = "Turkey", ["IL"] = "Israel", ["HU"] = "Hungary", ["CZ"] = "Czechia",
    };

    private static string? CountryName(string? code) => code == null ? null : Names.GetValueOrDefault(code, code.StartsWith('X') ? null! : code);
}
