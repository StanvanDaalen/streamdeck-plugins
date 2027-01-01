using System.Drawing;
using GameVolume;

namespace ClipperControl;

/// <summary>The dial in the Bold look: the game with how much there is to clip, and the clips with a picture of each.</summary>
internal static class Bold
{
    public static BoldModel Status(Color k, string title, string line, string left, Bitmap? logo, double? filled, bool off) => new()
    {
        Kind = BoldModel.Kinds.Media, Color = off ? BoldDial.Grey : k, Off = off, Title = title, Below = line, Left = left, Playing = null, PictureKey = "status " + title, Fill = filled ?? 0,
        Picture = (d, x, y, s, r) =>
        {
            var c = off ? BoldDial.Grey : k; d.A.Rect(x, y, s, s, r, d.Deep(c));
            if (logo != null) d.A.Logo(logo, x + s / 2, y + s / 2, s * .8, s * .8, off ? .6 : 1); else d.A.Icon(Glyph.Camera, x + s * .22, y + s * .22, s * .56);
            d.Edge(x, y, s, r, c);
        },
    };

    public static BoldModel Browse(Color k, string name, Bitmap? picture, string line, int at, int count, string key) => new()
    {
        Kind = BoldModel.Kinds.Media, Color = k, Title = name, Below = line, Number = at, PictureKey = key + (picture != null), Dots = count > 1 ? (count, at) : null, Fill = count > 1 ? (at + 1.0) / count : null,
        Picture = (d, x, y, s, r) =>
        {
            d.Framed(picture, x, y, s, r, k);
            d.A.Circle(x + s / 2, y + s / 2, 13, Color.Black, .55); d.A.Path(FormattableString.Invariant($"M{x + s / 2 - 4} {y + s / 2 - 6.5}v13l10.5 -6.5z"), Color.White);
        },
    };

    /// <summary>How much of the end to keep.</summary>
    public static BoldModel Trim(Color k, IReadOnlyList<Bitmap?> moments, double part, int seconds) => new()
    {
        Kind = BoldModel.Kinds.Free, Color = k, Key = "trim",
        Draw = d =>
        {
            double w = d.To("keep", 176 * Math.Clamp(part, .05, 1), 160), x = 188 - w;
            d.A.Rect(12, 15, 176, 42, 7, BoldArt.Hex("#26282E"));
            for (int i = 0; i < moments.Count; i++) d.A.Image(moments[i], 12 + i * 44, 15, 44, 42, i == 0 || i == moments.Count - 1 ? 7 : 0);
            d.A.Rect(12, 15, 176 - w, 42, 7, Color.Black, .7);
            d.A.RectLine(x + 1.3, 16.3, w - 2.6, 39.4, 6, Color.White, 2.6);
            d.A.Text(16, 79, 14, "Keep the last", 600, 0, .85);
            d.A.Number(184, 81, 24, seconds < 60 ? $"{seconds}" : $"{seconds / 60}:{seconds % 60:00}", seconds < 60 ? " s" : "", 2);
        },
    };
}
