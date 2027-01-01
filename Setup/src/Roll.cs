using System.Drawing;
using System.Drawing.Drawing2D;

namespace SetupKey;

/// <summary>The figure of <see cref="Peek"/> in a wheelchair, for the animation "roll": it pushes itself off the key and
/// rolls back in halfway to look around the edge. Always from the side, that reads best. Everything is around x = 0, with the ground where the feet of the walking figure are.</summary>
internal static class Roll
{
    private const float Limb = 5.85f, Rim = 4, Radius = 17.5f, Ground = 101.5f, Axle = Ground - Radius;
    // One push: so many pixels with the hand on the rim, then so many to bring it back.
    private const float Push = 25, Reach = 15;
    private const double Behind = -1.8, OnTop = -1;
    private const int Sharp = 3;

    /// <summary>Draws on a layer of its own, larger and then smaller, so that a limb can keep a gap around it on any background.</summary>
    public static void Layer(Graphics g, Color ink, Action<Graphics, Pen, Brush> draw)
    {
        using var b = new Bitmap(144 * Sharp, 144 * Sharp, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var layer = Graphics.FromImage(b))
        using (var pen = Round(ink, Limb))
        using (var fill = new SolidBrush(ink))
        {
            layer.SmoothingMode = SmoothingMode.AntiAlias;
            layer.PixelOffsetMode = PixelOffsetMode.HighQuality;
            layer.ScaleTransform(Sharp, Sharp);
            draw(layer, pen, fill);
        }
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(b, new Rectangle(0, 0, 144, 144), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel);
    }

    private static Pen Round(Color c, float width) => new(c, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
    private static void Head(Graphics g, Brush fill, float x, float y) => g.FillEllipse(fill, x - 6.4f, y - 6.4f, 12.8f, 12.8f);

    /// <summary>A line with a gap around it, so that it stays apart from what is behind it.</summary>
    private static void Over(Graphics g, Pen pen, params PointF[] line)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var gap = Round(Color.Transparent, pen.Width + 4.5f)) g.DrawLines(gap, line);
        g.CompositingMode = CompositingMode.SourceOver;
        g.DrawLines(pen, line);
    }

    /// <summary>From the side, rolling to the right. <paramref name="way"/> = pixels rolled so far: wheel and hand go along with it.</summary>
    /// <param name="rest">1 = sits still with a hand on top of the wheel, 0 = pushes.</param>
    /// <param name="lean">How many pixels the body leans forward on top of that.</param>
    public static void Side(Graphics g, Pen pen, Brush fill, float way, float rest = 0, float lean = 0)
    {
        const float axle = -5;
        float at = way % (Push + Reach), back = at < Push ? 0 : (at - Push) / Reach;
        // Where the hand is on the rim, from behind the top to the front; on the way back it comes loose from it.
        double span = Push / Radius, hand = Behind + (at < Push ? at / Radius : span * (1 - back * back * (3 - 2 * back)));
        float loose = Radius + 5 * (float)Math.Sin(back * Math.PI), bow = 3.5f * (float)((hand - Behind) / span);
        hand += (OnTop - hand) * rest;
        bow += (1 - bow) * rest + lean;

        using (var rim = Round(pen.Color, Rim)) g.DrawEllipse(rim, axle - Radius + Rim / 2, Axle - Radius + Rim / 2, 2 * Radius - Rim, 2 * Radius - Rim);
        using (var spoke = Round(pen.Color, 1.7f))
            for (int i = 0; i < 3; i++)
            {
                double a = way / Radius + i * Math.PI / 3;
                float x = (Radius - Rim) * (float)Math.Cos(a), y = (Radius - Rim) * (float)Math.Sin(a);
                g.DrawLine(spoke, axle - x, Axle - y, axle + x, Axle + y);
            }
        g.FillEllipse(fill, axle - 3, Axle - 3, 6, 6);
        using (var frame = Round(pen.Color, 3.2f))
        {
            g.DrawEllipse(frame, 14.5f, Ground - 7.5f, 6, 6);                                            // the small wheel in front
            g.DrawLines(frame, new PointF[] { new(-13, 73), new(-14, 62), new(-17.5f, 61) });          // the back, with its handle
        }
        PointF hip = new(-6, 73), neck = new(-3 + bow, 53);
        Over(g, pen, hip, new(12, 73), new(17.5f, 88), new(23, 88));
        using (var body = Round(pen.Color, 9)) g.DrawLine(body, hip, neck);
        Head(g, fill, neck.X + 2.5f + lean * .25f, 39.5f + Math.Max(0, bow - 2) * .3f);

        var grip = new PointF(axle + loose * (float)Math.Cos(hand), Axle + loose * (float)Math.Sin(hand));
        Over(g, pen, neck, Elbow(neck, grip, 12.5f), grip);
    }

    /// <summary>The elbow between shoulder and hand: always out behind.</summary>
    private static PointF Elbow(PointF from, PointF to, float half)
    {
        float dx = to.X - from.X, dy = to.Y - from.Y, d = Math.Max(1, (float)Math.Sqrt(dx * dx + dy * dy)), side = (float)Math.Sqrt(Math.Max(0, half * half - d * d / 4));
        return new((from.X + to.X) / 2 - dy / d * side, (from.Y + to.Y) / 2 + dx / d * side);
    }
}
