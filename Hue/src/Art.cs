using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using GameVolume;

namespace HueControl;

/// <summary>The pictures of the Hue dial and keys: the colored tile with the bulb, the small bulb icon and the icons in Stream Deck.</summary>
internal static class Art
{
    /// <summary>A light bulb in a 24x24 box (Material Design "lightbulb", Apache 2.0).</summary>
    private const string BulbPath = "M9 21c0 .55.45 1 1 1h4c.55 0 1-.45 1-1v-1H9v1zm3-19C8.14 2 5 5.14 5 9c0 2.38 1.19 4.47 3 5.74V17c0 .55.45 1 1 1h6c.55 0 1-.45 1-1v-2.26c1.81-1.27 3-3.36 3-5.74 0-3.86-3.14-7-7-7z";

    public static string BulbSvg(string fill) =>
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\"><path d=\"{BulbPath}\" fill=\"{fill}\"/></svg>";

    public static string SvgUrl(string svg) => "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg));

    /// <summary>A painter's palette in a 24x24 box (Material Design "palette", Apache 2.0), for scenes.</summary>
    private const string PalettePath = "M12 3c-4.97 0-9 4.03-9 9s4.03 9 9 9c.83 0 1.5-.67 1.5-1.5 0-.39-.15-.74-.39-1.01-.23-.26-.38-.61-.38-.99 0-.83.67-1.5 1.5-1.5H16c2.76 0 5-2.24 5-5 0-4.42-4.03-8-9-8zm-5.5 9c-.83 0-1.5-.67-1.5-1.5S5.67 9 6.5 9 8 9.67 8 10.5 7.33 12 6.5 12zm3-4C8.67 8 8 7.33 8 6.5S8.67 5 9.5 5s1.5.67 1.5 1.5S10.33 8 9.5 8zm5 0c-.83 0-1.5-.67-1.5-1.5S13.67 5 14.5 5s1.5.67 1.5 1.5S15.33 8 14.5 8zm3 4c-.83 0-1.5-.67-1.5-1.5S16.67 9 17.5 9s1.5.67 1.5 1.5-.67 1.5-1.5 1.5z";

    /// <summary>A moon, a drop of paint and a sun in a 24x24 box (Material Design "dark_mode", "water_drop" and "light_mode", Apache 2.0).</summary>
    private const string MoonPath = "M12 3c-4.97 0-9 4.03-9 9s4.03 9 9 9 9-4.03 9-9c0-.46-.04-.92-.1-1.36-.98 1.37-2.58 2.26-4.4 2.26-2.98 0-5.4-2.42-5.4-5.4 0-1.81.89-3.42 2.26-4.4-.44-.06-.9-.1-1.36-.1z",
        DropPath = "M12 2c-5.33 4.55-8 8.48-8 11.8 0 4.98 3.8 8.2 8 8.2s8-3.22 8-8.2c0-3.32-2.67-7.25-8-11.8z",
        SunPath = "M12 7c-2.76 0-5 2.24-5 5s2.24 5 5 5 5-2.24 5-5-2.24-5-5-5zM11 1h2v4h-2zM11 19h2v4h-2zM1 11h4v2H1zM19 11h4v2h-4zM4.93 3.51l2.83 2.83-1.42 1.42L3.51 4.93zM17.66 16.24l2.83 2.83-1.42 1.42-2.83-2.83zM3.51 19.07l2.83-2.83 1.42 1.42-2.83 2.83zM16.24 6.34l2.83-2.83 1.42 1.42-2.83 2.83z";

    /// <summary>A ring light on a stand in a 24x24 box.</summary>
    private const string RingPath = "M12 1.500a7.500 7.500 0 0 0-1 14.930V19.500H7.500v2h9v-2H13v-3.070A7.500 7.500 0 0 0 12 1.500zM12 4.500a4.500 4.500 0 0 1 0 9a4.500 4.500 0 0 1 0-9z";

    private static Bitmap Bulb(int size, Color color) => Icon(BulbPath, size, color);

    private static Bitmap Icon(string path, int size, Color color)
    {
        var doc = Svg.SvgDocument.FromSvg<Svg.SvgDocument>(BulbSvg(ColorTranslator.ToHtml(Color.FromArgb(color.R, color.G, color.B))).Replace(BulbPath, path));
        if (color.A < 255) doc.FillOpacity = color.A / 255f;
        return doc.Draw(size, size);
    }

    public static Graphics HighQuality(Image img)
    {
        var g = Graphics.FromImage(img);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        return g;
    }

    public static string DataUrl(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static readonly Dictionary<string, string> Covers = new();

    /// <summary>
    /// The tile at the left (like the cover on the Spotify dial): a rounded square in the color of the lights with a
    /// dark bulb on it; grey with a grey bulb while they are off or the bridge cannot be reached.
    /// </summary>
    public static string Cover(Color? color)
    {
        var key = color?.ToArgb().ToString() ?? "off";
        lock (Covers) if (Covers.TryGetValue(key, out var hit)) return hit;
        const int S = 80;
        using var bmp = new Bitmap(S, S, PixelFormat.Format32bppArgb);
        using (var g = HighQuality(bmp))
        {
            g.Clear(Color.Transparent);
            using var path = PanelArt.Rounded(new RectangleF(0, 0, S, S), 10);
            if (color is { } c)
            {
                using var fill = new LinearGradientBrush(new Rectangle(0, 0, S, S), Lighter(c, 0.18f), Darker(c, 0.18f), 90f);
                g.FillPath(fill, path);
                using var bulb = Bulb(52, Color.FromArgb(200, 0, 0, 0));
                g.DrawImage(bulb, 14, 13, 52, 52);
            }
            else
            {
                using var fill = new SolidBrush(Color.FromArgb(0x33, 0x33, 0x33));
                g.FillPath(fill, path);
                using var bulb = Bulb(52, Color.FromArgb(0x77, 0x77, 0x77));
                g.DrawImage(bulb, 14, 13, 52, 52);
            }
        }
        var url = DataUrl(bmp);
        lock (Covers) { if (Covers.Count > 240) Covers.Clear(); Covers[key] = url; }
        return url;
    }

    // ---------- keys ----------

    private const int K = 144;

    /// <summary>The lights of a room: the whole key in their color with a dark bulb; off is dark with a struck-through bulb.</summary>
    public static string LightKey(Color? color, string? level, bool offline) => Key($"light{color?.ToArgb()}|{level}|{offline}", g =>
    {
        if (color is { } c)
        {
            Fill(g, c);
            var ink = Ink(c);
            using var bulb = Bulb(84, ink);
            g.DrawImage(bulb, 30, level == null ? 30 : 12, 84, 84);
            if (level != null) Text(g, level, new RectangleF(6, 98, K - 12, 38), ink, 30, 1);
            return;
        }
        g.Clear(Color.FromArgb(0x1C, 0x1C, 0x1C));
        using var off = Bulb(84, Color.FromArgb(offline ? 0x4A : 0x8A, offline ? 0x4A : 0x8A, offline ? 0x4A : 0x8A));
        g.DrawImage(off, 30, 30, 84, 84);
        if (offline) return;
        using var gap = new Pen(Color.FromArgb(0x1C, 0x1C, 0x1C), 16);
        using var line = new Pen(Color.FromArgb(0x8A, 0x8A, 0x8A), 7) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(gap, 34, 34, 110, 110);
        g.DrawLine(line, 34, 34, 110, 110);
    });

    /// <summary>One scene: the whole key in its color with its name; a white edge while it is on.</summary>
    public static string SceneKey(Color? color, string? name, bool active) => Key($"scene{color?.ToArgb()}|{name}|{active}", g =>
    {
        var c = color ?? Color.FromArgb(0x2A, 0x2A, 0x2A);
        Fill(g, c);
        var ink = color == null ? Color.FromArgb(0xB0, 0xB0, 0xB0) : Ink(c);
        int size = name == null ? 80 : 58;
        using var icon = Icon(PalettePath, size, ink);
        g.DrawImage(icon, (K - size) / 2, name == null ? 32 : 14, size, size);
        if (name != null) Text(g, name, new RectangleF(16, 72, K - 32, 58), ink, 28, 2);
        if (!active) return;
        using var edge = new Pen(Color.White, 10);
        using var inner = new Pen(Color.FromArgb(150, 0, 0, 0), 3);
        g.DrawRectangle(edge, 5, 5, K - 10, K - 10);
        g.DrawRectangle(inner, 11, 11, K - 22, K - 22);
    });

    private static string Key(string id, Action<Graphics> draw)
    {
        lock (Covers) if (Covers.TryGetValue(id, out var hit)) return hit;
        using var bmp = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = HighQuality(bmp))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            draw(g);
        }
        var url = DataUrl(bmp);
        lock (Covers) { if (Covers.Count > 240) Covers.Clear(); Covers[id] = url; }
        return url;
    }

    /// <summary>A picture that is drawn once and then remembered.</summary>
    public static string Cached(string id, Func<Bitmap> draw)
    {
        lock (Covers) if (Covers.TryGetValue(id, out var hit)) return hit;
        using var bmp = draw();
        var url = DataUrl(bmp);
        lock (Covers) { if (Covers.Count > 240) Covers.Clear(); Covers[id] = url; }
        return url;
    }

    private static void Fill(Graphics g, Color c)
    {
        using var fill = new LinearGradientBrush(new Rectangle(0, 0, K, K), Lighter(c, 0.14f), Darker(c, 0.2f), 90f);
        g.FillRectangle(fill, 0, 0, K, K);
    }

    /// <summary>Black on light colors, white on dark ones.</summary>
    private static Color Ink(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 135 ? Color.FromArgb(215, 0, 0, 0) : Color.White;

    /// <summary>Text in the middle of a box, as large as fits on that many lines.</summary>
    internal static void Text(Graphics g, string text, RectangleF box, Color color, float size, int lines)
    {
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        for (; ; size -= 1)
        {
            using var font = new Font("Segoe UI Semibold", size, GraphicsUnit.Pixel);
            var fits = g.MeasureString(text, font, new SizeF(box.Width, 1000), format, out _, out int used);
            // A word may not be broken: each has to fit on a line by itself.
            bool whole = text.Split(' ').All(w => g.MeasureString(w, font).Width <= box.Width);
            if (size > 15 && (used > lines || fits.Height > box.Height || !whole)) continue;
            g.DrawString(text, font, brush, box, format);
            return;
        }
    }

    private static Color Lighter(Color c, float f) => Color.FromArgb(c.A, (int)(c.R + (255 - c.R) * f), (int)(c.G + (255 - c.G) * f), (int)(c.B + (255 - c.B) * f));
    private static Color Darker(Color c, float f) => Color.FromArgb(c.A, (int)(c.R * (1 - f)), (int)(c.G * (1 - f)), (int)(c.B * (1 - f)));

    /// <summary>A Hue xy color as a bright sRGB color (full brightness: the brightness is shown by the bar).</summary>
    public static Color FromXy(double x, double y)
    {
        if (y <= 0) return Color.White;
        double z = 1 - x - y, Y = 1, X = Y / y * x, Z = Y / y * z;
        double r = X * 1.656492 - Y * 0.354851 - Z * 0.255038;
        double g = -X * 0.707196 + Y * 1.655397 + Z * 0.036152;
        double b = X * 0.051713 - Y * 0.121364 + Z * 1.011530;
        double max = Math.Max(r, Math.Max(g, b));
        if (max <= 0) return Color.White;
        r = Math.Max(0, r / max); g = Math.Max(0, g / max); b = Math.Max(0, b / max);
        static int Gamma(double v) => (int)Math.Round(255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055));
        return Color.FromArgb(Math.Clamp(Gamma(r), 0, 255), Math.Clamp(Gamma(g), 0, 255), Math.Clamp(Gamma(b), 0, 255));
    }

    /// <summary>A white of a color temperature in mired (153 = cold, 500 = warm), as a color.</summary>
    public static Color FromCt(int mired)
    {
        double k = 1_000_000.0 / Math.Clamp(mired, 153, 500) / 100;
        double r = k <= 66 ? 255 : 329.698727446 * Math.Pow(k - 60, -0.1332047592);
        double g = k <= 66 ? 99.4708025861 * Math.Log(k) - 161.1195681661 : 288.1221695283 * Math.Pow(k - 60, -0.0755148492);
        double b = k >= 66 ? 255 : k <= 19 ? 0 : 138.5177312231 * Math.Log(k - 10) - 305.0447927307;
        return Color.FromArgb((int)Math.Clamp(r, 0, 255), (int)Math.Clamp(g, 0, 255), (int)Math.Clamp(b, 0, 255));
    }

    /// <summary>The same white as the eye sees it in a room: much closer to white.</summary>
    public static Color Paper(int mired) => Lighter(FromCt(mired), 0.62f);

    /// <summary>The temperature of a white, in mired; null when the average of these colors is not a white.</summary>
    public static int? MiredOf(IEnumerable<(double X, double Y)> colors)
    {
        var list = colors.ToList();
        if (list.Count == 0) return null;
        double x = list.Average(c => c.X), y = list.Average(c => c.Y);
        // Close to the line of whites (Kim et al.), then McCamy's formula.
        double line = x < 0.38 ? -1.1063814 * x * x * x - 1.34811020 * x * x + 2.18555832 * x - 0.20219683
            : x < 0.4 ? -0.9549476 * x * x * x - 1.37418593 * x * x + 2.09137015 * x - 0.16748867
            : 3.0817580 * x * x * x - 5.8733867 * x * x + 3.75112997 * x - 0.37001483;
        if (x is < 0.29 or > 0.56 || Math.Abs(y - line) > 0.025) return null;
        double n = (x - 0.3320) / (0.1858 - y), k = 449 * n * n * n + 3525 * n * n + 6823.3 * n + 5520.33;
        return (int)Math.Clamp(1_000_000 / k, 153, 500);
    }

    /// <summary>An sRGB color as Hue xy (the bridge keeps it within what the lights can show).</summary>
    public static (double X, double Y) ToXy(Color c)
    {
        static double Lin(int v) { double s = v / 255.0; return s > 0.04045 ? Math.Pow((s + 0.055) / 1.055, 2.4) : s / 12.92; }
        double r = Lin(c.R), g = Lin(c.G), b = Lin(c.B);
        double X = r * 0.664511 + g * 0.154324 + b * 0.162028;
        double Y = r * 0.283881 + g * 0.668433 + b * 0.047685;
        double Z = r * 0.000088 + g * 0.072310 + b * 0.986039;
        double sum = X + Y + Z;
        return sum <= 0 ? (0.3227, 0.329) : (Math.Round(X / sum, 4), Math.Round(Y / sum, 4));
    }

    /// <summary>The average color of several lights, kept bright.</summary>
    public static Color Average(IEnumerable<Color> colors)
    {
        var list = colors.ToList();
        if (list.Count == 0) return Color.White;
        double r = list.Average(c => c.R), g = list.Average(c => c.G), b = list.Average(c => c.B);
        double max = Math.Max(r, Math.Max(g, b));
        if (max <= 0) return Color.White;
        double k = 255 / max;
        return Color.FromArgb((int)Math.Min(255, r * k), (int)Math.Min(255, g * k), (int)Math.Min(255, b * k));
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // ---------- icons in the Stream Deck app ----------

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, Func<int, Bitmap> make, int s)
        {
            using var a = make(s); a.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
            using var b = make(s * 2); b.Save(Path.Combine(dir, name + "@2x.png"), ImageFormat.Png);
        }
        // The plugin and category logos are drawn files in the repo, not made here.
        Save("action", s => Bulb(s, Color.White), 20);
        Save("action-scene", s => Icon(PalettePath, s, Color.White), 20);
        Bitmap Full(string url, int s) { using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])); using var b = new Bitmap(ms); return new Bitmap(b, s, s); }
        Save("action-sleep", s => Icon(MoonPath, s, Color.White), 20);
        Save("action-color", s => Icon(DropPath, s, Color.White), 20);
        Save("action-white", s => Icon(SunPath, s, Color.White), 20);
        var warm = ColorTranslator.FromHtml("#FFB45A");
        Save("key-light", s => Full(Pictures.LampKey("ceiling", warm, [], null, false), s), 72);
        Save("key-hue", s => Full(Pictures.LampKey("hue", warm, [], null, false), s), 72);
        Save("key-sleep", s => Full(Pictures.Sleep(null, false), s), 72);
        Save("action-stream", s => Icon(RingPath, s, Color.White), 20);
        Save("key-stream", s => Full(Pictures.Ring(Paper(250), 1, true, null, false), s), 72);
        Save("key-scene", s => Full(Pictures.Scene("Relax", [warm], null, false), s), 72);
        File.WriteAllText(Path.Combine(dir, "bulb.svg"), BulbSvg("#fff"));
    }
}
