using System.Globalization;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// How long and when you played a game, and your achievements. Steam keeps that on this PC for its own games; nothing goes to the
/// internet. For the others this plugin counts the time itself, from the moment it knows the game.
/// </summary>
internal static partial class GameFacts
{
    /// <param name="Minutes">Played in total.</param>
    /// <param name="Weeks">Of that in the last two weeks.</param>
    /// <param name="Next">What most players have and you do not yet.</param>
    public sealed record Facts(double Minutes = 0, double Weeks = 0, DateTime? Last = null, int Done = 0, int Total = 0, string Next = "", double NextShare = 0);

    private sealed class Times { public double Minutes, Weeks; public DateTime? Last; }

    private static readonly object Lock = new();
    private static Dictionary<string, Times> _steam = new();
    private static string _stamp = "";
    private static DateTime _looked;
    private static readonly Dictionary<string, (string Stamp, Facts Of)> Achieved = new();

    [GeneratedRegex("^\\s*\"([^\"]*)\"(?:\\s+\"([^\"]*)\")?\\s*$")] private static partial Regex Line();

    /// <summary>Every Minecraft counts as the same game.</summary>
    public static bool Same(string? a, string? b) => a == b || IsMinecraft(a) && IsMinecraft(b);
    public static bool IsMinecraft(string? id) => id == GameLibrary.Minecraft.Id || id == GameLibrary.MinecraftJava.Id || id?.StartsWith("xbox:minecraft for windows", StringComparison.OrdinalIgnoreCase) == true;

    public static Facts Of(GameEntry e, string? steamRoot)
    {
        var g = SettingsStore.Current;
        double own = g.PlayedMinutes.Where(x => Same(x.Key, e.Id)).Sum(x => x.Value);
        DateTime? last = g.LastPlayed.Where(x => Same(x.Key, e.Id)).Select(x => (DateTime?)x.Value).Max();
        if (e.SteamAppId is not { } app || steamRoot == null) return new Facts(own, 0, last);
        lock (Lock)
        {
            Look(steamRoot);
            var t = _steam.GetValueOrDefault(app) ?? new();
            // Steam adds a session when it is over; until then it is what this plugin counted since Steam's own number.
            double seen = g.SteamMinutes.GetValueOrDefault(e.Id, t.Minutes);
            double total = Math.Max(t.Minutes, seen + own), more = total - t.Minutes;
            return Achievements(steamRoot, app) with { Minutes = total, Weeks = t.Weeks > 0 || more > 0 ? t.Weeks + more : 0, Last = t.Last > last || last == null ? t.Last : last };
        }
    }

    /// <summary>Counts the time of the game that is open.</summary>
    public static void Count(GameEntry e, double minutes, string? steamRoot)
    {
        var g = SettingsStore.Current;
        if (e.SteamAppId is { } app && steamRoot != null)
            lock (Lock)
            {
                Look(steamRoot);
                double now = _steam.GetValueOrDefault(app)?.Minutes ?? 0;
                // Steam's number went up: it has those minutes now, so ours start again.
                if (!g.SteamMinutes.TryGetValue(e.Id, out var before) || now != before) (g.SteamMinutes[e.Id], g.PlayedMinutes[e.Id]) = (now, 0);
            }
        g.PlayedMinutes[e.Id] = g.PlayedMinutes.GetValueOrDefault(e.Id) + minutes;
    }

    private static void Look(string root)
    {
        if (DateTime.UtcNow - _looked < TimeSpan.FromSeconds(20)) return;
        _looked = DateTime.UtcNow;
        try
        {
            var dir = Path.Combine(root, "userdata");
            var files = !Directory.Exists(dir) ? [] : Directory.GetDirectories(dir).Select(d => new FileInfo(Path.Combine(d, "config", "localconfig.vdf"))).Where(f => f.Exists).ToList();
            var stamp = string.Join('|', files.Select(f => f.LastWriteTimeUtc.Ticks));
            if (stamp == _stamp) return;
            var all = new Dictionary<string, Times>();
            foreach (var f in files) foreach (var (app, t) in Read(File.ReadLines(f.FullName)))
                if (!all.TryGetValue(app, out var known) || t.Minutes > known.Minutes) all[app] = t;
            (_steam, _stamp) = (all, stamp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SettingsStore.Log("play time: " + e.Message); }
    }

    /// <summary>Only the three numbers under Steam → apps → a game; the rest of that file is not looked at.</summary>
    private static Dictionary<string, Times> Read(IEnumerable<string> lines)
    {
        var found = new Dictionary<string, Times>();
        var path = new List<string>();
        string name = "";
        foreach (var line in lines)
        {
            var bare = line.AsSpan().Trim();
            if (bare is "{") { path.Add(name); continue; }
            if (bare is "}") { if (path.Count > 0) path.RemoveAt(path.Count - 1); continue; }
            bool game = path.Count >= 3 && path[^2].Equals("apps", StringComparison.OrdinalIgnoreCase) && path[^3].Equals("Steam", StringComparison.OrdinalIgnoreCase);
            if (bare.Length > 300 || Line().Match(line) is not { Success: true } m) continue;
            if (!m.Groups[2].Success) { name = m.Groups[1].Value; continue; }
            if (!game || !long.TryParse(m.Groups[2].Value, out long n) || n <= 0) continue;
            if (!found.TryGetValue(path[^1], out var t)) found[path[^1]] = t = new();
            switch (m.Groups[1].Value)
            {
                case "LastPlayed": t.Last = n > 86400 * 365 ? DateTimeOffset.FromUnixTimeSeconds(n).LocalDateTime : null; break;
                case "Playtime": t.Minutes = n; break;
                case "Playtime2wks": t.Weeks = n; break;
            }
        }
        return found;
    }

    private static Facts Achievements(string root, string app)
    {
        try
        {
            var file = Directory.GetDirectories(Path.Combine(root, "userdata")).Select(d => new FileInfo(Path.Combine(d, "config", "librarycache", app + ".json"))).Where(f => f.Exists).MaxBy(f => f.LastWriteTimeUtc);
            if (file == null) return new();
            var stamp = file.LastWriteTimeUtc.Ticks.ToString();
            if (Achieved.TryGetValue(app, out var known) && known.Stamp == stamp) return known.Of;
            var facts = new Facts();
            using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName));
            foreach (var pair in doc.RootElement.EnumerateArray())
            {
                if (pair.GetArrayLength() < 2 || pair[0].GetString() != "achievements" || !pair[1].TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) continue;
                int Number(string n) => data.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) ? i : 0;
                facts = facts with { Done = Number("nAchieved"), Total = Number("nTotal") };
                if (!data.TryGetProperty("vecUnachieved", out var open) || open.ValueKind != JsonValueKind.Array) continue;
                foreach (var a in open.EnumerateArray())
                {
                    double share = a.TryGetProperty("flAchieved", out var s) ? s.GetDouble() : 0;
                    var text = a.TryGetProperty("strDescription", out var d) && d.GetString() is { Length: > 0 } about ? about : a.TryGetProperty("strName", out var n) ? n.GetString() ?? "" : "";
                    if (share > facts.NextShare && text.Length > 0) facts = facts with { Next = text.TrimEnd('.'), NextShare = share };
                }
            }
            Achieved[app] = (stamp, facts);
            return facts;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { SettingsStore.Log("achievements: " + e.Message); return new(); }
    }

    // ---------- measured now ----------

    private static double? _ping;
    private static bool _pinging;
    private static DateTime _pinged;

    /// <summary>In milliseconds. Asked every three seconds, only while a key shows it.</summary>
    public static double? PingNow()
    {
        if (!_pinging && DateTime.UtcNow - _pinged > TimeSpan.FromSeconds(3))
        {
            _pinging = true;
            if (DateTime.UtcNow - _pinged > TimeSpan.FromSeconds(15)) _ping = null; // from before
            _pinged = DateTime.UtcNow;
            _ = Task.Run(async () =>
            {
                try { using var p = new Ping(); var r = await p.SendPingAsync("1.1.1.1", 1500); _ping = r.Status == IPStatus.Success ? r.RoundtripTime : null; }
                catch (Exception e) when (e is PingException or InvalidOperationException) { _ping = null; }
                finally { _pinging = false; }
            });
        }
        return _ping;
    }

    // ---------- words ----------

    public static string Hours(double minutes) => minutes < 1 ? "" : minutes < 60 ? $"{(int)minutes} min" : minutes < 6000 ? (minutes / 60).ToString("0.#", CultureInfo.InvariantCulture) + " h" : $"{(int)(minutes / 60)} h";

    public static string Day(DateTime? at)
    {
        if (at is not { } t) return "";
        int days = (DateTime.Today - t.Date).Days;
        return days <= 0 ? "Today" : days == 1 ? "Yesterday" : days < 14 ? $"{days}\u00a0days\u00a0ago" : t.ToString(t.Year == DateTime.Today.Year || days < 180 ? "MMM d" : "MMM yyyy", CultureInfo.InvariantCulture);
    }
}
