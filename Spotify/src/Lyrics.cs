using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StanSpotify;

/// <summary>The words of a song. Synced: every line has its own moment; else the moments are spread over the song.</summary>
internal sealed record Lyrics(bool Synced, IReadOnlyList<(TimeSpan At, string Text)> Lines)
{
    /// <summary>The line at this moment; -1 before the first.</summary>
    public int IndexAt(TimeSpan position)
    {
        int lo = 0, hi = Lines.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (Lines[mid].At <= position) lo = mid + 1; else hi = mid; }
        return lo - 1;
    }

    private static readonly TimeSpan Break = TimeSpan.FromSeconds(3);

    /// <summary>How far a break in the singing is (0-1).</summary>
    public double BreakAt(int line, TimeSpan position) =>
        line < 0 || line + 1 >= Lines.Count || Lines[line].Text.Length > 0 ? 0
        : Math.Clamp((position - Lines[line].At) / (Lines[line + 1].At - Lines[line].At), 0, 1);

    private static readonly Regex Stamp = new(@"\[(\d+):(\d{1,2}(?:[.:]\d+)?)\]", RegexOptions.Compiled);

    /// <summary>Reads the LRC format: "[01:23.45] text", also with several moments before one line.</summary>
    public static Lyrics? Parse(string lrc)
    {
        var lines = new List<(TimeSpan, string)>();
        foreach (var raw in lrc.Split('\n'))
        {
            var stamps = Stamp.Matches(raw);
            if (stamps.Count == 0) continue;
            var text = Regex.Replace(Stamp.Replace(raw, ""), @"<\d+:[\d.]+>", "").Trim();
            foreach (Match m in stamps)
                lines.Add((TimeSpan.FromSeconds(int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture)), text));
        }
        if (lines.Count == 0) return null;
        lines = lines.OrderBy(l => l.Item1).ToList();
        // An empty line is a break in the singing: only a real one counts, also the one before the first line.
        if (lines[0].Item2.Length > 0 && lines[0].Item1 >= Break) lines.Insert(0, (TimeSpan.Zero, ""));
        for (int i = lines.Count - 1; i >= 0; i--)
            if (lines[i].Item2.Length == 0 && (i == lines.Count - 1 || lines[i + 1].Item1 - lines[i].Item1 < Break)) lines.RemoveAt(i);
        return lines.Count == 0 ? null : new Lyrics(true, lines);
    }

    public static Lyrics? Plain(string text, TimeSpan duration)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || duration <= TimeSpan.Zero) return null;
        return new Lyrics(false, lines.Select((l, i) => (duration * ((double)i / lines.Count), l)).ToList());
    }
}

/// <summary>
/// Looks up lyrics at LRCLIB (lrclib.net), a free, open database without a login. Only asked while lyrics show
/// on a dial or key; it gets the title, artist and length of the song, nothing else.
/// </summary>
internal sealed class LyricsFinder
{
    private static readonly HttpClient Http = Client();
    private readonly Dictionary<string, (Lyrics? Found, DateTime RetryAt)> _cache = new();
    private readonly HashSet<string> _loading = new();
    private DateTime _pauseUntil = DateTime.MinValue;

    private static HttpClient Client()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "StreamDeckLyrics/1.0");
        return c;
    }

    /// <summary>The lyrics (null: none found), and whether they are still being looked up. <paramref name="loaded"/> runs when that is done.</summary>
    public (Lyrics? Lyrics, bool Loading) Get(string title, string artist, TimeSpan duration, Func<Task> loaded)
    {
        var key = $"{title}\n{artist}\n{Math.Round(duration.TotalSeconds)}";
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var hit) && DateTime.UtcNow < hit.RetryAt) return (hit.Found, false);
            if (DateTime.UtcNow < _pauseUntil) return (null, false);
            if (!_loading.Add(key)) return (null, true);
        }
        _ = Task.Run(async () =>
        {
            Lyrics? found = null;
            var retry = TimeSpan.FromHours(12);
            try
            {
                await Task.Delay(400); // skipping through songs: give the server some rest
                found = await Find(title, artist, duration);
                Log.Write($"lyrics: {title} = {(found == null ? "none" : found.Synced ? "synced" : "plain")} ({found?.Lines.Count ?? 0} lines)");
            }
            catch (Exception e) { Log.Write("lyrics: " + e.Message); retry = TimeSpan.FromMinutes(1); }
            lock (_cache)
            {
                if (_cache.Count > 200) _cache.Clear();
                _cache[key] = (found, DateTime.UtcNow + retry);
                _loading.Remove(key);
            }
            await loaded();
        });
        return (null, true);
    }

    private async Task<JsonNode?> Ask(string path)
    {
        using var r = await Http.GetAsync("https://lrclib.net/api/" + path);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        if (r.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            lock (_cache) _pauseUntil = DateTime.UtcNow + (r.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
        r.EnsureSuccessStatusCode();
        return JsonNode.Parse(await r.Content.ReadAsStringAsync());
    }

    /// <summary>"Song (feat. X)" and "Song - Remastered 2011" are often filed under just "Song".</summary>
    internal static string Bare(string title)
    {
        var bare = Regex.Replace(title, @"\s*(\((feat|ft|with)\.?[^)]*\)|\[[^\]]*\]|\s-\s.*)$", "", RegexOptions.IgnoreCase).Trim();
        return bare.Length == 0 ? title : bare;
    }

    internal async Task<Lyrics?> Find(string title, string artist, TimeSpan duration)
    {
        string q(string s) => Uri.EscapeDataString(s);
        int seconds = (int)Math.Round(duration.TotalSeconds);
        var exact = seconds is > 0 and <= 3600 ? await Ask($"get?track_name={q(title)}&artist_name={q(artist)}&duration={seconds}") : null;
        if (Synced(exact) is { } hit) return hit;

        // Another release of the same recording often does have the moments: take the one closest in length.
        var bare = Bare(title);
        var first = artist.Split(new[] { ',', ';', '&' }, StringSplitOptions.TrimEntries)[0];
        foreach (var by in new[] { artist, first }.Distinct())
        {
            await Task.Delay(250);
            if (await Ask($"search?track_name={q(bare)}&artist_name={q(by)}") is not JsonArray results) continue;
            var best = results.Where(r => (string?)r?["syncedLyrics"] is { Length: > 0 } && SpotifyApi.Same((string?)r["trackName"], bare))
                .Select(r => (Node: r, Off: seconds == 0 ? 0 : Math.Abs(((double?)r!["duration"] ?? 0) - seconds)))
                .Where(r => r.Off <= 3).OrderBy(r => r.Off).FirstOrDefault().Node;
            if (Synced(best) is { } other) return other;
            exact ??= results.FirstOrDefault(r => (string?)r?["plainLyrics"] is { Length: > 0 } && SpotifyApi.Same((string?)r["trackName"], bare));
        }
        return (string?)exact?["plainLyrics"] is { } plain ? Lyrics.Plain(plain, duration) : null;
    }

    private static Lyrics? Synced(JsonNode? n) => (string?)n?["syncedLyrics"] is { Length: > 0 } s ? Lyrics.Parse(s) : null;
}
