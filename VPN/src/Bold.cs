using System.Drawing;
using GameVolume;

namespace VpnControl;

/// <summary>The dial in the Bold look: the flag large, and the box is green when that country is on.</summary>
internal static class Bold
{
    public static BoldModel Dial(string name, string code, Bitmap? flag, Look look, string text, int at, int count)
    {
        var k = look switch { Look.On => BoldArt.Hex("#2EBD74"), Look.Busy => BoldArt.Hex("#E0A030"), Look.Error => BoldDial.Red, _ => BoldDial.Grey };
        return new()
        {
            Kind = BoldModel.Kinds.Media, Color = k, Title = name, Below = text.Length > 0 ? text : look switch { Look.On => "Connected", Look.Busy => "Connecting…", _ => "Off" }, Number = at, PictureKey = code + (flag != null), Dots = (count, at), Fill = look == Look.On ? 1 : 0,
            Picture = (d, x, y, s, r) =>
            {
                if (flag != null) { double w = s * flag.Width / flag.Height; using var shape = BoldArt.Box(x, y, s, s, r); d.A.Image(flag, x, y, s, s, r); } else { d.A.Rect(x, y, s, s, r, d.Deep(k)); d.A.Text(x + s / 2, y + s * .62, 24, code, 600, 1); }
                d.Edge(x, y, s, r, k);
            },
        };
    }
}
