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

    /// <summary>Per line when each word starts, at which letter; null: not known (then it is estimated).</summary>
    public IReadOnlyList<(int Letter, TimeSpan At)[]?>? Words { get; init; }

    private static readonly TimeSpan Break = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LongestWord = TimeSpan.FromMilliseconds(900);

    /// <summary>How many letters of this line are sung by now, with a part of the letter that is on its way.</summary>
    public double SungAt(int line, TimeSpan position)
    {
        if (line < 0 || line >= Lines.Count) return 0;
        var (at, text) = Lines[line];
        if (position <= at || text.Length == 0) return 0;
        if (Words?[line] is { Length: > 0 } words)
        {
            int i = words.Length - 1;
            while (i >= 0 && words[i].At > position) i--;
            if (i < 0) return 0;
            int from = words[i].Letter, to = i + 1 < words.Length ? words[i + 1].Letter : text.Length;
            // A word fills until the next one starts; before a pause (and at the end) in the time it takes to sing it.
            var time = TimeSpan.FromMilliseconds(180 + 45 * (to - from));
            if (i + 1 < words.Length)
            {
                var gap = words[i + 1].At - words[i].At;
                time = gap < LongestWord ? gap : time < LongestWord ? time : LongestWord;
            }
            return from + (to - from) * (time <= TimeSpan.Zero ? 1 : Math.Clamp((position - words[i].At) / time, 0, 1));
        }
        // Only the moment of the line is known: at the pace of the letters, and done before the next line.
        var length = TimeSpan.FromMilliseconds(500 + 75 * text.Length);
        if (line + 1 < Lines.Count && (Lines[line + 1].At - at) * 0.9 is var room && room < length) length = room;
        return text.Length * (length <= TimeSpan.Zero ? 1 : Math.Clamp((position - at) / length, 0, 1));
    }

    /// <summary>
    /// Reads LRCLIB's own format ("lyricsfile", a small YAML file), which has the moment of every word. Null when it has none
    /// or looks different from what is expected; the normal lyrics are used then.
    /// </summary>
    public static Lyrics? ParseWords(string file)
    {
        var lines = new List<(TimeSpan At, TimeSpan? End, string Text, (int, TimeSpan)[]? Words)>();
        TimeSpan? start = null, end = null;
        string text = "";
        string? word = null;
        var words = new List<(string Text, TimeSpan At)>();
        void Finish()
        {
            if (start is { } at)
            {
                var built = new System.Text.StringBuilder();
                var moments = new List<(int, TimeSpan)>();
                foreach (var w in words)
                {
                    var clean = Regex.Replace(w.Text, @"\s+", " ");
                    if (built.Length == 0 || built[^1] == ' ') clean = clean.TrimStart();
                    if (clean.Length == 0) continue;
                    if (clean.Trim().Length > 0) moments.Add((built.Length, w.At));
                    built.Append(clean);
                }
                bool ordered = moments.Count > 0 && moments.Zip(moments.Skip(1)).All(p => p.First.Item2 <= p.Second.Item2);
                lines.Add((at, end, ordered ? built.ToString().TrimEnd() : Regex.Replace(text, @"\s+", " ").Trim(), ordered ? moments.ToArray() : null));
            }
            (start, end, text, word) = (null, null, "", null);
            words.Clear();
        }
        bool inside = false;
        foreach (var raw in file.Split('\n'))
        {
            var row = raw.TrimEnd('\r');
            if (!inside) { inside = row == "lines:"; continue; }
            if (row.Length > 0 && row[0] is not (' ' or '-')) break; // the next part of the file
            var m = FileRow.Match(row);
            if (!m.Success) continue;
            bool item = m.Groups[2].Value.Length > 0;
            int depth = m.Groups[1].Length;
            var value = m.Groups[4].Value;
            if (depth == 0 && item) Finish();
            bool ofWord = depth >= 2 && (item || depth >= 4);
            switch (m.Groups[3].Value)
            {
                case "text" when ofWord: word = Scalar(value); break;
                case "text": text = Scalar(value); break;
                case "start_ms" when long.TryParse(value, out var ms):
                    if (!ofWord) start = TimeSpan.FromMilliseconds(ms);
                    else if (word != null) { words.Add((word, TimeSpan.FromMilliseconds(ms))); word = null; }
                    break;
                case "end_ms" when !ofWord && long.TryParse(value, out var ms): end = TimeSpan.FromMilliseconds(ms); break;
            }
        }
        Finish();
        lines = lines.Where(l => l.Text.Length > 0).OrderBy(l => l.At).ToList();
        if (lines.Count == 0 || lines.Count(l => l.Words != null) * 2 < lines.Count) return null;

        // Nobody sings between the end of a line and the next one: a break.
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            var from = i == 0 ? TimeSpan.Zero : lines[i - 1].End ?? lines[i].At;
            if (i > 0 && from < lines[i - 1].At) continue;
            if (lines[i].At - from >= (i == 0 ? Break : Break + TimeSpan.FromSeconds(1))) lines.Insert(i, (i == 0 ? from : from + TimeSpan.FromMilliseconds(400), null, "", null));
        }
        return new Lyrics(true, lines.Select(l => (l.At, l.Text)).ToList()) { Words = lines.Select(l => l.Words).ToList() };
    }

    private static readonly Regex FileRow = new(@"^( *)(- )?(\w+): ?(.*)$", RegexOptions.Compiled);

    private static string Scalar(string v)
    {
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v[1..^1].Replace("''", "'");
        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"')
            try { return JsonNode.Parse(v)?.GetValue<string>() ?? ""; } catch { return v[1..^1]; }
        return v;
    }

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
            var text = Regex.Replace(Stamp.Replace(raw, ""), @"<\d+:[\d.]+>", "");
            text = Regex.Replace(text, @"\s+", " ").Trim();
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
                Log.Write($"lyrics: {title} = {(found == null ? "none" : found.Words != null ? "synced per word" : found.Synced ? "synced" : "plain")} ({found?.Lines.Count ?? 0} lines)");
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
        if (Words(exact) is { } perWord) return perWord;
        var hit = Synced(exact);

        // Another release of the same recording often does have the moments: take the one closest in length.
        var bare = Bare(title);
        var first = artist.Split(new[] { ',', ';', '&' }, StringSplitOptions.TrimEntries)[0];
        foreach (var by in new[] { artist, first }.Distinct())
        {
            await Task.Delay(250);
            if (await Ask($"search?track_name={q(bare)}&artist_name={q(by)}") is not JsonArray results) continue;
            // With the moment of every word, of the same recording: its first line is sung at the same moment.
            foreach (var r in results.Where(r => (bool?)r?["hasWordSync"] == true && SpotifyApi.Same((string?)r["trackName"], bare) && seconds > 0)
                .Select(r => (Node: r, Off: Math.Abs(((double?)r!["duration"] ?? 0) - seconds))).Where(r => r.Off <= 2).OrderBy(r => r.Off).Take(5))
                if (Words(r.Node) is { } w && (hit == null || Math.Abs((First(w) - First(hit)).TotalSeconds) < 1.5)) return w;
            if (hit != null) continue;
            var best = results.Where(r => (string?)r?["syncedLyrics"] is { Length: > 0 } && SpotifyApi.Same((string?)r["trackName"], bare))
                .Select(r => (Node: r, Off: seconds == 0 ? 0 : Math.Abs(((double?)r!["duration"] ?? 0) - seconds)))
                .Where(r => r.Off <= 3).OrderBy(r => r.Off).FirstOrDefault().Node;
            if (Synced(best) is { } other) return other;
            exact ??= results.FirstOrDefault(r => (string?)r?["plainLyrics"] is { Length: > 0 } && SpotifyApi.Same((string?)r["trackName"], bare));
        }
        if (hit != null) return hit;
        return (string?)exact?["plainLyrics"] is { } plain ? Lyrics.Plain(plain, duration) : null;
    }

    private static TimeSpan First(Lyrics l) => l.Lines.FirstOrDefault(x => x.Text.Length > 0).At;

    private static Lyrics? Words(JsonNode? n) =>
        (bool?)n?["hasWordSync"] == true && (string?)n["lyricsfile"] is { Length: > 0 } s ? Lyrics.ParseWords(s) : null;

    private static Lyrics? Synced(JsonNode? n) => (string?)n?["syncedLyrics"] is { Length: > 0 } s ? Lyrics.Parse(s) : null;
}
