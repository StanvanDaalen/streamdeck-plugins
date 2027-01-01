using System.Drawing;
using GameVolume;

namespace ScarlettSwitch;

/// <summary>The dial in the Bold look: two boxes, and the red goes from the one to the other. While you turn, the one in use grows over the whole dial.</summary>
internal static class Bold
{
    public sealed record Side(string Name, Bitmap? Logo, bool Headphones);

    /// <param name="turning">The volume instead of the two.</param>
    public static BoldModel Switch(Side left, Side right, bool headphones, int percent, bool muted, bool turning, Color red) => new()
    {
        Kind = BoldModel.Kinds.Free, Whole = true, Color = red,
        Draw = d =>
        {
            double e = d.To("turn", turning, 300), z = d.To("side", headphones ? 0.0 : 1, 320), v = d.To("volume", muted ? 0 : percent, 180), shown = d.To("number", percent, 180);
            double Go(double a, double b) => a + (b - a) * e;
            int act = headphones ? 0 : 1;
            foreach (int n in new[] { 1 - act, act })
            {
                bool on = n == act; double w = on ? Go(88, 188) : Math.Max(0, 88 - 100 * e), x = on ? n == 1 ? Go(106, 6) : 6 : n == 1 ? 194 - w : 6; if (w < 4) continue;
                double q = n == 1 ? z : 1 - z, r = Math.Min(14, w / 2), cx = on ? Go(n == 1 ? 150 : 50, 46) : x + w / 2, cy = on ? Go(42, 50) : 42; var side = n == 0 ? left : right;
                void Tile()
                {
                    d.A.Inside(x, 8, w, 84, () =>
                    {
                        d.A.Gradient(x, 8, w, 84, BoldArt.Mix(d.Ground(red, .24), BoldArt.Hex("#1B1D22"), q), BoldArt.Mix(d.Ground(red, .2), BoldArt.Hex("#15161A"), q));
                        if (e < .002) d.A.Rect(6 + 100 * z, 8, 88, 84, 0, d.Filled(red)); else if (on) d.A.Rect(x, 8, w * Go(1, v / 100), 84, 0, d.Filled(red));
                        d.A.Faded(.45 + .55 * q, () => Picture(d, side, cx, cy, .9 + .1 * q));
                        d.A.Faded(Math.Clamp(1 - e * 2.5, 0, 1) * (.6 + .4 * q), () => d.A.Fitted(cx, 80, 13, side.Name, 78, 1, 1));
                        if (on && e > .5) d.A.Faded(Math.Clamp(e * 2 - 1, 0, 1), () =>
                        {
                            d.A.Fitted(86, 36, 16, side.Name, 98);
                            d.Swap("word", muted + "", () => { if (muted) d.A.Text(86, 75, 30, "Mute", 600); else d.A.Number(86, 76, 36, $"{Math.Round(shown)}", "%"); }, up: true, w: 8);
                            d.A.Icon(muted ? Glyph.Muted : Glyph.Volume, 165, 59, 19);
                        });
                    });
                    using (var hole = BoldArt.Box(x, 8, w, 84, r)) { hole.AddRectangle(new RectangleF((float)x - 1, 7, (float)w + 2, 86)); d.A.Fill(hole, Color.Black); }
                    if (d.Rimmed) d.A.RectLine(x + 1.5, 9.5, Math.Max(0, w - 3), 81, Math.Max(0, r - 1.5), BoldArt.Mix(d.Tone == BoldDial.Tones.None ? BoldArt.Hex("#F2F3F5") : red, BoldArt.Hex("#3A3D46"), q), 3);
                }
                if (on) Tile(); else d.A.Faded(Math.Clamp(1 - e * 1.2, 0, 1), Tile);
            }
        },
    };

    private static void Picture(BoldDial d, Side s, double cx, double cy, double z)
    {
        if (s.Logo != null) d.A.Logo(s.Logo, cx, cy, 62 * z, 36 * z);
        else if (s.Headphones) d.A.Icon(Glyph.Headphones, cx - 19 * z, cy - 19 * z, 38 * z);
        else d.A.Icon(Glyph.Box, cx - 20 * z, cy - 20 * z, 40 * z);
    }
}
