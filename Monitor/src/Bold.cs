using System.Drawing;
using GameVolume;

namespace MonitorPlugin;

/// <summary>The Display dial in the Bold look: the sun, or the moon while it is dimmed for the evening.</summary>
internal static class Bold
{
    public static BoldModel Screen(int? percent, string label, bool hdr, bool evening, Color color) => percent is { } v
        ? new() { Color = color, Label = label, Key = "screen", Icon = evening ? Glyph.Moon : Glyph.Sun, IconKey = evening + "", Value = v, Unit = "%", Sub = hdr ? "HDR" : "", Fill = v / 100.0 }
        : new() { Color = BoldDial.Grey, Off = true, Label = label, Key = "screen", Icon = Glyph.Sun, Word = "–", Sub = hdr ? "HDR" : "" };
}
