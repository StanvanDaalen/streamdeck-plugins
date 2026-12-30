using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace StanCalendar;

/// <summary>A line of the list: the time, the name and the color of its calendar.</summary>
internal sealed record Row(string Time, string Title, string Color);

/// <summary>The background of a key. Border: dark with a rim in the color of the moment. Icon: without a background and a rim.
/// Color: a background of your own. Plain: dark without a rim, as every key was in 1.0.0. The settings "look" and "color" are called the same in the other plugins.</summary>
internal readonly record struct Look(string Style, string Color)
{
    public const string DefaultColor = "#2b4a7a"; // keep in step with pi.html
    public static readonly Look Plain = new("plain", DefaultColor);

    /// <summary>Without a (known) look a key is one from 1.0.0 and stays as it was.</summary>
    public static Look Of(string? style, string? color) =>
        new(style is "border" or "icon" or "color" ? style : "plain", color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit) ? color : DefaultColor);
    public bool Icon => Style == "icon";
    public bool Own => Style == "color";
    /// <summary>What is drawn on it goes dark on a light color.</summary>
    public bool Light => Own && ColorTranslator.FromHtml(Color) is var c && .299 * c.R + .587 * c.G + .114 * c.B > 150;
}

internal static class Art
{
    private const int K = 144;
    private static readonly Color Back = Color.FromArgb(16, 16, 20), Track = Color.FromArgb(58, 61, 70), Night = Color.FromArgb(17, 19, 24);

    /// <summary>The look of the key that is being drawn; <see cref="Picture"/> sets it and puts it back.</summary>
    [ThreadStatic] private static Look _look;
    private static Color Ink => _look.Light ? Night : Color.White;
    private static Color Soft => _look.Light ? Color.FromArgb(40, 43, 51) : Color.FromArgb(227, 229, 234);
    private static Color Dim => _look.Light ? Color.FromArgb(64, 68, 78) : _look.Own ? Color.FromArgb(222, 225, 231) : Color.FromArgb(176, 180, 190);
    private static Color Names => _look.Light ? Color.FromArgb(40, 43, 51) : _look.Own ? Color.FromArgb(236, 238, 242) : Color.FromArgb(213, 216, 223);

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

    // ---------- the key ----------

    /// <param name="state">It is almost time, it starts or it is going on: on your own color a rim tells.</param>
    private static string Picture(Look look, string color, int top, int bottom, bool state, Action<Graphics> draw, bool glow = false)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        _look = look;
        try
        {
            if (look.Own) using (var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20)) using (var fill = new SolidBrush(Hex(look.Color))) g.FillPath(fill, tile);
            else if (!look.Icon && (state && top > 0 ? Block.Wash(g, Hex(color), 1, true) : Block.Glow(g, Hex(color)))) { }
            else if (!look.Icon && glow) Glow(g, color, top, bottom);
            else if (!look.Icon) Tile(g, color, top, bottom);
            draw(g);
            if (look.Style == "border") Block.Rim(g, Hex(color));
            else if (look.Own && state)
            {
                // The line inside it keeps the rim visible on a background of nearly the same color.
                Rim(g, 0, 6, Hex(color));
                Rim(g, 6, 1.5f, Ink);
            }
            else if (look.Own) Rim(g, 0, 2.5f, Color.FromArgb(76, Ink));
        }
        finally { _look = default; }
        return Url(b);
    }

    private static void Rim(Graphics g, float inset, float width, Color c)
    {
        float at = inset + width / 2;
        using var path = PanelArt.Rounded(new RectangleF(at, at, K - 2 * at, K - 2 * at), 20 - at);
        using var pen = new Pen(c, width);
        g.DrawPath(pen, path);
    }

    private static void Tile(Graphics g, string color, int top, int bottom)
    {
        using (var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20))
        {
            using var back = new SolidBrush(Back);
            g.FillPath(back, tile);
            using var wash = new LinearGradientBrush(new PointF(0, -1), new PointF(0, K + 1), Color.FromArgb(top, Hex(color)), Color.FromArgb(bottom, Hex(color)));
            g.FillPath(wash, tile);
        }
    }

    /// <summary>The dark key of the other plugins: a soft light in the middle, on a wash of the color when that is given.</summary>
    private static void Glow(Graphics g, string color, int top, int bottom)
    {
        using var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20);
        using (var back = new SolidBrush(Hex("#111115"))) g.FillPath(back, tile);
        if (top > 0) using (var wash = new LinearGradientBrush(new PointF(0, -1), new PointF(0, K + 1), Color.FromArgb(top, Hex(color)), Color.FromArgb(bottom, Hex(color)))) g.FillPath(wash, tile);
        using var circle = new GraphicsPath();
        circle.AddEllipse(0, 0, K, K);
        using var light = new PathGradientBrush(circle) { CenterPoint = new PointF(72, 72), CenterColor = Color.FromArgb(107, Hex(color)), SurroundColors = new[] { Color.FromArgb(0, Hex(color)) } };
        g.FillPath(light, circle);
    }

    // ---------- the style "calendar": an icon with a few words below it, what a new key starts with ----------

    private const string Yellow = "#FFC53D";

    /// <summary>What is below the icon.</summary>
    public static string Label(View v) => v.Phase switch
    {
        Phase.Soon => v.Big + " min",
        Phase.Running => v.Minutes > 99 ? "until " + v.Big : v.Big + " min left",
        Phase.AllDay when !v.Other => "All day",
        Phase.Later when v.Other => v.Sub,
        _ => v.Big,
    };

    /// <summary>Yellow while there is time and gray when it is not today; the rest as in the other styles.</summary>
    public static string KeyCalendar(View v, bool stale, Look look)
    {
        bool state = v.Phase is Phase.Now or Phase.Running || v.Color is Agenda.Orange or Agenda.Red;
        return KeyCalendar(Label(v), state || v.Other ? v.Color : Yellow, state, v.Alert, v.Other, stale, look);
    }

    private static string KeyCalendar(string label, string color, bool state, bool alert, bool quiet, bool stale, Look look)
    {
        var (top, bottom) = alert ? (190, 110) : color == Agenda.Orange ? (120, 60) : (0, 0);
        return Picture(look, color, top, bottom, state, g =>
        {
            // Without a background the icon itself has the color of the moment.
            var ink = look.Icon && state ? Hex(color) : Ink;
            var s = g.Save(); g.TranslateTransform(44, 26); g.ScaleTransform(2.35f, 2.35f);
            using (var pen = new Pen(quiet ? Color.FromArgb(150, ink) : ink, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                using var page = PanelArt.Rounded(new RectangleF(3, 5, 18, 16), 2);
                page.StartFigure(); page.AddLine(3, 10, 21, 10);
                page.StartFigure(); page.AddLine(8, 2.5f, 8, 6.5f);
                page.StartFigure(); page.AddLine(16, 2.5f, 16, 6.5f);
                g.DrawPath(pen, page);
            }
            g.Restore(s);
            if (stale) Warning(g, 112, 12, 21);
            Shrink(g, label, 72, 118, 21, 124, quiet ? Color.FromArgb(200, ink) : ink, false, StringAlignment.Center);
        }, true);
    }

    /// <summary>Nothing planned, not set up yet or no connection.</summary>
    public static string KeyCalendarMessage(string text, Look look) => KeyCalendar(text, Agenda.Gray, false, false, true, false, look);

    /// <param name="calendar">The color of its calendar, or null when there is only one.</param>
    public static string Key(string style, View v, string? calendar, bool stale, Look look)
    {
        var (top, bottom) = v.Alert ? (216, 112) : v.Color == Agenda.Orange ? (136, 12) : (66, 12);
        bool minutes = v.Big.All(char.IsAsciiDigit) && v.Phase is Phase.Soon or Phase.Running && v.Big.Length < 3;
        bool state = v.Phase is Phase.Now or Phase.Running || v.Color is Agenda.Orange or Agenda.Red;
        return Picture(look, v.Color, top, bottom, state, g =>
        {
            // Without a background the number itself has the color of the moment.
            var number = look.Icon && state ? Hex(v.Color) : Ink;
            var title = v.Item.Title;
            float right = 132;
            if (stale && style == "ring") Warning(g, 118, 8, 19);
            else if (stale) { Warning(g, 112, 12, 21); right = 106; }
            else if (v.Item.Call != null && style == "ring") Camera(g, 119, 10, 17);
            else if (v.Item.Call != null) { Camera(g, 110, 14, 22); right = 104; }
            string plus = v.More > 0 ? "+" + v.More : "";

            if (style == "card")
            {
                using (var bar = new SolidBrush(look.Own && calendar == null ? Ink : Hex(calendar ?? v.Color))) using (var p = PanelArt.Rounded(new RectangleF(12, 16, 5, 112), 2.5f)) { g.FillPath(bar, p); Edge(g, p); }
                Top(g, v.Sub, plus, 26, 33, 19, right);
                // A little smaller when that keeps a long word whole.
                float name = 25;
                while (name > 18.5f && title.Split(' ').Take(2).Any(w => Width(g, w, name) > 110)) name -= .5f;
                var lines = Lines(g, title, 110, name);
                for (int i = 0; i < lines.Count; i++) Text(g, lines[i], 26, 64 + i * 28, name, Ink);
                Shrink(g, minutes ? v.Big + (v.Phase == Phase.Running ? " min left" : " min") : v.Big, 26, 127, 24, 110, number, true);
            }
            else if (style == "ring")
            {
                using (var track = new Pen(Color.FromArgb(38, Ink), 9)) g.DrawEllipse(track, 26, 14, 92, 92);
                if (v.Part > 0) using (var pen = new Pen(look.Own || v.Alert && !look.Icon ? Ink : Hex(v.Color), 9) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, 26, 14, 92, 92, -90, (float)Math.Clamp(360 * v.Part, 1, 359.9));
                if (minutes) { Text(g, v.Big, 72, 70, 42, number, true, StringAlignment.Center); Text(g, "min", 72, 88, 16, Soft, false, StringAlignment.Center); }
                else
                {
                    Shrink(g, v.Big, 72, 69, 32, 76, number, true, StringAlignment.Center);
                    if (v.Phase is Phase.Later or Phase.AllDay && v.Sub != "Today") Shrink(g, v.Sub, 72, 86, 15, 74, Soft, false, StringAlignment.Center);
                }
                if (plus != "") Text(g, plus, 137, stale || v.Item.Call != null ? 106 : 24, 17, Soft, false, StringAlignment.Far);
                if (calendar != null) Dot(g, calendar, 13, 17);
                Text(g, Fit(g, title, 130, 20), 72, 133, 20, Ink, false, StringAlignment.Center);
            }
            else
            {
                float x = 12;
                if (calendar != null) { Dot(g, calendar, 17, 22); x = 27; }
                Top(g, v.Sub, plus, x, 29, 20, right);
                bool two = Width(g, title, 21) > 122;
                if (minutes)
                {
                    float size = two ? 58 : 66, y = two ? 80 : 90;
                    Text(g, v.Big, 10, y, size, number, true);
                    Text(g, "min", 15 + Width(g, v.Big, size, true), y, 22, Ink);
                }
                else Shrink(g, v.Big, 10, two ? 76 : 84, two ? 44 : 48, 124, number, true);
                if (!two) Text(g, title, 12, 126, 21, Ink);
                else { var lines = Lines(g, title, 124, 18.5f); for (int i = 0; i < lines.Count; i++) Text(g, lines[i], 12, lines.Count == 1 ? 124 : 109 + i * 21, 18.5f, Ink); }
            }
        });
    }

    /// <summary>The small line on top, with how many others there are at the same time.</summary>
    private static void Top(Graphics g, string sub, string plus, float x, float y, float size, float right)
    {
        while (size > 13 && Width(g, sub, size) + (plus == "" ? 0 : Width(g, plus, size, true) + 7) > right - x) size -= .5f;
        Text(g, sub, x, y, size, Soft);
        if (plus != "") Text(g, plus, x + Width(g, sub, size) + 7, y, size, Ink, true);
    }

    /// <summary>The rest of the day, four lines at a time.</summary>
    public static string KeyList(string? day, IReadOnlyList<Row> rows, int more, Look look, bool yellow = false) => Picture(look, yellow ? Yellow : "#5B8DEF", yellow ? 0 : 40, yellow ? 0 : 8, false, g =>
    {
        if (rows.Count == 0) { Text(g, "Nothing", 72, 68, 22, Ink, false, StringAlignment.Center); Text(g, "planned", 72, 95, 22, Ink, false, StringAlignment.Center); return; }
        int at = 0;
        if (day != null) { Shrink(g, day, 10, 31, 18, 124, Soft); at = 1; }
        foreach (var r in rows) Line(g, r, 9, 31 + at++ * 32, 126, 17.5f);
        if (more > 0) Text(g, "+" + more, 135, 31 + 3 * 32, 17.5f, Dim, true, StringAlignment.Far);
    }, yellow);

    private static void Line(Graphics g, Row r, float x, float y, float width, float size)
    {
        using (var bar = new SolidBrush(Hex(r.Color))) using (var p = PanelArt.Rounded(new RectangleF(x, y - size * .88f, size * .22f, size * 1.1f), size * .11f)) { g.FillPath(bar, p); Edge(g, p); }
        float left = x + size * .5f, name = left + (r.Time == "" ? 0 : Width(g, "00:00", size, true) + size * .3f);
        Text(g, r.Time, left, y, size, Ink, true);
        Text(g, Fit(g, r.Title, x + width - name, size), name, y, size, Names);
    }

    /// <summary>What comes next, as many as you choose: one large, or two to four below each other with the color of their calendar.</summary>
    /// <param name="moment">Above a single one: the day, or how long it still takes.</param>
    public static string KeyAgenda(IReadOnlyList<(string Day, string Time, string Title, string Color)> items, string moment, string color, bool state, bool stale, Look look) => Picture(look, color, 66, 12, state, g =>
    {
        const StringAlignment Mid = StringAlignment.Center;
        if (items.Count == 1)
        {
            var one = items[0];
            Shrink(g, moment, 72, 34, 19, 120, look.Own ? Ink : Color.FromArgb(215, Ink), false, Mid);
            Shrink(g, one.Time, 72, 78, 43, 124, Ink, true, Mid);
            var lines = Lines(g, one.Title, 120, 19);
            for (int i = 0; i < lines.Count; i++) Text(g, lines[i], 72, (lines.Count == 1 ? 112 : 104) + i * 21, 19, Ink, false, Mid);
        }
        else if (items.Count == 2)
            for (int i = 0; i < 2; i++)
            {
                var (day, time, title, own) = items[i];
                float y = 17 + i * 58;
                using (var bar = new SolidBrush(Hex(own))) using (var p = PanelArt.Rounded(new RectangleF(13, y, 6, 50), 3)) { g.FillPath(bar, p); Edge(g, p); }
                Text(g, time, 27, y + 21, 25, Ink, true);
                if (day.Length > 0) Text(g, day, 131, y + 20, 15.5f, Color.FromArgb(190, Ink), false, StringAlignment.Far);
                Text(g, Fit(g, title, 105, 18), 27, y + 45, 18, Color.FromArgb(225, Ink));
            }
        else for (int i = 0; i < items.Count; i++) Line(g, new Row(items[i].Time, items[i].Title, items[i].Color), 11, (items.Count == 3 ? 43 : 35) + i * (items.Count == 3 ? 35 : 29), 122, 18);
        if (stale) Warning(g, 116, 8, 17);
    });

    /// <summary>Two lines of text with the calendar above it: not set up yet, nothing planned, no connection.</summary>
    public static string KeyMessage(string first, string second, Look look) => Picture(look, Agenda.Gray, 66, 12, false, g =>
    {
        var s = g.Save(); g.TranslateTransform(47, 17); Logo(g, 50, Ink); g.Restore(s);
        Shrink(g, first, 72, 100, 21, 126, Ink, false, StringAlignment.Center);
        Shrink(g, second, 72, 124, 18, 126, Dim, false, StringAlignment.Center);
    });

    // ---------- the dial: 200 x 100, drawn at twice that size ----------

    private static string Screen(bool panel, Action<Graphics> draw)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        if (!panel) g.Clear(Color.Black);
        g.ScaleTransform(2, 2);
        draw(g);
        return Url(b);
    }

    public static string Dial(View v, string? calendar, bool stale, bool panel) => Screen(panel, g =>
    {
        float x = 15, right = 185;
        if (calendar != null) { Dot(g, calendar, x + 3, 24, 3.2f); x += 11; }
        if (stale) { Warning(g, 169, 15, 15); right = 165; }
        else if (v.Item.Call != null) { Camera(g, 168, 17, 17); right = 164; }
        Text(g, Fit(g, v.Item.Title, right - x, 16), x, 30, 16, Ink);
        bool minutes = v.Phase == Phase.Soon || v.Phase == Phase.Running;
        string big = v.Phase == Phase.Soon ? $"in {v.Minutes} min" : v.Phase == Phase.Running ? v.Minutes > 99 ? "until " + Agenda.Clock(v.Item.End) : v.Minutes + " min left" : v.Big;
        string side = v.Phase == Phase.Running && v.Minutes > 99 ? "" : v.Phase == Phase.Running ? Agenda.Clock(v.Item.End) : v.Sub;
        if (v.More > 0) side = side == "" ? "+" + v.More : side + "  +" + v.More;
        float w = Width(g, side, 13);
        Shrink(g, big, 15, 61, 27, 165 - w, v.Color is Agenda.Red or Agenda.Orange ? Hex(v.Color) : Ink, true);
        Text(g, side, 185, 60, 13, Dim, false, StringAlignment.Far);
        var bar = new RectangleF(15, 74, 170, 6);
        using (var back = new SolidBrush(Track)) using (var p = PanelArt.Rounded(bar, 3)) g.FillPath(back, p);
        // Fills up towards the start, and during the appointment towards its end.
        double part = v.Phase == Phase.Now ? 1 : minutes ? 1 - v.Part : 0;
        if (part > .02) using (var fill = new SolidBrush(Hex(v.Color))) using (var p = PanelArt.Rounded(bar with { Width = Math.Max(6, (float)(170 * part)) }, 3)) g.FillPath(fill, p);
    });

    public static string DialList(string? day, IReadOnlyList<Row> rows, int more, bool panel) => Screen(panel, g =>
    {
        if (rows.Count == 0) { Text(g, "Nothing planned", 100, 56, 17, Ink, false, StringAlignment.Center); return; }
        int at = 0;
        if (day != null) { Text(g, day, 15, 27, 13, Soft); at = 1; }
        foreach (var r in rows) Line(g, r, 15, 27 + at++ * 18.5f, 170, 13);
        if (more > 0) Text(g, "+" + more, 185, 27 + 3 * 18.5f, 13, Dim, true, StringAlignment.Far);
    });

    public static string DialMessage(string first, string second, bool panel) => Screen(panel, g =>
    {
        var s = g.Save(); g.TranslateTransform(17, 30); Logo(g, 38, Ink); g.Restore(s);
        Shrink(g, first, 66, 47, 17, 118, Ink);
        Shrink(g, second, 66, 68, 13.5f, 118, Dim);
    });

    // ---------- parts ----------

    /// <summary>On your own color a calendar can have nearly the same one.</summary>
    private static void Edge(Graphics g, GraphicsPath p)
    {
        if (!_look.Own) return;
        using var pen = new Pen(Ink, 1);
        g.DrawPath(pen, p);
    }

    private static void Dot(Graphics g, string color, float x, float y, float r = 5)
    {
        using var b = new SolidBrush(Hex(color));
        g.FillEllipse(b, x - r, y - r, 2 * r, 2 * r);
        using var edge = new Pen(Color.FromArgb(200, Ink), r * .24f);
        g.DrawEllipse(edge, x - r, y - r, 2 * r, 2 * r);
    }

    private static void Camera(Graphics g, float x, float y, float s)
    {
        using var b = new SolidBrush(Ink);
        using (var body = PanelArt.Rounded(new RectangleF(x, y, s * .66f, s * .62f), s * .14f)) g.FillPath(b, body);
        g.FillPolygon(b, new[] { new PointF(x + s * .74f, y + s * .24f), new PointF(x + s, y + s * .06f), new PointF(x + s, y + s * .56f), new PointF(x + s * .74f, y + s * .38f) });
    }

    /// <summary>The calendar did not come in for over an hour.</summary>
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

    // ---------- icons in the Stream Deck app ----------

    /// <summary>A calendar page with a clock hand, in a 20x20 box.</summary>
    private static void Logo(Graphics g, float s, Color c)
    {
        float u = s / 20;
        using var pen = new Pen(c, 1.7f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using (var page = PanelArt.Rounded(new RectangleF(2.5f * u, 4 * u, 15 * u, 13.5f * u), 2.4f * u)) g.DrawPath(pen, page);
        g.DrawLine(pen, 6.5f * u, 2.2f * u, 6.5f * u, 5.4f * u);
        g.DrawLine(pen, 13.5f * u, 2.2f * u, 13.5f * u, 5.4f * u);
        g.DrawLine(pen, 2.8f * u, 8 * u, 17.2f * u, 8 * u);
        g.DrawLines(pen, new[] { new PointF(10 * u, 10.2f * u), new PointF(10 * u, 12.9f * u), new PointF(12.4f * u, 14.3f * u) });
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
        // The plugin and category logos are drawn files in the repo (docs/icons), not made here.
        Save("key", 72, (g, s) =>
        {
            g.ScaleTransform(s / 144f, s / 144f);
            using var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20);
            using var back = new SolidBrush(Back);
            using var wash = new LinearGradientBrush(new PointF(0, -1), new PointF(0, K + 1), Color.FromArgb(90, Hex("#5B8DEF")), Color.FromArgb(12, Hex("#5B8DEF")));
            g.FillPath(back, tile); g.FillPath(wash, tile);
            g.TranslateTransform(29, 28); Logo(g, 86, Color.White);
        });
    }
}
