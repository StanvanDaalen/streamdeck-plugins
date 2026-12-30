using System.Globalization;

namespace F1;

/// <summary>
/// The short movements of the keys' icons after a press. <paramref name="T"/> is the time since the press in
/// seconds; a key at rest has <see cref="Rest"/>, where every movement has ended and draws the plain icon.
/// The icons are drawn in a box of 24×24, so the middle is (12,12).
/// </summary>
public readonly record struct Motion(double T)
{
    /// <summary>No movement: what a key shows all the time except right after a press.</summary>
    public static readonly Motion Rest = new(double.PositiveInfinity);
    /// <summary>Every movement is over by now, so the key can stop sending pictures.</summary>
    public const double Seconds = 1.0;

    /// <summary>One moment in a movement: share of its duration, shift, turn (degrees), size, slant (degrees), opacity.</summary>
    private readonly record struct Pose(double At, double X = 0, double Y = 0, double Turn = 0, double Sx = 1, double Sy = 1, double Skew = 0, double Opacity = 1);

    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static double Ease(double x) => x * x * (3 - 2 * x);

    private string Play(string art, double seconds, double delay, double ox, double oy, params Pose[] poses)
    {
        double at = (T - delay) / seconds;
        if (!(at < 1)) return art;
        at = Math.Max(0, at);
        int i = 0;
        while (i < poses.Length - 2 && at > poses[i + 1].At) i++;
        Pose a = poses[i], b = poses[i + 1];
        double f = Ease(Math.Clamp((at - a.At) / (b.At - a.At), 0, 1));
        double L(double p, double q) => p + (q - p) * f;
        return $"<g opacity='{N(L(a.Opacity, b.Opacity))}' transform='translate({N(L(a.X, b.X) + ox)} {N(L(a.Y, b.Y) + oy)}) rotate({N(L(a.Turn, b.Turn))}) " +
               $"skewY({N(L(a.Skew, b.Skew))}) scale({N(L(a.Sx, b.Sx))} {N(L(a.Sy, b.Sy))}) translate({N(-ox)} {N(-oy)})'>{art}</g>";
    }

    /// <summary>A flag that waves on its pole.</summary>
    public string Wave(string art) => Play(art, 1, 0, 5, 9, new(0), new(.2, Skew: -13, Sx: .9), new(.45, Skew: 11), new(.7, Skew: -6, Sx: .96), new(1));
    /// <summary>Once round, clockwise.</summary>
    public string Round(string art, double seconds = .75, double ox = 12, double oy = 12) => Play(art, seconds, 0, ox, oy, new(0), new(1, Turn: 360));
    /// <summary>Once round, back in time.</summary>
    public string RoundBack(string art) => Play(art, .7, 0, 12, 12, new(0), new(1, Turn: -360));
    /// <summary>A button that is pushed in.</summary>
    public string Push(string art) => Play(art, .35, 0, 12, 12, new(0), new(.4, Y: 1.6), new(1));
    /// <summary>Waves that go out twice.</summary>
    public string Send(string art) => Play(art, .9, 0, 12, 12, new(0, Sx: .35, Sy: .35, Opacity: 0), new(.49), new(.5, Sx: .35, Sy: .35, Opacity: 0), new(1));
    /// <summary>Larger for a moment.</summary>
    public string Grow(string art, double to = 1.22) => Play(art, .55, 0, 12, 12, new(0), new(.4, Sx: to, Sy: to), new(1));
    /// <summary>Falls into place from above.</summary>
    public string Drop(string art) => Play(art, .45, 0, 12, 12, new(0, Y: -5, Opacity: 0), new(.6, Y: 1.5), new(1));
    /// <summary>Flies off to the top right and comes back from the bottom left.</summary>
    public string Fly(string art) => Play(art, .8, 0, 12, 12, new(0), new(.45, X: 24, Y: -24, Opacity: 0), new(.46, X: -20, Y: 20, Opacity: 0), new(1));
    /// <summary>Small to full size with a little too much in between (pause and play).</summary>
    public string Pop(string art) => Play(art, .4, 0, 12, 12, new(0, Sx: .5, Sy: .5, Opacity: .3), new(.65, Sx: 1.1, Sy: 1.1), new(1));
    /// <summary>Slides in from the right, one row after the other (key units, not icon units).</summary>
    public string Row(string art, int row) => Play(art, .4, row * .08, 0, 0, new(0, X: 26, Opacity: 0), new(1));
    /// <summary>The whole picture moves in from the right (the next Grand Prix).</summary>
    public string Slide(string art) => Play(art, .4, 0, 0, 0, new(0, X: 50, Opacity: 0), new(1));
    /// <summary>The whole key gives way for a moment (key units).</summary>
    public string Hit(string art) => Play(art, .3, 0, 72, 72, new(0), new(.35, Sx: .92, Sy: .92), new(1));

    /// <summary>Someone new: comes up from below, a little too large, and stays (around their own place).</summary>
    public string Arrive(string art, double x) => Play(art, .7, .1, x, 27, new(0, Y: 16, Sx: .3, Sy: .3, Opacity: 0), new(.45, Y: -4, Sx: 1.35, Sy: 1.35), new(.75, Y: 1, Sx: .92, Sy: .92), new(1));
    /// <summary>A jump, one after the other.</summary>
    public string Hop(string art, int row) => Play(art, .5, row * .12, 0, 0, new(0), new(.4, Y: -9), new(.75, Y: 1.5), new(1));
    /// <summary>Larger for a moment around a point of its own.</summary>
    public string Swell(string art, double x, double y) => Play(art, .5, 0, x, y, new(0), new(.35, Sx: 1.3, Sy: 1.3), new(1));

    /// <summary>Lamps that fade down and up again, for as long as the key says (seconds since the change).</summary>
    public static double Blink(double since, double shift = 0) =>
        since < BlinkSeconds ? .675 + .325 * Math.Cos((since + shift) / 1.4 * 2 * Math.PI) : 1;
    /// <summary>Three times down and up, then the lamps stay on.</summary>
    public const double BlinkSeconds = 4.2;
}
