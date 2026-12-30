using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace SonosControl;

/// <summary>The dials while they are your speakers, and the key that opens them. All measures are those of a dial, 200x100; drawn twice as large.</summary>
internal static class PanelTiles
{
    private static readonly Color White = Color.White, Dim = ColorTranslator.FromHtml("#a9adb8"), Edge = ColorTranslator.FromHtml("#565b66"),
        Back = ColorTranslator.FromHtml("#1d1f24"), Light = ColorTranslator.FromHtml("#383c45"), Rail = ColorTranslator.FromHtml("#4d4d4d"),
        Body = ColorTranslator.FromHtml("#0c0d0f"), Rim = ColorTranslator.FromHtml("#aeb3bd"), RimOff = ColorTranslator.FromHtml("#4a4e58"), Dots = ColorTranslator.FromHtml("#6f7580"), DotsOff = ColorTranslator.FromHtml("#33363d");

    private static string Draw(int w, int h, float scale, Action<Graphics> draw)
    {
        using var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(scale, scale);
            draw(g);
        }
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static string Tile(Color rim, Color back, Action<Graphics> draw) => Draw(400, 200, 2, g =>
    {
        using var shape = PanelArt.Rounded(new RectangleF(7, 9, 186, 82), 6);
        using (var fill = new SolidBrush(back)) g.FillPath(fill, shape);
        draw(g);
        using var pen = new Pen(rim, 2.5f);
        g.DrawPath(pen, shape);
    });

    /// <summary>Text on a line at <paramref name="y"/>; smaller when it does not fit, and cut off when it is still too long.</summary>
    private static void Text(Graphics g, string text, float x, float y, float size, Color color, float width, bool strong = true, bool right = false)
    {
        using var f = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter, Alignment = right ? StringAlignment.Far : StringAlignment.Near };
        for (float s = size; ; s -= .5f)
        {
            using var font = new Font(strong ? "Segoe UI Semibold" : "Segoe UI", s, GraphicsUnit.Pixel);
            if (s > size * .8f && g.MeasureString(text, font, 2000, f).Width > width) continue;
            using var brush = new SolidBrush(color);
            float top = y - s * font.FontFamily.GetCellAscent(font.Style) / font.FontFamily.GetEmHeight(font.Style);
            g.DrawString(text, font, brush, new RectangleF(right ? x - width : x, top, width, s * 1.6f), f);
            return;
        }
    }

    private static void Bar(Graphics g, double part, Color color)
    {
        void Line(float w, Color c)
        {
            if (w < 1) return;
            using var shape = PanelArt.Rounded(new RectangleF(18, 77, Math.Max(w, 5), 5), 2.4f);
            using var fill = new SolidBrush(c);
            g.FillPath(fill, shape);
        }
        Line(164, Rail);
        Line((float)(164 * Math.Clamp(part, 0, 1)), color);
    }

    // The speakers are black with a light edge; one that does not take part is dimmed. Small drawings leave out the grille.

    private static void Shape(Graphics g, float x, float y, float scale, GraphicsPath shape, bool on, Action? inside)
    {
        var was = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(scale, scale);
        using (var fill = new SolidBrush(Body)) g.FillPath(fill, shape);
        inside?.Invoke();
        using (var pen = new Pen(on ? Rim : RimOff, 1.3f / scale) { LineJoin = LineJoin.Round }) g.DrawPath(pen, shape);
        g.Restore(was);
    }

    private static void Grille(Graphics g, float x0, float x1, float y0, float y1, float dx, float dy, float size, bool on)
    {
        using var dot = new SolidBrush(on ? Dots : DotsOff);
        int row = 0;
        for (float y = y0; y <= y1; y += dy, row++) for (float x = x0 + row % 2 * dx / 2; x <= x1; x += dx) g.FillEllipse(dot, x - size / 2, y - size / 2, size, size);
    }

    /// <summary>A long and low soundbar, 100x14.</summary>
    private static void Soundbar(Graphics g, float x, float y, float scale, bool on, bool small = false)
    {
        using var shape = PanelArt.Rounded(new RectangleF(0, 0, 100, 14), 5);
        Shape(g, x, y, scale, shape, on, small ? null : () => Grille(g, 6, 95, 4.5f, 11, 3.6f, 3.2f, 1.5f, on));
    }

    private static GraphicsPath Outline()
    {
        var shape = new GraphicsPath();
        // Rounded corners as quadratic curves, drawn as the cubic ones Windows has.
        void Corner(PointF a, PointF c, PointF b) => shape.AddBezier(a, new(a.X + (c.X - a.X) * 2 / 3, a.Y + (c.Y - a.Y) * 2 / 3), new(b.X + (c.X - b.X) * 2 / 3, b.Y + (c.Y - b.Y) * 2 / 3), b);
        Corner(new(24, 0), new(27.5f, 0), new(27.6f, 3.5f));
        Corner(new(28, 36), new(28, 40), new(24, 40));
        Corner(new(4, 40), new(0, 40), new(0, 36));
        Corner(new(.4f, 3.5f), new(.5f, 0), new(4, 0));
        shape.CloseFigure();
        return shape;
    }

    /// <summary>The same speaker in white, for on black: the line, the name and the grille are cut out, as in the white icons.</summary>
    internal static void WhiteSpeaker(Graphics g, float x, float y, float scale, Color color)
    {
        var was = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(scale, scale);
        using (var shape = Outline()) using (var fill = new SolidBrush(color)) g.FillPath(fill, shape);
        using var cut = new SolidBrush(Color.Black);
        g.FillRectangle(cut, .3f, 7.6f, 27.4f, 1.1f);
        using var word = new GraphicsPath();
        using var font = new FontFamily("Segoe UI");
        using var middle = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        word.AddString("SONOS", font, (int)FontStyle.Bold, 5.4f, new PointF(14, 4.2f), middle);
        g.FillPath(cut, word);
        for (int row = 0; row < 6; row++) for (int at = 0; at < 6; at++) g.FillEllipse(cut, 4 + at * 4 - .95f, 13 + row * 4.5f - .95f, 1.9f, 1.9f);
        g.Restore(was);
    }

    /// <summary>A loose speaker, 28x40: a smooth top, the grille, and a thin smooth edge below.</summary>
    internal static void Speaker(Graphics g, float x, float y, float scale, bool on, bool small = false)
    {
        using var shape = Outline();
        Shape(g, x, y, scale, shape, on, () =>
        {
            using (var line = new Pen(on ? Dots : DotsOff, .6f)) { g.DrawLine(line, .4f, 7.5f, 27.6f, 7.5f); g.DrawLine(line, 0, 37, 28, 37); }
            if (small) return;
            Grille(g, 2, 26.3f, 9.5f, 35.8f, 1.9f, 1.75f, .85f, on);
            // The name on the top edge.
            using var word = new GraphicsPath();
            using var font = new FontFamily("Segoe UI Semibold");
            using var middle = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            word.AddString("SONOS", font, 0, 4.4f, new PointF(14, 4.1f), middle);
            using var ink = new SolidBrush(on ? White : Edge);
            g.FillPath(ink, word);
        });
    }

    /// <summary>A subwoofer, 40x38: a square block you can look through.</summary>
    private static void Subwoofer(Graphics g, float x, float y, float scale, bool on)
    {
        using var shape = PanelArt.Rounded(new RectangleF(0, 0, 40, 38), 6);
        using var hole = PanelArt.Rounded(new RectangleF(14, 7, 12, 24), 3);
        shape.FillMode = FillMode.Alternate;
        shape.AddPath(hole, false);
        Shape(g, x, y, scale, shape, on, null);
    }

    /// <param name="soundbar">Takes part or not; null: there is none.</param>
    /// <param name="others">The loose speakers, the first two are drawn.</param>
    public static string All(bool? soundbar, bool[] others, int? volume, string line) => Tile(White, Light, g =>
    {
        float top = soundbar == null ? 25 : 17;
        if (soundbar is { } on) Soundbar(g, 16, others.Length == 0 ? 39 : 56, .5f, on, true);
        if (others.Length == 1) Speaker(g, 30.1f, top, .78f, others[0], true);
        if (others.Length > 1) { Speaker(g, 18.5f, top, .78f, others[0], true); Speaker(g, 41.7f, top, .78f, others[1], true); }
        Text(g, "All", 74, 39, 17, White, 60);
        Text(g, volume is { } v ? v + "%" : "", 182, 39, 16, White, 44, right: true);
        Text(g, line, 74, 59, 12, Dim, 108, strong: false);
        Bar(g, (volume ?? 0) / 100.0, White);
    });

    /// <summary>Drawing and text are in the same place on every room.</summary>
    public static string Room(bool soundbar, bool sub, string name, string model, bool on, int? volume) => Tile(on ? White : Edge, on ? Light : Back, g =>
    {
        if (!soundbar) Speaker(g, 22.5f, 17, 1.32f, on);
        else if (sub) { Subwoofer(g, 22.5f, 17, .93f, on); Soundbar(g, 14.5f, 59, .53f, on); }
        else Soundbar(g, 14.5f, 40, .53f, on);
        Text(g, name, 74, 39, 17, on ? White : Dim, 64);
        Text(g, !on ? "Off" : volume is { } v ? v + "%" : "", 182, 39, 16, on ? White : Dim, 44, strong: on, right: true);
        Text(g, model, 74, 59, 12, Dim, 108, strong: false);
        Bar(g, on ? (volume ?? 0) / 100.0 : 0, White);
    });

    /// <summary>One of several, chosen by turning: the setups, or the rooms that have no dial of their own.</summary>
    public static string Choose(string head, string name, int at, int count, bool on, bool busy) => Tile(on ? White : Edge, Back, g =>
    {
        Text(g, busy ? "Working…" : head, 18, 33, 13, Dim, 110, strong: false);
        Text(g, $"{at + 1} / {count}", 182, 33, 13, Dim, 50, strong: false, right: true);
        Text(g, name, 18, 62, 19, White, 164);
        for (int i = 0; i < Math.Min(count, 12); i++)
            using (var dot = new SolidBrush(i == at ? White : Rail)) g.FillEllipse(dot, 18.5f + i * 13, 75.5f, 7, 7);
    });

    public static string Now(byte[]? cover, string title, string artist, double? part, bool playing) => Tile(Edge, Back, g =>
    {
        var box = new RectangleF(18, 19, 44, 44);
        using var shape = PanelArt.Rounded(box, 5);
        bool drawn = false;
        if (cover != null)
            try
            {
                using var ms = new MemoryStream(cover);
                using var from = new Bitmap(ms);
                using var small = new Bitmap(88, 88, PixelFormat.Format32bppArgb);
                using (var s = Graphics.FromImage(small))
                {
                    s.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    s.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    float side = Math.Min(from.Width, from.Height);
                    s.DrawImage(from, new RectangleF(0, 0, 88, 88), new RectangleF((from.Width - side) / 2, (from.Height - side) / 2, side, side), GraphicsUnit.Pixel);
                    if (!playing) using (var dark = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) s.FillRectangle(dark, 0, 0, 88, 88);
                }
                using var brush = new TextureBrush(small);
                brush.TranslateTransform(box.X, box.Y);
                brush.ScaleTransform(.5f, .5f);
                g.FillPath(brush, shape);
                drawn = true;
            }
            catch (Exception e) when (e is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { }
        if (!drawn)
        {
            WhiteSpeaker(g, 22, 17, 1.32f, playing ? White : ColorTranslator.FromHtml("#c4c8d0"));
        }
        Text(g, title, 72, artist.Length > 0 ? 37 : 47, 16, White, 112);
        Text(g, artist, 72, 57, 13, Dim, 112, strong: false);
        if (part is { } p) Bar(g, p, playing ? White : ColorTranslator.FromHtml("#8b8f99"));
    });

    // ---------- the key ----------

    private static readonly Dictionary<string, Bitmap?> Logos = new();

    /// <summary>Your own picture from this PC; null when it cannot be read.</summary>
    private static Bitmap? Logo(string path)
    {
        if (path.Length == 0) return null;
        string id;
        try { id = path + File.GetLastWriteTimeUtc(path).Ticks; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        if (Logos.TryGetValue(id, out var hit)) return hit;
        Bitmap? made = null;
        try
        {
            using var from = new Bitmap(new MemoryStream(File.ReadAllBytes(path)));
            // Only the part with something on it, so that it is centered whatever the empty edge of the file.
            using var small = new Bitmap(from, new Size(Math.Max(1, from.Width * 400 / Math.Max(from.Width, from.Height)), Math.Max(1, from.Height * 400 / Math.Max(from.Width, from.Height))));
            int x0 = small.Width, y0 = small.Height, x1 = -1, y1 = -1;
            for (int y = 0; y < small.Height; y++) for (int x = 0; x < small.Width; x++)
                if (small.GetPixel(x, y).A > 24) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
            if (x1 >= x0) made = small.Clone(new Rectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1), PixelFormat.Format32bppArgb);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { Log.Write("logo: " + e.Message); }
        if (Logos.Count > 16) Logos.Clear();
        return Logos[id] = made;
    }

    internal static readonly Color Quiet = ColorTranslator.FromHtml("#8b93a3");

    /// <summary>The background of a key: dark with a glow and a border, your own color, or nothing (icon).</summary>
    internal static void Ground(Graphics g, string style, Color own, Color rim, bool edge)
    {
        if (style == "icon") return;
        if (style != "color" && Block.Wash(g, rim, edge ? 1 : .5)) { if (edge) Block.Rim(g, rim); return; }
        using var tile = PanelArt.Rounded(new RectangleF(3, 3, 138, 138), 18);
        using (var fill = new SolidBrush(style == "color" ? own : Color.FromArgb(0x10, 0x10, 0x14))) g.FillPath(fill, tile);
        if (style != "color")
        {
            using var round = new GraphicsPath();
            round.AddEllipse(2, -4, 140, 140);
            using var glow = new PathGradientBrush(round) { CenterColor = Color.FromArgb(105, rim), SurroundColors = [Color.FromArgb(0, rim)] };
            g.SetClip(tile);
            g.FillPath(glow, round);
            g.ResetClip();
        }
        if (edge) Block.Rim(g, rim);
    }

    /// <summary>The key that puts the speakers on the dials: your logo, or a speaker. A white rim while they are there.</summary>
    public static string Key(string style, Color own, string logo, bool open, bool offline) => Draw(144, 144, 1, g =>
    {
        g.Clear(Color.Black);
        Ground(g, style, own, open ? White : Quiet, style != "color" || open);
        float strength = offline ? .4f : style == "icon" && !open ? .6f : 1;
        if (Logo(logo) is { } picture)
        {
            float scale = Math.Min(104f / picture.Width, 90f / picture.Height), w = picture.Width * scale, h = picture.Height * scale;
            using var a = new ImageAttributes();
            a.SetColorMatrix(new ColorMatrix { Matrix33 = strength });
            g.DrawImage(picture, Rectangle.Round(new RectangleF(72 - w / 2, 72 - h / 2, w, h)), 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, a);
            return;
        }
        bool on = !offline && (style != "icon" || open);
        Speaker(g, 72 - 14 * 2.25f, 72 - 20 * 2.25f, 2.25f, on);
    });
}
