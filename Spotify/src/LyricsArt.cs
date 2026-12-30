using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using GameVolume;

namespace StanSpotify;

/// <summary>
/// The lyrics screen, like the one in Spotify: a background in the color of the cover, the line that is sung in white
/// with the ones around it fainter, all in one column that glides up. Drawn over one dial or several side by side.
/// </summary>
internal static class LyricsArt
{
    /// <summary><paramref name="Volume"/>: shown at the bottom while it is turned; null: not.
    /// <paramref name="Lines"/>: three = the line now large, one small line above and below; otherwise the column.
    /// <paramref name="Seek"/>: how far the song is (0-1) while you turn through it, with <paramref name="Time"/> beside the bar.</summary>
    internal sealed record Options(int Dials = 1, string Align = "left", string Size = "normal", int? Volume = null, bool Muted = false,
        string Lines = "all", double? Seek = null, string Time = "");

    private const int Scale = 2;
    private const string Face = "Segoe UI Variable Display Semib", FallbackFace = "Segoe UI Semibold";
    private static readonly string FontName = Exists(Face) ? Face : FallbackFace;

    internal static bool Exists(string name)
    {
        using var f = new Font(name, 12, GraphicsUnit.Pixel);
        return f.Name == name;
    }

    // ---------- the words ----------

    /// <summary>One line of the song as it is drawn: its rows in its own letter size, and where it stands in the column.</summary>
    private sealed record Block(string[] Rows, int[] Starts, float Size, float Y, float Height);

    private static readonly Dictionary<string, (Lyrics Lyrics, Block[] Blocks)> Columns = new();

    /// <summary>All lines below each other. Every line keeps its letter size and rows, so gliding never makes it jump.</summary>
    private static Block[] Column(Lyrics lyrics, float width, float size, int maxRows, float gap)
    {
        var key = $"{width}|{size}|{maxRows}";
        lock (Columns)
            if (Columns.TryGetValue(key, out var known) && ReferenceEquals(known.Lyrics, lyrics)) return known.Blocks;
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        var blocks = new Block[lyrics.Lines.Count];
        float y = 0;
        for (int i = 0; i < blocks.Length; i++)
        {
            var text = lyrics.Lines[i].Text;
            float own = size;
            string[] rows = { "" };
            if (text.Length > 0)
                while (true)
                {
                    using var font = new Font(FontName, own, GraphicsUnit.Pixel);
                    var wrapped = Wrap(g, text, font, width);
                    if (wrapped.Count > maxRows && own > size * 0.75f) { own -= 1; continue; }
                    if (wrapped.Count > maxRows)
                        wrapped = wrapped.Take(maxRows - 1).Append(Cut(g, string.Join(' ', wrapped.Skip(maxRows - 1)), font, width)).ToList();
                    rows = wrapped.ToArray();
                    break;
                }
            float height = rows.Length * own * 1.2f;
            blocks[i] = new Block(rows, Starts(text, rows), own, y, height);
            y += height + gap;
        }
        lock (Columns) { if (Columns.Count > 8) Columns.Clear(); Columns[key] = (lyrics, blocks); }
        return blocks;
    }

    /// <summary>At which letter of the line each row begins.</summary>
    private static int[] Starts(string text, string[] rows)
    {
        var starts = new int[rows.Length];
        int at = 0;
        for (int r = 0; r < rows.Length; r++)
        {
            while (at < text.Length && text[at] == ' ') at++;
            starts[r] = at;
            at += rows[r].Length;
        }
        return starts;
    }

    private static readonly object CacheLock = new();
    private static string _cacheKey = "";
    private static string[] _cache = Array.Empty<string>();
    private static Lyrics? _cacheLyrics;

    /// <summary>The words for dial <paramref name="at"/> of the row, on nothing. <paramref name="position"/>: the line in the middle, 2.5 is halfway to the next.
    /// <paramref name="sung"/>: the moment in the song, up to where the words are white; null: the whole line in the middle is.</summary>
    public static string Text(Lyrics lyrics, double position, TimeSpan? sung, int dots, double fade, int at, Options o)
    {
        // Between words nothing changes: the moment itself is not in the key, but how far the lines are.
        int near = (int)Math.Floor(position);
        var key = $"{position}|{(sung is { } m ? $"{lyrics.SungAt(near, m):0.00} {lyrics.SungAt(near + 1, m):0.00}" : "")}|{dots}|{fade}|{o}";
        lock (CacheLock)
        {
            if (key != _cacheKey || !ReferenceEquals(lyrics, _cacheLyrics))
            {
                using var bmp = new Bitmap(200 * o.Dials * Scale, 100 * Scale, PixelFormat.Format32bppArgb);
                using (var g = Canvas(bmp))
                {
                    float size = (o.Dials > 1 ? 25 : 16.5f) * o.Size switch { "small" => 0.85f, "large" => 1.18f, _ => 1f };
                    var area = new RectangleF(16, 9, 200 * o.Dials - 32, 82);
                    bool bar = o.Volume != null || o.Seek != null;
                    // With a bar below it only the line now is left, in the room above the bar.
                    if (o.Lines is "three" or "two") Three(g, bar ? area with { Height = 46 } : area, lyrics, position, sung, dots, o, bar ? fade * 0.7 : fade, alone: bar);
                    else Words(g, area, lyrics, position, sung, dots, size, 3, o.Align, bar ? fade * 0.5 : fade);
                }
                FadeEdges(bmp, 9 * Scale, (o.Volume == null && o.Seek == null ? 91 : 56) * Scale, (o.Lines is "three" or "two" ? 4 : 10) * Scale);
                if (o.Seek is { } seek) using (var g = Canvas(bmp)) Seek(g, new RectangleF(16, 0, 200 * o.Dials - 32, 100), seek, o.Time);
                if (o.Volume is { } volume) using (var g = Canvas(bmp)) Volume(g, new RectangleF(12, 0, 200 * o.Dials - 24, 100), volume, o.Muted);
                _cache = Slices(bmp, o.Dials);
                _cacheKey = key;
                _cacheLyrics = lyrics;
            }
            return _cache[Math.Clamp(at, 0, _cache.Length - 1)];
        }
    }

    private static Graphics Canvas(Bitmap bmp)
    {
        var g = Graphics.FromImage(bmp);
        g.ScaleTransform(Scale, Scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias; // letters keep their shape while they move
        return g;
    }

    private static void Words(Graphics g, RectangleF area, Lyrics lyrics, double position, TimeSpan? sung, int dots, float size, int maxRows, string align, double strength)
    {
        var blocks = Column(lyrics, area.Width, size, maxRows, size * 0.42f);
        position = Math.Clamp(position, 0, blocks.Length - 1);
        int low = (int)Math.Floor(position), high = Math.Min(low + 1, blocks.Length - 1);
        float part = (float)(position - low);
        float Middle(Block b) => b.Y + b.Height / 2;
        float top = area.Y + area.Height / 2 - (Middle(blocks[low]) * (1 - part) + Middle(blocks[high]) * part);

        for (int i = Math.Max(0, low - 4); i < Math.Min(blocks.Length, low + 6); i++)
        {
            var b = blocks[i];
            float y = top + b.Y;
            if (y > area.Bottom || y + b.Height < area.Y) continue;
            // 1 for the line that is sung, 0 for the others; in between while they change places.
            double focus = lyrics.Synced ? Math.Clamp(1 - Math.Abs(i - position), 0, 1) : 0.75;
            bool words = sung != null && lyrics.Synced;
            // Word by word the other lines stay a bit fainter than what is still to be sung of this one.
            Color White(double part) => Color.FromArgb((int)(255 * strength * part), 255, 255, 255);
            var full = White(0.5 + 0.5 * focus);
            var rest = White(0.42 + 0.1 * focus);
            double letters = words ? lyrics.SungAt(i, sung!.Value) : 0;
            using var brush = new SolidBrush(full);
            float zoom = 0.93f + 0.07f * (float)focus;
            float anchor = align == "center" ? area.X + area.Width / 2 : align == "right" ? area.Right : area.X;
            var state = g.Save();
            g.TranslateTransform(anchor, y + b.Height / 2);
            g.ScaleTransform(zoom, zoom);
            if (lyrics.Lines[i].Text.Length == 0) DrawDots(g, size, align, focus, dots, strength);
            else
            {
                using var font = new Font(FontName, b.Size, GraphicsUnit.Pixel);
                float rowHeight = b.Size * 1.2f;
                for (int r = 0; r < b.Rows.Length; r++)
                {
                    var row = b.Rows[r];
                    float w = align == "left" && !words ? 0 : Width(g, row, font);
                    float x = align == "center" ? -w / 2 : align == "right" ? -w : 0, rowY = -b.Height / 2 + r * rowHeight - b.Size * 0.07f;
                    if (!words) { g.DrawString(row, font, brush, x, rowY, StringFormat.GenericTypographic); continue; }
                    using var light = Light(g, row, font, x, w, letters - b.Starts[r], b.Size, White(0.42 + 0.58 * focus), rest);
                    g.DrawString(row, font, light, x, rowY, StringFormat.GenericTypographic);
                }
            }
            g.Restore(state);
        }
    }

    // ---------- three lines ----------

    private static float LargeOf(int dials, string size) => (dials > 1 ? 32 : 21) * size switch { "small" => 0.86f, "large" => 1.12f, _ => 1f };

    private static (Lyrics From, string Key, Lyrics Cut)? _pieces;

    /// <summary>The lyrics cut so that every line fits on one row in large letters: a long line comes by in pieces, one after the other.</summary>
    public static Lyrics Pieces(Lyrics lyrics, int dials, string size)
    {
        var key = $"{dials}|{size}";
        lock (Pairs)
        {
            if (_pieces is { } p && ReferenceEquals(p.From, lyrics) && p.Key == key) return p.Cut;
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using var font = new Font(FontName, LargeOf(dials, size) * 0.7f, GraphicsUnit.Pixel);
            float room = 200 * dials - 32;
            var cut = lyrics.InPieces(text => Width(g, text, font) / room);
            _pieces = (lyrics, key, cut);
            return cut;
        }
    }

    /// <summary>A line in its two sizes: large with its rows while it is sung, small on one row before and after.</summary>
    private sealed record Pair(string[] Rows, int[] Starts, float Size, string Small);

    private static readonly Dictionary<string, (Lyrics Lyrics, Dictionary<int, Pair> Lines)> Pairs = new();

    private static Pair PairOf(Graphics g, Lyrics lyrics, int i, float width, float large, float small)
    {
        var key = $"{width}|{large}|{small}";
        if (!Pairs.TryGetValue(key, out var known) || !ReferenceEquals(known.Lyrics, lyrics))
        {
            if (Pairs.Count > 6) Pairs.Clear();
            Pairs[key] = known = (lyrics, new());
        }
        if (known.Lines.TryGetValue(i, out var pair)) return pair;
        var text = lyrics.Lines[i].Text;
        using var smallFont = new Font(FontName, small, GraphicsUnit.Pixel);
        // One row as long as it fits in letters that still read well from a distance; else two rows.
        float own = large, two = large * 0.68f;
        List<string> rows;
        while (true)
        {
            using var font = new Font(FontName, own, GraphicsUnit.Pixel);
            if (Width(g, text, font) <= width) { rows = new() { text }; break; }
            if (own - 1 >= two) { own -= 1; continue; }
            rows = Wrap(g, text, font, width);
            if (rows.Count <= 2) break;
            if (own > large * 0.5f) { own -= 1; continue; }
            rows = new() { rows[0], Cut(g, string.Join(' ', rows.Skip(1)), font, width) };
            break;
        }
        var all = rows.ToArray();
        return known.Lines[i] = new Pair(all, Starts(text, all), own, Cut(g, text, smallFont, width));
    }

    /// <summary>
    /// The line that is sung large in the middle, the one before and the one after small above and below it. With "two" the one
    /// before goes away, so the next one can be large enough to read along.
    /// </summary>
    private static void Three(Graphics g, RectangleF area, Lyrics lyrics, double position, TimeSpan? sung, int dots, Options o, double strength, bool alone)
    {
        float part = o.Size switch { "small" => 0.86f, "large" => 1.12f, _ => 1f };
        float large = LargeOf(o.Dials, o.Size), small = (o.Dials > 1 ? 14 : 12) * Math.Min(part, 1.05f);
        bool two = o.Lines == "two" && !alone;
        if (two) small = (o.Dials > 1 ? 22 : 15) * Math.Min(part, 1f);
        double soft = two ? 0.68 : 0.55;
        position = Math.Clamp(position, 0, lyrics.Lines.Count - 1);
        int low = (int)Math.Floor(position);
        for (int i = Math.Max(0, low - 1); i <= Math.Min(lyrics.Lines.Count - 1, low + 2); i++)
        {
            double away = i - position, focus = Math.Clamp(1 - Math.Abs(away), 0, 1);
            double seen = strength * Math.Clamp(2 - Math.Abs(away), 0, 1); // the line after next comes up from nothing
            if (two && away < 0) seen = strength * Math.Clamp(1 + away * 1.5, 0, 1);
            if (alone) seen *= focus;
            if (seen <= 0) continue;
            var pair = PairOf(g, lyrics, i, area.Width, large, small);
            float aside = area.Height / 2 - small * 0.8f; // the small ones stand at the top and bottom edge
            float y = area.Y + area.Height / 2 + (float)Math.Clamp(away, -1.4, 1.4) * aside;
            if (two) y = area.Y + area.Height * 0.31f + (float)(away < 0 ? away * 30 : Math.Min(away, 1.5) * area.Height * 0.465f);
            float anchor = o.Align == "center" ? area.X + area.Width / 2 : o.Align == "right" ? area.Right : area.X;
            Color White(double p) => Color.FromArgb((int)(255 * Math.Clamp(seen * p, 0, 1)), 255, 255, 255);
            void Row(string row, float size, float at, Func<Font, float, float, Brush> brush)
            {
                using var font = new Font(FontName, size, GraphicsUnit.Pixel);
                float w = Width(g, row, font), x = anchor - (o.Align == "center" ? w / 2 : o.Align == "right" ? w : 0);
                using var b = brush(font, x, w);
                g.DrawString(row, font, b, x, at - size * 0.67f, StringFormat.GenericTypographic);
            }
            if (lyrics.Lines[i].Text.Length == 0)
            {
                var state = g.Save();
                g.TranslateTransform(anchor, y);
                DrawDots(g, small + (large - small) * (float)focus * 0.7f, o.Align, focus, dots, seen);
                g.Restore(state);
                continue;
            }
            bool words = sung != null && lyrics.Synced;
            double letters = words ? lyrics.SungAt(i, sung!.Value) : 0;
            if (pair.Rows.Length == 1)
            {
                // Grows from small to large while it moves to the middle.
                float size = two && away < 0 ? pair.Size : small + (pair.Size - small) * (float)focus;
                bool cut = focus < 0.02 && !(two && away < 0);
                Row(cut ? pair.Small : pair.Rows[0], size, y, (font, x, w) => words && !cut
                    ? Light(g, pair.Rows[0], font, x, w, letters, size, White(soft + (1 - soft) * focus), White(soft - (soft - 0.5) * focus))
                    : new SolidBrush(White(soft + (1 - soft) * focus)));
                continue;
            }
            // Two rows can not grow out of one: the small line turns into the large one.
            if (focus < 1) Row(pair.Small, small, y, (_, _, _) => new SolidBrush(White(soft * (1 - focus))));
            if (focus <= 0) continue;
            for (int r = 0; r < 2; r++)
            {
                int row = r;
                Row(pair.Rows[r], pair.Size, y + (r - 0.5f) * pair.Size * 1.08f, (font, x, w) => words
                    ? Light(g, pair.Rows[row], font, x, w, letters - pair.Starts[row], pair.Size, White(focus), White(0.5 * focus))
                    : new SolidBrush(White(focus)));
            }
        }
    }

    /// <summary>Turning through the song: the time and a timeline at the bottom.</summary>
    private static void Seek(Graphics g, RectangleF area, double part, string time)
    {
        using var font = new Font("Segoe UI", 16, GraphicsUnit.Pixel);
        g.DrawString(time, font, Brushes.White, area.X + (area.Width - Width(g, time, font)) / 2, 56, StringFormat.GenericTypographic);
        using var track = new SolidBrush(Color.FromArgb(80, 255, 255, 255));
        using var fill = new SolidBrush(Color.White);
        using (var p = PanelArt.Rounded(new RectangleF(area.X, 80, area.Width, 7), 3.4f)) g.FillPath(track, p);
        using (var p = PanelArt.Rounded(new RectangleF(area.X, 80, Math.Max(7, area.Width * (float)Math.Clamp(part, 0, 1)), 7), 3.4f)) g.FillPath(fill, p);
    }

    /// <summary>White up to the letter that is sung, with a soft edge, and grey after it.</summary>
    private static Brush Light(Graphics g, string row, Font font, float x, float width, double letters, float size, Color sung, Color rest)
    {
        if (letters <= 0 || width <= 0) return new SolidBrush(rest);
        if (letters >= row.Length) return new SolidBrush(sung);
        int whole = (int)letters;
        float before = whole == 0 ? 0 : Width(g, row[..whole], font), after = Width(g, row[..(whole + 1)], font);
        float soft = size * 0.9f;
        // The edge runs from before the first letter to past the last one, so both ends are reached smoothly.
        float edge = (before + (after - before) * (float)(letters - whole)) / width * (width + soft) - soft;
        float left = Math.Min(0, edge) - 2, right = Math.Max(width, edge + soft) + 2, all = right - left;
        return new LinearGradientBrush(new RectangleF(x + left, -500, all, 1000), sung, rest, LinearGradientMode.Horizontal)
        {
            InterpolationColors = new ColorBlend
            {
                Colors = new[] { sung, sung, rest, rest },
                Positions = new[] { 0, (edge - left) / all, (edge + soft - left) / all, 1 },
            },
        };
    }

    /// <summary>Nobody sings: three dots that light up one by one until the next line.</summary>
    private static void DrawDots(Graphics g, float size, string align, double focus, int step, double strength)
    {
        float d = size * 0.5f, gap = size * 0.42f, width = 3 * d + 2 * gap;
        float x = align == "center" ? -width / 2 : align == "right" ? -width : 0;
        for (int i = 0; i < 3; i++)
        {
            double lit = focus * Math.Clamp(step / 4.0 - i, 0, 1);
            using var brush = new SolidBrush(Color.FromArgb((int)(255 * strength * (0.3 + 0.7 * lit)), 255, 255, 255));
            float now = d * (0.85f + 0.15f * (float)lit);
            g.FillEllipse(brush, x + i * (d + gap) + (d - now) / 2, -now / 2, now, now);
        }
    }

    /// <summary>Lines melt away at the top and bottom instead of being cut.</summary>
    private static void FadeEdges(Bitmap bmp, int top, int bottom, int length)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var line = new byte[data.Stride];
            for (int y = 0; y < bmp.Height; y++)
            {
                double keep = Math.Clamp(Math.Min(y - top, bottom - 1 - y) / (double)length, 0, 1);
                if (keep >= 1) continue;
                var at = data.Scan0 + y * data.Stride;
                Marshal.Copy(at, line, 0, line.Length);
                for (int x = 3; x < line.Length; x += 4) line[x] = (byte)(line[x] * keep);
                Marshal.Copy(line, 0, at, line.Length);
            }
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>The volume where the other dials have it: speaker bottom left, percentage bottom right, the bar below.</summary>
    private static void Volume(Graphics g, RectangleF area, int volume, bool muted)
    {
        using var icon = KeyArt.Glyph(muted || volume == 0 ? "volumeOff" : "volumeUp", Color.White, 40);
        g.DrawImage(icon, area.X, 57, 20, 20);
        using var font = new Font("Segoe UI", 16, GraphicsUnit.Pixel);
        var text = muted ? "Mute" : volume + "%";
        g.DrawString(text, font, Brushes.White, area.Right - Width(g, text, font), 56, StringFormat.GenericTypographic);
        using var track = new SolidBrush(Color.FromArgb(80, 255, 255, 255));
        using var fill = new SolidBrush(Color.FromArgb(muted ? 110 : 255, 255, 255, 255));
        using (var p = PanelArt.Rounded(new RectangleF(area.X, 81, area.Width, 8), 3.9f)) g.FillPath(track, p);
        if (volume > 0) using (var p = PanelArt.Rounded(new RectangleF(area.X, 81, Math.Max(8, area.Width * volume / 100f), 8), 3.9f)) g.FillPath(fill, p);
    }

    // ---------- without lyrics ----------

    private static string _cardKey = "";
    private static string[] _card = Array.Empty<string>();

    /// <summary>The song itself, when there are no words (yet): cover, title, artist and a small remark.</summary>
    public static string Card(string? cover, string title, string artist, string remark, int at, Options o)
    {
        var key = $"{cover?.GetHashCode()}|{title}|{artist}|{remark}|{o}";
        lock (CacheLock)
        {
            if (key != _cardKey)
            {
                using var bmp = new Bitmap(200 * o.Dials * Scale, 100 * Scale, PixelFormat.Format32bppArgb);
                using (var g = Canvas(bmp))
                {
                    float x = 16;
                    if (cover != null && o.Volume == null && Load(cover) is { } picture)
                        using (picture)
                        {
                            using var path = PanelArt.Rounded(new RectangleF(16, 25, 50, 50), 5);
                            using var brush = new TextureBrush(picture, WrapMode.Clamp);
                            brush.TranslateTransform(16, 25);
                            brush.ScaleTransform(50f / picture.Width, 50f / picture.Height);
                            g.FillPath(brush, path);
                            x = 76;
                        }
                    float room = 200 * o.Dials - 14 - x;
                    using var big = new Font(FontName, 16, GraphicsUnit.Pixel);
                    using var small = new Font("Segoe UI", 13, GraphicsUnit.Pixel);
                    using var tiny = new Font("Segoe UI", 11, GraphicsUnit.Pixel);
                    using var soft = new SolidBrush(Color.FromArgb(190, 255, 255, 255));
                    using var faint = new SolidBrush(Color.FromArgb(130, 255, 255, 255));
                    float y = o.Volume != null ? 12 : 50 - (20 + (artist.Length > 0 ? 17 : 0) + (remark.Length > 0 ? 17 : 0)) / 2f;
                    g.DrawString(Cut(g, title, big, room), big, Brushes.White, x, y, StringFormat.GenericTypographic);
                    if (artist.Length > 0) g.DrawString(Cut(g, artist, small, room), small, soft, x, y += 20, StringFormat.GenericTypographic);
                    if (o.Volume is { } volume) Volume(g, new RectangleF(12, 0, 200 * o.Dials - 24, 100), volume, o.Muted);
                    else if (remark.Length > 0) g.DrawString(Cut(g, remark, tiny, room), tiny, faint, x, y + 20, StringFormat.GenericTypographic);
                }
                _card = Slices(bmp, o.Dials);
                _cardKey = key;
            }
            return _card[Math.Clamp(at, 0, _card.Length - 1)];
        }
    }

    // ---------- the background ----------

    private static readonly Dictionary<string, string[]> Backgrounds = new();

    /// <summary>Behind the words: the color of the cover (<paramref name="kind"/> color), the cover blurred (cover), or nothing (none).</summary>
    public static string Background(string? cover, string kind, int at, int dials, bool panel)
    {
        if (cover == null || kind == "none") return dials > 1 && panel ? Wide(null, at, dials, 1) : "imgs/black.svg";
        var key = $"{kind}|{dials}|{panel}|{cover.Length}|{cover.GetHashCode()}";
        lock (Backgrounds)
        {
            if (!Backgrounds.TryGetValue(key, out var parts))
            {
                if (Backgrounds.Count > 6) Backgrounds.Clear();
                using var picture = Load(cover);
                if (picture == null) return "imgs/black.svg";
                using var bmp = new Bitmap(200 * dials * Scale, 100 * Scale, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    // Several dials are one wide panel: only its outer corners are round.
                    if (panel && dials > 1) { using var shape = WideShape(dials, 0); using var grow = new Matrix(Scale, 0, 0, Scale, 0, 0); shape.Transform(grow); g.SetClip(shape); }
                    Backdrop(g, new Rectangle(0, 0, bmp.Width, bmp.Height), picture, kind);
                }
                parts = Slices(bmp, dials);
                if (panel && dials == 1) parts = parts.Select(p => PanelArt.Cut(p, new Rectangle(0, 0, 200, 100), AppContext.BaseDirectory) ?? p).ToArray();
                Backgrounds[key] = parts;
            }
            return parts[Math.Clamp(at, 0, parts.Length - 1)];
        }
    }

    private static GraphicsPath WideShape(int dials, float inset) => PanelArt.Rounded(new RectangleF(PanelArt.X + inset, PanelArt.Y + inset,
        200 * dials - 2 * PanelArt.X - 2 * inset, PanelArt.H - 2 * inset), PanelArt.Radius - inset);

    private static readonly Dictionary<string, string[]> Wides = new();

    /// <summary>One panel over several dials, the part for this dial: black, or with a color only its ring.</summary>
    public static string Wide(string? ring, int at, int dials, float opacity)
    {
        var key = $"{ring}|{dials}|{opacity:0.00}";
        lock (Wides)
        {
            if (!Wides.TryGetValue(key, out var parts))
            {
                if (Wides.Count > 12) Wides.Clear();
                using var bmp = new Bitmap(200 * dials * Scale, 100 * Scale, PixelFormat.Format32bppArgb);
                using (var g = Canvas(bmp))
                {
                    using var shape = WideShape(dials, ring == null ? 0 : 0.8f);
                    if (ring == null) g.FillPath(Brushes.Black, shape);
                    else { using var pen = new Pen(Color.FromArgb((int)(255 * opacity), ColorTranslator.FromHtml(ring)), 2f); g.DrawPath(pen, shape); }
                }
                Wides[key] = parts = Slices(bmp, dials);
            }
            return parts[Math.Clamp(at, 0, parts.Length - 1)];
        }
    }

    private static void Backdrop(Graphics g, Rectangle r, Bitmap cover, string kind)
    {
        var tint = Tint(cover);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (kind == "cover")
        {
            // Shrunk to a few pixels and stretched again in two steps: a soft blur. Drawn past the edges, which come out uneven.
            using var few = new Bitmap(8, 8, PixelFormat.Format32bppArgb);
            using var more = new Bitmap(48, 48, PixelFormat.Format32bppArgb);
            using var edge = new ImageAttributes();
            edge.SetWrapMode(WrapMode.TileFlipXY);
            using (var f = Graphics.FromImage(few))
            {
                f.InterpolationMode = InterpolationMode.HighQualityBilinear;
                f.DrawImage(cover, new Rectangle(0, 0, 8, 8), 0, 0, cover.Width, cover.Height, GraphicsUnit.Pixel, edge);
            }
            using (var m = Graphics.FromImage(more))
            {
                m.InterpolationMode = InterpolationMode.HighQualityBilinear;
                m.DrawImage(few, new Rectangle(0, 0, 48, 48), 0, 0, 8, 8, GraphicsUnit.Pixel, edge);
            }
            g.DrawImage(more, new Rectangle(r.X - r.Width / 8, r.Y - r.Height / 8, r.Width * 5 / 4, r.Height * 5 / 4), 0, 10, 48, 28, GraphicsUnit.Pixel, edge);
            using var shade = new SolidBrush(Color.FromArgb(140, 0, 0, 0));
            g.FillRectangle(shade, r);
            return;
        }
        using var fill = new LinearGradientBrush(r, tint, Mix(tint, Color.Black, 0.42), 55f);
        g.FillRectangle(fill, r);
    }

    /// <summary>The color that stands out in a cover, dark enough for white words on it; grey for a cover without color.</summary>
    internal static Color Tint(Bitmap cover)
    {
        using var small = new Bitmap(36, 36, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small)) g.DrawImage(cover, new Rectangle(0, 0, 36, 36), new Rectangle(0, 0, cover.Width, cover.Height), GraphicsUnit.Pixel);
        var weight = new double[24];
        var sum = new double[24, 3];
        for (int y = 0; y < 36; y++)
            for (int x = 0; x < 36; x++)
            {
                var c = small.GetPixel(x, y);
                double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
                double strong = max <= 0 ? 0 : (max - min) / max * max; // colorful and not too dark
                if (strong < 0.12) continue;
                int hue = (int)(c.GetHue() / 15) % 24;
                double w = strong * strong;
                weight[hue] += w; sum[hue, 0] += c.R * w; sum[hue, 1] += c.G * w; sum[hue, 2] += c.B * w;
            }
        // Neighbouring hues belong together (orange next to red).
        int best = Enumerable.Range(0, 24).MaxBy(h => weight[h] + 0.5 * (weight[(h + 1) % 24] + weight[(h + 23) % 24]));
        if (weight[best] < 4) return Color.FromArgb(0x4A, 0x4A, 0x50);
        double r = sum[best, 0] / weight[best], gr = sum[best, 1] / weight[best], b = sum[best, 2] / weight[best];
        // Yellow turns into a dull olive when it gets dark: make it amber instead.
        var picked = Color.FromArgb((int)r, (int)gr, (int)b);
        if (picked.GetHue() is > 38 and < 80) gr = b + (Math.Max(r, gr) - b) * 0.6;
        double light = (0.2126 * Linear(r) + 0.7152 * Linear(gr) + 0.0722 * Linear(b));
        // White on it keeps a contrast of about 5.5 to 1, whatever the color.
        double part = Math.Min(Math.Pow(0.14 / Math.Max(light, 0.001), 1 / 2.2), 1.6);
        byte P(double v) => (byte)Math.Clamp(v * part, 0, 255);
        return Color.FromArgb(P(r), P(gr), P(b));
    }

    private static readonly Dictionary<string, string> Rings = new();

    /// <summary>The color ring that goes with the background: a lighter shade of the cover's color.</summary>
    public static string? RingColor(string? cover)
    {
        if (cover == null) return null;
        lock (Rings)
        {
            if (Rings.TryGetValue(cover, out var known)) return known;
            using var picture = Load(cover);
            if (picture == null) return null;
            if (Rings.Count > 6) Rings.Clear();
            var c = Mix(Tint(picture), Color.White, 0.38);
            return Rings[cover] = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
    }

    private static double Linear(double v) => Math.Pow(v / 255, 2.2);

    private static Color Mix(Color a, Color b, double part) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * part), (int)(a.G + (b.G - a.G) * part), (int)(a.B + (b.B - a.B) * part));

    // ---------- key ----------

    public static Bitmap Key(Lyrics lyrics, int line, int dots, string? cover)
    {
        var bmp = new Bitmap(72 * Scale, 72 * Scale, PixelFormat.Format32bppArgb);
        using (var words = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format32bppArgb))
        {
            using (var g = Canvas(words)) Words(g, new RectangleF(6, 3, 60, 66), lyrics, line, null, dots, 12.5f, 4, "left", 1);
            FadeEdges(words, 3 * Scale, 69 * Scale, 10 * Scale);
            using var under = Graphics.FromImage(bmp);
            under.Clear(Color.Black);
            using (var picture = cover == null ? null : Load(cover))
                if (picture != null) Backdrop(under, new Rectangle(0, 0, bmp.Width, bmp.Height), picture, "color");
            under.DrawImage(words, new Rectangle(0, 0, bmp.Width, bmp.Height));
        }
        return bmp;
    }

    // ---------- helpers ----------

    private static Bitmap? Load(string image)
    {
        try
        {
            using var ms = new MemoryStream(Convert.FromBase64String(image[(image.IndexOf(',') + 1)..]));
            using var b = new Bitmap(ms);
            return new Bitmap(b);
        }
        catch (Exception e) { Log.Write("lyrics cover: " + e.Message); return null; }
    }

    private static string[] Slices(Bitmap bmp, int dials)
    {
        if (dials == 1) return new[] { Url(bmp) };
        return Enumerable.Range(0, dials).Select(i =>
        {
            using var cut = bmp.Clone(new Rectangle(i * 200 * Scale, 0, 200 * Scale, 100 * Scale), PixelFormat.Format32bppArgb);
            return Url(cut);
        }).ToArray();
    }

    private static string Url(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    internal static float Width(Graphics g, string s, Font f) => g.MeasureString(s, f, int.MaxValue, StringFormat.GenericTypographic).Width;

    internal static string Cut(Graphics g, string s, Font f, float room)
    {
        if (Width(g, s, f) <= room) return s;
        for (int n = s.Length - 1; n > 0; n--)
            if (Width(g, s[..n].TrimEnd() + "…", f) <= room) return s[..n].TrimEnd() + "…";
        return "…";
    }

    /// <summary>Breaks a line into rows of about the same length, so no single word is left alone on the last one.</summary>
    internal static List<string> Wrap(Graphics g, string text, Font f, float room)
    {
        var rows = Greedy(g, text, f, room);
        if (rows.Count is < 2 or > 4) return rows;
        // Not narrower than the longest word: that would break it.
        float word = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Max(w => Width(g, w, f));
        for (float narrow = room - 6; narrow > room * 0.5f && narrow >= word; narrow -= 6)
        {
            var tighter = Greedy(g, text, f, narrow);
            if (tighter.Count > rows.Count) break;
            rows = tighter;
        }
        return rows;
    }

    private static List<string> Greedy(Graphics g, string text, Font f, float room)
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
