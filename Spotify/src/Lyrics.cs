using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GameVolume;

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
        return lines.Count == 0 ? null : new Lyrics(true, lines.OrderBy(l => l.Item1).ToList());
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

/// <summary>Draws the lyrics for one or more dials next to each other, or for a key.</summary>
internal static class LyricsArt
{
    /// <summary>Volume shown at the bottom while it is turned; null: no volume.</summary>
    internal sealed record Options(string Align, bool Spread, int? Volume = null, bool Muted = false);

    private const int Scale = 2;

    /// <summary>The picture over <paramref name="dials"/> screens, cut into one data URL per dial.</summary>
    public static string[] Dials(string previous, string current, string next, bool highlight, int dials, Options o)
    {
        using var bmp = Paint(200 * dials, 100, 12, 11, dials > 1 ? new[] { 24, 20, 17 } : new[] { 17, 15, 13 }, dials > 1 ? 15 : 12,
            previous, current, next, highlight, o);
        return Enumerable.Range(0, dials).Select(i => Url(bmp, new Rectangle(i * 200 * Scale, 0, 200 * Scale, 100 * Scale))).ToArray();
    }

    public static string Key(string previous, string current, string next, bool highlight)
    {
        using var bmp = Paint(72, 72, 4, 4, new[] { 13, 11, 10 }, 9, previous, current, next, highlight, new Options("center", false), Color.Black);
        return Url(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
    }

    private static string Url(Bitmap bmp, Rectangle part)
    {
        using var cut = bmp.Clone(part, PixelFormat.Format32bppArgb);
        using var ms = new MemoryStream();
        cut.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static Bitmap Paint(int width, int height, int padX, int padY, int[] sizes, int small,
        string previous, string current, string next, bool highlight, Options o, Color? back = null)
    {
        var bmp = new Bitmap(width * Scale, height * Scale, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(back ?? Color.Transparent);
        g.ScaleTransform(Scale, Scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        var area = new RectangleF(padX, padY, width - 2 * padX, height - 2 * padY);
        if (o.Volume is { } volume)
        {
            Volume(g, area, volume, o.Muted);
            area.Height -= 36;
            previous = next = "";
        }
        if (current.Length == 0) current = "♪";

        // The largest size at which the line fits: two rows, one more in each smaller size.
        Font font = null!;
        List<string> rows = new();
        int maxRows = 0;
        for (int i = 0; i < sizes.Length; i++)
        {
            font?.Dispose();
            font = new Font("Segoe UI", sizes[i], highlight ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            maxRows = Math.Max(1, Math.Min(i + 2, (int)(area.Height / (sizes[i] * 1.25f))));
            rows = Wrap(g, current, font, area.Width);
            if (rows.Count <= maxRows) break;
        }
        if (rows.Count > maxRows)
        {
            var rest = string.Join(' ', rows.Skip(maxRows - 1));
            rows = rows.Take(maxRows - 1).Append(Cut(g, rest, font, area.Width)).ToList();
        }
        using var sideFont = new Font("Segoe UI", small, GraphicsUnit.Pixel);
        float row = font.Size * 1.25f, side = small * 1.35f, gap = 2, currentHeight = rows.Count * row;
        float room = area.Height - currentHeight;
        bool showNext = next.Length > 0 && room >= side + gap;
        bool showPrevious = previous.Length > 0 && room >= 2 * (side + gap);
        float block = currentHeight + (showPrevious ? side + gap : 0) + (showNext ? side + gap : 0);
        float y = area.Y + (area.Height - block) / 2 + (showPrevious ? side + gap : 0);
        if (o.Spread && (showPrevious || showNext))
        {
            float top = showPrevious ? side + gap : 0, bottom = showNext ? side + gap : 0;
            y = area.Y + top + (area.Height - top - bottom - currentHeight) / 2;
        }
        using var white = new SolidBrush(Color.White);
        using var grey = new SolidBrush(Color.FromArgb(highlight ? 125 : 255, 255, 255, 255));
        void Line(string text, Font f, Brush b, float atY)
        {
            float w = Width(g, text, f);
            float x = o.Align == "center" ? area.X + (area.Width - w) / 2 : o.Align == "right" ? area.Right - w : area.X;
            g.DrawString(text, f, b, x, atY, StringFormat.GenericTypographic);
        }
        if (showPrevious) Line(Cut(g, previous, sideFont, area.Width), sideFont, grey, o.Spread ? area.Y : y - side - gap);
        for (int i = 0; i < rows.Count; i++) Line(rows[i], font, white, y + i * row);
        if (showNext) Line(Cut(g, next, sideFont, area.Width), sideFont, grey, o.Spread ? area.Bottom - side : y + currentHeight + gap);
        font.Dispose();
        return bmp;
    }

    /// <summary>The volume where the other dials have it: speaker bottom left, percentage bottom right, the bar below.</summary>
    private static void Volume(Graphics g, RectangleF area, int volume, bool muted)
    {
        using var icon = KeyArt.Glyph(muted || volume == 0 ? "volumeOff" : "volumeUp", Color.White, 40);
        g.DrawImage(icon, area.X, 57, 20, 20);
        using var font = new Font("Segoe UI", 16, GraphicsUnit.Pixel);
        var text = muted ? "Mute" : volume + "%";
        g.DrawString(text, font, Brushes.White, area.Right - Width(g, text, font), 56, StringFormat.GenericTypographic);
        using var track = new SolidBrush(Color.FromArgb(0x4D, 0x4D, 0x4D));
        using var fill = new SolidBrush(muted ? Color.FromArgb(0x55, 0x55, 0x55) : Color.White);
        using (var p = PanelArt.Rounded(new RectangleF(area.X, 81, area.Width, 8), 4)) g.FillPath(track, p);
        if (volume > 0) using (var p = PanelArt.Rounded(new RectangleF(area.X, 81, Math.Max(8, area.Width * volume / 100f), 8), 4)) g.FillPath(fill, p);
    }

    internal static float Width(Graphics g, string s, Font f) => g.MeasureString(s, f, int.MaxValue, StringFormat.GenericTypographic).Width;

    internal static string Cut(Graphics g, string s, Font f, float room)
    {
        if (Width(g, s, f) <= room) return s;
        for (int n = s.Length - 1; n > 0; n--)
            if (Width(g, s[..n].TrimEnd() + "…", f) <= room) return s[..n].TrimEnd() + "…";
        return "…";
    }

    internal static List<string> Wrap(Graphics g, string text, Font f, float room)
    {
        var rows = new List<string>();
        var row = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var with = row.Length == 0 ? word : row + " " + word;
            if (Width(g, with, f) <= room) { row = with; continue; }
            if (row.Length > 0) rows.Add(row);
            row = word;
            while (row.Length > 1 && Width(g, row, f) > room) // one long word, or a language without spaces
            {
                int n = row.Length - 1;
                while (n > 1 && Width(g, row[..n], f) > room) n--;
                rows.Add(row[..n]);
                row = row[n..];
            }
        }
        if (row.Length > 0) rows.Add(row);
        return rows;
    }
}
