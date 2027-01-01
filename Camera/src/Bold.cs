using System.Drawing;
using System.Globalization;
using GameVolume;

namespace CameraControl;

/// <summary>The dials in the Bold look: a small camera that turns along, in the room from above, from the side, or what it sees.</summary>
internal static class Bold
{
    private const double Room = 44, Nod = 14; // how the camera stands: it looks a little down at you

    private static Color Of(bool away, bool tracking) => away ? Art.Away : tracking ? Art.On : Art.Accent;

    public static BoldModel Closed(bool asleep) => new()
    {
        Kind = BoldModel.Kinds.Media, Color = BoldDial.Grey, Off = true, Title = asleep ? "Asleep" : "No camera", Below = asleep ? "Lift the lens" : "Not connected", PictureKey = "none", Picture = BoldDial.Tile(Glyph.Camera, BoldDial.Grey),
    };

    public static BoldModel Camera(Pose p, string axis, bool away, bool zooming, (double Pan, double Tilt)? you = null)
    {
        bool tracking = p.Mode == Device.Tracking; double zoom = Math.Max(1, p.Zoom / 100.0); string what = zooming || axis == "zoom" ? "zoom" : axis; var k = Of(away, tracking);
        string label = what == "zoom" ? "Zoom" : tracking && !away ? "Following" : what == "pan" ? "Horizontal" : "Vertical";
        double turned = what == "pan" ? p.Pan : p.Tilt;
        string value = what == "zoom" ? zoom.ToString("0.0", CultureInfo.InvariantCulture) : Math.Abs(Math.Round(turned)).ToString(CultureInfo.InvariantCulture), unit = what == "zoom" ? "×" : "°";
        return new()
        {
            Kind = BoldModel.Kinds.Free, Color = k, Key = "camera", Fill = what == "zoom" ? (zoom - 1) / 3 : null,
            Draw = d =>
            {
                double pan = d.To("pan", p.Pan, 380), nod = Nod - d.To("tilt", p.Tilt, away ? 600 : 300), low = Math.Pow(Math.Max(0, Math.Sin(nod * Math.PI / 180)), 3), z = d.To("zoom", zoom, 220), down = d.To("down", away, 600); var light = BoldArt.Mix(k, Color.White, .6);
                // You: with AI tracking the camera looks where you are, so you go along with the beam; else you stay where it saw you last.
                double youPan = d.To("youPan", tracking ? p.Pan : you?.Pan ?? -19, 380), youTilt = d.To("youTilt", tracking ? p.Tilt : you?.Tilt ?? 0, 300); var deep = d.Deep(k);
                d.A.Rect(16, 18, 64, 64, 8, deep);
                d.A.Inside(16, 18, 64, 64, () => d.Swap("axis", what, () =>
                {
                    if (what == "pan") { Looking(d.A, 48, 50, 90 + Room + pan, 29, 11, 24, 90 + Room + youPan, away, light, deep, 0, 360, 24 - 7.5 * down); Above(d.A, 90 + Room + pan, 48, 50, .074, down); }
                    else if (what == "tilt") { Looking(d.A, 38, 50, nod, 20, 12 + 5.5 * low, 24, Nod - youTilt, away, light, deep, -90, 90); Link(d.A, 62, nod, 38, 55.5, .43); }
                    else Sees(d.A, z, light);
                }, pop: (48, 50)));
                d.Edge(16, 18, 64, 8, k);
                d.Swap("label", label, () => d.A.Text(90, 35, 16, label, 600), up: true, w: 8);
                d.A.Number(89, 76, 38, value, unit);
            },
        };
    }

    private static PointF At(double x, double y, double r, double angle) => new((float)(x + r * Math.Cos(angle * Math.PI / 180)), (float)(y + r * Math.Sin(angle * Math.PI / 180)));

    /// <summary>Where it can go (a thin line), what it sees now (the beam), and you: white as soon as you are in it.</summary>
    private static void Looking(BoldArt a, double x, double y, double to, double wide, double r0, double r1, double you, bool away, Color light, Color deep, double from, double until, double reach = 0)
    {
        if (reach == 0) reach = r1; // from above, a camera that looks down sees only what is right in front of it
        using (var rail = new System.Drawing.Drawing2D.GraphicsPath()) { rail.AddArc((float)(x - r1), (float)(y - r1), (float)(2 * r1), (float)(2 * r1), (float)from, (float)(until - from)); a.Line(rail, light, 1.4, .3); }
        using (var beam = new System.Drawing.Drawing2D.GraphicsPath())
        {
            beam.AddArc((float)(x - reach), (float)(y - reach), (float)(2 * reach), (float)(2 * reach), (float)(to - wide), (float)(2 * wide));
            beam.AddArc((float)(x - r0), (float)(y - r0), (float)(2 * r0), (float)(2 * r0), (float)(to + wide), (float)(-2 * wide)); beam.CloseFigure();
            // bright at the lens, and softer further away
            using var circle = new System.Drawing.Drawing2D.GraphicsPath(); circle.AddEllipse((float)(x - r1 - .5), (float)(y - r1 - .5), (float)(2 * r1 + 1), (float)(2 * r1 + 1));
            Color Lit(double o) => Color.FromArgb((int)Math.Round(255 * o * a.Alpha), light);
            using var fade = new System.Drawing.Drawing2D.PathGradientBrush(circle) { CenterPoint = new((float)x, (float)y), InterpolationColors = new(3) { Colors = [Lit(.18), Lit(away ? .5 : .85), Lit(away ? .5 : .85)], Positions = [0, (float)(1 - r0 / r1), 1] } };
            a.G.FillPath(fade, beam);
        }
        using (var edge = new System.Drawing.Drawing2D.GraphicsPath()) { edge.AddArc((float)(x - reach), (float)(y - reach), (float)(2 * reach), (float)(2 * reach), (float)(to - wide), (float)(2 * wide)); a.Line(edge, light, 2.6); }
        double off = Math.Abs(((you - to) % 360 + 540) % 360 - 180), seen = away ? 0 : Math.Clamp((wide + 2 - off) / 8, 0, 1); var p = At(x, y, r1, you);
        a.At(p.X, p.Y, 1, () =>
        {
            const string body = "M-5.2 5.8a5.2 5.2 0 0 1 10.4 0z";
            a.Circle(0, -3.2, 5.6, deep); a.Path(body, deep, 5); a.Path(body, deep);
            var c = BoldArt.Mix(Color.White, BoldArt.Mix(light, deep, .55), seen); a.Circle(0, -3.2, 3.1, c); a.Path(body, c);
        });
    }

    private static void Sees(BoldArt a, double zoom, Color light)
    {
        double s = Math.Pow(zoom, .52); a.Rect(23, 29, 50, 42, 4, light, .2);
        a.Inside(23, 29, 50, 42, () => a.At(48, 51 + 1.5 * s * (zoom - 1) / 3, s * .86, () => { a.Circle(0, -7, 7, Color.White); a.Path("M-13.5 18a13.5 13.5 0 0 1 27 0v16h-27z", Color.White); }));
        a.Path("M21 36v-5a4 4 0 0 1 4 -4h6M65 27h6a4 4 0 0 1 4 4v5M75 64v5a4 4 0 0 1 -4 4h-6M31 73h-6a4 4 0 0 1 -4 -4v-5", light, 2.4f);
    }

    /// <summary>The camera from above, measured from a picture of its top (0,0 is where it turns, its front is to the right). The clamp and the
    /// round foot stay as they stand; the head, with the grille of the microphones, and the motor turn. The head is not centered, and the lens does not stick out.</summary>
    private static void Above(BoldArt a, double to, double x, double y, double z, double down)
    {
        var (clamp, foot, grille) = (BoldArt.Hex("#6B6B6B"), BoldArt.Hex("#A8A8A8"), BoldArt.Hex("#A2A2A2"));
        void Part(BoldArt l, double x0, double x1, double y0, double y1, double r, Color c, bool cut = false)
        {
            if (cut) { using var g = BoldArt.Box(x0, y0, x1 - x0, y1 - y0, r); l.Hole(g, 44); } else l.Rect(x0, y0, x1 - x0, y1 - y0, r, c);
        }
        // Grey is white that lets through what is behind it, as in the other pictures.
        static Color See(Color c) => Color.FromArgb(c.R, Color.White);
        a.Layer(x - 20, y - 20, 40, 40, l =>
        {
            l.At(x, y, z, () => { Part(l, -129, 117, -115, 115, 10, See(clamp)); l.Hole(0, 0, 112); l.Circle(0, 0, 94, See(foot)); }, 90 + Room);
            l.At(x, y, z, () =>
            {
                Part(l, -67, 69, -125, 205, 20, White, true); Part(l, -63, 67, -182, -145, 12, White, true);
                Part(l, -63, 67, -182, -145, 12, White); Part(l, -67, 69, -125, 205, 20, White);
                double back = -50 + 60 * down; // looking down its top turns to the front, and you see its back
                using (var g = BoldArt.Box(back, -62, 52 - back, 203, 16)) l.Hole(g, 0);
                Part(l, back, 52, -62, 141, 16, See(grille));
            }, to);
        });
    }

    // ---------- the camera itself, seen from any side: a foot, an arm with a motor, and a head with two eyes ----------

    private static readonly Color White = Color.White;
    private static void Link(BoldArt a, double turn, double nod, double x, double y, double z)
    {
        double t = turn * Math.PI / 180, n = nod * Math.PI / 180;
        (double X, double Y, double Z) Turn((double X, double Y, double Z) p) => (72 + (p.X * Math.Cos(t) + p.Z * Math.Sin(t)) * 1.04, 60 + p.Y * 1.04, p.Z * Math.Cos(t) - p.X * Math.Sin(t));
        (double X, double Y, double Z) Head(double px, double py, double pz) => Turn((px, py * Math.Cos(n) + pz * Math.Sin(n), pz * Math.Cos(n) - py * Math.Sin(n)));
        IEnumerable<(double C, double S)> Round(double r, int count = 20) => Enumerable.Range(0, count).Select(i => (r * Math.Cos(i * 2 * Math.PI / count), r * Math.Sin(i * 2 * Math.PI / count)));
        IEnumerable<(double X, double Y, double Z)> Plate(double hw, double hh, double r, double pz)
        {
            foreach (var (sx, sy, a0) in new[] { (1, 1, 0), (-1, 1, 90), (-1, -1, 180), (1, -1, 270) })
                for (int q = 0; q <= 90; q += 18) { double h = (a0 + q) * Math.PI / 180; yield return Head(sx * (hw - r) + r * Math.Cos(h) - 2, sy * (hh - r) + r * Math.Sin(h), pz); }
        }
        static string Line(IEnumerable<(double X, double Y)> p) => "M" + string.Join("L", p.Select(q => FormattableString.Invariant($"{q.X:0.0} {q.Y:0.0}")));
        static string Around(IEnumerable<(double X, double Y, double Z)> points)
        {
            var p = points.Select(q => (q.X, q.Y)).OrderBy(q => q.X).ThenBy(q => q.Y).ToList(); var hull = new List<(double X, double Y)>();
            foreach (var half in new[] { p, Enumerable.Reverse(p).ToList() })
            {
                int start = hull.Count;
                foreach (var q in half)
                {
                    while (hull.Count - start > 1 && (hull[^1].X - hull[^2].X) * (q.Y - hull[^2].Y) - (hull[^1].Y - hull[^2].Y) * (q.X - hull[^2].X) <= 0) hull.RemoveAt(hull.Count - 1);
                    hull.Add(q);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return Line(hull) + "Z";
        }
        var motor = Round(7.5).SelectMany(q => new[] { Turn((21.5, q.C, q.S)), Turn((26.5, q.C, q.S)) }).ToList();
        var arm = new[] { (22.5, 5.0, 3.0), (22.5, 5, -3), (27, 5, 3), (27, 5, -3), (14, 19.5, 3), (14, 19.5, -3), (8.5, 19.5, 3), (8.5, 19.5, -3) }.Select(Turn).ToList();
        string head = Around(Plate(20.5, 9.5, 8.5, 7).Concat(Plate(21.5, 10.5, 9.5, 4)).Concat(Plate(21.5, 10.5, 9.5, -4)).Concat(Plate(20.5, 9.5, 8.5, -7))), one = Around(arm), two = Around(motor);
        string Eye(double ex, double r) => Line(Round(r).Select(q => { var h = Head(ex + q.C, q.S, 7); return (h.X, h.Y); })) + "Z";
        double front = Math.Cos(t) * Math.Cos(n);
        // Everything gets an edge cut out of what is behind it, so it stays readable when it is small.
        void Cut(BoldArt l, string path) { using var g = (System.Drawing.Drawing2D.GraphicsPath)SvgPath.Of(path).Clone(); l.Hole(g, 5); }
        void Gap(BoldArt l, string path) { using var g = (System.Drawing.Drawing2D.GraphicsPath)SvgPath.Of(path).Clone(); l.Hole(g, 0); }
        a.Layer(x - 36 * z - 4, y - 38 * z - 4, 72 * z + 8, 72 * z + 8, l => l.At(x - 72 * z, y - 74 * z, z, () =>
        {
            void Foot() { l.Path("M61.5 77.5H82.5L87 82V83.8H57V82Z", White); l.Path("M57 85.6H87V91a3 3 0 0 1 -3 3H60a3 3 0 0 1 -3 -3Z", White); l.Rect(55, 95.8, 34, 4, 1.5, White); }
            void Arm() { Cut(l, one); Cut(l, two); l.Path(one, White); l.Path(two, White); }
            void Front()
            {
                Cut(l, head); l.Path(head, White);
                if (front > .2) { Gap(l, Eye(-12.3, 7.4)); l.Path(Eye(-12.3, 3.3), White); using var ring = (System.Drawing.Drawing2D.GraphicsPath)SvgPath.Of(Eye(8.5, 5)).Clone(); l.HoleLine(ring, 2); }
                else if (front < -.3) { var p = Head(-9, 0, -7); var q = Head(5, 0, -7); using var slot = (System.Drawing.Drawing2D.GraphicsPath)SvgPath.Of(Line([(p.X, p.Y), (q.X, q.Y)])).Clone(); l.HoleLine(slot, 2.6f); }
            }
            foreach (var (_, part) in new (double Z, Action Draw)[] { (.01, Foot), (motor.Average(q => q.Z), Arm), (0, Front) }.OrderBy(q => q.Z)) part();
        }));
    }

    /// <summary>The Setups dial while the camera looks away and was not in a setup before.</summary>
    public static BoldModel LookingAway() => new()
    {
        Kind = BoldModel.Kinds.Media, Color = Art.Away, Title = "Camera", Below = "Looking away", PictureKey = "away",
        Picture = (d, x, y, size, r) => { d.A.Rect(x, y, size, size, r, d.Deep(Art.Away)); d.A.At(x - 12, y - 23, 1, () => Link(d.A, 62, 79, 44, 55.5, .5)); d.Edge(x, y, size, r, Art.Away); },
    };

    /// <summary>The Setups dial while the camera follows you without a setup: what it does, and no name of a setup that is not in use.</summary>
    public static BoldModel Following(int count, string? zoom) => new()
    {
        Kind = BoldModel.Kinds.Media, Color = Art.On, Title = "Following", Below = zoom ?? "No scene", Number = -1, PictureKey = "following", Dots = (count, -1),
        Picture = (d, x, y, size, r) => { var deep = d.Deep(Art.On); d.A.Rect(x, y, size, size, r, deep); d.A.At(x - 16, y - 18, 1, () => Sees(d.A, 1, BoldArt.Mix(Art.On, Color.White, .6))); d.Edge(x, y, size, r, Art.On); },
    };

    /// <param name="film">The picture of its icon at this moment.</param>
    public static BoldModel Setup(Setup s, int at, int count, bool active, bool away, bool tracking, string note, Func<string?> film, Glyph icon, Bitmap? photo, long until)
    {
        var k = !active ? BoldDial.Grey : away ? Art.Away : Art.Silver; // silver, as the keys of the setups
        return new()
        {
            Kind = BoldModel.Kinds.Media, Color = k, Off = !active, Title = s.Name, Below = note, Number = at, PictureKey = s.Id, Dots = (count, at), Until = until,
            Picture = (d, x, y, size, r) =>
            {
                if (photo != null) { d.Framed(photo, x, y, size, r, k); return; }
                d.A.Rect(x, y, size, size, r, d.Deep(k));
                if (film() is { } png && BoldArt.Load("data:image/png;base64," + png) is { } p) d.A.Inside(x + 2, y + 2, size - 4, size - 4, () => d.A.Image(p, x - size / 7, y - size / 7, size * 9 / 7, size * 9 / 7)); else d.A.Icon(icon, x + size * .22, y + size * .22, size * .56);
                d.Edge(x, y, size, r, k);
            },
        };
    }
}
