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

    /// <summary>Per line when its last word ends; null: not known.</summary>
    public IReadOnlyList<TimeSpan?>? Ends { get; init; }

    /// <summary>The same words with every line that does not fit cut into pieces that do, each with its own moment. Pieces are
    /// about as long as each other and rather end at a comma. <paramref name="width"/>: how much of the room a text takes, 1 is all of it.</summary>
    public Lyrics InPieces(Func<string, double> width)
    {
        var lines = new List<(TimeSpan At, string Text)>();
        var words = new List<(int, TimeSpan)[]?>();
        var ends = new List<TimeSpan?>();
        for (int i = 0; i < Lines.Count; i++)
        {
            var (at, text) = Lines[i];
            var starts = Pieces(text, width);
            var moments = starts.Select(s => s == 0 ? at : MomentOf(i, s)).ToArray();
            for (int p = 0; p < starts.Count; p++)
            {
                int from = starts[p], to = p + 1 < starts.Count ? starts[p + 1] : text.Length;
                lines.Add((moments[p], text[from..to].TrimEnd()));
                words.Add(Words?[i]?.Where(w => w.Letter >= from && w.Letter < to).Select(w => (w.Letter - from, w.At)).ToArray());
                ends.Add(p + 1 < starts.Count ? moments[p + 1] : Ends?[i]);
            }
        }
        return lines.Count == Lines.Count ? this : new Lyrics(Synced, lines) { Words = Words == null ? null : words, Ends = ends };
    }

    /// <summary>When the letter at this place in the line is sung.</summary>
    private TimeSpan MomentOf(int line, int letter)
    {
        if (Words?[line] is { } words)
            foreach (var w in words) if (w.Letter == letter) return w.At;
        TimeSpan from = Lines[line].At, to = line + 1 < Lines.Count ? Lines[line + 1].At : from + TimeSpan.FromSeconds(20);
        for (int n = 0; n < 24; n++) { var mid = (from + to) / 2; if (SungAt(line, mid) < letter) from = mid; else to = mid; }
        return to;
    }

    /// <summary>At which letters the pieces of a line begin.</summary>
    private static List<int> Pieces(string text, Func<string, double> width)
    {
        if (text.Length == 0 || width(text) <= 1) return new() { 0 };
        var at = new List<int> { 0 };
        for (int i = 1; i < text.Length; i++) if (text[i - 1] == ' ' && text[i] != ' ') at.Add(i);
        at.Add(text.Length);
        // The cheapest way to cut it, from the end back: many short pieces and very uneven ones cost more.
        var cost = new double[at.Count];
        var next = new int[at.Count];
        for (int i = at.Count - 2; i >= 0; i--)
        {
            cost[i] = double.MaxValue;
            for (int j = i + 1; j < at.Count; j++)
            {
                var piece = text[at[i]..at[j]].TrimEnd();
                double w = width(piece);
                if (w > 1 && j > i + 1) break; // one word that is too wide still has to go somewhere
                bool comma = j < at.Count - 1 && piece[^1] is ',' or '.' or ';' or '?' or '!' or ')';
                double c = cost[j] + 1 + (1 - w) * (1 - w) - (comma ? 0.25 : 0);
                if (c < cost[i]) { cost[i] = c; next[i] = j; }
            }
        }
        var starts = new List<int>();
        for (int i = 0; i < at.Count - 1; i = next[i]) starts.Add(at[i]);
        return starts;
    }

    private static readonly TimeSpan Break = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LongestWord = TimeSpan.FromMilliseconds(900), LongestHeld = TimeSpan.FromSeconds(6), ShortestEnd = TimeSpan.FromMilliseconds(150);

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
            // A word fills for as long as it is held: until the next one starts, or until the line ends.
            // After a comma the gap can be a pause, so there it takes no longer than the word normally does.
            bool last = i + 1 == words.Length;
            var until = last ? Ends?[line] ?? TimeSpan.MaxValue : words[i + 1].At;
            var normal = TimeSpan.FromMilliseconds(180 + 45 * (to - from));
            var time = until == TimeSpan.MaxValue ? normal : until - words[i].At;
            var word = text.AsSpan(from, to - from).TrimEnd();
            if (last) time = time < ShortestEnd ? ShortestEnd : time;
            else if (word.Length > 0 && char.IsPunctuation(word[^1]) && word[^1] != '\'' && time > LongestWord) time = normal > LongestWord ? normal : LongestWord;
            if (time > LongestHeld) time = LongestHeld;
            return from + (to - from) * (time <= TimeSpan.Zero ? 1 : Math.Clamp((position - words[i].At) / time, 0, 1));
        }
        // Only the moment of the line is known. Measured on 700 lines that do have their words: a line takes about this long,
        // at most 80% of the time to the next one, and its last word is held almost twice as long as the others.
        var length = TimeSpan.FromMilliseconds(700 + 95 * text.Length);
        if (line + 1 < Lines.Count && (Lines[line + 1].At - at) * 0.8 is var room && room < length) length = room;
        if (length <= TimeSpan.Zero) return text.Length;
        double done = Math.Clamp((position - at) / length, 0, 1);
        int cut = text.LastIndexOf(' ') + 1;
        if (cut == 0) return text.Length * done;
        double before = cut, end = (text.Length - cut) * 1.8, turn = before / (before + end);
        return done < turn ? cut * done / turn : cut + (text.Length - cut) * (done - turn) / (1 - turn);
    }

    /// <summary>
    /// The moments of the words from another version of the song (a single, a longer mix), line by line: the same line is sung
    /// at the same pace there. Null when the pace differs, as in a cover or a live version, or when few lines are the same.
    /// </summary>
    public Lyrics? WithWordsOf(Lyrics other)
    {
        if (!Synced || other.Words == null) return null;
        TimeSpan Gap(Lyrics l, int i) => i + 1 < l.Lines.Count ? l.Lines[i + 1].At - l.Lines[i].At : TimeSpan.Zero;
        var found = new List<(int, TimeSpan)[]?>();
        var ends = new List<TimeSpan?>();
        var paces = new List<double>();
        int sung = 0, matched = 0;
        for (int i = 0; i < Lines.Count; i++)
        {
            found.Add(null);
            ends.Add(null);
            if (Lines[i].Text.Length == 0) continue;
            sung++;
            var mine = Tokens(Lines[i].Text);
            (double Score, int Line, int[] Pairs)? best = null;
            for (int o = 0; o < other.Lines.Count; o++)
            {
                if (other.Words[o] == null) continue;
                var pairs = Pair(mine, Tokens(other.Lines[o].Text));
                double same = pairs.Count(p => p >= 0) / (double)Math.Max(mine.Count, Tokens(other.Lines[o].Text).Count);
                if (same < 0.7) continue;
                // A chorus comes back: take the time it is followed at the same distance.
                double off = Math.Abs((Gap(this, i) - Gap(other, o)).TotalSeconds);
                double score = same - Math.Min(off, 5) * 0.05;
                if (best == null || score > best.Value.Score) best = (score, o, pairs);
            }
            if (best is not { } b) continue;
            var theirs = Tokens(other.Lines[b.Line].Text);
            var origin = other.Lines[b.Line].At;
            TimeSpan? MomentOf(int k)
            {
                if (b.Pairs[k] < 0) return null;
                var words = other.Words[b.Line]!;
                foreach (var w in words) if (w.Letter == theirs[b.Pairs[k]].At) return w.At - origin;
                return null;
            }
            var at = mine.Select((_, k) => MomentOf(k)).ToArray();
            at[0] ??= TimeSpan.Zero;
            // Words that are not in the other version are spread between their neighbours.
            for (int k = 1; k < at.Length; k++)
            {
                if (at[k] != null) continue;
                int next = Array.FindIndex(at, k, x => x != null);
                at[k] = next < 0 ? at[k - 1] + TimeSpan.FromMilliseconds(250) : at[k - 1] + (at[next] - at[k - 1]) / (next - k + 1);
            }
            if (at.Zip(at.Skip(1)).Any(p => p.First > p.Second)) continue;
            var end = other.Ends?[b.Line] is { } e ? e - origin : at[^1]!.Value + TimeSpan.FromMilliseconds(400);
            var room = Gap(this, i);
            double fit = room > TimeSpan.Zero && end > room ? room / end : 1;
            if (i + 1 < Lines.Count && b.Line + 1 < other.Lines.Count && Lines[i + 1].Text.Length > 0
                && Tokens(Lines[i + 1].Text).Select(t => t.Word).SequenceEqual(Tokens(other.Lines[b.Line + 1].Text).Select(t => t.Word)) && Gap(other, b.Line) > TimeSpan.Zero)
                paces.Add(room / Gap(other, b.Line));
            var start = Lines[i].At;
            found[i] = mine.Select((t, k) => (t.At, start + at[k]!.Value * fit)).ToArray();
            ends[i] = start + end * fit;
            matched++;
        }
        if (matched * 2 < sung || paces.Count < 3) return null;
        paces.Sort();
        if (paces[paces.Count / 2] is < 0.94 or > 1.06) return null;
        return this with { Words = found, Ends = ends };
    }

    /// <summary>All of it this much later.</summary>
    public Lyrics Later(TimeSpan by)
    {
        TimeSpan To(TimeSpan at) => at <= TimeSpan.Zero ? at : at + by < TimeSpan.Zero ? TimeSpan.Zero : at + by;
        return new(Synced, Lines.Select(l => (To(l.At), l.Text)).ToList())
        {
            Words = Words?.Select(w => w?.Select(x => (x.Letter, To(x.At))).ToArray()).ToList(),
            Ends = Ends?.Select(e => e is { } at ? To(at) : (TimeSpan?)null).ToList(),
        };
    }

    /// <summary>How much later the same lines are sung here than in another version, when that is the same nearly everywhere: a longer
    /// intro. Null when it differs from line to line.</summary>
    public TimeSpan? LaterThan(Lyrics other)
    {
        string Bare(string s) => string.Concat(Tokens(s).Select(t => t.Word));
        // Only lines that come once: of a chorus it is not known which one it is.
        Dictionary<string, TimeSpan> Once(Lyrics l) => l.Lines.Where(x => x.Text.Length > 8).GroupBy(x => Bare(x.Text)).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().At);
        var theirs = Once(other);
        var off = Once(this).Where(x => theirs.ContainsKey(x.Key)).Select(x => (x.Value - theirs[x.Key]).TotalSeconds).Order().ToList();
        if (off.Count < 6) return null;
        double middle = off[off.Count / 2];
        return off.Count(o => Math.Abs(o - middle) < .6) >= off.Count * .7 ? TimeSpan.FromSeconds(middle) : null;
    }

    /// <summary>The words of a line as letters and digits only, with where they start.</summary>
    private static List<(string Word, int At)> Tokens(string text)
    {
        var list = new List<(string, int)>();
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == ' ') { i++; continue; }
            int from = i;
            while (i < text.Length && text[i] != ' ') i++;
            list.Add((new string(text[from..i].Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant(), from));
        }
        return list;
    }

    /// <summary>For each word of a the same word in b, in order (longest common part); -1: not there.</summary>
    private static int[] Pair(List<(string Word, int At)> a, List<(string Word, int At)> b)
    {
        var n = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
            for (int j = b.Count - 1; j >= 0; j--)
                n[i, j] = a[i].Word == b[j].Word ? n[i + 1, j + 1] + 1 : Math.Max(n[i + 1, j], n[i, j + 1]);
        var pairs = Enumerable.Repeat(-1, a.Count).ToArray();
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
            if (a[i].Word == b[j].Word) pairs[i++] = j++;
            else if (n[i + 1, j] >= n[i, j + 1]) i++;
            else j++;
        return pairs;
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
        return new Lyrics(true, lines.Select(l => (l.At, l.Text)).ToList()) { Words = lines.Select(l => l.Words).ToList(), Ends = lines.Select(l => l.End).ToList() };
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

#if TEST
    private static readonly string Server = Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_API") + "/lyrics/";
#else
    private const string Server = "https://lrclib.net/api/";
#endif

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
        using var r = await Http.GetAsync(Server + path);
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
        bool looked = false;
        foreach (var by in new[] { artist, first }.Distinct())
        {
            await Task.Delay(250);
            if (await Ask($"search?track_name={q(bare)}&artist_name={q(by)}") is not JsonArray results) continue;
            // With the moment of every word, of the same recording: its first line is sung at the same moment.
            foreach (var r in results.Where(r => (bool?)r?["hasWordSync"] == true && SpotifyApi.Same((string?)r["trackName"], bare) && seconds > 0)
                .Select(r => (Node: r, Off: Math.Abs(((double?)r!["duration"] ?? 0) - seconds))).Where(r => r.Off <= 2).OrderBy(r => r.Off).Take(5))
                if (Words(r.Node) is { } w && (hit == null || Math.Abs((First(w) - First(hit)).TotalSeconds) < 1.5)) return w;
            if (hit != null)
            {
                if (!looked) hit = ForIntro(hit, (double?)exact?["duration"] ?? 0, duration.TotalSeconds, results);
                looked = true;
                // Only another version has the words: use its pace for the lines of this one.
                foreach (var r in results.Where(r => (bool?)r?["hasWordSync"] == true && SpotifyApi.Same((string?)r["trackName"], bare)).Take(6))
                    if (Words(r) is { } w && hit.WithWordsOf(w) is { } filled) return filled;
                continue;
            }
            var best = results.Where(r => (string?)r?["syncedLyrics"] is { Length: > 0 } && SpotifyApi.Same((string?)r["trackName"], bare))
                .Select(r => (Node: r, Off: seconds == 0 ? 0 : Math.Abs(((double?)r!["duration"] ?? 0) - seconds)))
                .Where(r => r.Off <= 3).OrderBy(r => r.Off).FirstOrDefault().Node;
            if (Synced(best) is { } other) return other;
            exact ??= results.FirstOrDefault(r => (string?)r?["plainLyrics"] is { Length: > 0 } && SpotifyApi.Same((string?)r["trackName"], bare));
        }
        if (hit != null) return hit;
        return (string?)exact?["plainLyrics"] is { } plain ? Lyrics.Plain(plain, duration) : null;
    }

    /// <summary>
    /// A version with a longer intro (a music video) comes in several lengths. When the text is for one that is a little shorter or
    /// longer than this one, and another version shows that its extra time is all in the intro, then so is that difference.
    /// </summary>
    private static Lyrics ForIntro(Lyrics hit, double length, double real, JsonArray results)
    {
        double miss = real - length;
        if (length <= 0 || Math.Abs(miss) is < .3 or > 3) return hit;
        foreach (var r in results.Where(r => (string?)r?["syncedLyrics"] is { Length: > 0 } && Math.Abs(length - ((double?)r["duration"] ?? 0)) is > 2.5 and < 60)
            .Take(20))
            if (Synced(r) is { } other && hit.LaterThan(other) is { } later && Math.Abs(later.TotalSeconds) > 2 && Math.Abs(later.TotalSeconds - (length - (double)r!["duration"]!)) < 1)
            {
                Log.Write($"lyrics: intro {later.TotalSeconds:0.0} s longer, text {miss:0.0} s later");
                return hit.Later(TimeSpan.FromSeconds(miss));
            }
        return hit;
    }

    private static TimeSpan First(Lyrics l) => l.Lines.FirstOrDefault(x => x.Text.Length > 0).At;

    private static Lyrics? Words(JsonNode? n) =>
        (bool?)n?["hasWordSync"] == true && (string?)n["lyricsfile"] is { Length: > 0 } s ? Lyrics.ParseWords(s) : null;

    private static Lyrics? Synced(JsonNode? n) => (string?)n?["syncedLyrics"] is { Length: > 0 } s ? Lyrics.Parse(s) : null;
}
