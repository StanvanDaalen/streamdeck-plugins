using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace GameVolume;

/// <summary>
/// Draws what goes over several keys (PluginBlocks.cs): the picture of the episode, its title with the timeline, and what
/// you watched last. Each is drawn as one picture that runs on behind the space between the keys, and then cut into pieces.
/// </summary>
internal static class BlockArt
{
    public const int Side = 144, Gap = 21;
    private const int Step = Side + Gap;
    private static readonly Color Soft = ColorTranslator.FromHtml("#D5D8DE"), Ground = ColorTranslator.FromHtml("#17191E");

    /// <summary>What there is to show. Left and Ends are empty when that is not known.</summary>
    public sealed record Scene(string Name, string Episode, string? Service, (string Light, string Dark) Colors, double? Done, string Left, string Ends, bool Playing, string Busy);

    public static int Wide(int keys) => keys * Step - Gap;

    // ---------- pieces ----------

    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);

    /// <summary>One key of the whole. <paramref name="mix"/>: how far it has come in over <paramref name="before"/>.</summary>
    public static string Piece(Bitmap whole, Bitmap? before, double mix, int column, int row, bool photo)
    {
        using var bmp = new Bitmap(Side, Side, photo ? PixelFormat.Format24bppRgb : PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            var to = new Rectangle(0, 0, Side, Side);
            if (photo) g.Clear(Color.Black);
            if (before != null && mix < 1) g.DrawImage(before, to, column * Step, row * Step, Side, Side, GraphicsUnit.Pixel);
            using var look = new ImageAttributes();
            look.SetColorMatrix(new ColorMatrix { Matrix33 = (float)Math.Clamp(before == null ? 1 : mix, 0, 1) });
            g.DrawImage(whole, to, column * Step, row * Step, Side, Side, GraphicsUnit.Pixel, look);
        }
        if (!photo) return ArtworkService.DataUrl(bmp);
        using var ms = new MemoryStream();
        using var quality = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 91L) } };
        bmp.Save(ms, Jpeg, quality);
        return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
    }

    // ---------- the parts ----------

    private static Graphics Start(Bitmap b)
    {
        var g = ArtworkService.HighQuality(b);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    /// <summary>The picture over all of it, cut off at the sides; of a poster the upper part, where the faces are.</summary>
    private static void Back(Graphics g, Bitmap? art, (string Light, string Dark) colors, int width, int height)
    {
        if (art == null)
        {
            using var fill = new LinearGradientBrush(new Rectangle(-1, -1, width + 2, height + 2), ColorTranslator.FromHtml(colors.Light), ColorTranslator.FromHtml(colors.Dark), 60f);
            g.FillRectangle(fill, 0, 0, width, height);
            return;
        }
        lock (art)
        {
            float scale = Math.Max((float)width / art.Width, (float)height / art.Height), w = width / scale, h = height / scale;
            using var edge = new ImageAttributes();
            edge.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(art, new Rectangle(0, 0, width, height), (art.Width - w) / 2, (art.Height - h) * (art.Height > art.Width ? .2f : .5f), w, h, GraphicsUnit.Pixel, edge);
        }
    }

    private static void Shade(Graphics g, int width, float from, float to, int alphaFrom, int alphaTo)
    {
        using var shade = new LinearGradientBrush(new RectangleF(0, from - 1, width, to - from + 2), Color.FromArgb(alphaFrom, Color.Black), Color.FromArgb(alphaTo, Color.Black), 90f);
        g.FillRectangle(shade, 0, from, width, to - from);
    }

    private static void Logo(Graphics g, string? service, float x, float y, float size, bool dark = false)
    {
        if (SeriesArt.LogoPicture(service) is not { } logo) return;
        float side = logo.White ? size / .74f : size, off = (side - size) / 2; // the white ones have space around them
        using var paint = new ImageAttributes();
        if (dark && logo.White) paint.SetColorMatrix(new ColorMatrix(new float[][] { [0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 1, 0], [.067f, .075f, .094f, 0, 1] }));
        lock (logo.Picture)
            g.DrawImage(logo.Picture, Rectangle.Round(new RectangleF(x - off, y - off, side, side)), 0, 0, logo.Picture.Width, logo.Picture.Height, GraphicsUnit.Pixel, paint);
    }

    private static void Triangle(Graphics g, Color color, float x, float y, float w, float h)
    {
        using var brush = new SolidBrush(color);
        using var pen = new Pen(color, h / 9) { LineJoin = LineJoin.Round };
        var points = new[] { new PointF(x, y - h / 2), new PointF(x, y + h / 2), new PointF(x + w, y) };
        g.FillPolygon(brush, points);
        g.DrawPolygon(pen, points);
    }

    private static void Bar(Graphics g, float x, float y, float width, float height, double done, Color track, Color fill)
    {
        using (var back = new SolidBrush(track)) using (var path = PanelArt.Rounded(new RectangleF(x, y, width, height), height / 2)) g.FillPath(back, path);
        if (done <= 0) return;
        using (var front = new SolidBrush(fill)) using (var path = PanelArt.Rounded(new RectangleF(x, y, Math.Max(height, BarWidth(width, done)), height), height / 2)) g.FillPath(front, path);
    }

    /// <summary>In steps of two pixels, so the pictures stay few.</summary>
    private static float BarWidth(float width, double done) => (float)Math.Round(width * Math.Clamp(done, 0, 1) / 2) * 2;

    // ---------- text ----------

    private static Font FontOf(bool bold, float size) => new(bold ? "Segoe UI Semibold" : "Segoe UI", size, GraphicsUnit.Pixel);
    private static float Width(Graphics g, string s, Font f)
    {
        using var all = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };
        return g.MeasureString(s, f, int.MaxValue, all).Width;
    }

    private static string Cut(Graphics g, string s, Font f, float room)
    {
        if (Width(g, s, f) <= room) return s;
        for (int n = s.Length - 1; n > 0; n--) if (Width(g, s[..n].TrimEnd() + "\u2026", f) <= room) return s[..n].TrimEnd() + "\u2026";
        return "\u2026";
    }

    private static void Write(Graphics g, string s, Font f, Color color, float x, float baseline)
    {
        float ascent = f.Size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);
        using var brush = new SolidBrush(color);
        g.DrawString(s, f, brush, x, baseline - ascent, StringFormat.GenericTypographic);
    }

    /// <summary>
    /// A line over the keys. Whole words on each key when that fits, if need be a bit smaller; else in the largest size that
    /// fits, going on in the middle of a word. No letter ends up behind the space between two keys. <paramref name="keep"/>: left free at the end.
    /// </summary>
    private static void Line(Graphics g, string text, bool bold, float most, float least, Color color, float baseline, int keys, float edge, float keep = 0)
    {
        float Room(int k) => Side - (k == 0 ? edge : 4) - (k == keys - 1 ? edge + keep : 4);
        bool words = keys > 1;
        for (float size = most; ; size -= 1)
        {
            if (words && size < Math.Max(least, most - 6)) (words, size) = (false, most);
            using var font = FontOf(bold, size);
            var parts = new List<string>();
            var rest = text.Trim();
            bool all = true;
            for (int k = 0; k < keys && rest.Length > 0; k++)
            {
                float room = Room(k);
                if (Width(g, rest, font) <= room) { parts.Add(rest); rest = ""; break; }
                if (k == keys - 1) { parts.Add(Cut(g, rest, font, room)); all = false; break; }
                int n = 1;
                while (n < rest.Length && Width(g, rest[..(n + 1)], font) <= room) n++;
                if (n < rest.Length && char.IsLowSurrogate(rest[n]) && n > 1) n--;
                int space = n < rest.Length ? rest.LastIndexOf(' ', n) : -1;
                if (words && space <= 0) { all = false; break; }
                if (space > 0 && (words || n - space <= 3)) n = space;
                parts.Add(rest[..n]);
                rest = rest[n..].TrimStart();
            }
            if (!all && (words || size - 1 >= least)) continue;
            for (int k = 0; k < parts.Count; k++) Write(g, parts[k], font, color, k * Step + (k == 0 ? edge : 4), baseline);
            return;
        }
    }

    /// <summary>One text at the left of the first key and one at the right of the last; on a single key the left one goes first.</summary>
    private static void Ends(Graphics g, string left, string right, float size, Color color, float baseline, int keys, float edge)
    {
        using var font = FontOf(false, size);
        float room = Side - edge - 4;
        if (keys == 1 && left.Length > 0 && right.Length > 0 && Width(g, left, font) + Width(g, right, font) + 8 > Side - 2 * edge) right = "";
        if (left.Length > 0) Write(g, Cut(g, left, font, keys == 1 ? Side - 2 * edge : room), font, color, edge, baseline);
        if (right.Length == 0) return;
        right = Cut(g, right, font, room);
        Write(g, right, font, color, Wide(keys) - edge - Width(g, right, font), baseline);
    }

    // ---------- the large picture ----------

    /// <summary>The picture over <paramref name="size"/> × <paramref name="size"/> keys; darker with a play sign while it is not playing. Null: nothing watched yet.</summary>
    public static Bitmap Picture(Scene? s, Bitmap? art, int size)
    {
        int whole = Wide(size);
        var b = new Bitmap(whole, whole, PixelFormat.Format24bppRgb);
        using var g = Start(b);
        // In the middle; with an even number of keys that is between them, so on the last key then.
        float middle = size % 2 == 1 ? whole / 2f : (size - 1) * Step + Side / 2f, round = size == 1 ? 34 : 50;
        if (s == null)
        {
            g.Clear(Ground);
            using var line = new Pen(Color.FromArgb(0x5A, 0x5D, 0x66), 7) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var screen = PanelArt.Rounded(new RectangleF(middle - 42, middle - 36, 84, 56), 9);
            g.DrawPath(line, screen);
            g.DrawLine(line, middle - 18, middle + 36, middle + 18, middle + 36);
            return b;
        }
        Back(g, art, s.Colors, whole, whole);
        Shade(g, whole, 0, whole * .35f, 95, 0);
        Shade(g, whole, whole * .65f, whole, 0, 75);
        Logo(g, s.Service, size == 1 ? 14 : 24, size == 1 ? 14 : 24, size == 1 ? 32 : 60);
        if (s.Playing) return b;
        using (var dim = new SolidBrush(Color.FromArgb(80, Color.Black))) g.FillRectangle(dim, 0, 0, whole, whole);
        using (var disc = new SolidBrush(Color.FromArgb(150, Color.Black))) g.FillEllipse(disc, middle - round, middle - round, round * 2, round * 2);
        if (s.Busy.Length > 0) for (int i = -1; i < 2; i++) g.FillEllipse(Brushes.White, middle + i * round * .46f - round * .11f, middle - round * .11f, round * .22f, round * .22f);
        else Triangle(g, Color.White, middle - round * .29f, middle, round * .82f, round);
        return b;
    }

    // ---------- what you watched last, over two keys ----------

    public static Bitmap Continue(Scene s, Bitmap? art, SeriesArt.Look look, int keys)
    {
        int whole = Wide(keys);
        var b = new Bitmap(whole, Side, PixelFormat.Format32bppArgb);
        using var g = Start(b);
        var ink = ColorTranslator.FromHtml(look.Ink);
        var soft = look.Light ? ink : Soft;
        using (var shape = PanelArt.Rounded(new RectangleF(0, 0, whole, Side), 20))
        {
            if (look.Own) { using var fill = new SolidBrush(ColorTranslator.FromHtml(look.Color)); g.FillPath(fill, shape); }
            else if (look.IsBorder)
            {
                using var picture = new Bitmap(whole, Side, PixelFormat.Format24bppRgb);
                using (var p = Start(picture))
                {
                    Back(p, art, s.Colors, whole, Side);
                    Shade(p, whole, 0, 50, 90, 20);
                    Shade(p, whole, 50, Side, 20, 225);
                }
                using var fill = new TextureBrush(picture);
                g.FillPath(fill, shape);
            }
        }
        Logo(g, s.Service, 14, 13, 28, look.Light);
        if (s.Playing)
        {
            using var pen = new Pen(ink, 6) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, whole - 41, 18, whole - 41, 38);
            g.DrawLine(pen, whole - 28, 18, whole - 28, 38);
        }
        else Triangle(g, ink, whole - 41, 28, 20, 22);
        Line(g, s.Name, true, 34, 22, ink, 88, keys, 16);
        Ends(g, s.Busy.Length > 0 ? s.Busy : s.Playing ? "Playing" : s.Episode, s.Left, 18, soft, 114, keys, 16);
        if (s.Done is { } done) Bar(g, 16, 124, whole - 32, 6, done, Color.FromArgb(72, ink), look.Light ? ink : ColorTranslator.FromHtml(SeriesArt.Gold));
        Rim(g, look, whole, s.Playing ? Color.White : ColorTranslator.FromHtml(SeriesArt.Gold), s.Playing);
        return b;
    }

    private static void Rim(Graphics g, SeriesArt.Look look, int whole, Color color, bool strong)
    {
        if (look.IsIcon) return;
        if (look.Own) color = Color.FromArgb(strong ? 255 : 76, ColorTranslator.FromHtml(look.Ink));
        float width = strong ? 4 : 2.5f;
        using var pen = new Pen(color, width);
        using var rim = PanelArt.Rounded(new RectangleF(width / 2, width / 2, whole - width, Side - width), 20 - width / 2);
        g.DrawPath(pen, rim);
    }

    // ---------- series and episode with the timeline ----------

    public static Bitmap Title(Scene s, SeriesArt.Look look, int keys)
    {
        int whole = Wide(keys);
        var b = new Bitmap(whole, Side, PixelFormat.Format32bppArgb);
        using var g = Start(b);
        var ink = ColorTranslator.FromHtml(look.Ink);
        var soft = look.Light ? ink : Soft;
        var accent = ColorTranslator.FromHtml(s.Service == "youtube" ? "#FF3B30" : SeriesArt.Gold);
        using (var shape = PanelArt.Rounded(new RectangleF(0, 0, whole, Side), 20))
        {
            if (look.Own) { using var fill = new SolidBrush(ColorTranslator.FromHtml(look.Color)); g.FillPath(fill, shape); }
            else if (look.IsBorder)
            {
                using var fill = new SolidBrush(Ground);
                using var tint = new SolidBrush(Color.FromArgb(s.Playing ? 33 : 16, accent));
                g.FillPath(fill, shape);
                g.FillPath(tint, shape);
            }
        }
        const float edge = 18;
        bool logo = SeriesArt.LogoPicture(s.Service) != null;
        Logo(g, s.Service, whole - edge - 28, 22, 28, look.Light);
        Line(g, s.Name, true, 34, 24, ink, 50, keys, edge, logo ? 36 : 0);
        Line(g, s.Episode, false, 21, 19, soft, 80, keys, edge);
        if (s.Done is { } done) Bar(g, edge, 95, whole - 2 * edge, 8, done, Color.FromArgb(56, ink), look.Own ? ink : accent);
        Ends(g, s.Busy.Length > 0 ? s.Busy : s.Left, s.Ends, 18, soft, 128, keys, edge);
        Rim(g, look, whole, Color.FromArgb(s.Playing ? 255 : 110, accent), s.Playing);
        return b;
    }

    // ---------- the tile of the Seek dial ----------

    private static readonly Dictionary<string, string> Tiles = new();

    /// <summary>A clock, or a calendar or bell for an episode that comes out, on the color of the service.</summary>
    public static string Tile(string icon, string color)
    {
        if (Tiles.TryGetValue(icon + color, out var known)) return known;
        var c = ColorTranslator.FromHtml(color);
        var ink = .299 * c.R + .587 * c.G + .114 * c.B > 150 ? "#201a08" : "#ffffff";
        var paths = icon switch
        {
            "clock" => "<circle cx=\"12\" cy=\"12\" r=\"8.500\"/><path d=\"M12 7.500V12l3 1.800\"/>",
            "bell" => "<path d=\"M5 16.500c1.500-1.500 1.500-3 1.500-6a5.500 5.500 0 0 1 11 0c0 3 0 4.500 1.500 6zM10.300 19.700h3.400\"/>",
            _ => "<rect x=\"3.500\" y=\"5\" width=\"17\" height=\"15.500\" rx=\"2.500\"/><path d=\"M3.500 10h17M8 3v4M16 3v4\"/>",
        };
        using var b = Svg.SvgDocument.FromSvg<Svg.SvgDocument>($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"80\" height=\"80\" viewBox=\"0 0 40 40\"><rect width=\"40\" height=\"40\" rx=\"5\" fill=\"{color}\"/><g transform=\"translate(6.800 6.800) scale(1.1)\" fill=\"none\" stroke=\"{ink}\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{paths}</g></svg>").Draw(80, 80);
        return Tiles[icon + color] = ArtworkService.DataUrl(b);
    }

    public static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    public static string TimeOfDay(DateTime t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);
}
