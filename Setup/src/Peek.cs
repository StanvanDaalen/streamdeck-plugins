using System.Drawing;
using System.Drawing.Drawing2D;

namespace SetupKey;

/// <summary>
/// The animation "peek" of a Be Right Back key: the figure stands facing you while you are here, turns and walks off the key when you
/// go, and then looks around the sides and corners of the key, waving and all, until you are back. "roll" does it in a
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
        else if (place >= 1)
        {
            if (away < _seen) Seed = Random.Shared.Next(1, 100000); // gone again: another order
            _seen = away;
            Corner(g, pen, fill, away, 1);
        }
        else if (!going && place > Back) Corner(g, pen, fill, _seen, Ease((place - Back) / (1 - Back)));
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

    // ---------- around the corner ----------

    /// <summary>Seconds for one look around a corner, with the moment without anyone after it.</summary>
    internal const double Visit = 3.2;
    private const float Big = 1.3f;
    private enum Arms { Wave, Cheer, Search, Shrug, Beckon }

    // Where the hips are, and how far the figure is turned: the four sides and the four corners, clockwise from the top.
    private static readonly (float X, float Y, float Angle)[] Spots =
        { (72, 2, 180), (140, 6, -138), (141, 86, -62), (136, 140, -40), (72, 145, 0), (8, 140, 40), (3, 86, 62), (4, 6, 138) };

    /// <summary>Another order every time; the same number gives the same one.</summary>
    internal static int Seed = 1;
    private static double _seen;

    /// <summary>Which corner comes at this turn: all eight once in every round, never the same or the one beside it twice in a row.</summary>
    private static int SpotAt(int turn)
    {
        int last = 2, spot = 2; // it left on the right, so it does not start there
        for (int round = 0; round <= turn / 8; round++)
        {
            var random = new Random(Seed * 7919 + round);
            var left = Enumerable.Range(0, 8).ToList();
            for (int n = 0; n < 8; n++)
            {
                var far = left.Where(s => Math.Min(Math.Abs(s - last), 8 - Math.Abs(s - last)) > 1).ToList();
                if (far.Count == 0) far = left;
                spot = last = far[random.Next(far.Count)];
                left.Remove(spot);
                if (round * 8 + n == turn) return spot;
            }
        }
        return spot;
    }

    /// <summary>How far it is in sight: first only the head, then all the way with a little swing, and away again.</summary>
    private static float InSight(double s)
    {
        float head = .46f * Ease(s / .25), all = .54f * Ease((s - .75) / .28) + .07f * (Ease((s - .9) / .15) - Ease((s - 1.05) / .2));
        return Math.Max(0, (head + all) * (1 - Ease((s - 2.6) / .25)));
    }

    /// <param name="left">1, or less while it goes away because you are back.</param>
    private static void Corner(Graphics g, Pen pen, Brush fill, double away, float left)
    {
        int turn = (int)(away / Visit);
        double s = away - turn * Visit;
        float h = InSight(s) * left;
        if (h <= .01f) return;
        int spot = SpotAt(turn);
        var (x, y, angle) = Spots[spot];
        var arms = (Arms)((turn * 2 + Seed) % 5);
        bool mirror = x > 72 || x == 72 && turn % 2 == 0; // the waving arm is the one with the most room
        var state = g.Save();
        g.TranslateTransform(x, y);
        g.RotateTransform(angle + 3 * (float)Math.Sin(s * 5) * h);
        g.ScaleTransform(mirror ? -Big : Big, Big);
        g.TranslateTransform(0, -76 + 48 * (1 - h));
        double busy = Ease((s - .95) / .25), t = s - .95;
        float nod = arms == Arms.Search ? 2.4f * (float)(Math.Sin(t * 4) * busy) : 0;
        Head(g, fill, nod, 39.5f);
        using (var body = new GraphicsPath())
        {
            body.AddLines(new PointF[] { new(-7.5f, 53), new(7.5f, 53), new(5.5f, 76), new(-5.5f, 76) });
            body.CloseFigure();
            g.FillPath(fill, body); g.DrawPath(pen, body);
        }
        foreach (int side in new[] { -1, 1 }) g.DrawLine(pen, side * 5.5f, 76, side * 6.5f, 101.5f);
        // Both parts of an arm in degrees from straight down, outwards.
        void Arm(int side, double upper, double lower)
        {
            PointF from = new(side * 8.5f, 53);
            PointF Next(PointF p, double a, float length) => new(p.X + side * length * (float)Math.Sin(a * Math.PI / 180), p.Y + length * (float)Math.Cos(a * Math.PI / 180));
            var elbow = Next(from, upper, 12.5f);
            g.DrawLines(pen, new[] { from, elbow, Next(elbow, lower, 12) });
        }
        double To(double a, double b) => a + (b - a) * busy;
        double swing = Math.Sin(t * 13), slow = Math.Sin(t * 7);
        switch (arms)
        {
            case Arms.Wave: Arm(1, To(28, 112), To(8, 168 + 30 * swing)); Arm(-1, 28, 8); break;
            case Arms.Cheer: Arm(1, To(28, 128 + 14 * swing), To(8, 165 + 22 * swing)); Arm(-1, To(28, 128 - 14 * swing), To(8, 165 - 22 * swing)); break;
            case Arms.Search: Arm(1, To(28, 118), To(8, 236)); Arm(-1, To(28, 52), To(8, -48)); break; // a hand above the eyes, one on the hip
            case Arms.Shrug: Arm(1, To(28, 50 + 10 * slow), To(8, 122 + 14 * slow)); Arm(-1, To(28, 50 + 10 * slow), To(8, 122 + 14 * slow)); break;
            default: Arm(1, To(28, 82), To(8, 128 + 48 * slow)); Arm(-1, 28, 8); break; // come here
        }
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
