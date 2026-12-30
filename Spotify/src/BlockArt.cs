using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace StanSpotify;

/// <summary>A cover to cut into pieces. The picture never changes; <paramref name="Song"/> says whose it is.</summary>
internal sealed record CoverArt(string Song, Bitmap Picture)
{
    public string Id { get; } = Song + "|" + Picture.Width;
}

/// <summary>Draws what goes over several keys: the cover in pieces, and the title with the timeline.</summary>
internal static class BlockArt
{
    /// <summary>A key, and the space between two keys on the same scale: the picture runs on behind it.</summary>
    public const int Side = 144, Gap = 40;

    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);

    internal static string JpegUrl(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        using var quality = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(Encoder.Quality, 91L) } };
        bmp.Save(ms, Jpeg, quality);
        return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>
    /// One key of a cover over <paramref name="size"/> × <paramref name="size"/> keys. <paramref name="mix"/>: how far
    /// <paramref name="now"/> has come in over <paramref name="before"/>; <paramref name="dim"/>: 1 = paused.
    /// </summary>
    public static Bitmap Piece(CoverArt? now, CoverArt? before, double mix, double dim, int size, int column, int row, Told? words = null, bool logo = false, bool rim = false)
    {
        var bmp = new Bitmap(Side, Side, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (mix < 1) Part(g, before, 1, size, column, row);
        Part(g, now, mix, size, column, row);
        if (dim > 0)
        {
            using var shade = new SolidBrush(Color.FromArgb((int)(150 * dim), 0, 0, 0));
            g.FillRectangle(shade, 0, 0, Side, Side);
        }
        // Within the rim there is less room for text, and none on its side.
        if (words is { } w) Fact(g, w, logo && column == 0 && row == 0, rim, column == 0, column == size - 1);
        if (logo || rim) Frame(g, size, column, row, logo, rim);
        return bmp;
    }

    /// <summary>Words on a key of the cover: a large line, a small one below it, and where they stand.</summary>
    public sealed record Told(string Big, string Small, string At, bool Large = false, bool Title = false, string Side = "");

    /// <summary>Something about the song on a piece of the cover, on a soft shadow.</summary>
    private static void Fact(Graphics g, Told told, bool logo, bool rim, bool first, bool last)
    {
        var (big, small, where, large, title, edge) = told;
        // Along the edge of the cover on its outer keys, in the middle on those between; or as you chose.
        if (edge is not ("left" or "center" or "right")) edge = first && !last ? "left" : last && !first ? "right" : "center";
        float from = first ? rim ? 21 : 12 : 10, to = Side - (last ? rim ? 21 : 12 : 10);
        float Left(float width) => edge switch { "left" => from, "right" => to - width, _ => (from + to - width) / 2 };
        // Two lines when that makes a long title clearly larger.
        var lines = title ? Large(big, 26, 15, 60, 0, 2) : big.Length > 0 ? new([big], large ? 42 : 24) : Lines.None;
        float Wide(string text, float size, bool bold) { using var f = FontOf(bold, size); return Math.Min(to - from, LyricsArt.Width(g, text, f)); }
        float wide = lines.Rows.Select(r => Wide(r, lines.Size, true)).Append(Wide(small, 17, true)).Max();
        // Soft and only behind the words: gone before the edge of the key.
        void Behind(float centre, float high)
        {
            using var oval = new GraphicsPath();
            float across = Math.Min(Side + 24, wide + 62), x = Left(wide) + wide / 2;
            oval.AddEllipse(x - across / 2, centre - high / 2, across, high);
            using var soft = new PathGradientBrush(oval) { CenterPoint = new PointF(x, centre) };
            soft.InterpolationColors = new ColorBlend { Colors = [Color.FromArgb(0, 0, 0, 0), Color.FromArgb(105, 0, 0, 0), Color.FromArgb(175, 0, 0, 0), Color.FromArgb(190, 0, 0, 0)], Positions = [0, .3f, .65f, 1] };
            g.FillPath(soft, oval);
        }
        if (where == "middle")
        {
            if (big.Length + small.Length > 0) Behind(75, 124);
        }
        else if (where == "top")
        {
            using var fade = new LinearGradientBrush(new RectangleF(0, -1, Side, Side - 34), Color.FromArgb(225, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90f);
            fade.InterpolationColors = new ColorBlend { Colors = [Color.FromArgb(225, 0, 0, 0), Color.FromArgb(150, 0, 0, 0), Color.FromArgb(0, 0, 0, 0)], Positions = [0, .5f, 1] };
            g.FillRectangle(fade, 0, 0, Side, Side - 36);
            if (logo && big.Length + small.Length > 0) Behind(86, 90); // the words stand below the logo
        }
        else using (var fade = new LinearGradientBrush(new RectangleF(0, 35, Side, Side - 34), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(225, 0, 0, 0), 90f))
        {
            fade.InterpolationColors = new ColorBlend { Colors = [Color.FromArgb(0, 0, 0, 0), Color.FromArgb(150, 0, 0, 0), Color.FromArgb(225, 0, 0, 0)], Positions = [0, .5f, 1] };
            g.FillRectangle(fade, 0, 36, Side, Side - 36);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float baseline = where switch { "top" => (rim ? 54 : 46) + (logo ? 26 : 0), "middle" => 76, _ => rim ? 101 : 108 }; // the same on every key of the row
        void Line(string text, float size, float under, Color c, bool bold)
        {
            if (text.Length == 0) return;
            float room = to - from;
            while (size > 14) { using var f = FontOf(bold, size); if (LyricsArt.Width(g, text, f) <= room) break; size -= 1; }
            using var font = FontOf(bold, size);
            using var brush = new SolidBrush(c);
            text = LyricsArt.Cut(g, text, font, room);
            float up = font.FontFamily.GetCellAscent(font.Style) * size / font.FontFamily.GetEmHeight(font.Style);
            g.DrawString(text, font, brush, Left(LyricsArt.Width(g, text, font)), under - up, StringFormat.GenericTypographic);
        }
        if (title)
        {
            if (where != "bottom") baseline += (lines.Rows.Length - 1) * lines.Size * Row / (where == "top" ? 1 : 2);
            for (int i = 0; i < lines.Rows.Length; i++) Line(lines.Rows[i], lines.Size, baseline - (lines.Rows.Length - 1 - i) * lines.Size * Row, Color.White, true);
        }
        else Line(big, large ? 42 : 24, baseline, Color.White, true);
        Line(small, 17, baseline + 21, Color.FromArgb(0xE3, 0xE6, 0xEC), true);
    }

    /// <summary>One green rim around all keys of the cover, and the white logo in its top left corner.</summary>
    private static void Frame(Graphics g, int size, int column, int row, bool logo, bool rim)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (logo && column == 0 && row == 0)
        {
            const float d = 30;
            float x = rim ? 21 : 12, y = x;
            // A soft shadow, so it shows on a light cover too.
            using (var around = new GraphicsPath())
            {
                around.AddEllipse(x - 13, y - 13, d + 26, d + 26);
                using var shadow = new PathGradientBrush(around) { CenterColor = Color.FromArgb(190, 0, 0, 0), SurroundColors = [Color.FromArgb(0, 0, 0, 0)], FocusScales = new PointF(.45f, .45f) };
                g.FillPath(shadow, around);
            }
            var state = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(d / 24, d / 24);
            g.FillEllipse(Brushes.White, 0, 0, 24, 24);
            using var ink = new Pen(Color.FromArgb(0x12, 0x12, 0x12), 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawBezier(ink, 5.2f, 8.4f, 9.6f, 7.1f, 14.9f, 7.5f, 19f, 9.9f);
            ink.Width = 2.1f;
            g.DrawBezier(ink, 5.9f, 12.3f, 9.7f, 11.2f, 14.1f, 11.7f, 17.6f, 13.7f);
            ink.Width = 1.75f;
            g.DrawBezier(ink, 6.5f, 15.9f, 9.7f, 15f, 13.4f, 15.3f, 16.2f, 17f);
            g.Restore(state);
        }
        if (!rim) return;
        int step = Side + Gap, whole = size * step - Gap;
        var at = g.Save();
        g.TranslateTransform(-column * step, -row * step);
        using var green = new SolidBrush(KeyArt.Green); // also when paused: the same as on every other key
        Block.WideRim(g, green, whole, whole);
        g.Restore(at);
    }

    private static void Part(Graphics g, CoverArt? cover, double opacity, int size, int column, int row)
    {
        if (opacity <= 0) return;
        int whole = size * Side + (size - 1) * Gap, step = Side + Gap;
        using var look = new ImageAttributes();
        look.SetWrapMode(WrapMode.TileFlipXY);
        look.SetColorMatrix(new ColorMatrix { Matrix33 = (float)opacity });
        if (cover == null)
        {
            // Nothing plays: a grey sleeve with a note in the middle.
            using var sleeve = new SolidBrush(Color.FromArgb((int)(255 * opacity), 0x22, 0x23, 0x27));
            g.FillRectangle(sleeve, 0, 0, Side, Side);
            int note = whole * 2 / 5, at = (whole - note) / 2;
            using var icon = KeyArt.Glyph("nowPlaying", Color.FromArgb(0x55, 0x57, 0x5E), note);
            g.DrawImage(icon, new Rectangle(at - column * step, at - row * step, note, note), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, look);
            return;
        }
        lock (cover.Picture) // GDI+ pictures can only be read by one at a time
        {
            float scale = cover.Picture.Width / (float)whole;
            g.DrawImage(cover.Picture, new Rectangle(0, 0, Side, Side), column * step * scale, row * step * scale, Side * scale, Side * scale, GraphicsUnit.Pixel, look);
        }
    }

    // ---------- title and artist ----------

    private const int First = 18, BarY = 112, BarWidth = 8;
    private const string Face = "Segoe UI Variable Display Semib";
    private static readonly string TitleFont = Exists(Face) ? Face : "Segoe UI Semibold";

    private static bool Exists(string name)
    {
        using var f = new Font(name, 12, GraphicsUnit.Pixel);
        return f.Name == name;
    }

    /// <summary>The lines of a text on one key, in the size that fits.</summary>
    public sealed record Lines(string[] Rows, float Size)
    {
        public static readonly Lines None = new([], 0);
        public string Id => string.Join('/', Rows) + Size;
    }

    /// <summary>What a key of the title says: a text, and below it a smaller grey one.</summary>
    public sealed record Words(Lines Big, Lines Small)
    {
        public string Id => Big.Id + "|" + Small.Id;
    }

    private const string NotTitle = @"(feat\.?|ft\.?|featuring|(?-i:with))\s.*|.*\bremaster(ed)?\b.*|.*\bofficial\b.*\b(video|audio|clip|visuali[sz]er|version|hd|4k)\b.*|official"
        + @"|.*\b(music|lyrics?) video\b.*|(with )?lyrics?|audio|video( ?clip)?|visuali[sz]er|explicit|(full )?(hd|hq|uhd|4k)( video)?|clip officiel|official";
    private static readonly System.Text.RegularExpressions.Regex Extra =
        new(@"\s*[\(\[]\s*(" + NotTitle.Replace(".*", @"[^\)\]]*") + @")\s*[\)\]]\s*$|\s+[-|\u2013]\s+(" + NotTitle.Replace("|(?-i:with))", ")").Replace(".*", @"[^-]*") + @")\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>A title without what is no part of it: "- Remastered 2011", "(feat. …)", "[Official 4K Video]". "(Like a Record)" is part of it.</summary>
    public static string Short(string title)
    {
        for (var t = title; ; title = t)
            if ((t = Extra.Replace(title, "")).Length == 0 || t == title) return title;
    }

    /// <summary>A whole text on one key: large when it is short, smaller and on more lines when it is long. Words stay whole while they can.</summary>
    public static Lines Fit(string text, float most, float least, int rows, bool bold)
    {
        if (text.Length == 0) return Lines.None;
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        const float room = Side - 2 * First;
        for (float size = most; ; size -= 1)
        {
            using var font = FontOf(bold, size);
            var lines = LyricsArt.Wrap(g, text, font, room);
            // A smaller letter only gets a line more when it is needed.
            int allowed = size > 22 ? Math.Min(2, rows) : rows;
            bool whole = text.Split(' ').All(w => LyricsArt.Width(g, w, font) <= room);
            if (lines.Count <= allowed && whole) return new(lines.ToArray(), size);
            if (size - 1 >= least) continue;
            var cut = lines.Take(rows).ToList();
            if (lines.Count > rows) cut[^1] = LyricsArt.Cut(g, string.Join(' ', lines.Skip(rows - 1)), font, room);
            return new(cut.Select(l => LyricsArt.Cut(g, l, font, room)).ToArray(), size);
        }
    }

    /// <summary>The space for text on a key of the wide title: the rim is only on the outside of the row.</summary>
    private static (float Left, float Right) Free(int key, int keys) => (key == 0 ? 16 : 7, key == keys - 1 ? Side - 16 : Side - 7);

    /// <summary>
    /// As large as fits on a key of the wide title, with whole words. More lines only when the letters get clearly larger of it.
    /// <paramref name="high"/>: the height there is for it.
    /// </summary>
    public static Lines Large(string text, float most, float least, float high, int key, int keys)
    {
        if (text.Length == 0) return Lines.None;
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        var (left, right) = Free(key, keys);
        float room = right - left;
        (Lines Lines, float Worth) best = (Lines.None, 0);
        for (int rows = 1; rows <= 4; rows++)
            for (float size = Math.Min(most, high / rows / Row); size >= least; size -= 1)
            {
                using var font = FontOf(true, size);
                if (text.Split(' ').Any(w => LyricsArt.Width(g, w, font) > room)) continue;
                var lines = LyricsArt.Wrap(g, text, font, room);
                if (lines.Count > rows) continue;
                float worth = size * (1.18f - .18f * lines.Count);
                if (worth > best.Worth) best = (new(lines.ToArray(), size), worth);
                break;
            }
        return best.Worth > 0 ? best.Lines : Fit(text, least, least, (int)(high / least / Row), true);
    }

    /// <summary>From one line to the next, for a letter of 1.</summary>
    private const float Row = 1.16f;

    private static Font FontOf(bool title, float size) => new(title ? TitleFont : "Segoe UI", size, GraphicsUnit.Pixel);

    /// <summary>
    /// One key of the title: a text of its own on every key, in one frame with one timeline.
    /// <paramref name="played"/>: 0-1, null: no timeline.
    /// </summary>
    public static Bitmap Title(Words words, double? played, bool framed, bool running, int key, int keys, Color? back = null)
    {
        var bmp = new Bitmap(Side, Side, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        if (framed) KeyArt.WideFrame(g, key, keys, running, back);
        var ink = back is { } color ? KeyArt.Ink(color) : Color.White;
        const float line = Row, between = 3;
        var (left, right) = keys > 1 ? Free(key, keys) : (First, Side - First);
        var (big, small) = (words.Big, words.Small);
        float high = big.Rows.Length * big.Size * line + small.Rows.Length * small.Size * line + (small.Rows.Length > 0 && big.Rows.Length > 0 ? between : 0);
        float y = (played != null ? 60 : 72) - high / 2;
        // The name of the artist is the main text of its key, only calmer than the title.
        var soft = back != null ? Color.FromArgb(200, ink) : framed ? Block.Soft(KeyArt.Green) : Color.FromArgb(0xC3, 0xC8, 0xD0);
        void Write(Lines lines, bool bold, Color c)
        {
            if (lines.Rows.Length == 0) return;
            using var font = FontOf(bold, lines.Size);
            using var brush = new SolidBrush(c);
            foreach (var row in lines.Rows)
            {
                g.DrawString(row, font, brush, (left + right - LyricsArt.Width(g, row, font)) / 2, y - lines.Size * 0.12f, StringFormat.GenericTypographic);
                y += lines.Size * line;
            }
            y += between;
        }
        Write(big, true, Color.FromArgb(running ? 255 : 128, ink));
        Write(small, false, soft);
        if (played is { } p)
        {
            float from = First, to = Wide(keys) - First, shift = key * (Side + Gap);
            using var track = new SolidBrush(back != null ? Color.FromArgb(70, ink) : Color.FromArgb(70, 255, 255, 255));
            using var fill = new SolidBrush(framed ? ink : KeyArt.Green); // green would not show on the green of the frame
            using (var path = PanelArt.Rounded(new RectangleF(from - shift, BarY, to - from, BarWidth), BarWidth / 2f)) g.FillPath(track, path);
            using (var path = PanelArt.Rounded(new RectangleF(from - shift, BarY, Math.Max(BarWidth, BarEnd(p, keys) - from), BarWidth), BarWidth / 2f)) g.FillPath(fill, path);
        }
        return bmp;
    }

    private static int Wide(int keys) => keys * (Side + Gap) - Gap;

    /// <summary>Where the timeline ends, in pixels from the left of the first key; steps of two pixels keep the pictures few.</summary>
    public static int BarEnd(double played, int keys)
    {
        float from = First, to = Wide(keys) - First;
        return (int)(Math.Round((from + (to - from) * Math.Clamp(played, 0, 1)) / 2) * 2);
    }
}
