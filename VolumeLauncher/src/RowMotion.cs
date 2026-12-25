using System.Drawing;

namespace GameVolume;

/// <summary>
/// The movement of a row on a dial (the apps of App Volume, the posters of Continue Watching): the frame glides to the
/// chosen one, the row moves along, the color ring fades to its color and the name comes up. Timed by the clock, not by
/// the frames, so it ends on time on a slow PC too; turning on goes from where it is at that moment.
/// </summary>
internal sealed class RowMotion
{
    private static readonly TimeSpan Time = TimeSpan.FromMilliseconds(240);
    /// <summary>Between two pictures.</summary>
    public const int FrameMs = 35;

    /// <summary>Where the frame is and which one is at the left, in places; in between while it moves.</summary>
    public float At { get; private set; }
    public float First { get; private set; }
    /// <summary>Transparent: no ring.</summary>
    public Color Ring { get; private set; }
    /// <summary>How far the name has come up, 0 to 1.</summary>
    public float Text { get; private set; } = 1;

    private (float At, float First, Color Ring) _from, _to;
    private DateTime _start;
    private bool _set, _moving, _busy;

    /// <summary>What is drawn now, to tell whether a picture is new.</summary>
    public string State => FormattableString.Invariant($"{At:0.000}/{First:0.000}/{Ring.ToArgb():X}/{Text:0.00}");

    /// <summary>From here the next picture is drawn at once in its place, without moving there.</summary>
    public void Reset() => (_set, _moving) = (false, false);

    /// <summary>Where it should go; takes the next step there.</summary>
    public void Aim(int at, int first, string? ring)
    {
        var to = ((float)at, (float)first, ring == null ? Color.Transparent : ColorTranslator.FromHtml(ring));
        if (!_set) { _set = true; _moving = false; _to = to; (At, First, Ring) = to; Text = 1; return; }
        if (to != _to)
        {
            // A ring that comes or goes keeps its color while it fades.
            var from = Ring.A == 0 ? Color.FromArgb(0, to.Item3) : Ring;
            if (to.Item3.A == 0) to.Item3 = Color.FromArgb(0, from);
            if (at != (int)_to.At) Text = 0;
            (_from, _to, _start, _moving) = ((At, First, from), to, DateTime.UtcNow.AddMilliseconds(-FrameMs), true); // the first picture moves already
        }
        if (!_moving) return;
        float t = (float)Math.Clamp((DateTime.UtcNow - _start) / Time, 0, 1);
        if (t >= 1) { _moving = false; (At, First, Ring) = _to; Text = 1; return; }
        float e = 1 - MathF.Pow(1 - t, 3); // quick to start, soft at the end
        float Mix(float a, float b) => a + (b - a) * e;
        At = Mix(_from.At, _to.At);
        First = Mix(_from.First, _to.First);
        // Through the light of the colors instead of their numbers: blue to red does not turn muddy halfway.
        int Light(byte a, byte b) => (int)MathF.Round(MathF.Pow(Mix(MathF.Pow(a, 2.2f), MathF.Pow(b, 2.2f)), 1 / 2.2f));
        Ring = Color.FromArgb((int)Mix(_from.Ring.A, _to.Ring.A), Light(_from.Ring.R, _to.Ring.R), Light(_from.Ring.G, _to.Ring.G), Light(_from.Ring.B, _to.Ring.B));
        Text = Math.Max(Text, e);
    }

    /// <summary>Draws again and again until it is there. One at a time per dial; a frame that comes late is skipped, so nothing piles up.</summary>
    public void Run(Func<Func<Task>, Task> withGate, Func<Task<bool>> draw)
    {
        if (!_moving || _busy) return;
        _busy = true;
        _ = Task.Run(async () =>
        {
            bool go = true;
            while (go)
            {
                await Task.Delay(FrameMs);
                go = false; // also when drawing fails
                await withGate(async () => { try { go = await draw() && _moving; } finally { if (!go) _busy = false; } });
            }
        });
    }

    /// <summary>How much the one at <paramref name="i"/> is chosen: 1 under the frame, 0 a place away.</summary>
    public float Chosen(int i) => Math.Clamp(1 - Math.Abs(i - At), 0, 1);

    /// <summary>The color ring, in a picture of twice the screen.</summary>
    public void DrawRing(Graphics g, bool panel)
    {
        if (Ring.A == 0) return;
        var state = g.Save();
        g.ResetClip();
        g.ScaleTransform(2, 2);
        if (panel) PanelArt.DrawRing(g, new RectangleF(PanelArt.X, PanelArt.Y, PanelArt.W, PanelArt.H), PanelArt.Radius, Ring, Ring.A / 255f);
        else PanelArt.DrawRing(g, new RectangleF(0, 0, 200, 100), 8, Ring, Ring.A / 255f);
        g.Restore(state);
    }
}
