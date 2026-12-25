using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace StanSpotify;

/// <summary>Draws the keys: a large icon, or a cover with a title, in the style of the App Key.</summary>
internal static class KeyArt
{
    public static readonly Color Green = ColorTranslator.FromHtml("#1ED760"), Dim = Color.FromArgb(0x6A, 0x6A, 0x6A);
    private static readonly string Glyphs = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "imgs", "glyphs"));
    private static readonly Dictionary<string, string> Files = new();

    /// <summary>One of our white icons in a color.</summary>
    public static Bitmap Glyph(string name, Color color, int size)
    {
        string svg;
        lock (Files)
            if (!Files.TryGetValue(name, out svg!)) Files[name] = svg = File.ReadAllText(Path.Combine(Glyphs, name + ".svg"));
        return Svg.SvgDocument.FromSvg<Svg.SvgDocument>(svg.Replace("#fff", ColorTranslator.ToHtml(Color.FromArgb(color.R, color.G, color.B)))).Draw(size, size);
    }

    private static string Draw(Action<Graphics> paint)
    {
        using var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            paint(g);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static void Centered(Graphics g, string text, float y, int size, Color color, bool bold)
    {
        // A longer name gets a smaller letter before it is cut off.
        using (var full = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            if (LyricsArt.Width(g, text, full) > 132) size -= 5;
        using var font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        text = LyricsArt.Cut(g, text, font, 132);
        g.DrawString(text, font, brush, (144 - LyricsArt.Width(g, text, font)) / 2, y, StringFormat.GenericTypographic);
    }

    /// <summary>An icon in the middle; with a text it moves up a little.</summary>
    public static string Icon(string glyph, Color color, string text = "", Color? textColor = null) => Draw(g =>
    {
        bool label = text.Length > 0;
        int size = label ? 74 : 88;
        using var icon = Glyph(glyph, color, size * 2);
        g.DrawImage(icon, (144 - size) / 2, label ? 20 : 28, size, size);
        if (label) Centered(g, text, 104, 23, textColor ?? Color.White, true);
    });

    /// <summary>A cover across the key with a title, a grey line, a timeline (0-1) and a small icon in the corner.</summary>
    public static string Cover(string? cover, string glyph, string title, string sub, double? progress = null,
        string? corner = null, Color? cornerColor = null, Color? bar = null) => Draw(g =>
    {
        bool text = title.Length > 0;
        if (cover != null && Load(cover) is { } picture) using (picture) g.DrawImage(picture, 0, 0, 144, 144);
        else using (var icon = Glyph(glyph, Dim, 128)) g.DrawImage(icon, 40, text ? 18 : 40, 64, 64);
        if (text || progress != null)
        {
            // Dark toward the bottom, so the text stays readable over any cover.
            using var shade = new LinearGradientBrush(new Rectangle(0, 40, 144, 105), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(242, 0, 0, 0), 90f)
            {
                InterpolationColors = new ColorBlend
                {
                    Colors = new[] { Color.FromArgb(0, 0, 0, 0), Color.FromArgb(200, 0, 0, 0), Color.FromArgb(242, 0, 0, 0) },
                    Positions = new[] { 0f, 0.48f, 1f },
                },
            };
            g.FillRectangle(shade, 0, 41, 144, 103);
        }
        int bottom = progress != null ? 122 : 136;
        using var big = new Font("Segoe UI", 18, FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 15, GraphicsUnit.Pixel);
        using var grey = new SolidBrush(Color.FromArgb(0xB3, 0xB3, 0xB3));
        int titleY = bottom - (sub.Length > 0 ? 42 : 24);
        if (text) g.DrawString(LyricsArt.Cut(g, title, big, 128), big, Brushes.White, 8, titleY, StringFormat.GenericTypographic);
        if (sub.Length > 0) g.DrawString(LyricsArt.Cut(g, sub, small, 128), small, grey, 8, bottom - 19, StringFormat.GenericTypographic);
        if (progress is { } p)
        {
            using var track = new SolidBrush(Color.FromArgb(0x4D, 0x4D, 0x4D));
            using var fill = new SolidBrush(bar ?? Green);
            using (var path = PanelArt.Rounded(new RectangleF(8, 128, 128, 7), 3.5f)) g.FillPath(track, path);
            if (p > 0) using (var path = PanelArt.Rounded(new RectangleF(8, 128, (float)Math.Max(7, 128 * Math.Clamp(p, 0, 1)), 7), 3.5f)) g.FillPath(fill, path);
        }
        if (corner != null)
        {
            using var under = new SolidBrush(Color.FromArgb(175, 0, 0, 0));
            g.FillEllipse(under, 107, 5, 32, 32);
            using var icon = Glyph(corner, cornerColor ?? Color.White, 40);
            g.DrawImage(icon, 113, 11, 20, 20);
        }
    });

    private static Bitmap? Load(string image)
    {
        try
        {
            if (image.StartsWith("data:image/png", StringComparison.Ordinal))
            {
                using var ms = new MemoryStream(Convert.FromBase64String(image[(image.IndexOf(',') + 1)..]));
                using var b = new Bitmap(ms);
                return new Bitmap(b);
            }
            var file = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", image));
            return File.Exists(file) ? Svg.SvgDocument.Open<Svg.SvgDocument>(file).Draw(144, 144) : null;
        }
        catch (Exception e) { Log.Write("key cover: " + e.Message); return null; }
    }
}
