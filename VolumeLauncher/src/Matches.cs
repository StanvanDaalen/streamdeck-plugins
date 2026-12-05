using System.Collections.Concurrent;
using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// Football matches ("Chelsea v Liverpool", "Ajax - PSV"): the two clubs' badges as the dial's picture. The clubs are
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

    /// <summary>The two clubs a title names, home first, or null. Only the text is read; nothing is looked up.</summary>
    public static (string Home, string Away)? Parse(params string?[] texts)
    {
        (string, string)? dashed = null;
        foreach (var text in texts)
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            foreach (var part in Separators.Split(text))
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
        name = name.Trim(' ', '-', '–', '|', ',', '.', '!');
        return name.Length > 40 || name.Split(' ').Length > 5 ? "" : name;
    }

    // ---------- Score and match clock, from ESPN's public scoreboard (no account; nothing about you is sent) ----------
    // A stream runs well behind the pitch, so everything is shown as it was "behind" ago: the clock you see on screen,
    // and the score only once the goal is on your screen too. ESPN gives whole minutes ("38'", "45'+2'"); the moment
    // a minute changes is remembered, and the seconds are counted on from there.

    private sealed record Sample(DateTime At, string Status, string State, string Detail, int Period, int? Floor, string Home, string Away);
    private sealed class Game
    {
        public readonly List<Sample> Samples = new();
        public readonly List<(DateTime At, int Period, int Floor)> Anchors = new();
        public DateTime Kickoff, PolledAt;
        public string HomeName = "", AwayName = "";
    }

    private static readonly Dictionary<string, Game> Games = new();
    private static DateTime _boardAt, _askedAt;
    private static Task? _boardLoading;
    private static readonly object BoardLock = new();

    // "38'" -> 38:00, "45'+2'" -> 46:00 (ESPN's "45'+1'" is the 46th minute's start at 45:00).
    private static int? Floor(string clock) =>
        Regex.Match(clock, @"^(\d+)'(?:\+(\d+)')?") is { Success: true } m
            ? (int.Parse(m.Groups[1].Value) + (m.Groups[2].Success ? Math.Max(int.Parse(m.Groups[2].Value) - 1, 0) : 0)) * 60
            : null;

    /// <summary>
    /// "1-0 | 43:12" (home first, as the title names them), "1-1 | HT", "2-1 | FT", or the kick-off time before it
    /// starts; as it was <paramref name="behind"/> ago. Null while unknown (not found, or not fetched yet).
    /// </summary>
    public static string? Clock(string home, string away, TimeSpan behind)
    {
        Game? game;
        bool swapped;
        lock (BoardLock)
        {
            _askedAt = DateTime.UtcNow;
            // Every 5 seconds while a match is shown, so a new minute is caught within a few seconds.
            if (DateTime.UtcNow - _boardAt > TimeSpan.FromSeconds(5) && _boardLoading is not { IsCompleted: false })
                _boardLoading = Task.Run(LoadBoard);
            (game, swapped) = FindGame(home, away);
            if (game == null || game.Samples.Count == 0) return null;
            var t = DateTime.UtcNow - behind;
            var s = game.Samples.LastOrDefault(x => x.At <= t) ?? game.Samples[0];
            if (s.State == "pre") return game.Kickoff.ToLocalTime().ToString("HH:mm");
            var score = swapped ? $"{s.Away}-{s.Home}" : $"{s.Home}-{s.Away}";
            string time;
            if (s.Status == "STATUS_HALFTIME") time = "HT";
            else if (s.State == "post") time = s.Detail.Length > 0 ? s.Detail : "FT";
            else if (s.Floor is { } floor)
            {
                // From the last minute change of this half at or before t (else the first one after it, counted back;
                // else the middle of the first minute seen).
                var anchor = game.Anchors.LastOrDefault(a => a.Period == s.Period && a.At <= t);
                if (anchor == default) anchor = game.Anchors.FirstOrDefault(a => a.Period == s.Period);
                if (anchor == default)
                {
                    var first = game.Samples.First(x => x.Period == s.Period && x.Floor != null);
                    anchor = (first.At, s.Period, first.Floor!.Value + 30);
                }
                var seconds = anchor.Floor + (t - anchor.At).TotalSeconds;
                // Within the minute ESPN gave then; before the first look (just started), counted back from it.
                seconds = s.At <= t ? Math.Clamp(seconds, floor, floor + 89) : Math.Clamp(seconds, 0, floor + 89);
                time = $"{(int)seconds / 60}:{(int)seconds % 60:00}";
            }
            else time = s.Detail;
            return $"{score} | {time}";
        }
    }

    // The game whose two clubs are these (in either order); swapped when the title names the away club first.
    private static (Game?, bool) FindGame(string home, string away)
    {
        bool IsTeam(string espn, string name)
        {
            var asked = Norm(Aliases.GetValueOrDefault(name, name));
            return espn.Split('\u0001').Select(Norm).Any(x => x.Length > 1 && (x == asked || x.Length >= 4 && asked.Length >= 4 && (x.Contains(asked) || asked.Contains(x))));
        }
        foreach (var g in Games.Values)
        {
            if (IsTeam(g.HomeName, home) && IsTeam(g.AwayName, away)) return (g, false);
            if (IsTeam(g.HomeName, away) && IsTeam(g.AwayName, home)) return (g, true);
        }
        return (null, false);
    }

    private static async Task LoadBoard()
    {
        try
        {
            using var response = await Http.GetAsync("https://site.api.espn.com/apis/site/v2/sports/soccer/all/scoreboard?limit=500");
            if (!response.IsSuccessStatusCode) { SettingsStore.Log($"scoreboard: {(int)response.StatusCode}"); return; }
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var now = DateTime.UtcNow;
            if (!doc.RootElement.TryGetProperty("events", out var events)) return;
            lock (BoardLock)
            {
                foreach (var e in events.EnumerateArray())
                {
                    try
                    {
                        var id = Text(e, "id");
                        var competitors = e.GetProperty("competitions")[0].GetProperty("competitors").EnumerateArray().ToList();
                        if (id.Length == 0 || competitors.Count != 2) continue;
                        var homeC = competitors.FirstOrDefault(c => Text(c, "homeAway") == "home");
                        if (homeC.ValueKind != JsonValueKind.Object) homeC = competitors[0];
                        var awayC = competitors.First(c => !c.Equals(homeC) && Text(c, "homeAway") != "home");
                        string Names(JsonElement c)
                        {
                            var t = c.GetProperty("team");
                            return string.Join('\u0001', Text(t, "displayName"), Text(t, "shortDisplayName"), Text(t, "name"), Text(t, "abbreviation"));
                        }
                        var status = e.GetProperty("status");
                        var type = status.GetProperty("type");
                        var sample = new Sample(now, Text(type, "name"), Text(type, "state"), Text(type, "shortDetail"),
                            status.TryGetProperty("period", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 0,
                            Floor(Text(status, "displayClock")), Text(homeC, "score"), Text(awayC, "score"));
                        if (!Games.TryGetValue(id, out var game))
                        {
                            game = Games[id] = new Game { HomeName = Names(homeC), AwayName = Names(awayC) };
                            DateTime.TryParse(Text(e, "date"), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out game.Kickoff);
                        }
                        var last = game.Samples.Count > 0 ? game.Samples[^1] : null;
                        // A new minute started between the last look and this one (the clock of a stream runs on from here).
                        if (last != null && sample.State == "in" && last.State == "in" && sample.Period == last.Period
                            && sample.Floor is { } f && last.Floor is { } lf && f == lf + 60 && now - game.PolledAt < TimeSpan.FromSeconds(20))
                            game.Anchors.Add((now - (now - game.PolledAt) / 2, sample.Period, f));
                        game.PolledAt = now;
                        // Only changes are kept; twenty minutes of them is more than any stream is behind.
                        if (last == null || last with { At = sample.At } != sample) game.Samples.Add(sample);
                        while (game.Samples.Count > 1 && now - game.Samples[1].At > TimeSpan.FromMinutes(20)) game.Samples.RemoveAt(0);
                        game.Anchors.RemoveAll(a => now - a.At > TimeSpan.FromMinutes(20));
                    }
                    catch { }
                }
                _boardAt = now;
            }
        }
        catch (Exception e)
        {
            SettingsStore.Log("scoreboard: " + e.Message);
            lock (BoardLock) _boardAt = DateTime.UtcNow; // try again in a few seconds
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

    /// <summary>The club's badge file on disk, or null when the name is no football club (or it cannot be asked now).</summary>
    private static Task<string?> Badge(string name) => Teams.GetOrAdd(name, n => Task.Run(async () =>
    {
        string? known;
        lock (IndexLock) known = LoadIndex().GetValueOrDefault(n);
        if (known != null)
        {
            var path = Path.Combine(Dir, known);
            if (known.Length == 0) return null;
            if (File.Exists(path)) return path;
        }
        var result = await Lookup(n);
        if (result == null) Teams.TryRemove(n, out _); // failed: ask again next time
        return result is { Length: > 0 } ? Path.Combine(Dir, result) : null;
    }));

    // Returns the badge's file name, "" when the name is no football club, null when the question failed.
    private static async Task<string?> Lookup(string name)
    {
        await OneAtATime.WaitAsync();
        try
        {
            var query = Aliases.GetValueOrDefault(name, name);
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
