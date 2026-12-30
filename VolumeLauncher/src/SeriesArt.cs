using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Text;

namespace GameVolume;

/// <summary>
/// The pictures of the keys for series (Series Key, Video Control, Upcoming, Trakt) and of the dials when they open up:
/// drawn as SVG, 144x144 for a key and 200x100 for a dial.
/// </summary>
internal static partial class SeriesArt
{
    public const string Gold = "#e3ad35", Green = "#46d39a";
    private const string Soft = "#d5d8de", Grey = "#b9bec9";

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Url(string svg) => "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
    private static string Key(string inside) => Url($"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"144\" height=\"144\" viewBox=\"0 0 144 144\">{inside}</svg>");

    private static string Text(string value, double x, double y, int size, string fill, int weight, string anchor = "start") =>
        $"<text x=\"{N(x)}\" y=\"{N(y)}\" font-family=\"Segoe UI\" font-size=\"{size}\" font-weight=\"{weight}\" text-anchor=\"{anchor}\" fill=\"{fill}\">{WebUtility.HtmlEncode(value)}</text>";

    /// <summary>As wide as the rim of every other key.</summary>
    private static string Border(string color, double width, double opacity) => GameVolume.Block.Now.Bare ? "" : opacity >= .4 ? GameVolume.Block.RimSvg(color) :
        $"<rect x=\"{N(width / 2)}\" y=\"{N(width / 2)}\" width=\"{N(144 - width)}\" height=\"{N(144 - width)}\" rx=\"{N(20 - width / 2)}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"{N(width)}\" stroke-opacity=\"{N(opacity)}\"/>";

    /// <summary>The color of the service, for the rim and the timeline of everything that shows a series; white for a service without a color.</summary>
    public static string ServiceColor(string? service) =>
        service == null ? Gold : (StreamingServices.All.FirstOrDefault(s => s.Id == service)?.Color ?? "#d5d8de").ToLowerInvariant();

    // ---------- the look of a key ----------

    /// <summary>Border: as designed. Icon: without a background and a border. Color: a background of your own. The settings are called the same in the other plugins.</summary>
    public readonly record struct Look(string Style, string Color)
    {
        public const string DefaultColor = "#2b4a7a"; // keep in step with watch.html and series.html
        public static readonly Look Border = new("border", DefaultColor);
        public static Look Of(string style, string color) =>
            new(style is "icon" or "color" ? style : "border", color.Length == 7 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit) ? color : DefaultColor);
        public bool IsBorder => Style == "border";
        public bool IsIcon => Style == "icon";
        public bool Own => Style == "color";
        /// <summary>What is drawn on it goes dark on a light color.</summary>
        public bool Light => Own && ColorTranslator.FromHtml(Color) is var c && .299 * c.R + .587 * c.G + .114 * c.B > 150;
        public string Ink => Light ? "#111318" : "#ffffff";
    }

    /// <param name="active">Something is going on: a clear rim on your own color. An icon has no rim, so its drawing has to tell.</param>
    private static string Key(Look look, string back, string rim, string inside, bool active = false)
    {
        if (look.IsBorder) return Key(back + inside + rim);
        if (look.IsIcon) return Key(inside);
        if (look.Light) foreach (var light in new[] { "#fff\"", Soft + "\"", Grey + "\"", Gold + "\"" }) inside = inside.Replace(light, look.Ink + "\"");
        return Key($"<rect width=\"144\" height=\"144\" rx=\"20\" fill=\"{look.Color}\"/>" + inside + (active ? Border(look.Ink, 4, 1) : Border(look.Ink, 2.5, .3)));
    }

    // ---------- the color of a series ----------

    private static readonly ConcurrentDictionary<string, (string Light, string Dark)> Colors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>From its poster, dark enough for white letters; the service's color until that is there.</summary>
    public static (string Light, string Dark) ColorsOf(string series, string art, string? service)
    {
        var key = series.Length > 0 ? series : art;
        if (key.Length > 0 && Colors.TryGetValue(key, out var known)) return known;
        var poster = SettingsStore.Current.EpisodeArt ? EpisodeArt.Poster(series, art) : null;
        string accent = service ?? "#6b7280";
        if (poster != null) lock (poster) accent = ArtworkService.AccentOf(poster) is var a && a != "#FFFFFF" ? a : "#8a93a3";
        var pair = (Mix(accent, .52), Mix(accent, .17));
        if (poster != null) Colors[key] = pair;
        return pair;
    }

    private static string Mix(string color, double part)
    {
        var c = ColorTranslator.FromHtml(color);
        int P(int v, int with) => (int)(v * part + with * (1 - part));
        return $"#{P(c.R, 14):X2}{P(c.G, 16):X2}{P(c.B, 22):X2}";
    }

    // ---------- the logo of a service ----------

    private static readonly ConcurrentDictionary<(Bitmap, bool), string> Logos = new();

    /// <summary>A white logo in the dark, for a light background.</summary>
    private static string Darkened(Bitmap logo)
    {
        using var dark = new Bitmap(logo.Width, logo.Height);
        using (var g = Graphics.FromImage(dark))
        using (var paint = new System.Drawing.Imaging.ImageAttributes())
        {
            paint.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(new float[][] { [0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 1, 0], [.067f, .075f, .094f, 0, 1] }));
            g.DrawImage(logo, new Rectangle(0, 0, logo.Width, logo.Height), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, paint);
        }
        return ArtworkService.DataUrl(dark);
    }

    /// <summary>Its logo to draw in a picture; White: with space around it. Lock it while drawing.</summary>
    internal static (Bitmap Picture, bool White)? LogoPicture(string? service) =>
        service != null && Plugin.ParseTile(service) is { } tile && Plugin.LogoOf(tile) is { } picture ? (picture, ServiceLogos.White(service)) : null;

    /// <summary>Its logo about this size, with its left edge and middle there. Nothing while it is not ready.</summary>
    private static string Logo(string service, double left, double middle, double size, bool center = false, bool dark = false)
    {
        if (Plugin.ParseTile(service) is not { } tile || Plugin.LogoOf(tile) is not { } picture) return "";
        string data;
        bool white;
        lock (picture) { white = ServiceLogos.White(service); data = Logos.GetOrAdd((picture, dark && white), k => k.Item2 ? Darkened(k.Item1) : ArtworkService.DataUrl(k.Item1)); }
        double side = white ? size / .74 : size; // the white ones have space around them
        double x = center ? left - side / 2 : left - (side - size) / 2;
        return $"<image x=\"{N(x)}\" y=\"{N(middle - side / 2)}\" width=\"{N(side)}\" height=\"{N(side)}\" xlink:href=\"{data}\"/>";
    }

    // ---------- keys ----------

    /// <summary>The largest size at which the name fits; on two lines when it is long.</summary>
    private static string Name(string name, double x, double bottom, int most, int room)
    {
        for (int size = most; size >= (name.Trim().Contains(' ') ? 23 : 15); size--)
            if (KeyMedia.Fit(name, size, true, room) == name.Trim()) return Text(name.Trim(), x, bottom, size, "#fff", 700);
        const int two = 22;
        var words = name.Trim().Split(' ');
        int split = Enumerable.Range(1, words.Length).TakeWhile(n => KeyMedia.Fit(string.Join(' ', words[..n]), two, true, room) == string.Join(' ', words[..n])).DefaultIfEmpty(0).Last();
        if (split == 0 || split == words.Length) return Text(KeyMedia.Fit(name, two, true, room), x, bottom, two, "#fff", 700);
        return Text(string.Join(' ', words[..split]), x, bottom - 24, two, "#fff", 700) + Text(KeyMedia.Fit(string.Join(' ', words[split..]), two, true, room), x, bottom, two, "#fff", 700);
    }

    /// <summary>A name that does not fit on two rows: on three small ones, the last one ending here. Null when two are enough.</summary>
    private static string? LongName(string name, double x, double bottom, int room)
    {
        const int size = 17;
        bool Fits(string s, int at) => KeyMedia.Fit(s, at, true, room) == s;
        List<string> Fill(int at)
        {
            var rows = new List<string>();
            foreach (var word in name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (rows.Count > 0 && Fits(rows[^1] + " " + word, at)) rows[^1] += " " + word; else rows.Add(word);
            return rows;
        }
        if (Fill(22) is var two && two.Count <= 2 && (two.Count == 1 || two.All(r => Fits(r, 22)))) return null;
        var three = Fill(size);
        if (three.Count > 3) three = three.Take(2).Append(string.Join(' ', three.Skip(2))).ToList();
        return string.Concat(three.Select((row, i) => Text(KeyMedia.Fit(row, size, true, room), x, bottom - 19 * (three.Count - 1 - i), size, "#fff", 700)));
    }

    private static string Gradient((string Light, string Dark) c) =>
        $"<defs><linearGradient id=\"g\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"1\"><stop offset=\"0\" stop-color=\"{c.Light}\"/><stop offset=\"1\" stop-color=\"{c.Dark}\"/></linearGradient></defs><rect width=\"144\" height=\"144\" rx=\"20\" fill=\"url(#g)\"/>";

    /// <param name="line">Below the name: "S5 E12", "Playing", "Opening…".</param>
    /// <param name="done">How far you are, 0 to 1; null without a bar.</param>
    /// <param name="corner">"play" or "pause": the sign at the top right on a key for what you watched last.</param>
    public static string Series(Look look, string name, string? service, (string, string) colors, string line, double? done, bool playing, bool fresh, string? corner, string? picture = null, int? minutes = null)
    {
        if (look.IsBorder) return Watchable(name, service, line, done, playing, fresh, corner, picture, minutes);
        var sb = new StringBuilder();
        if (service != null) sb.Append(Logo(service, 18, 30, 26, dark: look.Light));
        if (corner == "pause") sb.Append("<path d=\"M110 16v18M121 16v18\" stroke=\"#fff\" stroke-width=\"6\" stroke-linecap=\"round\"/>");
        else if (corner == "play") sb.Append("<path d=\"M108 15v20l17-10z\" fill=\"#fff\" stroke=\"#fff\" stroke-width=\"3\" stroke-linejoin=\"round\"/>");
        else if (fresh) sb.Append($"<circle cx=\"123\" cy=\"24\" r=\"6\" fill=\"{Gold}\"/>");
        var longName = LongName(name, 18, 103, 110); // then which episode stands beside the logo
        sb.Append(longName ?? Name(name, 18, 85, 34, 110));
        sb.Append(Text(KeyMedia.Fit(line, 17, false, longName == null ? 110 : 60), longName == null ? 18 : 50, longName == null ? 107 : 36, 17, playing ? "#fff" : look.IsBorder ? GameVolume.Block.SoftHex(ServiceColor(service)) : Soft, playing ? 700 : 400));
        if (done is { } part)
        {
            sb.Append("<rect x=\"18\" y=\"117\" width=\"108\" height=\"6\" rx=\"3\" fill=\"#fff\" fill-opacity=\".25\"/>");
            if (part > 0) sb.Append($"<rect x=\"18\" y=\"117\" width=\"{N(Math.Max(6, Math.Round(108 * part)))}\" height=\"6\" rx=\"3\" fill=\"{ServiceColor(service)}\"/>");
        }
        else if (minutes is { } long_) // not begun yet: how long it is, where the bar would be
            sb.Append($"<g fill=\"none\" stroke=\"#fff\" stroke-opacity=\".85\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><circle cx=\"24.500\" cy=\"121\" r=\"6\"/><path d=\"M24.500 117.500v3.800l2.500 1.500\"/></g>")
                .Append(Text(long_ >= 60 ? $"{long_ / 60}h {long_ % 60:00}" : $"{long_} min", 36, 126.5, 15, "#fff", 600));
        // Its picture, dark where the words are.
        var back = picture == null ? GameVolume.Block.GlowSvg(ServiceColor(service), always: true)! : "<defs><clipPath id=\"k\"><rect width=\"144\" height=\"144\" rx=\"20\"/></clipPath><linearGradient id=\"d\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0\" stop-opacity=\".5\"/><stop offset=\".3\" stop-opacity=\".12\"/><stop offset=\".62\" stop-opacity=\".78\"/><stop offset=\"1\" stop-opacity=\".95\"/></linearGradient></defs>"
            + $"<g clip-path=\"url(#k)\"><image width=\"144\" height=\"144\" xlink:href=\"{picture}\"/><rect width=\"144\" height=\"144\" fill=\"url(#d)\"/></g>";
        return Key(look, back, Border(ServiceColor(service), 5, 1), sb.ToString(), playing);
    }

    /// <summary>Asks whether this series may go from your keys; the next press does it.</summary>
    public static string AskRemove(Look look, string name) => Key(look, GameVolume.Block.GlowSvg("#ff4545", always: true)!, Border("#ff4545", 5, 1),
        Text(KeyMedia.Fit(name, 17, true, 112), 72, 36, 17, "#fff", 700, "middle") + "<path d=\"M58 52l28 28M86 52L58 80\" stroke=\"#ff6b6b\" stroke-width=\"8\" stroke-linecap=\"round\"/>"
        + Text("Press again", 72, 107, 17, "#fff", 600, "middle") + Text("to remove", 72, 126, 16, "#ffb3b3", 400, "middle"));

    /// <summary>A key for which there is no series (yet).</summary>
    public static string Nothing(Look look, string? say = null) => Key(look, "", Border("#fff", 2.5, .18),
        "<g fill=\"none\" stroke=\"#fff\" stroke-opacity=\".28\" stroke-width=\"6\" stroke-linecap=\"round\" stroke-linejoin=\"round\">"
        + (say is null ? "<rect x=\"36\" y=\"42\" width=\"72\" height=\"48\" rx=\"8\"/><path d=\"M57 104h30\"/></g>"
            : "<rect x=\"42\" y=\"30\" width=\"60\" height=\"52\" rx=\"8\"/><path d=\"M42 48h60M57 22v14M87 22v14\"/></g>" + Text(say, 72, 114, 17, Grey, 400, "middle")));

    /// <summary>An icon of the block, centred: its drawing in a box of 24, with where it starts and how large.</summary>
    private static string Icon(string paths, double x, double y, double scale) =>
        $"<g transform=\"translate({N(x)} {N(y)}) scale({scale.ToString("0.###", CultureInfo.InvariantCulture)})\" fill=\"none\" stroke=\"#fff\" stroke-width=\"1.7\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{paths}</g>";

    /// <summary>One of the keys that control the video. <paramref name="left"/> and <paramref name="right"/>: joined to the key there, so without an edge on that side.</summary>
    public static string Control(Look look, string what, int seconds, bool playing, bool on, bool left, bool right)
    {
        double x = left ? -30 : 2, end = right ? 174 : 142;
        string number = Text(seconds.ToString(CultureInfo.InvariantCulture), 72, 80.5, 23, "#fff", 700, "middle");
        string icon = what switch
        {
            "back" => Icon("<path d=\"M4 4v5h5\"/><path d=\"M4.5 9A8.7 8.7 0 1 1 3.3 13\"/>", 36.93, 33.79, 2.925) + number,
            "forward" => Icon("<path d=\"M20 4v5h-5\"/><path d=\"M19.5 9A8.7 8.7 0 1 0 20.7 13\"/>", 36.87, 33.79, 2.925) + number,
            "next" => Icon("<path d=\"M5 4.5v15l10.5-7.5zM19 4.5v15\" fill=\"#fff\"/>", 30.32, 30.32, 3.473),
            "fullscreen" => Icon("<path d=\"M3 9V3h6M15 3h6v6M21 15v6h-6M9 21H3v-6\"/>", 36.67, 36.67, 2.944),
            "watched" when on && !look.IsBorder => Icon("<circle cx=\"12\" cy=\"12\" r=\"9\" fill=\"#fff\"/>", 36.67, 36.67, 2.944) + Icon("<path d=\"M8 12.3l2.8 2.8L16.2 9.5\"/>", 36.67, 36.67, 2.944).Replace("#fff", look.IsIcon ? "#000" : look.Color),
            "watched" => Icon("<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M8 12.3l2.8 2.8L16.2 9.5\"/>", 36.67, 36.67, 2.944),
            _ when playing => "<rect x=\"49\" y=\"46\" width=\"14\" height=\"52\" rx=\"4.5\" fill=\"#fff\"/><rect x=\"81\" y=\"46\" width=\"14\" height=\"52\" rx=\"4.5\" fill=\"#fff\"/>",
            _ => Icon("<path d=\"M7 4.5v15l12.5-7.5z\" fill=\"#fff\"/>", 25.98, 30.32, 3.473),
        };
        string shape = $"<rect x=\"{N(x)}\" y=\"2\" width=\"{N(end - x)}\" height=\"140\" rx=\"18\"";
        if (look.IsIcon) return Key(icon);
        if (look.Own) return Key($"{shape} fill=\"{look.Color}\" stroke=\"{look.Ink}\" stroke-width=\"3\" stroke-opacity=\".3\"/>{icon.Replace("#fff\"", look.Ink + "\"")}");
        if (GameVolume.Block.WashSvg(Green, 1, on) is { } wash) return Key(wash + icon + GameVolume.Block.RimSvg(Green));
        return Key($"{shape} fill=\"#17191e\"/>{shape} fill=\"{Green}\" fill-opacity=\"{(on ? ".6" : ".13")}\" stroke=\"{Green}\" stroke-width=\"3\"/>{icon}");
    }

    public static string Upcoming(Look look, string name, (string Light, string Dark) colors, DateTime airs, string episode, bool remind, string? service = null, string? scene = null, bool grey = false)
    {
        if (look.IsBorder) return Coming(name, airs, episode, remind, service, scene, grey);
        var local = airs.ToLocalTime();
        int days = (local.Date - DateTime.Today).Days;
        var day = days <= 0 ? "Today" : days == 1 ? "Tomorrow" : local.ToString("ddd d MMM", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        var own = service == null ? "#6b7280" : ServiceColor(service);
        var back = GameVolume.Block.GlowSvg(own, always: true)!;
        sb.Append(Text(day, 18, 34, remind ? 16 : 20, "#fff", 700)); // the bell stands beside it
        if (remind) sb.Append($"<path transform=\"translate(-6 6)\" d=\"M113 28c2.500-2.500 2.500-5 2.500-8a7.500 7.500 0 0 1 15 0c0 3 0 5.500 2.500 8zM120 32h6\" fill=\"{Gold}\" stroke=\"{Gold}\" stroke-width=\"3\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>");
        sb.Append(LongName(name, 18, 95, 110) ?? Name(name, 18, 88, 31, 110));
        sb.Append(Text($"{episode} \u00b7 {local.ToString("HH:mm", CultureInfo.InvariantCulture)}", 18, 117, 17, look.IsBorder ? GameVolume.Block.SoftHex(own) : Grey, 400));
        return Key(look, back, Border(service == null ? "#6b7280" : ServiceColor(service), 5, 1), sb.ToString(), remind);
    }

    /// <summary>On one line as large as it fits, else on two.</summary>
    private static string UnderPicture(string name, double x, double bottom, int room)
    {
        name = name.Trim();
        for (int size = 21; size >= 17; size--) if (KeyMedia.Fit(name, size, true, room) == name) return Text(name, x, bottom, size, "#fff", 700);
        var words = name.Split(' ');
        int split = Enumerable.Range(1, words.Length).TakeWhile(n => string.Join(' ', words[..n]) is var s && KeyMedia.Fit(s, 17, true, room) == s).DefaultIfEmpty(0).Last();
        if (split == 0 || split == words.Length) return Text(KeyMedia.Fit(name, 17, true, room), x, bottom, 17, "#fff", 700);
        return Text(string.Join(' ', words[..split]), x, bottom - 19, 17, "#fff", 700) + Text(KeyMedia.Fit(string.Join(' ', words[split..]), 17, true, room), x, bottom, 17, "#fff", 700);
    }

    public static string Trakt(Look look) => Key(look, "<rect width=\"144\" height=\"144\" rx=\"20\" fill=\"#6236cc\"/>", Border("#fff", 2, .18),
        "<g transform=\"translate(35 35) scale(1.21)\" fill=\"none\" stroke=\"#fff\" stroke-width=\"6\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"M56 38.95A27.5 27.5 0 1 1 36.19 3.2\"/>"
        + "<path d=\"M16.93 27.11L35.82 42.96M29.92 34.75L53.89 6.17M56.69 18.31L42.49 35.24M26.88 22.41L23.36 19.45\"/></g>");

    // ---------- what is open now ----------

    private const string Tile = "#34373e", Front = "#2fbf71";

    /// <summary>The spark for AI in a browser, or for an app without an icon.</summary>
    public static string Spark() => Key("<rect width=\"144\" height=\"144\" rx=\"30\" fill=\"#ff8330\"/>"
        + Icon("<path d=\"M11 4l1.9 5.1L18 11l-5.1 1.9L11 18l-1.900-5.100L4 11l5.100-1.900z\" fill=\"#fff\"/><path d=\"M19 3v4M17 5h4M19 17v4M17 19h4\"/>", 38, 38, 2.8));

    /// <summary>What is open: large what is in front, small what the next press goes to.</summary>
    public static string NowOpen(Look look, IReadOnlyList<string> pictures, int front)
    {
        string Picture(int i, int x, int y, int size) => $"<image x=\"{x}\" y=\"{y}\" width=\"{size}\" height=\"{size}\" preserveAspectRatio=\"xMidYMid meet\" xlink:href=\"{pictures[i]}\"/>";
        // The small ones keep free of what is behind them.
        var ground = look.IsBorder ? Tile : look.IsIcon ? "#000" : look.Color;
        var sb = new StringBuilder();
        if (pictures.Count == 0)
            sb.Append("<g opacity=\".4\" fill=\"none\" stroke=\"#fff\" stroke-width=\"6\" stroke-linejoin=\"round\"><rect x=\"38\" y=\"45\" width=\"68\" height=\"54\" rx=\"8\"/><path d=\"M38 61h68\"/></g>");
        else if (pictures.Count == 1)
            sb.Append(Picture(0, 29, 29, 86)).Append($"<circle cx=\"114\" cy=\"31\" r=\"9\" fill=\"{Front}\" stroke=\"{ground}\" stroke-width=\"4\"/>");
        else
        {
            sb.Append(Picture(front, 16, 16, 80)).Append($"<rect x=\"75\" y=\"75\" width=\"58\" height=\"58\" rx=\"14\" fill=\"{ground}\"/>").Append(Picture((front + 1) % pictures.Count, 80, 80, 48));
            for (int i = 0; i < pictures.Count; i++) sb.Append($"<circle cx=\"118\" cy=\"{26 + i * 15}\" r=\"4.5\" fill=\"{(i == front ? Front : "#7b808b")}\"/>");
        }
        return Key(look, $"<rect width=\"144\" height=\"144\" rx=\"20\" fill=\"{Tile}\"/>", "", sb.ToString());
    }

    // ---------- the list of actions in Stream Deck ----------

    /// <summary>In a box of 24, in one color.</summary>
    public static readonly (string Name, string Svg)[] ListIcons =
    {
        ("serieskey", "<rect x=\"3\" y=\"7\" width=\"18\" height=\"13\" rx=\"2.5\"/><path d=\"M7 3.500h10M6.500 16.500h7\"/>"),
        ("control", "<path d=\"M4 5v14l9-7zM16 5.500v13M20.500 5.500v13\"/>"),
        ("upcoming", "<rect x=\"3\" y=\"5\" width=\"18\" height=\"16\" rx=\"2.500\"/><path d=\"M3 10h18M8 2.500v4M16 2.500v4\"/>"),
        ("trakt", "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M7.500 12.300l3.200 3.200L17 9\"/>"),
        ("nowopen", "<path d=\"M8 8V4.500A1.500 1.500 0 0 1 9.500 3h10A1.500 1.500 0 0 1 21 4.500v8a1.500 1.500 0 0 1-1.500 1.500H17\"/><rect x=\"3\" y=\"9\" width=\"13\" height=\"11\" rx=\"1.500\"/><path d=\"M3 13h13\"/>"),
        ("seriespicture", "<rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"2.500\"/><path d=\"M3 9h18M3 15h18M9 3v18M15 3v18\"/>"),
        ("seriestitle", "<rect x=\"2.500\" y=\"6\" width=\"19\" height=\"12\" rx=\"2.500\"/><path d=\"M6 10h7M6 14h12\"/>"),
        ("watchwide", "<rect x=\"2.500\" y=\"5\" width=\"19\" height=\"14\" rx=\"2.500\"/><path d=\"M10 9v6l5-3z\"/>"),
        ("seek", "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M12 7v5l3.300 2\"/>"),
    };

    public static (string, Func<int, Bitmap>, int)[] ListAssets => ListIcons.SelectMany(i => new (string, Func<int, Bitmap>, int)[]
    {
        ("action-" + i.Name, s => ListIcon(i.Svg, s, "#FFFFFF", null), 20),
        ("key-" + i.Name, s => ListIcon(i.Svg, s, "#707070", "#000000"), 72),
    }).ToArray();

    public static Bitmap ListIcon(string svg, int size, string color, string? back)
    {
        // On a key it is about half as wide as the key.
        var box = back == null ? "0 0 24 24" : "-10 -10 44 44";
        return Svg.SvgDocument.FromSvg<Svg.SvgDocument>($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{size}\" height=\"{size}\" viewBox=\"{box}\">{(back == null ? "" : $"<rect x=\"-10\" y=\"-10\" width=\"44\" height=\"44\" fill=\"{back}\"/>")}"
            + $"<g fill=\"none\" stroke=\"{color}\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{svg}</g></svg>").Draw(size, size);
    }

    // ---------- the dials when they open up ----------

    /// <summary>A dial shows a picture only: twice its size, so it is sharp.</summary>
    private static string Dial(string inside)
    {
        // The other program that draws SVG here knows the half-bold letters by their own name.
        var svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"400\" height=\"200\" viewBox=\"0 0 200 100\"><rect width=\"200\" height=\"100\" fill=\"#000\"/>{inside}</svg>"
            .Replace("font-family=\"Segoe UI\"", "font-family=\"Segoe UI Semibold\"").Replace("font-weight=\"700\"", "font-weight=\"400\"");
        using var b = Svg.SvgDocument.FromSvg<Svg.SvgDocument>(svg).Draw(400, 200);
        return ArtworkService.DataUrl(b);
    }

    private static string Panel(string fill, bool chosen, string inside, string? rim = null) =>
        $"<rect x=\"6\" y=\"8\" width=\"188\" height=\"84\" rx=\"9\" fill=\"{fill}\"/>{inside}<rect x=\"{(chosen ? 7.5 : 6.75).ToString(CultureInfo.InvariantCulture)}\" y=\"{(chosen ? 9.5 : 8.75).ToString(CultureInfo.InvariantCulture)}\" width=\"{(chosen ? 185 : 186.5).ToString(CultureInfo.InvariantCulture)}\" height=\"{(chosen ? 81 : 82.5).ToString(CultureInfo.InvariantCulture)}\" rx=\"8\" fill=\"none\" stroke=\"{(chosen ? "#fff" : rim ?? "#fff")}\" stroke-width=\"{(chosen ? "3" : rim != null ? "2" : "1.5")}\" stroke-opacity=\"{(chosen || rim != null ? "1" : ".18")}\"/>";

    public static string SeriesDial(string name, string? service, (string Light, string Dark) colors, string line, double? done, bool chosen)
    {
        var sb = new StringBuilder($"<path d=\"M15 8H66V92H15A9 9 0 0 1 6 83V17A9 9 0 0 1 15 8z\" fill=\"{Mix(ServiceColor(service), .7)}\"/>");
        if (service != null) sb.Append(Logo(service, 36, 50, 34, true));
        int size = Enumerable.Range(0, 5).Select(i => 17 - i).FirstOrDefault(n => KeyMedia.Fit(name, n, true, 108) == name.Trim(), 13);
        sb.Append(Text(KeyMedia.Fit(name, size, true, 108), 76, 40, size, "#fff", 700));
        sb.Append(Text(KeyMedia.Fit(line, 13, false, 108), 76, 60, 13, "#c3c8d2", 400));
        if (done is { } part)
        {
            sb.Append("<rect x=\"76\" y=\"73\" width=\"106\" height=\"5\" rx=\"2.5\" fill=\"#fff\" fill-opacity=\".25\"/>");
            if (part > 0) sb.Append($"<rect x=\"76\" y=\"73\" width=\"{N(Math.Max(5, 106 * part))}\" height=\"5\" rx=\"2.5\" fill=\"{ServiceColor(service)}\"/>");
        }
        return Dial(Panel("#000", chosen, sb.ToString(), ServiceColor(service)));
    }

    public static string AppDial(AppTile app, string line, bool chosen)
    {
        var fill = app.Color ?? "#4A4A4A";
        double y = line.Length > 0 ? 47 : 56;
        return Dial(Panel(Mix(fill, .28), chosen, $"<path d=\"M15 8H66V92H15A9 9 0 0 1 6 83V17A9 9 0 0 1 15 8z\" fill=\"{Mix(fill, .85)}\"/>{(Logo(app.Id, 36, 50, 38, true) is { Length: > 0 } logo ? logo : Text(app.Name[..1].ToUpperInvariant(), 36, 60, 28, "#fff", 700, "middle"))}"
            + Text(KeyMedia.Fit(app.Name, 17, true, 108), 76, y, 17, "#fff", 700) + (line.Length > 0 ? Text(KeyMedia.Fit(line, 13, false, 108), 76, y + 20, 13, "#c3c8d2", 400) : "")));
    }

    public static readonly string EmptyDial = Dial("");

    /// <summary>The last dial: press to go back, turn when there is more.</summary>
    public static string BackDial(string more) => Dial(Panel("#1b1d22", false,
        $"<path d=\"M44 {(more.Length > 0 ? 42 : 50)}h-18M33 {(more.Length > 0 ? 34 : 42)}l-8 8 8 8\" fill=\"none\" stroke=\"#fff\" stroke-width=\"3\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>"
        + Text("Back", 58, more.Length > 0 ? 48 : 56, 17, "#fff", 700) + (more.Length > 0 ? Text(more, 25, 74, 13, "#c3c8d2", 400) : "")));

    /// <summary>Diagnostic (--series-look).</summary>
    internal static async Task LookTest(string dir)
    {
        var shows = new (string Name, string Service, string Line, double? Done)[]
        {
            ("FBI", "paramount", "S5 E12", .62), ("Ghosts", "paramount", "Playing", .3), ("NCIS", "paramount", "S1 E4", .1), ("Stranger Things", "netflix", "Watched", 1),
            ("NCIS: Origins", "paramount", "S1 E9", null), ("Only Murders in the Building", "disney", "S4 E2", .45), ("The Last of Us", "hbomax", "S2 E3", .8), ("Dune: Part Two", "prime", "42 min left", .7),
        };
        for (int i = 0; i < 60 && shows.Any(s => EpisodeArt.Poster(s.Name, "") == null || Logo(s.Service, 0, 0, 10).Length == 0); i++) await Task.Delay(250);
        void Save(string name, string url) => File.WriteAllBytes(Path.Combine(dir, name + (url.StartsWith("data:image/svg", StringComparison.Ordinal) ? ".svg" : ".png")), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        for (int i = 0; i < shows.Length; i++)
        {
            var (name, service, line, done) = shows[i];
            var colors = ColorsOf(name, "", null);
            Save($"a{i}", Series(Look.Border, name, service, colors, line, done, line == "Playing", i == 2, i == 0 ? "play" : null));
            Save($"m{i}", Series(Look.Border, name, service, colors, "S5 E12", null, false, true, null, BigArt.Scene(name), i == 3 ? 72 : 43));
            if (i < 6) Save($"c{i}", Upcoming(Look.Border, name, colors, DateTime.Now.Date.AddDays(i == 5 ? 9 : i).AddHours(21).ToUniversalTime(), "S3 E9", i == 1));
            if (BigArt.Scene(name) == null) for (int n = 0; n < 40 && BigArt.Scene(name) == null; n++) await Task.Delay(250);
            Save($"u{i}", Upcoming(Look.Border, name, colors, DateTime.Now.Date.AddDays(i + (i > 3 ? 5 : 0)).AddHours(21).ToUniversalTime(), "S3 E9", i == 1, i == 2 ? null : service, BigArt.Scene(name)));
            if (i < 5) Save($"e{i}", SeriesDial(name, service, colors, line, done, line == "Playing"));
        }
        var parts = new[] { "back", "play", "forward", "next", "fullscreen", "watched" };
        for (int i = 0; i < parts.Length; i++) Save($"b{i}", Control(Look.Border, parts[i], 10, true, i == 5, i > 0, i < 5));
        Save("b6", Control(Look.Border, "play", 10, false, false, false, false));
        Save("b7", Trakt(Look.Border));
        Save("d0", NowOpen(Look.Border, [], 0));
        Save("d1", NowOpen(Look.Border, [Spark()], 0));
        Save("d2", NowOpen(Look.Border, [Spark(), Trakt(Look.Border)], 1));
        Save("d3", Nothing(Look.Border));
        Save("d4", Nothing(Look.Border, "Connect Trakt"));
        Save("e5", BackDial("Turn: more series"));
        for (int i = 0; i < 4; i++) Save($"f{i}", AppDial(Plugin.ParseTile(new[] { "paramount", "netflix", "disney", "youtube" }[i])!, i == 0 ? "via USA" : "", i == 1));
        Save("f4", BackDial(""));
        foreach (var (row, kind) in new[] { ("g", "icon"), ("h", "#7a1f5c"), ("i", "#f2d24b") })
        {
            var look = Look.Of(kind == "icon" ? kind : "color", kind);
            var colors = ColorsOf("FBI", "", null);
            var keys = new[] { Series(look, "FBI", "paramount", colors, "S5 E12", .62, false, true, null), Series(look, "Ghosts", "paramount", colors, "Playing", .3, true, false, "pause"), Control(look, "back", 10, true, false, false, false),
                Control(look, "play", 10, true, false, false, true), Control(look, "watched", 10, true, true, true, false), Upcoming(look, "Ghosts", colors, DateTime.UtcNow.AddDays(1), "S3 E9", true), Trakt(look), NowOpen(look, [Spark(), Trakt(Look.Border)], 1), Nothing(look, "Connect Trakt") };
            for (int i = 0; i < keys.Length; i++) Save(row + i, keys[i]);
        }
    }
}
