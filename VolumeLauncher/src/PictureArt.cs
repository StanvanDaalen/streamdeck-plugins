using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace GameVolume;

/// <summary>
/// The Picture look shared by Scarlett Switch, System Volume and Game Volume (Scarlett's is the example): dark on the
/// left for the name, a soft glow at the right in a colour you choose (or none), and at the right either the device's
/// or game's icon, very large and faint and running off the edge, or a logo you picked yourself. Darker at the bottom
/// for the volume row. Linked into Scarlett Switch.
/// </summary>
internal static class PictureArt
{
    public const string GlowKey = "glow";

    private static readonly Dictionary<string, string> Cache = new();

    /// <summary>
    /// The glow colour for a dial's "glow" setting: "off" → none, "white", "auto" → <paramref name="auto"/>
    /// (the game's or icon's colour), or a colour like "#FF8800". Without a choice: <paramref name="fallback"/>.
    /// </summary>
    public static Color? Glow(string? setting, Color? auto, string fallback = "white")
    {
        var s = string.IsNullOrEmpty(setting) ? fallback : setting;
        if (s == "off") return null;
        if (s == "white") return Color.White;
        if (s == "auto") return auto ?? Color.White;
        try { return ColorTranslator.FromHtml(s); } catch { return Color.White; }
    }

    /// <summary>The picture (400x200, twice the screen) as a PNG data URL; <paramref name="key"/> names icon and logo for the cache.</summary>
    public static string Backdrop(string key, Bitmap icon, string? logoFile, Color? glow, bool dim)
    {
        var id = $"{key}|{logoFile}|{glow?.ToArgb()}|{dim}";
        lock (Cache) if (Cache.TryGetValue(id, out var hit)) return hit;
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            g.Clear(Color.FromArgb(0x10, 0x10, 0x10));
            if (glow is { } color)
            {
                // White and other light colours glow softer, so they do not wash out the text.
                int alpha = (int)((dim ? 0.6f : 1f) * (color.GetBrightness() > 0.8f ? 120 : 220));
                using var path = new GraphicsPath();
                path.AddEllipse(110, -170, 460, 460);
                using var brush = new PathGradientBrush(path)
                {
                    CenterColor = Color.FromArgb(alpha, color),
                    SurroundColors = new[] { Color.FromArgb(0, color) },
                    CenterPoint = new PointF(330, 60),
                };
                g.FillPath(brush, path);
            }
            bool logo = logoFile != null && DrawLogo(g, logoFile, new RectangleF(224, 22, 156, 76), dim ? 0.35f : 0.7f);
            if (!logo)
            {
                using var attrs = new ImageAttributes();
                attrs.SetColorMatrix(new ColorMatrix { Matrix33 = dim ? 0.15f : 0.30f });
                g.DrawImage(icon, new Rectangle(232, -18, 236, 236), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
            }
            using (var left = new LinearGradientBrush(new Rectangle(0, 0, 260, 200),
                       Color.FromArgb(200, 0x10, 0x10, 0x10), Color.FromArgb(0, 0x10, 0x10, 0x10), 0f))
                g.FillRectangle(left, 0, 0, 260, 200);
            using (var bottom = new LinearGradientBrush(new Rectangle(0, 96, 400, 104), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(170, 0, 0, 0), 90f))
                g.FillRectangle(bottom, 0, 97, 400, 103);
        }
        var url = ArtworkService.DataUrl(bmp);
        lock (Cache)
        {
            if (Cache.Count > 64) Cache.Clear();
            Cache[id] = url;
        }
        return url;
    }

    /// <summary>
    /// A logo (Beyerdynamic, Yamaha, …) in white, kept in proportion and right-aligned in <paramref name="box"/>, so
    /// any logo (black, coloured) reads on the dark picture. It needs a transparent background (PNG or SVG).
    /// </summary>
    private static bool DrawLogo(Graphics g, string file, RectangleF box, float alpha)
    {
        try
        {
            if (!File.Exists(file)) return false;
            using var logo = LoadLogo(file);
            if (logo == null) return false;
            float scale = Math.Min(box.Width / logo.Width, box.Height / logo.Height);
            float w = logo.Width * scale, h = logo.Height * scale;
            var dest = new RectangleF(box.Right - w, box.Y + (box.Height - h) / 2, w, h);
            using var attrs = new ImageAttributes();
            attrs.SetColorMatrix(new ColorMatrix(new[]
            {
                new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 },
                new float[] { 0, 0, 0, alpha, 0 }, new float[] { 1, 1, 1, 0, 1 },
            }));
            g.DrawImage(logo, Rectangle.Round(dest), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, attrs);
            return true;
        }
        catch (Exception e) { SettingsStore.Log("logo: " + e.Message); return false; }
    }

    private static Bitmap? LoadLogo(string file)
    {
        if (!file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return new Bitmap(file);
        var doc = Svg.SvgDocument.Open(file);
        var size = doc.GetDimensions();
        if (size.Width <= 0 || size.Height <= 0) return doc.Draw(400, 400);
        float scale = 400 / Math.Max(size.Width, size.Height);
        return doc.Draw((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
    }
}
