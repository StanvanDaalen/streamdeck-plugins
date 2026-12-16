using System.Collections.Concurrent;
using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// Football matches ("Chelsea v Liverpool", "Ajax - PSV"): the two clubs' badges as the dial's picture. A club of the
/// big leagues or a national team is found in <see cref="TeamCatalog"/> (ESPN's logos); other clubs are
/// looked up on TheSportsDB, a free public sports database without an account: only the club's name is sent. Both
/// names must be known football clubs, so "Series - Episode" titles never turn into a match. Badges and answers
/// (also "not a club") are kept on disk, so each club is asked once.
/// </summary>
public static class Matches
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly string Dir = Path.Combine(SettingsStore.Dir, "teams");
    private static readonly string IndexFile = Path.Combine(Dir, "teams.json");
    private static readonly ConcurrentDictionary<string, Task<string?>> Teams = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<EpisodeArt.Art?>> Pictures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);
    private static Dictionary<string, string>? _index; // club name as written -> badge file name, or "" for "not a club"

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("StreamDeck-VolumeLauncher/3.11");
        return http;
    }

    // Short names services and fans use, as the database knows the club.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Man Utd"] = "Manchester United", ["Man United"] = "Manchester United", ["Man U"] = "Manchester United",
        ["Man City"] = "Manchester City", ["Spurs"] = "Tottenham Hotspur", ["Tottenham"] = "Tottenham Hotspur",
        ["Wolves"] = "Wolverhampton Wanderers", ["Newcastle"] = "Newcastle United", ["West Ham"] = "West Ham United",
        ["Brighton"] = "Brighton and Hove Albion", ["Nottm Forest"] = "Nottingham Forest", ["Forest"] = "Nottingham Forest",
        ["Leeds"] = "Leeds United", ["Leicester"] = "Leicester City", ["Sheff Utd"] = "Sheffield United",
        ["PSG"] = "Paris SG", ["Paris Saint-Germain"] = "Paris SG", ["Paris Saint Germain"] = "Paris SG",
        ["Bayern"] = "Bayern Munich", ["Bayern München"] = "Bayern Munich", ["FC Bayern"] = "Bayern Munich",
        ["Dortmund"] = "Borussia Dortmund", ["BVB"] = "Borussia Dortmund", ["Gladbach"] = "Borussia Mönchengladbach",
        ["Leverkusen"] = "Bayer Leverkusen", ["Inter"] = "Inter Milan", ["Internazionale"] = "Inter Milan",
        ["Milan"] = "AC Milan", ["Juve"] = "Juventus", ["Atlético"] = "Atletico Madrid", ["Atlético Madrid"] = "Atletico Madrid",
        ["Atleti"] = "Atletico Madrid", ["Barça"] = "Barcelona", ["Barca"] = "Barcelona",
        ["AZ"] = "AZ Alkmaar", ["PSV"] = "PSV Eindhoven", ["NEC"] = "NEC Nijmegen", ["Sparta"] = "Sparta Rotterdam",
        ["Twente"] = "FC Twente", ["Utrecht"] = "FC Utrecht", ["Groningen"] = "FC Groningen", ["GAE"] = "Go Ahead Eagles",
        ["Heerenveen"] = "SC Heerenveen", ["Volendam"] = "FC Volendam", ["Sittard"] = "Fortuna Sittard",
    };

    // "A v B", "A vs. B", "A versus B", "A tegen B" — or "A - B" (only believed when both turn out to be clubs).
    private static readonly Regex Versus = new(@"^(?<a>.+?)\s+(?:v|vs\.?|versus|tegen)\s+(?<b>.+)$", RegexOptions.IgnoreCase);
    private static readonly Regex Dash = new(@"^(?<a>.+?)\s+[-–—]\s+(?<b>.+)$");
    private static readonly Regex Separators = new(@"\s+[|·•:]\s+|\s*\|\s*|:\s+");
    private static readonly Regex BrowserSuffix = new(@"\s+[-–—]\s+(?:Google Chrome|Microsoft\s?Edge|Brave|Opera|Vivaldi|Mozilla Firefox|Firefox)(?:\s+[-–—]\s+.*)?$", RegexOptions.IgnoreCase);

    // Football programmes that name no clubs, only the competition ("NOS WK-kwalificatie Voetbal"): the broadcaster
    // tells which national team plays. The match is then the one of that team live now on ESPN's scoreboard.
    private static readonly (Regex Broadcaster, string Team)[] NationalBroadcasters =
    {
        (new(@"\b(NOS|NPO\s?[123]?|Oranje|Leeuwinnen)\b", RegexOptions.IgnoreCase), "Netherlands"),
        (new(@"\b(Sporza|VRT|E[ée]n|Rode Duivels|Red Flames)\b", RegexOptions.IgnoreCase), "Belgium"),
    };
    private static readonly Regex FootballWords = new(@"voetbal|football|soccer|fu(ss|ß)ball|kwalificatie|qualifi|interland|nations league|\b(WK|EK|WC|EURO)\b|oranje|leeuwinnen", RegexOptions.IgnoreCase);

    /// <summary>
    /// For a football programme that names no clubs: the national team's match live now (or about to start), home
    /// first, as ESPN names the teams. Null when the text is no such programme or no such match is on.
    /// </summary>
    public static (string Home, string Away)? NationalMatch(params string?[] texts)
    {
        var all = string.Join(" | ", texts.Where(t => !string.IsNullOrWhiteSpace(t)));
        if (!FootballWords.IsMatch(all)) return null;
        foreach (var (broadcaster, team) in NationalBroadcasters)
        {
            if (!broadcaster.IsMatch(all)) continue;
            lock (BoardLock)
            {
                Refresh();
                var now = DateTime.UtcNow;
                foreach (var g in _board.Games.Values)
                {
                    if (!IsTeam(g.HomeNames, team) && !IsTeam(g.AwayNames, team)) continue;
                    if (g.State == "in" || g.State == "pre" && g.Kickoff > now && g.Kickoff - now < TimeSpan.FromMinutes(30)
                        || g.State == "post" && now - g.Kickoff < TimeSpan.FromHours(2.5))
                        return (g.HomeNames.Split('\u0001')[0], g.AwayNames.Split('\u0001')[0]);
                }
            }
        }
        return null;
    }

    // Competitions a programme can be named after, as ESPN's league codes (TeamCatalog.Team.League).
    private static readonly (Regex Name, string League)[] Competitions =
    {
        (new(@"\beredivisie\b", RegexOptions.IgnoreCase), "ned.1"),
        (new(@"keuken\s*kampioen\s*divisie|\beerste\s*divisie\b", RegexOptions.IgnoreCase), "ned.2"),
        (new(@"\bpremier\s*league\b", RegexOptions.IgnoreCase), "eng.1"),
        (new(@"\bla\s*liga\b|\blaliga\b", RegexOptions.IgnoreCase), "esp.1"),
        (new(@"(?<!2\.\s*)\bbundesliga\b", RegexOptions.IgnoreCase), "ger.1"),
        (new(@"\bserie\s*a\b", RegexOptions.IgnoreCase), "ita.1"),
        (new(@"\bligue\s*1\b", RegexOptions.IgnoreCase), "fra.1"),
        (new(@"\bjupiler\s*pro\s*league\b", RegexOptions.IgnoreCase), "bel.1"),
    };

    /// <summary>
    /// For a programme named only after its competition ("VriendenLoterij Eredivisie 26-27" on Odido, ESPN): the one
    /// match of that league live now (or about to start), home first, as ESPN names the clubs. Null when the text names
    /// no such competition, or when several of its matches are on at once (then it cannot tell which one you watch).
    /// </summary>
    public static (string Home, string Away)? LeagueMatch(params string?[] texts)
    {
        var all = string.Join(" | ", texts.Where(t => !string.IsNullOrWhiteSpace(t)));
        var league = Competitions.FirstOrDefault(c => c.Name.IsMatch(all)).League;
        if (league == null) return null;
        bool InLeague(string names) => names.Split('\u0001').Any(n => n.Length > 1 && TeamCatalog.Find(n)?.League == league);
        var found = new List<(string, string)>();
        lock (BoardLock)
        {
            Refresh();
            var now = DateTime.UtcNow;
            foreach (var g in _board.Games.Values)
            {
                if (!(g.State == "in" || g.State == "pre" && g.Kickoff > now && g.Kickoff - now < TimeSpan.FromMinutes(30))) continue;
                if (InLeague(g.HomeNames) && InLeague(g.AwayNames))
                    found.Add((Short(g.HomeNames), Short(g.AwayNames)));
            }
        }
        return found.Count == 1 ? found[0] : null;
    }

    // ESPN's short name, as TV writes the club ("Ajax", not "Ajax Amsterdam"); its full name when it has none. When the
    // abbreviation is a word of that name it is the club's name itself: "AZ Alkmaar" is AZ, "PEC Zwolle" PEC.
    private static string Short(string names)
    {
        var n = names.Split('\u0001');
        var name = n.Length > 1 && n[1].Length > 1 ? n[1] : n[0];
        var abbreviation = n.Length > 3 ? n[3] : "";
        return abbreviation.Length > 1 && name.Split(' ').Length > 1 && name.Split(' ').Contains(abbreviation, StringComparer.OrdinalIgnoreCase)
            ? name.Split(' ').First(w => w.Equals(abbreviation, StringComparison.OrdinalIgnoreCase)) : name;
    }

    /// <summary>
    /// The clubs as ESPN writes them short ("Ajax", "Cambuur"), in the order given, so a match reads the same whichever
    /// service names it. Unchanged when ESPN does not have the match.
    /// </summary>
    public static (string Home, string Away) ShortNames(string home, string away)
    {
        lock (BoardLock)
            foreach (var g in _board.Games.Values)
            {
                // The shorter of the two: the service's "Inter" stays, its "SC Cambuur" becomes ESPN's "Cambuur".
                static string Shorter(string given, string espn) => espn.Length < given.Length ? espn : given;
                if (IsTeam(g.HomeNames, home) && IsTeam(g.AwayNames, away)) return (Shorter(home, Short(g.HomeNames)), Shorter(away, Short(g.AwayNames)));
                if (IsTeam(g.HomeNames, away) && IsTeam(g.AwayNames, home)) return (Shorter(home, Short(g.AwayNames)), Shorter(away, Short(g.HomeNames)));
            }
        return (home, away);
    }

    private static void Refresh()
    {
        if (DateTime.UtcNow - _board.At > TimeSpan.FromSeconds(15) && DateTime.UtcNow >= _boardRetryAt && _boardLoading is not { IsCompleted: false })
            _boardLoading = Task.Run(LoadBoard);
    }

    /// <summary>The two clubs a title names, home first, or null. Only the text is read; nothing is looked up.</summary>
    public static (string Home, string Away)? Parse(params string?[] texts)
    {
        (string, string)? dashed = null;
        foreach (var text in texts)
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            // A window or tab title ends in the browser's name: "Odido - Google Chrome" names no match.
            var bare = BrowserSuffix.Replace(text, "");
            foreach (var part in Separators.Split(bare))
            {
                // "Premier League - Chelsea v Liverpool": the dash then only separates the competition.
                foreach (var piece in part.Split(new[] { " - ", " – ", " — " }, StringSplitOptions.RemoveEmptyEntries).Append(part))
                    if (Versus.Match(piece.Trim()) is { Success: true } v && Clean(v.Groups["a"].Value) is { Length: > 1 } a
                        && Clean(v.Groups["b"].Value) is { Length: > 1 } b)
                        return (a, b);
                if (dashed == null && Dash.Match(part.Trim()) is { Success: true } d
                    && Clean(d.Groups["a"].Value) is { Length: > 1 } da && Clean(d.Groups["b"].Value) is { Length: > 1 } db
                    && !db.Contains(" - ") && !Regex.IsMatch(da + " " + db, @"\d{2}"))
                    dashed = (da, db);
            }
        }
        return dashed;
    }

    // Scores, "live", kick-off times and brackets around a club's name.
    private static string Clean(string name)
    {
        name = Regex.Replace(name, @"\((?:live|replay|herhaling|samenvatting|highlights)[^)]*\)", "", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\b(?:live|replay|herhaling|samenvatting|highlights|full match)\b.*$", "", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"^\s*\d+\s*[-–:]\s*\d+\s*|\s*\d+\s*[-–:]\s*\d+\s*$|\s+\d+$|^\d+\s+", "");
        name = Regex.Replace(name, @"\s+(?:kijken|bekijken|live kijken)$|^(?:watch|kijk|bekijk)\s+", "", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\s+[-–—]\s+(?:Google Chrome|Microsoft\s?Edge|Brave|Opera|Vivaldi)$", "");
        // A name written with dots between its letters is the same club: "N.E.C." (Ziggo GO) is NEC.
        name = Regex.Replace(name.Trim(), @"^(?:\p{L}\.){2,}\p{L}?\.?$", g => g.Value.Replace(".", ""));
        name = name.Trim(' ', '-', '–', '|', ',', '.', '!');
        return name.Length > 40 || name.Split(' ').Length > 5 ? "" : name;
    }

    // ---------- The score, from ESPN's public scoreboard (no account; nothing about you is sent) ----------

    private static (DateTime At, Dictionary<string, (string HomeNames, string AwayNames, string State, string Home, string Away, DateTime Kickoff, bool Settled)> Games) _board = (DateTime.MinValue, new());
    private static Task? _boardLoading;
    // After a failed request (ESPN refused, no connection) the next one waits longer each time, up to 10 minutes,
    // instead of being sent again every second; the log names a failure once, not on every try.
    private static DateTime _boardRetryAt = DateTime.MinValue;
    private static int _boardFailures;
    private static string? _boardLastError;

    /// <summary>Reads the scoreboard again at the next chance, without waiting for the pause after failures.</summary>
    public static void RetryNow()
    {
        lock (BoardLock) { _boardRetryAt = DateTime.MinValue; _board = (DateTime.MinValue, _board.Games); }
    }

    private static void BoardFailed(string error)
    {
        lock (BoardLock)
        {
            _boardFailures++;
            var wait = TimeSpan.FromSeconds(Math.Min(600, 15 * Math.Pow(2, _boardFailures - 1)));
            _boardRetryAt = DateTime.UtcNow + wait;
            if (error != _boardLastError) SettingsStore.Log($"scoreboard: {error} (tried again in {wait.TotalSeconds:0} s, longer each time)");
            _boardLastError = error;
        }
    }
    private static readonly object BoardLock = new();

    /// <summary>
    /// The score with the clubs in the title's order ("1-0"), or the kick-off time before the match starts ("20:00").
    /// Null while unknown (not found, or not fetched yet). Refreshed every 15 seconds while asked.
    /// </summary>
    // A stream runs behind the pitch: the score is shown as it was this long ago, so a goal is not on the dial before
    // it is on your screen.
    private static readonly TimeSpan ScoreDelay = TimeSpan.FromSeconds(60);

    // Per game: its score as seen over the last few minutes (each change, with when it was seen).
    private static readonly Dictionary<string, List<(DateTime At, string State, string Home, string Away)>> History = new();

    public static string? Score(string home, string away)
    {
        lock (BoardLock)
        {
            Refresh();
            foreach (var (id, g) in _board.Games)
            {
                bool straight = IsTeam(g.HomeNames, home) && IsTeam(g.AwayNames, away);
                if (!straight && !(IsTeam(g.HomeNames, away) && IsTeam(g.AwayNames, home))) continue;
                if (g.State == "pre") return g.Kickoff == default ? null : g.Kickoff.ToLocalTime().ToString("HH:mm");
                // Nothing shown until the score of a minute ago is known (just after the plugin started).
                // The score of a minute ago, once that is known; before then (just after the plugin started, or the
                // match was just found) the score now, when its last goal was long enough ago to have been seen.
                var (h, a) = History.GetValueOrDefault(id)?.LastOrDefault(x => x.At <= DateTime.UtcNow - ScoreDelay) is { At.Ticks: > 0 } then
                    ? then.State == "pre" ? (null, null) : (then.Home, then.Away)
                    : g.Settled ? (g.Home, g.Away) : (null, null);
                if (h == null || a == null) return null;
                return straight ? $"{h}-{a}" : $"{a}-{h}";
            }
            return null;
        }
    }

    /// <summary>
    /// The match is still being played after its planned slot: live on ESPN (extra time, penalties) and kicked off over
    /// 90 minutes ago, or just ended (the stream runs a little behind). A channel switched during the match itself
    /// is never mistaken for it.
    /// </summary>
    public static bool Overrunning(string home, string away)
    {
        lock (BoardLock)
        {
            Refresh();
            var now = DateTime.UtcNow;
            foreach (var (id, g) in _board.Games)
            {
                if (!(IsTeam(g.HomeNames, home) && IsTeam(g.AwayNames, away)) && !(IsTeam(g.HomeNames, away) && IsTeam(g.AwayNames, home))) continue;
                if (g.Kickoff == default || now - g.Kickoff < TimeSpan.FromMinutes(90)) return false;
                if (g.State == "in") return true;
                return g.State == "post" && History.GetValueOrDefault(id)?.LastOrDefault() is { State: "post" } ended
                    && now - ended.At < ScoreDelay + TimeSpan.FromMinutes(2);
            }
            return false;
        }
    }

    /// <summary>
    /// The match that ran over into the programme a TV guide names now ("ESPN 2|21:55": started at 21:55), when you only
    /// tuned in after the guide moved on: live on ESPN, kicked off one and a half to two and a half hours before that
    /// programme began, and that programme began at most 45 minutes ago. On an ESPN channel only a match with a Dutch club
    /// counts, on another channel only one without; several such matches, none.
    /// </summary>
    public static (string Home, string Away)? RanOverInto(string guide)
    {
        var parts = guide.Split('|');
        if (parts.Length < 2 || !TimeSpan.TryParse(parts[1], out var startTime)) return null;
        var now = DateTime.Now;
        var start = now.Date + startTime;
        if (start > now + TimeSpan.FromHours(1)) start -= TimeSpan.FromDays(1);
        if (now - start > TimeSpan.FromMinutes(45) || start > now + TimeSpan.FromMinutes(5)) return null;
        var startUtc = start.ToUniversalTime();
        List<(string Home, string Away)> found = new();
        lock (BoardLock)
        {
            Refresh();
            foreach (var g in _board.Games.Values)
            {
                if (g.State != "in" || g.Kickoff == default) continue;
                var before = startUtc - g.Kickoff;
                if (before >= TimeSpan.FromMinutes(90) && before <= TimeSpan.FromMinutes(150))
                    found.Add((g.HomeNames.Split('\u0001')[0], g.AwayNames.Split('\u0001')[0]));
            }
        }
        // The channel tells which: ESPN shows the Eredivisie in the Netherlands, other channels other leagues.
        {
            bool espn = parts[0].Contains("ESPN", StringComparison.OrdinalIgnoreCase);
            bool Dutch(string n) => TeamCatalog.Find(n)?.League?.StartsWith("ned.") == true;
            found = found.Where(m => (Dutch(m.Home) || Dutch(m.Away)) == espn).ToList();
        }
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>For the score check: when the scoreboard was read, its last error, and how ESPN lists the match.</summary>
    public static string BoardState((string Home, string Away)? match)
    {
        lock (BoardLock)
        {
            var parts = new List<string>();
            if (_board.At == DateTime.MinValue) parts.Add("not read yet");
            else if (_board.Games.Count == 0 && _boardLastError != null) parts.Add("never read since the plugin started");
            else parts.Add($"read {(int)(DateTime.UtcNow - _board.At).TotalSeconds} s ago, {_board.Games.Count} matches");
            if (_boardLastError != null)
                parts.Add($"last error {_boardLastError} ({_boardFailures}×), next try in {Math.Max(0, (int)(_boardRetryAt - DateTime.UtcNow).TotalSeconds)} s");
            if (match is { } m && _board.Games.Count > 0)
            {
                var g = _board.Games.Values.FirstOrDefault(g =>
                    IsTeam(g.HomeNames, m.Home) && IsTeam(g.AwayNames, m.Away) || IsTeam(g.HomeNames, m.Away) && IsTeam(g.AwayNames, m.Home));
                parts.Add(g.HomeNames == null
                    ? $"{m.Home} v {m.Away} is not on ESPN's list of today (no score for it)"
                    : $"ESPN: {g.HomeNames.Split('\u0001')[0]} {g.Home}-{g.Away} {g.AwayNames.Split('\u0001')[0]} ({g.State switch { "pre" => "not started", "in" => "playing", "post" => "ended", _ => g.State }})");
            }
            return string.Join("; ", parts);
        }
    }

    private static bool IsTeam(string espnNames, string name)
    {
        var asked = Norm(Aliases.GetValueOrDefault(name, name));
        var names = espnNames.Split('\u0001');
        if (names.Select(Norm).Any(x => x.Length > 1 && (x == asked || x.Length >= 4 && asked.Length >= 4 && (x.Contains(asked) || asked.Contains(x)))))
            return true;
        // "Spanje" or "RC Celta" is ESPN's "Spain" or "Celta Vigo": the same team in the catalogue.
        return TeamCatalog.Find(name) is { } team && names.Any(n => n.Length > 1 && team.Names.Contains(n, StringComparer.OrdinalIgnoreCase));
    }

    private static async Task LoadBoard()
    {
        try
        {
            using var response = await Espn.GetAsync(Http, "/apis/site/v2/sports/soccer/all/scoreboard?limit=500");
            if (!response.IsSuccessStatusCode) { BoardFailed(((int)response.StatusCode).ToString()); return; }
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var games = new Dictionary<string, (string, string, string, string, string, DateTime, bool)>();
            if (doc.RootElement.TryGetProperty("events", out var events))
                foreach (var e in events.EnumerateArray())
                {
                    try
                    {
                        var competitors = e.GetProperty("competitions")[0].GetProperty("competitors").EnumerateArray().ToList();
                        if (competitors.Count != 2) continue;
                        var homeC = competitors.FirstOrDefault(c => Text(c, "homeAway") == "home");
                        if (homeC.ValueKind != JsonValueKind.Object) homeC = competitors[0];
                        var awayC = competitors[competitors[0].Equals(homeC) ? 1 : 0];
                        string Names(JsonElement c)
                        {
                            var t = c.GetProperty("team");
                            return string.Join('\u0001', Text(t, "displayName"), Text(t, "shortDisplayName"), Text(t, "name"), Text(t, "abbreviation"));
                        }
                        DateTime.TryParse(Text(e, "date"), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var kickoff);
                        var state = Text(e.GetProperty("status").GetProperty("type"), "state");
                        // Settled: no goal in the last three minutes of play, so the score now spoils nothing on a stream
                        // that runs a little behind.
                        double clock = e.GetProperty("status").TryGetProperty("clock", out var cv) && cv.ValueKind == JsonValueKind.Number ? cv.GetDouble() : 0;
                        double lastGoal = -1;
                        if (e.GetProperty("competitions")[0].TryGetProperty("details", out var details))
                            foreach (var d in details.EnumerateArray())
                                if (d.TryGetProperty("scoringPlay", out var sp) && sp.ValueKind == JsonValueKind.True
                                    && d.TryGetProperty("clock", out var dc) && dc.TryGetProperty("value", out var dv) && dv.ValueKind == JsonValueKind.Number)
                                    lastGoal = Math.Max(lastGoal, dv.GetDouble());
                        bool settled = state is "in" or "post" && clock > 0 && clock - Math.Max(lastGoal, 0) >= 180;
                        games[Text(e, "id")] = (Names(homeC), Names(awayC), state, Text(homeC, "score"), Text(awayC, "score"), kickoff, settled);
                    }
                    catch { }
                }
            lock (BoardLock)
            {
                var now = DateTime.UtcNow;
                _board = (now, games);
                if (_boardLastError != null) SettingsStore.Log("scoreboard: works again");
                _boardFailures = 0; _boardLastError = null;
                foreach (var (id, g) in games)
                {
                    if (g.Item3 == "pre" && !History.ContainsKey(id)) continue;
                    if (!History.TryGetValue(id, out var list)) History[id] = list = new();
                    if (list.Count == 0 || list[^1].State != g.Item3 || list[^1].Home != g.Item4 || list[^1].Away != g.Item5)
                        list.Add((now, g.Item3, g.Item4, g.Item5));
                    // Keep what is needed to look one delay back: the last change before it, and everything after.
                    while (list.Count > 1 && list[1].At <= now - ScoreDelay - TimeSpan.FromMinutes(1)) list.RemoveAt(0);
                }
            }
        }
        catch (Exception e)
        {
            BoardFailed(e.Message);
        }
    }

    /// <summary>The match picture when it is ready; otherwise starts looking it up and returns null for now.</summary>
    public static EpisodeArt.Art? TryGet(string home, string away)
    {
        var task = Pictures.GetOrAdd(home + "\u0001" + away, _ => Task.Run(() => Load(home, away)));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    private static async Task<EpisodeArt.Art?> Load(string home, string away)
    {
        var a = await Badge(home);
        var b = a == null ? null : await Badge(away);
        if (a == null || b == null)
        {
            // Asked again later when a lookup failed (no connection, too many questions), not when a name is no club.
            if (!Known(home) || !Known(away))
                _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => Pictures.TryRemove(home + "\u0001" + away, out var _));
            return null;
        }
        try
        {
            using var homeBadge = new Bitmap(new MemoryStream(await File.ReadAllBytesAsync(a)));
            using var awayBadge = new Bitmap(new MemoryStream(await File.ReadAllBytesAsync(b)));
            var (cover, backdrop, dim) = MediaControl.RenderMatch(homeBadge, awayBadge);
            return cover == null ? null : new EpisodeArt.Art(cover, backdrop, dim);
        }
        catch (Exception e) { SettingsStore.Log("match art: " + e.Message); return null; }
    }

    private static bool Known(string name)
    {
        lock (IndexLock) return LoadIndex().ContainsKey(name);
    }

    private static readonly object IndexLock = new();

    private static Dictionary<string, string> LoadIndex()
    {
        if (_index != null) return _index;
        try { _index = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(IndexFile)); } catch { }
        return _index = new Dictionary<string, string>(_index ?? new(), StringComparer.OrdinalIgnoreCase);
    }

    private static void Remember(string name, string file)
    {
        lock (IndexLock)
        {
            LoadIndex()[name] = file;
            try { Directory.CreateDirectory(Dir); File.WriteAllText(IndexFile, JsonSerializer.Serialize(_index)); }
            catch (Exception e) { SettingsStore.Log("teams: " + e.Message); }
        }
    }

    private static readonly ConcurrentDictionary<string, string?> Colors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The club's colour, taken from its badge (the most common strong colour in it), made light enough to read on a
    /// black dial (Chelsea's dark blue becomes a clear blue). Null when the badge is not there yet or has no colour.
    /// </summary>
    public static string? TeamColor(string name)
    {
        // The club's official colour (TheSportsDB) when known; clubs looked up before this was kept are asked once.
        lock (IndexLock)
        {
            if (LoadColors().TryGetValue(name, out var official))
                return official.Length > 0 && TryColor(official) is { } oc ? Readable(oc) : FromBadge(name);
        }
        if (Known(name) && ColorAsked.TryAdd(name, true)) _ = Task.Run(() => AskColor(name));
        return FromBadge(name);
    }

    /// <summary>
    /// Both clubs' colours for this match, home first: the main colour of the kit each wears today (ESPN: AZ in its red
    /// home kit, PSV in its blue away kit), else the club's own colour. Two colours that look alike would read as one
    /// team, so then the away club is written in white.
    /// </summary>
    public static (string? Home, string? Away) MatchColors(string home, string away)
    {
        var (kitHome, kitAway) = Kits(home, away);
        var h = kitHome ?? TeamColor(home);
        var a = kitAway ?? TeamColor(away);
        if (h != null && a != null && Alike(h, a)) a = "#FFFFFF";
        return (h, a);
    }

    // Per ESPN game: the kits' colours ("#rrggbb", home club first), null while being fetched or when ESPN has none.
    private static readonly ConcurrentDictionary<string, Task<(string? Home, string? Away)>> KitsByGame = new();

    private static (string? Home, string? Away) Kits(string home, string away)
    {
        string? id = null;
        bool straight = true;
        lock (BoardLock)
            foreach (var (gid, g) in _board.Games)
            {
                if (IsTeam(g.HomeNames, home) && IsTeam(g.AwayNames, away)) { id = gid; break; }
                if (IsTeam(g.HomeNames, away) && IsTeam(g.AwayNames, home)) { id = gid; straight = false; break; }
            }
        if (id == null) return (null, null);
        var task = KitsByGame.GetOrAdd(id, gid => Task.Run(() => LoadKits(gid)));
        if (!task.IsCompletedSuccessfully) return (null, null);
        var (espnHome, espnAway) = task.Result;
        return straight ? (espnHome, espnAway) : (espnAway, espnHome);
    }

    private static async Task<(string?, string?)> LoadKits(string id)
    {
        try
        {
            using var response = await Espn.GetAsync(Http, "/apis/site/v2/sports/soccer/all/summary?event=" + Uri.EscapeDataString(id));
            if (!response.IsSuccessStatusCode) throw new HttpRequestException(((int)response.StatusCode).ToString());
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            string? home = null, away = null;
            if (doc.RootElement.TryGetProperty("rosters", out var rosters))
                foreach (var r in rosters.EnumerateArray())
                {
                    if (!r.TryGetProperty("uniform", out var u) || TryColor("#" + Text(u, "color")) is not { } c) continue;
                    if (Text(r, "homeAway") == "home") home = Readable(c); else away = Readable(c);
                }
            return (home, away);
        }
        catch (Exception e)
        {
            SettingsStore.Log("kits: " + e.Message);
            _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => KitsByGame.TryRemove(id, out var _));
            return (null, null);
        }
    }

    // Two colours a glance cannot tell apart on the dial (AZ's red and PSV's red).
    private static bool Alike(string a, string b)
    {
        if (TryColor(a) is not { } x || TryColor(b) is not { } y) return false;
        double rm = (x.R + y.R) / 2.0, dr = x.R - y.R, dg = x.G - y.G, db = x.B - y.B;
        return Math.Sqrt((2 + rm / 256) * dr * dr + 4 * dg * dg + (2 + (255 - rm) / 256) * db * db) < 120;
    }

    private static readonly ConcurrentDictionary<string, bool> ColorAsked = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string ColorFile = Path.Combine(Dir, "colors.json");
    private static Dictionary<string, string>? _colors; // club name as written -> "#rrggbb", or "" when it has none

    private static Dictionary<string, string> LoadColors()
    {
        if (_colors != null) return _colors;
        try { _colors = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ColorFile)); } catch { }
        return _colors = new Dictionary<string, string>(_colors ?? new(), StringComparer.OrdinalIgnoreCase);
    }

    private static void RememberColor(string name, string color)
    {
        lock (IndexLock)
        {
            LoadColors()[name] = color;
            try { Directory.CreateDirectory(Dir); File.WriteAllText(ColorFile, JsonSerializer.Serialize(_colors)); }
            catch (Exception e) { SettingsStore.Log("team colours: " + e.Message); }
        }
    }

    // The first of the club's colours that is a colour at all (not white, black or grey).
    private static string Official(JsonElement team) =>
        new[] { "strColour1", "strColour2", "strColour3" }.Select(k => Text(team, k))
            .FirstOrDefault(c => TryColor(c) is { } col && col.GetSaturation() > 0.25 && col.GetBrightness() is > 0.08f and < 0.95f) ?? "";

    private static Color? TryColor(string hex)
    {
        try { return hex.Length is 7 && hex[0] == '#' ? ColorTranslator.FromHtml(hex) : null; } catch { return null; }
    }

    private static async Task AskColor(string name)
    {
        await OneAtATime.WaitAsync();
        try
        {
            var query = Aliases.GetValueOrDefault(name, name);
            using var response = await Http.GetAsync("https://www.thesportsdb.com/api/v1/json/123/searchteams.php?t=" + Uri.EscapeDataString(query));
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode || !body.TrimStart().StartsWith('{')) { ColorAsked.TryRemove(name, out _); return; }
            using var doc = JsonDocument.Parse(body);
            RememberColor(name, Pick(doc.RootElement, query, name) is { } team ? Official(team) : "");
        }
        catch (Exception e) { SettingsStore.Log("team colours: " + e.Message); ColorAsked.TryRemove(name, out _); }
        finally { _ = Task.Delay(TimeSpan.FromSeconds(2.5)).ContinueWith(_ => OneAtATime.Release()); }
    }

    // Fallback: the most common strong colour in the badge.
    private static string? FromBadge(string name)
    {
        if (Colors.TryGetValue(name, out var known)) return known;
        string? file;
        lock (IndexLock) file = LoadIndex().GetValueOrDefault(name);
        if (string.IsNullOrEmpty(file) || !File.Exists(Path.Combine(Dir, file))) return null; // asked again later
        string? color = null;
        try
        {
            using var bitmap = new Bitmap(new MemoryStream(File.ReadAllBytes(Path.Combine(Dir, file))));
            var buckets = new Dictionary<int, (int Count, double R, double G, double B)>();
            int step = Math.Max(1, Math.Min(bitmap.Width, bitmap.Height) / 48);
            for (int y = 0; y < bitmap.Height; y += step)
                for (int x = 0; x < bitmap.Width; x += step)
                {
                    var c = bitmap.GetPixel(x, y);
                    if (c.A < 200 || c.GetSaturation() < 0.35 || c.GetBrightness() < 0.12 || c.GetBrightness() > 0.92) continue;
                    int hue = (int)(c.GetHue() / 20); // eighteen hue groups
                    var b = buckets.GetValueOrDefault(hue);
                    buckets[hue] = (b.Count + 1, b.R + c.R, b.G + c.G, b.B + c.B);
                }
            if (buckets.Count > 0)
            {
                var (count, r, g, bl) = buckets.Values.MaxBy(b => b.Count);
                var avg = Color.FromArgb((int)(r / count), (int)(g / count), (int)(bl / count));
                color = Readable(avg);
            }
        }
        catch (Exception e) { SettingsStore.Log("team colour: " + e.Message); }
        Colors[name] = color;
        return color;
    }

    // Just light enough (HSL lightness) to read on black, so a dark club colour stays itself (Chelsea blue).
    private static string Readable(Color c)
    {
        double h = c.GetHue(), s = c.GetSaturation(), l = Math.Max(c.GetBrightness(), 0.40);
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        double Channel(double t)
        {
            t = (t % 1 + 1) % 1;
            return t < 1 / 6.0 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p;
        }
        int R = (int)Math.Round(Channel(h / 360 + 1 / 3.0) * 255), G = (int)Math.Round(Channel(h / 360) * 255), B = (int)Math.Round(Channel(h / 360 - 1 / 3.0) * 255);
        return $"#{R:X2}{G:X2}{B:X2}";
    }

    /// <summary>The club's badge file on disk, or null when the name is no football club (or it cannot be asked now).</summary>
    private static Task<string?> Badge(string name) => Teams.GetOrAdd(name, n => Task.Run(async () =>
    {
        string? known;
        lock (IndexLock) known = LoadIndex().GetValueOrDefault(n);
        if (known is { Length: > 0 } && File.Exists(Path.Combine(Dir, known))) return Path.Combine(Dir, known);
        // The catalogue of the big leagues and all national teams first: it knows "FC Barcelona" and "Celta de Vigo"
        // even when the name was once taken for no club.
        await TeamCatalog.WaitReady();
        string? result;
        if (TeamCatalog.Find(n) is { } team) result = await FromCatalog(n, team);
        else if (known == "" && TeamCatalog.Ready) return null; // no club, as found before
        else result = await Lookup(n);
        if (result == null) Teams.TryRemove(n, out _); // failed: ask again next time
        return result is { Length: > 0 } ? Path.Combine(Dir, result) : null;
    }));

    // A national team gets its federation's badge (TheSportsDB) and else its flag; a club gets its ESPN logo.
    private static async Task<string?> FromCatalog(string name, TeamCatalog.Team team)
    {
        if (team.Country && await Lookup(name, team.Name) is { Length: > 0 } crest) return crest;
        try
        {
            var file = "espn-" + team.Id + ".png";
            var path = Path.Combine(Dir, file);
            if (!File.Exists(path))
            {
                var bytes = await Http.GetByteArrayAsync(team.Logo);
                if (bytes.Length < 100) return null;
                Directory.CreateDirectory(Dir);
                await File.WriteAllBytesAsync(path, bytes);
            }
            Remember(name, file);
            var color = TryColor("#" + team.Color) is { } c && c.GetSaturation() > 0.25 && c.GetBrightness() is > 0.08f and < 0.95f ? "#" + team.Color : "";
            if (!team.Country) RememberColor(name, color);
            SettingsStore.Log($"teams: {name} -> {team.Name} (catalogue)");
            return file;
        }
        catch (Exception e) { SettingsStore.Log($"teams: {name}: {e.Message}"); return null; }
    }

    // Returns the badge's file name, "" when the name is no football club, null when the question failed.
    private static async Task<string?> Lookup(string name, string? query = null)
    {
        await OneAtATime.WaitAsync();
        try
        {
            query ??= Aliases.GetValueOrDefault(name, name);
            var url = "https://www.thesportsdb.com/api/v1/json/123/searchteams.php?t=" + Uri.EscapeDataString(query);
            using var response = await Http.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode || !body.TrimStart().StartsWith('{'))
            {
                SettingsStore.Log($"teams: {name} -> {(int)response.StatusCode}");
                return null;
            }
            using var doc = JsonDocument.Parse(body);
            var team = Pick(doc.RootElement, query, name);
            var badge = team is { } t ? Text(t, "strBadge") : "";
            if (badge.Length == 0) { Remember(name, ""); SettingsStore.Log($"teams: {name} is no football club"); return ""; }

            var file = Slug(Text(team!.Value, "strTeam")) + ".png";
            var path = Path.Combine(Dir, file);
            if (!File.Exists(path))
            {
                var bytes = await Http.GetByteArrayAsync(badge + "/small");
                if (bytes.Length < 100) bytes = await Http.GetByteArrayAsync(badge);
                Directory.CreateDirectory(Dir);
                await File.WriteAllBytesAsync(path, bytes);
            }
            Remember(name, file);
            RememberColor(name, Official(team.Value));
            SettingsStore.Log($"teams: {name} -> {Text(team.Value, "strTeam")}");
            return file;
        }
        catch (Exception e) { SettingsStore.Log("teams: " + e.Message); return null; }
        finally
        {
            // The free database answers about thirty questions a minute.
            _ = Task.Delay(TimeSpan.FromSeconds(2.5)).ContinueWith(_ => OneAtATime.Release());
        }
    }

    // A men's football club whose name (or other name) is the one asked: the database also answers near matches
    // ("Man Utd" gave a Finnish club "Mando Utd"), and other sports with the same name (Bayern's basketball team).
    private static JsonElement? Pick(JsonElement root, string query, string asked)
    {
        if (!root.TryGetProperty("teams", out var teams) || teams.ValueKind != JsonValueKind.Array) return null;
        var football = teams.EnumerateArray().Where(t => Text(t, "strSport") == "Soccer").ToList();
        bool Same(JsonElement t, string n) =>
            new[] { Text(t, "strTeam"), Text(t, "strTeamShort") }.Concat(Text(t, "strTeamAlternate").Split(','))
                .Any(x => x.Trim().Length > 0 && (Norm(x) == Norm(n) || Norm(x).Contains(Norm(n)) && Norm(n).Length >= 4));
        return football.Where(t => Same(t, query) || Same(t, asked))
            .OrderByDescending(t => Text(t, "strGender") == "Male")
            .Cast<JsonElement?>().FirstOrDefault();
    }

    // Lower case, without accents and without "FC", "AFC", … so "AFC Ajax" and "Ajax" are the same.
    private static string Norm(string s)
    {
        s = new string(s.Normalize(NormalizationForm.FormD).Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
            != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        s = Regex.Replace(s, @"\b(fc|afc|cf|sc|ac|sv|bv|vv|club|de)\b", " ");
        return Regex.Replace(s, @"[^a-z0-9]+", " ").Trim();
    }

    private static string Slug(string s) => Regex.Replace(Norm(s), @"\s+", "-") is { Length: > 0 } slug ? slug : "team";

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
}
