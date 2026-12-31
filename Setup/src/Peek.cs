using System.Drawing;
using System.Drawing.Drawing2D;

namespace SetupKey;

/// <summary>
/// The animation "peek" of a Be Right Back key: the figure stands facing you while you are here, turns and walks off the key when you
/// go, and then leans in around the edge of the key itself until you are back. It keeps its size all the way. "roll" does it in a
/// wheelchair, see Roll.cs.
/// </summary>
internal static class Peek
{
    /// <summary>Seconds to go, and to come back.</summary>
    public const double Going = 2.7, Coming = 2.2;
    /// <summary>Milliseconds between two pictures: a walk needs more of them than a color that changes.</summary>
    public const int Step = 50;
    // Where on the way (0 = standing here, 1 = peeking) the figure has turned, is off the key, and starts to peek.
    private const double Turned = .13, Gone = .72, Back = .82;
    private const float Middle = 72, Off = 172, Limb = 5.85f;

    private static float Ease(double v) { v = Math.Clamp(v, 0, 1); return (float)(v * v * (3 - 2 * v)); }

    /// <summary>How far along it is, <paramref name="t"/> seconds after it left <paramref name="from"/>.</summary>
    public static double Place(double from, bool going, double t) => Math.Clamp(from + (going ? t / Going : -t / Coming), 0, 1);

    /// <summary>How far it leans in while you are away: every few seconds it ducks back for a moment.</summary>
    public static double Lean(double seconds)
    {
        double c = seconds % 9;
        return 1 - Ease((c - 5) / .45) + Ease((c - 6.1) / .7) - .2 * (Ease((c - 2.4) / .4) - Ease((c - 3.6) / .4));
    }

    /// <param name="place">0 = standing here, 1 = away.</param>
    /// <param name="going">Walks away; otherwise it comes back.</param>
    /// <param name="away">Seconds since it started to peek.</param>
    /// <param name="wheels">In a wheelchair.</param>
    public static void Draw(Graphics g, Look look, double place, bool going, double away, bool wheels = false)
    {
        float orange = Ease((place - Turned) / (Gone - Turned));
        var ink = Color.White;
        void Layer(bool on, float alpha)
        {
            if (alpha <= 0) return;
            using var b = new Bitmap(144, 144, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var layer = Graphics.FromImage(b)) ink = Away.Back(layer, 144, on, look);
            using var att = new System.Drawing.Imaging.ImageAttributes();
            att.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha });
            g.DrawImage(b, new Rectangle(0, 0, 144, 144), 0, 0, 144, 144, GraphicsUnit.Pixel, att);
        }
        if (orange < 1) Layer(false, 1);
        Layer(true, orange);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (wheels) { Roll.Layer(g, ink, (layer, p, f) => Rolling(layer, p, f, place, going, away)); return; }
        using var pen = new Pen(ink, Limb) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(ink);

        if (place < Turned)
        {
            // Narrow halfway: from the front to the side.
            double turn = place / Turned;
            Squeeze(g, Math.Max(.3f, (float)Math.Abs(1 - 2 * turn)), going ? 1 : -1, () => { if (turn < .5) Front(g, pen, fill); else Side(g, pen, fill, 0, 0); });
        }
        else if (place < Gone)
        {
            double walk = (place - Turned) / (Gone - Turned);
            float x = Middle + (Off - Middle) * (float)walk, step = (float)Math.Min(1, Math.Min(walk, 1) * 8);
            var state = g.Save();
            g.TranslateTransform(x, 0);
            if (!going) g.ScaleTransform(-1, 1);
            Side(g, pen, fill, (x - Middle) / 56 * 2 * Math.PI, step);
            g.Restore(state);
        }
        else if (place > Back) Lean(g, pen, fill, Ease((place - Back) / (1 - Back)) * (place >= 1 ? (float)Lean(away) : 1));
    }

    private static void Rolling(Graphics g, Pen pen, Brush fill, double place, bool going, double away)
    {
        const float all = Off + 6 - Middle; // the chair is wider than someone walking
        if (place < Turned)
        {
            // Reaches back for the first push; coming back it turns around, narrow halfway.
            float v = Ease(place / Turned);
            if (going) { g.TranslateTransform(Middle, 0); Roll.Side(g, pen, fill, 0, 1 - v); }
            else Squeeze(g, Math.Max(.3f, Math.Abs(1 - 2 * v)), v < .5 ? 1 : -1, () => Roll.Side(g, pen, fill, all, 1));
        }
        else if (place < Gone)
        {
            float gone = all * (float)((place - Turned) / (Gone - Turned));
            g.TranslateTransform(Middle + gone, 0);
            if (!going) g.ScaleTransform(-1, 1);
            Roll.Side(g, pen, fill, going ? gone : all - gone, going ? 0 : 1 - Ease(gone / 15));
        }
        else if (place > Back)
        {
            // Rolls in halfway and bends forward to look.
            float h = Ease((place - Back) / (1 - Back)) * (place >= 1 ? (float)Lean(away) : 1), x = Off + 6 - 44 * h;
            if (h <= 0) return;
            g.TranslateTransform(x, 0);
            g.ScaleTransform(-1, 1);
            Roll.Side(g, pen, fill, 44 * h, 1, 10 * Ease((h - .4) / .6));
        }
    }

    private static void Squeeze(Graphics g, float wide, int way, Action draw)
    {
        var state = g.Save();
        g.TranslateTransform(Middle, 0);
        g.ScaleTransform(wide * way, 1);
        draw();
        g.Restore(state);
    }

    private static void Head(Graphics g, Brush fill, float x, float y) => g.FillEllipse(fill, x - 6.4f, y - 6.4f, 12.8f, 12.8f);

    /// <summary>Facing you, around x = 0.</summary>
    private static void Front(Graphics g, Pen pen, Brush fill)
    {
        Head(g, fill, 0, 39.5f);
        using (var body = new GraphicsPath())
        {
            body.AddLines(new PointF[] { new(-7.5f, 53), new(7.5f, 53), new(5.5f, 76), new(-5.5f, 76) });
            body.CloseFigure();
            g.FillPath(fill, body); g.DrawPath(pen, body);
        }
        foreach (int s in new[] { -1, 1 })
        {
            g.DrawLines(pen, new PointF[] { new(s * 8.5f, 53), new(s * 14.5f, 64), new(s * 15.5f, 76) });
            g.DrawLine(pen, s * 5.5f, 76, s * 6.5f, 101.5f);
        }
    }

    /// <summary>From the side, walking to the right, around x = 0.</summary>
    private static void Side(Graphics g, Pen pen, Brush fill, double phase, float step)
    {
        float up = -2.2f * step * (float)Math.Abs(Math.Cos(phase));
        PointF hip = new(-1, 75 + up), neck = new(2.5f, 53 + up);
        PointF Along(PointF from, double angle, float length) => new(from.X + length * (float)Math.Sin(angle), from.Y + length * (float)Math.Cos(angle));
        foreach (double half in new[] { 0, Math.PI })
        {
            double s = Math.Sin(phase + half), thigh = .56 * s * step + (half == 0 ? .07 : -.07), bend = step * (.1 + .85 * Math.Max(0, Math.Cos(phase + half)));
            var knee = Along(hip, thigh, 13.5f);
            g.DrawLines(pen, new[] { hip, knee, Along(knee, thigh - bend, 13.5f) });
            double arm = -.62 * s * step;
            var elbow = Along(neck, arm, 11);
            g.DrawLines(pen, new[] { neck, elbow, Along(elbow, arm + .25 + .45 * step, 10.5f) });
        }
        using (var body = new Pen(pen.Color, 9) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(body, hip, neck);
        Head(g, fill, 5, 39.5f + up);
    }

    /// <summary>The same figure leans in from behind the right edge of the key, its feet stay behind it. 0 = nothing to see.</summary>
    private static void Lean(Graphics g, Pen pen, Brush fill, float h)
    {
        if (h <= 0) return;
        float turn = -22 * h, feet = 175 - 20 * h;
        var state = g.Save();
        g.TranslateTransform(feet, 101.5f);
        g.RotateTransform(turn);
        g.TranslateTransform(0, -101.5f);
        Head(g, fill, 0, 39.5f);
        using (var body = new GraphicsPath())
        {
            body.AddLines(new PointF[] { new(-7.5f, 53), new(7.5f, 53), new(5.5f, 76), new(-5.5f, 76) });
            body.CloseFigure();
            g.FillPath(fill, body); g.DrawPath(pen, body);
        }
        foreach (int s in new[] { -1, 1 }) g.DrawLine(pen, s * 5.5f, 76, s * 6.5f, 101.5f);
        // The arm on this side hangs straight down, whatever the body does.
        var shoulder = new[] { new PointF(-8.5f, 53) };
        using (var m = g.Transform) { m.TransformPoints(shoulder); g.Restore(state); state = g.Save(); using var back = g.Transform; back.Invert(); back.TransformPoints(shoulder); }
        var at = shoulder[0];
        g.DrawLines(pen, new PointF[] { at, new(at.X - 3.5f, at.Y + 11.5f), new(at.X - 2, at.Y + 22.5f) });
        g.Restore(state);
    }

    /// <summary>"--peeksheet file.png": the way there, the peeking and the way back, to look at without a Stream Deck; "--rollsheet" the same in a wheelchair.</summary>
    public static void Sheet(string file, bool wheels)
    {
        const int cols = 14, cell = 152;
        var looks = new[] { new Look(Look.Plain, null), Look.Border };
        using var sheet = new Bitmap(cols * cell, 6 * cell);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.Black);
        for (int i = 0; i < cols * 6; i++)
        {
            int row = i / cols, part = row % 3;
            double at = i % cols / (cols - 1.0);
            using var key = new Bitmap(144, 144);
            using (var k = Graphics.FromImage(key)) Draw(k, looks[row / 3], part == 0 ? at : part == 1 ? 1 : 1 - at, part != 2, part == 1 ? at * 8 : 0, wheels);
            g.DrawImage(key, i % cols * cell + 4, row * cell + 4, 144, 144);
        }
        sheet.Save(file);
    }
}
