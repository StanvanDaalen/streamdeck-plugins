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

    /// <summary>
    /// Game Volume while its game is closed: the game's logo large and clear at the right, its top level with the name
    /// and its right side level with the end of the volume bar, in a glow behind it. An icon on a dark square (like
    /// Lunar Client's) shows only its light drawing, fading softly into the glow; any other logo shows whole and sharp.
    /// </summary>
    public static string Emblem(string key, Bitmap icon, Color? glow, float level = 1f)
    {
        var id = $"emblem|{key}|{glow?.ToArgb()}|{level}";
        lock (Cache) if (Cache.TryGetValue(id, out var hit)) return hit;
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            g.Clear(Color.FromArgb(0x10, 0x10, 0x10));
            using var logo = SoftIcon(icon, 200, 0.85f);
            var drawn = Drawn(logo);
            // What shows of the logo fits a square box with the same room above it (to the inside of the Panel's color
            // ring, y 19 in the picture), below it (to the volume bar, y 166) and at its right (to the ring, x 385), and
            // is centred in it. The name of this look ends at x 244, so it never runs into the logo.
            const float room = 18, boxTop = 19 + room, boxRight = 385 - room, box = 166 - room - boxTop;
            float scale = Math.Min(box / drawn.Height, box / drawn.Width);
            float x = boxRight - box / 2 - (drawn.Left + drawn.Width / 2f) * scale, y = boxTop + box / 2 - (drawn.Top + drawn.Height / 2f) * scale;
            if (glow is { } color)
                DrawGlow(g, color, new PointF(x + (drawn.Left + drawn.Width / 2f) * scale, y + (drawn.Top + drawn.Height / 2f) * scale), 190, true, level);
            g.DrawImage(logo, x, y, logo.Width * scale, logo.Height * scale);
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
    /// The icon at <paramref name="size"/> px and <paramref name="opacity"/>, whole and sharp. Only when its border is
    /// dark (a light drawing on a dark square, like Lunar Client) the dark parts become see-through and the drawing
    /// fades out towards the edges, so only the drawing shows and no hard line where the square ends.
    /// </summary>
    private static Bitmap SoftIcon(Bitmap icon, int size, float opacity)
    {
        var dst = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(dst)) g.DrawImage(icon, 0, 0, size, size);
        var rect = new Rectangle(0, 0, size, size);
        var data = dst.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var px = new int[size * size];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);

        static float Lum(int c) => (0.30f * ((c >> 16) & 255) + 0.59f * ((c >> 8) & 255) + 0.11f * (c & 255)) / 255f;
        // Is the icon a drawing on a dark square? Look at the opaque pixels a little inside its edge.
        float dark = 0; int seen = 0, m = size / 8;
        for (int i = m; i < size - m; i++)
            foreach (var c in new[] { px[m * size + i], px[(size - 1 - m) * size + i], px[i * size + m], px[i * size + size - 1 - m] })
                if ((c >>> 24) > 128) { dark += Lum(c) < 0.15f ? 1 : 0; seen++; }
        bool key = seen > 0 && dark / seen > 0.8f;
        float half = size / 2f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int c = px[y * size + x];
            float a = (c >>> 24) / 255f;
            if (a <= 0) continue;
            float dx = Math.Abs(x + 0.5f - half) / half, dy = Math.Abs(y + 0.5f - half) / half;
            a *= opacity;
            // Only on a dark square: its dark parts go, and what is left fades out towards the edges.
            if (key) a *= Smooth(0.10f, 0.45f, Lum(c)) * (1f - Smooth(0.55f, 1f, MathF.Sqrt(dx * dx + dy * dy) / 1.25f));
            px[y * size + x] = ((int)(a * 255) << 24) | (c & 0xFFFFFF);
        }
        System.Runtime.InteropServices.Marshal.Copy(px, 0, data.Scan0, px.Length);
        dst.UnlockBits(data);
        return dst;
    }

    private static float Smooth(float from, float to, float x)
    {
        float t = Math.Clamp((x - from) / (to - from), 0f, 1f);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Where a picture actually has something drawn (more than faint), so it can be lined up by what you see.</summary>
    private static Rectangle Drawn(Bitmap b)
    {
        int minX = b.Width, minY = b.Height, maxX = -1, maxY = -1;
        var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var px = new int[b.Width * b.Height];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
        b.UnlockBits(data);
        for (int y = 0; y < b.Height; y++)
        for (int x = 0; x < b.Width; x++)
            if ((px[y * b.Width + x] >>> 24) > 40)
            {
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
        return maxX < 0 ? new Rectangle(0, 0, b.Width, b.Height) : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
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
    public static readonly RectangleF LeftCard = new(9, 10, 89, 56), RightCard = new(102, 10, 89, 56);

    /// <summary>
    /// The side-by-side Picture, like the separate tiles of Discord Control: two rounded cards with a gap between them,
    /// headphones left and speakers right, each with its icon or logo centred at the top (the name goes below it, as
    /// text). The active card is lighter, with the glow and a thin frame; the other one is dark and its icon dim. The
    /// volume row goes below the cards, on the background: transparent (the touch strip background shows, Size Panel)
    /// or black (<paramref name="full"/>). <paramref name="active"/>: 0 left, 1 right, -1 neither.
    /// </summary>
    public static string Split(string key, Side left, Side right, int active, Color? glow, bool dim, float level = 1f, bool full = false, string? ring = null)
    {
        var id = $"split2|{key}|{left.LogoFile}|{right.LogoFile}|{active}|{glow?.ToArgb()}|{dim}|{level}|{full}|{ring}";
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
                using (var fill = new SolidBrush(on ? Color.FromArgb(0x22, 0x22, 0x22) : Color.FromArgb(0x14, 0x14, 0x14)))
                    g.FillPath(fill, shape);
                float cx = card.X + card.Width / 2;
                var state = g.Save();
                g.SetClip(shape);
                if (on && glow is { } color) DrawGlow(g, color, new PointF(cx, card.Y + 40), 110, dim, level);
                g.Restore(state);
                float alpha = (dim ? 0.5f : 1f) * (on ? 1f : 0.4f);
                // The picture's box: centred, above the name (the name sits at y 42–58 of the dial).
                var box = new RectangleF(card.X + 20, card.Y + 14, card.Width - 40, 50);
                bool logo = side.LogoFile != null && DrawLogo(g, side.LogoFile, box, alpha, center: true);
                if (!logo && side.Icon is { } icon)
                {
                    using var attrs = new ImageAttributes();
                    attrs.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
                    float s = box.Height;
                    g.DrawImage(icon, new Rectangle((int)(cx - s / 2), (int)box.Y, (int)s, (int)s), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
                }
                if (ring != null)
                {
                    // Color ring: one per card, full on the one in use (with its glow), 40% on the other.
                    var st = g.Save();
                    g.ScaleTransform(2, 2);
                    PanelArt.DrawRing(g, r, 6, ColorTranslator.FromHtml(ring), on ? 1f : 0.4f);
                    g.Restore(st);
                    continue;
                }
                using var frame = new Pen(on ? Color.FromArgb(dim ? 50 : 120, 255, 255, 255) : Color.FromArgb(30, 255, 255, 255), 2f);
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

    /// <summary>
    /// The Tiles picture (Scarlett Switch), made like the two-call tiles of Discord Control: headphones left, speakers
    /// right, each tile one of the two panels of your touch strip background (Size Panel: the piece of your background
    /// between two dials, <paramref name="seam"/>, goes between them, so one dial looks like two), or each half of the
    /// screen (Full). The icon or logo large in the tile, darker towards the bottom, the name over it at the bottom left.
    /// The tile not in use is dimmed; the one in use has a thin white edge and the glow. <paramref name="up"/> 0 is at
    /// rest; 1 is while the dial turns: the tiles are lower cards at the top, the seam gone, and the volume row (a layout
    /// item) shows below them. In between are the frames of the slide.
    /// </summary>
    public static string Tiles(string key, Side left, Side right, string leftName, string rightName, int active, Color? glow, bool dim, float level, bool full, float up, Bitmap? seam = null, string? ring = null)
    {
        up = Math.Clamp(up, 0f, 1f);
        var id = $"tiles3|{key}|{left.LogoFile}|{right.LogoFile}|{leftName}|{rightName}|{active}|{glow?.ToArgb()}|{dim}|{level}|{full}|{up:0.00}|{seam?.GetHashCode()}|{ring}";
        lock (Cache) if (Cache.TryGetValue(id, out var hit)) return hit;
        float ease = up * up * (3 - 2 * up);
        static RectangleF Mix(RectangleF a, RectangleF b, float t) =>
            new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Width + (b.Width - a.Width) * t, a.Height + (b.Height - a.Height) * t);
        // In dial pixels. At rest: the two panels (Panel) or the two halves (Full). Turning: cards at the top, above the volume row (y 66-86).
        var rest = full ? new[] { new RectangleF(0, 0, 98, 100), new RectangleF(102, 0, 98, 100) } : new[] { new RectangleF(6, 8, 88, 84), new RectangleF(106, 8, 88, 84) };
        var high = full ? new[] { new RectangleF(4, 4, 94, 54), new RectangleF(102, 4, 94, 54) } : new[] { new RectangleF(10, 12, 86, 46), new RectangleF(104, 12, 86, 46) };
        float radius = full ? 8 : 6;
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            g.Clear(full ? Color.Black : Color.Transparent);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(2, 2);
            // The seam between the two panels, fading out as the tiles slide up (one panel holds the volume row then).
            if (!full && seam != null && ease < 1)
            {
                using var attrs = new ImageAttributes();
                attrs.SetColorMatrix(new ColorMatrix { Matrix33 = 1 - ease });
                var mode = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImage(seam, new Rectangle(88, 0, 24, 100), 0, 0, seam.Width, seam.Height, GraphicsUnit.Pixel, attrs);
                g.InterpolationMode = mode;
            }
            for (int i = 0; i < 2; i++)
            {
                var side = i == 0 ? left : right;
                bool on = i == active;
                var r = Mix(rest[i], high[i], ease);
                using var shape = PanelArt.Rounded(r, radius);
                var state = g.Save();
                g.SetClip(shape);
                using (var bg = new SolidBrush(Color.FromArgb(0x2A, 0x2A, 0x2A))) g.FillRectangle(bg, r);
                if (on && glow is { } color) DrawGlow(g, color, new PointF(r.X + r.Width / 2, r.Y + r.Height * 0.4f), r.Width * 0.75f, dim, level);

                // The name: Semibold 12 at the bottom left, two lines at rest, one while turning; smaller when long, no word cut in two.
                var name = i == 0 ? leftName : rightName;
                int maxLines = ease < 0.5f ? 2 : 1;
                float textW = r.Width - 12;
                Font font = null!;
                foreach (var fs in new[] { 12f, 11.5f, 11f, 10.5f })
                {
                    font?.Dispose();
                    font = new Font("Segoe UI Semibold", fs, FontStyle.Regular, GraphicsUnit.Pixel);
                    var f = font;
                    bool wordsFit = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(wd => g.MeasureString(wd, f).Width <= textW);
                    if (wordsFit && g.MeasureString(name, font, (int)textW).Height <= 14 * maxLines + 2) break;
                }
                using var _ = font;
                int lines = Math.Clamp((int)Math.Round(g.MeasureString(name, font, (int)textW).Height / font.GetHeight(g)), 1, maxLines);
                float nameTop = r.Bottom - 5 - lines * 14;

                // The icon or logo, large, centred in the space above the name: it moves up with the name when the tiles slide up.
                float areaTop = r.Y + 5, areaBottom = nameTop;
                float sq = Math.Min(r.Width * 0.62f, areaBottom - areaTop);
                float cx = r.X + r.Width / 2, cy = (areaTop + areaBottom) / 2;
                float alpha = dim ? 0.5f : 1f;
                bool logo = side.LogoFile != null && DrawLogo(g, side.LogoFile, new RectangleF(r.X + 8, cy - sq * 0.4f, r.Width - 16, sq * 0.8f), alpha, center: true);
                if (!logo && side.Icon is { } icon)
                {
                    using var attrs = new ImageAttributes();
                    attrs.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
                    g.DrawImage(icon, Rectangle.Round(new RectangleF(cx - sq / 2, cy - sq / 2, sq, sq)), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
                }
                // Darker towards the bottom, so the name reads over the picture.
                using (var fade = new LinearGradientBrush(new RectangleF(r.X, r.Y + r.Height * 0.15f, r.Width, r.Height * 0.85f + 1), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(230, 0, 0, 0), 90f))
                    g.FillRectangle(fade, r.X, r.Y + r.Height * 0.15f + 0.5f, r.Width, r.Height * 0.85f);
                if (!on) using (var veil = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRectangle(veil, r);
                g.Restore(state);
                // Color ring: one per tile, full on the one in use, 40% on the other; no white edge then.
                if (ring != null) PanelArt.DrawRing(g, r, radius, ColorTranslator.FromHtml(ring), on ? 1f : 0.4f);
                else if (on)
                    using (var edge = new Pen(Color.FromArgb(dim ? 70 : 170, 255, 255, 255), 1.2f))
                    using (var path = PanelArt.Rounded(new RectangleF(r.X + 0.6f, r.Y + 0.6f, r.Width - 1.2f, r.Height - 1.2f), radius))
                        g.DrawPath(edge, path);

                using var brush = new SolidBrush(on && !dim ? Color.White : Color.FromArgb(0xC0, 0xC0, 0xC0));
                using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisWord };
                if (maxLines == 1) fmt.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(name, font, brush, new RectangleF(r.X + 6, nameTop - 1, textW, lines * 14 + 4), fmt);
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
            using var loaded = LoadLogo(file);
            if (loaded == null) return false;
            using var logo = Trim(loaded);
            // Logos of every shape look about as large: a wide word mark gets as much room (area) as a round
            // emblem fitted at 85% of the box height, and never more than fits in the box.
            float fit = Math.Min(box.Width / logo.Width, box.Height / logo.Height);
            float even = MathF.Sqrt(0.72f * box.Height * box.Height / (logo.Width * logo.Height));
            float scale = Math.Min(fit, even);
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

    /// <summary>The logo without the transparent edge around it, so a picture with a wide empty border is not drawn smaller.</summary>
    private static Bitmap Trim(Bitmap src)
    {
        var bmp = src.PixelFormat == PixelFormat.Format32bppArgb ? src : src.Clone(new Rectangle(0, 0, src.Width, src.Height), PixelFormat.Format32bppArgb);
        try
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var px = new byte[data.Stride * bmp.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
            bmp.UnlockBits(data);
            int left = bmp.Width, top = bmp.Height, right = -1, bottom = -1;
            for (int y = 0; y < bmp.Height; y++)
                for (int x = 0; x < bmp.Width; x++)
                    if (px[y * data.Stride + x * 4 + 3] > 24)
                    {
                        if (x < left) left = x;
                        if (x > right) right = x;
                        if (y < top) top = y;
                        if (y > bottom) bottom = y;
                    }
            if (right < 0) return new Bitmap(bmp);
            return bmp.Clone(new Rectangle(left, top, right - left + 1, bottom - top + 1), PixelFormat.Format32bppArgb);
        }
        finally { if (!ReferenceEquals(bmp, src)) bmp.Dispose(); }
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
