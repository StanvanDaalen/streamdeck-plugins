using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using GameVolume;

namespace VpnControl;

internal enum Look { Off, Busy, On, Error }

/// <summary>The key and the dial: the country's flag, bright while Chrome goes through it.</summary>
internal static class Art
{
    private static readonly Color Green = Color.FromArgb(47, 194, 122), Orange = Color.FromArgb(255, 160, 50), Red = Color.FromArgb(255, 92, 92), Grey = Color.FromArgb(119, 119, 119);

    private static readonly Color Dark = Color.FromArgb(0x10, 0x10, 0x10); // as the Picture style of the other dials

    /// <summary>The color of the ring: white while the VPN is off.</summary>
    public static string Ring(Look look) => look == Look.Off ? "#FFFFFF" : ColorTranslator.ToHtml(Of(look));

    private static Color Of(Look look) => look switch { Look.On => Green, Look.Busy => Orange, Look.Error => Red, _ => Grey };

    private static Graphics Canvas(Bitmap b)
    {
        var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    private static string Url(Bitmap b)
    {
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// <param name="text">Below the flag: the country, or what went wrong.</param>
    public static string Key(Country c, Look look, string text)
    {
        using var b = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using (var g = Canvas(b))
        {
            g.Clear(Color.Black);
            Flag(g, c.Code, new RectangleF(20, text.Length > 0 ? 18 : 37, 104, 70), 10, look is Look.On ? 1f : .38f);
            if (look != Look.Off) using (var ring = Rounded(new RectangleF(3, 3, 138, 138), 18)) using (var pen = new Pen(Of(look), 5)) g.DrawPath(pen, ring);
            if (text.Length > 0) Text(g, text, new RectangleF(10, 97, 124, 30), 22, look == Look.Off ? Color.FromArgb(150, 150, 150) : Color.White, StringAlignment.Center);
        }
        return Url(b);
    }

    /// <summary>
    /// The picture of the dial, in the two styles the other dials have. Picture: the flag large at the right, fading into the
    /// dark behind the name. Player: the flag, in its own shape, where the cover is, with a small mark for the state. At the bottom your list from
    /// left to right with a frame that walks along it. The text and the ring are in the layout.
    /// </summary>
    /// <param name="onCode">The country Chrome goes through now: underlined in the row, also while you turn on.</param>
    /// <param name="name">The country, large and over two lines when it is long; empty when the layout shows it with a message below.</param>
    /// <param name="panel">Inside the panel of the touch strip background, which stays visible around it.</param>
    public static string Dial(IReadOnlyList<Country> list, int index, ref int first, Look look, string? onCode, bool picture, bool panel, string name)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb); // twice the size: sharp on the screen
        using (var g = Canvas(b))
        {
            g.Clear(picture ? Dark : panel ? Color.Transparent : Color.Black);
            if (picture)
            {
                Fill(g, list[index].Code, new RectangleF(172, 0, 228, 152), look == Look.Off ? .4f : .9f);
                using (var side = new LinearGradientBrush(new RectangleF(170, 0, 200, 200), Dark, Color.FromArgb(0, Dark), 0f)) g.FillRectangle(side, 171, 0, 198, 200);
                using (var bottom = new LinearGradientBrush(new RectangleF(0, 40, 400, 82), Color.FromArgb(0, Dark), Dark, 90f)) g.FillRectangle(bottom, 0, 41, 400, 80);
                using (var below = new SolidBrush(Dark)) g.FillRectangle(below, 0, 121, 400, 79);
            }
            else
            {
                Flag(g, list[index].Code, new RectangleF(24, 26, 120, 80), 8, look == Look.Off ? .5f : 1f);
                if (look != Look.Off) Badge(g, new PointF(136, 98), look);
            }
            if (name.Length > 0) Name(g, name, picture ? new RectangleF(24, 24, 230, 84) : new RectangleF(162, 24, 212, 84));
            // All of them in one row over the full width, smaller when there are many. Only a list of more than 12 moves, and only at its ends.
            int shown = Math.Min(list.Count, 12);
            first = Math.Clamp(Math.Clamp(first, index - shown + 1, index), 0, list.Count - shown);
            const float left = 24, right = 376, middle = 146;
            float gap = shown > 8 ? 7 : 12, width = Math.Min(64, (right - left + gap) / shown - gap), height = Math.Max(width * .67f, 24);
            if (shown > 3) gap = (right - left - shown * width) / (shown - 1); // over the full width
            for (int i = 0; i < shown; i++)
            {
                var code = list[first + i].Code;
                bool here = first + i == index;
                var r = new RectangleF(left + i * (width + gap), middle - height / 2, width, height);
                Flag(g, code, r, Math.Min(6, width / 6), here || code == onCode ? 1f : .45f);
                if (here) using (var ring = Rounded(new RectangleF(r.X - 4, r.Y - 4, r.Width + 8, r.Height + 8), 8)) using (var pen = new Pen(Color.White, 3)) g.DrawPath(pen, ring);
                if (code == onCode) using (var line = Rounded(new RectangleF(r.X, r.Bottom + 7, r.Width, 4), 1.9f)) using (var fill = new SolidBrush(Green)) g.FillPath(fill, line);
            }
            if (first > 0) g.FillPolygon(Brushes.White, new[] { new PointF(14, middle), new PointF(19, middle - 5), new PointF(19, middle + 5) });
            if (first + shown < list.Count) g.FillPolygon(Brushes.White, new[] { new PointF(386, middle), new PointF(381, middle - 5), new PointF(381, middle + 5) });
        }
        var url = Url(b);
        return panel && picture ? PanelArt.Cut(url, new Rectangle(0, 0, 200, 100), "") ?? url : url;
    }

    /// <summary>The name as large as fits, on one line or two, in the middle of its height.</summary>
    private static void Name(Graphics g, string name, RectangleF r)
    {
        using var f = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord };
        for (float s = 44; ; s--)
        {
            using var font = new Font("Segoe UI Semibold", s, GraphicsUnit.Pixel);
            // No word cut in two; two lines only when one would be small.
            bool words = name.Split(' ').All(w => g.MeasureString(w, font, 2000, f).Width <= r.Width);
            var size = g.MeasureString(name, font, new SizeF(r.Width, 1000), f);
            bool one = g.MeasureString(name, font, 2000, f).Width <= r.Width;
            if (s > 24 && !(words && size.Height <= r.Height && (one || s <= 36))) continue;
            g.DrawString(name, font, Brushes.White, r, f);
            return;
        }
    }

    /// <summary>The round mark on the corner of the picture, as on the Spotify dial: a check, three dots or an exclamation mark.</summary>
    private static void Badge(Graphics g, PointF at, Look look)
    {
        g.FillEllipse(Brushes.Black, at.X - 18, at.Y - 18, 36, 36);
        using (var fill = new SolidBrush(Of(look))) g.FillEllipse(fill, at.X - 14, at.Y - 14, 28, 28);
        using var pen = new Pen(Color.Black, 3.4f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (look == Look.On) g.DrawLines(pen, new[] { new PointF(at.X - 6.5f, at.Y + .5f), new PointF(at.X - 2, at.Y + 5), new PointF(at.X + 7, at.Y - 4.5f) });
        else if (look == Look.Error)
        {
            g.DrawLine(pen, at.X, at.Y - 7, at.X, at.Y + 1);
            g.FillEllipse(Brushes.Black, at.X - 2.2f, at.Y + 4.5f, 4.4f, 4.4f);
        }
        else foreach (int x in new[] { -7, 0, 7 }) g.FillEllipse(Brushes.Black, at.X + x - 2.2f, at.Y - 2.2f, 4.4f, 4.4f);
    }

    private static void Flag(Graphics g, string code, RectangleF r, float radius, float opacity)
    {
        using var shape = Rounded(r, radius);
        if (Nord.Flag(code) is not { } flag)
        {
            using var back = new SolidBrush(Color.FromArgb(50, 50, 50));
            g.FillPath(back, shape);
            Text(g, code, r, r.Height * .5f, Color.FromArgb(200, 200, 200), StringAlignment.Center);
            return;
        }
        // Loaded once and shared, so one at a time.
        lock (flag)
        {
            float scale = Math.Max(r.Width / flag.Width, r.Height / flag.Height), w = r.Width / scale, h = r.Height / scale;
            using var brush = new TextureBrush(flag, new RectangleF((flag.Width - w) / 2, (flag.Height - h) / 2, w, h), Faded(opacity)) { WrapMode = WrapMode.TileFlipXY };
            brush.TranslateTransform(r.X, r.Y);
            brush.ScaleTransform(scale, scale);
            g.FillPath(brush, shape);
        }
        // A thin edge: the black of Germany or Belgium would vanish on the black screen.
        using var edge = new Pen(Color.FromArgb(70, 255, 255, 255), Math.Max(1.5f, r.Height / 40));
        g.DrawPath(edge, shape);
    }

    /// <summary>The flag over the whole box, without an edge.</summary>
    /// <summary>For the list in Chrome's menu.</summary>
    public static string SmallFlag(string code)
    {
        using var b = new Bitmap(60, 40);
        using (var g = Canvas(b)) Fill(g, code, new RectangleF(0, 0, 60, 40), 1);
        return Url(b);
    }

    private static void Fill(Graphics g, string code, RectangleF r, float opacity)
    {
        if (Nord.Flag(code) is not { } flag) return;
        lock (flag)
        {
            float scale = Math.Max(r.Width / flag.Width, r.Height / flag.Height), w = r.Width / scale, h = r.Height / scale;
            g.DrawImage(flag, Rectangle.Round(r), (flag.Width - w) / 2, (flag.Height - h) / 2, w, h, GraphicsUnit.Pixel, Faded(opacity));
        }
    }

    private static ImageAttributes Faded(float opacity)
    {
        var a = new ImageAttributes();
        a.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
        return a;
    }

    private static void Text(Graphics g, string text, RectangleF r, float size, Color color, StringAlignment align)
    {
        using var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = align, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        using var brush = new SolidBrush(color);
        for (float s = size; ; s--)
        {
            using var font = new Font("Segoe UI Semibold", s, GraphicsUnit.Pixel);
            if (s > size * .7f && g.MeasureString(text, font, 2000, f).Width > r.Width) continue;
            g.DrawString(text, font, brush, r, f);
            return;
        }
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---------- icons in the Stream Deck app ----------

    /// <summary>A shield with a check mark, in a 20x20 box.</summary>
    private static void Shield(Graphics g, float s, Color c)
    {
        float u = s / 20f;
        using var pen = new Pen(c, 1.7f * u) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var p = new GraphicsPath();
        p.AddLine(10 * u, 2 * u, 16.5f * u, 4.5f * u);
        p.AddBezier(16.5f * u, 4.5f * u, 17 * u, 11 * u, 15 * u, 15.5f * u, 10 * u, 18 * u);
        p.AddBezier(10 * u, 18 * u, 5 * u, 15.5f * u, 3 * u, 11 * u, 3.5f * u, 4.5f * u);
        p.CloseFigure();
        g.DrawPath(pen, p);
        g.DrawLines(pen, new[] { new PointF(7 * u, 10 * u), new PointF(9.2f * u, 12.2f * u), new PointF(13.2f * u, 7.8f * u) });
    }

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, int size, Action<Graphics, int> draw)
        {
            foreach (int k in new[] { 1, 2 })
            {
                using var b = new Bitmap(size * k, size * k, PixelFormat.Format32bppArgb);
                using (var g = Canvas(b)) draw(g, size * k);
                b.Save(Path.Combine(dir, name + (k == 2 ? "@2x" : "") + ".png"), ImageFormat.Png);
            }
        }
        Save("action", 20, (g, s) => Shield(g, s, Color.White));
        // The plugin and category logos are drawn files in the repo (docs/icons), not made here.
        Save("key", 72, (g, s) => { g.Clear(Color.Black); g.TranslateTransform(s * .2f, s * .2f); Shield(g, s * .6f, Grey); });
    }
}
