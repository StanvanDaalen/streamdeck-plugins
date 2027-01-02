using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// What ordinary viewers give a series or film: at IMDb, as JustWatch lists it, and at Rotten Tomatoes, from its public page
/// (the audience, not the critics). Wikidata tells which page that is. Only the name and the IMDb number are sent. Kept for two days.
/// </summary>
internal static partial class Scores
{
    /// <summary>As each site writes it ("8.8", "91%"); empty when it has none. Again: a site did not answer.</summary>
    public sealed record Found(string Imdb, string Audience, bool Again = false)
    {
        public static readonly Found None = new("", "");
    }

    private const string Query = "query S($c:Country!,$q:String!,$t:[ObjectType!]){popularTitles(country:$c,first:8,filter:{searchQuery:$q,objectTypes:$t})" +
        "{edges{node{content(country:$c,language:\"en\"){title originalTitle runtime externalIds{imdbId} scoring{imdbScore}}}}}}";

    private static readonly HttpClient Http = Client();

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VolumeLauncher/3.45 (Stream Deck plugin)"); // Wikidata refuses a program that calls itself a browser
        return http;
    }

    private static readonly ConcurrentDictionary<string, Task<Found?>> Known = new();

    /// <summary>Null while it loads, for what has no scores (YouTube, sport), and when looking up online is off.</summary>
    public static Found? Of(Watched w)
    {
        if (!SettingsStore.Current.EpisodeArt || w.Info is { VideoSite: true } || w.Info is { } s && !WatchHistory.Counted(s)) return null;
        bool film = w.Series.Length == 0;
        var name = film ? w.Title : w.Series;
        if (name.Length == 0) return null;
        int minutes = film ? (int)Math.Round(w.Duration / 60) : 0;
        if (Known.Count > 60) Known.Clear();
        var task = Known.GetOrAdd($"{film}|{minutes}|{name}", key => Task.Run(async () =>
        {
            var found = await Load(name, film, minutes);
            if (found is null or { Again: true }) _ = Retry(key, name, film, minutes);
            return found;
        }));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    /// <summary>What is known stays on the key meanwhile.</summary>
    private static async Task Retry(string key, string name, bool film, int minutes)
    {
        for (int i = 0; i < 6; i++)
        {
            await Task.Delay(TimeSpan.FromMinutes(10));
            if (await Load(name, film, minutes) is not { } found) continue;
            Known[key] = Task.FromResult<Found?>(found);
            if (!found.Again) return;
        }
    }

    /// <param name="minutes">How long the film is, to tell films with the same name apart; 0 when that is not known.</param>
    public static async Task<Found?> Load(string name, bool film, int minutes)
    {
        var key = $"{film}|{minutes}|{name}";
        try
        {
            if (Kept.Read("viewers", key) is { } kept && kept.Age < TimeSpan.FromDays(2)) return JsonSerializer.Deserialize<Found>(kept.Text);
            var imdb = film ? "" : await EpisodeArt.Imdb(name);
            var text = await WhereToWatch.Ask(Query, new JsonObject { ["c"] = WhereToWatch.Country, ["q"] = name, ["t"] = new JsonArray(film ? "MOVIE" : "SHOW") });
            var found = Found.None;
            if (Pick(text, name, film, minutes, imdb) is { } content)
            {
                found = new(content["scoring"]?["imdbScore"]?.GetValue<double>() is > 0 and var i ? i.ToString("0.0", CultureInfo.InvariantCulture) : "", "");
                try { found = found with { Audience = await Audience((string?)content["externalIds"]?["imdbId"] ?? imdb) }; }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { SettingsStore.Log("audience score: " + e.Message); found = found with { Again = true }; }
            }
            if (!found.Again) Kept.Write("viewers", key, JsonSerializer.Serialize(found));
            return found;
        }
        catch (Exception e) { SettingsStore.Log("scores: " + e.Message); return null; }
    }

    /// <summary>The one with this IMDb number, or else with exactly this name; a film also has to be about as long.</summary>
    private static JsonNode? Pick(string text, string name, bool film, int minutes, string imdb)
    {
        var all = JsonNode.Parse(text)?["data"]?["popularTitles"]?["edges"]?.AsArray().Select(e => e?["node"]).OfType<JsonNode>().ToList() ?? throw new InvalidDataException("no answer");
        if (imdb.Length > 0 && all.FirstOrDefault(n => (string?)n["content"]?["externalIds"]?["imdbId"] == imdb) is { } sure) return sure["content"];
        var same = all.Where(n => new[] { n["content"]?["title"], n["content"]?["originalTitle"] }.Any(t => Plain((string?)t ?? "") == Plain(name))).Select(n => n["content"]!);
        if (!film || minutes == 0) return same.FirstOrDefault();
        double Off(JsonNode c) => Math.Abs(((double?)c["runtime"] ?? 0) - minutes);
        return same.Where(c => Off(c) <= Math.Max(8, minutes * .12)).MinBy(Off)
            // A translated name finds the film, but the answer does not have that name: then the first one, when it is just as long.
            // shortcut: an unknown film can have the length of the first answer by chance; compare the year when a service tells it.
            ?? (all.FirstOrDefault()?["content"] is { } first && Off(first) <= 2 ? first : null);
    }

    private static string Plain(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>The score of the audience at Rotten Tomatoes; empty when it has none.</summary>
    private static async Task<string> Audience(string imdb)
    {
        if (!ImdbNumber().IsMatch(imdb)) return "";
        using var ask = new HttpRequestMessage(HttpMethod.Get, "https://query.wikidata.org/sparql?query=" + Uri.EscapeDataString($"SELECT ?r{{?f wdt:P345 \"{imdb}\";wdt:P1258 ?r}}"));
        ask.Headers.Accept.ParseAdd("application/sparql-results+json");
        using var told = await Http.SendAsync(ask);
        told.EnsureSuccessStatusCode();
        var pages = JsonNode.Parse(await told.Content.ReadAsStringAsync())?["results"]?["bindings"]?.AsArray() ?? throw new HttpRequestException("no answer from Wikidata");
        var page = pages.Select(r => (string?)r?["r"]?["value"]).FirstOrDefault(v => v != null && Page().IsMatch(v));
        if (page == null) return "";
        using var answer = await Http.GetAsync("https://www.rottentomatoes.com/" + page);
        if (answer.StatusCode == System.Net.HttpStatusCode.NotFound) return "";
        answer.EnsureSuccessStatusCode();
        return Score().Match(await answer.Content.ReadAsStringAsync()).Groups[1].Value;
    }

    [GeneratedRegex(@"^tt\d+$")] private static partial Regex ImdbNumber();
    [GeneratedRegex(@"^(m|tv)/[\w-]+$")] private static partial Regex Page();
    [GeneratedRegex("\"audienceScore\":\\{[^{}]*?\"scorePercent\":\"(\\d+%)\"")] private static partial Regex Score();
}
