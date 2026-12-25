using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace VpnControl;

internal enum Look { Off, Busy, On, Error }

/// <summary>The key and the dial: the country's flag, bright while Chrome goes through it.</summary>
internal static class Art
{
    private static readonly Color Green = Color.FromArgb(47, 194, 122), Orange = Color.FromArgb(255, 160, 50), Red = Color.FromArgb(255, 92, 92), Grey = Color.FromArgb(119, 119, 119);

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

    /// <summary>The chosen country with its state, and below it your list from left to right, with a frame that walks along it.</summary>
    public static string Dial(IReadOnlyList<Country> list, int index, ref int first, Look look, string status)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb); // twice the size: sharp on the screen
        using (var g = Canvas(b))
        {
            g.Clear(Color.Black);
            var c = list[index];
            Flag(g, c.Code, new RectangleF(24, 24, 108, 72), 10, look == Look.Off ? .5f : 1f);
            Text(g, c.Name, new RectangleF(150, 20, 232, 42), 32, Color.White, StringAlignment.Near);
            using (var dot = new SolidBrush(Of(look))) g.FillEllipse(dot, 152, 73, 16, 16);
            Text(g, status, new RectangleF(178, 62, 206, 38), 28, Color.FromArgb(190, 190, 190), StringAlignment.Near);
            // All of them in one row, smaller when there are many. Only a list of more than 12 moves, and only at its ends.
            int shown = Math.Min(list.Count, 12);
            first = Math.Clamp(Math.Clamp(first, index - shown + 1, index), 0, list.Count - shown);
            float step = Math.Min(54, 372f / shown), width = step - 8, height = Math.Max(width * .68f, 20);
            for (int i = 0; i < shown; i++)
            {
                bool here = first + i == index;
                var r = new RectangleF(18 + i * step, 152 - height / 2, width, height);
                Flag(g, list[first + i].Code, r, Math.Min(5, width / 7), here ? 1f : .45f);
                if (here) using (var ring = Rounded(new RectangleF(r.X - 4, r.Y - 4, r.Width + 8, r.Height + 8), 8)) using (var pen = new Pen(Color.White, 3)) g.DrawPath(pen, ring);
            }
            if (first > 0) g.FillPolygon(Brushes.White, new[] { new PointF(2, 152), new PointF(9, 145), new PointF(9, 159) });
            if (first + shown < list.Count) g.FillPolygon(Brushes.White, new[] { new PointF(398, 152), new PointF(391, 145), new PointF(391, 159) });
        }
        return Url(b);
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
        Save("category", 28, (g, s) => Shield(g, s, Color.White));
        Save("plugin", 256, (g, s) =>
        {
            using var tile = Rounded(new RectangleF(0, 0, s, s), s * .2f);
            using var fill = new LinearGradientBrush(new PointF(0, -1), new PointF(0, s), Color.FromArgb(30, 96, 70), Color.FromArgb(16, 16, 20));
            g.FillPath(fill, tile);
            g.TranslateTransform(s * .16f, s * .16f);
            Shield(g, s * .68f, Color.White);
        });
        Save("key", 72, (g, s) => { g.Clear(Color.Black); g.TranslateTransform(s * .2f, s * .2f); Shield(g, s * .6f, Grey); });
    }
}
