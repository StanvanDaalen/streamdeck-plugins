using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// Every club of the big European leagues (and a few more) and every national team, as ESPN's public team lists name
/// them, with their logo's address. Kept on disk and refreshed once a week; no account, and nothing about you is sent.
/// A name from a title ("FC Barcelona", "Celta de Vigo", "Spanje") is matched here before anything is asked elsewhere.
/// </summary>
public static class TeamCatalog
{
    /// <summary>League: the first list that named the team ("ned.1"), so the top league when it is in several.</summary>
    public sealed record Team(string Id, string Name, string[] Names, string Logo, string Color, bool Country, string? League = null);

    private sealed record Stored(DateTime At, List<Team> Teams);

    private static readonly string File_ = Path.Combine(SettingsStore.Dir, "teams", "catalog.json");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly object Lock = new();
    private static Stored? _stored;
    private static Dictionary<string, List<Team>> _byName = new();
    private static Task? _loading;

    // The top leagues of Europe (first and, for the biggest five, second tier), the European cups and a few others,
    // then the national teams.
    private static readonly string[] Leagues =
    {
        "eng.1", "esp.1", "ger.1", "ita.1", "fra.1", "ned.1", "por.1", "bel.1", "tur.1", "sco.1",
        "eng.2", "esp.2", "ger.2", "ita.2", "fra.2", "ned.2", "aut.1", "sui.1", "den.1", "nor.1", "swe.1", "gre.1",
        "uefa.champions", "uefa.europa", "uefa.europa.conf", "usa.1", "bra.1", "arg.1", "mex.1", "ksa.1",
    };
    private static readonly string[] NationalLeagues = { "fifa.friendly", "fifa.world", "uefa.nations", "uefa.euro" };

    // Other names for the same team: local spellings, Dutch names of countries and what services write.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        // Clubs
        ["Inter"] = "Internazionale", ["Inter Milan"] = "Internazionale", ["Inter Milano"] = "Internazionale", ["FC Internazionale Milano"] = "Internazionale",
        ["Milan"] = "AC Milan", ["Juve"] = "Juventus", ["Roma"] = "AS Roma", ["Napels"] = "Napoli", ["SSC Napoli"] = "Napoli",
        ["Bayern München"] = "Bayern Munich", ["FC Bayern München"] = "Bayern Munich", ["FC Bayern"] = "Bayern Munich", ["BVB"] = "Borussia Dortmund",
        ["Köln"] = "FC Cologne", ["1. FC Köln"] = "FC Cologne", ["FC Köln"] = "FC Cologne", ["Hamburger SV"] = "Hamburg SV", ["HSV"] = "Hamburg SV",
        ["Mönchengladbach"] = "Borussia Mönchengladbach", ["Bor. Mönchengladbach"] = "Borussia Mönchengladbach",
        ["Leipzig"] = "RB Leipzig", ["RasenBallsport Leipzig"] = "RB Leipzig", ["Mainz 05"] = "Mainz", ["1. FSV Mainz 05"] = "Mainz",
        ["Barça"] = "Barcelona", ["Barca"] = "Barcelona", ["Atleti"] = "Atlético Madrid", ["Athletic Bilbao"] = "Athletic Club",
        ["RC Celta"] = "Celta Vigo", ["Deportivo Alavés"] = "Alavés", ["Deportivo Alaves"] = "Alavés", ["Celta"] = "Celta Vigo", ["Betis"] = "Real Betis", ["Real Betis Balompié"] = "Real Betis",
        ["Sociedad"] = "Real Sociedad", ["Deportivo La Coruña"] = "Deportivo", ["Deportivo de La Coruña"] = "Deportivo", ["Depor"] = "Deportivo",
        ["Olympique de Marseille"] = "Marseille", ["OM"] = "Marseille", ["Olympique Lyonnais"] = "Lyon", ["OL"] = "Lyon", ["OGC Nice"] = "Nice",
        ["PSG"] = "Paris Saint-Germain", ["Paris SG"] = "Paris Saint-Germain", ["Rennes"] = "Stade Rennais", ["Stade Brestois"] = "Brest",
        ["RC Lens"] = "Lens", ["LOSC"] = "Lille", ["LOSC Lille"] = "Lille", ["RC Strasbourg"] = "Strasbourg",
        ["Man Utd"] = "Manchester United", ["Man United"] = "Manchester United", ["Man U"] = "Manchester United", ["Man City"] = "Manchester City",
        ["Tottenham"] = "Tottenham Hotspur", ["Wolves"] = "Wolverhampton Wanderers", ["Brighton and Hove Albion"] = "Brighton & Hove Albion",
        ["West Ham"] = "West Ham United", ["Newcastle"] = "Newcastle United", ["Forest"] = "Nottingham Forest", ["Villa"] = "Aston Villa",
        ["Ajax"] = "Ajax Amsterdam", ["AFC Ajax"] = "Ajax Amsterdam", ["Feyenoord"] = "Feyenoord Rotterdam", ["AZ"] = "AZ Alkmaar",
        ["PSV"] = "PSV Eindhoven", ["GAE"] = "Go Ahead Eagles", ["NAC"] = "NAC Breda", ["sc Heerenveen"] = "Heerenveen",
        ["Sporting"] = "Sporting CP", ["Sporting Lisbon"] = "Sporting CP", ["Sporting Lissabon"] = "Sporting CP", ["SL Benfica"] = "Benfica",
        ["SC Braga"] = "Braga", ["Porto"] = "FC Porto", ["Vitória SC"] = "Vitória de Guimaraes", ["Guimarães"] = "Vitória de Guimaraes",
        ["Club Brugge KV"] = "Club Brugge", ["Brugge"] = "Club Brugge", ["RSC Anderlecht"] = "Anderlecht", ["Royal Antwerp"] = "Antwerp",
        ["Gent"] = "KAA Gent", ["KRC Genk"] = "Racing Genk", ["Standard Luik"] = "Standard Liege",
        ["Union Saint-Gilloise"] = "Union St.-Gilloise", ["Royale Union Saint-Gilloise"] = "Union St.-Gilloise",
        ["Mechelen"] = "KV Mechelen", ["Charleroi"] = "Royal Charleroi SC", ["STVV"] = "Sint-Truidense",
        ["Beşiktaş"] = "Besiktas", ["Fenerbahçe"] = "Fenerbahce", ["Başakşehir"] = "Istanbul Basaksehir", ["Trabzon"] = "Trabzonspor",
        ["Hearts"] = "Heart of Midlothian", ["Hibs"] = "Hibernian",
        // Countries: Dutch names and the countries' own
        ["Nederland"] = "Netherlands", ["Holland"] = "Netherlands", ["Oranje"] = "Netherlands", ["Spanje"] = "Spain", ["España"] = "Spain",
        ["Polen"] = "Poland", ["Polska"] = "Poland", ["Duitsland"] = "Germany", ["Deutschland"] = "Germany", ["Frankrijk"] = "France",
        ["België"] = "Belgium", ["Belgie"] = "Belgium", ["Belgique"] = "Belgium", ["Engeland"] = "England", ["Italië"] = "Italy", ["Italia"] = "Italy",
        ["Kroatië"] = "Croatia", ["Hrvatska"] = "Croatia", ["Zwitserland"] = "Switzerland", ["Schweiz"] = "Switzerland", ["Suisse"] = "Switzerland",
        ["Oostenrijk"] = "Austria", ["Österreich"] = "Austria", ["Denemarken"] = "Denmark", ["Danmark"] = "Denmark", ["Zweden"] = "Sweden", ["Sverige"] = "Sweden",
        ["Noorwegen"] = "Norway", ["Norge"] = "Norway", ["Schotland"] = "Scotland", ["Ierland"] = "Republic of Ireland", ["Ireland"] = "Republic of Ireland",
        ["Noord-Ierland"] = "Northern Ireland", ["Turkije"] = "Türkiye", ["Turkey"] = "Türkiye", ["Oekraïne"] = "Ukraine", ["Oekraine"] = "Ukraine",
        ["Tsjechië"] = "Czechia", ["Czech Republic"] = "Czechia", ["Hongarije"] = "Hungary", ["Servië"] = "Serbia", ["Griekenland"] = "Greece",
        ["Roemenië"] = "Romania", ["Slowakije"] = "Slovakia", ["Slovenië"] = "Slovenia", ["IJsland"] = "Iceland",
        ["Bosnië"] = "Bosnia-Herzegovina", ["Bosnië en Herzegovina"] = "Bosnia-Herzegovina", ["Bosnia and Herzegovina"] = "Bosnia-Herzegovina", ["Bosnia"] = "Bosnia-Herzegovina",
        ["Georgië"] = "Georgia", ["Albanië"] = "Albania", ["Noord-Macedonië"] = "North Macedonia", ["Bulgarije"] = "Bulgaria", ["Rusland"] = "Russia",
        ["Israël"] = "Israel", ["Luxemburg"] = "Luxembourg", ["Litouwen"] = "Lithuania", ["Letland"] = "Latvia", ["Estland"] = "Estonia",
        ["Brazilië"] = "Brazil", ["Brasil"] = "Brazil", ["Argentinië"] = "Argentina", ["Chili"] = "Chile",
        ["Verenigde Staten"] = "United States", ["USA"] = "United States", ["USMNT"] = "United States", ["México"] = "Mexico",
        ["Zuid-Korea"] = "South Korea", ["Korea Republic"] = "South Korea", ["Korea"] = "South Korea", ["Australië"] = "Australia",
        ["Marokko"] = "Morocco", ["Egypte"] = "Egypt", ["Kameroen"] = "Cameroon", ["Ivoorkust"] = "Ivory Coast", ["Côte d'Ivoire"] = "Ivory Coast",
        ["Tunesië"] = "Tunisia", ["Algerije"] = "Algeria", ["Saoedi-Arabië"] = "Saudi Arabia", ["Zuid-Afrika"] = "South Africa", ["Nieuw-Zeeland"] = "New Zealand",
        ["IR Iran"] = "Iran", ["Curacao"] = "Curaçao", ["Kaapverdië"] = "Cape Verde", ["Cabo Verde"] = "Cape Verde", ["DR Congo"] = "Congo DR",
        ["Wit-Rusland"] = "Belarus", ["Armenië"] = "Armenia", ["Azerbeidzjan"] = "Azerbaijan",
    };

    /// <summary>The team this name means, or null when the catalogue has no such team or the name could mean several.</summary>
    public static Team? Find(string name)
    {
        var index = Index();
        if (index.Count > 0 && Found.TryGetValue(name, out var cached)) return cached;
        var team = Search(index, name);
        if (index.Count > 0) Found[name] = team;
        return team;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Team?> Found = new(StringComparer.OrdinalIgnoreCase);

    private static Team? Search(Dictionary<string, List<Team>> index, string name)
    {
        if (index.Count == 0) return null;
        var asked = Aliases.TryGetValue(name.Trim(), out var alias) ? alias : name.Trim();
        // Exact: any of the team's names, with or without "FC", accents or "de".
        foreach (var key in new[] { Norm(asked), Norm(name) }.Distinct())
            if (key.Length > 0 && index.TryGetValue(key, out var exact) && exact.Select(t => t.Id).Distinct().Count() == 1)
                return exact[0];
        // Close: one name holds the other's words ("Deportivo Alavés" and "Alavés", "Celta" and "Celta Vigo"). Only
        // when exactly one team is meant: "Manchester" alone is none.
        var words = Norm(asked).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words.Sum(w => w.Length) < 4) return null;
        var hits = new Dictionary<string, (Team Team, int Score)>();
        var inside = new HashSet<string>(); // teams whose whole name is in the asked name
        foreach (var (key, teams) in index)
        {
            var keyWords = key.Split(' ');
            int common = keyWords.Intersect(words).Sum(w => w.Length);
            bool within = keyWords.All(words.Contains);
            if (!(within || words.All(keyWords.Contains)) || common < 4) continue;
            foreach (var t in teams)
            {
                if (within) inside.Add(t.Id);
                if (!hits.TryGetValue(t.Id, out var h) || h.Score < common) hits[t.Id] = (t, common);
            }
        }
        // A name that holds two teams' names ("Deportivo Alavés": Deportivo and Alavés) is not guessed.
        if (hits.Count == 0 || inside.Count > 1) return null;
        var best = hits.Values.OrderByDescending(h => h.Score).ToList();
        return best.Count == 1 || best[0].Score > best[1].Score ? best[0].Team : null;
    }

    /// <summary>True once the catalogue is there (on disk or fetched); starts fetching it when it is not.</summary>
    public static bool Ready => Index().Count > 0;

    private static Dictionary<string, List<Team>> Index()
    {
        lock (Lock)
        {
            if (_stored == null)
            {
                try { _stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(File_)); } catch { }
                if (_stored != null) Build(_stored);
            }
            if ((_stored == null || DateTime.UtcNow - _stored.At > TimeSpan.FromDays(7) || _stored.Teams.Any(t => t.League == null)) && _loading is not { IsCompleted: false })
                _loading = Task.Run(Load);
            return _byName;
        }
    }

    /// <summary>Waits (a few seconds at most) for the catalogue when it is not on disk yet.</summary>
    public static async Task WaitReady()
    {
        Index();
        var loading = _loading;
        if (!Ready && loading != null) await Task.WhenAny(loading, Task.Delay(TimeSpan.FromSeconds(20)));
    }

    private static void Build(Stored stored)
    {
        var byName = new Dictionary<string, List<Team>>();
        foreach (var t in stored.Teams)
            foreach (var n in t.Names.Select(Norm).Where(n => n.Length > 0).Distinct())
            {
                if (!byName.TryGetValue(n, out var list)) byName[n] = list = new();
                list.Add(t);
            }
        _byName = byName;
        Found.Clear();
    }

    private static async Task Load()
    {
        var teams = new Dictionary<string, Team>();
        int failed = 0;
        foreach (var (league, country) in Leagues.Select(l => (l, false)).Concat(NationalLeagues.Select(l => (l, true))))
        {
            try
            {
                using var response = await Http.GetAsync($"https://site.api.espn.com/apis/site/v2/sports/soccer/{league}/teams?limit=400");
                if (!response.IsSuccessStatusCode) { failed++; continue; }
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                foreach (var entry in doc.RootElement.GetProperty("sports")[0].GetProperty("leagues")[0].GetProperty("teams").EnumerateArray())
                {
                    var t = entry.GetProperty("team");
                    var id = Text(t, "id");
                    if (id.Length == 0 || teams.ContainsKey(id)) continue;
                    var logo = t.TryGetProperty("logos", out var logos) && logos.ValueKind == JsonValueKind.Array && logos.GetArrayLength() > 0
                        ? Text(logos[0], "href") : "";
                    if (logo.Length == 0) continue;
                    var names = new[] { "displayName", "shortDisplayName", "name", "location" }
                        .Select(k => Text(t, k)).Where(n => n.Length > 1).Distinct().ToArray();
                    teams[id] = new Team(id, Text(t, "displayName"), names, logo, Text(t, "color"), country, league);
                }
            }
            catch (Exception e) { failed++; SettingsStore.Log($"team catalogue {league}: {e.Message}"); }
        }
        // Keep the old catalogue when this try reached too little.
        if (teams.Count < 200) { SettingsStore.Log($"team catalogue: only {teams.Count} teams ({failed} lists failed), kept the old one"); return; }
        var stored = new Stored(DateTime.UtcNow, teams.Values.ToList());
        lock (Lock) { _stored = stored; Build(stored); }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
            File.WriteAllText(File_, JsonSerializer.Serialize(stored));
        }
        catch (Exception e) { SettingsStore.Log("team catalogue: " + e.Message); }
        SettingsStore.Log($"team catalogue: {teams.Count} teams");
    }

    /// <summary>Lower case, without accents and without "FC", "CF", "de", … so "FC Barcelona" is "barcelona".</summary>
    public static string Norm(string s)
    {
        s = s.Replace("ß", "ss").Replace("ø", "o").Replace("Ø", "O").Replace("ı", "i").Replace("&", " and ");
        s = new string(s.Normalize(NormalizationForm.FormD).Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
            != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        s = Regex.Replace(s, @"[^a-z0-9]+", " ");
        s = Regex.Replace(s, @"\b(fc|afc|cf|sc|ac|sv|bv|vv|club|de|da|do|del|la|rc|rcd|cd|ud|sd|ca|fk|sk|kv|krc|kaa|ss|ssc|ogc|losc|and|the|calcio|1)\b", " ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
}
