using System.Drawing;
using GameVolume;

namespace F1;

/// <summary>The dials in the Bold look.</summary>
internal sealed partial class Plugin
{
    /// <summary>MultiViewer is not open: every dial shows the same, and a press opens it. What you turn meanwhile is still shown.</summary>
    private bool SaysClosed(Ctx c) => c.Encoder && !_mv.Online && BoldDial.On(c.Id, c.Settings) && DateTime.UtcNow - c.TurnedAt > TimeSpan.FromSeconds(2);

    private static readonly Glyph Lamp = Glyph.Bulb;

    private BoldModel BoldOf(Ctx c)
    {
        if (SaysClosed(c)) return BoldDial.Closed("MultiViewer", BoldArt.AppIcon(Apps.MultiViewerExe), Apps.MultiViewerInstalled ? "Press to open" : "Not installed");
        var main = _mv.Main; BoldModel Off(string label, string word, Glyph icon) => new() { Color = BoldDial.Grey, Off = true, Label = label, Word = word, Icon = icon, Key = c.Action };
        switch (c.Action)
        {
            case Flags:
            {
                if (!Hue.Paired) return Off("Pair Hue first", "Off", Glyph.Flag);
                var f = _flags.Current; double percent = Math.Round(S.Brightness / 254.0 * 100);
                if (!S.FlagsEnabled) return new() { Color = BoldArt.Hex("#8C8C8C"), Label = "Flags off", Icon = Glyph.Flag, Value = percent, Unit = "%", Fill = percent / 100, Key = "flags" };
                return new() { Color = BoldArt.Bright(BoldArt.Hex(f == Flag.Green ? "#27C24C" : FlagEngine.Color(f))), Label = _mv.Timing == null ? "No session" : FlagEngine.Label(f), Icon = Glyph.Flag, Value = percent, Unit = "%", Sub = _mv.Lap ?? "", Fill = percent / 100, Key = "flags" };
            }
            case Zone:
            {
                int i = _zones.IndexOf(S.Group);
                return !Hue.Paired ? Off("Pair Hue first", "Off", Lamp) : new() { Color = BoldArt.Hex("#F5C400"), Label = S.Group, Icon = Lamp, Word = i >= 0 ? $"{i + 1}" : "–", Unit = i >= 0 ? $" / {_zones.Count}" : "", Fill = i >= 0 ? (i + 1.0) / _zones.Count : 1, Key = "zone" };
            }
            case Volume:
                return MainAudio.Current is { } a ? BoldModel.Volume(BoldArt.Hex("#2D9CDB"), "F1 TV", Math.Round(a.Volume * 100), a.Muted) : Off("F1 TV", "No stream", Glyph.Volume);
            default:
            {
                if (main == null) return Off("Live delay", "No stream", Glyph.Clock);
                double shown = ShownLatency; bool paused = _pausedAt != null || main.Paused == true, replay = !main.Live, live = !replay && shown < 1;
                return new()
                {
                    Color = BoldArt.Hex("#E10600"), Label = paused ? "Paused" : replay ? "Replay offset" : live ? "Live delay" : "Behind live", Icon = Glyph.Clock, Key = "latency",
                    Word = live ? "LIVE" : Offset(shown).TrimEnd('s'), Unit = live ? "" : "s", Sub = _mv.Lap ?? "", Fill = Math.Min(1, Math.Abs(shown) / (replay ? 30 : 60)),
                };
            }
        }
    }
}
