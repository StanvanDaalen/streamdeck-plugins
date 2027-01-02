using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// On which streaming service a series is in your country, as JustWatch lists it: a series often is on another one than in the
/// country it was made in. Only the name of the series and the country are asked for; the answer is kept for a week.
/// </summary>
internal static class WhereToWatch
{
    // JustWatch's names of the services, in the order to choose from when a series is on several.
    private static readonly (string Name, string Id)[] Names =
    [
        ("amazonprimevideo", "prime"), ("netflix", "netflix"), ("disneyplus", "disney"), ("hbomax", "hbomax"), ("max", "hbomax"), ("videoland", "videoland"),
        ("skyshowtime", "skyshowtime"), ("paramountplus", "paramount"), ("appletvplus", "appletv"), ("viaplay", "viaplay"), ("peacocktv", "peacock"), ("hulu", "hulu"), ("amcplus", "amcplus"),
    ];

    private const string Query = "query S($c:Country!,$l:Language!,$q:String!){popularTitles(country:$c,first:5,filter:{searchQuery:$q,objectTypes:[SHOW]})" +
        "{edges{node{content(country:$c,language:$l){title externalIds{imdbId}} offers(country:$c,platform:WEB){monetizationType standardWebURL package{technicalName}}}}}}";

    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim One = new(1);
    private static readonly ConcurrentDictionary<string, Task<Dictionary<string, string>?>> Known = new(StringComparer.OrdinalIgnoreCase);

    internal static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 StreamDeck-VolumeLauncher");
        return http;
    }

    /// <summary>As chosen in Windows; .NET does not tell it here, for this plugin runs without its list of countries.</summary>
    internal static readonly string Country = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\International\Geo", "Name", null) is string { Length: 2 } c ? c.ToUpperInvariant() : "US";

    /// <summary>One question at a time to JustWatch, and not too fast.</summary>
    internal static async Task<string> Ask(string query, JsonObject variables)
    {
        await One.WaitAsync();
        try
        {
            var ask = new JsonObject { ["query"] = query, ["variables"] = variables };
            using var response = await Http.PostAsync("https://apis.justwatch.com/graphql", new StringContent(ask.ToJsonString(), Encoding.UTF8, "application/json"));
            response.EnsureSuccessStatusCode();
            var text = await response.Content.ReadAsStringAsync();
            await Task.Delay(300);
            return text;
        }
        finally { One.Release(); }
    }

    /// <summary>The service of a series that you did not watch in this browser yet; null when it is on none, or not known yet.</summary>
    public static StreamingService? Of(string series)
    {
        if (series.Length == 0) return null;
        if (SettingsStore.Current.SeriesService.TryGetValue(series, out var own)) return Service(own);
        var made = EpisodeArt.TryService(series);
        // With a VPN for it you have the American Paramount+, wherever you are.
        if (made?.Id == "paramount" && SettingsStore.Current.ServiceVpn.GetValueOrDefault("paramount") == "US") return made;
        if (Offers(series) is { Count: > 0 } offers) return made != null && offers.ContainsKey(made.Id) ? made : Service(Names.First(n => offers.ContainsKey(n.Id)).Id);
        // Some services are there in America only.
        return made?.Id is "peacock" or "hulu" or "amcplus" && Country != "US" ? null : made;
    }

    /// <summary>The page of the series there; null when JustWatch did not name it.</summary>
    public static string? Page(string series, string service) => Offers(series) is { } offers && offers.TryGetValue(service, out var url) && url.Length > 0 ? url : null;

    /// <summary>For a test: waits for the answer.</summary>
    internal static Task Ready(string series) => Known.TryGetValue(series, out var task) ? task : Task.CompletedTask;

    private static StreamingService? Service(string id) => StreamingServices.All.FirstOrDefault(s => s.Id == id);

    /// <summary>Service and page; null while it is being asked.</summary>
    private static Dictionary<string, string>? Offers(string series)
    {
        if (!SettingsStore.Current.EpisodeArt) return null;
        var task = Known.GetOrAdd(series, s => Task.Run(() => Load(s)));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    private static async Task<Dictionary<string, string>?> Load(string series)
    {
        var key = Country + "|" + series;
        try
        {
            if (Kept.Read("where", key) is { } kept && kept.Age < TimeSpan.FromDays(7)) return JsonSerializer.Deserialize<Dictionary<string, string>>(kept.Text);
            var imdb = await EpisodeArt.Imdb(series);
            var text = await Ask(Query, new JsonObject { ["c"] = Country, ["l"] = "en", ["q"] = series });
            var found = Read(text, series, imdb);
            Kept.Write("where", key, JsonSerializer.Serialize(found));
            return found;
        }
        catch (Exception e)
        {
            SettingsStore.Log("where to watch: " + e.Message);
            _ = Task.Delay(TimeSpan.FromMinutes(10)).ContinueWith(_ => Known.TryRemove(series, out var _));
            return null;
        }
    }

    /// <summary>The offers that come with a subscription, of the series with this IMDb number, or else with exactly this name.</summary>
    private static Dictionary<string, string> Read(string text, string series, string imdb)
    {
        var titles = JsonNode.Parse(text)?["data"]?["popularTitles"]?["edges"]?.AsArray().Select(e => e?["node"]).OfType<JsonNode>().ToList() ?? throw new InvalidDataException("no answer");
        var show = titles.FirstOrDefault(n => imdb.Length > 0 && (string?)n["content"]?["externalIds"]?["imdbId"] == imdb)
            ?? titles.FirstOrDefault(n => series.Equals((string?)n["content"]?["title"], StringComparison.OrdinalIgnoreCase));
        var found = new Dictionary<string, string>();
        foreach (var offer in show?["offers"]?.AsArray() ?? [])
        {
            if ((string?)offer?["monetizationType"] is not ("FLATRATE" or "ADS" or "FREE") || (string?)offer["package"]?["technicalName"] is not { } name) continue;
            var id = Names.FirstOrDefault(n => name == n.Name || name.StartsWith(n.Name + "with", StringComparison.Ordinal) || name.StartsWith(n.Name + "basic", StringComparison.Ordinal)).Id;
            if (id == null) continue;
            // Only an address of the service itself is ever opened.
            var url = Uri.TryCreate((string?)offer["standardWebURL"], UriKind.Absolute, out var u) && u.Scheme == "https" && StreamingServices.ForUrl(u.Host)?.Id == id ? $"https://{u.Host}{u.AbsolutePath}{System.Text.RegularExpressions.Regex.Match(u.Query, @"(?<=[?&])gti=[\w.-]+") switch { { Success: true } g => "?" + g.Value, _ => "" }}" : ""; // Prime Video names the series there
            if (!found.TryGetValue(id, out var had) || had.Length == 0) found[id] = url;
        }
        return found;
    }
}
