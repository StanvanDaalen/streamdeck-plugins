using System.Text.Json.Nodes;

namespace F1;

/// <summary>What a series' public timing feed says about the session on track right now.</summary>
public sealed record RaceData
{
    public bool Online { get; init; }
    /// <summary>A session of the chosen series is on (or just ended).</summary>
    public bool HasSession { get; init; }
    public string? SessionName { get; init; }
    public string? SessionShort { get; init; }
    public bool IsRace { get; init; }
    /// <summary>Time to go, "mm:ss" or "h:mm:ss".</summary>
    public string? Remaining { get; init; }
    public int? Lap { get; init; }
    public int? TotalLaps { get; init; }
    public string? Leader { get; init; }
    public string? Event { get; init; }
    /// <summary>Track status for the lights; null when the feed has none.</summary>
    public Flag? Flag { get; init; }
    /// <summary>The feed's own status text (for the log and the dial).</summary>
    public string? Status { get; init; }

    public string? LapShort => Lap is { } l ? TotalLaps is { } t && t > 0 ? $"{l}/{t}" : $"{l}" : null;

    public static readonly RaceData Offline = new();
}

/// <summary>Public timing feeds for the series that are not F1 (no login, read only).</summary>
public static class RaceFeeds
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static string? _lastMotoStatus, _lastIndyFlag;

    static RaceFeeds() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (StreamDeck plugin)");

    public static Task<RaceData> GetAsync(SeriesId s) => s switch
    {
        SeriesId.MotoGP => MotoAsync("MotoGP"),
        SeriesId.Moto2 => MotoAsync("Moto2"),
        SeriesId.IndyCar => IndyAsync(),
        _ => Task.FromResult(RaceData.Offline), // F2/F3: no public feed found (the FIA one needs a login)
    };

    // ------------------------------------------------------------ MotoGP / Moto2

    /// <summary>
    /// MotoGP's free "lite" live timing: the session on track for whichever class is out. Only the
    /// session state is given (no sector flags), so the lights can show the finish, not yellow flags.
    /// </summary>
    private static async Task<RaceData> MotoAsync(string category)
    {
        try
        {
            var d = JsonNode.Parse(await Http.GetStringAsync("https://api.motogp.pulselive.com/motogp/v1/timing-gateway/livetiming-lite"));
            var h = d?["head"];
            if (h == null) return RaceData.Offline;
            var cat = (string?)h["category"] ?? "";
            if (!cat.Equals(category, StringComparison.OrdinalIgnoreCase))
                return new RaceData { Online = true, Status = $"{cat} on track" };

            var status = (string?)h["session_status_id"] ?? "";
            if (status != _lastMotoStatus) { Store.Log($"motogp status: {status} ({(string?)h["session_status_name"]}) {(string?)h["session_name"]}"); _lastMotoStatus = status; }

            var riders = (h.Root["rider"] as JsonObject)?.Select(kv => kv.Value).OfType<JsonObject>().ToList() ?? new();
            var leader = riders.FirstOrDefault(r => (int?)r["pos"] == 1);
            int? lap = riders.Select(r => (int?)r["num_lap"]).Max();
            var shortName = (string?)h["session_shortname"] ?? "";
            bool race = shortName is "RAC" or "SPR";
            int remainingSec = int.TryParse((string?)h["remaining"], out var rs) ? rs : 0;

            return new RaceData
            {
                Online = true,
                HasSession = true,
                SessionName = (string?)h["session_name"],
                SessionShort = shortName switch { "RAC" => "Race", "SPR" => "Sprint", "WUP" => "Warm up", _ => shortName },
                IsRace = race,
                Remaining = remainingSec > 0 ? Clock(remainingSec) : null,
                Lap = lap,
                TotalLaps = (int?)h["num_laps"],
                Leader = (string?)leader?["rider_surname"],
                Event = (string?)h["event_shortname"],
                // F = finished. Other codes are logged first so they can be mapped once seen in a session.
                Flag = status == "F" ? F1.Flag.Chequered : F1.Flag.Green,
                Status = status,
            };
        }
        catch (Exception e) { Store.Log("motogp feed: " + e.Message); return RaceData.Offline; }
    }

    // ------------------------------------------------------------ IndyCar

    /// <summary>IndyCar's leaderboard feed: the current flag (green, yellow, red, white, checkered) and the order.</summary>
    private static async Task<RaceData> IndyAsync()
    {
        try
        {
            var raw = await Http.GetStringAsync("https://indycar.blob.core.windows.net/racecontrol/timingscoring-ris.json");
            // The file is JSONP-like: cut it down to the JSON object.
            int a = raw.IndexOf('{'), b = raw.LastIndexOf('}');
            if (a < 0 || b <= a) return RaceData.Offline;
            var t = JsonNode.Parse(raw[a..(b + 1)])?["timing_results"];
            var h = t?["heartbeat"];
            if (h == null) return RaceData.Offline;
            var flag = ((string?)h["currentFlag"] ?? "").ToUpperInvariant();
            if (flag != _lastIndyFlag) { Store.Log($"indycar vlag: {flag} ({(string?)h["SessionName"]})"); _lastIndyFlag = flag; }

            var items = (t?["Item"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
            var leader = items.FirstOrDefault(i => (int?)i["rank"] == 1);
            int? lap = int.TryParse((string?)leader?["laps"], out var l) ? l : null;
            var type = (string?)h["SessionType"] ?? "";
            bool cold = flag is "COLD" or "";
            return new RaceData
            {
                Online = true,
                HasSession = !cold,
                SessionName = (string?)h["SessionName"],
                SessionShort = type switch { "R" => "Race", "Q" => "Quali", "P" => "Practice", _ => (string?)h["SessionName"] },
                IsRace = type == "R",
                Remaining = (string?)h["overallTimeToGo"] is { Length: > 0 } ttg && ttg != "0:00" ? ttg : null,
                Lap = lap,
                TotalLaps = int.TryParse((string?)h["totalLaps"], out var tl) ? tl : null,
                Leader = (string?)leader?["lastName"],
                Event = (string?)h["eventName"],
                Flag = flag switch
                {
                    "GREEN" or "WHITE" => F1.Flag.Green,
                    "YELLOW" => F1.Flag.Yellow, // a full-course caution: yellow lights
                    "RED" => F1.Flag.Red,
                    "CHECKERED" or "CHEQUERED" => F1.Flag.Chequered,
                    _ => null,
                },
                Status = flag,
            };
        }
        catch (Exception e) { Store.Log("indycar feed: " + e.Message); return RaceData.Offline; }
    }

    private static string Clock(int seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
}
