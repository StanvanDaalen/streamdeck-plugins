using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace F1;

public sealed record PlayerInfo(string Id, bool Main, double Volume, bool Muted, bool Paused, bool Live, string? Title, bool Fullscreen);

public sealed class MvState
{
    public bool Online;
    /// <summary>Null when no session is open in MultiViewer.</summary>
    public JsonObject? Timing;
    public List<PlayerInfo> Players = new();

    /// <summary>
    /// The main feed: "F1 LIVE" (the one with commentary and sound), else the player whose sound is on,
    /// else the first player without a driver. The Driver Tracker also has no driver, so order matters.
    /// </summary>
    public PlayerInfo? Main =>
        Players.FirstOrDefault(p => string.Equals(p.Title, "F1 LIVE", StringComparison.OrdinalIgnoreCase))
        ?? Players.FirstOrDefault(p => p.Main && !p.Muted)
        ?? Players.FirstOrDefault(p => !p.Muted)
        ?? Players.FirstOrDefault(p => p.Main)
        ?? Players.FirstOrDefault();

    public string TrackStatus => (string?)Timing?["TrackStatus"]?["Status"] ?? "1";

    /// <summary>"Race", "Qualifying", "Practice 1", …</summary>
    public string? Session => (string?)Timing?["SessionInfo"]?["Name"];

    /// <summary>Timing time in ms since 1970 (follows replays), from MultiViewer's clock.</summary>
    public long? TrackTimeMs;

    public bool IsRace => (string?)Timing?["SessionInfo"]?["Type"] == "Race";

    /// <summary>Short session name for a key: FP1, Quali, Sprint Q, Sprint, Race.</summary>
    public string? SessionShort => Session switch
    {
        null => null,
        var s when s.StartsWith("Practice ") => "FP" + s["Practice ".Length..],
        "Qualifying" => "Quali",
        "Sprint Qualifying" or "Sprint Shootout" => "Sprint Q",
        var s => s,
    };

    public string? LapShort
    {
        get
        {
            var lc = Timing?["LapCount"];
            return lc?["CurrentLap"] is { } cur ? (lc["TotalLaps"] is { } tot ? $"{cur}/{tot}" : $"{cur}") : null;
        }
    }

    /// <summary>Session time left ("12:34"), counted on from the last clock message while the clock runs.</summary>
    public string? Remaining
    {
        get
        {
            var clock = Timing?["ExtrapolatedClock"];
            if ((string?)clock?["Remaining"] is not { } rem || !TimeSpan.TryParse(rem, CultureInfo.InvariantCulture, out var left)) return null;
            if ((bool?)clock["Extrapolating"] == true && TrackTimeMs is { } now &&
                DateTimeOffset.TryParse((string?)clock["Utc"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                left -= TimeSpan.FromMilliseconds(now - at.ToUnixTimeMilliseconds());
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            // Whole seconds rounded up, like the F1 clock and MultiViewer's timing (12:34.6 left shows 12:35).
            left = TimeSpan.FromSeconds(Math.Ceiling(left.TotalSeconds - 0.001));
            return left.TotalHours >= 1 ? left.ToString(@"h\:mm\:ss") : left.ToString(@"mm\:ss");
        }
    }

    public (double? Track, double? Air, bool Rain) Weather
    {
        get
        {
            var w = Timing?["WeatherData"];
            static double? Num(JsonNode? n) =>
                double.TryParse(n?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
            return (Num(w?["TrackTemp"]), Num(w?["AirTemp"]), Num(w?["Rainfall"]) is > 0);
        }
    }

    public string? Lap
    {
        get
        {
            var lc = Timing?["LapCount"];
            var cur = lc?["CurrentLap"]; var tot = lc?["TotalLaps"];
            return cur == null ? null : tot == null ? $"Lap {cur}" : $"Lap {cur}/{tot}";
        }
    }

    public int Chequered
    {
        get
        {
            var msgs = Timing?["RaceControlMessages"]?["Messages"];
            IEnumerable<JsonNode?> list = msgs switch
            {
                JsonArray a => a,
                JsonObject o => o.Select(kv => kv.Value), // sometimes keyed by index
                _ => Array.Empty<JsonNode?>(),
            };
            return list.Count(m => string.Equals((string?)m?["Flag"], "CHEQUERED", StringComparison.OrdinalIgnoreCase));
        }
    }
}

/// <summary>MultiViewer's local GraphQL API (port 10101).</summary>
public static class MultiViewer
{
    public const string Process = "MultiViewer";
    private static readonly string Url = Store.TestDir == null ? "http://127.0.0.1:10101/api/graphql" : "http://127.0.0.1:10102/api/graphql";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    private const string StateQuery =
        "{ f1LiveTimingState { TrackStatus LapCount SessionInfo RaceControlMessages ExtrapolatedClock WeatherData } " +
        "f1LiveTimingClock { paused systemTime trackTime } " +
        "players { id type fullscreen state { volume muted paused live } driverData { tla driverNumber } streamData { title contentId channelId } bounds { x y width height } } }";

    internal static async Task<JsonNode?> QueryAsync(string query)
    {
        var body = new JsonObject { ["query"] = query };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var r = await Http.PostAsync(Url, content);
        var n = JsonNode.Parse(await r.Content.ReadAsStringAsync());
        if (n?["errors"] is JsonArray { Count: > 0 } e)
        {
            Store.Log("mv: " + e.ToJsonString());
            throw new InvalidOperationException("MultiViewer: " + (string?)e[0]?["message"]);
        }
        return n?["data"];
    }

    public static async Task<MvState> StateAsync()
    {
        var s = new MvState();
        try
        {
            var d = await QueryAsync(StateQuery);
            s.Online = true;
            s.Timing = d?["f1LiveTimingState"] as JsonObject;
            if (!Matches(s.Timing)) s.Timing = null; // another session's timing (see Expect)
            // The clock is an anchor: the session time (trackTime) at a moment of this PC's clock (systemTime).
            // While it runs, the time since that moment has to be added, or it stands still until MultiViewer
            // sets a new anchor (the time left in qualifying stood still at a few minutes).
            var clock = d?["f1LiveTimingClock"];
            if (long.TryParse(clock?["trackTime"]?.ToString(), out var tt))
            {
                if ((bool?)clock?["paused"] != true && long.TryParse(clock?["systemTime"]?.ToString(), out var sys))
                    tt += Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - sys);
                s.TrackTimeMs = tt;
            }
            if (d?["players"] is JsonArray players)
            {
                Track(players);
                foreach (var p in players)
                {
                    var st = p?["state"];
                    if (p == null || st == null) continue;
                    // OBC = onboard camera; the broadcast feed is the player without a driver.
                    bool main = (string?)p["type"] != "OBC" && p["driverData"] == null;
                    s.Players.Add(new PlayerInfo((string)p["id"]!, main,
                        (double?)st["volume"] ?? 0, (bool?)st["muted"] ?? false,
                        (bool?)st["paused"] ?? false, (bool?)st["live"] ?? false,
                        (string?)p["streamData"]?["title"], (bool?)p["fullscreen"] ?? false));
                }
            }
        }
        catch { s.Online = false; }
        return s;
    }

    private static string Id(string id) => JsonSerializer.Serialize(id);
    private static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Runs a mutation; false when MultiViewer rejected it or did not answer.</summary>
    private static async Task<bool> MutateAsync(string m)
    {
        try { await QueryAsync("mutation { " + m + " }"); return true; }
        catch (Exception e) { Store.Log("mv mutation: " + e.Message); return false; }
    }

    public static Task<bool> SetVolumeAsync(string id, double v) => MutateAsync($"playerSetVolume(id: {Id(id)}, volume: {Num(v)})");
    public static Task<bool> SetMutedAsync(string id, bool m) => MutateAsync($"playerSetMuted(id: {Id(id)}, muted: {(m ? "true" : "false")})");
    public static Task<bool> SetPausedAsync(string id, bool p) => MutateAsync($"playerSetPaused(id: {Id(id)}, paused: {(p ? "true" : "false")})");
    public static Task<bool> SeekRelativeAsync(string id, double seconds) => MutateAsync($"playerSeekTo(id: {Id(id)}, relative: {Num(seconds)})");
    public static Task<bool> SyncAsync(string id) => MutateAsync($"playerSync(id: {Id(id)})");
    public static Task<bool> SetFullscreenAsync(string id, bool on) => MutateAsync($"playerSetFullscreen(id: {Id(id)}, fullscreen: {(on ? "true" : "false")})");

    /// <summary>Positions and teams: TimingData and DriverList from the live timing (null when not available).</summary>
    private static int? _expectMeeting;
    private static string? _expectKind;

    /// <summary>
    /// Race/Quali opened this session (meeting key, "race" or "quali"); null clears it. Until
    /// MultiViewer's timing is of that session, its timing counts as none: right after it starts,
    /// MultiViewer still shows the last live session (a finished practice of the next race weekend),
    /// and that must not decide the tiles, the best of the rest or battle mode.
    /// </summary>
    public static void Expect(int? meeting, string? kind) { _expectMeeting = meeting; _expectKind = kind; }

    private static bool Matches(JsonObject? timing)
    {
        if (timing == null || _expectMeeting is not { } meeting) return true;
        var info = timing["SessionInfo"];
        if (info == null) return true; // a query without SessionInfo cannot tell
        if (!int.TryParse(info["Meeting"]?["Key"]?.ToString(), out var key) || key != meeting) return false;
        var type = (string?)info["Type"] ?? "";
        return _expectKind switch
        {
            "quali" => type.Contains("Qualifying", StringComparison.OrdinalIgnoreCase),
            "practice" => type.Contains("Practice", StringComparison.OrdinalIgnoreCase),
            _ => string.Equals(type, "Race", StringComparison.OrdinalIgnoreCase),
        };
    }

    public static async Task<JsonObject?> TimingAsync()
    {
        try
        {
            var t = (await QueryAsync("{ f1LiveTimingState { SessionInfo TimingData DriverList ChampionshipPrediction LapCount TrackStatus } }"))?["f1LiveTimingState"] as JsonObject;
            return Matches(t) ? t : null;
        }
        catch { return null; }
    }

    /// <summary>Driver numbers by session position, best first (from TimingData).</summary>
    public static List<int> ByPosition(JsonObject? timing) =>
        (timing?["TimingData"]?["Lines"] as JsonObject)?
            .Select(kv => (Num: int.TryParse(kv.Key, out var n) ? n : -1, Pos: int.TryParse(kv.Value?["Position"]?.ToString(), out var p) ? p : 99))
            .Where(x => x.Num > 0 && x.Pos < 99).OrderBy(x => x.Pos).Select(x => x.Num).ToList() ?? new();

    /// <summary>Driver numbers by championship position at the start of the session (races only), best first.</summary>
    public static List<int> ByChampionship(JsonObject? timing) =>
        (timing?["ChampionshipPrediction"]?["Drivers"] as JsonObject)?
            .Select(kv => (Num: int.TryParse(kv.Key, out var n) ? n : -1, Pos: int.TryParse(kv.Value?["CurrentPosition"]?.ToString(), out var p) ? p : 99))
            .Where(x => x.Num > 0 && x.Pos < 99).OrderBy(x => x.Pos).Select(x => x.Num).ToList() ?? new();

    public sealed record SlotPlayer(string Id, string? ContentId, int? DriverNumber, string? TeamName, string? Tla,
        int X, int Y, int Width, int Height, bool Muted, double Volume);

    public static async Task<List<SlotPlayer>> SlotPlayersAsync()
    {
        try
        {
            var d = await QueryAsync("{ players { id type state { muted volume } driverData { driverNumber teamName tla } " +
                                     "streamData { contentId } bounds { x y width height } } }");
            return (d?["players"]?.AsArray() ?? new JsonArray()).OfType<JsonObject>()
                .Where(p => (string?)p["type"] == "OBC")
                .Select(p => new SlotPlayer((string)p["id"]!, (string?)p["streamData"]?["contentId"],
                    (int?)p["driverData"]?["driverNumber"], (string?)p["driverData"]?["teamName"], (string?)p["driverData"]?["tla"],
                    (int?)p["bounds"]?["x"] ?? 0, (int?)p["bounds"]?["y"] ?? 0, (int?)p["bounds"]?["width"] ?? 0, (int?)p["bounds"]?["height"] ?? 0,
                    (bool?)p["state"]?["muted"] ?? true, (double?)p["state"]?["volume"] ?? 100))
                .ToList();
        }
        catch { return new(); }
    }

    /// <summary>Replaces an onboard with another driver's onboard in exactly the same place.</summary>
    public static async Task SwapDriverAsync(SlotPlayer old, int driverNumber)
    {
        if (old.ContentId == null) return;
        try
        {
            var d = await QueryAsync(
                $"mutation {{ playerCreate(input: {{ contentId: {Id(old.ContentId)}, driverNumber: {driverNumber}, " +
                $"bounds: {{ x: {old.X}, y: {old.Y}, width: {old.Width}, height: {old.Height} }}, maintainAspectRatio: true }}) }}");
            if ((string?)d?["playerCreate"] is not { } id) { Store.Log("swap: nieuwe speler niet gemaakt, oude blijft"); return; }
            await Task.Delay(1500);
            // A new player starts at the beginning of the broadcast (where onboards show "no video"), not where
            // you are: put it on the old onboard's moment. A seek of its own, no MultiViewer sync, which would
            // also move the live timing.
            if (await PositionAsync(old.Id) is { } at) await MutateAsync($"playerSeekTo(id: {Id(id)}, absolute: {Num(at)})");
            if (!await SetMutedAsync(id, old.Muted) || !await SetVolumeAsync(id, old.Volume))
                Store.Log("swap: geluid van de nieuwe speler niet overgezet");
            if (!await MutateAsync($"playerDelete(id: {Id(old.Id)})")) Store.Log("swap: oude speler niet gesloten");
        }
        catch (Exception e) { Store.Log("swap: " + e.Message); }
    }

    /// <summary>Where a player is (seconds into the broadcast), or null.</summary>
    private static async Task<double?> PositionAsync(string id)
    {
        try
        {
            var d = await QueryAsync($"{{ player(id: {Id(id)}) {{ state {{ interpolatedCurrentTime currentTime }} }} }}");
            var st = d?["player"]?["state"];
            return (double?)st?["interpolatedCurrentTime"] ?? (double?)st?["currentTime"];
        }
        catch { return null; }
    }

    /// <summary>Content id of the session the open players show (a replay or live), or null.</summary>
    public static async Task<string?> ContentIdAsync()
    {
        try
        {
            var d = await QueryAsync("{ players { streamData { contentId } } }");
            return d?["players"]?.AsArray().Select(p => (string?)p?["streamData"]?["contentId"]).FirstOrDefault(c => c != null);
        }
        catch { return null; }
    }

    /// <summary>
    /// Holding Hide: only the streams that are stuck (loading circle, frozen or broken) reload, each in its own
    /// window and place with its own sound, and streams that went missing from the layout start again where they
    /// were (only when <paramref name="restartMissing"/>: not while F1 is out of sight, the new window would land on
    /// the wrong desktop). Then everything syncs to the main stream. A replay goes back to where it was.
    /// Online false: MultiViewer or its debug port not reachable.
    /// </summary>
    public static async Task<(bool Online, int Reloaded, int Restarted)> RefreshStreamsAsync(bool restartMissing)
    {
        var state = await StateAsync();
        if (!state.Online) return (false, 0, 0);
        JsonArray players;
        try { players = (await QueryAsync("{ players { id streamData { channelId } } }"))?["players"]?.AsArray() ?? new(); }
        catch { return (false, 0, 0); }
        // Player windows are pages "#/player-v2/<content>/<channel>"; the channel ties a window to its player.
        var pages = (await Cdp.PagesAsync(Store.Current.MvPort))
            .Where(p => ((string?)p["url"] ?? "").Contains("#/player-v2/")).ToList();
        string? PlayerOf(JsonObject page)
        {
            var channel = ((string?)page["url"] ?? "").TrimEnd('/').Split('/').Last();
            return players.FirstOrDefault(p => p?["streamData"]?["channelId"]?.ToString() == channel)?["id"]?.ToString();
        }
        var all = pages.Select(p => (Page: p, Id: PlayerOf(p))).Where(x => x.Id != null).ToList();
        var flags = await Task.WhenAll(all.Select(x => StuckAsync(x.Page)));
        var list = all.Where((x, i) => flags[i]).ToList();
        Store.Log($"refresh: {list.Count} van {all.Count} streams vast");

        // A replay: remember where each stream was, so it doesn't start over at the beginning
        // (plus the time the refresh took while it played on).
        var at = new Dictionary<string, (double Pos, DateTime When, bool Paused)>();
        foreach (var x in list)
            if (state.Players.FirstOrDefault(p => p.Id == x.Id) is { Live: false } pl && await PositionAsync(x.Id!) is { } pos)
                at[x.Id!] = (pos, DateTime.UtcNow, pl.Paused);

        async Task Reload(JsonObject page, string id)
        {
            try { await Cdp.EvalAsync(page, "location.reload(); true", awaitPromise: false, timeoutSeconds: 3); }
            catch (Exception e) { Store.Log($"refresh {id}: {e.Message}"); }
        }
        async Task Settle(string id)
        {
            // wait until the stream plays again (at most 8 s), then back to its moment in a replay
            var before = await PositionAsync(id);
            for (int i = 0; i < 16; i++)
            {
                await Task.Delay(500);
                var now = await PositionAsync(id);
                if (now is { } n && n != before && i >= 2) break;
            }
            if (at.TryGetValue(id, out var was))
            {
                var pos = was.Paused ? was.Pos : was.Pos + (DateTime.UtcNow - was.When).TotalSeconds;
                await MutateAsync($"playerSeekTo(id: {Id(id)}, absolute: {Num(pos)})");
                if (was.Paused) await SetPausedAsync(id, true);
            }
        }

        await Task.WhenAll(list.Select(x => Reload(x.Page, x.Id!)));
        // missing ones seen going, then the empty places of the saved setup that is open (also for a stream that
        // went before the plugin started, such as a best-of-the-rest onboard lost while F1 was hidden)
        int restarted = restartMissing ? await RestartMissingAsync() + await MvSetups.FillEmptySlotsAsync() : 0;
        await Task.WhenAll(list.Select(x => Settle(x.Id!)));
        if ((list.Count > 0 || restarted > 0) && (await StateAsync()).Main is { } m) await SyncAsync(m.Id);
        Store.Log($"refresh: {list.Count} opnieuw geladen, {restarted} missende opnieuw gestart");
        return (true, list.Count, restarted);
    }

    // ------------------------------------------------------------ missing streams

    /// <summary>A stream in the layout as last seen: what it shows and where.</summary>
    private sealed record Known(string Id, string ContentId, string? Channel, int? Driver, string? Title,
        int X, int Y, int W, int H, bool Muted, double Volume, DateTime? GoneAt = null);

    private static readonly object KnownLock = new();
    private static Dictionary<string, Known> _known = new();

    /// <summary>
    /// Keeps track of the streams in the layout, every poll. A stream that disappears without another one taking
    /// its place counts as missing (it crashed or closed by itself). A new session, everything closed, or a
    /// whole new layout (many streams gone at once) starts over.
    /// </summary>
    private static void Track(JsonArray players)
    {
        var now = players.OfType<JsonObject>().Select(p => new Known((string)p["id"]!,
            (string?)p["streamData"]?["contentId"] ?? "", p["streamData"]?["channelId"]?.ToString(),
            (int?)p["driverData"]?["driverNumber"], (string?)p["streamData"]?["title"],
            (int?)p["bounds"]?["x"] ?? 0, (int?)p["bounds"]?["y"] ?? 0, (int?)p["bounds"]?["width"] ?? 0, (int?)p["bounds"]?["height"] ?? 0,
            (bool?)p["state"]?["muted"] ?? true, (double?)p["state"]?["volume"] ?? 100)).ToList();
        lock (KnownLock)
        {
            if (now.Count == 0 || now.Select(k => k.ContentId).Distinct().Count() > 1 ||
                _known.Values.Any(k => k.ContentId != now[0].ContentId))
            {
                _known = now.ToDictionary(k => k.Id);
                return;
            }
            static bool Same(Known a, Known b) => Math.Abs(a.X - b.X) < 8 && Math.Abs(a.Y - b.Y) < 8;
            var next = now.ToDictionary(k => k.Id);
            // still missing from before, unless something now plays in its place
            foreach (var k in _known.Values.Where(k => k.GoneAt != null && !now.Any(n => Same(n, k)))) next[k.Id] = k;
            // gone now, with nothing new in its place (a swap of the best of the rest puts one in the same place)
            var vanished = _known.Values.Where(k => k.GoneAt == null && now.All(n => n.Id != k.Id) && !now.Any(n => Same(n, k))).ToList();
            if (vanished.Count > Math.Max(2, _known.Count / 3)) { _known = now.ToDictionary(k => k.Id); return; } // another layout
            foreach (var k in vanished) { next[k.Id] = k with { GoneAt = DateTime.UtcNow }; Store.Log($"stream weg: {k.Title} ({k.X},{k.Y})"); }
            _known = next;
        }
    }

    /// <summary>Starts every missing stream again in its old place, with its old sound. Returns how many.</summary>
    private static async Task<int> RestartMissingAsync()
    {
        List<Known> missing;
        lock (KnownLock) missing = _known.Values.Where(k => k.GoneAt != null).ToList();
        int n = 0;
        foreach (var k in missing)
        {
            string bounds = $"bounds: {{ x: {k.X}, y: {k.Y}, width: {k.W}, height: {k.H} }}, maintainAspectRatio: true";
            string? id = null;
            foreach (var what in new[] { k.Channel != null ? $"channelId: {k.Channel}" : null, k.Driver is { } d ? $"driverNumber: {d}" : null })
            {
                if (what == null) continue;
                try { id = (string?)(await QueryAsync($"mutation {{ playerCreate(input: {{ contentId: {Id(k.ContentId)}, {what}, {bounds} }}) }}"))?["playerCreate"]; }
                catch (Exception e) { Store.Log($"herstart {k.Title}: {e.Message}"); }
                if (id != null) break;
            }
            if (id == null) continue;
            lock (KnownLock) _known.Remove(k.Id);
            await Task.Delay(1000);
            await SetMutedAsync(id, k.Muted);
            await SetVolumeAsync(id, k.Volume);
            Store.Log($"herstart: {k.Title} weer gestart");
            n++;
        }
        return n;
    }

    /// <summary>
    /// A stream is stuck when it should play but doesn't: not paused, yet its video has an error, has no
    /// picture to play, or moved less than half a second in 1.5 seconds (the loading circle while it buffers).
    /// A window that can't be asked counts as not stuck.
    /// </summary>
    private static async Task<bool> StuckAsync(JsonObject page)
    {
        const string js = "(async () => { const v = document.querySelector('video'); if (!v) return false;" +
                          " const t = v.currentTime; await new Promise(r => setTimeout(r, 1500));" +
                          " return !v.paused && (v.error != null || v.readyState < 2 || v.currentTime - t < 0.5); })()";
        try { return (bool?)await Cdp.EvalAsync(page, js, awaitPromise: true, timeoutSeconds: 5) ?? false; }
        catch { return false; }
    }

    public static async Task DeleteAllPlayersAsync()
    {
        try
        {
            var d = await QueryAsync("{ players { id } }");
            foreach (var p in d?["players"]?.AsArray() ?? new JsonArray())
                await MutateAsync($"playerDelete(id: {Id((string)p!["id"]!)})");
        }
        catch (Exception e) { Store.Log("mv delete: " + e.Message); }
    }
}
