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

    /// <summary>The "glowLevel" setting: how strong the glow is (Low, Medium, High).</summary>
    public const string GlowLevelKey = "glowLevel";

    /// <summary>The strength for a "glowLevel" setting: "low", "medium" (the default) or "high".</summary>
    public static float Level(string? setting) => setting switch { "low" => 0.5f, "high" => 1.7f, _ => 1f };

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
    public static string Backdrop(string key, Bitmap icon, string? logoFile, Color? glow, bool dim, float level = 1f)
    {
        var id = $"{key}|{logoFile}|{glow?.ToArgb()}|{dim}|{level}";
        lock (Cache) if (Cache.TryGetValue(id, out var hit)) return hit;
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            g.Clear(Color.FromArgb(0x10, 0x10, 0x10));
            if (glow is { } color) DrawGlow(g, color, new PointF(330, 60), 230, dim, level);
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

    /// <summary>A soft round glow around <paramref name="center"/>; a stronger level is brighter and wider.</summary>
    private static void DrawGlow(Graphics g, Color color, PointF center, float radius, bool dim, float level)
    {
        // White and other light colours glow softer, so they do not wash out the text.
        int alpha = (int)Math.Min(255, (dim ? 0.6f : 1f) * level * (color.GetBrightness() > 0.8f ? 120 : 220));
        float r = radius * (level > 1f ? 1.15f : level < 1f ? 0.9f : 1f);
        using var path = new GraphicsPath();
        path.AddEllipse(center.X - r, center.Y - r, r * 2, r * 2);
        using var brush = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb(alpha, color),
            SurroundColors = new[] { Color.FromArgb(0, color) },
            CenterPoint = center,
        };
        g.FillPath(brush, path);
    }

    /// <summary>One card of the side-by-side picture: a device's icon, or its logo.</summary>
    public sealed record Side(Bitmap? Icon, string? LogoFile);

    /// <summary>The two cards of the side-by-side picture, in dial pixels (the picture is twice that).</summary>
    public static readonly RectangleF LeftCard = new(9, 11, 89, 52), RightCard = new(102, 11, 89, 52);

    /// <summary>
    /// The side-by-side Picture, like the separate tiles of Discord Control: two rounded cards with a gap between them,
    /// headphones left and speakers right, each with its icon (large and faint) or logo. The active card is lighter, with
    /// the glow and a thin frame; the other one is dark. The volume row goes below the cards, on the background:
    /// transparent (the touch strip background shows, Size Panel) or black (<paramref name="full"/>).
    /// <paramref name="active"/>: 0 left, 1 right, -1 neither.
    /// </summary>
    public static string Split(string key, Side left, Side right, int active, Color? glow, bool dim, float level = 1f, bool full = false)
    {
        var id = $"split|{key}|{left.LogoFile}|{right.LogoFile}|{active}|{glow?.ToArgb()}|{dim}|{level}|{full}";
        lock (Cache) if (Cache.TryGetValue(id, out var hit)) return hit;
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            g.Clear(full ? Color.Black : Color.Transparent);
            for (int i = 0; i < 2; i++)
            {
                var side = i == 0 ? left : right;
                bool on = i == active;
                var r = i == 0 ? LeftCard : RightCard;
                var card = new RectangleF(r.X * 2, r.Y * 2, r.Width * 2, r.Height * 2);
                using var shape = PanelArt.Rounded(card, 12);
                using (var fill = new SolidBrush(on ? Color.FromArgb(0x1E, 0x1E, 0x1E) : Color.FromArgb(0x14, 0x14, 0x14)))
                    g.FillPath(fill, shape);
                var state = g.Save();
                g.SetClip(shape);
                if (on && glow is { } color) DrawGlow(g, color, new PointF(card.Right - 40, card.Y + 60), 130, dim, level);
                bool logo = side.LogoFile != null && DrawLogo(g, side.LogoFile, new RectangleF(card.X + 50, card.Y + 50, card.Width - 64, card.Height - 58),
                    (dim ? 0.5f : 1f) * (on ? 0.8f : 0.3f));
                if (!logo && side.Icon is { } icon)
                {
                    using var attrs = new ImageAttributes();
                    attrs.SetColorMatrix(new ColorMatrix { Matrix33 = (dim ? 0.5f : 1f) * (on ? 0.35f : 0.12f) });
                    g.DrawImage(icon, new Rectangle((int)card.Right - 92, (int)card.Y + 18, 110, 110), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
                }
                // Darker behind the names at the top left.
                using (var shade = new LinearGradientBrush(new RectangleF(card.X, card.Y, card.Width, card.Height), Color.FromArgb(170, 0x12, 0x12, 0x12), Color.FromArgb(0, 0x12, 0x12, 0x12), 20f))
                    g.FillRectangle(shade, card);
                g.Restore(state);
                using var frame = new Pen(on ? Color.FromArgb(dim ? 50 : 110, 255, 255, 255) : Color.FromArgb(35, 255, 255, 255), 2f);
                g.DrawPath(frame, shape);
            }
        }
        var url = ArtworkService.DataUrl(bmp);
        lock (Cache)
        {
            if (Cache.Count > 64) Cache.Clear();
            Cache[id] = url;
        }
        return url;
    }

    /// <summary>A small picture of a logo for the settings: in white on the dark tile, as the dial shows it; null when the file can't be read.</summary>
    public static string? LogoThumb(string file)
    {
        using var bmp = new Bitmap(96, 96, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            using var tile = PanelArt.Rounded(new RectangleF(0, 0, 96, 96), 12);
            using var fill = new SolidBrush(Color.FromArgb(0x2E, 0x2E, 0x2E));
            g.FillPath(fill, tile);
            if (!DrawLogo(g, file, new RectangleF(10, 10, 76, 76), 1f, center: true)) return null;
        }
        return ArtworkService.DataUrl(bmp);
    }

    /// <summary>
    /// A logo (Beyerdynamic, Yamaha, …) in white, kept in proportion and right-aligned in <paramref name="box"/>, so
    /// any logo (black, coloured) reads on the dark picture. It needs a transparent background (PNG or SVG).
    /// </summary>
    private static bool DrawLogo(Graphics g, string file, RectangleF box, float alpha, bool center = false)
    {
        try
        {
            if (!File.Exists(file)) return false;
            using var logo = LoadLogo(file);
            if (logo == null) return false;
            float scale = Math.Min(box.Width / logo.Width, box.Height / logo.Height);
            float w = logo.Width * scale, h = logo.Height * scale;
            var dest = new RectangleF(center ? box.X + (box.Width - w) / 2 : box.Right - w, box.Y + (box.Height - h) / 2, w, h);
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
        if (!file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return ArtworkService.LoadImageFile(file);
        var doc = Svg.SvgDocument.Open(file);
        var size = doc.GetDimensions();
        if (size.Width <= 0 || size.Height <= 0) return doc.Draw(400, 400);
        float scale = 400 / Math.Max(size.Width, size.Height);
        return doc.Draw((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
    }
}
