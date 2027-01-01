using System.Drawing;
using GameVolume;

namespace HueControl;

/// <summary>The dials in the Bold look: a lamp that lights up, and the box fills in the color of the light.</summary>
internal static class Bold
{
    private static readonly string[] Rainbow = ["#C81E1E", "#D99B1F", "#3FAE3A", "#2D8FD0", "#5A35D8", "#C12AB0", "#C81E1E"], Whites = ["#FF9A3C", "#FFD9A8", "#FFFFFF", "#CFE2FF"];

    public static BoldModel Room(string name, string scene, string lamp, bool on, int percent, Color color) => new()
    {
        Color = on ? color : BoldDial.Grey, Off = !on, Key = "lamp", Label = name, Sub = on && scene != "On" ? scene : "", Value = on ? percent : 0, Zero = "Off", Unit = "%", Fill = on ? percent / 100.0 : 0,
        DrawIcon = (d, x, y, s) => d.Lamp(lamp, x + s / 2, y + s / 2 + .5, s * .62, on),
    };

    public static BoldModel Message(string name, string what, string lamp) => new()
    {
        Color = BoldDial.Grey, Off = true, Key = "lamp", Label = name, Word = what, DrawIcon = (d, x, y, s) => d.Lamp(lamp, x + s / 2, y + s / 2 + .5, s * .62, false),
    };

    public static BoldModel Slider(bool white, double? at, string state, bool on, Color color) => new()
    {
        Kind = BoldModel.Kinds.Free, Color = on ? color : BoldDial.Grey, Off = !on, Key = "slider",
        Draw = d =>
        {
            d.A.Text(16, 36, 16, white ? "White" : "Color", 600); d.Swap("state", state, () => d.A.Fitted(184, 36, 15, state, 110, on ? 1 : .6, 2), up: true, w: 8);
            d.A.Faded(.35 + .65 * d.To("on", on), () =>
            {
                using var bar = BoldArt.Box(16, 56, 168, 18, 9); using var fill = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(15, 56, 170, 18), Color.Black, Color.White, 0f);
                var stops = white ? Whites : Rainbow; int a = (int)Math.Round(255 * d.A.Alpha);
                fill.InterpolationColors = new(stops.Length) { Colors = stops.Select(c => Color.FromArgb(a, BoldArt.Hex(c))).ToArray(), Positions = stops.Select((_, i) => i / (stops.Length - 1f)).ToArray() };
                d.A.G.FillPath(fill, bar);
            });
            if (at is { } p && on) { double x = 27 + d.To("at", p, 160) * 146; d.A.CircleLine(x, 65, 11, Color.Black, 6.5, .47); d.A.CircleLine(x, 65, 11, Color.White, 4); }
        },
    };
}
