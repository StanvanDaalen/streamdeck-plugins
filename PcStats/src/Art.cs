using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace PcStats;

/// <summary>A stat as it is drawn: its value, color and last minute.</summary>
internal sealed record Shown(Stat Stat, string Value, string Unit, Color Color, double[] History, double Part, bool Hot);

internal static class Art
{
    private static readonly Color Ink = Color.White, Dim = Color.FromArgb(150, 154, 164), Back = Color.FromArgb(16, 16, 20);

    public static string Url(Bitmap b)
    {
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static Graphics Open(Bitmap b)
    {
        var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    // ---------- the key ----------

    private const int K = 144;

    public static string Key(string style, IReadOnlyList<Shown> stats, List<(string Left, string Right)>? details)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        var s = stats[0];
        Tile(g, s.Color, s.Hot);
        if (details != null) Details(g, s, details, new RectangleF(12, 10, K - 24, K - 20), 21, 20);
        else if (style == "list") List(g, stats);
        else if (style == "gauge") Gauge(g, s);
        else
        {
            Graph(g, s, new RectangleF(4, 82, K - 8, 56), true);
            Text(g, s.Stat.Short, new RectangleF(12, 12, K - 24, 24), Dim, 20, StringAlignment.Center);
            Number(g, s, new RectangleF(8, 32, K - 16, 54), 56);
        }
        return Url(b);
    }

    /// <summary>The house key style: dark with a soft glow and a border in the stat's color.</summary>
    private static void Tile(Graphics g, Color c, bool hot)
    {
        using var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20);
        g.SetClip(tile);
        g.Clear(Back);
        using (var wash = new LinearGradientBrush(new PointF(0, -1), new PointF(0, K), Color.FromArgb(hot ? 120 : 46, c), Color.FromArgb(hot ? 40 : 0, c))) g.FillRectangle(wash, 0, 0, K, K);
        g.ResetClip();
        using var path = PanelArt.Rounded(new RectangleF(2, 2, K - 4, K - 4), 18);
        using var pen = new Pen(c, 4);
        g.DrawPath(pen, path);
    }

    private static void List(Graphics g, IReadOnlyList<Shown> stats)
    {
        int n = Math.Min(4, stats.Count);
        float h = (K - 24f) / n, size = n >= 4 ? 21 : n == 3 ? 25 : 30;
        for (int i = 0; i < n; i++)
        {
            var s = stats[i];
            float y = 12 + i * h;
            Text(g, s.Stat.Short, new RectangleF(13, y, 60, h - 6), Dim, size * .78f, StringAlignment.Near);
            Text(g, s.Value + s.Unit, new RectangleF(50, y, K - 63, h - 6), s.Hot ? s.Color : Ink, size, StringAlignment.Far);
            Bar(g, new RectangleF(13, y + h - 6, K - 26, 4), s);
        }
    }

    private static void Gauge(Graphics g, Shown s)
    {
        var r = new RectangleF(24, 20, 96, 96);
        using (var track = new Pen(Color.FromArgb(52, 54, 62), 11) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(track, r, 135, 270);
        if (s.Part > 0)
            using (var fill = new Pen(s.Color, 11) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(fill, r, 135, (float)Math.Max(1, 270 * s.Part));
        Number(g, s, new RectangleF(32, 42, 80, 50), 36, .5f);
        Text(g, s.Stat.Short, new RectangleF(20, 102, K - 40, 26), Dim, 19, StringAlignment.Center);
    }

    // ---------- the dial: 200 x 100, drawn at twice that size ----------

    public static string Dial(string style, IReadOnlyList<Shown> stats, Shown s, bool panel, int index, int count, List<(string Left, string Right)>? details)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        if (!panel) g.Clear(Color.Black);
        g.ScaleTransform(2, 2);
        if (details != null) Details(g, s, details, new RectangleF(14, 10, 172, 80), 14, 14);
        else if (style == "overview")
        {
            // Up to four small gauges beside each other.
            int n = Math.Min(4, stats.Count);
            float w = 180f / n;
            for (int i = 0; i < n; i++)
            {
                var x = stats[i];
                float cx = 10 + w * (i + .5f), d = Math.Min(w - 7, 56);
                var r = new RectangleF(cx - d / 2, 15, d, d);
                using (var track = new Pen(Color.FromArgb(60, 62, 70), 4) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(track, r, 135, 270);
                if (x.Part > 0) using (var fill = new Pen(x.Color, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(fill, r, 135, (float)Math.Max(1, 270 * x.Part));
                Number(g, x.Unit is "°" or "%" ? x : x with { Unit = "" }, new RectangleF(cx - d / 2 + 2, 15, d - 4, d), 12.5f, .6f);
                Text(g, x.Stat.Short, new RectangleF(cx - w / 2, 70, w, 16), Dim, 11, StringAlignment.Center);
            }
        }
        else
        {
            Graph(g, s, new RectangleF(12, 58, 176, 24), false);
            Text(g, s.Stat.Name, new RectangleF(12, 9, 176, 17), Dim, 13, StringAlignment.Center);
            Number(g, s, new RectangleF(12, 24, 176, 34), 31);
            if (count > 1)
                for (int i = 0; i < count; i++)
                    using (var dot = new SolidBrush(i == index ? Ink : Color.FromArgb(90, 94, 104))) g.FillEllipse(dot, 100 - count * 3.5f + 1.5f + i * 7, 86, 4, 4);
        }
        return Url(b);
    }

    // ---------- parts ----------

    private static void Graph(Graphics g, Shown s, RectangleF r, bool key)
    {
        var state = g.Save();
        if (key) { using var clip = PanelArt.Rounded(new RectangleF(4, 4, K - 8, K - 8), 16); g.SetClip(clip); }
        if (s.History.Length > 1)
        {
            double max = s.Stat.Top(s.History);
            float step = r.Width / (History.Seconds - 1), x0 = r.Right - step * (s.History.Length - 1);
            var line = s.History.Select((v, i) => new PointF(x0 + i * step, r.Bottom - 2 - (float)Math.Clamp(v / max, 0, 1) * (r.Height - 4))).ToArray();
            using (var area = new GraphicsPath())
            {
                area.AddLines(line);
                area.AddLine(line[^1], new PointF(r.Right, r.Bottom));
                area.AddLine(new PointF(r.Right, r.Bottom), new PointF(x0, r.Bottom));
                using var fill = new LinearGradientBrush(new PointF(0, r.Top - 1), new PointF(0, r.Bottom + 1), Color.FromArgb(120, s.Color), Color.FromArgb(20, s.Color));
                g.FillPath(fill, area);
            }
            using var pen = new Pen(s.Color, key ? 3 : 1.8f) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, line);
        }
        else using (var pen = new Pen(Color.FromArgb(60, 62, 70), 2)) g.DrawLine(pen, r.Left, r.Bottom - 2, r.Right, r.Bottom - 2);
        g.Restore(state);
    }

    private static void Bar(Graphics g, RectangleF r, Shown s)
    {
        using (var track = new SolidBrush(Color.FromArgb(52, 54, 62))) using (var p = PanelArt.Rounded(r, r.Height / 2)) g.FillPath(track, p);
        if (s.Part <= 0) return;
        using var fill = new SolidBrush(s.Color);
        using var f = PanelArt.Rounded(r with { Width = Math.Max(r.Height, r.Width * (float)s.Part) }, r.Height / 2);
        g.FillPath(fill, f);
    }

    private static void Details(Graphics g, Shown s, List<(string Left, string Right)> rows, RectangleF r, float size, float title)
    {
        Text(g, s.Stat.Name, new RectangleF(r.X, r.Y, r.Width, title * 1.3f), s.Color, title * .85f, StringAlignment.Near);
        float top = r.Y + title * 1.4f, h = Math.Min((r.Bottom - top) / Math.Max(1, rows.Count), size * 1.7f);
        for (int i = 0; i < rows.Count; i++)
        {
            float w = Width(g, rows[i].Right, size) + size * .3f;
            Text(g, rows[i].Right, new RectangleF(r.X, top + i * h, r.Width, h), Ink, size, StringAlignment.Far);
            Text(g, rows[i].Left, new RectangleF(r.X, top + i * h, r.Width - w, h), Dim, size * .88f, StringAlignment.Near, size * .66f);
        }
    }

    /// <summary>The digits in the middle of the box, always in the same size; the unit hangs beside them and never moves them.</summary>
    private static void Number(Graphics g, Shown s, RectangleF r, float size, float unitSize = .42f)
    {
        string unitText = s.Unit.Length > 0 ? s.Unit : "";
        float small = s.Stat.Temp ? 1 : unitSize, gap = s.Stat.Temp ? 0 : .05f;
        while (size > 9 && Width(g, s.Stat.Widest, size) / 2 + gap * size + Width(g, unitText, size * small) > r.Width / 2) size -= .5f;
        float w = Width(g, s.Value, size), x = r.X + (r.Width - w) / 2;
        var c = s.Stat.Temp || s.Hot ? s.Color : Ink;
        using var f = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip };
        using var big = Face(size);
        using var unit = Face(size * small);
        using var brush = new SolidBrush(c);
        using var soft = new SolidBrush(s.Stat.Temp ? c : Dim);
        float y = r.Y + (r.Height - big.GetHeight(g)) / 2, baseline = big.Size * .235f;
        g.DrawString(s.Value, big, brush, x, y, f);
        g.DrawString(unitText, unit, soft, x + w + gap * size, y + (big.GetHeight(g) - unit.GetHeight(g)) - (s.Stat.Temp ? 0 : baseline * (1 - small)), f);
    }

    private static Font Face(float size) => new("Segoe UI Semibold", size, GraphicsUnit.Pixel);

    private static float Width(Graphics g, string t, float size)
    {
        if (t.Length == 0) return 0;
        using var f = Face(size);
        return g.MeasureString(t, f, 10000, StringFormat.GenericTypographic).Width;
    }

    private static void Text(Graphics g, string t, RectangleF r, Color c, float size, StringAlignment align, float min = 9)
    {
        while (size > min && Width(g, t, size) > r.Width) size -= .5f;
        using var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = align, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        using var font = Face(size);
        using var brush = new SolidBrush(c);
        g.DrawString(t, font, brush, r, f);
    }

    // ---------- icons in the Stream Deck app ----------

    /// <summary>A gauge with a needle, in a 20x20 box.</summary>
    private static void Logo(Graphics g, float s, Color c)
    {
        float u = s / 20;
        using var pen = new Pen(c, 2 * u) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, 2.5f * u, 3.5f * u, 15 * u, 15 * u, 145, 250);
        g.DrawLine(pen, 10 * u, 11.5f * u, 13.4f * u, 7.4f * u);
        using var b = new SolidBrush(c);
        g.FillEllipse(b, 8.3f * u, 9.8f * u, 3.4f * u, 3.4f * u);
    }

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, int size, Action<Graphics, int> draw)
        {
            foreach (int k in new[] { 1, 2 })
            {
                using var b = new Bitmap(size * k, size * k, PixelFormat.Format32bppArgb);
                using (var g = Open(b)) draw(g, size * k);
                b.Save(Path.Combine(dir, name + (k == 2 ? "@2x" : "") + ".png"), ImageFormat.Png);
            }
        }
        Save("action", 20, (g, s) => Logo(g, s, Color.White));
        Save("category", 28, (g, s) => Logo(g, s, Color.White));
        Save("plugin", 256, (g, s) =>
        {
            using var tile = PanelArt.Rounded(new RectangleF(0, 0, s, s), s * .2f);
            using var fill = new LinearGradientBrush(new PointF(0, -1), new PointF(0, s), Color.FromArgb(28, 92, 56), Back);
            g.FillPath(fill, tile);
            g.TranslateTransform(s * .16f, s * .15f);
            Logo(g, s * .68f, Color.White);
        });
        Save("key", 72, (g, s) => { g.ScaleTransform(s / 144f, s / 144f); Tile(g, ColorTranslator.FromHtml("#43C463"), false); g.TranslateTransform(29, 28); Logo(g, 86, Color.White); });
    }
}
