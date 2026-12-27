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

    private static readonly string Official = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Elgato", "StreamDeck", "Plugins", "com.elgato.spotify.sdPlugin", "imgs");
    /// <summary>With Elgato's Spotify plugin installed the framed keys take its icons, read from its folder like the dial does.</summary>
    private static readonly Dictionary<string, string> OfficialFiles = new()
    {
        ["play"] = "playback/play@24.svg", ["pause"] = "playback/pause@24.svg", ["next"] = "playback/next@24.svg", ["previous"] = "playback/previous@24.svg",
        ["shuffle"] = "shuffle/off@24.svg", ["repeat"] = "repeat/off@24.svg", ["queue"] = "queue/icon.svg", ["search"] = "search/icon.svg",
        ["sleep"] = "sleep/icon.svg", ["playlist"] = "placeholder/lists/library.svg", ["volumeOff"] = "volume/volume0@24.svg", ["volumeUp"] = "volume/volume100@24.svg",
    };

    private static readonly Dictionary<string, Bitmap> Even = new();

    /// <summary>An icon as large as its drawing itself (nothing empty around it), so all of them come out equally big and centered.</summary>
    private static Bitmap EvenGlyph(string name, Color color)
    {
        const int big = 256;
        var key = $"{name}|{color.ToArgb()}";
        if (Even.TryGetValue(key, out var known)) return known;
        Bitmap? raw = null;
        if (OfficialFiles.TryGetValue(name, out var file) && File.Exists(Path.Combine(Official, file)))
            try
            {
                raw = Svg.SvgDocument.Open<Svg.SvgDocument>(Path.Combine(Official, file)).Draw(big, big);
                Tint(raw, color);
            }
            catch (Exception e) { Log.Write($"icon {name}: {e.Message}"); raw = null; }
        raw ??= Glyph(name, color, big);
        var box = Drawn(raw);
        var cut = box.IsEmpty ? raw : raw.Clone(box, PixelFormat.Format32bppArgb);
        if (Even.Count > 60) Even.Clear();
        return Even[key] = cut;
    }

    private static void Tint(Bitmap bmp, Color color) => Pixels(bmp, true, (px, _) => (int)((uint)px & 0xFF000000) | (color.ToArgb() & 0xFFFFFF));

    private static Rectangle Drawn(Bitmap bmp)
    {
        int left = bmp.Width, top = bmp.Height, right = -1, bottom = -1, w = bmp.Width;
        Pixels(bmp, false, (px, i) =>
        {
            if ((uint)px >> 24 > 24)
            {
                int x = i % w, y = i / w;
                left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
            return px;
        });
        return right < 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
    }

    private static void Pixels(Bitmap bmp, bool write, Func<int, int, int> change)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var px = new int[bmp.Width * bmp.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
            for (int i = 0; i < px.Length; i++) px[i] = change(px[i], i);
            if (write) System.Runtime.InteropServices.Marshal.Copy(px, 0, data.Scan0, px.Length);
        }
        finally { bmp.UnlockBits(data); }
    }

    public static string Url(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static readonly object Pen = new();

    private static Bitmap Draw(Action<Graphics> paint)
    {
        var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        lock (Pen) paint(g); // the icons kept in memory can only be drawn by one at a time
        return bmp;
    }

    // ---------- the frame ----------

    private static readonly Color Under = Color.FromArgb(0x11, 0x11, 0x15);

    /// <summary>The green frame with a soft glow behind the icon.</summary>
    private static void Frame(Graphics g, bool asleep)
    {
        using var shape = PanelArt.Rounded(new RectangleF(0, 0, 144, 144), 20);
        using (var fill = new SolidBrush(Under)) g.FillPath(fill, shape);
        using (var circle = new GraphicsPath())
        {
            circle.AddEllipse(0, 0, 144, 144);
            using var glow = new PathGradientBrush(circle) { CenterColor = Color.FromArgb(asleep ? 40 : 107, Green), SurroundColors = new[] { Color.FromArgb(0, Green) } };
            g.FillPath(glow, circle);
        }
        Rim(g, asleep);
    }

    /// <summary>Black or white, whichever reads best on a background.</summary>
    public static Color Ink(Color back) => 0.299 * back.R + 0.587 * back.G + 0.114 * back.B > 150 ? Color.FromArgb(0x11, 0x11, 0x11) : Color.White;

    /// <summary>A background in your own color. On: a ring, which shows on every color.</summary>
    private static void Plate(Graphics g, Color back, bool on)
    {
        using (var shape = PanelArt.Rounded(new RectangleF(0, 0, 144, 144), 20))
        using (var fill = new SolidBrush(back)) g.FillPath(fill, shape);
        if (!on) return;
        using var ring = PanelArt.Rounded(new RectangleF(8, 8, 128, 128), 14);
        using var pen = new Pen(Ink(back), 6);
        g.DrawPath(pen, ring);
    }

    /// <summary>A key with a picture in the chosen look: a border around it, or smaller on a background in your own color.</summary>
    public static Bitmap Dress(Func<Bitmap> paint, Color? back, bool asleep)
    {
        using var picture = paint();
        return Draw(g =>
        {
            if (back is { } color) Plate(g, color, false);
            float at = back != null ? 13 : 0, side = 144 - 2 * at;
            using (var shape = PanelArt.Rounded(new RectangleF(at, at, side, side), back != null ? 12 : 20))
            using (var brush = new TextureBrush(picture, WrapMode.TileFlipXY))
            {
                brush.TranslateTransform(at, at);
                brush.ScaleTransform(side / picture.Width, side / picture.Height);
                g.FillPath(brush, shape);
            }
            if (back == null) Rim(g, asleep);
        });
    }

    private static void Rim(Graphics g, bool asleep)
    {
        using var rim = PanelArt.Rounded(new RectangleF(2, 2, 140, 140), 18);
        using var pen = new Pen(Color.FromArgb(asleep ? 100 : 255, Green), 4);
        g.DrawPath(pen, rim);
    }

    /// <summary>One frame around several keys in a row; this draws the part on key <paramref name="key"/>.</summary>
    public static void WideFrame(Graphics g, int key, int keys, bool running, Color? back = null)
    {
        int step = BlockArt.Side + BlockArt.Gap, wide = keys * step - BlockArt.Gap;
        var state = g.Save();
        g.TranslateTransform(-key * step, 0);
        using (var shape = PanelArt.Rounded(new RectangleF(0, 0, wide, 144), 20))
        {
            using (var fill = new SolidBrush(back ?? Under)) g.FillPath(fill, shape);
            if (back != null) { g.Restore(state); return; }
            using var glow = new LinearGradientBrush(new RectangleF(-1, -1, wide + 2, 146), Color.FromArgb(running ? 115 : 45, Green), Color.FromArgb(18, Green), 35f);
            g.FillPath(glow, shape);
        }
        using (var rim = PanelArt.Rounded(new RectangleF(2, 2, wide - 4, 140), 18))
        using (var pen = new Pen(Color.FromArgb(running ? 255 : 100, Green), 4)) g.DrawPath(pen, rim);
        g.Restore(state);
    }

    private static void Centered(Graphics g, string text, float y, int size, Color color, bool bold, int room = 132)
    {
        // A longer name gets a smaller letter before it is cut off.
        using (var full = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            if (LyricsArt.Width(g, text, full) > room) size -= 5;
        using var font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        text = LyricsArt.Cut(g, text, font, room);
        g.DrawString(text, font, brush, (144 - LyricsArt.Width(g, text, font)) / 2, y, StringFormat.GenericTypographic);
    }

    /// <summary>An icon in the middle; with a text it moves up a little.</summary>
    public static Bitmap Icon(IconLook look) => IconFrame(look, null, 0, double.MaxValue, 0);

    /// <summary>
    /// The icon at a moment: <paramref name="changed"/> ms after it was <paramref name="from"/>, <paramref name="pressed"/> ms after a press.
    /// Both long ago is the key at rest.
    /// </summary>
    public static Bitmap IconFrame(IconLook look, IconLook? from, double changed, double pressed, int slide) => Draw(g =>
    {
        if (look.Back is { } plate) Plate(g, plate, look.On);
        else if (look.Framed) Frame(g, look.Asleep);
        bool label = look.Text.Length > 0;
        var middle = new PointF(72, label ? look.Framed ? 58 : 57 : 72);

        // The dip under a press: in, a little too far back out, and still.
        double t = pressed / KeyMotion.DipMs, dip = 1, seen = 1, shift = 0;
        if (t is > 0 and < 1)
        {
            dip = t < 0.35 ? Between(1, 0.84, t / 0.35) : t < 0.75 ? Between(0.84, 1.05, (t - 0.35) / 0.4) : Between(1.05, 1, (t - 0.75) / 0.25);
            seen = t < 0.35 ? Between(1, 0.7, t / 0.35) : Between(0.7, 1, Math.Min(1, (t - 0.35) / 0.4));
        }
        double s = pressed / KeyMotion.SlideMs;
        if (slide != 0 && s is > 0 and < 1)
        {
            shift = slide * (s < 0.45 ? Between(0, 24, s / 0.45) : Between(-24, 0, (s - 0.45) / 0.55));
            seen *= s < 0.45 ? 1 - s / 0.45 : (s - 0.45) / 0.55;
        }

        double m = from == null ? 1 : changed / KeyMotion.MorphMs;
        bool other = from != null && from.Glyph != look.Glyph;
        // Same icon, other state (shuffle on): it swells for a moment.
        if (from != null && !other && m < 1) dip *= 1 + 0.12 * Math.Sin(Math.PI * m);
        if (other && m < 0.55) Shape(g, from!, middle, dip * Between(1, 0.45, m / 0.55), seen * (1 - m / 0.55), shift);
        Shape(g, look, middle, dip * (other && m < 1 ? Between(0.45, 1, Back(m)) : 1), seen * (other ? Math.Min(1, m / 0.55) : 1), shift);

        double dot = look.Dot ? from is { Dot: false } ? Back(m) : 1 : from is { Dot: true } ? 1 - Math.Min(1, m * 2) : 0;
        if (dot > 0)
        {
            using var green = new SolidBrush(look.Back is { } b ? Ink(b) : Green);
            float r = 4.8f * (float)dot;
            g.FillEllipse(green, 72 - r, 119 - r, 2 * r, 2 * r);
        }
        if (label) Centered(g, look.Text, 104, 23, look.TextColor ?? Color.White, true);
    });

    private static double Between(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0, 1);

    /// <summary>From 0 to 1, a little past it, and back.</summary>
    private static double Back(double t)
    {
        t = Math.Clamp(t, 0, 1) - 1;
        return 1 + 2.7 * t * t * t + 1.7 * t * t;
    }

    private static void Shape(Graphics g, IconLook look, PointF middle, double zoom, double seen, double shift)
    {
        if (seen <= 0) return;
        bool label = look.Text.Length > 0;
        float size, w, h;
        Bitmap icon;
        if (look.Framed)
        {
            icon = EvenGlyph(look.Glyph, look.Color);
            size = (label ? 50 : look.Glyph is "play" or "pause" ? 60 : 56) * (float)zoom;
            float most = Math.Max(icon.Width, icon.Height);
            (w, h) = (size * icon.Width / most, size * icon.Height / most);
        }
        else
        {
            icon = Glyph(look.Glyph, look.Color, label ? 148 : 176);
            w = h = size = (label ? 74 : 88) * (float)zoom;
            if (zoom == 1 && seen == 1 && shift == 0)
            {
                // At rest exactly as it always was.
                using (icon) g.DrawImage(icon, (144 - (int)size) / 2, label ? 20 : 28, (int)size, (int)size);
                return;
            }
        }
        using var fade = new ImageAttributes();
        fade.SetWrapMode(WrapMode.TileFlipXY);
        fade.SetColorMatrix(new ColorMatrix { Matrix33 = (float)(Math.Clamp(seen, 0, 1) * (look.Asleep ? 0.5 : 1)) });
        // A triangle looks centered a little to the right of its middle.
        float x = middle.X + (float)shift - w / 2 + (look.Framed && look.Glyph == "play" ? 3 : 0), y = middle.Y - h / 2;
        g.DrawImage(icon, new[] { new PointF(x, y), new PointF(x + w, y), new PointF(x, y + h) }, new RectangleF(0, 0, icon.Width, icon.Height), GraphicsUnit.Pixel, fade);
        if (look.One)
        {
            // Repeat this one song: a 1 on the upper edge.
            float r = size * 0.23f, cx = middle.X + (float)shift, cy = y + h * 0.12f;
            using var hole = new SolidBrush(Color.FromArgb((int)(255 * Math.Clamp(seen, 0, 1)), look.Back ?? Color.FromArgb(0x12, 0x20, 0x18)));
            using var one = new SolidBrush(Color.FromArgb((int)(255 * Math.Clamp(seen, 0, 1)), look.Color));
            g.FillEllipse(hole, cx - r, cy - r, 2 * r, 2 * r);
            using var font = new Font("Segoe UI", r * 1.75f, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString("1", font, one, cx - LyricsArt.Width(g, "1", font) / 2, cy - r * 1.2f, StringFormat.GenericTypographic);
        }
        if (!look.Framed) icon.Dispose();
    }

    /// <summary>One picture over the other, <paramref name="part"/> 0-1.</summary>
    public static Bitmap Fade(Func<Bitmap> from, Func<Bitmap> to, double part)
    {
        var bmp = from();
        using var over = to();
        using var g = Graphics.FromImage(bmp);
        using var fade = new ImageAttributes();
        fade.SetColorMatrix(new ColorMatrix { Matrix33 = (float)Math.Clamp(part, 0, 1) });
        g.DrawImage(over, new Rectangle(0, 0, 144, 144), 0, 0, 144, 144, GraphicsUnit.Pixel, fade);
        return bmp;
    }

    /// <summary>A cover that fills the key, the name centered below on a dark fade, with or without the green rim.</summary>
    public static Bitmap Sleeve(string? cover, string glyph, string title, string sub, bool rim, bool asleep) => Draw(g =>
    {
        using (var shape = PanelArt.Rounded(new RectangleF(0, 0, 144, 144), 20))
        {
            using (var fill = new SolidBrush(Under)) g.FillPath(fill, shape);
            if (cover != null && Load(cover) is { } picture)
                using (picture)
                using (var brush = new TextureBrush(picture, WrapMode.TileFlipXY))
                {
                    brush.ScaleTransform(144f / picture.Width, 144f / picture.Height);
                    g.FillPath(brush, shape);
                }
            else
            {
                var icon = EvenGlyph(glyph, Dim);
                float most = Math.Max(icon.Width, icon.Height), w = 56 * icon.Width / most, h = 56 * icon.Height / most;
                g.DrawImage(icon, 72 - w / 2, (title.Length > 0 ? 58 : 72) - h / 2, w, h);
            }
            if (title.Length > 0)
            {
                int top = sub.Length > 0 ? 58 : 72;
                using var shade = new LinearGradientBrush(new Rectangle(0, top - 1, 144, 146 - top), Color.Transparent, Color.Black, 90f)
                {
                    InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { Color.FromArgb(0, 0, 0, 0), Color.FromArgb(185, 0, 0, 0), Color.FromArgb(225, 0, 0, 0) },
                        Positions = new[] { 0f, 0.5f, 1f },
                    },
                };
                g.SetClip(new Rectangle(0, top, 144, 144 - top));
                g.FillPath(shade, shape);
                g.ResetClip();
            }
        }
        if (rim) Rim(g, asleep);
        if (title.Length == 0) return;
        Centered(g, title, sub.Length > 0 ? 88 : 108, 21, Color.White, true, 124);
        if (sub.Length > 0) Centered(g, sub, 113, 16, Color.FromArgb(0xC4, 0xC6, 0xCA), false, 120);
    });

    /// <summary>A cover across the key with a title, a grey line, a timeline (0-1) and a small icon in the corner.</summary>
    public static Bitmap Cover(string? cover, string glyph, string title, string sub, double? progress = null,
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
