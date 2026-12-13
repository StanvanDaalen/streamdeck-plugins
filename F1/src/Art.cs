using System.Globalization;
using System.Net;
using SkiaSharp;
using Svg.Skia;

namespace F1;

/// <summary>
/// All artwork in one style: dark tile with a thin edge, white glyph with F1-red accents,
/// white label at the bottom and an optional status pill top right. Glyphs are drawn around
/// (0,0) in a box of roughly 90×70.
/// </summary>
public static class Art
{
    // formula1.com palette: F1 red, the near-black navy of the site, carbon greys.
    public const string Red = "#E10600", Tile = "#15151E", Edge = "#38383F", White = "#FFFFFF", Grey = "#949498";
    public const string Green = "#21C55D", Amber = "#FFB800";
    private const string Font = "Segoe UI Black, Segoe UI, Arial Black, sans-serif";

    // ------------------------------------------------------------ keys

    /// <summary>
    /// A key in the style of formula1.com cards: dark navy tile with the red border that runs along
    /// the top and round the top-right corner, glyph in the middle, heavy capitals at the bottom,
    /// optional status tag top left.
    /// </summary>
    /// <param name="upper">Labels are capitals; times like "-40s" keep their small s.</param>
    /// <param name="caption">Optional small line under the label (for example which race a key opens); without it the key is unchanged.</param>
    public static string Key(string glyph, string label, string? pill = null, string pillColor = Green, string labelColor = White, bool upper = true,
        string? caption = null, string captionColor = Grey)
    {
        // With a tag the icon is a little smaller and lower, so the tag top left keeps clear of it.
        // No text at all: the icon in the middle of the key.
        // Main menu look with labels off: the icon alone, a little larger, in the middle (the tag stays).
        if (Main && !Store.Current.KeyLabels) { label = ""; caption = null; }
        double y = caption == null ? (label.Length == 0 && pill == null ? 72 : 62) : 57, scale = caption == null ? 1 : 0.92;
        if (Main && label.Length == 0 && pill == null) scale = 1.15;
        if (pill != null) { y += 5; scale *= 0.82; }
        var icon = $"<g transform='translate(72 {N(y)}) scale({N(scale)})'>{glyph}</g>";
        var text = E(upper ? label.ToUpperInvariant() : label);
        return caption == null
            ? Frame(pill, pillColor, y) + icon +
              $"<text x='72' y='124' font-family='{Font}' font-size='17' font-weight='900' letter-spacing='0.4' text-anchor='middle' fill='{labelColor}'>{text}</text>" +
              "</svg>"
            : Frame(pill, pillColor, y) + icon +
              $"<text x='72' y='114' font-family='{Font}' font-size='17' font-weight='900' letter-spacing='0.4' text-anchor='middle' fill='{labelColor}'>{text}</text>" +
              $"<text x='72' y='132' font-family='{Font}' font-size='{(caption.Length > 13 ? 10 : 12)}' font-weight='700' text-anchor='middle' fill='{captionColor}'>{E(caption)}</text>" +
              "</svg>";
    }

    /// <summary>The "Main menu" key style: like the user's own page keys, not the formula1.com card.</summary>
    private static bool Main => Store.Current.KeyStyle == "main";

    private static string Frame(string? pill, string pillColor, double glowY = 72)
    {
        // The tag: a small rounded label top left, inside the corner's curve and clear of the edges.
        double w = pill == null ? 0 : Math.Max(22, 10 + pill.Length * 8);
        var p = pill == null ? "" :
            $"<rect x='13' y='13' width='{N(w)}' height='18' rx='9' fill='{pillColor}'/>" +
            $"<text x='{N(13 + w / 2)}' y='26.5' font-family='{Font}' font-size='12' font-weight='900' text-anchor='middle' fill='{Tile}'>{E(pill)}</text>";
        if (Main)
            // Dark key, a faint red wash from the top, a soft red glow behind the icon and a red ring right at the edge.
            return "<svg xmlns='http://www.w3.org/2000/svg' width='144' height='144' viewBox='0 0 144 144'><defs>" +
                   $"<linearGradient id='mw' x1='0' y1='0' x2='0' y2='1'><stop offset='0' stop-color='{Red}' stop-opacity='0.16'/><stop offset='1' stop-color='{Red}' stop-opacity='0'/></linearGradient>" +
                   $"<radialGradient id='mg' cx='72' cy='{N(glowY)}' r='64' gradientUnits='userSpaceOnUse'><stop offset='0' stop-color='{Red}' stop-opacity='0.28'/>" +
                   $"<stop offset='0.5' stop-color='{Red}' stop-opacity='0.09'/><stop offset='1' stop-color='{Red}' stop-opacity='0'/></radialGradient></defs>" +
                   "<rect x='0' y='0' width='144' height='144' rx='20' fill='#111116'/>" +
                   "<rect x='0' y='0' width='144' height='144' rx='20' fill='url(#mw)'/>" +
                   "<rect x='0' y='0' width='144' height='144' rx='20' fill='url(#mg)'/>" +
                   $"<rect x='2' y='2' width='140' height='140' rx='18' fill='none' stroke='{Red}' stroke-width='4'/>" + p;
        return "<svg xmlns='http://www.w3.org/2000/svg' width='144' height='144' viewBox='0 0 144 144'>" +
               $"<rect x='1' y='1' width='142' height='142' rx='18' fill='{Tile}' stroke='{Edge}' stroke-width='1.5'/>" +
               // the F1 site's red corner: along the top edge, round the corner and down the right side
               $"<path d='M62 1.75 H124 A18.25 18.25 0 0 1 142.25 20 V82' fill='none' stroke='{Red}' stroke-width='3.5' stroke-linecap='round'/>" +
               p;
    }

    /// <summary>
    /// An information key: a small title on top, one big value (a time, laps, a temperature) and
    /// a caption under it, like the timing graphics.
    /// </summary>
    public static string InfoKey(string title, string big, string caption, string bigColor, string? captionLead = null) =>
        Frame(null, Green) +
        $"<text x='72' y='38' font-family='{Font}' font-size='15' font-weight='900' letter-spacing='0.4' text-anchor='middle' fill='{Red}'>{E(title.ToUpperInvariant())}</text>" +
        $"<text x='72' y='84' font-family='{Font}' font-size='{(big.Length > 6 ? 28 : 36)}' font-weight='900' text-anchor='middle' fill='{bigColor}'>{E(big)}</text>" +
        $"<text x='72' y='112' font-family='{Font}' font-size='13' font-weight='700' text-anchor='middle' fill='{Grey}'>{E((captionLead != null ? captionLead + " · " : "") + caption)}</text>" +
        "</svg>";

    /// <summary>The next session: NEXT, where (the race weekend), what (FP1, Quali …) and when.</summary>
    /// <param name="countdown">Time left ("6d 21h", "3h 25m", "12m"); amber in the last hour.</param>
    public static string NextKey(string where, string what, string when, string countdown, bool soon) =>
        Frame(null, Green) +
        $"<text x='72' y='29' font-family='{Font}' font-size='12' font-weight='900' letter-spacing='0.6' text-anchor='middle' fill='{Red}'>NEXT</text>" +
        $"<text x='72' y='48' font-family='{Font}' font-size='{(where.Length > 10 ? 12 : 14)}' font-weight='900' letter-spacing='0.3' text-anchor='middle' fill='{White}'>{E(where.ToUpperInvariant())}</text>" +
        $"<text x='72' y='84' font-family='{Font}' font-size='{(what.Length > 6 ? 24 : 32)}' font-weight='900' text-anchor='middle' fill='{White}'>{E(what)}</text>" +
        $"<text x='72' y='106' font-family='{Font}' font-size='12' font-weight='700' text-anchor='middle' fill='{Grey}'>{E(when)}</text>" +
        $"<text x='72' y='127' font-family='{Font}' font-size='15' font-weight='900' text-anchor='middle' fill='{(soon ? Amber : White)}'>{E(countdown)}</text>" +
        "</svg>";

    private static string? LogoFile => new[] { "f1-logo.svg", "f1-logo.png" }.Select(f => Path.Combine(Store.Dir, f)).FirstOrDefault(File.Exists);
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
            if (Main && !Store.Current.KeyLabels) label = "";
            var key = $"{file}|{File.GetLastWriteTimeUtc(file).Ticks}|{label}|{pill}|{pillColor}|{Store.Current.KeyStyle}";
            if (PngCache.TryGetValue(key, out var hit)) return hit;
            var tile = Frame(pill, pillColor, label.Length > 0 ? 62 : 74) +
                $"<text x='72' y='124' font-family='{Font}' font-size='17' font-weight='900' letter-spacing='0.4' text-anchor='middle' fill='{White}'>{E(label.ToUpperInvariant())}</text></svg>";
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
            return PngCache[key] = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception e) { Store.Log("logo: " + e.Message); return null; }
    }

    /// <summary>Draws the logo file (SVG or bitmap) centred on (cx, cy), fitted inside maxW × maxH.</summary>
    private static void DrawLogo(SKCanvas canvas, string file, float cx, float cy, float maxW, float maxH)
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
    /// plugin, category, F1 Mode action and F1 Mode key images into an installed images folder and removes the
    /// matching SVGs, so Stream Deck shows that logo. Only for the installed copy; the repo keeps its own icons.
    /// </summary>
    public static int WriteBrandAssets(string dir)
    {
        var file = LogoFile;
        if (file == null) return 0;
        void Png(string name, byte[] png) => File.WriteAllBytes(Path.Combine(dir, name), png);
        byte[] Url(string? dataUrl) => dataUrl == null ? throw new InvalidOperationException("logo could not be drawn") : Convert.FromBase64String(dataUrl[(dataUrl.IndexOf(',') + 1)..]);

        Png("category.png", LogoIcon(file, 28)); Png("category@2x.png", LogoIcon(file, 56));
        Png("action-mode.png", LogoIcon(file, 20)); Png("action-mode@2x.png", LogoIcon(file, 40));
        var plugin = Url(KeyWithLogo(""));   // the logo already says F1, so no label
        Png("plugin.png", plugin); Png("plugin@2x.png", plugin);
        var mode = Url(KeyWithLogo("F1 Mode"));
        Png("key-mode.png", mode); Png("key-mode@2x.png", mode);
        foreach (var n in new[] { "category", "action-mode", "plugin", "key-mode" })
            File.Delete(Path.Combine(dir, n + ".svg"));
        return 4;
    }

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

    /// <summary>SVG rendered to a PNG data URL (the touch strip shows PNG reliably).</summary>
    public static string Png(string svg, int size)
    {
        var key = size + svg;
        if (PngCache.TryGetValue(key, out var hit)) return hit;
        using var bmp = new SKBitmap(size, size);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);
            DrawSvg(canvas, svg, size, size);
        }
        var ms = EncodePng(bmp);
        var url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        if (PngCache.Count > 64) PngCache.Clear();
        return PngCache[key] = url;
    }

    /// <summary>Draws SVG markup scaled to fill <paramref name="width"/>×<paramref name="height"/>.</summary>
    private static void DrawSvg(SKCanvas canvas, string svg, int width, int height)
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

    private static MemoryStream EncodePng(SKBitmap bmp)
    {
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new MemoryStream(data.ToArray());
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);
    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ glyphs

    /// <summary>Waving flag on a pole.</summary>
    public static string Flag(string color = Red) =>
        $"<path d='M-26 -32 V34' stroke='{White}' stroke-width='6' stroke-linecap='round'/>" +
        $"<path d='M-23 -30 C-6 -38 6 -22 30 -28 V4 C6 10 -6 -6 -23 2 Z' fill='{color}'/>";

    /// <summary>Chequered flag (race).</summary>
    public static string Chequered()
    {
        var squares = "";
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 6; c++)
                if ((r + c) % 2 == 0) squares += $"<rect x='{-23 + c * 9}' y='{-30 + r * 8}' width='9' height='8' fill='{White}'/>";
        return $"<path d='M-26 -32 V34' stroke='{White}' stroke-width='6' stroke-linecap='round'/>" +
               $"<rect x='-23' y='-30' width='54' height='32' fill='#050507' stroke='{White}' stroke-width='2'/>" + squares;
    }

    /// <summary>Stopwatch with a red hand (qualifying).</summary>
    public static string Stopwatch(string hand = Red) =>
        $"<circle cx='0' cy='4' r='27' fill='none' stroke='{White}' stroke-width='6'/>" +
        $"<rect x='-7' y='-33' width='14' height='7' rx='2' fill='{White}'/>" +
        $"<path d='M19 -20 L24 -25' stroke='{White}' stroke-width='5' stroke-linecap='round'/>" +
        $"<path d='M0 4 L12 -10' stroke='{hand}' stroke-width='5' stroke-linecap='round'/>" +
        $"<circle cx='0' cy='4' r='4' fill='{hand}'/>";

    /// <summary>Red "on air" dot with rings plus LIVE.</summary>
    public static string Live(string dot = Red) =>
        $"<circle cx='-38' cy='-2' r='7' fill='{dot}'/>" +
        $"<circle cx='-38' cy='-2' r='12' fill='none' stroke='{dot}' stroke-width='3' opacity='0.55'/>" +
        $"<text x='14' y='9' font-family='{Font}' font-size='26' font-weight='900' text-anchor='middle' fill='{White}'>LIVE</text>";

    /// <summary>Two clockwise arrows around a circle.</summary>
    public static string Sync() => Arc(200, 320, 26, White) + Arc(20, 140, 26, Red);

    /// <summary>Timing tower: three rows with position bars (session info).</summary>
    public static string Tower() =>
        $"<rect x='-30' y='-28' width='12' height='12' rx='2' fill='{Red}'/><rect x='-12' y='-28' width='42' height='12' rx='2' fill='{White}'/>" +
        $"<rect x='-30' y='-6' width='12' height='12' rx='2' fill='{White}'/><rect x='-12' y='-6' width='34' height='12' rx='2' fill='{White}'/>" +
        $"<rect x='-30' y='16' width='12' height='12' rx='2' fill='{White}'/><rect x='-12' y='16' width='26' height='12' rx='2' fill='{White}'/>";

    /// <summary>Power symbol (End session): a short stem in the ring's opening.</summary>
    public static string Power() =>
        $"<path d='{ArcPath(-50, 230, 27)}' fill='none' stroke='{Red}' stroke-width='7' stroke-linecap='round'/>" +
        $"<path d='M0 -32 V-12' stroke='{White}' stroke-width='7' stroke-linecap='round'/>";

    /// <summary>
    /// Four people in front of a screen (F1 Party). In a party the screen shows how many watch, in the sync
    /// colour; otherwise a play sign. Off: grey with a stroke through it, like the other on/off keys.
    /// </summary>
    public static string Party(bool on = true, string? count = null, string countColor = Green)
    {
        string c = on ? White : Grey, people = "";
        // one person per viewer, at most four, centred under the screen (not in a party: four)
        int n = count != null && int.TryParse(count, out var k) ? Math.Clamp(k, 1, 4) : 4;
        foreach (var x in Enumerable.Range(0, n).Select(i => (i - (n - 1) / 2.0) * 18))
            people += $"<circle cx='{N(x)}' cy='17' r='5' fill='{c}'/><path d='M{N(x - 7)} 36 Q{N(x - 7)} 25 {N(x)} 25 Q{N(x + 7)} 25 {N(x + 7)} 36 Z' fill='{c}'/>";
        var inside = count != null
            ? $"<text x='0' y='-6' font-family='{Font}' font-size='{(count.Length > 1 ? 26 : 30)}' font-weight='900' text-anchor='middle' fill='{countColor}'>{E(count)}</text>"
            : $"<path d='M-7 -26 L9 -17 L-7 -8 Z' fill='{(on ? Red : Grey)}'/>";
        return $"<rect x='-38' y='-40' width='76' height='46' rx='6' fill='none' stroke='{c}' stroke-width='5'/>" + inside + people +
               (on ? "" : $"<path d='M-40 36 L40 -42' stroke='{Tile}' stroke-width='12' stroke-linecap='round'/><path d='M-40 36 L40 -42' stroke='{c}' stroke-width='6' stroke-linecap='round'/>");
    }

    /// <summary>A calendar page with a red top (Start session: pick one in F1 Party's calendar).</summary>
    public static string Calendar()
    {
        var s = $"<rect x='-30' y='-26' width='60' height='54' rx='6' fill='none' stroke='{White}' stroke-width='6'/>" +
                $"<path d='M-30 -14 H30' stroke='{White}' stroke-width='6'/>" +
                $"<rect x='-27' y='-23' width='54' height='9' fill='{Red}'/>" +
                $"<path d='M-16 -34 V-20 M16 -34 V-20' stroke='{White}' stroke-width='6' stroke-linecap='round'/>";
        for (int r = 0; r < 2; r++)
            for (int c = 0; c < 3; c++)
                s += $"<rect x='{-19 + c * 15}' y='{-4 + r * 14}' width='8' height='8' rx='1.5' fill='{White}'/>";
        return s;
    }

    /// <summary>
    /// A monitor with an arrow (Hide / Show): down while F1 shows (press to put it away), up in grey while it is
    /// out of sight (press to bring it back).
    /// </summary>
    public static string Screen(bool hidden)
    {
        string c = hidden ? Grey : White;
        string arrow = hidden
            ? "M-12 -8 L0 -20 L12 -8 M0 -20 V2"
            : "M-12 -12 L0 0 L12 -12 M0 0 V-22";
        return $"<rect x='-36' y='-32' width='72' height='46' rx='6' fill='none' stroke='{c}' stroke-width='5'/>" +
               $"<path d='M0 14 V24 M-14 26 H14' stroke='{c}' stroke-width='5' stroke-linecap='round'/>" +
               $"<path d='{arrow}' fill='none' stroke='{Red}' stroke-width='6' stroke-linecap='round' stroke-linejoin='round'/>";
    }

    /// <summary>
    /// The Hide / Show monitor with a small refresh arrow at its bottom right: holding the key refreshes the
    /// streams.
    /// </summary>
    public static string ScreenRefresh(bool hidden) => Screen(hidden) +
        $"<circle cx='35' cy='15' r='17' fill='{Tile}'/>" +
        $"<g transform='translate(35 15) scale(0.5)'>{Arc(-50, 220, 22, hidden ? Grey : White)}</g>";

    /// <summary>Two arrows going round (Refresh), turned by angle degrees while it is busy.</summary>
    public static string Refresh(double angle = 0, string? color = null) =>
        $"<g transform='rotate({N(angle)})'>{Arc(-20, 140, 27, color ?? White)}{Arc(160, 320, 27, color ?? Red)}</g>";

    /// <summary>
    /// A key with a line running round its edge, filled to share (0–1): how long the key has been held, so you
    /// see the moment the hold counts.
    /// </summary>
    public static string WithEdgeProgress(string keySvg, double share)
    {
        const double len = 2 * (139 + 139) - (8 - 2 * Math.PI) * 17; // the rounded square's length round
        var ring = $"<rect x='2.5' y='2.5' width='139' height='139' rx='17' fill='none' stroke='{White}' stroke-width='5' " +
                   $"stroke-dasharray='{N(len * Math.Clamp(share, 0, 1))} {N(len)}'/>";
        int end = keySvg.LastIndexOf("</svg>", StringComparison.Ordinal);
        return end < 0 ? keySvg : keySvg[..end] + ring + keySvg[end..];
    }

    /// <summary>Arrow back to the left (Back, Page 1), all white: the key's red corner is the accent.</summary>
    public static string Back() =>
        $"<path d='M-8 -24 L-30 0 L-8 24 M-28 0 H30' fill='none' stroke='{White}' stroke-width='7' stroke-linecap='round' stroke-linejoin='round'/>";

    /// <summary>A circular arrow going back (anticlockwise) with the seconds inside (Replay).</summary>
    public static string Rewind(int seconds) =>
        // a clockwise arc with its arrowhead, mirrored: the arrow runs anticlockwise and ends top left
        $"<g transform='scale(-1 1)'>{Arc(-40, 250, 29, White)}</g>" +
        $"<text x='0' y='8' font-family='{Font}' font-size='22' font-weight='900' text-anchor='middle' fill='{Red}'>{seconds}</text>";

    /// <summary>An eye: open (shown) or shut with a stroke (hidden).</summary>
    public static string Eye(bool open = true)
    {
        string c = open ? White : Grey;
        var s = $"<path d='M-36 0 Q0 -30 36 0 Q0 30 -36 0 Z' fill='none' stroke='{c}' stroke-width='6' stroke-linejoin='round'/>" +
                $"<circle cx='0' cy='0' r='10' fill='{(open ? Red : Grey)}'/>";
        return open ? s : s + $"<path d='M-34 30 L34 -30' stroke='{Tile}' stroke-width='12' stroke-linecap='round'/><path d='M-34 30 L34 -30' stroke='{c}' stroke-width='6' stroke-linecap='round'/>";
    }

    /// <summary>A paper plane (send the invite): white with a grey fold, red speed lines behind it.</summary>
    public static string Plane() =>
        $"<path d='M-26 -2 L38 -30 L20 28 L4 12 Z' fill='{White}' stroke='{White}' stroke-width='3' stroke-linejoin='round'/>" +
        $"<path d='M4 12 L38 -30 L10 30 Z' fill='#B9BCC4' stroke='#B9BCC4' stroke-width='3' stroke-linejoin='round'/>" +
        $"<path d='M-40 14 H-22 M-34 26 H-12' stroke='{Red}' stroke-width='5' stroke-linecap='round'/>";

    /// <summary>The five start lights in their bar; lit = how many are red (Start together's countdown).</summary>
    public static string Lights(int lit)
    {
        var s = $"<rect x='-52' y='-14' width='104' height='28' rx='14' fill='none' stroke='{White}' stroke-width='3'/>";
        for (int i = 0; i < 5; i++)
            s += $"<circle cx='{-40 + i * 20}' cy='0' r='8' fill='{(i < lit ? Red : "#3A3A44")}'/>";
        return s;
    }

    public static string Play() => $"<path d='M-16 -26 L26 0 L-16 26 Z' fill='{White}'/>";
    public static string Pause() =>
        $"<rect x='-22' y='-26' width='15' height='52' rx='4' fill='{White}'/><rect x='7' y='-26' width='15' height='52' rx='4' fill='{White}'/>";

    /// <summary>Four corner arrows pointing out (go fullscreen).</summary>
    public static string Expand(string color = White) => Corners(color, outward: true);

    /// <summary>Four corner arrows pointing in (leave fullscreen).</summary>
    public static string Collapse(string color = White) => Corners(color, outward: false);

    private static string Corners(string color, bool outward)
    {
        // Each corner: an L-shaped bracket; outward brackets sit at the corners, inward ones near the centre.
        double o = outward ? 30 : 10, l = 16;
        string Br(int sx, int sy) =>
            outward
                ? $"M{N(sx * o)} {N(sy * (o - l))} V{N(sy * o)} H{N(sx * (o - l))}"
                : $"M{N(sx * o)} {N(sy * (o + l))} V{N(sy * o)} H{N(sx * (o + l))}";
        return $"<path d='{Br(-1, -1)} {Br(1, -1)} {Br(-1, 1)} {Br(1, 1)}' fill='none' stroke='{color}' stroke-width='7' stroke-linecap='round' stroke-linejoin='round'/>" +
               (outward ? $"<rect x='-12' y='-9' width='24' height='18' rx='2' fill='{Red}'/>" : "");
    }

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

    // An arc from a to b degrees (clockwise on screen) with an arrowhead at the end.
    private static string Arc(double a, double b, double r, string color)
    {
        double rad = b * Math.PI / 180, ex = r * Math.Cos(rad), ey = r * Math.Sin(rad);
        double tx = -Math.Sin(rad), ty = Math.Cos(rad);    // direction of travel at the end
        double nx = Math.Cos(rad), ny = Math.Sin(rad);     // outward normal
        double tipX = ex + tx * 11, tipY = ey + ty * 11;
        return $"<path d='{ArcPath(a, b, r)}' fill='none' stroke='{color}' stroke-width='7' stroke-linecap='round'/>" +
               $"<path d='M{N(ex + nx * 10)} {N(ey + ny * 10)} L{N(tipX)} {N(tipY)} L{N(ex - nx * 10)} {N(ey - ny * 10)} Z' fill='{color}'/>";
    }

    private static string ArcPath(double a, double b, double r)
    {
        double ra = a * Math.PI / 180, rb = b * Math.PI / 180;
        int large = b - a > 180 ? 1 : 0;
        return $"M{N(r * Math.Cos(ra))} {N(r * Math.Sin(ra))} A{N(r)} {N(r)} 0 {large} 1 {N(r * Math.Cos(rb))} {N(r * Math.Sin(rb))}";
    }

    // ------------------------------------------------------------ static files

    /// <summary>Static images written into the plugin folder at build time (name → svg).</summary>
    public static IEnumerable<(string Name, string Svg)> Assets()
    {
        yield return ("plugin", Key(F1Mark(), "F1"));
        yield return ("category", Icon(F1Mark(White), 28));   // white, like the other plugins in the action list
        foreach (var (name, glyph) in new[]
        {
            ("mode", F1Mark(White)), ("session", Tower()), ("flags", Flag(White)), ("zone", Bulb()), ("volume", Speaker()),
            ("latency", Clock()), ("live", Live(White)), ("sync", Party()), ("pause", Pause()),
            ("race", Chequered()), ("quali", Stopwatch(White)), ("fullscreen", Expand()), ("close", Power()), ("start", Lights(5)),
            ("replay", Rewind(10)), ("hide", ScreenRefresh(false)), ("refresh", Refresh()), ("invite", Plane()), ("back", Back()), ("profile", F1Mark(White)),
        })
            yield return ("action-" + name, Icon(glyph, 40));
        yield return ("key-mode", Key(F1Mark(), "F1 Mode"));
        yield return ("key-session", InfoKey("Session", "--:--", "Remaining", White));
        yield return ("key-flags", Key(Flag(), "Flags", "ON"));
        yield return ("key-live", Key(Live(), "Go live"));
        yield return ("key-sync", Key(Party(), "Party"));
        yield return ("key-close", Key(Power(), "End session"));
        yield return ("key-open", Key(Calendar(), "Start", caption: "pick a session"));
        yield return ("key-start", Key(Lights(0), "Start", caption: "together"));
        yield return ("key-replay", Key(Rewind(10), "Replay"));
        yield return ("key-hide", Key(ScreenRefresh(false), "Hide"));
        yield return ("key-refresh", Key(Refresh(), "Refresh"));
        yield return ("key-invite", Key(Plane(), "Invite"));
        yield return ("key-page1", Key(Back(), "Page 1"));
        yield return ("key-page", Key(Back(), "")); // without text, the arrow in the middle: for Stream Deck's own Go to Page
        yield return ("key-back", Key(Back(), "Back"));
        yield return ("key-profile", Key(F1Mark(), "F1"));
        yield return ("key-pause", Key(Pause(), "Pause"));
        yield return ("key-race", Key(Chequered(), "Race"));
        yield return ("key-quali", Key(Stopwatch(), "Quali"));
        yield return ("key-fullscreen", Key(Expand(), "Fullscreen"));
    }
}
