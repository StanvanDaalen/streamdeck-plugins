using System.Globalization;
using System.Net;
using SkiaSharp;
using Svg.Skia;

namespace F1;

/// <summary>
/// The shared drawing: PNG rendering, the user's own logo, the dials' icons and the static files. The keys
/// themselves are in ArtKeys.cs, their moving parts in Motion.cs.
/// </summary>
public static partial class Art
{
    // formula1.com palette: F1 red, the near-black navy of the site, carbon greys.
    public const string Red = "#E10600", Tile = "#15151E", Edge = "#38383F", White = "#FFFFFF", Grey = "#949498";
    public const string Green = "#21C55D", Amber = "#FFB800";
    private const string Font = "Segoe UI Black, Segoe UI, Arial Black, sans-serif";

    internal static string? LogoFile => new[] { "f1-logo.svg", "f1-logo.png" }.Select(f => Path.Combine(Store.Dir, f)).FirstOrDefault(File.Exists);
    public static bool HasLogo => LogoFile != null;

    /// <summary>
    /// A key with the user's own logo file (for example the official F1 logo) instead of a glyph,
    /// as PNG. The logo stays on this PC: it is read from the settings folder, never shipped.
    /// </summary>
    public static string? KeyWithLogo(string label, string? pill = null, string pillColor = Green)
    {
        var file = LogoFile;
        if (file == null) return null;
        try
        {
            if (!Look.Now.Labels) label = "";
            var key = $"{file}|{File.GetLastWriteTimeUtc(file).Ticks}|{label}|{pill}|{pillColor}|{Look.Now}";
            lock (PngCache) if (PngCache.TryGetValue(key, out var hit)) return hit;
            var tile = Frame((label.Length > 0 ? Under(label.ToUpperInvariant()) : "") + Tag(pill, pillColor));
            using var bmp = new SKBitmap(144, 144);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.Transparent);
                DrawSvg(canvas, tile, 144, 144);
                // Fit inside 104×56 above the label, centred; without a label the logo is larger and in the middle.
                if (label.Length > 0) DrawLogo(canvas, file, 72, 62, 104, 56);
                else DrawLogo(canvas, file, 72, 74, 112, 64);
            }
            var ms = EncodePng(bmp);
            var url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            lock (PngCache) PngCache[key] = url;
            return url;
        }
        catch (Exception e) { Store.Log("logo: " + e.Message); return null; }
    }

    /// <summary>Draws the logo file (SVG or bitmap) centred on (cx, cy), fitted inside maxW × maxH.</summary>
    internal static void DrawLogo(SKCanvas canvas, string file, float cx, float cy, float maxW, float maxH)
    {
        if (file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            using var logo = new SKSvg();
            logo.Load(file);
            var r = logo.Picture?.CullRect ?? SKRect.Empty;
            if (r.Width <= 0 || r.Height <= 0) return;
            float s = Math.Min(maxW / r.Width, maxH / r.Height);
            canvas.Save();
            canvas.Translate(cx - r.Width * s / 2, cy - r.Height * s / 2);
            canvas.Scale(s);
            canvas.Translate(-r.Left, -r.Top);
            canvas.DrawPicture(logo.Picture);
            canvas.Restore();
        }
        else
        {
            using var logo = SKBitmap.Decode(file);
            if (logo == null) return;
            float s = Math.Min(maxW / logo.Width, maxH / logo.Height);
            float w = logo.Width * s, h = logo.Height * s;
            using var img = SKImage.FromBitmap(logo);
            using var paint = new SKPaint { IsAntialias = true };
            canvas.DrawImage(img, SKRect.Create(cx - w / 2, cy - h / 2, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
        }
    }

    /// <summary>Only the logo on a transparent square of <paramref name="size"/> pixels, as PNG bytes, in plain white like the other plugins' icons in the action list.</summary>
    private static byte[] LogoIcon(string file, int size)
    {
        using var bmp = new SKBitmap(size, size);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);
            using var white = new SKPaint { ColorFilter = SKColorFilter.CreateBlendMode(SKColors.White, SKBlendMode.SrcIn) };
            canvas.SaveLayer(white);
            DrawLogo(canvas, file, size / 2f, size / 2f, size * 0.94f, size * 0.94f);
            canvas.Restore();
        }
        return EncodePng(bmp).ToArray();
    }

    /// <summary>
    /// Local branding: when the user has their own logo in the settings folder, writes PNG versions of the
    /// F1 Mode action and F1 Mode key images into an installed images folder and removes the
    /// matching SVGs, so Stream Deck shows that logo. Only for the installed copy; the repo keeps its own icons.
    /// </summary>
    public static int WriteBrandAssets(string dir)
    {
        var file = LogoFile;
        if (file == null) return 0;
        void Png(string name, byte[] png) => File.WriteAllBytes(Path.Combine(dir, name), png);
        byte[] Url(string? dataUrl) => dataUrl == null ? throw new InvalidOperationException("logo could not be drawn") : Bytes(dataUrl);

        Png("action-mode.png", LogoIcon(file, 20)); Png("action-mode@2x.png", LogoIcon(file, 40));
        var mode = Url(KeyWithLogo("F1 Mode"));
        Png("key-mode.png", mode); Png("key-mode@2x.png", mode);
        Look.Now = Look.Standard with { Style = "f1" };
        Png("old-mode.png", Url(Classic.KeyWithLogo("F1 Mode"))); // the action's own picture; the key follows its style
        foreach (var n in new[] { "action-mode", "old-mode" }) File.Delete(Path.Combine(dir, n + ".svg"));
        return 2;
    }

    private static byte[] Bytes(string dataUrl) => Convert.FromBase64String(dataUrl[(dataUrl.IndexOf(',') + 1)..]);

    /// <summary>"F1" in heavy italic with speed lines, in the spirit of F1 graphics (not the trademarked logo).</summary>
    public static string F1Mark(string color = Red) =>
        $"<path d='M-46 -10 H-22 M-50 0 H-26 M-46 10 H-30' stroke='{White}' stroke-width='4' stroke-linecap='round'/>" +
        $"<text x='12' y='17' font-family='{Font}' font-size='50' font-weight='900' font-style='italic' text-anchor='middle' fill='{color}' letter-spacing='-2'>F1</text>";

    /// <summary>Action-list / dial icon: only the glyph, on a transparent background.</summary>
    public static string Icon(string glyph, int size = 72) =>
        $"<svg xmlns='http://www.w3.org/2000/svg' width='{size}' height='{size}' viewBox='-50 -50 100 100'>{glyph}</svg>";

    public static string DataUrl(string svg) =>
        "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg));

    private static readonly Dictionary<string, string> PngCache = new();

    /// <summary>SVG rendered to a PNG data URL (Stream Deck shows PNG reliably; its own SVG drawing has no glow or clipping).</summary>
    /// <param name="keep">Off for the pictures of a movement: they come once.</param>
    public static string Png(string svg, int size, bool keep = true)
    {
        var key = size + svg;
        lock (PngCache) if (PngCache.TryGetValue(key, out var hit)) return hit;
        using var bmp = new SKBitmap(size, size);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);
            DrawSvg(canvas, svg, size, size);
        }
        var ms = EncodePng(bmp);
        var url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        if (keep) lock (PngCache) { if (PngCache.Count > 64) PngCache.Clear(); PngCache[key] = url; }
        return url;
    }

    /// <summary>Draws SVG markup scaled to fill <paramref name="width"/>×<paramref name="height"/>.</summary>
    internal static void DrawSvg(SKCanvas canvas, string svg, int width, int height)
    {
        using var doc = new SKSvg();
        doc.FromSvg(svg);
        if (doc.Picture is not { } pic) return;
        var r = pic.CullRect;
        if (r.Width <= 0 || r.Height <= 0) return;
        canvas.Save();
        canvas.Scale(width / r.Width, height / r.Height);
        canvas.Translate(-r.Left, -r.Top);
        canvas.DrawPicture(pic);
        canvas.Restore();
    }

    internal static MemoryStream EncodePng(SKBitmap bmp)
    {
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new MemoryStream(data.ToArray());
    }

    internal static string E(string s) => WebUtility.HtmlEncode(s);
    internal static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ dial icons, drawn around (0,0)

    /// <summary>Waving flag on a pole.</summary>
    public static string Flag(string color = Red) =>
        $"<path d='M-26 -32 V34' stroke='{White}' stroke-width='6' stroke-linecap='round'/>" +
        $"<path d='M-23 -30 C-6 -38 6 -22 30 -28 V4 C6 10 -6 -6 -23 2 Z' fill='{color}'/>";

    public static string Bulb(string color = White) =>
        $"<path d='M0 -34 A22 22 0 0 1 13 6 V14 H-13 V6 A22 22 0 0 1 0 -34 Z' fill='{color}'/>" +
        $"<rect x='-11' y='18' width='22' height='5' rx='2' fill='{color}'/><rect x='-8' y='26' width='16' height='5' rx='2' fill='{color}'/>";

    public static string Speaker(string color = White, bool muted = false) =>
        $"<path d='M-30 -10 H-16 L4 -28 V28 L-16 10 H-30 Z' fill='{color}'/>" +
        (muted
            ? $"<path d='M14 -12 L34 8 M34 -12 L14 8' stroke='{Red}' stroke-width='6' stroke-linecap='round'/>"
            : $"<path d='M14 -12 A16 16 0 0 1 14 12 M22 -22 A30 30 0 0 1 22 22' fill='none' stroke='{color}' stroke-width='5' stroke-linecap='round'/>");

    public static string Clock(string color = White) =>
        $"<circle cx='0' cy='0' r='28' fill='none' stroke='{color}' stroke-width='6'/>" +
        $"<path d='M0 0 V-16 M0 0 L12 8' stroke='{color}' stroke-width='6' stroke-linecap='round'/>";

    // ------------------------------------------------------------ static files

    /// <summary>A 24×24 icon for the action list.</summary>
    private static string ListIcon(string icon, double scale = 3.6) => Icon($"<g transform='scale({N(scale)}) translate(-12 -12)'>{icon}</g>", 40);

    /// <summary>The icons in the action list, written into the plugin folder at build time (name → svg).</summary>
    public static IEnumerable<(string Name, string Svg)> ActionIcons()
    {
        // The plugin and category logos are drawn files in the repo, not made here.
        var m = Motion.Rest;
        foreach (var (name, icon) in new[]
        {
            ("session", Tower()), ("flags", PanelIcon()), ("live", Live(m)), ("pause", Pause(m)), ("race", Chequered(m)), ("quali", Stopwatch(m)),
            ("fullscreen", Fullscreen(false, m)), ("close", Power(m)), ("replay", Rewind(10, m)), ("hide", Eye(false, m)), ("refresh", Refresh(m)),
            ("invite", Plane(m)), ("back", Back(m)), ("gp", Fill("M4 2h2.4v20H4zM7.500 3h14l-3.500 5.500L21.500 14h-14z")), ("weekend", Calendar(m)),
            ("weather", Dot(12, 12, 4.6) + Line("M12 2.500v2.300M12 19.200v2.300M2.500 12h2.300M19.200 12h2.300M5.300 5.300l1.600 1.600M17.100 17.100l1.600 1.600M18.700 5.300l-1.600 1.600M6.900 17.100l-1.600 1.600", 2.4)),
            ("top3", Podium()), ("standings", Cup()),
        })
            yield return ("action-" + name, ListIcon(icon));
        yield return ("action-start", ListIcon(Lights(5), 2.8));
        yield return ("action-sync", Icon(PartyIcon(4, White, m), 40));
        foreach (var (name, glyph) in new[] { ("mode", F1Mark(White)), ("profile", F1Mark(White)), ("zone", Bulb()), ("volume", Speaker()), ("latency", Clock()) })
            yield return ("action-" + name, Icon(glyph, 40));
    }

    /// <summary>What a key shows before the plugin runs, and in Stream Deck's list (name → svg; written as PNG).</summary>
    public static IEnumerable<(string Name, string Svg)> KeyImages()
    {
        var m = Motion.Rest;
        yield return ("key-mode", Key(F1Mark(m), "F1 Mode"));
        yield return ("key-session", InfoKey("Session", "--:--", "Remaining", White));
        yield return ("key-flags", TrackKey(TrackState.Clear, 99, m));
        yield return ("key-live", Key(Live(m), "Live"));
        yield return ("key-sync", PartyKey(4, Green, m));
        yield return ("key-close", Key(Power(m), "End session"));
        yield return ("key-start", Key(Lights(0), "Start"));
        yield return ("key-replay", Key(Rewind(10, m), "Replay"));
        yield return ("key-hide", Key(Eye(false, m), "Hide"));
        yield return ("key-refresh", Key(Refresh(m), "Refresh"));
        yield return ("key-invite", Key(Plane(m), "Invite"));
        yield return ("key-page1", Key(Back(m), "Page 1"));
        yield return ("key-page", Key(Back(m), "")); // without text, the arrow in the middle: for Stream Deck's own Go to Page
        yield return ("key-back", Key(Back(m), "Back"));
        yield return ("key-profile", Key(F1Mark(m), "F1"));
        yield return ("key-pause", Key(Pause(m), "Pause"));
        yield return ("key-race", Key(Chequered(m), "Race"));
        yield return ("key-quali", Key(Stopwatch(m), "Quali"));
        yield return ("key-fullscreen", Key(Fullscreen(false, m), "Fullscreen"));
        yield return ("key-gp", GrandPrixKey("nl", "Dutch", 15, false, false, m));
        yield return ("key-weekend", WeekendKey("Race", "15:00", "Sun 30 Aug", SessionLook.Coming, true, false, false, m));
        yield return ("key-weather", WeatherKey(Sky.Sun, "24°", "TRACK 38°", "RAIN 0%", true, m));
        yield return ("key-top3", TowerKey("Top 3", new TowerRow[] { new("VER", "#4781d7", ""), new("NOR", "#ff8000", "+2.4"), new("LEC", "#e8002d", "+5.1") }, m));
        yield return ("key-standings", TowerKey("Standings", new TowerRow[] { new("NOR", "#ff8000", "218"), new("VER", "#4781d7", "206"), new("LEC", "#e8002d", "187") }, m));
    }

    /// <summary>Build step: every static image into the plugin's images folder.</summary>
    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var (name, svg) in ActionIcons()) File.WriteAllText(Path.Combine(dir, name + ".svg"), svg);
        // what keys from before 1.34 show until the plugin runs (and the picture for Go to Page of then)
        Look.Now = Look.Standard with { Style = "f1" };
        foreach (var (name, svg) in Classic.KeyImages())
            File.WriteAllText(Path.Combine(dir, (name == "key-page" ? name : "old" + name[3..]) + ".svg"), svg);
        Look.Now = Look.Standard;
        foreach (var (name, svg) in KeyImages())
        {
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), Bytes(Png(svg, 72)));
            File.WriteAllBytes(Path.Combine(dir, name + "@2x.png"), Bytes(Png(svg, 144)));
        }
    }
}
