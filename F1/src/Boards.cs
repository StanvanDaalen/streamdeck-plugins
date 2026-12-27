using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace F1;

/// <summary>The top 3 of the session you are watching, from MultiViewer's timing (so at your delay, no spoilers).</summary>
public static class Top3
{
    public static List<Art.TowerRow> From(JsonObject? timing)
    {
        var rows = new List<Art.TowerRow>();
        if (timing?["TimingData"]?["Lines"] is not JsonObject lines) return rows;
        var drivers = timing["DriverList"] as JsonObject;
        bool race = (string?)timing["SessionInfo"]?["Type"] == "Race";
        int part = int.TryParse(timing["TimingData"]?["SessionPart"]?.ToString(), out var sp) ? sp : 0;
        double? first = null;
        foreach (var num in MultiViewer.ByPosition(timing).Take(3))
        {
            var line = lines[num.ToString()];
            var who = drivers?[num.ToString()];
            string value = "";
            if (race) value = rows.Count == 0 ? "" : Gap(line?["GapToLeader"]?.ToString());
            else if (Best(line, part) is { } best)
            {
                if (rows.Count == 0) first = best;
                else if (first is { } f) value = "+" + Math.Max(0, best - f).ToString("0.000", CultureInfo.InvariantCulture);
            }
            rows.Add(new((string?)who?["Tla"] ?? "#" + num, Color((string?)who?["TeamColour"]), value));
        }
        return rows;
    }

    /// <summary>"+12.345" → "+12.3"; "1 LAP" / "1L" stay as they are.</summary>
    private static string Gap(string? gap) =>
        gap is { Length: > 1 } && gap[0] == '+' && double.TryParse(gap[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? "+" + (Math.Floor(v * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture) : gap ?? "";

    /// <summary>The best lap that counts now: of this part of qualifying, else of the session.</summary>
    private static double? Best(JsonNode? line, int part)
    {
        if (part > 0)
        {
            var laps = line?["BestLapTimes"];
            var lap = laps switch
            {
                JsonArray a => a.Count >= part ? a[part - 1] : null,
                JsonObject o => o[(part - 1).ToString()],
                _ => null,
            };
            if (laps != null) return SessionPages.LapSeconds((string?)lap?["Value"]);
        }
        return SessionPages.LapSeconds((string?)line?["BestLapTime"]?["Value"]);
    }

    public static string Color(string? hex) => hex is { Length: 6 } && hex.All(Uri.IsHexDigit) ? "#" + hex : "#a9adb8";
}

/// <summary>
/// The championship: the standings after the last race (Jolpica, public), or while you watch a race as it would
/// stand with the order on track now (MultiViewer's timing, so at your delay).
/// </summary>
public static class Standings
{
    public sealed record Table(string Season, List<Art.TowerRow> Drivers, List<Art.TowerRow> Teams);

    private static readonly HttpClient Http = CreateClient();
    private static readonly string CachePath = Path.Combine(Store.Dir, "standings.json");
    private static Table? _table;
    private static DateTime _next = DateTime.MinValue;
    private static bool _busy;

    public static Table? Current => _table;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 StreamDeckF1");
        return c;
    }

    /// <summary>At most once an hour (after a failure in 10 minutes); the last table is kept on disk.</summary>
    public static async Task RefreshAsync()
    {
        if (_busy || DateTime.UtcNow < _next) return;
        _busy = true;
        try
        {
            if (_table == null && File.Exists(CachePath)) _table = JsonSerializer.Deserialize<Table>(File.ReadAllText(CachePath));
            int year = DateTime.UtcNow.Year;
            // Before the first race of a season there is no table yet: then last season's final one.
            var table = await LoadAsync(year) ?? await LoadAsync(year - 1);
            if (table != null)
            {
                _table = table;
                try { File.WriteAllText(CachePath, JsonSerializer.Serialize(table)); } catch { }
            }
            _next = DateTime.UtcNow.AddHours(1);
        }
        catch (Exception e) { Store.Log("WK-stand: " + e.Message); _next = DateTime.UtcNow.AddMinutes(10); }
        finally { _busy = false; }
    }

    private static async Task<Table?> LoadAsync(int year)
    {
        async Task<JsonNode?> Get(string what) =>
            JsonNode.Parse(await Http.GetStringAsync($"https://api.jolpi.ca/ergast/f1/{year}/{what}.json?limit=3"))?["MRData"]?["StandingsTable"]?["StandingsLists"]?.AsArray().FirstOrDefault();
        return Read(await Get("driverstandings"), await Get("constructorstandings"));
    }

    public static Table? Read(JsonNode? drivers, JsonNode? teams)
    {
        if (drivers?["DriverStandings"] is not JsonArray d || teams?["ConstructorStandings"] is not JsonArray t) return null;
        return new Table((string?)drivers["season"] ?? "",
            d.Take(3).Select(x => new Art.TowerRow(Tla(x?["Driver"]), Team((string?)x?["Constructors"]?.AsArray().LastOrDefault()?["name"]).Color, Points(x?["points"]))).ToList(),
            t.Take(3).Select(x => { var (name, color) = Team((string?)x?["Constructor"]?["name"]); return new Art.TowerRow(name, color, Points(x?["points"])); }).ToList());
    }

    private static string Tla(JsonNode? driver) =>
        (string?)driver?["code"] ?? ((string?)driver?["familyName"] is { Length: >= 3 } f ? f[..3].ToUpperInvariant() : "?");

    private static string Points(JsonNode? n) =>
        double.TryParse(n?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v.ToString("0.#", CultureInfo.InvariantCulture) : "";

    /// <summary>As it would stand with the order on track now, or null outside a race.</summary>
    public static List<Art.TowerRow>? AsItStands(JsonObject? timing, bool teams)
    {
        if ((string?)timing?["SessionInfo"]?["Type"] != "Race") return null;
        if (timing["ChampionshipPrediction"]?[teams ? "Teams" : "Drivers"] is not JsonObject all) return null;
        var rows = all.Select(kv => (kv.Key, V: kv.Value))
            .Select(x => (x.Key, x.V, Pos: int.TryParse(x.V?["PredictedPosition"]?.ToString(), out var p) ? p : 99))
            .Where(x => x.Pos <= 3).OrderBy(x => x.Pos)
            .Select(x =>
            {
                var points = Points(x.V?["PredictedPoints"]);
                if (teams) { var (name, color) = Team((string?)x.V?["TeamName"] ?? x.Key); return new Art.TowerRow(name, color, points); }
                var who = timing["DriverList"]?[x.Key];
                return new Art.TowerRow((string?)who?["Tla"] ?? "#" + x.Key, Top3.Color((string?)who?["TeamColour"]), points);
            }).ToList();
        return rows.Count == 3 ? rows : null;
    }

    /// <summary>Three letters and the colour of a team, by a part of its name.</summary>
    public static (string Short, string Color) Team(string? name)
    {
        var n = name ?? "";
        bool Has(string s) => n.Contains(s, StringComparison.OrdinalIgnoreCase);
        return Has("McLaren") ? ("MCL", "#ff8000") : Has("Ferrari") ? ("FER", "#e8002d") : Has("Mercedes") ? ("MER", "#27f4d2")
            : Has("Racing Bulls") || Has("RB F1") ? ("RB", "#6692ff") : Has("Red Bull") ? ("RBR", "#4781d7") : Has("Aston") ? ("AMR", "#229971")
            : Has("Alpine") ? ("ALP", "#00a1e8") : Has("Williams") ? ("WIL", "#1868db") : Has("Haas") ? ("HAA", "#9c9fa2")
            : Has("Audi") || Has("Sauber") ? ("AUD", "#f50537") : Has("Cadillac") ? ("CAD", "#c0c4cc")
            : (n.Length >= 3 ? n[..3].ToUpperInvariant() : n, "#a9adb8");
    }
}
