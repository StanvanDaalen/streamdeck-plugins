using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.Json.Nodes;
using GameVolume;

namespace PcStats;

/// <summary>
/// "look":"calm": one large number with its name above it, in the color of its block. "part":"left" and "right" are two keys with one line
/// of the last minute behind them, and on the right a second number that belongs to it; without a part there is a small bar.
/// </summary>
internal static class Calm
{
    private static readonly Color Green = ColorTranslator.FromHtml("#43C463"), Yellow = ColorTranslator.FromHtml("#FFC531"), Red = ColorTranslator.FromHtml("#FF4545");

    public static bool Is(JsonObject s) => Text(s, "look") == "calm";
    private static string Text(JsonObject s, string key) => s[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";

    private static Color Mix(Color a, Color b, double t) { int P(int x, int y) => (int)Math.Round(x + (y - x) * Math.Clamp(t, 0, 1)); return Color.FromArgb(P(a.R, b.R), P(a.G, b.G), P(a.B, b.B)); }

    /// <summary>From green over yellow to red, without steps.</summary>
    private static Color Heat(double v, double green, double yellow, double red) => v > yellow ? Mix(Yellow, Red, (v - yellow) / (red - yellow)) : Mix(Green, Yellow, (v - green) / (yellow - green));

    private static double Top(Stat s, double[] h) => s.Id switch { "fps" => 260, "gpuPower" => 360, "ping" => 150, "netDown" => Math.Max(100, h.DefaultIfEmpty().Max()), _ => 100 };

    public static string Key(Stat s, Sensors x, JsonObject settings, bool details)
    {
        var h = x[s.Id].Values;
        double? now = x[s.Id].Now;
        var own = Block.Tinted(ColorTranslator.FromHtml(s.NewColor));
        double v = now ?? 0, top = Top(s, h);
        var color = s.Id switch { "cpuTemp" => Heat(v, 60, 75, 88), "gpuTemp" => Heat(v, 55, 70, 83), "ram" or "vram" => Mix(own, Red, (v - 85) / 8), _ => own };
        string part = Text(settings, "part");
        string Of(double? n) => n is not { } d ? "–" : s.Id == "netDown" && d < 10 ? d.ToString("0.0") : Math.Round(d).ToString("0");
        using var b = new Bitmap(144, 144);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            if (!Block.Wash(g, own, 0)) using (var dark = new SolidBrush(Color.FromArgb(0x11, 0x12, 0x16))) g.FillRectangle(dark, 0, 0, 144, 144);
            if (details)
            {
                var rows = new (string, double?)[] { ("Now", now), ("Low", h.Length == 0 ? null : h.Min()), ("High", h.Length == 0 ? null : h.Max()) };
                for (int i = 0; i < 3; i++) { Put(g, rows[i].Item1, 20, 50 + i * 32, 19, .65, -1, false); Put(g, Of(rows[i].Item2), 125, 50 + i * 32, 23, 1, 1); }
            }
            else
            {
                if (part != "") Line(g, h, top, color, part == "right" ? -184 : 0);
                else
                {
                    using var back = new SolidBrush(Color.FromArgb(36, 255, 255, 255)); using var full = new SolidBrush(color);
                    using (var p = PanelArt.Rounded(new RectangleF(22, 109, 100, 6), 3)) g.FillPath(back, p);
                    if (v / top > .01) using (var p = PanelArt.Rounded(new RectangleF(22, 109, (float)Math.Clamp(v / top * 100, 6, 100), 6), 3)) g.FillPath(full, p);
                }
                var (name, value, unit) = part == "right" ? Second(s, x, h) : (s.Id == "gpuPower" ? "POWER" : s.Short, Of(now), now == null ? "" : s.Unit);
                Put(g, name, 72, 39, 18, .7, 0);
                Number(g, value, unit, s.Temp && part != "right" && now != null ? Mix(color, Color.White, .2) : Color.White);
            }
            Block.Rim(g, own);
        }
        return Art.Url(b);
    }

    /// <summary>What belongs to the number on the left.</summary>
    private static (string Name, string Value, string Unit) Second(Stat s, Sensors x, double[] h)
    {
        static string One(double? d, double by = 1) => d is { } v ? (v / by).ToString("0.0") : "–";
        return s.Id switch
        {
            "cpuLoad" => ("SPEED", One(x["cpuClock"].Now), "GHz"),
            "gpuLoad" => ("SPEED", One(x["gpuClock"].Now, 1000), "GHz"),
            "ram" => ("USED", (x.RamUsed / 1073741824.0).ToString("0"), "GB"),
            "netDown" => ("UP", One(x["netUp"].Now), "Mb"),
            _ => ("AVG 60s", h.Length == 0 ? "–" : Math.Round(h.Average()).ToString("0"), s.Id == "fps" ? "" : s.Unit),
        };
    }

    private static void Line(Graphics g, double[] h, double top, Color color, float x)
    {
        if (h.Length < 2) return;
        var state = g.Save();
        using (var shape = Block.Shape(new RectangleF(0, 0, 144, 144), Block.Round)) g.SetClip(shape);
        var points = h.Select((v, i) => new PointF(x - 2 + (i + 60 - h.Length) * 332f / 59, (float)(126 - Math.Clamp(v / top, 0, 1) * 34))).ToArray();
        using (var under = new GraphicsPath())
        {
            under.AddLines(points); under.AddLine(points[^1], new PointF(points[^1].X, 146)); under.AddLine(points[^1].X, 146, points[0].X, 146); under.CloseFigure();
            float high = points.Min(p => p.Y);
            using var fill = new LinearGradientBrush(new PointF(0, high - 1), new PointF(0, 147), Color.FromArgb(76, color), Color.FromArgb(0, color));
            g.FillPath(fill, under);
        }
        using var pen = new Pen(color, 3) { LineJoin = LineJoin.Round };
        g.DrawLines(pen, points);
        g.Restore(state);
    }

    private static Font Face(float size, bool bold = true) => new(bold ? "Segoe UI Semibold" : "Segoe UI", size, GraphicsUnit.Pixel);
    private static float Wide(Graphics g, string t, Font f) => g.MeasureString(t, f, 9999, StringFormat.GenericTypographic).Width;

    /// <summary>Text on a base line; <paramref name="side"/>: -1 begins at x, 0 around it, 1 ends there.</summary>
    private static void Put(Graphics g, string t, float x, float y, float size, double strength, int side, bool bold = true)
    {
        using var f = Face(size, bold); using var brush = new SolidBrush(Color.FromArgb((int)(255 * strength), 255, 255, 255));
        float up = size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);
        g.DrawString(t, f, brush, x - (side + 1) / 2f * Wide(g, t, f), y - up, StringFormat.GenericTypographic);
    }

    private static void Number(Graphics g, string value, string unit, Color color)
    {
        using var f = Face(42); using var small = Face(unit == "°" ? 42 : 19);
        float gap = unit is "" or "°" ? 0 : 3, a = Wide(g, value, f), b = unit == "" ? 0 : Wide(g, unit, small), x = (unit == "°" ? 76 : 72) - (a + gap + b) / 2;
        float Up(Font q) => q.Size * q.FontFamily.GetCellAscent(q.Style) / q.FontFamily.GetEmHeight(q.Style);
        using var brush = new SolidBrush(color); using var soft = new SolidBrush(unit == "°" ? color : Color.FromArgb(166, color));
        g.DrawString(value, f, brush, x, 84 - Up(f), StringFormat.GenericTypographic);
        if (unit != "") g.DrawString(unit, small, soft, x + a + gap, 84 - Up(small), StringFormat.GenericTypographic);
    }
}
