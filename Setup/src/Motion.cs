using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using GameVolume;

namespace SetupKey;

/// <summary>What moves on a Setup key while its setup opens; any mix. Keep in step with MOVES in pi.html.</summary>
[Flags]
internal enum Moves { None = 0, Border = 1, Icon = 2, Windows = 4 }

/// <summary>The setting "motion" of a Setup key: "dots" (three dots, what every key without the setting has), "off", or parts such as "border+icon".</summary>
internal sealed record MotionChoice(bool Off, Moves Moves)
{
    public static MotionChoice Of(JsonObject settings)
    {
        var text = settings["motion"] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
        if (text == "off") return new(true, Moves.None);
        var moves = Moves.None;
        foreach (var part in text.Split('+')) moves |= part switch { "border" => Moves.Border, "icon" => Moves.Icon, "windows" => Moves.Windows, _ => Moves.None };
        return new(false, moves);
    }
}

/// <summary>Which windows of a setup are in place, and since when. Filled while it opens, read for each picture.</summary>
internal sealed class Progress
{
    /// <param name="At">Its place on the desk; null = nothing to show (minimized, or its monitor is off).</param>
    public sealed record Pane(object Key, RectangleF? At, double? Ready);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private List<Pane> _panes = new();
    /// <summary>The windows go back to where they were.</summary>
    public bool Back { get; private set; }
    /// <summary>Another clock, for pictures made one by one.</summary>
    public Func<double>? Clock { get; init; }
    public double Now => Clock?.Invoke() ?? _clock.Elapsed.TotalSeconds;

    public void Start(IEnumerable<(object Key, RectangleF? At)> windows, bool back = false) { lock (this) { _panes = windows.Select(w => new Pane(w.Key, w.At, null)).ToList(); Back = back; } }
    public void Ready(object key) => Set(key, Now);
    /// <summary>It was only a loading window: the real one still comes.</summary>
    public void Lost(object key) => Set(key, null);
    private void Set(object key, double? at)
    {
        lock (this) { int i = _panes.FindIndex(p => p.Key.Equals(key)); if (i >= 0 && (at == null || _panes[i].Ready == null)) _panes[i] = _panes[i] with { Ready = at }; }
    }
    public List<Pane> Panes() { lock (this) return _panes.ToList(); }
}

/// <summary>One opening of a setup, as pictures: loading, then ready or failed, and then the key at rest again.</summary>
internal sealed class Motion(SavedSetup setup, List<Art.Screen> screens, Progress progress, bool on) : IDisposable
{
    private enum Phase { Load, Done, Fail }
    private const int K = 144;
    /// <summary>Pictures are this far apart: Elgato asks for at most 10 per second.</summary>
    public const int Step = 100;
    private static readonly Color Red = Color.FromArgb(0xFF, 0x3B, 0x3B), Dark = Color.FromArgb(17, 17, 21), OrangeC = Color.FromArgb(0xFF, 0x83, 0x30),
        OnKnob = Color.FromArgb(36, 40, 50); // on the knob of a switch, which is nearly as light as the color of its block

    private Phase _phase;
    private double _from;
    private bool _on = on;
    private readonly Dictionary<string, Bitmap> _layers = new();
    public SavedSetup Setup => setup;
    public Progress Progress => progress;

    /// <param name="on">The setup is on now.</param>
    public void End(bool ok, bool on) { _from = progress.Now; _phase = ok ? Phase.Done : Phase.Fail; _on = on; }
    /// <summary>Nothing moves any more: the key is at rest.</summary>
    public bool Over => _phase != Phase.Load && progress.Now - _from >= (_phase == Phase.Done ? .9 : 1.35);

    public void Dispose() { foreach (var layer in _layers.Values) layer.Dispose(); _layers.Clear(); _stars?.ForEach(s => s.Picture.Dispose()); _stars = null; }

    private static float Clamp(double v) => (float)Math.Clamp(v, 0, 1);
    private static float Ease(double v) { v = Clamp(v); return (float)(v * v * (3 - 2 * v)); }
    private static float Out(double v) { v = 1 - Clamp(v); return (float)(1 - v * v * v); }
    private static float Pop(double v) => v is <= 0 or >= 1 ? 0 : (float)Math.Sin(v * Math.PI);
    private static Color Mix(Color a, Color b, double t) { t = Clamp(t); return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }
    private static Color Fade(Color c, double a) => Color.FromArgb((int)(Clamp(a) * 255), c);

    public string Key(Moves moves, string style, Look look)
    {
        using var bmp = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) Draw(g, moves, style, look);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>Another key of the same block, while this one opens: itself at rest, with its part of the rim that goes around all of them.</summary>
    public string Beside(SavedSetup? other, string style, bool on, Look look, Look mine)
    {
        using var bmp = Art.Draw(other, screens, style, on, -1, look);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var (t, _, p, show, reds) = Moment(progress.Panes());
            Color line;
            try { line = mine.Orange ? OrangeC : ColorTranslator.FromHtml(setup.Color); } catch { line = Color.DodgerBlue; }
            if (mine.Style == "border") line = Block.Tinted(line);
            Border(g, mine, line, Red, _phase, t, p, show, reds);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>Where the animation is: its time, that of loading, how much is ready, how much of it is over the key at rest, and how red.</summary>
    private (double T, double Load, float P, float Show, float Reds) Moment(List<Progress.Pane> panes)
    {
        double now = progress.Now, t = _phase == Phase.Load ? now + .04 : now - _from, load = _phase == Phase.Load ? t : _from;
        // Each window that is ready adds its part, gliding. Nothing to count: everything lit, and only the movement says "busy".
        float p = panes.Count > 0 ? panes.Sum(x => x.Ready is { } r ? Out((load - r) / .35) : 0) / panes.Count : 0;
        float show = _phase == Phase.Load ? Ease(t / .25) : _phase == Phase.Done ? 1 - Ease((t - .45) / .4) : 1 - Ease((t - .95) / .35);
        return (t, load, p, show, _phase == Phase.Fail ? Ease(t / .12) * show : 0);
    }

    private void Draw(Graphics g, Moves moves, string style, Look look)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Color accent;
        try { accent = look.Orange ? OrangeC : ColorTranslator.FromHtml(setup.Color); } catch { accent = Color.DodgerBlue; }
        if (look.Style == "border") accent = Block.Tinted(accent); // the color of its block, as the key at rest
        var back = look.Color ?? accent;
        var ink = look.Style == "color" ? Look.Ink(back) : Color.White;
        var line = look.Style == "color" ? ink : accent;
        var bad = look.Style == "color" ? Mix(Red, ink, ink == Color.White ? .25 : 0) : Red;
        int rest = _on ? 190 : look.Orange ? 107 : 100; // as in Art.Draw
        bool borders = moves.HasFlag(Moves.Border), icons = moves.HasFlag(Moves.Icon), windows = moves.HasFlag(Moves.Windows);

        var panes = progress.Panes();
        bool known = panes.Count > 0, loading = _phase == Phase.Load, done = _phase == Phase.Done, fail = _phase == Phase.Fail;
        var (t, load, p, show, reds) = Moment(panes);
        float beat = .5f + .5f * (float)Math.Sin(t * 2 * Math.PI / 1.2);
        double glow = loading ? rest + (Math.Min(60, 255 - rest) * p + (borders ? 0 : 40 * beat)) * show : done ? rest + (255 - rest) * Math.Pow(1 - Clamp(t / .85), 1.5) : rest + 60 * show;
        // Shakes its head when something went wrong.
        float shake = fail ? 7f * (float)(Math.Sin(t * 2 * Math.PI / .4 + .9) * Math.Pow(1 - Clamp(t / .75), 1.2)) : 0;

        if (look.Style == "border")
        {
            // Red when something went wrong, also in a block with a color of its own.
            using var turns = Block.Use(Block.Now.Tint == null ? Block.Now : Block.Now with { Tint = Mix(accent, Red, reds) });
            if (look.Slot is { } slot) slot.Draw(g, Mix(accent, Red, reds)); else Art.Tile(g, Mix(accent, Red, reds), (int)Math.Clamp(glow, 0, 255), look.Orange);
        }
        else if (look.Style == "color") Art.Plate(g, back, _on && show < 1 ? Fade(ink, 1 - show) : null);
        else
        {
            if (_on && show < 1) { using var brush = new SolidBrush(Fade(accent, 1 - show)); using var bar = Rect(new(K / 2f - 30, 132, 60, 8), 4); g.FillPath(brush, bar); }
            if (show > 0)
            {
                using var round = new GraphicsPath(); round.AddEllipse(10, 10, 124, 124);
                using var b = new PathGradientBrush(round) { CenterColor = Color.FromArgb((int)Math.Clamp((glow - rest + 40) * show, 0, 200), Mix(accent, Red, reds)), SurroundColors = new[] { Color.FromArgb(0, accent) } };
                g.FillPath(b, round);
            }
        }

        // Where the icon is at rest, see Art.Draw; with the windows it makes room at the top.
        if (look.Slot != null) style = "icon";
        bool small = style == "name" || style == "screens" && screens.Count > 0;
        if (screens.Count == 0) windows = false;
        float open = !windows ? 0 : loading ? Out(t / .4) : done ? 1 - Ease((t - .3) / .4) : 1 - Ease((t - .9) / .4);
        float cy = small ? 56 : 72, size = small ? 58f / 74 : 1;
        if (look.Slot != null) size = Art.InSlot;
        cy += (39 - cy) * open; size += (.58f - size) * open;
        if (done && icons && !borders && !windows) Ring(g, line, t / .55);
        if (borders)
        {
            Border(g, look, line, bad, _phase, t, p, show, reds);
        }
        if (open > .01f) Windows(g, look, ink, line, bad, panes, t, load, open, shake, cy);
        if (small && open < .5f) Art.Below(g, setup, screens, style, Fade(ink, 1 - 2 * open), ink);

        float press = loading ? 1 - .1f * Pop(t / .3) : done ? 1 + .13f * Pop(t / .45) : 1;
        var state = g.Save();
        g.TranslateTransform(72, cy); g.ScaleTransform(size, size); g.TranslateTransform(-72, -72);
        // The icon itself fills up only when nothing else shows how far it is.
        if (icons) Moving(g, look, ink, line, bad, t, load, p, show, reds, press, shake, known && !borders && !windows, known);
        else Icon(g, look, ink, 72 + shake, 72, press, 0, 1);
        g.Restore(state);
        if (fail) Mark(g, look, Ease(t / .15) * (1 - Ease((t - .95) / .3)));
    }

    // ---------- the border is the progress ----------

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int, int, int, bool), PointF[]> Ways = new();

    /// <summary>The way the light goes, as this key sees it: around itself, or around the whole block it is in.</summary>
    private static PointF[] Way
    {
        get
        {
            var b = Block.Now.Joined ? Block.Now : BlockPlace.Alone;
            return Ways.GetOrAdd((b.Column, b.Row, b.Columns, b.Rows, Block.Now.Thin), w => Round(w.Item3 * Block.Step - Block.Gap, w.Item4 * Block.Step - Block.Gap, -w.Item1 * Block.Step, -w.Item2 * Block.Step, w.Item5 ? 2 : 3.5f, w.Item5 ? 18 : 18.5f));
        }
    }

    /// <summary>Points around a box, clockwise from the middle of its top; 480 for one key.</summary>
    private static PointF[] Round(float w, float h, float left, float top, float inset, float r)
    {
        float right = left + w - inset, bottom = top + h - inset, across = w - 2 * inset - 2 * r, down = h - 2 * inset - 2 * r, corner = (float)Math.PI * r / 2, all = 2 * (across + down) + 4 * corner;
        (left, top) = (left + inset, top + inset);
        int n = (int)Math.Round(480 * all / (4 * (K - 2 * inset - 2 * r + corner)));
        var pts = new PointF[n];
        for (int i = 0; i < n; i++)
        {
            float d = ((float)i / n * all + across / 2) % all;
            PointF Corner(float x, float y, double from) { double a = from + d / r; return new(x + r * (float)Math.Sin(a), y - r * (float)Math.Cos(a)); }
            if (d < across) { pts[i] = new(left + r + d, top); continue; } d -= across;
            if (d < corner) { pts[i] = Corner(right - r, top + r, 0); continue; } d -= corner;
            if (d < down) { pts[i] = new(right, top + r + d); continue; } d -= down;
            if (d < corner) { pts[i] = Corner(right - r, bottom - r, Math.PI / 2); continue; } d -= corner;
            if (d < across) { pts[i] = new(right - r - d, bottom); continue; } d -= across;
            if (d < corner) { pts[i] = Corner(left + r, bottom - r, Math.PI); continue; } d -= corner;
            if (d < down) { pts[i] = new(left, bottom - r - d); continue; } d -= down;
            pts[i] = Corner(left + r, top + r, Math.PI * 1.5);
        }
        return pts;
    }

    private static void Part(Graphics g, Color c, float width, double from, double to, bool round = true)
    {
        var way = Way;
        int all = way.Length, a = (int)Math.Round(from * all), n = (int)Math.Round((to - from) * all);
        if (n < 1 || c.A == 0) return;
        using var pen = new Pen(c, width) { StartCap = round ? LineCap.Round : LineCap.Flat, EndCap = round ? LineCap.Round : LineCap.Flat, LineJoin = LineJoin.Round };
        if (n >= all) { g.DrawPolygon(pen, way); return; }
        g.DrawLines(pen, Enumerable.Range(a, n + 1).Select(i => way[(i % all + all) % all]).ToArray());
    }

    private static void Border(Graphics g, Look look, Color line, Color bad, Phase phase, double t, float p, float show, float reds)
    {
        // Only on the key itself, whose corners are square where the block goes on.
        var before = g.Save();
        using var tile = Block.Now.Joined ? Block.Shape(new RectangleF(0, 0, K, K), 20) : Rect(new(-.5f, -.5f, K + 1, K + 1), 20.5f);
        g.SetClip(tile, CombineMode.Intersect);
        Light(g, look, line, bad, phase, t, p, show, reds);
        g.Restore(before);
    }

    private static void Light(Graphics g, Look look, Color line, Color bad, Phase phase, double t, float p, float show, float reds)
    {
        var bright = look.Style == "color" ? line : Mix(line, Color.White, .12);
        // The empty track.
        if (look.Style == "border") Part(g, Fade(Mix(Dark, line, .22), show), 6, 0, 1); else Part(g, Fade(line, .22 * show), 6, 0, 1);
        if (phase == Phase.Load)
        {
            Part(g, Fade(line, .28 * show), 13, 0, p);
            Part(g, Fade(bright, show), 7, 0, p);
            // The light that keeps running: it says "busy", also when there is nothing to count.
            double head = t / (Block.Now.Joined ? 2 : 1.5); // a longer way takes a little longer
            const int n = 24; const double tail = .30;
            for (int i = 0; i < n; i++)
            {
                double w = (i + 1.0) / n;
                Part(g, Fade(Mix(line, look.Style == "color" ? line : Color.White, w * w), w * w * .95 * show), 3 + 5 * (float)w, head - tail * (1 - (double)i / n), head - tail * (1 - w), i == n - 1);
            }
            var at = Way[(int)(head * Way.Length) % Way.Length];
            Dot(g, look.Style == "color" ? line : Mix(line, Color.White, .5), at, 15, .75 * show);
            return;
        }
        if (phase == Phase.Done)
        {
            double f = 1 - Clamp(t / .6);
            Part(g, Fade(line, .45 * f), 9 + 14 * (float)f, 0, 1);
            Part(g, Fade(look.Style == "color" ? line : Mix(line, Color.White, f), show), 5 + 6 * (float)f, 0, 1);
            return;
        }
        float pulse = .55f + .45f * (float)Math.Cos(t * 2 * Math.PI / .45);
        Part(g, Fade(bad, .5 * reds * pulse), 16, 0, 1);
        Part(g, Fade(bad, reds * (.55 + .45 * pulse)), 7, 0, 1);
    }

    private static void Dot(Graphics g, Color c, PointF at, float r, double alpha)
    {
        using var round = new GraphicsPath(); round.AddEllipse(at.X - r, at.Y - r, 2 * r, 2 * r);
        using var b = new PathGradientBrush(round) { CenterColor = Fade(c, alpha), SurroundColors = new[] { Color.FromArgb(0, c) } };
        g.FillPath(b, round);
    }

    // ---------- the icon does what belongs to it ----------

    private void Moving(Graphics g, Look look, Color ink, Color line, Color bad, double t, double load, float p, float show, float reds, float press, float shake, bool fill, bool known)
    {
        string icon = Icons.Of(setup, look.Orange);
        bool loading = _phase == Phase.Load, done = _phase == Phase.Done, fail = _phase == Phase.Fail;
        if (icon is "telly" or "tv") { Telly(g, look, ink, line, bad, _phase, t, p, show, press, shake, icon == "telly", known); return; }
        float turn = 0, dy = 0, size = press;
        // A controller stands still; only its buttons and sticks move.
        bool play = icon is "pad" or "game";
        if (play) size = 1;
        else if (loading && icon != "ai")
        {
            turn = 9 * (float)Math.Sin(t * 2 * Math.PI / .9) * show;
            dy = -3 * Math.Abs((float)Math.Sin(t * 2 * Math.PI / .9)) * show;
        }
        void Body(float alpha, Color? tint = null)
        {
            if (icon == "ai") Stars(g, look, ink, t, load, shake, press, alpha, tint);
            else Icon(g, look, ink, 72 + shake, 72 + dy, size, turn, alpha, tint);
        }
        if (reds > 0) { Body(1); Body(.75f * reds, bad); return; }
        fill &= loading;
        Body(1 - .68f * (fill ? show : 0));
        if (fill && p > 0)
        {
            var state = g.Save();
            float half = 42, top = 72 + half - 2 * half * p;
            using var wave = new GraphicsPath();
            var pts = new List<PointF> { new(20, 124) };
            for (int x = 20; x <= 124; x += 4) pts.Add(new(x, top + (p < 1 ? 2.5f * (float)Math.Sin(x / 9.0 + t * 7) : -8)));
            pts.Add(new(124, 124));
            wave.AddPolygon(pts.ToArray());
            g.SetClip(wave, CombineMode.Intersect);
            Body(1);
            g.Restore(state);
        }
        if (!play || show <= 0 || fail) return;
        // As somebody plays: the left thumb steers with its stick, the right one presses the round buttons, around the clock. The cross and
        // the other stick stay still, as there is no thumb left for them. The places in your own picture, in the drawn one and in that of Windows.
        bool own = icon == "pad" && ink == Color.White && Icons.HasOwn("pad");
        var at = own ? new PointF[] { new(92.2f, 56.2f), new(97.5f, 61.5f), new(92.2f, 67), new(86.8f, 61.5f) }
            : icon == "pad" ? new PointF[] { new(58.6f, 66), new(80.9f, 70.1f), new(88.5f, 62.4f) } : new PointF[] { new(56, 72), new(82, 78), new(91, 66) };
        var lamp = look.Slot != null ? OnKnob : line == ink ? Color.FromArgb(0xF0, 0x6A, 0x10) : Mix(line, Color.White, .25);
        // Pressed: the button itself goes dark, as large as it is.
        double beats = load / .25;
        int beat = (int)beats;
        float into = Ease((beats - beat) / .5);
        void Press(PointF b, float part)
        {
            using var dot = new SolidBrush(Fade(lamp, show * part));
            float r = own ? 2.5f : 3.5f;
            g.FillEllipse(dot, b.X - r, b.Y - r, 2 * r, 2 * r);
        }
        Press(at[beat % at.Length], 1);
        if (!own) return;
        if (beat > 0 && into < 1) Press(at[(beat - 1) % at.Length], 1 - into);
        // To the left and to the right, a little down in between, as a thumb goes.
        double angle = load * 2 * Math.PI / 1.2;
        float sx = 62.5f - 2.2f * (float)Math.Sin(angle) * show, sy = 72.2f + .5f * (1 + (float)Math.Cos(angle * 2)) * show;
        using var white = new SolidBrush(Fade(ink, show)); g.FillEllipse(white, 62.5f - 5.4f, 72.2f - 5.4f, 10.8f, 10.8f);
        using var stick = new SolidBrush(Fade(lamp, show)); g.FillEllipse(stick, sx - 4, sy - 4, 8, 8);
    }

    private List<(Bitmap Picture, PointF Middle)>? _stars;

    /// <summary>Every star turns around its own middle, each at its own speed and not all the same way, and twinkles in its turn.</summary>
    private void Stars(Graphics g, Look look, Color ink, double t, double load, float shake, float press, float alpha, Color? tint)
    {
        _stars ??= Pieces(Layer(look, ink));
        bool loading = _phase == Phase.Load, done = _phase == Phase.Done;
        double run = Math.Max(0, load - .1);
        for (int i = 0; i < _stars.Count; i++)
        {
            var (picture, m) = _stars[i];
            double angle = new[] { 130, 210, 170 }[i % 3] * run * Clamp(run / .4);
            // Four points: upright again after every quarter.
            double end = (Math.Floor(angle / 90) + 1) * 90;
            if (!loading) angle += (end - angle) * Out((t - .06 * i) / .5);
            if (i % 2 == 1) angle = -angle;
            float size = press * (loading ? 1 + .16f * (float)Math.Sin((t / 1.1 - i / 3.0) * 2 * Math.PI) * Clamp(run / .4) : done ? 1 + .25f * Pop((t - .1 * i) / .35) : 1);
            Put(g, picture, 72 + (m.X - 72) * press + shake, 72 + (m.Y - 72) * press, m, size, (float)angle, alpha, tint);
        }
    }

    /// <summary>The parts of a picture that do not touch each other, the largest first.</summary>
    private static List<(Bitmap, PointF)> Pieces(Bitmap whole)
    {
        int n = K * K;
        var part = new int[n]; var sizes = new List<int>(); var todo = new Queue<int>();
        IEnumerable<int> Near(int at)
        {
            for (int y = Math.Max(0, at / K - 1); y <= Math.Min(K - 1, at / K + 1); y++) for (int x = Math.Max(0, at % K - 1); x <= Math.Min(K - 1, at % K + 1); x++) yield return y * K + x;
        }
        for (int i = 0; i < n; i++)
        {
            if (part[i] != 0 || whole.GetPixel(i % K, i / K).A < 60) continue;
            sizes.Add(0); part[i] = sizes.Count; todo.Enqueue(i);
            while (todo.TryDequeue(out int at)) { sizes[^1]++; foreach (int b in Near(at)) if (part[b] == 0 && whole.GetPixel(b % K, b / K).A >= 60) { part[b] = sizes.Count; todo.Enqueue(b); } }
        }
        var list = new List<(Bitmap, PointF, int Size)>();
        for (int k = 1; k <= sizes.Count; k++)
        {
            if (sizes[k - 1] < 12) continue;
            var b = new Bitmap(K, K, PixelFormat.Format32bppPArgb);
            int l = K, r = 0, top = K, low = 0;
            for (int i = 0; i < n; i++)
            {
                // With its soft edge, which belongs to no part yet.
                if (part[i] != k && (part[i] != 0 || !Near(i).Any(x => part[x] == k))) continue;
                b.SetPixel(i % K, i / K, whole.GetPixel(i % K, i / K));
                if (part[i] == k) (l, r, top, low) = (Math.Min(l, i % K), Math.Max(r, i % K), Math.Min(top, i / K), Math.Max(low, i / K));
            }
            list.Add((b, new((l + r + 1) / 2f, (top + low + 1) / 2f), sizes[k - 1]));
        }
        return list.OrderByDescending(x => x.Size).Select(x => (x.Item1, x.Item2)).ToList();
    }

    private void Telly(Graphics g, Look look, Color ink, Color line, Color bad, Phase phase, double t, float p, float show, float press, float shake, bool drawn, bool bar)
    {
        Icon(g, look, ink, 72 + shake, 72, press, 0, 1);
        var state = g.Save();
        g.TranslateTransform(72 + shake, 72); g.ScaleTransform(press, press); g.TranslateTransform(-72, -72);
        var full = drawn ? RectangleF.FromLTRB(47, 62.5f, 97, 93) : RectangleF.FromLTRB(43, 44, 101, 82);
        // Goes on as an old television: a line, that opens into a picture. Goes off the same way.
        double on = phase == Phase.Load ? t / .45 : phase == Phase.Done ? 1 - (t - .4) / .4 : 1 - (t - .8) / .4;
        float w = full.Width * Out(on * 2), h = Math.Max(2.5f, full.Height * Ease(on * 2 - 1));
        if (on > 0)
        {
            var r = new RectangleF(72 - w / 2, full.Y + full.Height / 2 - h / 2, w, h);
            Dot(g, phase == Phase.Fail ? bad : line, new(72, r.Y + h / 2), 52, .4 * show);
            using var clip = new GraphicsPath(); clip.AddRectangle(r);
            g.SetClip(clip, CombineMode.Intersect);
            var screen = phase == Phase.Fail ? bad : look.Style == "color" ? Mix(back(look, line), ink, .82) : look.Slot != null ? OnKnob : line;
            var dark = look.Style == "color" ? Look.Ink(screen) : Color.White;
            using (var b = new LinearGradientBrush(new RectangleF(full.X - 1, full.Y - 1, full.Width + 2, full.Height + 2), Mix(screen, Color.White, .18), Mix(screen, Color.Black, .35), 60f)) g.FillRectangle(b, full);
            // Lines of the picture, rolling.
            using (var scan = new SolidBrush(Color.FromArgb(34, 0, 0, 0))) for (float y = full.Y + (float)(t * 12 % 5); y < full.Bottom; y += 5) g.FillRectangle(scan, full.X, y, full.Width, 2);
            float band = full.Y - 14 + (float)(t * 34 % (full.Height + 18));
            using (var b = new LinearGradientBrush(new RectangleF(full.X, band - 1, full.Width, 14), Color.FromArgb(0, 255, 255, 255), Color.FromArgb(110, 255, 255, 255), 90f)) g.FillRectangle(b, full.X, band, full.Width, 12);
            using var white = new SolidBrush(dark);
            if (phase == Phase.Fail)
            {
                var rnd = new Random((int)(t * 10));
                for (int i = 0; i < 60; i++) { using var s = new SolidBrush(Color.FromArgb(rnd.Next(60, 200), rnd.Next(2) == 0 ? Color.White : Color.Black)); g.FillRectangle(s, full.X + rnd.Next((int)full.Width), full.Y + rnd.Next((int)full.Height), 5, 2); }
            }
            else
            {
                float mid = bar ? full.Y + 12 : full.Y + full.Height / 2;
                g.FillPolygon(white, new PointF[] { new(67.5f, mid - 7), new(67.5f, mid + 7), new(79, mid) });
                if (bar)
                {
                using var track = new SolidBrush(Fade(dark, .35));
                g.FillRectangle(track, full.X + 6, full.Bottom - 8, full.Width - 12, 3.5f);
                g.FillRectangle(white, full.X + 6, full.Bottom - 8, (full.Width - 12) * (phase == Phase.Done ? 1 : p), 3.5f);
                }
            }
            double flash = phase == Phase.Done ? 1 - t / .35 : phase == Phase.Load ? 1 - (t - .2) / .3 : 0;
            using (var b = new SolidBrush(Fade(Color.White, flash * .9))) g.FillRectangle(b, full);
        }
        g.Restore(state);
        static Color back(Look l, Color d) => l.Color ?? d;
    }

    // ---------- the windows go to their places ----------

    private void Windows(Graphics g, Look look, Color ink, Color line, Color bad, List<Progress.Pane> panes, double t, double load, float open, float shake, float iy)
    {
        bool loading = _phase == Phase.Load, done = _phase == Phase.Done, fail = _phase == Phase.Fail;
        // Without the monitors around it that it does not use, so the rest is as large as can be.
        var used = screens.Where(x => panes.Any(p => p.At is { } at && x.Bounds.Contains(at.X + at.Width / 2, at.Y + at.Height / 2))).ToList();
        if (used.Count == 0) used = screens;
        var all = used.Select(x => x.Bounds).Aggregate(RectangleF.Union);
        used = screens.Where(x => all.Contains(x.Bounds.X + x.Bounds.Width / 2, x.Bounds.Y + x.Bounds.Height / 2)).ToList(); // one in between stays: no hole
        float s = Math.Min(120 / all.Width, 64 / all.Height), cy = 98;
        var state = g.Save();
        g.TranslateTransform(72 + shake, cy); g.ScaleTransform(.6f + .4f * open, .6f + .4f * open); g.TranslateTransform(-72, -cy);
        RectangleF To(RectangleF r, float less)
        {
            var to = new RectangleF(72 + (r.X - all.X - all.Width / 2) * s, cy + (r.Y - all.Y - all.Height / 2) * s, r.Width * s, r.Height * s);
            to.Inflate(-Math.Min(less, to.Width / 4), -Math.Min(less, to.Height / 4));
            to.Inflate(Math.Max(0, (4 - to.Width) / 2), Math.Max(0, (4 - to.Height) / 2)); // always large enough to see
            return to;
        }
        foreach (var d in used)
        {
            using var path = Rect(To(d.Bounds, 1.2f), 3);
            using var fill = new SolidBrush(Fade(look.Style == "color" ? ink : Color.Black, (look.Style == "color" ? .14 : .45) * open)); g.FillPath(fill, path);
            using var pen = new Pen(Fade(ink, .5 * open), 1.6f); g.DrawPath(pen, path);
        }
        var from = new PointF(72, iy);
        int i = 0;
        foreach (var pane in panes)
        {
            i++;
            if (pane.At is not { } at) continue;
            var r = To(at, 2.9f);
            double age = pane.Ready is { } ready ? load - ready + (loading ? 0 : t) : 0;
            float u = pane.Ready == null ? 0 : Out((age + .1) / .5);
            if (progress.Back) u = 1 - u; // from its place to the icon
            else if (pane.Ready == null)
            {
                double wait = fail ? .6 + .4 * Math.Cos(t * 2 * Math.PI / .45) : .16 + .24 * (.5 + .5 * Math.Sin(t * 2 * Math.PI / 1.1 - i * .9));
                using var b = new SolidBrush(Fade(fail ? bad : line, wait * open)); using var path = Rect(r, 2); g.FillPath(b, path);
                continue;
            }
            // Flies from the icon to its place, and lights up as it lands.
            double land = progress.Back ? 0 : Clamp(1 - (age - .35) / .5);
            var c = Mix(line, look.Style == "color" ? line : Color.White, done && !progress.Back ? Math.Max(0, 1 - t / .45) : land * .75);
            bool moving = pane.Ready != null && u is > .005f and < .995f;
            if (progress.Back && u <= .005f) continue;
            for (int ghost = moving ? 2 : 0; ghost >= 0; ghost--) // a trail while it flies
            {
                float v = Math.Clamp(u + (progress.Back ? ghost : -ghost) * .13f, 0, 1);
                float gw = r.Width * (.35f + .65f * v), gh = r.Height * (.35f + .65f * v);
                float x = from.X + (r.X + r.Width / 2 - from.X) * v, y = from.Y + (r.Y + r.Height / 2 - from.Y) * v;
                using var b = new SolidBrush(Fade(c, (ghost == 0 ? fail ? .5 : .96 : .22) * open * (progress.Back ? Math.Min(1, u * 2) : 1)));
                using var path = Rect(new(x - gw / 2, y - gh / 2, gw, gh), 2);
                g.FillPath(b, path);
                if (ghost == 0 && gh > 11) { using var bar = new SolidBrush(Fade(look.Style == "color" ? Look.Ink(line) : Dark, .35 * open)); g.FillRectangle(bar, x - gw / 2 + 1.5f, y - gh / 2 + 2, gw - 3, 2); } // its title bar
            }
        }
        g.Restore(state);
    }

    // ---------- shared ----------

    private static void Ring(Graphics g, Color c, double u)
    {
        if (u >= 1) return;
        float r = 26 + 50 * Out(u);
        var state = g.Save();
        using var tile = Rect(new(3, 3, K - 6, K - 6), 17); g.SetClip(tile, CombineMode.Intersect);
        using var pen = new Pen(Fade(c, .8 * (1 - u)), 9 * (float)(1 - u) + 1);
        g.DrawEllipse(pen, 72 - r, 72 - r, 2 * r, 2 * r);
        g.Restore(state);
    }

    /// <summary>A red mark, so a failure is clear on every color.</summary>
    private static void Mark(Graphics g, Look look, float a)
    {
        if (a < .02f) return;
        float r = 15 * a, x = 119, y = 25;
        using var edge = new SolidBrush(look.Style == "color" ? Color.White : Dark); g.FillEllipse(edge, x - r - 2.5f, y - r - 2.5f, 2 * r + 5, 2 * r + 5);
        using var b = new SolidBrush(Color.FromArgb(0xE5, 0x2B, 0x2B)); g.FillEllipse(b, x - r, y - r, 2 * r, 2 * r);
        using var pen = new Pen(Color.White, 4 * a) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, x, y - 7 * a, x, y + 1 * a); g.DrawLine(pen, x, y + 7 * a, x, y + 7.1f * a);
    }

    /// <summary>The icon as the plugin draws it, kept as a picture: only turned and faded per frame.</summary>
    private void Icon(Graphics g, Look look, Color ink, float cx, float cy, float size, float turn, float alpha, Color? tint = null)
    {
        if (alpha <= .01f) return;
        Put(g, Layer(look, ink), cx, cy, new(72, 72), size, turn, alpha, tint);
    }

    private Bitmap Layer(Look look, Color ink)
    {
        var key = $"{look.Orange}|{ink.ToArgb()}";
        if (!_layers.TryGetValue(key, out var layer))
        {
            layer = new Bitmap(K, K, PixelFormat.Format32bppPArgb);
            using var q = Graphics.FromImage(layer);
            q.SmoothingMode = SmoothingMode.AntiAlias;
            q.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Icons.Draw(q, Icons.Of(setup, look.Orange), 72, 72, 74, ink, setup, look.Orange);
            _layers[key] = layer;
        }
        return layer;
    }

    /// <summary>A picture of a key with <paramref name="middle"/> on that place, turned around it.</summary>
    private static void Put(Graphics g, Bitmap picture, float cx, float cy, PointF middle, float size, float turn, float alpha, Color? tint)
    {
        var state = g.Save();
        g.TranslateTransform(cx, cy); g.RotateTransform(turn); g.ScaleTransform(size, size);
        using var att = new ImageAttributes();
        var m = new ColorMatrix { Matrix33 = alpha };
        if (tint is { } c) { m.Matrix00 = m.Matrix11 = m.Matrix22 = 0; m.Matrix40 = c.R / 255f; m.Matrix41 = c.G / 255f; m.Matrix42 = c.B / 255f; }
        att.SetColorMatrix(m);
        g.TranslateTransform(-middle.X, -middle.Y);
        g.DrawImage(picture, new Rectangle(0, 0, K, K), 0, 0, K, K, GraphicsUnit.Pixel, att);
        g.Restore(state);
    }

    private static GraphicsPath Rect(RectangleF r, float radius)
    {
        float d = Math.Max(.5f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---------- Be Right Back ----------

    /// <summary>The setting "motion" of a Be Right Back key: "off", or one way for the color to change (fade, pour, circle, or peek and roll: the figure walks or rolls off, see Peek.cs) and what goes with it
    /// (press, border), such as "pour+border". Up to 1.15 there was "steam" too; that is skipped. A key without it fades and dips; one from 1.8.0 changes at once. Keep in step with away.html.</summary>
    public static string[] AwayMoves(JsonObject settings, bool plain)
    {
        var text = settings["motion"] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
        if (text == "off") return Array.Empty<string>();
        var parts = text.Split('+').Where(p => p is "fade" or "pour" or "circle" or "peek" or "roll" or "press" or "border").ToArray();
        return parts.Length > 0 ? parts : plain ? parts : new[] { "fade", "press" };
    }

    /// <summary>How long the change takes, in seconds.</summary>
    public static double AwayTime(string[] moves) => moves.Any(m => m is not ("fade" or "press")) ? .8 : .45;

    /// <param name="v">0 = here, 1 = away.</param>
    /// <param name="t">Seconds since the press.</param>
    /// <param name="draw">Draws the key instead, for "peek" and "roll".</param>
    public static string AwayKey(string[] moves, Look look, double v, double t, Action<Graphics>? draw = null)
    {
        using var whole = new Bitmap(K, K, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(whole)) if (draw != null) draw(g); else DrawAway(g, moves, look, v, t);
        // Dips like a real key, and lights up for a moment.
        double dip = !moves.Contains("press") ? 0 : t < .105 ? Ease(t / .105) : 1 - Ease((t - .105) / .195);
        using var bmp = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float s = 1 - .09f * (float)dip, light = 1 + .5f * (float)dip;
            g.TranslateTransform(72, 72); g.ScaleTransform(s, s);
            using var att = new ImageAttributes();
            att.SetColorMatrix(new ColorMatrix { Matrix00 = light, Matrix11 = light, Matrix22 = light });
            g.DrawImage(whole, new Rectangle(-72, -72, K, K), 0, 0, K, K, GraphicsUnit.Pixel, att);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static void DrawAway(Graphics g, string[] moves, Look look, double v, double t)
    {
        using var off = Shot(false, look);
        using var on = Shot(true, look);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        bool border = moves.Contains("border");
        var full = new Rectangle(0, 0, K, K);
        double rise = border ? Ease((v - .35) / .65) : Ease(v);
        using var path = new GraphicsPath { FillMode = FillMode.Winding };
        if (moves.Contains("pour"))
        {
            float top = K + 6 - (K + 12) * (float)rise;
            var pts = new List<PointF> { new(0, K + 20) };
            for (int x = 0; x <= K; x += 4) pts.Add(new(x, top + 5 * (float)Math.Sin(x / 16.0 + t * 9)));
            pts.Add(new(K, K + 20));
            path.AddPolygon(pts.ToArray());
        }
        else if (moves.Contains("circle")) { float r = 108 * (float)rise; if (r > 0) path.AddEllipse(72 - r, 76 - r, 2 * r, 2 * r); }
        if (moves.Contains("pour") || moves.Contains("circle"))
        {
            g.DrawImage(off, full);
            using var brush = new TextureBrush(on); // no clip: that has a rough edge
            if (rise > 0) g.FillPath(brush, path);
        }
        else Blend(g, off, on, (float)rise);
        if (border && v is > 0 and < 1)
        {
            var orange = Color.FromArgb(0xFF, 0xB0, 0x4A);
            var c = look.Style == "color" ? Look.Ink(look.Color ?? Color.Black) : orange;
            var state = g.Save();
            using var tile = Rect(new(-.5f, -.5f, K + 1, K + 1), 20.5f); g.SetClip(tile, CombineMode.Intersect);
            double left = 1 - Ease((v - .75) / .25);
            Part(g, Fade(c, .3 * left), 12, 0, Ease(v / .7)); Part(g, Fade(c, left), 7, 0, Ease(v / .7));
            g.Restore(state);
        }
    }

    private static void Blend(Graphics g, Bitmap a, Bitmap b, float share)
    {
        void Pic(Bitmap pic, float alpha) { if (alpha <= 0) return; using var att = new ImageAttributes(); att.SetColorMatrix(new ColorMatrix { Matrix33 = alpha }); g.DrawImage(pic, new Rectangle(0, 0, K, K), 0, 0, K, K, GraphicsUnit.Pixel, att); }
        if (share < 1) Pic(a, 1);
        Pic(b, share);
    }

    private static Bitmap Shot(bool on, Look look)
    {
        var b = new Bitmap(K, K, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(b);
        Away.Draw(g, K, on, look);
        return b;
    }
}
