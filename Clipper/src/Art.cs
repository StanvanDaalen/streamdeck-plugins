using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;
using Svg;

namespace ClipperControl;

internal static class Art
{
    public static readonly Color Red = ColorTranslator.FromHtml("#E5484D"), Orange = ColorTranslator.FromHtml("#F0A030");
    private static readonly Color Ink = Color.White, Dim = Color.FromArgb(150, 154, 164), Off = Color.FromArgb(132, 136, 146), Back = Color.FromArgb(16, 16, 20), Track = Color.FromArgb(60, 62, 70);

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
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    private static void Fill(Graphics g, Bitmap p, RectangleF r)
    {
        float k = Math.Max(r.Width / p.Width, r.Height / p.Height), w = r.Width / k, h = r.Height / k;
        g.DrawImage(p, r, new RectangleF((p.Width - w) / 2, (p.Height - h) / 2, w, h), GraphicsUnit.Pixel);
    }

    private static void Fit(Graphics g, Bitmap p, RectangleF r)
    {
        float k = Math.Min(r.Width / p.Width, r.Height / p.Height), w = p.Width * k, h = p.Height * k;
        g.DrawImage(p, r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
    }

    /// <summary>Dark text on a light accent color, white on a dark one.</summary>
    private static Color On(Color c) => AccentColor.Ratio(c, Color.White) >= 3 ? Color.White : Color.FromArgb(10, 12, 18);

    // ---------- keys ----------

    private const int K = 144;

    private static Bitmap Key(Color c, bool on, float glowY, out Graphics g)
    {
        var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        g = Open(b);
        using (var tile = Block.Shape(new RectangleF(0, 0, K, K), 20)) g.SetClip(tile);
        g.Clear(Back);
        if (!Block.Wash(g, c, on ? 1 : .6) && on)
        {
            using var glow = new GraphicsPath();
            glow.AddEllipse(72 - 70, glowY - 70, 140, 140);
            using var soft = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(105, c), SurroundColors = new[] { Color.FromArgb(0, c) } };
            g.FillPath(soft, glow);
        }
        return b;
    }

    /// <summary>The rim, clockwise from the middle of the top as far as it is filled.</summary>
    private static void Rim(Graphics g, Color c, double filled = 1, float strength = 1)
    {
        g.ResetClip();
        // A block has one rim, so it is whole and does not fill up. Without rims only what fills up is there.
        if (Block.Now.Joined || filled >= 1) { Block.Rim(g, Color.FromArgb(strength < 1 && (filled < 1 || !Block.Now.Joined) ? (int)(255 * strength) : 255, c)); return; }
        float d = Block.Now.Thin ? 36 : 38;
        float wide = Block.Edge + 2.5f, a = wide / 2, z = K - a;
        using var path = new GraphicsPath();
        path.AddLine(72, a, z - d / 2, a); path.AddArc(z - d, a, d, d, 270, 90);
        path.AddArc(z - d, z - d, d, d, 0, 90); path.AddArc(a, z - d, d, d, 90, 90);
        path.AddArc(a, a, d, d, 180, 90); path.CloseFigure();
        using var pen = new Pen(Color.FromArgb((int)(255 * strength), c), wide);
        using (var rest = new Pen(Color.FromArgb(70, c), wide)) g.DrawPath(rest, path);
        path.Flatten(null, .2f);
        var p = path.PathPoints.Append(new PointF(72, a)).ToArray();
        double Step(int i) => Math.Sqrt(Math.Pow(p[i + 1].X - p[i].X, 2) + Math.Pow(p[i + 1].Y - p[i].Y, 2));
        double left = filled * Enumerable.Range(0, p.Length - 1).Sum(Step);
        var line = new List<PointF> { p[0] };
        for (int i = 0; i < p.Length - 1 && left > 0; i++)
        {
            double s = Step(i);
            if (s <= 0) continue;
            float t = (float)Math.Min(1, left / s);
            line.Add(new PointF(p[i].X + (p[i + 1].X - p[i].X) * t, p[i].Y + (p[i + 1].Y - p[i].Y) * t));
            left -= s;
        }
        pen.LineJoin = LineJoin.Round;
        if (line.Count > 1) g.DrawLines(pen, line.ToArray());
    }

    /// <summary>A film frame with a clock that turns back: the picture the Clip key already had.</summary>
    private static void Film(Graphics g, Color c, bool slash, bool small) =>
        Draw(g, "film", c, small ? new RectangleF(20, 7, 104, 104) : new RectangleF(5, 7, 134, 134), slash);

    /// <summary>The Clip key while it is on, off, or waiting for a game.</summary>
    /// <param name="filled">How much of a clip is there; null when clipping does not run.</param>
    /// <param name="pulse">How bright the rim is, for the reminder.</param>
    /// <param name="sweep">Where the flash of a saved clip is, 0 to 1; null without one.</param>
    public static string ClipKey(Color c, double? filled, bool enabled, Bitmap? logo, float? pulse, float? sweep, string? length = null)
    {
        bool on = filled != null, small = logo != null || length != null;
        using var b = Key(c, on, small ? 58 : 72, out var g);
        using var _ = g;
        Film(g, on || enabled ? Ink : Off, !on && !enabled, small);
        if (length != null) Text(g, length, new RectangleF(14, 98, K - 28, 32), on || enabled ? Ink : Off, 26, StringAlignment.Center, 15);
        else if (logo != null) Fit(g, logo, new RectangleF(34, 99, 76, 32));
        if (sweep is { } s)
        {
            float x = -40 + s * 224;
            using var light = new LinearGradientBrush(new RectangleF(x - 30, 0, 60, K), Color.Transparent, Color.Transparent, 0f)
            { InterpolationColors = new ColorBlend(3) { Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(190, 255, 255, 255), Color.FromArgb(0, 255, 255, 255) }, Positions = new[] { 0, .5f, 1 } } };
            g.FillPolygon(light, new[] { new PointF(x - 8, 0), new PointF(x + 29, 0), new PointF(x + 8, K), new PointF(x - 29, K) });
        }
        if (on) Rim(g, c, filled!.Value);
        else if (pulse is { } p) Rim(g, c, 1, p);
        else Rim(g, enabled || Block.Now.Joined ? c : Track, 1, enabled ? .45f : 1);
        return Url(b);
    }

    public static string Recording(string time)
    {
        using var b = Key(Red, true, 58, out var g);
        using var _ = g;
        using (var pen = new Pen(Ink, 6)) g.DrawEllipse(pen, 45, 30, 54, 54);
        using (var dot = new SolidBrush(Red)) g.FillEllipse(dot, 57, 42, 30, 30);
        Text(g, time, new RectangleF(14, 98, K - 28, 32), Ink, 26, StringAlignment.Center, 15);
        Rim(g, Red);
        return Url(b);
    }

    // ---------- the keys that say what they do ----------

    private static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    /// <summary>
    /// How much a press saves, inside an arrow that turns back in time. The bright part of the arrow is how much there is already.
    /// </summary>
    /// <param name="sub">Under it: what a double-click does.</param>
    /// <param name="t">Seconds since the press; the arrow goes once round, back in time.</param>
    public static string TimeKey(Color c, string number, string unit, string? sub, double? filled, bool enabled, double t)
    {
        bool on = filled != null || enabled;
        using var b = Key(c, on, 72, out var g);
        using var _ = g;
        float y = sub != null ? 60 : 72, r = sub != null ? 41 : 46;
        // First a little the other way, then round and past the end, as something with weight.
        double x = Math.Clamp(t / .8, 0, 1), turn = x >= 1 ? 0 : x < .14 ? 16 * Smooth(x / .14) : x < .8 ? 16 - 388 * Smooth((x - .14) / .66) : -372 + 12 * Smooth((x - .8) / .2);
        double beat = t < .8 ? 1 + .1 * Math.Sin(Math.PI * Math.Clamp((t - .12) / .4, 0, 1)) : 1;
        var ink = on ? Ink : Off;
        var s = g.Save();
        g.TranslateTransform(72, y); g.RotateTransform((float)turn);
        const float from = -128, all = 292;
        using (var rest = new Pen(Color.FromArgb(filled is < 1 ? 85 : 255, ink), 6.5f) { EndCap = LineCap.Round }) g.DrawArc(rest, -r, -r, 2 * r, 2 * r, from, all);
        if (filled is { } f and > 0 and < 1) using (var part = new Pen(ink, 6.5f) { EndCap = LineCap.Round }) g.DrawArc(part, -r, -r, 2 * r, 2 * r, from, (float)(all * f));
        // The head: on the arc, along its direction there, with soft corners.
        double a = from * Math.PI / 180;
        g.TranslateTransform((float)(r * Math.Cos(a)), (float)(r * Math.Sin(a))); g.RotateTransform(from - 90);
        using (var head = new GraphicsPath())
        {
            head.AddPolygon(new[] { new PointF(14, 1.5f), new PointF(-3, -10), new PointF(-3, 10) });
            using var full = new SolidBrush(ink); using var soft = new Pen(ink, 4) { LineJoin = LineJoin.Round };
            g.FillPath(full, head); g.DrawPath(soft, head);
        }
        g.Restore(s);
        s = g.Save();
        g.TranslateTransform(72, y); g.ScaleTransform((float)beat, (float)beat);
        Text(g, number, new RectangleF(-32, -26, 64, 34), ink, sub != null ? 32 : 36, StringAlignment.Center, 18);
        Text(g, unit, new RectangleF(-30, 5, 60, 20), ink, 16, StringAlignment.Center, 10);
        g.Restore(s);
        if (sub != null) Text(g, sub, new RectangleF(10, 108, K - 20, 26), on ? Mix(c, Ink, .62) : Off, 19, StringAlignment.Center, 12);
        Rim(g, on || Block.Now.Joined ? c : Track);
        return Url(b);
    }

    private static Color Mix(Color a, Color b, double p) => Color.FromArgb((int)(a.R + (b.R - a.R) * p), (int)(a.G + (b.G - a.G) * p), (int)(a.B + (b.B - a.B) * p));

    /// <summary>Start recording: the dot gives way and a ring goes out from it.</summary>
    public static string RecordKey(Color c, bool enabled, double t)
    {
        using var b = Key(c, enabled, 72, out var g);
        using var _ = g;
        var ink = enabled ? Ink : Off;
        double x = Math.Clamp(t / .7, 0, 1), dot = x >= 1 ? 1 : x < .3 ? 1 - .35 * Smooth(x / .3) : x < .65 ? .65 + .47 * Smooth((x - .3) / .35) : 1.12 - .12 * Smooth((x - .65) / .35);
        if (x is > .2 and < 1)
        {
            float wide = (float)(37 + 26 * Smooth((x - .2) / .8));
            using var wave = new Pen(Color.FromArgb((int)(200 * (1 - (x - .2) / .8)), Red), 5);
            g.DrawEllipse(wave, 72 - wide, 72 - wide, 2 * wide, 2 * wide);
        }
        using (var pen = new Pen(ink, 7)) g.DrawEllipse(pen, 72 - 37, 72 - 37, 74, 74);
        float r = (float)(23 * dot);
        using (var full = new SolidBrush(enabled ? Red : Off)) g.FillEllipse(full, 72 - r, 72 - r, 2 * r, 2 * r);
        Rim(g, enabled || Block.Now.Joined ? c : Track);
        return Url(b);
    }

    /// <summary>Copy the newest clip: the copy comes out of the clip behind it.</summary>
    public static string CopyKey(Color c, Bitmap? image, bool any, double t)
    {
        using var b = Key(c, any, 72, out var g);
        using var _ = g;
        if (image != null)
        {
            Even(g, image);
            // Darker behind the sign, so it always reads.
            using var round = new GraphicsPath(); round.AddEllipse(-8, -8, K + 16, K + 16);
            using var soft = new PathGradientBrush(round) { CenterColor = Color.FromArgb(120, 0, 0, 0), SurroundColors = new[] { Color.FromArgb(0, 0, 0, 0) } };
            g.FillPath(soft, round);
        }
        var ink = any ? Ink : Off;
        Sheets(g, ink, t);
        Rim(g, any || Block.Now.Joined ? c : Track);
        return Url(b);
    }

    /// <summary>The clip over the whole key, never too bright for a white sign and never so dark that nothing is left of it.</summary>
    private static void Even(Graphics g, Bitmap image)
    {
        using var small = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
        using (var s = Graphics.FromImage(small)) { s.InterpolationMode = InterpolationMode.HighQualityBilinear; s.DrawImage(image, 0, 0, 16, 16); }
        double sum = 0;
        for (int i = 0; i < 256; i++) { var p = small.GetPixel(i % 16, i / 16); sum += .3 * p.R + .59 * p.G + .11 * p.B; }
        float m = (float)Math.Clamp(88 / Math.Max(1, sum / 256), .5, 2.6);
        using var look = new ImageAttributes();
        look.SetColorMatrix(new ColorMatrix { Matrix00 = m, Matrix11 = m, Matrix22 = m });
        look.SetWrapMode(WrapMode.TileFlipXY);
        float k = Math.Min(image.Width, image.Height);
        g.DrawImage(image, new[] { new PointF(0, 0), new PointF(K, 0), new PointF(0, K) }, new RectangleF((image.Width - k) / 2, (image.Height - k) / 2, k, k), GraphicsUnit.Pixel, look);
    }

    /// <summary>The copy that comes out of the clip behind it, around (72, 72).</summary>
    private static void Sheets(Graphics g, Color ink, double t)
    {
        double x = Math.Clamp(t / .6, 0, 1), way = x >= 1 ? 1 : x < .25 ? 1 - Smooth(x / .25) : x < .75 ? 1.16 * Smooth((x - .25) / .5) : 1.16 - .16 * Smooth((x - .75) / .25);
        float at = (float)(11 * way);
        using var pen = new Pen(ink, 6.5f) { LineJoin = LineJoin.Round };
        var front = new RectangleF(72 - 24 - at, 72 - 24 + at, 48, 48);
        using (var back = GameVolume.PanelArt.Rounded(new RectangleF(72 - 24 + at, 72 - 24 - at, 48, 48), 10))
        using (var cut = GameVolume.PanelArt.Rounded(RectangleF.Inflate(front, 9.5f, 9.5f), 18))
        {
            // The one behind stops before the one in front, with room between them.
            var s = g.Save(); g.SetClip(cut, CombineMode.Exclude); g.DrawPath(pen, back); g.Restore(s);
        }
        using (var sheet = GameVolume.PanelArt.Rounded(front, 10)) g.DrawPath(pen, sheet);
        float mx = front.X + 25.5f, my = front.Y + 24;
        using (var play = new GraphicsPath())
        {
            play.AddPolygon(new[] { new PointF(mx - 7, my - 9), new PointF(mx + 8, my), new PointF(mx - 7, my + 9) });
            using var full = new SolidBrush(ink); using var soft = new Pen(ink, 3.5f) { LineJoin = LineJoin.Round };
            g.FillPath(full, play); g.DrawPath(soft, play);
        }
    }

    /// <summary>One icon on a key: a sound problem, Clipper closed, something that did not work.</summary>
    public static string IconKey(string icon, Color c, bool on)
    {
        using var b = Key(c, on, 72, out var g);
        using var _ = g;
        Draw(g, icon, on ? Ink : Off, new RectangleF(37, 37, 70, 70), false);
        Rim(g, on || Block.Now.Joined ? c : Track);
        return Url(b);
    }

    /// <summary>A clip as a key: its picture with how old it is, or a mark after you did something with it.</summary>
    /// <param name="mark">"check", "copy", "bin" or null.</param>
    /// <param name="hold">How far holding is, 0 to 1: the rim turns red until it goes to the recycle bin.</param>
    public static string Picture(Color c, Bitmap? image, string? name, string? text, string? mark, double hold = 0)
    {
        using var b = Key(c, image == null, 60, out var g);
        using var _ = g;
        if (image != null) Fill(g, image, new RectangleF(0, 0, K, K));
        else Film(g, name == null ? Off : Ink, false, text != null || name == null);
        if (text != null)
        {
            if (image != null) using (var shade = new LinearGradientBrush(new PointF(0, 73), new PointF(0, K), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(225, 0, 0, 0))) g.FillRectangle(shade, 0, 74, K, K - 74);
            Text(g, text, new RectangleF(12, 104, K - 24, 28), Ink, 23, StringAlignment.Center, 13);
        }
        if (mark is "copy" or "bin")
        {
            using (var dark = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillRectangle(dark, 0, 0, K, K);
            Draw(g, mark, Ink, new RectangleF(44, 44, 56, 56), false);
        }
        if (mark is "check" or "copy")
        {
            using (var dot = new SolidBrush(c)) g.FillEllipse(dot, 95, 15, 34, 34);
            Draw(g, "check", On(c), new RectangleF(101, 21, 22, 22), false, 3.4f);
        }
        if (hold > 0) { Rim(g, Track); Rim(g, Red, hold); } else Rim(g, name == null && !Block.Now.Joined ? Track : mark == "bin" ? Red : c);
        return Url(b);
    }

    // ---------- the dial: 200 x 100, drawn at twice that size ----------

    private static Bitmap Canvas(bool panel, out Graphics g)
    {
        var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        g = Open(b);
        if (!panel) g.Clear(Color.Black);
        g.ScaleTransform(2, 2);
        return b;
    }

    private static void Bar(Graphics g, double part, Color c)
    {
        using (var back = new SolidBrush(Track)) using (var path = PanelArt.Rounded(new RectangleF(18, 76, 164, 5), 2.5f)) g.FillPath(back, path);
        float w = (float)(164 * Math.Clamp(part, 0, 1));
        if (w < 5) return;
        using var fill = new SolidBrush(c);
        using var on = PanelArt.Rounded(new RectangleF(18, 76, w, 5), 2.5f);
        g.FillPath(fill, on);
    }

    /// <summary>What Clipper does now: the game, what a press would give, and a bar that fills.</summary>
    public static string Status(Color c, string icon, bool lit, string title, string line, Bitmap? logo, double part, Color bar, bool panel)
    {
        using var b = Canvas(panel, out var g);
        using var _ = g;
        var box = new RectangleF(18, 19, 48, 48);
        if (icon == "record") { using var ring = new Pen(Ink, 2.6f); using var dot = new SolidBrush(Red); g.DrawEllipse(ring, 27, 28, 30, 30); g.FillEllipse(dot, 34, 35, 16, 16); }
        else if (logo != null) Fit(g, logo, box);
        else Draw(g, icon, lit ? Ink : Off, icon is "film" ? new RectangleF(7, 8, 68, 68) : new RectangleF(24, 25, 34, 34), icon == "film" && !lit);
        Text(g, title, new RectangleF(76, 20, 108, 24), Ink, 19, StringAlignment.Near, 13);
        Text(g, line, new RectangleF(76, 45, 108, 19), icon == "sound" ? c : Dim, 14, StringAlignment.Near, 10);
        Bar(g, part, bar);
        return Url(b);
    }

    /// <summary>The clip you turned to. Dots show which one of how many.</summary>
    public static string Browse(Color c, Clip clip, Bitmap? image, string length, string age, string? note, int at, int count, bool panel)
    {
        using var b = Canvas(panel, out var g);
        using var _ = g;
        var r = new RectangleF(18, 18, 89, 50);
        var state = g.Save();
        using (var clipTo = PanelArt.Rounded(r, 5)) g.SetClip(clipTo);
        using (var back = new SolidBrush(Color.FromArgb(38, 40, 46))) g.FillRectangle(back, r);
        if (image != null) Fill(g, image, r); else Draw(g, "film", Off, new RectangleF(37, 17, 52, 52), false);
        g.Restore(state);
        Text(g, clip.Name, new RectangleF(114, 17, 70, 20), Ink, 15, StringAlignment.Near, 11);
        Text(g, note ?? length, new RectangleF(114, 36, 70, 17), note != null ? c : Dim, 13, StringAlignment.Near, 10);
        Text(g, age, new RectangleF(114, 52, 70, 17), Dim, 13, StringAlignment.Near, 10);
        int shown = Math.Min(count, 12), first = Math.Clamp(at - shown / 2, 0, count - shown);
        float x = 100 - (shown * 9 - 4) / 2f;
        for (int i = 0; i < shown; i++) using (var dot = new SolidBrush(first + i == at ? c : Track)) g.FillEllipse(dot, x + i * 9, 76, 5, 5);
        return Url(b);
    }

    /// <summary>Four moments of the clip; the bright part at the end is what the short copy keeps.</summary>
    public static string Trim(Color c, IReadOnlyList<Bitmap?> moments, double part, string text, bool panel)
    {
        using var b = Canvas(panel, out var g);
        using var _ = g;
        var r = new RectangleF(18, 18, 164, 38);
        var state = g.Save();
        using (var clipTo = PanelArt.Rounded(r, 5)) g.SetClip(clipTo);
        using (var back = new SolidBrush(Color.FromArgb(38, 40, 46))) g.FillRectangle(back, r);
        for (int i = 0; i < moments.Count; i++) if (moments[i] is { } m) Fill(g, m, new RectangleF(r.X + i * r.Width / moments.Count, r.Y, r.Width / moments.Count, r.Height));
        float w = (float)(r.Width * Math.Clamp(part, .05, 1));
        using (var dark = new SolidBrush(Color.FromArgb(185, 0, 0, 0))) g.FillRectangle(dark, r.X, r.Y, r.Width - w, r.Height);
        g.Restore(state);
        using (var pen = new Pen(c, 2.5f)) using (var path = PanelArt.Rounded(new RectangleF(r.Right - w, r.Y, w, r.Height), 5)) g.DrawPath(pen, path);
        Text(g, text, new RectangleF(18, 61, 164, 23), Ink, 17, StringAlignment.Center);
        return Url(b);
    }

    // ---------- icons: film is our own (144 x 144), the others Lucide (lucide.dev, ISC license, 24 x 24) ----------

    private static readonly Dictionary<string, string> Shapes = new()
    {
        ["film"] = "<path d='M62 98H46a11 11 0 0 1-11-11V44a11 11 0 0 1 11-11h40a11 11 0 0 1 11 11v14'/><path d='M47 47v.5M47 65.5v.5M47 84v.5M85 47v.5' stroke-width='7.5'/><path d='M75 78a19 19 0 1 1-3 14M72 68l2 11 11-2'/><path d='M91 79v10l7 4' stroke-width='5'/>",
        ["sound"] = "<path d='M11 4.702a.705.705 0 0 0-1.203-.498L6.413 7.587A1.4 1.4 0 0 1 5.416 8H3a1 1 0 0 0-1 1v6a1 1 0 0 0 1 1h2.416a1.4 1.4 0 0 1 .997.413l3.383 3.384A.705.705 0 0 0 11 19.298zM22 9l-6 6M16 9l6 6'/>",
        ["power"] = "<path d='M12 2v10M18.4 6.6a9 9 0 1 1-12.77.04'/>",
        ["edit"] = "<circle cx='6' cy='6' r='3'/><path d='M8.12 8.12 12 12M20 4 8.12 15.88M14.8 14.8 20 20'/><circle cx='6' cy='18' r='3'/>",
        ["copy"] = "<rect width='14' height='14' x='8' y='8' rx='2'/><path d='M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2'/>",
        ["bin"] = "<path d='M3 6h18M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2M10 11v6M14 11v6'/>",
        ["check"] = "<path d='M20 6 9 17l-5-5'/>",
    };

    private static readonly Dictionary<string, Bitmap> Drawn = new();

    private static void Draw(Graphics g, string icon, Color c, RectangleF r, bool slash, float width = 2)
    {
        var key = $"{icon}|{c.ToArgb()}|{slash}|{width}";
        if (!Drawn.TryGetValue(key, out var image))
        {
            bool film = icon == "film";
            int box = film ? 144 : 24;
            string Hex(Color x) => ColorTranslator.ToHtml(Color.FromArgb(x.R, x.G, x.B));
            var cut = slash ? $"<path d='M38 36l64 64' stroke='{Hex(Back)}' stroke-width='16'/><path d='M38 36l64 64' stroke='{Hex(Red)}' stroke-width='7'/>" : "";
            var w = (film ? 6 : width).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var svg = SvgDocument.FromSvg<SvgDocument>($"<svg xmlns='http://www.w3.org/2000/svg' width='{box}' height='{box}' viewBox='0 0 {box} {box}' fill='none' stroke='{Hex(c)}' stroke-width='{w}' stroke-linecap='round' stroke-linejoin='round'>{Shapes[icon]}{cut}</svg>");
            if (Drawn.Count > 60) { foreach (var d in Drawn.Values) d.Dispose(); Drawn.Clear(); }
            Drawn[key] = image = svg.Draw(288, 288);
        }
        g.DrawImage(image, r);
    }

    // ---------- text ----------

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

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, int size, Action<Graphics> draw)
        {
            foreach (int k in new[] { 1, 2 })
            {
                using var b = new Bitmap(size * k, size * k, PixelFormat.Format32bppArgb);
                using (var g = Open(b)) { g.ScaleTransform(k, k); draw(g); }
                b.Save(Path.Combine(dir, name + (k == 2 ? "@2x" : "") + ".png"), ImageFormat.Png);
            }
        }
        // The film drawing fills the middle of its box: cut to that.
        void Small(Graphics g) => Draw(g, "film", Color.White, new RectangleF(-7.2f, -7f, 34, 34), false);
        Save("action", 20, Small);
        Save("last", 20, g => { using var pen = new Pen(Color.White, 1.7f) { LineJoin = LineJoin.Round }; using (var p = PanelArt.Rounded(new RectangleF(1.6f, 3.4f, 16.8f, 13.2f), 2.4f)) g.DrawPath(pen, p); using var fill = new SolidBrush(Color.White); g.FillPolygon(fill, new[] { new PointF(8, 6.8f), new PointF(8, 13.2f), new PointF(13.2f, 10) }); });
        // The plugin and category logos are drawn files in the repo (docs/icons), not made here.
        void Whole(string name, string url) => Save(name, 72, g => { using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])); using var b = new Bitmap(ms); g.DrawImage(b, 0, 0, 72, 72); });
        var blue = ColorTranslator.FromHtml("#60CDFF");
        Whole("key", ClipKey(blue, 1, true, null, null, null));
        Whole("lastkey", Picture(blue, null, "Clip", null, null));
    }
}
