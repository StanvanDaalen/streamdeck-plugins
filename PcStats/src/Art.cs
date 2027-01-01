using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace PcStats;

/// <summary>A stat as it is drawn: its value, color and last minute.</summary>
internal sealed record Shown(Stat Stat, string Value, string Unit, Color Color, double[] History, double Part, bool Hot, bool Warm = false);

/// <summary>How a key looks. The same names as in the other plugins: "border" (dark with a border), "icon" (no tile, no border) or "color" (a background of your own).</summary>
/// <param name="Parts">"both", "number" or "graph": for the styles that have a number and a graph.</param>
internal sealed record Look(string Style = "border", string Color = "#24548f", string Parts = "both")
{
    /// <summary>From a key's settings. What is not there or makes no sense is as it was before there were looks.</summary>
    public static Look Of(System.Text.Json.Nodes.JsonObject s)
    {
        string Text(string key) => s[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
        var color = Text("color");
        return new(Text("look") is "icon" or "color" ? Text("look") : "border",
            color.Length == 7 && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit) ? color : new Look().Color,
            Text("parts") is "number" or "graph" ? Text("parts") : "both");
    }
}

internal static class Art
{
    private static readonly Color Back = Color.FromArgb(16, 16, 20), TooHot = Color.FromArgb(214, 40, 40);

    // On a background of your own, everything takes one color that reads well on it. Set per key by Dress; drawing is never at the same time.
    private static readonly Color White = Color.White, Gray = Color.FromArgb(150, 154, 164), Rail = Color.FromArgb(52, 54, 62);
    private static Color Ink = White, Dim = Gray, Track = Rail;
    private static bool _own;

    /// <summary>The stat in the colors of the look.</summary>
    private static Shown Dress(Shown s, Look look, bool list)
    {
        (Ink, Dim, Track, _own) = (White, look.Style == "border" ? Block.Soft(s.Color) : Gray, Rail, look.Style == "color");
        if (!_own) return s;
        var c = s.Hot && !list ? TooHot : ColorTranslator.FromHtml(look.Color);
        Ink = .299 * c.R + .587 * c.G + .114 * c.B > 150 ? Color.FromArgb(17, 17, 17) : White;
        (Dim, Track) = (Color.FromArgb(200, Ink), Color.FromArgb(70, Ink));
        return s with { Color = Ink };
    }

    private static void Undress() => (Ink, Dim, Track, _own) = (White, Gray, Rail, false);

    /// <summary>A background of your own. Too hot: red with a ring, whatever its color was. Warm: an orange dot.</summary>
    private static void OwnTile(Graphics g, Shown s, Look look, int width, bool list)
    {
        bool hot = s.Hot && !list;
        using (var back = new SolidBrush(hot ? TooHot : ColorTranslator.FromHtml(look.Color))) using (var tile = PanelArt.Rounded(new RectangleF(0, 0, width, K), 20)) g.FillPath(back, tile);
        if (hot) using (var pen = new Pen(Ink, 5)) using (var ring = PanelArt.Rounded(new RectangleF(5, 5, width - 10, K - 10), 16)) g.DrawPath(pen, ring);
        if (!s.Warm || list) return;
        using var dot = new SolidBrush(Color.FromArgb(255, 159, 46));
        using var edge = new Pen(Ink, 2.5f);
        g.FillEllipse(dot, 14, 14, 15, 15);
        g.DrawEllipse(edge, 14, 14, 15, 15);
    }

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

    public static string Key(string style, IReadOnlyList<Shown> stats, List<(string Left, string Right)>? details, Look? look = null)
    {
        look ??= new();
        bool list = style == "list" && details == null;
        stats = stats.Select(x => Dress(x, look, list)).ToList();
        Dress(stats[0], look, list); // the first one says which background it is on
        try { return KeyArt(style, stats, details, look, list); }
        finally { Undress(); }
    }

    private static string KeyArt(string style, IReadOnlyList<Shown> stats, List<(string Left, string Right)>? details, Look look, bool list)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        var s = stats[0];
        if (_own) OwnTile(g, s, look, K, list);
        if (style == "small" && details == null) { Small(g, s, look); return Url(b); }
        if (look.Style == "border") Tile(g, s.Color, s.Hot);
        if (details != null) Details(g, s, details, new RectangleF(12, 10, K - 24, K - 20), 21, 20);
        else if (style == "list") List(g, stats);
        else if (style == "gauge") Gauge(g, s);
        else if (look.Parts == "number") JustNumber(g, s);
        else if (look.Parts == "graph") Graph(g, s, new RectangleF(4, 14, K - 8, 124), true);
        else
        {
            Graph(g, s, new RectangleF(4, 82, K - 8, 56), true);
            Text(g, s.Stat.Short, new RectangleF(12, 12, K - 24, 24), Dim, 20, StringAlignment.Center);
            Number(g, s, new RectangleF(8, 32, K - 16, 54), 56, brief: style == "alone"); // half of a wide key without the other half
        }
        return Url(b);
    }

    /// <summary>The house key style: dark with a soft glow and a border in the stat's color.</summary>
    private static void Tile(Graphics g, Color c, bool hot)
    {
        if (hot ? Block.Wash(g, c, 1, hot) : Block.Glow(g, c)) { Block.Rim(g, c); return; }
        using var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20);
        g.SetClip(tile);
        Block.FillGlow(g, tile, c, new RectangleF(0, 0, K, K));
        if (hot) using (var wash = new LinearGradientBrush(new PointF(0, -1), new PointF(0, K), Color.FromArgb(120, c), Color.FromArgb(40, c))) g.FillRectangle(wash, 0, 0, K, K);
        g.ResetClip();
        Block.Rim(g, c);
    }

    /// <summary>The number with a small line in the corner: quieter, for beside a wide key.</summary>
    private static void Small(Graphics g, Shown s, Look look)
    {
        if (look.Style == "border") Glow(g, s);
        if (look.Parts == "number") { JustNumber(g, s); return; }
        if (look.Parts == "graph") { Graph(g, s, new RectangleF(4, 14, K - 8, 124), true); return; }
        Text(g, s.Stat.Short, new RectangleF(12, 18, K - 24, 26), Dim, 21, StringAlignment.Center);
        Number(g, s, new RectangleF(8, 42, K - 16, 58), 48, brief: true);
        if (s.History.Length < 2) return;
        // One point per four seconds is as fine as this can show.
        double max = s.Stat.Top(s.History);
        var few = s.History.Chunk(4).Select(c => c.Average()).ToArray();
        if (few.Length < 2) return;
        using var line = new Pen(s.Color, 3) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLines(line, few.Select((v, i) => new PointF(130 - (few.Length - 1 - i) * 3, 126 - (float)Math.Clamp(v / max, 0, 1) * 20)).ToArray());
    }

    private static void JustNumber(Graphics g, Shown s)
    {
        Text(g, s.Stat.Short, new RectangleF(12, 26, K - 24, 26), Dim, 21, StringAlignment.Center);
        Number(g, s, new RectangleF(8, 50, K - 16, 64), 56, brief: true);
    }

    private static void Glow(Graphics g, Shown s)
    {
        if (s.Hot ? Block.Wash(g, s.Color, 1, s.Hot) : Block.Glow(g, s.Color)) { Block.Rim(g, s.Color); return; }
        using (var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20))
        {
            Block.FillGlow(g, tile, s.Color, new RectangleF(0, 0, K, K));
            if (s.Hot)
            {
                using var round = new GraphicsPath();
                round.AddEllipse(0, 0, K, K);
                using var glow = new PathGradientBrush(round) { CenterColor = Color.FromArgb(s.Hot ? 170 : 107, s.Color), SurroundColors = new[] { Color.FromArgb(0, s.Color) } };
                g.FillPath(glow, round);
            }
        }
        Block.Rim(g, s.Color);
    }

    // ---------- the wide key: one picture over two keys ----------

    /// <summary>The space between two keys. The picture goes on behind it, so a line looks straight across both.</summary>
    private const int Gap = Block.Gap, Wide = 2 * K + Gap;

    /// <summary>Number on the left, the last minute over both keys. With details those are on the right and the number stays.</summary>
    public static (string Left, string Right) WideKey(Shown s, List<(string Left, string Right)>? details, Look look)
    {
        s = Dress(s, look, false);
        try { return WideArt(s, details, look); }
        finally { Undress(); }
    }

    private static (string Left, string Right) WideArt(Shown s, List<(string Left, string Right)>? details, Look look)
    {
        using var b = new Bitmap(Wide, K, PixelFormat.Format32bppArgb);
        using (var g = Open(b))
        {
            if (_own) OwnTile(g, s, look, Wide, false);
            if (look.Style == "border") using (var tile = PanelArt.Rounded(new RectangleF(0, 0, Wide, K), 20))
            {
                // A calm glow, like every key that tells something; the full color comes in when it gets hot.
                Block.FillGlow(g, tile, s.Color, new RectangleF(0, 0, Wide, K));
                if (s.Hot) { using var wash = new LinearGradientBrush(new PointF(-1, -1), new PointF(Wide, K), Color.FromArgb(166, s.Color), Color.FromArgb(120, s.Color)); g.FillPath(wash, tile); }
            }
            bool number = look.Parts != "graph" || details != null;
            if (details == null) WideGraph(g, s, number);
            if (look.Style == "border") using (var rim = new SolidBrush(s.Color)) Block.WideRim(g, rim, Wide);
            if (number)
            {
                Text(g, s.Stat.Short, new RectangleF(12, 18, K - 24, 26), Dim, 22, StringAlignment.Center);
                Number(g, s, new RectangleF(8, 46, K - 16, 62), 52, brief: true);
            }
            if (details != null)
            {
                float h = Math.Min(30, (K - 28f) / Math.Max(1, details.Count)), top = (K - h * details.Count) / 2;
                Rows(g, details, new RectangleF(K + Gap + 8, top, K - 22, h), 20);
            }
        }
        return (Part(0), Part(K + Gap));

        string Part(int x) { using var half = b.Clone(new Rectangle(x, 0, K, K), PixelFormat.Format32bppArgb); return Url(half); }
    }

    private static void WideGraph(Graphics g, Shown s, bool number)
    {
        if (s.History.Length < 2) return;
        var state = g.Save();
        using (var clip = PanelArt.Rounded(new RectangleF(4, 4, Wide - 8, K - 8), 16)) g.SetClip(clip);
        double max = s.Stat.Top(s.History);
        float top = number ? 36 : 16;
        const float bottom = K - 8;
        float step = (Wide - 8f) / (History.Seconds - 1), x0 = Wide - 4 - step * (s.History.Length - 1);
        var line = s.History.Select((v, i) => new PointF(x0 + i * step, bottom - (float)Math.Clamp(v / max, 0, 1) * (bottom - top))).ToArray();
        // Faint behind the number, full once past it.
        LinearGradientBrush Fade(int left, int right) => new(new PointF(0, 0), new PointF(Wide, 0), Color.Black, Color.Black)
        {
            InterpolationColors = new ColorBlend { Colors = new[] { Color.FromArgb(left, s.Color), Color.FromArgb(left, s.Color), Color.FromArgb(right, s.Color), Color.FromArgb(right, s.Color) }, Positions = new[] { 0f, .3f, .56f, 1f } },
        };
        using (var area = new GraphicsPath())
        {
            area.AddLines(line);
            area.AddLine(line[^1], new PointF(line[^1].X, K));
            area.AddLine(new PointF(line[^1].X, K), new PointF(x0, K));
            using var fill = Fade(number ? 28 : 64, 64);
            g.FillPath(fill, area);
        }
        using var brush = Fade(number ? 80 : 255, 255);
        using var pen = new Pen(brush, 4) { LineJoin = LineJoin.Round };
        g.DrawLines(pen, line);
        g.Restore(state);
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
            if (_own && s.Hot)
            {
                float w = Width(g, s.Value + s.Unit, size) + 10;
                using var red = new SolidBrush(TooHot);
                using var pill = PanelArt.Rounded(new RectangleF(K - 8 - w, y, w, h - 7), 5);
                g.FillPath(red, pill);
            }
            Text(g, s.Value + s.Unit, new RectangleF(50, y, K - 63, h - 6), _own && s.Hot ? White : s.Hot ? s.Color : Ink, size, StringAlignment.Far);
            Bar(g, new RectangleF(13, y + h - 6, K - 26, 4), s);
        }
    }

    private static void Gauge(Graphics g, Shown s)
    {
        var r = new RectangleF(24, 20, 96, 96);
        using (var track = new Pen(Track, 11) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(track, r, 135, 270);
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

    // ---------- the dials with a longer time ----------

    /// <summary>One line of a graph: its color, how thick, and its points (X and Y both from 0 to 1).</summary>
    internal sealed record Line(Color Color, float Width, List<List<(double X, double Value)>> Parts, double Max);

    /// <summary>CPU or graphics card: load and temperature of the last minutes.</summary>
    public static string Trend(string name, string load, string? temp, string time, Color temperature, IReadOnlyList<Line> lines, bool panel) => DialArt(panel, g =>
    {
        Lines(g, lines);
        Text(g, name, new RectangleF(16, 15, 40, 20), Dim, 13, StringAlignment.Near);
        Text(g, load, new RectangleF(20 + Width(g, name, 13), 13, 70, 22), Ink, 19, StringAlignment.Near);
        if (temp != null) Text(g, temp, new RectangleF(124, 14, 60, 20), temperature, 15, StringAlignment.Far);
        Text(g, time, new RectangleF(124, 34, 60, 14), Dim, 11, StringAlignment.Far);
    });

    /// <summary>Download and upload of the last minutes, on one scale.</summary>
    public static string Network(string down, string up, string time, Color downColor, Color upColor, IReadOnlyList<Line> lines, bool panel) => DialArt(panel, g =>
    {
        Lines(g, lines);
        void Arrow(float x, bool toDown, Color c)
        {
            using var pen = new Pen(c, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            float tip = toDown ? 30 : 18, d = toDown ? -5 : 5;
            g.DrawLine(pen, x, 18, x, 30);
            g.DrawLines(pen, new[] { new PointF(x - 5, tip + d), new PointF(x, tip), new PointF(x + 5, tip + d) });
        }
        Arrow(20, true, downColor);
        Text(g, down, new RectangleF(31, 13, 70, 22), Ink, 17, StringAlignment.Near);
        Arrow(110, false, upColor);
        Text(g, up, new RectangleF(121, 13, 66, 22), Ink, 17, StringAlignment.Near);
        Text(g, time, new RectangleF(124, 34, 60, 14), Dim, 11, StringAlignment.Far);
    });

    private static void Lines(Graphics g, IReadOnlyList<Line> lines)
    {
        var state = g.Save();
        g.SetClip(new RectangleF(10, 44, 180, 46));
        foreach (var l in lines)
        {
            using var pen = new Pen(l.Color, l.Width) { LineJoin = LineJoin.Round };
            foreach (var part in l.Parts.Where(p => p.Count > 1))
                g.DrawLines(pen, part.Select(p => new PointF(14 + (float)p.X * 172, 86 - (float)Math.Clamp(p.Value / l.Max, 0, 1) * 36)).ToArray());
        }
        g.Restore(state);
    }

    public static readonly Color ProgramColor = ColorTranslator.FromHtml("#A66BFF");

    /// <summary>Programs below each other three at a time: the chosen one in the middle, the first at the top and the last at the bottom.</summary>
    public static string ProgramList(IReadOnlyList<(string Name, string Value)> all, int chosen, string? note, bool panel) => DialArt(panel, g =>
    {
        if (all.Count == 0) { Text(g, "No programs", new RectangleF(14, 35, 172, 30), Dim, 15, StringAlignment.Center); return; }
        void Row(int i, float middle)
        {
            if (i < 0 || i >= all.Count) return;
            float w = Width(g, all[i].Value, 13);
            Text(g, all[i].Value, new RectangleF(100, middle - 10, 76, 20), Dim, 13, StringAlignment.Far);
            Text(g, all[i].Name, new RectangleF(20, middle - 10, 148 - w, 20), Dim, 13, StringAlignment.Near, 11);
        }
        // Without an empty line above the first one or below the last one.
        int first = Math.Clamp(chosen - 1, 0, Math.Max(0, all.Count - 3)), place = chosen - first;
        float band = place switch { 0 => 13, 1 => 33, _ => 53 };
        float[] middles = place switch { 0 => [0, 59, 79], 1 => [22, 0, 79], _ => [21, 41, 0] };
        for (int i = 0; i < 3; i++) if (i != place) Row(first + i, middles[i]);
        using (var back = new SolidBrush(Color.FromArgb(57, 41, 79))) using (var box = PanelArt.Rounded(new RectangleF(12, band, 168, 34), 5)) g.FillPath(back, box);
        if (note != null) Text(g, note, new RectangleF(20, band + 5, 152, 24), Ink, 15, StringAlignment.Center);
        else
        {
            float w = Width(g, all[chosen].Value, 15);
            Text(g, all[chosen].Value, new RectangleF(90, band + 5, 82, 24), Ink, 15, StringAlignment.Far);
            Text(g, all[chosen].Name, new RectangleF(20, band + 5, 144 - w, 24), Ink, 17, StringAlignment.Near, 12);
        }
        using var track = new SolidBrush(Color.FromArgb(46, 255, 255, 255));
        using var thumb = new SolidBrush(Ink);
        g.FillRectangle(track, 185, 15, 3, 70);
        float part = Math.Max(8, 70f / all.Count);
        g.FillRectangle(thumb, 185, 15 + (all.Count > 1 ? (70 - part) * chosen / (all.Count - 1) : 0), 3, part);
    });

    /// <summary>The question before a program is closed. The two halves are also buttons on the screen.</summary>
    public static string AskClose(string name, bool background, bool panel) => DialArt(panel, g =>
    {
        Text(g, $"Close {name}?", new RectangleF(14, 13, 172, 22), Ink, 17, StringAlignment.Center, 11);
        Text(g, background ? "It has no window open" : "Press to close, turn to keep", new RectangleF(14, 33, 172, 14), Dim, 11, StringAlignment.Center);
        void Button(float x, string text, Color back)
        {
            using var fill = new SolidBrush(back);
            using var path = PanelArt.Rounded(new RectangleF(x, 52, 82, 30), 6);
            g.FillPath(fill, path);
            Text(g, text, new RectangleF(x, 52, 82, 30), Ink, 15, StringAlignment.Center);
        }
        Button(14, "Keep", Color.FromArgb(58, 60, 70));
        Button(104, "Close", Color.FromArgb(224, 58, 58));
    });

    private static string DialArt(bool panel, Action<Graphics> draw)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = Open(b))
        {
            if (!panel) g.Clear(Color.Black);
            g.ScaleTransform(2, 2);
            draw(g);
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
        else using (var pen = new Pen(_own ? Track : Color.FromArgb(60, 62, 70), 2)) g.DrawLine(pen, r.Left, r.Bottom - 2, r.Right, r.Bottom - 2);
        g.Restore(state);
    }

    private static void Bar(Graphics g, RectangleF r, Shown s)
    {
        using (var track = new SolidBrush(Track)) using (var p = PanelArt.Rounded(r, r.Height / 2)) g.FillPath(track, p);
        if (s.Part <= 0) return;
        using var fill = new SolidBrush(s.Color);
        using var f = PanelArt.Rounded(r with { Width = Math.Max(r.Height, r.Width * (float)s.Part) }, r.Height / 2);
        g.FillPath(fill, f);
    }

    private static void Details(Graphics g, Shown s, List<(string Left, string Right)> rows, RectangleF r, float size, float title)
    {
        Text(g, s.Stat.Name, new RectangleF(r.X, r.Y, r.Width, title * 1.3f), s.Color, title * .85f, StringAlignment.Near);
        float top = r.Y + title * 1.4f, h = Math.Min((r.Bottom - top) / Math.Max(1, rows.Count), size * 1.7f);
        Rows(g, rows, new RectangleF(r.X, top, r.Width, h), size);
    }

    /// <summary>Rows below each other; <paramref name="r"/> is the first.</summary>
    private static void Rows(Graphics g, List<(string Left, string Right)> rows, RectangleF r, float size)
    {
        float top = r.Y, h = r.Height;
        for (int i = 0; i < rows.Count; i++)
        {
            float w = Width(g, rows[i].Right, size) + size * .3f;
            Text(g, rows[i].Right, new RectangleF(r.X, top + i * h, r.Width, h), Ink, size, StringAlignment.Far);
            Text(g, rows[i].Left, new RectangleF(r.X, top + i * h, r.Width - w, h), Dim, size * .88f, StringAlignment.Near, size * .66f);
        }
    }

    /// <summary>The digits in the middle of the box, always in the same size; the unit hangs beside them and never moves them.</summary>
    private static void Number(Graphics g, Shown s, RectangleF r, float size, float unitSize = .42f, bool brief = false)
    {
        // Brief: "Mb" instead of "Mb/s", with room for three digits, so that number is as large as the others.
        string unitText = brief && s.Stat.Unit == "Mb" && s.Unit.Length > 0 ? "Mb" : s.Unit, widest = brief && s.Value.Length < 4 && s.Stat.Unit == "Mb" ? "000" : s.Stat.Widest;
        float small = s.Stat.Temp ? 1 : unitSize, gap = s.Stat.Temp ? 0 : .05f;
        while (size > 9 && Width(g, widest, size) / 2 + gap * size + Width(g, unitText, size * small) > r.Width / 2) size -= .5f;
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
        void Icon(string name, Action<Graphics, Pen> draw) => Save(name, 20, (g, s) =>
        {
            g.ScaleTransform(s / 20f, s / 20f);
            using var pen = new Pen(Color.White, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            draw(g, pen);
        });
        PointF[] P(params float[] v) => v.Chunk(2).Select(c => new PointF(c[0], c[1])).ToArray();
        Icon("action-wide", (g, pen) => { using var r = PanelArt.Rounded(new RectangleF(1.5f, 5, 17, 10), 2.5f); g.DrawPath(pen, r); g.DrawLines(pen, P(5, 11.8f, 8, 9.5f, 11, 11, 15, 8.2f)); });
        Icon("action-history", (g, pen) => { g.DrawLines(pen, P(3, 3, 3, 17, 17, 17)); g.DrawLines(pen, P(6.5f, 12.5f, 9.5f, 8.5f, 12.5f, 10.5f, 16.5f, 5)); });
        Icon("action-programs", (g, pen) => { g.DrawLine(pen, 3, 5, 17, 5); g.DrawLine(pen, 3, 10, 12.5f, 10); g.DrawLine(pen, 3, 15, 8, 15); });
        // The plugin and category logos are drawn files in the repo (docs/icons), not made here.
        Save("key", 72, (g, s) => { g.ScaleTransform(s / 144f, s / 144f); Tile(g, ColorTranslator.FromHtml("#43C463"), false); g.TranslateTransform(29, 28); Logo(g, 86, Color.White); });
    }
}
