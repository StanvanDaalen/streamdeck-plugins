using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace SonosControl;

/// <summary>The dials while they are your speakers, and the key that opens them. All measures are those of a dial, 200x100; drawn twice as large.</summary>
internal static class PanelTiles
{
    private static readonly Color White = Color.White, Off = ColorTranslator.FromHtml("#5d626d"), Dim = ColorTranslator.FromHtml("#a9adb8"), Edge = ColorTranslator.FromHtml("#565b66"),
        Back = ColorTranslator.FromHtml("#1d1f24"), Light = ColorTranslator.FromHtml("#2c2f36"), Hole = ColorTranslator.FromHtml("#1b1c20"), Rail = ColorTranslator.FromHtml("#4d4d4d"), Still = ColorTranslator.FromHtml("#3d4149");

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

    /// <summary>A long and low soundbar with its round front and the holes of the grille, 96x11.</summary>
    private static void Soundbar(Graphics g, float x, float y, float scale, Color color)
    {
        var was = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(scale, scale);
        using var shape = PanelArt.Rounded(new RectangleF(0, 0, 96, 11), 5.4f);
        using (var fill = new SolidBrush(color)) g.FillPath(fill, shape);
        g.SetClip(shape, CombineMode.Intersect);
        using (var top = new SolidBrush(Color.FromArgb(56, Hole))) g.FillRectangle(top, 0, 0, 96, 2.6f);
        using (var hole = new SolidBrush(Color.FromArgb(140, Hole)))
            for (int i = 0; i < 26; i++) foreach (var q in new[] { 4.6f, 6.8f, 9f }) g.FillEllipse(hole, 8 + i * 3.2f - .62f, q - .62f, 1.24f, 1.24f);
        g.Restore(was);
    }

    /// <summary>A loose speaker, 24x34.</summary>
    private static void Speaker(Graphics g, float x, float y, float scale, Color color, Color? cones = null)
    {
        var was = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(scale, scale);
        using var shape = PanelArt.Rounded(new RectangleF(0, 0, 24, 34), 6);
        using (var fill = new SolidBrush(color)) g.FillPath(fill, shape);
        using (var hole = new SolidBrush(cones ?? Hole)) { g.FillEllipse(hole, 5.5f, 14.5f, 13, 13); g.FillEllipse(hole, 9.5f, 6, 5, 5); }
        g.Restore(was);
    }

    private static void Waves(Graphics g, float x, float y, int d, Color color)
    {
        using var pen = new Pen(color, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        void Wave(float x0, float h, float bend)
        {
            // A quadratic curve as the cubic one Windows draws.
            PointF a = new(x0, y - h), c = new(x0 + bend * d, y), b = new(x0, y + h);
            g.DrawBezier(pen, a, new(a.X + (c.X - a.X) * 2 / 3, a.Y + (c.Y - a.Y) * 2 / 3), new(b.X + (c.X - b.X) * 2 / 3, b.Y + (c.Y - b.Y) * 2 / 3), b);
        }
        Wave(x, 6, 4);
        Wave(x + 5 * d, 10, 6);
    }

    /// <param name="soundbar">Takes part or not; null: there is none.</param>
    /// <param name="others">The loose speakers, the first two are drawn.</param>
    public static string All(bool? soundbar, bool[] others, bool playing, int? volume, string line) => Tile(White, Light, g =>
    {
        float top = soundbar == null ? 24 : 30;
        if (soundbar is { } on) Soundbar(g, 29, others.Length == 0 ? 39 : 21, .42f, on ? White : Off);
        if (others.Length == 1) Speaker(g, 40.2f, top, .75f, others[0] ? White : Off);
        if (others.Length > 1) { Speaker(g, 29, top, .75f, others[0] ? White : Off); Speaker(g, 51.3f, top, .75f, others[1] ? White : Off); }
        Waves(g, 24, 42, -1, playing ? White : Still);
        Waves(g, 74.3f, 42, 1, playing ? White : Still);
        Text(g, "All", 92, 36, 16, White, 40);
        Text(g, volume is { } v ? v + "%" : "", 182, 36, 16, White, 50, right: true);
        Text(g, line, 92, 56, 12, Dim, 92, strong: false);
        Bar(g, (volume ?? 0) / 100.0, White);
    });

    public static string Room(bool soundbar, string name, string model, bool on, int? volume) => Tile(on ? White : Edge, Back, g =>
    {
        var ink = on ? White : Off;
        float x = soundbar ? 18 : 60, y = soundbar ? 34 : 39;
        if (soundbar) Soundbar(g, 18, 46, 1.02f, ink); else Speaker(g, 19, 20, 1.2f, ink);
        Text(g, name, x, y, 17, on ? White : Dim, 182 - x - 44);
        Text(g, !on ? "Off" : volume is { } v ? v + "%" : "", 182, y, 16, on ? White : Dim, 44, strong: on, right: true);
        Text(g, model, soundbar ? 124 : 60, soundbar ? 56 : 58, 12, Dim, soundbar ? 62 : 122, strong: false);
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
            using (var fill = new SolidBrush(Still)) g.FillPath(fill, shape);
            Speaker(g, 31.6f, 28.2f, .7f, playing ? White : Dim);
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

    /// <summary>The key that puts the speakers on the dials: your logo, or three speakers. A white rim while they are there.</summary>
    public static string Key(string style, Color own, string logo, bool open, bool offline) => Draw(144, 144, 1, g =>
    {
        g.Clear(Color.Black);
        var rim = open ? White : ColorTranslator.FromHtml("#8b93a3");
        var back = style == "color" ? own : Color.FromArgb(0x10, 0x10, 0x14);
        using var tile = PanelArt.Rounded(new RectangleF(3, 3, 138, 138), 18);
        if (style != "icon")
        {
            using (var fill = new SolidBrush(back)) g.FillPath(fill, tile);
            if (style != "color")
            {
                using var round = new GraphicsPath();
                round.AddEllipse(2, -4, 140, 140);
                using var glow = new PathGradientBrush(round) { CenterColor = Color.FromArgb(105, rim), SurroundColors = [Color.FromArgb(0, rim)] };
                g.SetClip(tile);
                g.FillPath(glow, round);
                g.ResetClip();
            }
            if (style != "color" || open) using (var pen = new Pen(rim, 5)) g.DrawPath(pen, tile);
        }
        float strength = offline ? .4f : style == "icon" && !open ? .6f : 1;
        if (Logo(logo) is { } picture)
        {
            float scale = Math.Min(104f / picture.Width, 90f / picture.Height), w = picture.Width * scale, h = picture.Height * scale;
            using var a = new ImageAttributes();
            a.SetColorMatrix(new ColorMatrix { Matrix33 = strength });
            g.DrawImage(picture, Rectangle.Round(new RectangleF(72 - w / 2, 72 - h / 2, w, h)), 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, a);
            return;
        }
        bool light = style == "color" && 0.299 * own.R + 0.587 * own.G + 0.114 * own.B > 135;
        var ink = Color.FromArgb((int)(255 * strength), light ? Color.FromArgb(16, 18, 22) : White);
        Soundbar(g, 28, 38, .917f, ink);
        Speaker(g, 34, 58, 1.35f, ink, light ? own : null);
        Speaker(g, 77.6f, 58, 1.35f, ink, light ? own : null);
    });
}
