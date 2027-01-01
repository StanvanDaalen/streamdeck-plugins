using System.Drawing;
using GameVolume;

namespace PS5Plugin;

/// <summary>The dial in the Bold look: the controller, its light on while the console is, and the box fills with the volume.</summary>
internal static class Bold
{
    public static BoldModel Dial(string name, Color color, bool on, bool discord, int? volume, bool muted, string? message, string off, Bitmap? own) => new()
    {
        Kind = BoldModel.Kinds.Free, Color = on || discord ? color : BoldArt.Mix(color, BoldArt.Hex("#14161B"), .42), Fill = on || discord ? muted ? 0 : (volume ?? 0) / 100.0 : null, Key = "ps",
        Draw = d =>
        {
            d.Swap("picture", discord + "", () =>
            {
                if (discord) d.A.Icon(Glyph.Headphones, 25, 31, 38);
                else if (own != null) d.A.Logo(own, 44, 50, 54, 54, on ? 1 : .55);
                else Pad.Draw(d, 44, 50, 54, d.To("lit", on, 450), d.To("light", on ? muted ? .35 : 1 : 0, 450));
            }, pop: (44, 50));
            d.Swap("name", discord ? "Discord" : name, () => d.A.Fitted(80, 34, 16, discord ? "Discord" : name, 104, on || discord ? 1 : .75), up: true, w: 8);
            double v = d.To("volume", volume ?? 0, 220);
            d.Swap("state", $"{on || discord}{muted}{message}{volume == null}", () =>
            {
                if (message != null) { d.A.Fitted(80, 68, 20, message, 104); return; }
                if (!on && !discord) { d.A.Text(80, 70, 26, off, 600, 0, .85); return; }
                if (muted) d.A.Text(80, 76, 30, "Mute", 600); else if (volume == null) d.A.Text(80, 76, 32, "–", 600); else d.A.Number(80, 78, 37, $"{Math.Round(v)}", "%");
                d.A.Icon(muted ? Glyph.Muted : Glyph.Volume, 166, 62, 18);
            }, up: true, w: 10);
        },
    };
}
