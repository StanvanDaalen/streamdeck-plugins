using System.Text.Json;

namespace SetupKey;

/// <summary>How small and how large an app lets its window be: what you see of it, in pixels. 0 = no limit.</summary>
internal sealed record Limit(int MinW = 0, int MinH = 0, int MaxW = 0, int MaxH = 0, bool NoMax = false)
{
    public bool Same(Limit o) => Math.Abs(MinW - o.MinW) <= 2 && Math.Abs(MinH - o.MinH) <= 2 && Math.Abs(MaxW - o.MaxW) <= 2 && Math.Abs(MaxH - o.MaxH) <= 2 && NoMax == o.NoMax;
    public Limit At(double f) => new((int)Math.Round(MinW * f), (int)Math.Round(MinH * f), (int)Math.Round(MaxW * f), (int)Math.Round(MaxH * f), NoMax);
}

/// <summary>
/// The limits of every app seen so far, per monitor scale, in %APPDATA%\StanSetup\limits.json. Windows asks an app for them
/// when you drag its edge, so the plugin can ask too, without moving anything. An app that does not tell is measured
/// when it turns out not to take a size.
/// </summary>
internal static class Limits
{
    public sealed class Known
    {
        public Limit Told { get; set; } = new();
        /// <summary>Measured: the app did not say so, but refused to be smaller or larger.</summary>
        public Limit Found { get; set; } = new();
        public DateTime FoundAt { get; set; }

        public Limit Both()
        {
            if (FoundAt < DateTime.Now.AddDays(-30)) return Told; // an app can change: try again now and then
            static int Least(int a, int b) => a == 0 ? b : b == 0 ? a : Math.Min(a, b);
            return new(Math.Max(Told.MinW, Found.MinW), Math.Max(Told.MinH, Found.MinH), Least(Told.MaxW, Found.MaxW), Least(Told.MaxH, Found.MaxH), Told.NoMax);
        }
    }

    private static readonly string FilePath = Path.Combine(Store.Dir, "limits.json");
    private static readonly object Lock = new();
    private static readonly Dictionary<string, Dictionary<int, Known>> All = Load();

    private static Dictionary<string, Dictionary<int, Known>> Load()
    {
        try
        {
            var all = JsonSerializer.Deserialize<Dictionary<string, Dictionary<int, Known>>>(File.ReadAllText(FilePath)) ?? new();
            foreach (var k in all.Values.SelectMany(s => s.Values)) k.Found = k.Found with { MaxW = 0, MaxH = 0 };
            return all;
        }
        catch { return new(); } // not there yet; it is only measured again
    }

    private static void Save()
    {
        try { Directory.CreateDirectory(Store.Dir); File.WriteAllText(FilePath, JsonSerializer.Serialize(All, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) { Log.Write("limits: " + e.Message); }
    }

    public static string Key(SavedWindow s) => s.Kind is "app" or "file" ? Desk.StartKey(s) : s.Kind;

    // Windows that are open have their own: a call window of Discord may be smaller than Discord itself.
    private static readonly Dictionary<(IntPtr H, int Dpi), (string Key, Known K)> Live = new();

    private static Known At(IntPtr h, string key, int dpi)
    {
        if (Live.TryGetValue((h, dpi), out var l) && l.Key == key) return l.K;
        // What was measured of this app before counts until this window shows otherwise.
        var k = All.TryGetValue(key, out var scales) && scales.TryGetValue(dpi, out var old) ? new Known { Told = old.Told, Found = old.Found, FoundAt = old.FoundAt } : new Known();
        Live[(h, dpi)] = (key, k);
        return k;
    }

    /// <summary>Of the windows of an app that are open, the one that needs the most is kept for when it is closed.</summary>
    private static void Keep(string key, int dpi)
    {
        foreach (var gone in Live.Keys.Where(l => !Win.IsWindow(l.H)).ToList()) Live.Remove(gone);
        if (!All.TryGetValue(key, out var scales)) All[key] = scales = new();
        var most = Live.Where(l => l.Key.Dpi == dpi && l.Value.Key == key).Select(l => l.Value.K).MaxBy(k => { var b = k.Both(); return (long)b.MinW + b.MinH; });
        if (most == null) return;
        scales[dpi] = new Known { Told = most.Told, Found = most.Found, FoundAt = most.FoundAt };
        Save();
    }

    /// <summary>The limits on a monitor with this scale; those of another scale when it was never there.</summary>
    public static Limit Of(string key, int dpi, IntPtr h = 0)
    {
        lock (Lock)
        {
            if (Live.TryGetValue((h, dpi), out var l)) return l.K.Both();
            All.TryGetValue(key, out var scales);
            if (scales != null && scales.TryGetValue(dpi, out var k)) return k.Both();
            if (Live.Where(x => x.Key.H == h).Select(x => (x.Key.Dpi, x.Value.K)).FirstOrDefault() is { K: { } other } o) return other.Both().At((double)dpi / o.Dpi);
            if (scales == null || scales.Count == 0) return new();
            var near = scales.MinBy(x => Math.Abs(x.Key - dpi));
            return near.Value.Both().At((double)dpi / near.Key);
        }
    }

    /// <summary>Asks an open window for its limits. True when they are not what was known for this scale.</summary>
    public static bool Read(IntPtr h, string key) => Win.Pixels(() =>
    {
        if (Win.LimitsOf(h) is not { } told) return false; // busy
        int dpi = Win.DpiOf(h);
        lock (Lock)
        {
            var before = Of(key, dpi, h);
            bool change = !Live.ContainsKey((h, dpi));
            var k = At(h, key, dpi);
            change |= !told.Same(k.Told);
            k.Told = told;
            // You made it smaller or larger than what was measured: then that was wrong.
            if (!Win.IsIconic(h) && !Win.IsZoomed(h) && Win.FrameOf(h) is { } f)
            {
                var m = k.Found;
                var right = new Limit(f.W < m.MinW - 2 ? 0 : m.MinW, f.H < m.MinH - 2 ? 0 : m.MinH, f.W > m.MaxW + 2 ? 0 : m.MaxW, f.H > m.MaxH + 2 ? 0 : m.MaxH);
                if (right != m) { k.Found = right; change = true; }
            }
            if (change) Keep(key, dpi);
            return !before.Same(k.Both());
        }
    });

    /// <summary>
    /// "Cannot get that large" was measured, not told: with every press the app gets the chance to fill its place again. It may
    /// have been busy starting, and a window that once stayed small would never get its full size any more.
    /// </summary>
    public static void Retry(IEnumerable<IntPtr> windows)
    {
        var all = windows.ToHashSet();
        lock (Lock) foreach (var l in Live.Where(l => all.Contains(l.Key.H))) l.Value.K.Found = l.Value.K.Found with { MaxW = 0, MaxH = 0 };
    }

    private const int Some = 16; // a terminal goes per letter
    public static bool Differs(Rect wanted, Rect got) => Math.Abs(got.W - wanted.W) > Some || Math.Abs(got.H - wanted.H) > Some;

    /// <summary>A window did not take the size it got. True when that was new.</summary>
    public static bool Learn(IntPtr h, string key, Rect wanted, Rect got)
    {
        int dpi = Win.DpiOf(h);
        lock (Lock)
        {
            var k = At(h, key, dpi);
            var m = k.FoundAt < DateTime.Now.AddDays(-30) ? new Limit() : k.Found;
            // An app that tells its limit is believed: it is only late, as Steam is on a monitor with another scale.
            var now = new Limit(got.W > wanted.W + Some && k.Told.MinW == 0 ? got.W : m.MinW, got.H > wanted.H + Some && k.Told.MinH == 0 ? got.H : m.MinH,
                got.W < wanted.W - Some && k.Told.MaxW == 0 ? got.W : m.MaxW, got.H < wanted.H - Some && k.Told.MaxH == 0 ? got.H : m.MaxH);
            if (now == m) return false;
            k.Found = now;
            k.FoundAt = DateTime.Now;
            Keep(key, dpi);
            Log.Write($"size limit of {Path.GetFileName(key)}: {now.MinW}x{now.MinH} to {now.MaxW}x{now.MaxH} at {dpi} dpi");
            return true;
        }
    }
}

/// <summary>Turns the chosen parts of a monitor into rectangles that every app accepts.</summary>
internal static class Layout
{
    public sealed record Item(Rect Part, Limit Limit);

    /// <returns>For each window its rectangle, or null when it does not fit on this monitor at all.</returns>
    public static Rect?[] Solve(Rect work, IReadOnlyList<Item> items)
    {
        var to = items.Select(i => Grow(work, i.Part, i.Limit)).ToArray();
        // A window that needs more than its part pushes the ones beside it: those get smaller, or move up and push in turn.
        var pushed = new Queue<int>(Enumerable.Range(0, to.Length).Where(i => to[i] is { } r && !Inside(items[i].Part, r)));
        for (int n = 0; n < items.Count * 4 && pushed.TryDequeue(out int g); n++)
            for (int o = 0; o < to.Length; o++)
            {
                if (o == g || to[o] is not { } b || to[g] is not { } a || !Hit(a, b) || Hit(items[g].Part, items[o].Part)) continue;
                if (Push(work, items[g].Part, items[o].Part, a, b, items[o].Limit) is not { } r) continue; // no room: they overlap
                bool on = !Inside(items[o].Part, r);
                to[o] = r;
                if (on) pushed.Enqueue(o);
            }
        for (int i = 0; i < to.Length; i++) if (to[i] is { } r) to[i] = Shrink(r, items[i].Limit);
        return to;
    }

    private static bool Hit(Rect a, Rect b) => a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;
    private static bool Inside(Rect a, Rect b) => b.Left >= a.Left && b.Top >= a.Top && b.Right <= a.Right && b.Bottom <= a.Bottom;

    private static Rect? Grow(Rect work, Rect r, Limit m)
    {
        if (m.MinW > work.W || m.MinH > work.H) return null;
        (r.Left, r.Right) = Wider(work.Left, work.Right, r.Left, r.Right, m.MinW);
        (r.Top, r.Bottom) = Wider(work.Top, work.Bottom, r.Top, r.Bottom, m.MinH);
        return r;
    }

    /// <summary>As long as it must be; the end that is on the edge of the monitor stays there.</summary>
    private static (int, int) Wider(int from, int to, int a, int b, int min)
    {
        int more = min - (b - a);
        if (more <= 0) return (a, b);
        if (a == from) return (a, b + more);
        if (b == to) return (a - more, b);
        a = Math.Clamp(a - more / 2, from, to - min);
        return (a, a + min);
    }

    private static Rect? Push(Rect work, Rect wasA, Rect wasB, Rect a, Rect b, Limit m)
    {
        int minW = Math.Max(m.MinW, 200), minH = Math.Max(m.MinH, 150);
        if (wasB.Left >= wasA.Right && work.Right - a.Right >= minW) { b.Left = a.Right; b.Right = Math.Max(b.Right, b.Left + minW); return b; }
        if (wasB.Right <= wasA.Left && a.Left - work.Left >= minW) { b.Right = a.Left; b.Left = Math.Min(b.Left, b.Right - minW); return b; }
        if (wasB.Top >= wasA.Bottom && work.Bottom - a.Bottom >= minH) { b.Top = a.Bottom; b.Bottom = Math.Max(b.Bottom, b.Top + minH); return b; }
        if (wasB.Bottom <= wasA.Top && a.Top - work.Top >= minH) { b.Bottom = a.Top; b.Top = Math.Min(b.Top, b.Bottom - minH); return b; }
        return null;
    }

    /// <summary>An app that cannot get that large stands in the middle of its place.</summary>
    private static Rect Shrink(Rect r, Limit m)
    {
        if (m.MaxW > 0 && r.W > m.MaxW) { r.Left += (r.W - m.MaxW) / 2; r.Right = r.Left + m.MaxW; }
        if (m.MaxH > 0 && r.H > m.MaxH) { r.Top += (r.H - m.MaxH) / 2; r.Bottom = r.Top + m.MaxH; }
        return r;
    }
}
