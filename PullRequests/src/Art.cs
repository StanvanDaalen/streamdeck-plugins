using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace StanPullRequests;

/// <summary>The background of a key. Border: dark with a rim. Plain: dark without one. Icon: no background and no rim. Color: a background
/// of your own. The settings "look" and "color" are called the same in the other plugins.</summary>
internal readonly record struct Look(string Style, string Color)
{
    public const string DefaultColor = "#2b4a7a"; // keep in step with pi.html
    public static Look Of(string? style, string? color) =>
        new(style is "plain" or "icon" or "color" ? style : "border", color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit) ? color : DefaultColor);
    public bool Icon => Style == "icon";
    public bool Own => Style == "color";
    /// <summary>What is drawn on it goes dark on a light color.</summary>
    public bool Light => Own && ColorTranslator.FromHtml(Color) is var c && .299 * c.R + .587 * c.G + .114 * c.B > 150;
}

internal static class Art
{
    private const int K = 144;
    public const string Green = "#3FB950", Red = "#F85149", Gray = "#7D8590", Amber = "#FFC23C";
    private static readonly Color Back = Color.FromArgb(16, 16, 20), Night = Color.FromArgb(17, 19, 24);

    /// <summary>The look of the key that is being drawn; <see cref="Picture"/> sets it and puts it back.</summary>
    [ThreadStatic] private static Look _look;
    private static Color Ink => _look.Light ? Night : Color.White;
    /// <summary>Not see-through: the parts of the logo lie over each other.</summary>
    private static Color Quiet => _look.Light ? Color.FromArgb(84, 88, 98) : _look.Own ? Color.FromArgb(200, 204, 211) : Color.FromArgb(158, 162, 170);
    private static Color Dim => _look.Light ? Color.FromArgb(64, 68, 78) : _look.Own ? Color.FromArgb(222, 225, 231) : Color.FromArgb(176, 180, 190);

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

    private static Color Hex(string c) => ColorTranslator.FromHtml(c);

    private static void Rim(Graphics g, float inset, float width, Color c)
    {
        float at = inset + width / 2;
        using var path = PanelArt.Rounded(new RectangleF(at, at, K - 2 * at, K - 2 * at), 20 - at);
        using var pen = new Pen(c, width);
        g.DrawPath(pen, path);
    }

    // ---------- the key ----------

    private static string Picture(Look look, string color, Action<Graphics> draw)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        _look = look;
        try
        {
            using (var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20))
            {
                if (look.Own) using (var fill = new SolidBrush(Hex(look.Color))) g.FillPath(fill, tile);
                else if (!look.Icon)
                {
                    // The dark key of the other plugins, with a soft light in the middle.
                    using (var back = new SolidBrush(Hex("#111115"))) g.FillPath(back, tile);
                    using var circle = new GraphicsPath();
                    circle.AddEllipse(0, 0, K, K);
                    using var light = new PathGradientBrush(circle) { CenterPoint = new PointF(72, 72), CenterColor = Color.FromArgb(90, Hex(color)), SurroundColors = new[] { Color.FromArgb(0, Hex(color)) } };
                    g.FillPath(light, circle);
                }
            }
            draw(g);
            if (look.Style == "border") Rim(g, 0, 4, Hex(color));
            else if (look.Own) Rim(g, 0, 2.5f, Color.FromArgb(76, Ink));
        }
        finally { _look = default; }
        return Url(b);
    }

    /// <summary>How many are open: "icon" has the drawing with the number below it, "count" only the number, as large as possible.</summary>
    public static string Key(string style, int open, bool stale, Look look) => Picture(look, open > 0 ? Green : Gray, g =>
    {
        var ink = open > 0 ? Ink : Quiet;
        if (style == "count")
        {
            Shrink(g, open.ToString(), 72, 88, 78, 118, ink, true, StringAlignment.Center);
            Text(g, "open", 72, 119, 23, ink == Ink ? Dim : ink, false, StringAlignment.Center);
        }
        else
        {
            Logo(g, 42, 18, 60, ink);
            Shrink(g, open + " open", 72, 118, 27, 124, ink, true, StringAlignment.Center);
        }
        if (stale) Warning(g, 112, 12, 21);
    });

    /// <param name="wrong">It stays this way until you do something about it.</param>
    public static string KeyMessage(string text, bool wrong, Look look) => Picture(look, wrong ? Amber : Gray, g =>
    {
        Logo(g, 45, 18, 54, Quiet);
        var lines = Lines(g, text, 122, 20);
        for (int i = 0; i < lines.Count; i++) Text(g, lines[i], 72, (lines.Count == 1 ? 112 : 101) + i * 23, 20, Ink, false, StringAlignment.Center);
    });

    // ---------- the dial: 200 x 100, drawn at twice that size ----------

    private const int Rows = 4;

    private static string Screen(bool panel, Action<Graphics> draw)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        if (!panel) g.Clear(Color.Black);
        g.TextRenderingHint = TextRenderingHint.AntiAlias; // big and small text beside each other on exactly the same line
        g.ScaleTransform(2, 2);
        draw(g);
        return Url(b);
    }

    /// <summary>What you want to see on the dial.</summary>
    public sealed record Show(bool Number, bool Ticket, bool Title, bool Reviews, bool Owner, bool Repository, bool Count);

    /// <summary>A line of the list: a pull request, or the name of the next repository.</summary>
    private sealed record Line(Pull? Pull, string? Head, Group Group);

    /// <summary>
    /// The list, four lines at a time. The name of the repository of the chosen one stays on top, and only what comes after
    /// that repository can be below it: nothing is ever under the wrong name.
    /// </summary>
    public static string Dial(IReadOnlyList<Group> groups, string chosen, bool stale, bool panel, bool stacked, Show show) => Screen(panel, g =>
    {
        var all = groups.SelectMany(x => x.Pulls).ToList();
        int at = Math.Max(0, all.FindIndex(p => p.Key == chosen));
        var group = groups.First(x => x.Pulls.Contains(all[at]));
        var lines = groups.SkipWhile(x => x != group).Where(x => x.Pulls.Count > 0)
            .SelectMany(x => (x == group ? Array.Empty<Line>() : new[] { new Line(null, x.Label, x) }).Concat(x.Pulls.Select(p => new Line(p, null, x)))).ToList();
        int mine = lines.FindIndex(l => l.Pull == all[at]);
        int first = Math.Max(0, Math.Min(mine - 1, lines.Count - Rows));

        float left = panel ? 13 : 9, right = panel ? 187 : 191, top = panel ? 25.5f : 22, row = panel ? 15.8f : 19, size = panel ? 12 : 13.5f;
        var count = $"{at + 1}/{all.Count}";
        // In a Hold Dial Stack its icon is in the corner.
        float corner = stacked ? 161 : right;
        float end = corner;
        if (show.Count) { Text(g, count, corner, top - 5, size - 1, Dim, false, StringAlignment.Far); end -= Width(g, count, size - 1) + 6; }
        if (stale) { Warning(g, end - 11, top - 15.5f, 11); end -= 16; }
        // Its short name, then whose it is and what it is called on GitHub.
        var name = Fit(g, group.Label, end - left - 4, size);
        Text(g, name, left, top - 5, size, Color.White, true);
        float owner = left + Width(g, name, size, true) + 6;
        if (end - owner > 24) Text(g, From(g, group, show, end - owner, size - 1), owner, top - 5, size - 1, Dim);

        for (int i = 0; i < Rows && first + i < lines.Count; i++)
        {
            var l = lines[first + i];
            float y = top + i * row, middle = y + row / 2, baseline = middle + size * .36f;
            if (l.Pull is not { } p)
            {
                Text(g, Fit(g, l.Head!, 120, size - 1), left, baseline, size - 1, Dim, true);
                using var rule = new Pen(Color.FromArgb(70, 255, 255, 255), 1);
                g.DrawLine(rule, left + Width(g, Fit(g, l.Head!, 120, size - 1), size - 1, true) + 7, middle, right, middle);
                continue;
            }
            if (p == all[at])
            {
                using var mark = PanelArt.Rounded(new RectangleF(left - 4, y + .4f, right - left + 8, row - .8f), 4);
                using var light = new SolidBrush(Color.FromArgb(62, 255, 255, 255));
                g.FillPath(light, mark);
            }
            float x = right;
            if (!show.Reviews) { }
            else if (!p.Teams) { Mark(g, p.Overall, x - 6, middle); x -= 17; }
            else
            {
                // The place of each team is the same on every line, so that a glance is enough.
                if (p.Dev is { } dev) { Mark(g, dev, x - 6, middle); Text(g, "D", x - 24, baseline, size - .5f, Dim); }
                if (p.Test is { } test) { Mark(g, test, x - 38, middle); Text(g, "T", x - 55, baseline, size - .5f, Dim); }
                x -= p.Test != null ? 61 : 30;
            }
            var number = "#" + p.Number;
            float after = left;
            // A title only stands in for tickets in a repository that has none at all.
            bool titles = show.Title || show.Ticket && l.Group.Pulls.All(o => o.Ticket == null);
            // A line is never without a name.
            if (show.Number || !titles && !(show.Ticket && p.Ticket != null)) { Text(g, number, left, baseline, size, Color.White, true); after += Width(g, number, size, true) + 5; }
            if (show.Ticket && p.Ticket is { } ticket)
            {
                bool lead = after == left;
                var fits = Fit(g, ticket, x - after, size - (lead ? 0 : 1));
                Text(g, fits, after, baseline, size - (lead ? 0 : 1), lead || p == all[at] ? Color.White : Dim, lead);
                after += Width(g, fits, size - (lead ? 0 : 1), lead) + 5;
            }
            if (titles && x - after > 18) Text(g, Fit(g, p.Rest, x - after, size - 1.5f), after, baseline, size - 1.5f, p == all[at] ? Color.White : Dim);
        }
    });

    /// <summary>owner/repository. When that is too long the owner gives way: the repository is what tells them apart.</summary>
    private static string From(Graphics g, Group group, Show show, float width, float size)
    {
        var parts = group.Pulls[0].Repo.Split('/');
        // Already there as the short name.
        bool repo = show.Repository && !parts[1].Equals(group.Label, StringComparison.OrdinalIgnoreCase);
        if (!repo) return show.Owner ? Fit(g, parts[0], width, size) : "";
        var rest = "/" + parts[1];
        float left = width - Width(g, rest, size);
        return show.Owner && left > Width(g, "MM…", size) ? Fit(g, parts[0], left, size) + rest : Fit(g, parts[1], width, size);
    }

    public static string DialMessage(string first, string second, bool panel) => Screen(panel, g =>
    {
        Logo(g, 17, 30, 40, Color.White);
        Shrink(g, first, 66, 47, 17, 118, Color.White);
        Shrink(g, second, 66, 68, 13.5f, 118, Dim);
    });

    // ---------- parts ----------

    /// <summary>Approved a check, changes asked for a cross, waiting for a review three dots: also different without the color.</summary>
    private static void Mark(Graphics g, Review r, float x, float y)
    {
        using (var fill = new SolidBrush(Hex(r switch { Review.Approved => "#2EA043", Review.Rejected => "#DA3633", _ => "#646B75" }))) g.FillEllipse(fill, x - 6, y - 6, 12, 12);
        using var pen = new Pen(Color.White, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (r == Review.Approved) g.DrawLines(pen, new[] { new PointF(x - 2.9f, y + .2f), new PointF(x - .8f, y + 2.4f), new PointF(x + 3, y - 2.2f) });
        else if (r == Review.Rejected) { g.DrawLine(pen, x - 2.3f, y - 2.3f, x + 2.3f, y + 2.3f); g.DrawLine(pen, x + 2.3f, y - 2.3f, x - 2.3f, y + 2.3f); }
        else using (var dot = new SolidBrush(Color.White)) foreach (float d in new[] { -3f, 0, 3f }) g.FillEllipse(dot, x + d - 1, y - 1, 2, 2);
    }

    /// <summary>No connection: this is what it was before.</summary>
    private static void Warning(Graphics g, float x, float y, float s)
    {
        var yellow = Hex(_look.Light ? "#8A4B00" : "#FFC23C");
        using var line = new Pen(yellow, s * .16f) { LineJoin = LineJoin.Round };
        using var b = new SolidBrush(yellow);
        g.FillPolygon(b, new[] { new PointF(x + s / 2, y + s * .1f), new PointF(x + s * .95f, y + s * .88f), new PointF(x + s * .05f, y + s * .88f) });
        g.DrawPolygon(line, new[] { new PointF(x + s / 2, y + s * .1f), new PointF(x + s * .95f, y + s * .88f), new PointF(x + s * .05f, y + s * .88f) });
        Text(g, "!", x + s / 2, y + s * .85f, s * .75f, _look.Light ? Color.White : Back, true, StringAlignment.Center);
    }

    private static Font Face(float size, bool bold) => bold ? new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel) : new Font("Segoe UI Semibold", size, GraphicsUnit.Pixel);

    private static float Width(Graphics g, string t, float size, bool bold = false)
    {
        if (t.Length == 0) return 0;
        using var f = Face(size, bold);
        return g.MeasureString(t, f, 10000, StringFormat.GenericTypographic).Width;
    }

    /// <summary>Text on a baseline, so that big and small text beside each other line up.</summary>
    private static void Text(Graphics g, string t, float x, float baseline, float size, Color c, bool bold = false, StringAlignment align = StringAlignment.Near)
    {
        if (t.Length == 0) return;
        using var f = Face(size, bold);
        using var format = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip };
        float up = size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style), w = align == StringAlignment.Near ? 0 : Width(g, t, size, bold);
        using var b = new SolidBrush(c);
        g.DrawString(t, f, b, x - (align == StringAlignment.Center ? w / 2 : w), baseline - up, format);
    }

    private static void Shrink(Graphics g, string t, float x, float baseline, float size, float width, Color c, bool bold = false, StringAlignment align = StringAlignment.Near)
    {
        while (size > 10 && Width(g, t, size, bold) > width) size -= .5f;
        Text(g, t, x, baseline, size, c, bold, align);
    }

    private static string Fit(Graphics g, string t, float width, float size)
    {
        if (Width(g, t, size) <= width) return t;
        var cut = new System.Globalization.StringInfo(t);
        int n = Math.Min(cut.LengthInTextElements, 60);
        while (n > 1 && Width(g, cut.SubstringByTextElements(0, n).TrimEnd() + "…", size) > width) n--;
        return cut.SubstringByTextElements(0, n).TrimEnd() + "…";
    }

    /// <summary>At most two lines, broken between words.</summary>
    private static List<string> Lines(Graphics g, string t, float width, float size)
    {
        if (Width(g, t, size) <= width) return new() { t };
        var words = t.Split(' ');
        int n = 1;
        while (n < words.Length && Width(g, string.Join(' ', words.Take(n + 1)), size) <= width) n++;
        var lines = new List<string> { Fit(g, string.Join(' ', words.Take(n)), width, size) };
        if (n < words.Length) lines.Add(Fit(g, string.Join(' ', words.Skip(n)), width, size));
        return lines;
    }

    // ---------- the logo ----------

    /// <summary>Two branches, and the request as a filled dot whose line goes into the first: a 20 x 20 drawing, the same as pull() in docs/icons/make-icons.py.</summary>
    private static void Logo(Graphics g, float x, float y, float s, Color c)
    {
        var was = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(s / 20, s / 20);
        using var pen = new Pen(c, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(c);
        g.DrawEllipse(pen, 2.6f, 1.9f, 4.8f, 4.8f);
        g.DrawEllipse(pen, 2.6f, 13.3f, 4.8f, 4.8f);
        g.DrawLine(pen, 5, 6.7f, 5, 13.3f);
        using var line = new GraphicsPath();
        line.AddLine(15, 12, 15, 7.3f);
        line.AddArc(9, 4.3f, 6, 6, 0, -90);
        line.AddLine(12, 4.3f, 10, 4.3f);
        g.DrawPath(pen, line);
        g.DrawLines(pen, new[] { new PointF(12.4f, 1.7f), new PointF(9.8f, 4.3f), new PointF(12.4f, 6.9f) });
        g.FillEllipse(fill, 11.9f, 11, 6.2f, 6.2f);
        g.Restore(was);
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
        Save("action", 20, (g, s) => Logo(g, 0, 0, s, Color.White));
        // The plugin and category logos are drawn files in the repo (docs/icons), not made here.
        Save("key", 72, (g, s) =>
        {
            g.ScaleTransform(s / 144f, s / 144f);
            using var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20);
            using var back = new SolidBrush(Back);
            g.FillPath(back, tile);
            Logo(g, 29, 29, 86, Color.White);
            Rim(g, 0, 4, Hex(Green));
        });
    }
}
