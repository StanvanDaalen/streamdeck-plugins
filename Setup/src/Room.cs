namespace SetupKey;

/// <summary>Where windows go that are in the way of the ones just placed: beside them, on the same monitor.</summary>
internal static class Room
{
    private const int Slack = 10; // overlaps this small are only window borders

    /// <summary>A window and the smallest size its app allows.</summary>
    public sealed record Box(Rect R, int MinW, int MinH);

    private static Rect Make(int l, int t, int r, int b) => new() { Left = l, Top = t, Right = r, Bottom = b };

    public static bool Overlap(Rect a, Rect b) =>
        Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > Slack && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) > Slack;

    public static bool Covers(Rect a, Rect b) =>
        a.Left <= b.Left + Slack && a.Top <= b.Top + Slack && a.Right >= b.Right - Slack && a.Bottom >= b.Bottom - Slack;

    /// <param name="work">The monitor without the taskbar.</param>
    /// <param name="placed">The windows of the setup: these stay.</param>
    /// <param name="inWay">The windows that have to move.</param>
    /// <param name="others">Windows that are not in the way: left free when possible.</param>
    /// <returns>The new place of each window in the way, then of each of the others; null = it stays.</returns>
    public static Rect?[] Plan(Rect work, List<Rect> placed, List<Box> inWay, List<Box> others)
    {
        int minW = Math.Max(400, work.W / 5), minH = Math.Max(300, work.H / 5);
        var stay = new Rect?[others.Count];
        // Beside everything that is there; else the windows around it give some room too; else over the others.
        if (Together(work, placed.Concat(others.Select(o => o.R)).ToList(), inWay, minW, minH) is { } a) return a.Concat(stay).ToArray();
        if (others.Count > 0 && Together(work, placed, inWay.Concat(others).ToList(), minW, minH) is { } b) return b;
        return (Together(work, placed, inWay, minW, minH) ?? inWay.Select(r => Fit(Free(work, placed), r.R, Math.Max(minW, r.MinW), Math.Max(minH, r.MinH))).ToArray()).Concat(stay).ToArray();
    }

    /// <summary>A place for all of them, or null. Windows beside each other stay beside each other: they move, and get smaller, as one.</summary>
    private static Rect?[]? Together(Rect work, List<Rect> blocks, List<Box> boxes, int minW, int minH)
    {
        var windows = boxes.Select(b => b.R).ToList();
        var free = Free(work, blocks);
        bool apart = !windows.SelectMany((a, i) => windows.Skip(i + 1).Select(b => Overlap(a, b))).Any(x => x);
        if (!apart || windows.Count == 1)
        {
            var each = boxes.Select(r => Fit(free, r.R, Math.Max(minW, r.MinW), Math.Max(minH, r.MinH))).ToArray();
            return each.All(r => r != null) ? each : null;
        }
        var all = windows.Aggregate((a, b) => Make(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom)));
        if (Fit(free, all, minW, minH) is not { } to) return null;
        double sx = (double)to.W / all.W, sy = (double)to.H / all.H;
        int X(int x) => to.Left + (int)Math.Round((x - all.Left) * sx);
        int Y(int y) => to.Top + (int)Math.Round((y - all.Top) * sy);
        var moved = windows.Select(r => Make(X(r.Left), Y(r.Top), X(r.Right), Y(r.Bottom))).ToList();
        return moved.Zip(boxes).All(m => m.First.W >= Math.Min(Math.Max(minW, m.Second.MinW), m.Second.R.W) && m.First.H >= Math.Min(Math.Max(minH, m.Second.MinH), m.Second.R.H))
            ? moved.Select(r => (Rect?)r).ToArray() : null;
    }

    private static Rect? Fit(List<Rect> free, Rect r, int minW, int minH)
    {
        // As it is, moved as little as possible; else as large as it can stay.
        var best = free.Where(f => f.W >= Math.Min(r.W, minW) && f.H >= Math.Min(r.H, minH)).Select(f =>
        {
            int w = Math.Min(r.W, f.W), h = Math.Min(r.H, f.H);
            int x = Math.Clamp(r.Left, f.Left, f.Right - w), y = Math.Clamp(r.Top, f.Top, f.Bottom - h);
            return (R: Make(x, y, x + w, y + h), Size: (long)w * h, Away: Math.Abs(x - r.Left) + Math.Abs(y - r.Top));
        }).OrderByDescending(x => x.Size).ThenBy(x => x.Away).ToList();
        return best.Count > 0 ? best[0].R : null;
    }

    /// <summary>Every free rectangle between the edges of the blocks.</summary>
    private static List<Rect> Free(Rect work, List<Rect> blocks)
    {
        blocks = blocks.Where(b => b.Right > work.Left && b.Left < work.Right && b.Bottom > work.Top && b.Top < work.Bottom).ToList();
        var xs = blocks.SelectMany(b => new[] { b.Left, b.Right }).Append(work.Left).Append(work.Right).Where(x => x >= work.Left && x <= work.Right).Distinct().Order().ToList();
        var ys = blocks.SelectMany(b => new[] { b.Top, b.Bottom }).Append(work.Top).Append(work.Bottom).Where(y => y >= work.Top && y <= work.Bottom).Distinct().Order().ToList();
        var free = new List<Rect>();
        for (int l = 0; l < xs.Count; l++)
            for (int r = l + 1; r < xs.Count; r++)
                for (int t = 0; t < ys.Count; t++)
                    for (int b = t + 1; b < ys.Count; b++)
                    {
                        var f = Make(xs[l], ys[t], xs[r], ys[b]);
                        if (!blocks.Any(x => x.Left < f.Right && x.Right > f.Left && x.Top < f.Bottom && x.Bottom > f.Top)) free.Add(f);
                    }
        return free;
    }
}
