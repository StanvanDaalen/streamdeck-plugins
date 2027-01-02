using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>What is on a dial in the Bold look. Every plugin fills one in; <see cref="BoldDial"/> draws it and moves to it from what was there.</summary>
internal sealed class BoldModel
{
    public enum Kinds { Media, Value, Game, Row, List, Graph, Free }
    public Kinds Kind = Kinds.Value;
    public Color Color = Color.FromArgb(0x5b, 0x60, 0x6c);
    /// <summary>A rim of another color than the box.</summary>
    public Color? Rim;
    /// <summary>How far the box is filled, 0-1: the volume, or the time. Null: no meter.</summary>
    public double? Fill;
    /// <summary>Grey: off, or nothing to control.</summary>
    public bool Off;
    /// <summary>The dark color of a box with a meter, without one.</summary>
    public bool Dark;
    /// <summary>A logo on the corner of the picture: the time beside it makes room.</summary>
    public bool Marked;
    /// <summary>One box over several dials side by side: how many, and which part this dial shows.</summary>
    public int Place, Dials = 1;
    /// <summary>What is on it, for something that is not one of the kinds or looks different: another key slides in.</summary>
    public string Key = "";

    // Media and Game: a picture with two lines beside it
    /// <summary>Draws the picture at x, y, size, corner.</summary>
    public Action<BoldDial, double, double, double, double>? Picture;
    public string PictureKey = "";
    /// <summary>The place in a row: from a higher to a lower one everything slides the other way.</summary>
    public int? Number;
    /// <summary>The picture takes care of its own movement.</summary>
    public bool OwnPicture;
    public string Title = "", Below = "";
    /// <summary>At the bottom: the time, or a place in a list.</summary>
    public string Left = "";
    public bool? Playing;
    public Color? PlayColor;
    /// <summary>In front of the second line, and a color for it.</summary>
    public Action<BoldArt, double, double, double>? BelowMark;
    public Color? BelowColor;
    public Glyph? Second, Third;
    public (int Count, int At)? Dots;

    // Value: an icon with a name, and a large number below it
    public Glyph? Icon;
    public Action<BoldDial, double, double, double>? DrawIcon;
    public string IconKey = "";
    public string Label = "", Sub = "", Word = "", Unit = "";
    public double? Value;
    /// <summary>The word for zero.</summary>
    public string Zero = "";

    // Row and List
    public int At, Count;
    /// <summary>Draws one of a row: which one, x, y, size, corner.</summary>
    public Action<BoldDial, int, double, double, double, double>? Tile;
    public string Hint = "";
    public IReadOnlyList<BoldLine> Lines = [];

    // Graph
    public IReadOnlyList<double> Points = [];
    public (string Value, string Up)? Two;

    // Free
    public Action<BoldDial>? Draw;
    /// <summary>Draws everything, the box too.</summary>
    public bool Whole;
    /// <summary>Under everything in the box, over its color.</summary>
    public Action<BoldDial>? Behind;
    /// <summary>Goes on drawing, for something that moves all the time.</summary>
    public bool Moving;
    /// <summary>Goes on drawing until then (Environment.TickCount64), for a film.</summary>
    public long Until;
    /// <summary>The app that is not open, and how it looks while it is opening; see <see cref="BoldDial.Opens"/>.</summary>
    public string App = "";
    public BoldModel? Opening;

    public static BoldModel Volume(Color color, string label, double percent, bool muted, double most = 100) => new()
    {
        Color = color, Label = label, Icon = muted ? Glyph.Muted : Glyph.Volume, IconKey = muted ? "x" : "", Key = "volume",
        Value = muted ? null : percent, Word = muted ? "Mute" : "", Unit = "%", Fill = muted ? 0 : percent / most,
    };
}

internal sealed record BoldLine(string Name, string Right = "", string Below = "", Action<BoldDial, double, double, double>? Picture = null, double? Part = null);

/// <summary>
/// The Bold look of a dial: one box that fills from left to right, large letters, and everything moves from how it was to how
/// it is. Shared by all plugins with dials. Settings of a dial: "dialLook" = "bold" (else the look of the plugin itself),
/// "dialColor" = "less" (grey, with color only in what tells something) or "none", and "rim" (else "ring") = "off" for no rim.
/// The screen is drawn as one picture, on black, so nothing of the background shows at the corners.
/// </summary>
internal sealed class BoldDial
{
    public const string LookKey = "dialLook", ColorKey = "dialColor", Layout = "layouts/bold.json";
    private static readonly ConcurrentDictionary<string, BoldDial> Dials = new();
    private static readonly object Pens = new(); // the paths and pictures are shared, and GDI+ uses one at a time

    static BoldDial() => DialStack.StackLink.Appears = Gone;

    private static string Text(JsonObject? s, string key) { try { return s?[key]?.ToString() ?? ""; } catch (InvalidOperationException) { return ""; } }

    /// <summary>Whether this dial has the Bold look; when not, whatever was moving on it stops.</summary>
    public static bool On(string id, JsonObject? settings)
    {
        if (OperatingSystem.IsWindows() && Text(settings, LookKey) == "bold") return true;
        Gone(id);
        return false;
    }
    /// <summary>The dial went away, or comes back: it starts again with its layout and without movement.</summary>
    /// <summary>The dial shows this already, as it did on the page before.</summary>
    public static bool GoesOn(string id, string layout, string picture) => layout == Layout && Dials.TryAdd(id, new BoldDial { _laid = true, _last = picture });
    public static void Gone(string id) { if (Dials.TryRemove(id, out var d)) d._gone = true; }

    /// <summary>Shows this on a dial, and moves to it when something else was there.</summary>
    public static void Show(string id, JsonObject? settings, Func<JsonObject, Task> send, BoldModel model)
    {
        var d = Dials.GetOrAdd(id, _ => new BoldDial());
        bool start;
        lock (d._turn)
        {
            d._id = id; d._send = send; d._next = model; d.Look(settings);
            start = !d._running; d._running = true;
        }
        if (start) _ = Task.Run(d.Run);
    }

    private static readonly ConcurrentDictionary<string, long> Opened = new();
    /// <summary>An app was started: every dial that says it is closed says "Opening…", until it is open or after 20 seconds.</summary>
    public static void Opens(string app)
    {
        Opened[app] = Environment.TickCount64;
        foreach (var d in Dials.Values)
        {
            bool start;
            lock (d._turn) { start = d._next.App == app && !d._running; if (start) d._running = true; }
            if (start) _ = Task.Run(d.Run);
        }
    }
    private static BoldModel Now(BoldModel m) => m.Opening is { } o && Opened.TryGetValue(m.App, out var at) && Environment.TickCount64 - at < 20_000 ? o : m;

    /// <summary>How it looks at rest, for a preview and for tests.</summary>
    public static Bitmap Still(JsonObject? settings, BoldModel model)
    {
        var d = new BoldDial { _next = model }; d.Look(settings);
        lock (Pens) { d.Draw(); var p = d.A.Picture; d.A.G.Dispose(); return p; }
    }
    /// <summary>A few models after each other, each with the picture so many ms later; for tests.</summary>
    public static IEnumerable<Bitmap> Steps(JsonObject? settings, IEnumerable<(BoldModel Model, int After)> steps)
    {
        var d = new BoldDial { _clock = 0 }; d.Look(settings);
        foreach (var (model, after) in steps)
        {
            d._next = model;
            lock (Pens) { d.Draw(); d.A.Dispose(); d._clock += after; d.Draw(); d.A.G.Dispose(); }
            yield return d.A.Picture;
        }
    }

    private readonly object _turn = new();
    private string _id = "", _last = "";
    private Func<JsonObject, Task> _send = _ => Task.CompletedTask;
    private BoldModel _next = new();
    private bool _running, _laid;
    private volatile bool _gone;

    private async Task Run()
    {
        try
        {
            while (!_gone)
            {
                string png; BoldModel model;
                long began = Environment.TickCount64;
                lock (_turn) model = _next;
                lock (Pens) { try { Draw(model); png = A.Png(); } finally { A?.Dispose(); } }
                if (_gone) return;
                // A layout empties the dial, so only once its picture is ready.
                if (!_laid) { _laid = true; await _send(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = _id, ["payload"] = new JsonObject { ["layout"] = Layout } }); }
                if (png != _last) { _last = png; await _send(new JsonObject { ["event"] = "setFeedback", ["context"] = _id, ["payload"] = new JsonObject { ["canvas"] = png } }); }
                lock (_turn) if (!_busy && !Now(model).Moving && Environment.TickCount64 >= model.Until && model == _next) { _running = false; return; }
                await Task.Delay((int)Math.Clamp(42 - (Environment.TickCount64 - began), 8, 42));
            }
        }
        catch (Exception e) { PanelLog("bold dial: " + e); }
        lock (_turn) _running = false;
    }
    /// <summary>Where problems are told.</summary>
    public static Action<string> PanelLog { get; set; } = _ => { };

    // ---------- look ----------

    public enum Tones { Full, Less, None }
    public Tones Tone;
    public bool Rimmed = true;
    private void Look(JsonObject? s)
    {
        var tone = Text(s, ColorKey) switch { "less" => Tones.Less, "none" => Tones.None, _ => Tones.Full };
        bool rim = (Text(s, "rim") is "on" or "off" ? Text(s, "rim") : Text(s, "ring")) != "off"; // the Classic look has a ring of its own; "rim" goes first
        if (tone != Tone || rim != Rimmed) { Tone = tone; Rimmed = rim; _tweens.Clear(); _colors.Clear(); _swaps.Clear(); }
    }

    public static readonly Color Night = BoldArt.Hex("#0b0c0f"), Grey = BoldArt.Hex("#5b606c"), Red = BoldArt.Hex("#f23f43"), Green = BoldArt.Hex("#1ED760");
    private static Color H(string c) => BoldArt.Hex(c);
    private static Color Mix(Color a, Color b, double t) => BoldArt.Mix(a, b, t);
    private Color Ground1(Color k, double t) => Tone == Tones.Full ? Mix(k, Night, t) : H("#202228");
    private Color Ground2(Color k) => Tone == Tones.Full ? Mix(k, Night, .2) : H("#15161a");
    public Color Filled(Color k) => Tone switch { Tones.Full => Mix(k, Night, .6), Tones.Less => Mix(k, H("#2b2e35"), .3), _ => H("#40434c") };
    private Color Rim(Color k, Color? own, bool off) => Tone switch
    {
        Tones.Full => own ?? (off ? H("#3a3d46") : k),
        Tones.Less => own != null || k == Red || k == H("#ff4545") ? k : H("#3a3d46"),
        _ => own != null ? H("#f2f3f5") : H("#3f424b"),
    };
    /// <summary>The ground of a box, from light (top left, .45 or .22) to dark (.2).</summary>
    public Color Ground(Color k, double t) => t <= .2 ? Ground2(k) : Ground1(k, t);
    /// <summary>What is behind a small picture.</summary>
    public Color Deep(Color k) => Tone == Tones.Full ? Mix(k, Night, .16) : H("#101115");

    // ---------- movement: numbers, colors and what is there ----------

    private sealed class Tween { public double From, To, Now; public long Since = -99999; }
    private sealed class Shade { public Color From, To, Now; public long Since = -99999; }
    private sealed class Change { public string Key = ""; public Action Draw = () => { }; public Action? Old; public int? Number; public long Since = -99999; public int Way = 1; }
    private readonly Dictionary<string, Tween> _tweens = new();
    private readonly Dictionary<string, Shade> _colors = new();
    private readonly Dictionary<string, Change> _swaps = new();
    private bool _busy, _old;
    private long? _clock;
    public long Time => _clock ?? Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
    private static double Smooth(double p) => 1 - Math.Pow(1 - p, 3);
    private double Part(long since, int ms) { double p = Math.Clamp((Time - since) / (double)ms, 0, 1); if (p < 1) _busy = true; return p; }

    /// <summary>A number on its way to <paramref name="v"/>. A step below <paramref name="least"/> is taken at once.</summary>
    public double To(string id, double v, int ms = 220, double least = 0)
    {
        if (_old) return v;
        if (!_tweens.TryGetValue(id, out var t)) { _tweens[id] = new() { From = v, To = v, Now = v }; return v; }
        if (t.To != v) { bool small = Math.Abs(v - t.Now) < least; t.From = small ? v : t.Now; t.To = v; t.Since = small ? -99999 : Time; }
        return t.Now = t.From + (t.To - t.From) * Smooth(Part(t.Since, ms));
    }
    public double To(string id, bool v, int ms = 220) => To(id, v ? 1 : 0, ms);
    public Color To(string id, Color v, int ms = 300)
    {
        if (_old) return v;
        if (!_colors.TryGetValue(id, out var t)) { _colors[id] = new() { From = v, To = v, Now = v }; return v; }
        if (t.To != v) { t.From = t.Now; t.To = v; t.Since = Time; }
        double p = Part(t.Since, ms);
        return t.Now = p >= 1 ? v : Mix(t.To, t.From, Smooth(p));
    }
    public double Breath { get { if (_old) return 1; _busy = true; return .72 + .28 * Math.Sin(Time / 260.0); } }

    /// <summary>Something that becomes something else: it slides (sideways, or up with <paramref name="up"/>), springs open around a point, or fades over the old.</summary>
    public void Swap(string id, string key, Action draw, double w = 30, bool up = false, int? number = null, (double X, double Y)? pop = null, bool over = false, int ms = 260)
    {
        if (_old) { draw(); return; }
        if (!_swaps.TryGetValue(id, out var s)) { _swaps[id] = new() { Key = key, Draw = draw, Number = number }; draw(); return; }
        if (s.Key != key) { s.Old = s.Draw; s.Key = key; s.Since = Time; s.Way = number is { } n && s.Number is { } b && n < b ? -1 : 1; }
        s.Number = number; s.Draw = draw;
        if (s.Old is not { } old) { draw(); return; }
        double p = Part(s.Since, ms); if (p >= 1) { s.Old = null; draw(); return; }
        double q = Smooth(p);
        void Before(double opacity, Action how) { _old = true; A.Faded(opacity, how); _old = false; }
        if (over) { Before(1, old); A.Faded(q, draw); return; }
        if (pop is var (x, y))
        {
            void Around(double z, Action d) { var g = A.G.Save(); A.G.TranslateTransform((float)x, (float)y); A.G.ScaleTransform((float)z, (float)z); A.G.TranslateTransform((float)-x, (float)-y); d(); A.G.Restore(g); }
            Before(Math.Max(0, 1 - 2 * q), () => Around(1 - .4 * q, old));
            A.Faded(Math.Min(1, q * 1.6), () => Around(.55 + .45 * q + Math.Sin(p * Math.PI) * .16, draw));
            return;
        }
        void Aside(double m, Action d) { var g = A.G.Save(); A.G.TranslateTransform(up ? 0 : (float)m, up ? (float)m : 0); d(); A.G.Restore(g); }
        Before(Math.Max(0, 1 - 1.7 * q), () => Aside(-s.Way * w * q, old));
        A.Faded(q, () => Aside(s.Way * w * (1 - q), draw));
    }

    // ---------- drawing ----------

    public BoldArt A = null!;
    private void Draw() => Draw(_next);
    private void Draw(BoldModel m)
    {
        m = Now(m);
        _busy = false; A = new BoldArt();
        A.G.Clear(Color.Black);
        if (m.Whole) { m.Draw!(this); return; }
        // The word for a mute is not another screen than the number.
        var key = m.Kind + "|" + (m.Kind == BoldModel.Kinds.Media ? "" : m.Key);
        Box("", m.Color, 6 - 200 * m.Place, 200 * m.Dials - 12, () => Swap("_", key, () => Content(m), up: true, w: 10), m.Fill, m.Off, m.Dark, m.Rim, m.Behind);
    }

    /// <summary>The box with its color, its meter and its rim; what is in it can not get outside.</summary>
    public void Box(string n, Color k, double x, double w, Action draw, double? fill = null, bool off = false, bool dark = false, Color? rim = null, Action<BoldDial>? behind = null)
    {
        const double y = 8, h = 84, r = 14, line = 3;
        double was = _tweens.TryGetValue("fill" + n, out var had) ? had.Now : 0, d = fill is { } f ? To("fill" + n, double.IsFinite(f) ? Math.Clamp(f, 0, 1) : 0, 260, .012) : was, seen = To("seen" + n, fill != null);
        A.Inside(x, y, w, h, () =>
        {
            A.Gradient(x, y, w, h, To("g1" + n, off ? H("#1b1d22") : Ground1(k, fill == null && !dark ? .45 : .22)), To("g2" + n, off ? H("#15161a") : Ground2(k)));
            if (d > .002 && seen > .01) A.Rect(x, y, w * d, h, 0, To("g3" + n, Filled(k)), seen);
            behind?.Invoke(this);
            draw();
        });
        using var hole = BoldArt.Box(x, y, w, h, r); hole.AddRectangle(new RectangleF((float)x - 1, 7, (float)w + 2, 86));
        A.Fill(hole, Color.Black);
        if (Rimmed) A.RectLine(x + line / 2, y + line / 2, w - line, h - line, r - line / 2, To("rim" + n, Rim(k, rim, off)), line);
    }

    private void Content(BoldModel m)
    {
        const double x0 = 16, x1 = 184;
        switch (m.Kind)
        {
            case BoldModel.Kinds.Media:
            {
                const double s = 64, y = 18, tx = x0 + s + 9, room = x1 - tx;
                var key = m.Title + "|" + m.PictureKey;
                if (m.OwnPicture) m.Picture?.Invoke(this, x0, y, s, 8); else Swap("picture", m.PictureKey, () => m.Picture?.Invoke(this, x0, y, s, 8), number: m.Number, w: 16);
                TwoLines(tx, y + 14, m.Title, m.Below, room, m.Number, key, m.BelowMark, m.BelowColor, m.Left == "" && m.Playing == null && m.Second == null && m.Third == null && m.Dots == null ? y + s / 2 : null);
                // The time and the icons beside it have their middle at 75.
                if (m.Left != "") Swap("left", m.Playing != null ? "" : key, () =>
                {
                    double aside = m.Playing != null || m.Marked ? 4 : 0, size = m.Playing == null ? Math.Min(13.5, 13.5 * (room - aside) / BoldArt.Width(m.Left, 13.5, 600)) : 13.5;
                    A.Text(tx + aside, 79.7, size, m.Left, 600);
                }, number: m.Number, w: 22);
                double bx = x1;
                if (m.Playing is { } on) { double at = bx - 18; Swap("play", on ? "1" : "0", () => A.Icon(on ? Glyph.Pause : Glyph.Play, at, 69, 18, m.PlayColor), pop: (at + 9, 75)); bx -= 20; }
                foreach (var (name, icon) in new[] { ("second", m.Second), ("third", m.Third) })
                    if (icon != null) { double at = bx - 18; Swap(name, Glyphs.GetValue(icon, _ => new(Guid.NewGuid().ToString())).Value!, () => A.Icon(icon, at, 69.25, 17), pop: (at + 8.5, 75)); bx -= 20; }
                Dots(m, tx, 77);
                break;
            }
            case BoldModel.Kinds.Game:
            {
                const double s = 64, y = 18, tx = x0 + s + 9;
                m.Picture?.Invoke(this, x0, y, s, 8);
                A.Faded(m.Moving ? Breath : 1, () => TwoLines(tx, y + 14, m.Title, m.Below, x1 - tx, 0, m.Title));
                VolumeIcon(tx - 1, 65.5, 19, m.Word != "");
                var v = Math.Round(To("gv", m.Value ?? 0));
                Swap("gm", m.Word, () => { if (m.Word != "") A.Text(x1, 81, 18, m.Word, 600, 2); else A.Number(x1, 81, 18, $"{v}", "%", 2); }, up: true, w: 8);
                break;
            }
            case BoldModel.Kinds.Row:
                Row(m, x0, x1, 18, 42, 25.5);
                double hint = m.Hint == "" ? 0 : BoldArt.Width(m.Hint, 12.5) + 9;
                Swap("name", m.Title, () => A.Fitted(x0, 81.5, 16, m.Title, x1 - x0 - hint), number: m.At, w: 22);
                if (m.Hint != "") A.Text(x1, 81.5, 12.5, m.Hint, 400, 2, .8);
                break;
            case BoldModel.Kinds.List: Swap("list", m.PictureKey, () => List(m, 13, 187, 15), up: true, w: 20); break;
            case BoldModel.Kinds.Graph: GraphOf(m); break;
            case BoldModel.Kinds.Free: m.Draw?.Invoke(this); break;
            default: ValueOf(m); break;
        }
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Glyph, System.Runtime.CompilerServices.StrongBox<string>> Glyphs = new();

    private void VolumeIcon(double x, double y, double s, bool muted) => Swap("vi", muted ? "x" : "", () => A.Icon(muted ? Glyph.Muted : Glyph.Volume, x, y, s), pop: (x + s / 2, y + s / 2));

    /// <summary>A place among some: small dots, the chosen one larger.</summary>
    private void Dots(BoldModel m, double x, double y)
    {
        if (m.Dots is not var (count, at) || count < 2) return;
        double z = To("dots", at), step = Math.Min(11, 91.0 / count);
        for (int n = 0; n < count; n++) { double w = Math.Max(0, 1 - Math.Abs(n - z)); A.Circle(x + 3 + n * step, y, Math.Min(step / 2, 2.3 + 1.3 * w), Color.White, .4 + .6 * w); }
    }

    /// <summary>A title with a line below it; a title that is too long gets two lines.</summary>
    /// <param name="middle">Nothing stands below it: then the text has its middle there.</param>
    public void TwoLines(double x, double y, string a, string b, double room, int? number, string key, Action<BoldArt, double, double, double>? mark = null, Color? color = null, double? middle = null)
    {
        string[]? two = null;
        if (BoldArt.Shrink(a, 17, 600, room) <= 13.5 && a.Contains(' '))
        {
            var w = a.Split(' '); int n = 1;
            while (n < w.Length - 1 && BoldArt.Width(string.Join(' ', w[..(n + 1)]), 14.5, 600) <= room) n++;
            two = [string.Join(' ', w[..n]), string.Join(' ', w[n..])];
        }
        if (middle is { } at) y = at + (two != null ? b == "" ? 4 : -3.5 : b == "" ? 6 : -3);
        Swap("title", key, () => { if (two != null) { A.Fitted(x, y - 6, 14.5, two[0], room); A.Fitted(x, y + 8, 14.5, two[1], room); } else A.Fitted(x, y, 17, a, room); }, number: number, w: 22);
        double line = y + (two != null ? 21.5 : 17.5), aside = mark != null ? 15 : 0;
        Swap("below", key + b + aside + color, () => { mark?.Invoke(A, x + 5.5, line - 4.6, 5.5); A.Text(x + aside, line, 13.5, BoldArt.Fit(b, 13.5, color != null ? 600 : 400, room - aside), color != null ? 600 : 400, opacity: color != null ? 1 : .85, color: color); }, number: number, w: 22);
    }

    /// <summary>A number that counts to where it goes.</summary>
    private (string, string) Counting(BoldModel m)
    {
        if (m.Value is not { } value) return (m.Word, "");
        double v = Math.Round(To("value", value, 260));
        return v == 0 && m.Zero != "" ? (m.Zero, "") : ($"{v}", m.Unit);
    }
    private void ValueOf(BoldModel m)
    {
        var (v, unit) = Counting(m);
        double op = 1 - .45 * To("off", m.Off, 300);
        void Ico(double x, double y, double s)
        {
            if (m.DrawIcon != null) m.DrawIcon(this, x, y, s);
            else if (m.Icon != null) Swap("icon", m.IconKey + m.Off, () => A.Icon(m.Icon, x, y, s), pop: (x + s / 2, y + s / 2));
        }
        if (m.Label == "") { Ico(18, 33, 34); A.Number(184, 66, 46, v, unit, 2); return; }
        Ico(16, 17, 23);
        A.Faded(op, () =>
        {
            bool icon = m.Icon != null || m.DrawIcon != null;
            Swap("label", m.Label, () => A.Fitted(icon ? 46 : 16, 34, 16, m.Label, icon ? 139 : 168), up: true, w: 8);
            // a word as large as the number, unless it is a long one
            double size = m.Value != null ? 40 : BoldArt.Shrink(v, v.Length > 6 ? 30 : 40, 600, 169);
            A.Number(15, 82, size, v, unit);
            if (m.Sub != "") { double room = 169 - BoldArt.Width(v, size, 600) - BoldArt.Width(unit, size * .55, 600) - 8; Swap("sub", m.Sub, () => A.Text(184, 82, 14, BoldArt.Fit(m.Sub, 14, 400, room), side: 2, opacity: .9), up: true, w: 8); }
        });
    }

    /// <summary>A row of pictures with the chosen one large; the row moves along.</summary>
    private void Row(BoldModel m, double x0, double x1, double y, double large, double small)
    {
        const double g = 6; int n = Math.Min(5, m.Count); if (n == 0) return;
        double z = To("row", m.At, 260), f = To("rowf", Math.Clamp(m.At - 2, 0, Math.Max(0, m.Count - n)), 260);
        double Size(int i) => small + (large - small) * Math.Max(0, 1 - Math.Abs(i - z));
        double Sum(double q) { double s = 0; for (int i = 0; i < (int)q; i++) s += Size(i) + g; return s + (q - (int)q) * (Size((int)q) + g); }
        double from = Sum(f), side = (x1 - x0 - (n * small + (large - small) + (n - 1) * g)) / 2;
        A.Inside(x0 - 3, 0, x1 - x0 + 6, 100, () =>
        {
            for (int i = (int)f; i < Math.Min(m.Count, (int)Math.Ceiling(f) + n); i++)
            {
                double s = Size(i), w = (s - small) / (large - small), x = x0 + side + Sum(i) - from, yy = y + (large - s) / 2;
                A.Faded(.62 + .38 * w, () => m.Tile!(this, i, x, yy, s, s * .17));
                if (w > .02) A.RectLine(x - .3, yy - .3, s + .6, s + .6, s * .17 + .3, Color.White, 2.4, w);
            }
        });
    }

    /// <summary>Three lines of a list: the name on the left, its value on the right; the chosen one is higher.</summary>
    private void List(BoldModel m, double x0, double x1, double y0)
    {
        const double high = 36, low = 16.5; var rows = m.Lines; int n = Math.Min(3, rows.Count); if (n == 0) return;
        double z = To("lz", m.At), f = To("lf", Math.Clamp(m.At - 1, 0, Math.Max(0, rows.Count - n)));
        bool more = rows.Count > 3; double right = more ? x1 - 7 : x1;
        double W(int i) => Math.Max(0, 1 - Math.Abs(i - z)); double Tall(int i) => low + (high - low) * W(i);
        double Sum(double q) { double s = 0; for (int i = 0; i < (int)q; i++) s += Tall(i) + .8; return s + (q - (int)q) * (Tall((int)q) + .8); }
        double from = Sum(f), by = y0 + Sum(z) - from; var bar = Mix(m.Color, Color.White, .9);
        A.Inside(x0, y0 - 1, x1 - x0, 72.5, () =>
        {
            A.Rect(x0, by, right - x0, high, 7, Color.White, .15);
            for (int i = (int)f; i < Math.Min(rows.Count, (int)Math.Ceiling(f) + n); i++)
            {
                var q = rows[i]; double v = W(i), y = y0 + Sum(i) - from, hh = Tall(i), s = 12.5 + 4 * v, tx = x0 + 7 + (q.Picture != null ? 16 + 16 * v : 0), my = y + hh / 2;
                double rs = 12 + 3 * v, room = right - tx - (q.Below != "" ? 8 : q.Right == "" ? 8 : BoldArt.Width(q.Right, rs, 600) + 14), size = BoldArt.Shrink(q.Name, s, 600, room);
                A.Faded(Math.Clamp(Math.Min(i - f + 1, f + n - i), 0, 1) * (.72 + .28 * v), () =>
                {
                    if (q.Part is { } part) A.Rect(x0, y + 1, (right - x0) * part, hh - 2, 4 + 3 * v, bar, .22 + .26 * v);
                    q.Picture?.Invoke(this, x0 + 5, my - (6 + 8 * v), 12 + 16 * v);
                    A.Text(tx, my + s * .35 - (q.Below != "" ? 7 * v : 0), size, BoldArt.Fit(q.Name, size, 600, room), 600);
                    if (q.Below == "") A.Text(right - 7, my + rs * .35, rs, q.Right, 600, 2, .9);
                    else if (v > .3)
                    {
                        double e = (v - .3) / .7; A.Text(tx, my + 14, 12, BoldArt.Fit(q.Below, 12, 400, right - tx - 12 - BoldArt.Width(q.Right, 12, 600)), opacity: e * .8);
                        A.Text(right - 7, my + 14, 12, q.Right, 600, 2, e);
                    }
                });
            }
        });
        if (!more) return;
        A.Rect(x1 - 3, y0, 3, 71, 1.5, Color.White, .18); A.Rect(x1 - 3, y0 + 51 * z / (rows.Count - 1), 3, 20, 1.5, Color.White);
    }

    private void GraphOf(BoldModel m)
    {
        var k = Mix(m.Color, Color.White, .85);
        Swap("graph", m.PictureKey, () => Curve(m.Points, k, 44, 94, .5), over: true);
        if (m.Two is var (down, up)) { A.Arrow(17, 19, Color.White, false); A.Number(35, 35, 20, down, m.Unit); A.Arrow(109, 19, Color.White, true); A.Number(127, 35, 20, up, m.Unit); return; }
        var v = m.Word != "" ? m.Word : $"{Math.Round(To("value", m.Value ?? 0, 500))}";
        A.Number(184, 40, 32, v, m.Unit, 2);
        A.Fitted(17, 34, 16, m.Label + (m.Sub != "" ? " · " + m.Sub : ""), 159 - BoldArt.Width(v, 32, 600) - BoldArt.Width(m.Unit, m.Unit == "°" ? 32 : 17.6, 600));
    }
    /// <summary>A filled graph over the whole width; <paramref name="points"/> are 0-1, a negative one is a gap.</summary>
    public void Curve(IReadOnlyList<double> points, Color k, double y0, double y1, double opacity)
    {
        if (points.Count < 2) return;
        double top = Math.Max(.3, points.Max()) * 1.05;
        var run = new List<PointF>();
        void Done()
        {
            if (run.Count > 1)
            {
                using var area = new System.Drawing.Drawing2D.GraphicsPath(); area.AddLines(run.ToArray()); area.AddLine(run[^1].X, 92, run[0].X, 92); area.CloseFigure();
                var s = A.G.Save(); A.G.SetClip(area, System.Drawing.Drawing2D.CombineMode.Intersect); A.Fade(6, y0, 188, 92 - y0, k, opacity, .05); A.G.Restore(s);
                using var line = new System.Drawing.Drawing2D.GraphicsPath(); line.AddLines(run.ToArray()); A.Line(line, k, 2.2);
            }
            run.Clear();
        }
        for (int i = 0; i < points.Count; i++)
            if (points[i] < 0) Done(); else run.Add(new PointF((float)(7 + i * 186.0 / (points.Count - 1)), (float)(y1 - 4 - points[i] / top * (y1 - y0 - 6))));
        Done();
    }

    // ---------- pictures with something on them ----------

    /// <summary>The edge of a small picture, in the color of the dial.</summary>
    public void Edge(double x, double y, double s, double r, Color k)
    {
        if (Tone == Tones.None) A.RectLine(x + .75, y + .75, s - 1.5, s - 1.5, r - .5, H("#8b8f99"), 1.5); else A.RectLine(x + 1, y + 1, s - 2, s - 2, r - .5, BoldArt.Bright(k), 2.6);
    }
    /// <summary>A picture with the color of the dial around it, and the small logo of an app on its corner; what is under the logo gives way.</summary>
    public void Framed(Bitmap? picture, double x, double y, double s, double r, Color k, Action<BoldArt, double, double, double>? mark = null, Action<BoldArt>? instead = null, double edge = 1, double size = 1, Action<BoldArt, double, double, double>? top = null, (Color Color, double Width)? line = null)
    {
        void Draw(BoldArt a)
        {
            if (picture != null) a.Image(picture, x, y, s, s, r);
            else { a.Rect(x, y, s, s, r, H("#2b2d33")); instead?.Invoke(a); }
            if (edge <= .01) return;
            if (line is { } own) { if (own.Width > 0) a.RectLine(x + own.Width / 2, y + own.Width / 2, s - own.Width, s - own.Width, r - own.Width / 2 + .8, own.Color, own.Width, edge); return; }
            if (Tone == Tones.None) a.RectLine(x + .75, y + .75, s - 1.5, s - 1.5, r - .5, H("#8b8f99"), 1.5, edge); else a.RectLine(x + 1, y + 1, s - 2, s - 2, r - .5, BoldArt.Bright(k), 2.6, edge);
        }
        if (mark == null && top == null) { Draw(A); return; }
        // One in the corner at the bottom, and one at the top left.
        double q = (s < 45 ? 7 : 8.5) * size, mx = x + s - q * .45, my = y + s - q * .45, t = 7.5, tx = x + t * .55, ty = y + t * .55;
        A.Layer(x - 2, y - 2, s + 4, s + 4, a => { Draw(a); if (mark != null) a.Hole(mx, my, q + 2.4); if (top != null) a.Hole(tx, ty, t + 2.2); });
        mark?.Invoke(A, mx, my, q); top?.Invoke(A, tx, ty, t);
    }
    public static Action<BoldArt, double, double, double> Mark(Bitmap? logo) => (a, x, y, r) => a.Logo(logo, x, y, r * 2.1, r * 2.1);
    /// <summary>A white logo with nothing behind it; these pictures have space around the logo.</summary>
    /// <param name="up">How far the middle of its circle is below the middle of the picture, for a logo that is a circle without its bottom (a part of the picture).</param>
    public static Action<BoldArt, double, double, double> WhiteMark(Bitmap logo, double up = 0) => (a, x, y, r) => a.Logo(logo, x, y - up * r * 2 / .74, r * 2 / .74, r * 2 / .74);
    private const string Spotify = "M12 0C5.4 0 0 5.4 0 12s5.4 12 12 12 12-5.4 12-12S18.66 0 12 0zm5.521 17.34c-.24.359-.66.48-1.021.24-2.82-1.74-6.36-2.101-10.561-1.141-.418.122-.779-.179-.899-.539-.12-.421.18-.78.54-.9 4.56-1.021 8.52-.6 11.64 1.32.42.18.479.659.301 1.02zm1.44-3.3c-.301.42-.841.6-1.262.3-3.239-1.98-8.159-2.58-11.939-1.38-.479.12-1.02-.12-1.14-.6-.12-.48.12-1.021.6-1.141C9.6 9.9 15 10.561 18.72 12.84c.361.181.54.78.241 1.2zm.12-3.36C15.24 8.4 8.82 8.16 5.16 9.301c-.6.179-1.2-.181-1.38-.721-.18-.601.18-1.2.72-1.381 4.26-1.26 11.28-1.02 15.721 1.621.539.3.719 1.02.419 1.56-.299.421-1.02.599-1.559.3z";
    public static void SpotifyMark(BoldArt a, double x, double y, double r, Color? k = null) => a.At(x - r, y - r, r / 12, () => a.Path(Spotify, k ?? Color.White));
    public static void SpotifyMark(BoldArt a, double x, double y, double r) => SpotifyMark(a, x, y, r, null);

    /// <summary>A small picture of an icon, for what has no picture of its own.</summary>
    public static Action<BoldDial, double, double, double, double> Tile(Glyph icon, Color k, double opacity = 1) => (d, x, y, s, r) =>
    {
        d.A.Rect(x, y, s, s, r, d.Deep(k)); d.A.Icon(icon, x + s * .22, y + s * (icon == Glyph.Play ? .31 : .22), s * .56, opacity: opacity); d.Edge(x, y, s, r, k);
    };
    public static Action<BoldDial, double, double, double, double> Photo(Bitmap? picture, Color k, Glyph? or = null, Action<BoldArt, double, double, double>? mark = null) => (d, x, y, s, r) =>
        d.Framed(picture, x, y, s, r, k, mark, a => a.Icon(or ?? Glyph.Note, x + s * .25, y + s * .25, s * .5));
    /// <summary>An app that is not open: the same on every dial, with its own icon, its name and how to open it.</summary>
    public static BoldModel Closed(string name, Bitmap? logo, string below = "Press to open", Glyph? or = null, bool opening = false, Action<BoldDial, double, double, double>? draw = null) => new()
    {
        App = name, Opening = opening ? null : Closed(name, logo, below, or, true, draw),
        Kind = BoldModel.Kinds.Media, Color = Grey, Off = true, Title = name, Below = opening ? "Opening…" : below, PictureKey = "closed " + name + (logo == null), OwnPicture = true, Moving = opening,
        Picture = (d, x, y, s, r) =>
        {
            d.A.Rect(x, y, s, s, r, d.Deep(Grey));
            d.A.Faded(opening ? d.Breath : 1, () =>
            {
                if (logo != null) d.A.Logo(logo, x + s / 2, y + s / 2, s * .72, s * .72); else if (draw != null) draw(d, x + s / 2, y + s / 2, s * .8); else d.A.Icon(or ?? Glyph.Power, x + s * .22, y + s * .22, s * .56);
            });
            d.Edge(x, y, s, r, Grey);
        },
    };

    // ---------- lamps ----------

    private static readonly Dictionary<string, (double X, double Y, double Height, string Path)> Lamps = new()
    {
        ["bulb"] = (72, 60.5, 85, "M72 18a31 31 0 0 0-19 55.5c4 3.5 6 7 6.5 11.5h25c.5-4.5 2.5-8 6.5-11.5A31 31 0 0 0 72 18zM63 88.5h18a3 3 0 0 1 0 6H63a3 3 0 0 1 0-6zM66 97.5h12a3 3 0 0 1 0 6H66a3 3 0 0 1 0-6z"),
        ["ceiling"] = (72, 37, 80, "M69.5 6h5v18h-5zM34 56a38 32 0 0 1 76 0zM61.500 61h21a3.500 3.500 0 0 1 0 7h-21a3.500 3.500 0 0 1 0-7z"),
        ["strip"] = (72, 57, 112, "M29 46h86a11 11 0 0 1 0 22H29a11 11 0 0 1 0-22z"),
        ["table"] = (72, 61, 82, "M54 22h36l14 40H40zM69 62h6v31h-6zM55.500 93h33a3.500 3.500 0 0 1 0 7h-33a3.500 3.500 0 0 1 0-7z"),
    };
    /// <summary>A lamp in a circle that lights up.</summary>
    public void Lamp(string kind, double x, double y, double r, bool on)
    {
        double v = To("lamp", on, 320);
        if (!Lamps.TryGetValue(kind, out var l)) l = Lamps["bulb"];
        A.Circle(x, y, r, Color.White, .06 + .15 * v);
        double z = r * (kind == "strip" ? 1.35 : 1.28) / l.Height;
        A.At(x - l.X * z, y - l.Y * z, z, () => A.Path(l.Path, Mix(Color.White, H("#8b8f99"), v)));
    }
}

#if !NOBLOCK
internal static partial class Block
{
    static partial void DialGone(string id) => BoldDial.Gone(id);
    static partial void DialGoesOn(string id, string layout, string picture, ref bool done) => done = BoldDial.GoesOn(id, layout, picture);
}
#endif
