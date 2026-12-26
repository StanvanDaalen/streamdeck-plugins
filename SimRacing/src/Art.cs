using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace SimRacing;

internal static class Art
{
    public static readonly Color Ink = Color.White, Dim = Color.FromArgb(158, 162, 172), Back = Color.FromArgb(16, 16, 20), Off = Color.FromArgb(70, 73, 82), Track = Color.FromArgb(52, 54, 62),
        Good = Hex("#43C463"), Warm = Hex("#FF9F2E"), Hot = Hex("#FF4545"), Cold = Hex("#4AA3FF"), Purple = Hex("#B45CFF"), Yellow = Hex("#FFD21F");
    private const string Dash = "–";
    private const int K = 144;

    private static Color Hex(string s) => ColorTranslator.FromHtml(s);

    // ---------- keys ----------

    private static string Key(Color edge, Action<Graphics> draw, bool filled = false)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = Open(b)) { Tile(g, edge, filled); draw(g); }
        return Url(b);
    }

    private static void Tile(Graphics g, Color c, bool filled)
    {
        using var tile = Rounded(new RectangleF(0, 0, K, K), 20);
        g.SetClip(tile);
        g.Clear(Back);
        if (filled) using (var lit = new LinearGradientBrush(new PointF(0, -1), new PointF(0, K + 1), c, Mix(c, Back, .42f))) g.FillRectangle(lit, 0, 0, K, K);
        else using (var wash = new LinearGradientBrush(new PointF(0, -1), new PointF(0, K), Color.FromArgb(46, c), Color.FromArgb(0, c))) g.FillRectangle(wash, 0, 0, K, K);
        g.ResetClip();
        using var path = Rounded(new RectangleF(2, 2, K - 4, K - 4), 18);
        using var pen = new Pen(filled ? Mix(c, Color.White, .45f) : c, 4);
        g.DrawPath(pen, path);
    }

    /// <summary>No game, or not in a car: the picture of the key, gray.</summary>
    public static string Idle(string icon, string note = "") => Key(Off, g =>
    {
        Icon(g, icon, new RectangleF(40, note.Length > 0 ? 22 : 40, 64, 64), Dim);
        if (note.Length > 0) Lines(g, note, new RectangleF(10, 92, K - 20, 42), Dim, 17);
    });

    public static string LapsLeft(RaceState s, Tracker t, double warm, double hot)
    {
        var left = t.LapsLeft(s);
        bool energy = left?.Energy ?? s.Energy != null;
        double? part = energy ? s.Energy : s.Fuel / s.FuelTank;
        var c = left is not { } l ? Off : l.Laps <= hot ? Hot : l.Laps <= warm ? Warm : Good;
        return Key(c, g =>
        {
            Text(g, energy ? "ENERGY" : "FUEL", new RectangleF(12, 11, K - 24, 24), Dim, 19);
            // Rounded down: 3.9 laps is not 4.
            string big = left is not { } x ? Dash : x.Laps < 10 ? (Math.Floor(x.Laps * 10) / 10).ToString("0.0") : Math.Floor(x.Laps).ToString("0");
            Text(g, big, new RectangleF(8, 32, K - 16, 62), left != null && c != Good ? c : Ink, 60);
            Text(g, left != null ? "laps left" : energy ? $"{s.Energy * 100:0}%" : s.Fuel is { } f ? $"{f:0.0} L" : "", new RectangleF(12, 92, K - 24, 24), Dim, 19);
            Bar(g, new RectangleF(16, 121, K - 32, 8), part ?? 0, left == null ? Dim : c);
        });
    }

    public static string Rows(string title, Color c, params (string Left, string Right)[] rows) => Key(c, g =>
    {
        Text(g, title, new RectangleF(13, 9, K - 26, 24), c == Off ? Dim : c, 18, StringAlignment.Near);
        float h = Math.Min(98f / rows.Length, 27);
        for (int i = 0; i < rows.Length; i++)
        {
            var r = new RectangleF(13, 36 + i * h, K - 26, h);
            float size = Math.Min(20, h * .88f);
            Text(g, rows[i].Right, r, Ink, size, StringAlignment.Far);
            Text(g, rows[i].Left, r with { Width = r.Width - Width(g, rows[i].Right, size) - 6 }, Dim, size, StringAlignment.Near);
        }
    });

    public static readonly string[] Corners = ["FL", "FR", "RL", "RR"];

    /// <summary>Only colored when the game tells what the best temperature is.</summary>
    private static Color Heat(double t, double? optimal) => optimal is not { } best ? Dim : t > best + 20 ? Hot : t > best + 10 ? Warm : t < best - 20 ? Cold : Good;

    private static (string Text, Color Color) TyreValue(Tyre t, string show, string unit) => show switch
    {
        _ when t.Broken => ("FLAT", Hot),
        "tread" => t.Tread is { } w ? ($"{Math.Floor(w * 100):0}%", w < .3 ? Hot : w < .5 ? Warm : Good) : (Dash, Off),
        "pressure" => t.Pressure is { } p ? (unit switch { "psi" => (p * .1450377).ToString("0.0"), "bar" => (p / 100).ToString("0.00"), _ => p.ToString("0") }, Dim) : (Dash, Off),
        "brakes" => t.Brake is { } b ? ($"{b:0}°", b > 850 ? Hot : b > 700 ? Warm : b < 150 ? Cold : Good) : (Dash, Off),
        _ => t.Temp is { } x ? ($"{x:0}°", Heat(x, t.Optimal)) : (Dash, Off),
    };

    public static string Tyres(RaceState s, string show, string unit)
    {
        var tyres = s.Tyres.Select(t => TyreValue(t, show, unit)).ToArray();
        var edge = tyres.Any(t => t.Color == Hot) ? Hot : tyres.Any(t => t.Color == Warm) ? Warm : Dim;
        string title = show switch { "tread" => "TREAD", "pressure" => unit, "brakes" => "BRAKES", _ => "TYRES" };
        return Key(edge, g =>
        {
            Text(g, title, new RectangleF(10, 9, K - 20, 22), Dim, 17);
            if (s.Tyres.Select(t => t.Compound).Distinct().ToArray() is [{ Length: > 0 } one]) Compound(g, one, new PointF(122, 20), 9);
            for (int i = 0; i < tyres.Length && i < 4; i++)
            {
                var r = new RectangleF(12 + i % 2 * 62, 34 + i / 2 * 50, 58, 46);
                using var p = Rounded(r, 9);
                using (var fill = new SolidBrush(Color.FromArgb(tyres[i].Color == Dim ? 40 : 70, tyres[i].Color))) g.FillPath(fill, p);
                using (var pen = new Pen(tyres[i].Color, 2.5f)) g.DrawPath(pen, p);
                Text(g, tyres[i].Text, r with { X = r.X + 3, Width = r.Width - 6 }, Ink, 24);
            }
        });
    }

    /// <summary>One tyre on a key. The tyre is drawn on its own side of the car, so four keys together look like the car from above.</summary>
    public static string Tyre(Tyre t, int corner, string show, string unit)
    {
        var (big, color) = TyreValue(t, show, unit);
        bool left = corner % 2 == 0;
        return Key(color == Dim ? Dim : color, g =>
        {
            // The tyre: its width in bands with the temperature of the rubber there, and how much tread is left as its height.
            var r = new RectangleF(left ? 14 : K - 14 - 38, 16, 38, K - 32);
            using var shape = Rounded(r, 11);
            using (var rubber = new SolidBrush(Color.FromArgb(38, 40, 46))) g.FillPath(rubber, shape);
            var state = g.Save();
            g.SetClip(shape);
            float worn = r.Height * (float)(1 - Math.Clamp(t.Tread ?? 1, 0, 1)), top = r.Y + worn, band = r.Width / 3;
            for (int i = 0; i < 3; i++)
            {
                var c = t.Broken ? Hot : t.Surface.Length == 3 ? Heat(t.Surface[i], t.Optimal) : t.Temp is { } x ? Heat(x, t.Optimal) : Off;
                using var fill = new LinearGradientBrush(new PointF(0, r.Y - 1), new PointF(0, r.Bottom + 1), c, Mix(c, Back, .45f));
                g.FillRectangle(fill, r.X + i * band, top, band + .5f, r.Bottom - top);
            }
            using (var groove = new Pen(Back, 2.5f)) for (int i = 1; i < 3; i++) g.DrawLine(groove, r.X + i * band, r.Y, r.X + i * band, r.Bottom);
            g.Restore(state);
            using (var rim = new Pen(Color.FromArgb(110, Color.White), 2)) g.DrawPath(rim, shape);

            float x0 = left ? 60 : 12, w = K - 72;
            Text(g, Corners[corner], new RectangleF(x0, 13, w - 24, 24), Dim, 20, left ? StringAlignment.Near : StringAlignment.Near);
            Compound(g, t.Compound, new PointF(x0 + w - 12, 25), 11);
            Text(g, big, new RectangleF(x0 - 2, 40, w + 4, 46), color is var k && (k == Hot || k == Warm || k == Cold) ? k : Ink, 40);
            // The two others you want to know, small.
            string[] rest = show switch { "tread" => ["temp", "pressure"], "pressure" => ["temp", "tread"], "brakes" => ["temp", "tread"], _ => ["tread", "pressure"] };
            for (int i = 0; i < 2; i++)
            {
                var (text, c) = TyreValue(t with { Broken = false }, rest[i], unit);
                Text(g, text, new RectangleF(x0, 88 + i * 21, w, 21), c == Hot || c == Warm || c == Cold ? c : Dim, 19);
            }
        });
    }

    /// <summary>The compound as on the side of a real tyre: soft red, medium yellow, hard white, wet blue.</summary>
    private static void Compound(Graphics g, string c, PointF at, float radius)
    {
        if (c.Length == 0) return;
        var color = c switch { "S" => Hot, "M" => Yellow, "W" => Cold, _ => Color.White };
        using var pen = new Pen(color, radius * .24f);
        g.DrawEllipse(pen, at.X - radius, at.Y - radius, radius * 2, radius * 2);
        Text(g, c, new RectangleF(at.X - radius, at.Y - radius, radius * 2, radius * 2), Color.White, radius * 1.25f);
    }

    private static Color Mix(Color a, Color b, float part) => Color.FromArgb((int)(a.R + (b.R - a.R) * part), (int)(a.G + (b.G - a.G) * part), (int)(a.B + (b.B - a.B) * part));

    public static string Position(RaceState s, bool inClass)
    {
        int place = inClass ? s.ClassPlace : s.Place, cars = inClass ? s.ClassCars : s.Cars;
        string Of(Gap? x) => x == null ? Dash : x.Laps > 0 ? $"{x.Laps} L" : x.Seconds is { } v ? v >= 100 ? v.ToString("0") : v.ToString("0.0") : Dash;
        return Key(place == 1 ? Yellow : Dim, g =>
        {
            Text(g, inClass ? "CLASS" : "OVERALL", new RectangleF(12, 9, K - 24, 20), Dim, 16);
            Text(g, place > 0 ? "P" + place : Dash, new RectangleF(8, 25, K - 16, 54), Ink, 50);
            var up = new RectangleF(14, 80, K - 28, 26); var down = up with { Y = 106 };
            Arrow(g, new PointF(24, 93), true, Dim); Arrow(g, new PointF(24, 119), false, Dim);
            Text(g, Of(inClass ? s.ClassAhead : s.Ahead), up, Ink, 25, StringAlignment.Far);
            Text(g, Of(inClass ? s.ClassBehind : s.Behind), down, Ink, 25, StringAlignment.Far);
        });
    }

    public static string Clock(double seconds) => seconds >= 3600 ? $"{(int)seconds / 3600}:{(int)seconds / 60 % 60:00}:{(int)seconds % 60:00}" : $"{(int)seconds / 60}:{(int)seconds % 60:00}";
    public static string LapTime(double? v) => v is { } s ? $"{(int)(s / 60)}:{s - (int)(s / 60) * 60:00.000}" : Dash;

    private static readonly Dictionary<RaceFlag, Bitmap> Cloths = new();

    /// <summary>The flag itself as waving cloth over the top of the key; its lower edge waves too.</summary>
    private static Bitmap Cloth(RaceFlag flag)
    {
        if (Cloths.TryGetValue(flag, out var done)) return done;
        var c = flag switch { RaceFlag.Blue => Hex("#1F6DFF"), RaceFlag.Yellow or RaceFlag.FullCourseYellow => Hex("#FFCC00"), RaceFlag.Red => Hex("#EE1C25"), RaceFlag.Green => Hex("#1FB954"), _ => Color.White };
        // Green is how it should be: a strip. The others fill most of the key.
        float height = flag == RaceFlag.Green ? 46 : 92;
        var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        for (int x = 0; x < K; x++)
        {
            double a = x / (double)K * Math.PI * 2 * 1.25 + .5, wave = Math.Sin(a) * 6, light = 1 + Math.Cos(a) * .22;
            for (int y = 0; y < K; y++)
            {
                double v = y - wave, over = height - v; // over: how far above the lower edge, to soften it
                if (over <= 0) continue;
                var p = flag != RaceFlag.Checkered ? c : ((int)Math.Floor(x / 20.6) + (int)Math.Floor((v + 40) / 20.6)) % 2 == 0 ? Color.FromArgb(24, 24, 28) : Color.FromArgb(238, 238, 242);
                double l = light * (1.06 - .16 * Math.Clamp(v / height, 0, 1));
                int Of(int part) => (int)Math.Clamp(l <= 1 ? part * l : part + (255 - part) * (l - 1), 0, 255);
                b.SetPixel(x, y, Color.FromArgb((int)(255 * Math.Min(1, over)), Of(p.R), Of(p.G), Of(p.B)));
            }
        }
        return Cloths[flag] = b;
    }

    public static string Flag(RaceState s)
    {
        string left = s.RaceLaps is { } total ? Math.Max(0, total - s.Laps).ToString() : s.TimeLeft is { } t ? Clock(t) : Dash;
        string unit = s.RaceLaps != null ? "laps to go" : "left";
        var edge = s.Flag switch { RaceFlag.Blue => Hex("#1F6DFF"), RaceFlag.Yellow or RaceFlag.FullCourseYellow => Hex("#FFCC00"), RaceFlag.Red => Hex("#EE1C25"), RaceFlag.Green => Good, RaceFlag.Checkered => Color.White, _ => Off };
        return Key(edge, g =>
        {
            if (s.Flag != RaceFlag.None)
            {
                using var inside = Rounded(new RectangleF(0, 0, K, K), 20);
                var state = g.Save();
                g.SetClip(inside);
                g.DrawImage(Cloth(s.Flag), 0, 0, K, K);
                g.Restore(state);
                using var frame = Rounded(new RectangleF(2, 2, K - 4, K - 4), 18);
                using var pen = new Pen(edge, 4);
                g.DrawPath(pen, frame);
            }
            switch (s.Flag)
            {
                case RaceFlag.None:
                    Lines(g, s.FlagNote, new RectangleF(10, 16, K - 20, 40), Dim, 22);
                    break;
                case RaceFlag.FullCourseYellow:
                    // What matters behind it is the pit lane: red closed, green open.
                    Text(g, "FCY", new RectangleF(8, 8, K - 16, 48), Color.FromArgb(24, 22, 12), 46);
                    if (s.FlagNote != "FCY") Pill(g, s.FlagNote, new RectangleF(12, 58, K - 24, 25), s.FlagNote switch { "PITS CLOSED" => Hex("#C4161C"), "PITS OPEN" => Hex("#128A3E"), _ => Color.FromArgb(24, 22, 12) });
                    break;
                case RaceFlag.Checkered:
                    Text(g, "FINISH", new RectangleF(8, 101, K - 16, 34), Ink, 32);
                    return;
            }
            bool strip = s.Flag is RaceFlag.Green or RaceFlag.None;
            Text(g, left, strip ? new RectangleF(8, 58, K - 16, 48) : new RectangleF(8, 101, K - 16, 34), Ink, strip ? 40 : 32);
            if (strip) Text(g, unit, new RectangleF(8, 104, K - 16, 24), Dim, 18);
        });
    }

    private static void Pill(Graphics g, string t, RectangleF r, Color c)
    {
        using var p = Rounded(r, 8);
        using var fill = new SolidBrush(c);
        g.FillPath(fill, p);
        Text(g, t, r with { X = r.X + 5, Width = r.Width - 10 }, Color.White, 18);
    }

    public static string Laps(RaceState s)
    {
        var c = !s.LapValid ? Hot : s.Delta is not { } d ? Dim : d <= 0 ? Good : Warm;
        return Key(c, g =>
        {
            Text(g, s.LapValid ? "DELTA" : "INVALID", new RectangleF(12, 10, K - 24, 22), s.LapValid ? Dim : Hot, 18);
            Text(g, s.Delta is { } x ? (x <= 0 ? "−" : "+") + Math.Abs(x).ToString(Math.Abs(x) < 10 ? "0.00" : "0.0") : Dash, new RectangleF(8, 30, K - 16, 46), s.Delta == null ? Ink : c, 42);
            var r = new RectangleF(12, 80, K - 24, 26);
            Text(g, "Last", r, Dim, 17, StringAlignment.Near); Text(g, LapTime(s.Last), r, Ink, 20, StringAlignment.Far);
            r.Y += 27;
            Text(g, "Best", r, Dim, 17, StringAlignment.Near); Text(g, LapTime(s.Best), r, Purple, 20, StringAlignment.Far);
        });
    }

    /// <summary>A key that presses something in the game. On: bright; off: dark; note: a word when the state needs one.</summary>
    public static string Button(string icon, bool on, Color color, string note = "") => Key(on ? color : Off, g =>
    {
        var ink = on ? color == Yellow || color == Warm ? Color.Black : Color.White : Dim;
        Icon(g, icon, note.Length > 0 ? new RectangleF(42, 20, 60, 60) : new RectangleF(34, 34, 76, 76), ink);
        if (note.Length > 0) Text(g, note, new RectangleF(8, 94, K - 16, 32), ink, 24);
    }, on);

    // ---------- dials: 200 x 100, drawn at twice that size ----------

    public static string DialIdle(string title, string note) => Dial(g =>
    {
        Text(g, title, new RectangleF(12, 14, 176, 20), Dim, 15);
        Text(g, note, new RectangleF(12, 42, 176, 28), Dim, 17);
    });

    public static string Setting(CarSetting set, CarValue? v, double? start, int index, int count, string? warning, bool busy)
    {
        return Dial(g =>
        {
            Text(g, set.Name, new RectangleF(12, 9, 176, 18), Dim, 14);
            string text = v == null ? Dash : v.Max == null ? v.Now.ToString("0.0") : v.Now.ToString("0");
            bool changed = v != null && start is { } a && Math.Abs(a - v.Now) > 0.04;
            Text(g, text + (v != null ? set.Unit : ""), new RectangleF(12, 25, 176, 38), v == null ? Dim : Ink, 34);
            if (changed)
            {
                double d = v!.Now - start!.Value;
                Text(g, (d > 0 ? "+" : "−") + Math.Abs(d).ToString(v.Max == null ? "0.0" : "0"), new RectangleF(140, 30, 48, 28), Warm, 16, StringAlignment.Far);
            }
            if (warning != null) Text(g, warning, new RectangleF(10, 66, 180, 16), Hot, 13);
            else if (v is { Max: { } max } && max <= 24)
            {
                // One block per step.
                float w = 170f / max;
                for (int i = 0; i < max; i++)
                {
                    using var p = Rounded(new RectangleF(15 + i * w + 1, 69, w - 2, 8), 2.5f);
                    using var b = new SolidBrush(i < v.Now ? busy ? Warm : Ink : Track);
                    g.FillPath(b, p);
                }
            }
            else if (v != null)
            {
                float At(double x) => v.Max is { } m ? (float)Math.Clamp(x / m, 0, 1) : (float)Math.Clamp((x - 40) / 30, 0, 1); // brake bias: 40 to 70 %
                Bar(g, new RectangleF(15, 69, 170, 8), At(v.Now), busy ? Warm : Ink);
                if (start is { } s) using (var pen = new Pen(Warm, 2)) g.DrawLine(pen, 15 + 170 * At(s), 66, 15 + 170 * At(s), 80);
            }
            if (count > 1)
                for (int i = 0; i < count; i++)
                    using (var dot = new SolidBrush(i == index ? Ink : Off)) g.FillEllipse(dot, 100 - count * 3.5f + 1.5f + i * 7, 87, 4, 4);
        });
    }

    private static string Dial(Action<Graphics> draw)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = Open(b)) { g.Clear(Color.Black); g.ScaleTransform(2, 2); draw(g); }
        return Url(b);
    }

    // ---------- parts ----------

    private static string Url(Bitmap b)
    {
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static Graphics Open(Bitmap b)
    {
        var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static void Bar(Graphics g, RectangleF r, double part, Color c)
    {
        using (var track = new SolidBrush(Track)) using (var p = Rounded(r, r.Height / 2)) g.FillPath(track, p);
        if (!(part > 0)) return;
        using var fill = new SolidBrush(c);
        using var f = Rounded(r with { Width = Math.Max(r.Height, r.Width * (float)Math.Min(1, part)) }, r.Height / 2);
        g.FillPath(fill, f);
    }

    private static void Arrow(Graphics g, PointF c, bool up, Color color)
    {
        float d = up ? 1 : -1;
        using var b = new SolidBrush(color);
        g.FillPolygon(b, [new PointF(c.X, c.Y - 7 * d), new PointF(c.X + 8, c.Y + 6 * d), new PointF(c.X - 8, c.Y + 6 * d)]);
    }

    private static Font Face(float size) => new("Segoe UI Semibold", size, GraphicsUnit.Pixel);

    private static float Width(Graphics g, string t, float size)
    {
        if (t.Length == 0) return 0;
        using var f = Face(size);
        return g.MeasureString(t, f, 10000, StringFormat.GenericTypographic).Width;
    }

    private static void Text(Graphics g, string t, RectangleF r, Color c, float size, StringAlignment align = StringAlignment.Center)
    {
        while (size > 9 && Width(g, t, size) > r.Width) size -= .5f;
        using var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = align, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var font = Face(size);
        using var brush = new SolidBrush(c);
        g.DrawString(t, font, brush, r, f);
    }

    /// <summary>One line, or a line per word when that lets the text be bigger.</summary>
    private static void Lines(Graphics g, string t, RectangleF r, Color c, float size)
    {
        var words = t.Split(' ');
        if (words.Length == 1 || Width(g, t, size * .8f) <= r.Width) { Text(g, t, r, c, size); return; }
        int half = (words.Length + 1) / 2;
        Text(g, string.Join(' ', words[..half]), r with { Height = r.Height / 2 }, c, Math.Min(size, r.Height / 2));
        Text(g, string.Join(' ', words[half..]), r with { Y = r.Y + r.Height / 2, Height = r.Height / 2 }, c, Math.Min(size, r.Height / 2));
    }

    /// <summary>Own line drawings in a 20 x 20 box.</summary>
    private static void Icon(Graphics g, string name, RectangleF r, Color c)
    {
        var state = g.Save();
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(r.Width / 20, r.Height / 20);
        using var pen = new Pen(c, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(c);
        switch (name)
        {
            case "fuel":
                g.DrawRectangle(pen, 3, 3, 8.5f, 14); g.DrawLine(pen, 1.8f, 17, 12.7f, 17); g.DrawLine(pen, 5.2f, 7.5f, 9.3f, 7.5f);
                g.DrawLines(pen, new PointF[] { new(11.5f, 9.5f), new(13.6f, 9.5f), new(13.6f, 14), new(15.2f, 15.4f), new(16.8f, 14), new(16.8f, 7.2f), new(14.2f, 4.4f) });
                break;
            case "tyres": g.DrawEllipse(pen, 2, 2, 16, 16); g.DrawEllipse(pen, 6.2f, 6.2f, 7.6f, 7.6f); g.FillEllipse(fill, 9, 9, 2, 2); break;
            case "position": g.DrawLines(pen, new PointF[] { new(2, 17), new(2, 11.5f), new(7.2f, 11.5f), new(7.2f, 6), new(12.8f, 6), new(12.8f, 13.5f), new(18, 13.5f), new(18, 17), new(2, 17) }); g.FillEllipse(fill, 8.6f, 1.4f, 2.8f, 2.8f); break;
            case "flag": g.DrawLine(pen, 4, 2, 4, 18.5f); g.FillPolygon(fill, new PointF[] { new(4, 2.6f), new(9, 3.6f), new(17.5f, 2.6f), new(15.4f, 7), new(17.5f, 11.4f), new(9, 12.4f), new(4, 11.4f) }); break;
            case "laps": g.DrawEllipse(pen, 3, 4.5f, 14, 14); g.DrawLine(pen, 10, 11.5f, 12.8f, 8.4f); g.DrawLine(pen, 8.2f, 1.6f, 11.8f, 1.6f); g.DrawLine(pen, 10, 1.6f, 10, 4.2f); break;
            case "limiter": g.DrawArc(pen, 2, 3.5f, 16, 16, 150, 240); g.DrawLine(pen, 10, 11.5f, 14, 7.6f); g.FillEllipse(fill, 8.5f, 10, 3, 3); break;
            case "pit": // wrench
                g.DrawArc(pen, 10.4f, 1.9f, 7.6f, 7.6f, -20, 290);
                using (var thick = new Pen(c, 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(thick, 10.6f, 9.4f, 3.6f, 16.4f);
                break;
            case "lights":
                g.DrawPath(pen, HeadLamp());
                foreach (float y in new[] { 5.5f, 8.5f, 11.5f, 14.5f }) g.DrawLine(pen, 1.6f, y + .6f, 6.6f, y - .4f);
                break;
            case "wipers": g.DrawArc(pen, 2, 4, 16, 16, 200, 140); g.DrawLine(pen, 10, 16.5f, 5.6f, 7.2f); g.FillEllipse(fill, 8.6f, 15.1f, 2.8f, 2.8f); break;
            case "key": g.DrawPath(pen, Rounded(new RectangleF(2.5f, 2.5f, 15, 15), 3)); g.DrawLine(pen, 7, 13.4f, 13, 13.4f); break;
            default: Wheel(g, pen, fill); break;
        }
        g.Restore(state);

        static GraphicsPath HeadLamp() { var p = new GraphicsPath(); p.AddArc(4.5f, 3.5f, 13.5f, 13, -90, 180); p.AddLine(10, 16.5f, 10, 3.5f); p.CloseFigure(); return p; }
    }

    /// <summary>A flat-bottomed race wheel: the logo of the plugin.</summary>
    private static void Wheel(Graphics g, Pen pen, Brush fill)
    {
        using var rim = new GraphicsPath();
        rim.AddArc(2, 2, 16, 16, 140, 260);
        rim.CloseFigure();
        g.DrawPath(pen, rim);
        g.DrawLine(pen, 2.4f, 9, 7.4f, 9.6f); g.DrawLine(pen, 17.6f, 9, 12.6f, 9.6f); g.DrawLine(pen, 10, 12.4f, 10, 14.8f);
        g.FillEllipse(fill, 7.4f, 7.2f, 5.2f, 5.2f);
    }

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, int size, Action<Graphics, float> draw)
        {
            foreach (int k in new[] { 1, 2 })
            {
                using var b = new Bitmap(size * k, size * k, PixelFormat.Format32bppArgb);
                using (var g = Open(b)) draw(g, size * k);
                b.Save(Path.Combine(dir, name + (k == 2 ? "@2x" : "") + ".png"), ImageFormat.Png);
            }
        }
        foreach (var icon in new[] { "wheel", "fuel", "tyres", "position", "flag", "laps", "limiter", "pit", "key" })
        {
            Save("a-" + icon, 20, (g, s) => Icon(g, icon, new RectangleF(0, 0, s, s), Color.White));
            Save("k-" + icon, 72, (g, s) => { g.ScaleTransform(s / K, s / K); Tile(g, Off, false); Icon(g, icon, new RectangleF(40, 40, 64, 64), Color.White); });
        }
        Save("category", 28, (g, s) => Icon(g, "wheel", new RectangleF(s * .04f, s * .04f, s * .92f, s * .92f), Color.White));
        Save("plugin", 256, (g, s) => { g.ScaleTransform(s / K, s / K); Tile(g, Hot, false); Icon(g, "wheel", new RectangleF(28, 30, 88, 88), Color.White); });
    }
}
