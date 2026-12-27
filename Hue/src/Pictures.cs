using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HueControl;

/// <summary>
/// The drawn pictures: the scenes, the lamps of a room or zone in the color they have now, the
/// Hue lamp, Sleep, and the sliders of the Color and White dials. Drawn as SVG on 144x144 and sent as PNG.
/// </summary>
internal static class Pictures
{
    private const int K = 144;
    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>An SVG drawing on a key: with the round corners of a key, and what <paramref name="over"/> draws on top.</summary>
    private static Bitmap Draw(string body, Action<Graphics>? over = null)
    {
        var svg = body.StartsWith("<svg") ? body : $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 144 144\">{body}</svg>";
        using var flat = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = Art.HighQuality(flat))
        {
            using var drawn = Svg.SvgDocument.FromSvg<Svg.SvgDocument>(svg).Draw(K, K);
            g.DrawImage(drawn, 0, 0, K, K);
        }
        var bmp = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = Art.HighQuality(bmp))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var brush = new TextureBrush(flat);
            using var shape = GameVolume.PanelArt.Rounded(new RectangleF(0, 0, K, K), 20);
            g.FillPath(brush, shape);
            over?.Invoke(g);
        }
        return bmp;
    }

    private static void Edge(Graphics g, Color color, float width, float inset, float radius)
    {
        using var pen = new Pen(color, width);
        using var path = GameVolume.PanelArt.Rounded(new RectangleF(inset, inset, K - 2 * inset, K - 2 * inset), radius);
        g.DrawPath(pen, path);
    }

    private static void Label(Graphics g, string text, bool bright = true) =>
        Art.Text(g, text, new RectangleF(8, 104, K - 16, 32), bright ? Color.White : Color.FromArgb(140, 255, 255, 255), 23, 1);

    // ---------- scenes ----------

    /// <summary>
    /// White icons in a 24x24 box, only for names that ask for one; every other scene is its color and its name.
    /// </summary>
    private static readonly Dictionary<string, string> Icons = new()
    {
        // An open book
        ["reading"] = "M11 6.2C8.900 4.700 5.800 4.200 2.500 4.600v13.200c3.300-.4 6.400.1 8.500 1.600zM13 6.200c2.100-1.500 5.200-2 8.500-1.600v13.200c-3.300-.4-6.400.1-8.500 1.600z",
        // A small bedside lamp
        ["nightlight"] = "M8.300 3h7.400l3.300 9H5zM11 13.300h2v5.200h-2zM7.500 18.800h9a1 1 0 0 1 1 1V21h-11v-1.200a1 1 0 0 1 1-1z",
        // A candle
        ["dim"] = "M12 1.500c1.900 2.400 2.900 3.700 2.900 5.200a2.900 2.900 0 0 1-5.800 0c0-1.500 1-2.800 2.900-5.200zM9 11h6a1 1 0 0 1 1 1v10H8V12a1 1 0 0 1 1-1z",
        // The sun going down in the sea
        ["sunset"] = "M5 13a7 7 0 0 1 14 0zM2 14.800h20v1.900H2zM5 18h14v1.900H5zM8.500 21.200h7v1.800h-7zM11 1.500h2v3h-2zM3.300 5.600l1.400-1.400 2.100 2.100-1.400 1.400zM17.200 6.300l2.100-2.100 1.400 1.400-2.100 2.100z",
        // A monitor
        ["pc"] = "M3.500 3.500h17A1.500 1.500 0 0 1 22 5v10.500a1.500 1.500 0 0 1-1.500 1.500h-17A1.500 1.500 0 0 1 2 15.500V5a1.500 1.500 0 0 1 1.500-1.500zM10 17.500h4v2h2.500v2h-9v-2H10z",
        // A flash
        ["energize"] = "M13.500 1.500L4.500 13.500H11L9.800 22.500 19.500 9.800H12.700z",
    };

    /// <summary>Words in the name of a scene that ask for an icon, in English and Dutch.</summary>
    private static readonly (string Word, string Icon)[] IconWords =
    {
        ("nightlight", "nightlight"), ("night light", "nightlight"), ("nachtlamp", "nightlight"),
        ("reading", "reading"), ("read", "reading"), ("lezen", "reading"), ("book", "reading"),
        ("dim", "dim"), ("dimmed", "dim"), ("gedimd", "dim"), ("candle", "dim"), ("kaars", "dim"),
        ("beach", "sunset"), ("strand", "sunset"), ("sunset", "sunset"), ("zonsondergang", "sunset"),
        ("pc", "pc"), ("computer", "pc"), ("energie", "energize"), ("energize", "energize"), ("energy", "energize"),
    };

    /// <summary>
    /// Your own pictures and logos for scenes, by name ("red bull.png"), in %APPDATA%\StanHue\icons. They stay on this
    /// PC: the plugin comes without logos.
    /// </summary>
    private static readonly string OwnIcons = Path.Combine(BridgeInfo.Dir, "icons");

    private static string? OwnIcon(string name)
    {
        try
        {
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            return new[] { ".svg", ".png" }.Select(e => Path.Combine(OwnIcons, name + e)).FirstOrDefault(File.Exists);
        }
        catch { return null; }
    }

    private static string? IconFor(string name) =>
        IconWords.FirstOrDefault(w => Regex.IsMatch(name, $@"\b{Regex.Escape(w.Word)}\b", RegexOptions.IgnoreCase)).Icon is { } key ? Icons[key] : null;

    /// <summary>
    /// A scene like the other keys: dark with a rim and a glow in its own color, two colors for a scene that has them.
    /// The scene that is on is not tinted but filled with its bright color.
    /// </summary>
    public static string Scene(string name, IReadOnlyList<Color> colors, string? label, bool active)
    {
        var file = OwnIcon(name);
        var id = $"scene|{name}|{string.Join(',', colors.Select(c => c.ToArgb()))}|{label}|{active}|{(file == null ? 0 : File.GetLastWriteTimeUtc(file).Ticks)}";
        return Art.Cached(id, () =>
        {
            var (a, b) = TwoColors(colors);
            string? icon = file == null ? IconFor(name) : null;
            bool picture = file != null || icon != null;
            // Dark on a light color, so the name stays readable while the key is filled.
            var ink = active && 0.299 * (a.R + b.R) / 2 + 0.587 * (a.G + b.G) / 2 + 0.114 * (a.B + b.B) / 2 > 150 ? Color.FromArgb(0x14, 0x15, 0x1B) : Color.White;
            string body = Rim(a, b, active);
            if (icon != null) body += $"<path transform=\"translate(72 {(label == null ? 72 : 57)}) scale({(label == null ? "3.4" : "2.7")}) translate(-12 -12)\" fill=\"{Art.Hex(ink)}\" fill-rule=\"evenodd\" d=\"{icon}\"/>";
            return Draw(body, g =>
            {
                if (file != null) OwnPicture(g, file, label == null ? new RectangleF(20, 20, 104, 104) : new RectangleF(20, 18, 104, 78));
                if (label != null) Art.Text(g, label, picture ? new RectangleF(10, 98, K - 20, 34) : new RectangleF(7, 30, K - 14, 84), ink, picture ? 22 : 27, picture ? 1 : 2);
                if (!active) RimEdge(g, a, b);
            });
        });
    }

    private static string Rim(Color a, Color b, bool filled)
    {
        if (filled) return $"<defs><linearGradient id=\"f\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"0\"><stop offset=\"0.3\" stop-color=\"{Art.Hex(a)}\"/><stop offset=\"0.7\" stop-color=\"{Art.Hex(b)}\"/></linearGradient></defs><rect width=\"144\" height=\"144\" fill=\"{(a == b ? Art.Hex(a) : "url(#f)")}\"/>";
        string Glow(string id, Color c, int x) => $"<defs><radialGradient id=\"{id}\" gradientUnits=\"userSpaceOnUse\" cx=\"{x}\" cy=\"72\" r=\"76\"><stop offset=\"0\" stop-color=\"{Art.Hex(c)}\" stop-opacity=\"0.5\"/><stop offset=\"1\" stop-color=\"{Art.Hex(c)}\" stop-opacity=\"0.08\"/></radialGradient></defs><rect width=\"144\" height=\"144\" fill=\"url(#{id})\"/>";
        return "<rect width=\"144\" height=\"144\" fill=\"#111115\"/>" + (a == b ? Glow("g", a, 72) : Glow("g1", a, 36) + Glow("g2", b, 108));
    }

    private static void RimEdge(Graphics g, Color a, Color b)
    {
        if (a == b) { Edge(g, a, 5, 2.5f, 18); return; }
        using var brush = new LinearGradientBrush(new Rectangle(-1, 0, K + 2, K), a, b, 0f);
        using var pen = new Pen(brush, 5);
        using var path = GameVolume.PanelArt.Rounded(new RectangleF(2.5f, 2.5f, K - 5, K - 5), 18);
        g.DrawPath(pen, path);
    }

    /// <summary>The color most lamps have in a scene, and the one that differs most from it (the same color when none does).</summary>
    private static (Color, Color) TwoColors(IReadOnlyList<Color> colors)
    {
        if (colors.Count == 0) return (Color.FromArgb(0x7D, 0x85, 0x94), Color.FromArgb(0x7D, 0x85, 0x94));
        var first = colors.GroupBy(c => c.ToArgb()).OrderByDescending(x => x.Count()).First().First();
        var other = colors.OrderByDescending(c => Distance(first, c)).First();
        return Distance(first, other) > 110 ? (first, other) : (Art.Average(colors), Art.Average(colors));
    }

    private static double Distance(Color a, Color b) => Math.Sqrt(Math.Pow(a.R - b.R, 2) + Math.Pow(a.G - b.G, 2) + Math.Pow(a.B - b.B, 2));

    /// <summary>An image of your own, as large as fits in the box.</summary>
    private static void OwnPicture(Graphics g, string file, RectangleF box)
    {
        try
        {
            Bitmap image;
            if (file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) image = Svg.SvgDocument.Open(file).Draw(0, 312);
            else { using var ms = new MemoryStream(File.ReadAllBytes(file)); using var read = new Bitmap(ms); image = new Bitmap(read); }
            using (image)
            {
                float k = Math.Min(box.Width / image.Width, box.Height / image.Height), w = image.Width * k, h = image.Height * k;
                g.DrawImage(image, box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
            }
        }
        catch (Exception e) { Log.Write($"{file}: {e.Message}"); }
    }

    // ---------- lamps ----------

    /// <summary>The kinds of lamp there is a drawing for.</summary>
    public static readonly string[] LampKinds = { "bulb", "ceiling", "strip", "bedside", "hue" };

    /// <summary>The lamps of a room or zone as a drawn lamp that gives their light; grey when off.</summary>
    public static string LampKey(string kind, Color? color, IReadOnlyList<Color> each, string? label, bool offline) =>
        Art.Cached($"lamp|{kind}|{color?.ToArgb()}|{string.Join(',', kind == "strip" ? each.Select(c => c.ToArgb()) : [])}|{label}|{offline}", () => Lamp(kind, color, each, label, offline));

    /// <summary>The same drawing as the tile at the left of a dial.</summary>
    public static string LampCover(string kind, Color? color, IReadOnlyList<Color> each) =>
        Art.Cached($"lampcover|{kind}|{color?.ToArgb()}|{string.Join(',', kind == "strip" ? each.Select(c => c.ToArgb()) : [])}", () =>
        {
            using var big = Lamp(kind, color, each, null, false);
            var bmp = new Bitmap(80, 80, PixelFormat.Format32bppArgb);
            using var g = Art.HighQuality(bmp);
            g.DrawImage(big, 0, 0, 80, 80);
            return bmp;
        });

    private static Bitmap Lamp(string kind, Color? color, IReadOnlyList<Color> each, string? label, bool offline)
    {
        bool on = color != null;
        var c = color ?? Color.FromArgb(0x4A, 0x4E, 0x59);
        if (kind == "hue") return HueLamp(c, on, label);
        string hex = Art.Hex(c), dark = offline ? "#2a2d34" : "#3a3e47", grey = offline ? "#33363e" : "#4a4f5a";
        string metal = on ? "url(#metal)" : grey;
        string defs = $"<defs><linearGradient id=\"beam\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0\" stop-color=\"{hex}\" stop-opacity=\"0.85\"/><stop offset=\"1\" stop-color=\"{hex}\" stop-opacity=\"0\"/></linearGradient>"
            + $"<radialGradient id=\"glow\"><stop offset=\"0\" stop-color=\"{hex}\" stop-opacity=\"0.9\"/><stop offset=\"0.5\" stop-color=\"{hex}\" stop-opacity=\"0.32\"/><stop offset=\"1\" stop-color=\"{hex}\" stop-opacity=\"0\"/></radialGradient>"
            + "<linearGradient id=\"metal\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0\" stop-color=\"#f4f6fa\"/><stop offset=\"1\" stop-color=\"#a9b0bd\"/></linearGradient></defs>";
        const string bulb = "M72 18a31 31 0 0 0-19 55.5c4 3.5 6 7 6.5 11.500h25c.5-4.5 2.500-8 6.500-11.500A31 31 0 0 0 72 18z";
        string body = kind switch
        {
            "ceiling" => (on ? "<path d=\"M42 54H102L138 144H6z\" fill=\"url(#beam)\"/>" : "")
                + $"<rect x=\"70\" y=\"-12\" width=\"4\" height=\"38\" fill=\"{(on ? "#c3c8d2" : grey)}\"/><path d=\"M36 54a36 30 0 0 1 72 0z\" fill=\"{(on ? metal : dark)}\"/><ellipse cx=\"72\" cy=\"54\" rx=\"36\" ry=\"6\" fill=\"{(on ? "#fff" : "#2a2d34")}\"/>"
                + (on ? $"<ellipse cx=\"72\" cy=\"54\" rx=\"36\" ry=\"6\" fill=\"{hex}\" opacity=\"0.4\"/>" : ""),
            "strip" => Strip(on, each.Count > 0 ? each : new[] { c }, dark),
            "bedside" => (on ? "<circle cx=\"72\" cy=\"50\" r=\"64\" fill=\"url(#glow)\"/>" : "")
                + $"<path d=\"M54 22h36l14 40H40z\" fill=\"{(on ? "#fff" : dark)}\"/>" + (on ? $"<path d=\"M54 22h36l14 40H40z\" fill=\"{hex}\" opacity=\"0.45\"/>" : "")
                + $"<rect x=\"69.5\" y=\"62\" width=\"5\" height=\"32\" fill=\"{(on ? "#d5d9e1" : grey)}\"/><rect x=\"52\" y=\"93\" width=\"40\" height=\"7\" rx=\"3.5\" fill=\"{metal}\"/>",
            _ => (on ? "<circle cx=\"72\" cy=\"56\" r=\"66\" fill=\"url(#glow)\"/>" : "")
                + $"<path d=\"{bulb}\" fill=\"{(on ? "#fff" : dark)}\"/>" + (on ? $"<path d=\"{bulb}\" fill=\"{hex}\" opacity=\"0.42\"/>" : "")
                + $"<rect x=\"60\" y=\"88\" width=\"24\" height=\"6\" rx=\"3\" fill=\"{metal}\"/><rect x=\"63\" y=\"97\" width=\"18\" height=\"6\" rx=\"3\" fill=\"{metal}\"/>",
        };
        // Without a name the lamp stands in the middle.
        return Draw(defs + "<rect width=\"144\" height=\"144\" fill=\"#14151b\"/>" + (on ? $"<rect width=\"144\" height=\"144\" fill=\"{hex}\" opacity=\"0.12\"/>" : "")
            + (label != null ? body : $"<g transform=\"translate(0 {(kind == "strip" ? 15 : 12)})\">{body}</g>"), g =>
        {
            if (label != null) Label(g, label, on);
            Edge(g, on ? Color.FromArgb(191, c) : Color.FromArgb(0x30, 0x33, 0x3B), 3, 2.5f, 18);
        });
    }

    /// <summary>A light strip with the colors of its lights next to each other, and their glow around it.</summary>
    private static string Strip(bool on, IReadOnlyList<Color> each, string dark)
    {
        if (!on) return $"<rect x=\"18\" y=\"48\" width=\"108\" height=\"18\" rx=\"9\" fill=\"{dark}\"/>";
        var stops = string.Concat(each.Select((c, i) => $"<stop offset=\"{F(each.Count == 1 ? 0 : i / (each.Count - 1.0))}\" stop-color=\"{Art.Hex(c)}\"/>"));
        var glow = "";
        for (int i = 0; i < 5; i++)
        {
            var c = each[Math.Min(each.Count - 1, i * each.Count / 5)];
            glow += $"<defs><radialGradient id=\"s{i}\"><stop offset=\"0\" stop-color=\"{Art.Hex(c)}\" stop-opacity=\"0.6\"/><stop offset=\"1\" stop-color=\"{Art.Hex(c)}\" stop-opacity=\"0\"/></radialGradient></defs><ellipse cx=\"{22 + i * 25}\" cy=\"57\" rx=\"40\" ry=\"46\" fill=\"url(#s{i})\"/>";
        }
        return glow + $"<defs><linearGradient id=\"strip\">{stops}</linearGradient></defs><rect x=\"18\" y=\"48\" width=\"108\" height=\"18\" rx=\"9\" fill=\"url(#strip)\"/><rect x=\"25\" y=\"52\" width=\"94\" height=\"5\" rx=\"2.5\" fill=\"#fff\" opacity=\"0.75\"/>";
    }

    /// <summary>The outline of a Hue lamp, centered on 0,0 (194 wide, 335 high).</summary>
    private const string HuePath = "M-97.0 -131.4L-94.0 -140.3L-90.0 -145.8L-85.0 -150.5L-75.0 -156.2L-60.0 -161.3L-40.0 -165.2L-27.0 -166.5L-8.0 -167.4L14.0 -167.3L39.0 -165.3L56.0 -162.2L67.0 -159.2L75.0 -156.2L81.0 -153.1L88.0 -147.9L92.0 -143.4L94.0 -140.3L97.0 -131.4L97.0 -116.5L94.0 -103.7L91.0 -95.6L87.0 -86.7L83.0 -79.6L67.0 -75.8L48.0 -72.7L25.0 -70.7L-1.0 -70.1L-25.0 -70.7L-48.0 -72.7L-67.0 -75.8L-83.0 -79.6L-87.0 -86.7L-91.0 -95.6L-94.0 -103.7L-97.0 -116.5zM-77.0 -63.2L-64.0 -60.7L-43.0 -57.9L-32.0 -56.8L-4.0 -55.7L31.0 -56.8L50.0 -58.8L76.0 -63.2L76.0 -61.4L67.0 -28.9L61.0 1.0L58.0 21.1L56.0 41.1L55.0 60.6L54.0 70.1L53.0 72.3L47.0 79.8L45.0 81.4L19.0 83.5L-8.0 83.7L-26.0 83.2L-46.0 81.4L-48.0 79.8L-54.0 72.3L-55.0 70.1L-56.0 60.6L-57.0 41.1L-59.0 21.1L-62.0 1.0L-68.0 -28.9L-77.0 -61.4zM-41.0 95.9L-27.0 97.2L-2.0 97.9L27.0 97.2L41.0 95.9L41.0 100.5L35.0 137.5L34.0 141.6L32.0 145.4L23.0 154.0L16.0 162.3L13.0 165.1L8.0 167.2L-5.0 167.4L-10.0 166.7L-14.0 164.4L-22.0 155.1L-31.0 146.5L-33.0 143.8L-35.0 137.5L-41.0 100.5z";

    /// <summary>The general Hue key: a white lamp, with the rim in the color of the lights; grey while everything is off.</summary>
    private static Bitmap HueLamp(Color c, bool on, string? label) => Draw(
        $"<defs><radialGradient id=\"g\"><stop offset=\"0\" stop-color=\"{Art.Hex(c)}\" stop-opacity=\"0.42\"/><stop offset=\"1\" stop-color=\"{Art.Hex(c)}\" stop-opacity=\"0\"/></radialGradient></defs>"
        + "<rect width=\"144\" height=\"144\" fill=\"#111115\"/><rect width=\"144\" height=\"144\" fill=\"url(#g)\"/>"
        + $"<path transform=\"translate(72 {(label == null ? "72" : "56")}) scale({(label == null ? ".235" : ".2")})\" fill=\"#fff\" opacity=\"{(on ? "1" : "0.4")}\" d=\"{HuePath}\"/>", g =>
        {
            if (label != null) Label(g, label, on);
            Edge(g, c, 4, 2, 18);
        });

    // ---------- Sleep ----------

    /// <summary>Sleep: a moon, in the style of the other keys; filled, with the minutes left, while the lights are going down.</summary>
    public static string Sleep(string? label, bool active) => Art.Cached($"sleep|{label}|{active}", () =>
    {
        var c = ColorTranslator.FromHtml("#7D8BFF");
        return Draw(Rim(c, c, active) + $"<path transform=\"translate({(label == null ? "-14 14" : "0 0")}) translate(0 {(label == null ? 0 : -2)})\" fill=\"#fff\" d=\"M66 24A34 34 0 1 0 104 66A27 27 0 0 1 66 24z\"/>", g =>
        {
            if (label != null) Label(g, label);
            if (!active) RimEdge(g, c, c);
        });
    });

    // ---------- sliders of the Color and White dials ----------

    private static readonly Color[] Rainbow = "#ff3030 #ffd020 #30e050 #20d0ff #4040ff #ff30d0 #ff3030".Split(' ').Select(ColorTranslator.FromHtml).ToArray();
    private static readonly Color[] Whites = "#ff9b3d #ffd9a0 #ffffff #bfdcff".Split(' ').Select(ColorTranslator.FromHtml).ToArray();
    /// <summary>Where the hues of <see cref="Rainbow"/> are on the color wheel, so the ring is on the color itself.</summary>
    private static readonly double[] RainbowHues = { 0, 47, 131, 193, 240, 314, 360 };

    /// <summary>Where a hue is on the color slider, 0 to 1.</summary>
    public static double HuePosition(double hue)
    {
        hue = (hue % 360 + 360) % 360;
        int i = 1;
        while (hue > RainbowHues[i]) i++;
        return (i - 1 + (hue - RainbowHues[i - 1]) / (RainbowHues[i] - RainbowHues[i - 1])) / (RainbowHues.Length - 1);
    }

    /// <summary>The bar of the Color or White dial (184x30) with a ring at <paramref name="at"/> (0 to 1; null: no ring).</summary>
    public static string Slider(bool white, double? at, bool on)
    {
        int step = at is { } v ? (int)Math.Round(v * 156) : -1;
        return Art.Cached($"slider|{white}|{step}|{on}", () =>
        {
            const int s = 2;
            var bmp = new Bitmap(184 * s, 30 * s, PixelFormat.Format32bppArgb);
            using var g = Art.HighQuality(bmp);
            g.ScaleTransform(s, s);
            var stops = white ? Whites : Rainbow;
            var rect = new RectangleF(4, 6, 176, 18);
            using var fill = new LinearGradientBrush(new RectangleF(3, 6, 178, 18), Color.Black, Color.White, 0f)
            {
                InterpolationColors = new ColorBlend(stops.Length)
                {
                    Colors = stops.Select(c => Color.FromArgb(on ? 255 : 70, c)).ToArray(),
                    Positions = stops.Select((_, i) => i / (float)(stops.Length - 1)).ToArray(),
                },
            };
            using var bar = GameVolume.PanelArt.Rounded(rect, 9);
            g.FillPath(fill, bar);
            if (step >= 0 && on)
            {
                using var dark = new Pen(Color.FromArgb(120, 0, 0, 0), 6.5f);
                using var ring = new Pen(Color.White, 4);
                g.DrawEllipse(dark, 14 + step - 11, 4, 22, 22);
                g.DrawEllipse(ring, 14 + step - 11, 4, 22, 22);
            }
            return bmp;
        });
    }

    // ---------- colors ----------

    public static (double H, double S, double V) Hsv(Color c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
        return (c.GetHue(), max <= 0 ? 0 : (max - min) / max, max);
    }

    private static (double H, double S, double L) Hsl(Color c) => (c.GetHue(), c.GetSaturation(), c.GetBrightness());

    /// <summary>The full color of a hue.</summary>
    public static Color FromHue(double hue) => FromHsl(hue, 1, 0.5);

    private static Color FromHsl(double h, double s, double l)
    {
        h = (h % 360 + 360) % 360;
        double a = s * Math.Min(l, 1 - l);
        int Channel(double n) { double k = (n + h / 30) % 12; return (int)Math.Round(255 * (l - a * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1)))); }
        return Color.FromArgb(Channel(0), Channel(8), Channel(4));
    }

    /// <summary>What people call a hue.</summary>
    public static string HueName(double hue) => ((hue % 360 + 360) % 360) switch
    {
        < 12 => "Red", < 42 => "Orange", < 68 => "Yellow", < 95 => "Lime", < 150 => "Green", < 172 => "Mint", < 192 => "Cyan",
        < 220 => "Sky blue", < 255 => "Blue", < 285 => "Purple", < 312 => "Magenta", < 345 => "Pink", _ => "Red",
    };
}
