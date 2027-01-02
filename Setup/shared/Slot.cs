using System.Drawing;
using System.Drawing.Drawing2D;

namespace GameVolume;

/// <summary>
/// Keys of a block of which one is chosen, as one switch: a dark slot over all of them with a knob on the one that is on. Nothing chosen:
/// an empty slot, and every icon as bright as the others. With "blockShows":"switch" in the settings of a key; keys with it that are side by
/// side in the same block share a slot. For Setup and Camera Control; the PC and Console keys of Monitor draw their own.
/// </summary>
/// <param name="Index">Which key of the slot this is.</param>
/// <param name="Left">Where the left side of the knob is, in keys; it stretches while it slides.</param>
/// <param name="Seen">0: there is no knob, 1: it is there.</param>
internal readonly record struct Slot(int Index, int Count, float Left, float Right, float Seen)
{
    /// <summary>How bright the icon is: half when another one is chosen.</summary>
    public float Ink => 1 - .5f * Seen * Math.Min(1, Math.Abs((Left + Right) / 2 - Index));

    /// <summary>Everything behind the icon, and the rim.</summary>
    /// <param name="full">How light the knob is; less behind an icon in a color, which would not stand out on it.</param>
    public void Draw(Graphics g, Color own, double strength = 1, int full = 166)
    {
        const int K = Block.Side, Step = Block.Step;
        // One background over the block, also when the rim has a color of its own.
        using (Block.Use(Block.Now with { Frame = null }))
            if (!Block.Wash(g, own, strength)) using (var key = Block.Shape(new RectangleF(0, 0, K, K), Block.Round)) Block.FillGlow(g, key, own, new RectangleF(0, 0, K, K), true);
        var kept = g.Save();
        using (var key = Block.Shape(new RectangleF(0, 0, K, K), Block.Round)) g.SetClip(key);
        float start = -Index * Step, wide = Count * Step - Block.Gap;
        using (var slot = Round(start + 18, 24, wide - 36, 96, 30)) using (var dark = new SolidBrush(Color.FromArgb(184, 12, 13, 16))) g.FillPath(dark, slot);
        using (var edge = Round(start + 19.5f, 25.5f, wide - 39, 93, 28.5f)) using (var line = new Pen(Color.FromArgb(33, Color.White), 3)) g.DrawPath(line, edge);
        if (Seen > .01f)
        {
            // Smaller while it comes or goes, and slimmer while it is stretched.
            float less = 12 * (1 - Seen), slim = less + 8 * Math.Min(1, Math.Abs(Right - Left));
            float from = (Left - Index) * Step + 25 + less, to = (Right - Index) * Step + K - 25 - less;
            using var knob = Round(from, 31 + slim, to - from, 82 - 2 * slim, 23);
            float seen = Seen;
            int A(int a) => (int)(a * seen);
            using (var dark = new SolidBrush(Color.FromArgb(A(255), 17, 18, 22))) g.FillPath(dark, knob);
            using (var light = new SolidBrush(Color.FromArgb(A(full), Block.Tinted(own)))) g.FillPath(light, knob);
            g.SetClip(knob, CombineMode.Intersect);
            using var line = new Pen(Color.FromArgb(A(71), Color.White), 6); // half of it is outside the knob
            g.DrawPath(line, knob);
        }
        g.Restore(kept);
        Block.Rim(g, own);
    }

    private static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        float d = Math.Min(2 * r, Math.Min(w, h));
        var p = new GraphicsPath();
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>The slots of a plugin: which keys share one, and where its knob is on its way to.</summary>
internal sealed class Slots
{
    private sealed class Knob { public int At = -1; public float Left, Right, Seen; public long Since = -99999, Asked = -99999; }
    private const int Time = 420;
    private readonly Dictionary<(string, int, int), Knob> _knobs = new();
    private readonly Dictionary<string, (int Index, string[] What)> _known = new();

    public static bool Wants(System.Text.Json.Nodes.JsonObject settings) =>
        Block.Wants(settings) && settings["blockShows"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) && s == "switch";

    /// <param name="all">The keys in sight that want this, and what each of them chooses.</param>
    /// <param name="fresh">The page is opening: keys may still come, so it goes by what it was the last time.</param>
    /// <param name="chosen">What is chosen now; null: nothing.</param>
    /// <param name="moves">The knob is on its way: draw again in a moment.</param>
    public Slot Of(string id, Block.Key me, IEnumerable<(Block.Key Key, string What)> all, bool fresh, string? chosen, out bool moves)
    {
        string Group(Block.Key k) => k.Settings?["block"]?.ToString() ?? "";
        var row = all.Where(k => k.Key.Device == me.Device && k.Key.Row == me.Row && Group(k.Key) == Group(me)).GroupBy(k => k.Key.Column).ToDictionary(k => k.Key, k => k.First().What);
        int first = me.Column, last = me.Column;
        while (row.ContainsKey(first - 1)) first--;
        while (row.ContainsKey(last + 1)) last++;
        var now = (Index: me.Column - first, What: Enumerable.Range(first, last - first + 1).Select(c => row.GetValueOrDefault(c, "")).ToArray());
        if (fresh && _known.TryGetValue(id, out var before) && before.What.Length > now.What.Length) now = before; else _known[id] = now;

        long time = Environment.TickCount64;
        var place = (me.Device, me.Row, me.Column - now.Index);
        int at = chosen == null ? -1 : Array.IndexOf(now.What, chosen);
        bool isNew = !_knobs.TryGetValue(place, out var knob) || time - knob.Asked > 5000; // it was not in sight: no old news
        if (isNew) _knobs[place] = knob = new() { At = at, Left = at, Right = at, Seen = at < 0 ? 0 : 1 };
        else if (knob!.At != at)
        {
            var (l, r, s) = Where(knob, time);
            if (s < .05f) l = r = at; // it comes up where it is needed
            (knob.At, knob.Left, knob.Right, knob.Seen, knob.Since) = (at, l, r, s, time);
        }
        knob!.Asked = time;
        moves = time - knob.Since < Time;
        var (left, right, seen) = Where(knob, time);
        return new(now.Index, now.What.Length, left, right, seen);
    }

    private static (float Left, float Right, float Seen) Where(Knob k, long time)
    {
        static float Ease(double v) { v = Math.Clamp(v, 0, 1); return (float)(v * v * (3 - 2 * v)); }
        double t = (time - k.Since) / (double)Time;
        if (k.At < 0) return (k.Left, k.Right, k.Seen * (1 - Ease(t / .6)));
        // The side in front goes first.
        float front = Ease(t / .65), rear = Ease((t - .25) / .75);
        bool right = k.At > k.Left;
        return (k.Left + (k.At - k.Left) * (right ? rear : front), k.Right + (k.At - k.Right) * (right ? front : rear), k.Seen + (1 - k.Seen) * Ease(t / .6));
    }
}
