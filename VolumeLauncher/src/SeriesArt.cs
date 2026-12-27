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
internal static class SeriesArt
{
    public const string Gold = "#e3ad35", Green = "#46d39a";
    private const string Soft = "#d5d8de";

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Url(string svg) => "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
    private static string Key(string inside) => Url($"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"144\" height=\"144\" viewBox=\"0 0 144 144\">{inside}</svg>");

    private static string Text(string value, double x, double y, int size, string fill, int weight, string anchor = "start") =>
        $"<text x=\"{N(x)}\" y=\"{N(y)}\" font-family=\"Segoe UI\" font-size=\"{size}\" font-weight=\"{weight}\" text-anchor=\"{anchor}\" fill=\"{fill}\">{WebUtility.HtmlEncode(value)}</text>";

    private static string Border(string color, double width, double opacity) =>
        $"<rect x=\"{N(width / 2)}\" y=\"{N(width / 2)}\" width=\"{N(144 - width)}\" height=\"{N(144 - width)}\" rx=\"{N(20 - width / 2)}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"{N(width)}\" stroke-opacity=\"{N(opacity)}\"/>";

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

    private static readonly ConcurrentDictionary<Bitmap, string> Logos = new();

    /// <summary>Its logo about this size, with its left edge and middle there. Nothing while it is not ready.</summary>
    private static string Logo(string service, double left, double middle, double size, bool center = false)
    {
        if (Plugin.ParseTile(service) is not { } tile || Plugin.LogoOf(tile) is not { } picture) return "";
        string data;
        bool white;
        lock (picture) { data = Logos.GetOrAdd(picture, ArtworkService.DataUrl); white = ServiceLogos.White(service); }
        double side = white ? size / .74 : size; // the white ones have space around them
        double x = center ? left - side / 2 : left - (side - size) / 2;
        return $"<image x=\"{N(x)}\" y=\"{N(middle - side / 2)}\" width=\"{N(side)}\" height=\"{N(side)}\" xlink:href=\"{data}\"/>";
    }

    // ---------- keys ----------

    /// <summary>The largest size at which the name fits; on two lines when it is long.</summary>
    private static string Name(string name, double x, double bottom, int most, int room)
    {
        for (int size = most; size >= 23; size--)
            if (KeyMedia.Fit(name, size, true, room) == name.Trim()) return Text(name.Trim(), x, bottom, size, "#fff", 700);
        const int two = 22;
        var words = name.Trim().Split(' ');
        int split = Enumerable.Range(1, words.Length).TakeWhile(n => KeyMedia.Fit(string.Join(' ', words[..n]), two, true, room) == string.Join(' ', words[..n])).DefaultIfEmpty(0).Last();
        if (split == 0 || split == words.Length) return Text(KeyMedia.Fit(name, two, true, room), x, bottom, two, "#fff", 700);
        return Text(string.Join(' ', words[..split]), x, bottom - 24, two, "#fff", 700) + Text(KeyMedia.Fit(string.Join(' ', words[split..]), two, true, room), x, bottom, two, "#fff", 700);
    }

    private static string Gradient((string Light, string Dark) c) =>
        $"<defs><linearGradient id=\"g\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"1\"><stop offset=\"0\" stop-color=\"{c.Light}\"/><stop offset=\"1\" stop-color=\"{c.Dark}\"/></linearGradient></defs><rect width=\"144\" height=\"144\" rx=\"20\" fill=\"url(#g)\"/>";

    /// <param name="line">Below the name: "S5 E12", "Playing", "Opening…".</param>
    /// <param name="done">How far you are, 0 to 1; null without a bar.</param>
    /// <param name="corner">"play" or "pause": the sign at the top right on a key for what you watched last.</param>
    public static string Series(string name, string? service, (string, string) colors, string line, double? done, bool playing, bool fresh, string? corner)
    {
        var sb = new StringBuilder(Gradient(colors));
        if (service != null) sb.Append(Logo(service, 13, 26, 28));
        if (corner == "pause") sb.Append("<path d=\"M110 16v18M121 16v18\" stroke=\"#fff\" stroke-width=\"6\" stroke-linecap=\"round\"/>");
        else if (corner == "play") sb.Append("<path d=\"M108 15v20l17-10z\" fill=\"#fff\" stroke=\"#fff\" stroke-width=\"3\" stroke-linejoin=\"round\"/>");
        else if (fresh) sb.Append($"<circle cx=\"123\" cy=\"24\" r=\"6\" fill=\"{Gold}\"/>");
        sb.Append(Name(name, 13, 85, 36, 118));
        sb.Append(Text(KeyMedia.Fit(line, 17, false, 118), 13, 110, 17, Soft, 400));
        if (done is { } part)
        {
            sb.Append("<rect x=\"13\" y=\"121\" width=\"118\" height=\"6\" rx=\"3\" fill=\"#fff\" fill-opacity=\".25\"/>");
            if (part > 0) sb.Append($"<rect x=\"13\" y=\"121\" width=\"{N(Math.Max(6, Math.Round(118 * part)))}\" height=\"6\" rx=\"3\" fill=\"{Gold}\"/>");
        }
        sb.Append(playing ? Border("#fff", 4, 1) : Border(Gold, 2.5, .45));
        return Key(sb.ToString());
    }

    /// <summary>A key for which there is no series (yet).</summary>
    public static string Nothing(string? say = null) => Key(
        "<g fill=\"none\" stroke=\"#fff\" stroke-opacity=\".28\" stroke-width=\"6\" stroke-linecap=\"round\" stroke-linejoin=\"round\">"
        + (say is null ? "<rect x=\"36\" y=\"42\" width=\"72\" height=\"48\" rx=\"8\"/><path d=\"M57 104h30\"/></g>"
            : "<rect x=\"42\" y=\"30\" width=\"60\" height=\"52\" rx=\"8\"/><path d=\"M42 48h60M57 22v14M87 22v14\"/></g>" + Text(say, 72, 114, 17, "#b9bec9", 400, "middle")));

    /// <summary>An icon of the block, centred: its drawing in a box of 24, with where it starts and how large.</summary>
    private static string Icon(string paths, double x, double y, double scale) =>
        $"<g transform=\"translate({N(x)} {N(y)}) scale({scale.ToString("0.###", CultureInfo.InvariantCulture)})\" fill=\"none\" stroke=\"#fff\" stroke-width=\"1.7\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{paths}</g>";

    /// <summary>One of the keys of the green block. Beside another one its edge is left out, so together they look like one.</summary>
    public static string Control(string what, int seconds, bool playing, bool on, bool left, bool right)
    {
        double x = left ? -30 : 2, end = right ? 174 : 142;
        string number = Text(seconds.ToString(CultureInfo.InvariantCulture), 72, 80.5, 23, "#fff", 700, "middle");
        string icon = what switch
        {
            "back" => Icon("<path d=\"M4 4v5h5\"/><path d=\"M4.5 9A8.7 8.7 0 1 1 3.3 13\"/>", 36.93, 33.79, 2.925) + number,
            "forward" => Icon("<path d=\"M20 4v5h-5\"/><path d=\"M19.5 9A8.7 8.7 0 1 0 20.7 13\"/>", 36.87, 33.79, 2.925) + number,
            "next" => Icon("<path d=\"M5 4.5v15l10.5-7.5zM19 4.5v15\" fill=\"#fff\"/>", 30.32, 30.32, 3.473),
            "fullscreen" => Icon("<path d=\"M3 9V3h6M15 3h6v6M21 15v6h-6M9 21H3v-6\"/>", 36.67, 36.67, 2.944),
            "watched" => Icon("<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M8 12.3l2.8 2.8L16.2 9.5\"/>", 36.67, 36.67, 2.944),
            _ when playing => "<rect x=\"49\" y=\"46\" width=\"14\" height=\"52\" rx=\"4.5\" fill=\"#fff\"/><rect x=\"81\" y=\"46\" width=\"14\" height=\"52\" rx=\"4.5\" fill=\"#fff\"/>",
            _ => Icon("<path d=\"M7 4.5v15l12.5-7.5z\" fill=\"#fff\"/>", 25.98, 30.32, 3.473),
        };
        string shape = $"<rect x=\"{N(x)}\" y=\"2\" width=\"{N(end - x)}\" height=\"140\" rx=\"18\"";
        return Key($"{shape} fill=\"#17191e\"/>{shape} fill=\"{Green}\" fill-opacity=\"{(on ? ".6" : ".13")}\" stroke=\"{Green}\" stroke-width=\"3\"/>{icon}");
    }

    public static string Upcoming(string name, (string Light, string Dark) colors, DateTime airs, string episode, bool remind)
    {
        var local = airs.ToLocalTime();
        int days = (local.Date - DateTime.Today).Days;
        var day = days <= 0 ? "Today" : days == 1 ? "Tomorrow" : local.ToString("ddd d MMM", CultureInfo.InvariantCulture);
        var sb = new StringBuilder(Gradient(("#23262d", "#111317")));
        sb.Append($"<path d=\"M0 44V20A20 20 0 0 1 20 0H124A20 20 0 0 1 144 20V44z\" fill=\"{colors.Light}\"/>");
        sb.Append(Text(day, 13, 30, remind ? 17 : 20, "#fff", 700)); // the bell stands beside it
        if (remind) sb.Append($"<path d=\"M113 28c2.500-2.500 2.500-5 2.500-8a7.500 7.500 0 0 1 15 0c0 3 0 5.500 2.500 8zM120 32h6\" fill=\"{Gold}\" stroke=\"{Gold}\" stroke-width=\"3\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>");
        sb.Append(Name(name, 13, 88, 32, 118));
        sb.Append(Text($"{episode} \u00b7 {local.ToString("HH:mm", CultureInfo.InvariantCulture)}", 13, 118, 18, "#b9bec9", 400));
        sb.Append(remind ? Border(Gold, 4, 1) : Border("#6b7280", 2.5, 1));
        return Key(sb.ToString());
    }

    public static string Trakt() => Key("<rect width=\"144\" height=\"144\" rx=\"20\" fill=\"#6236cc\"/>"
        + "<g transform=\"translate(35 35) scale(1.21)\" fill=\"none\" stroke=\"#fff\" stroke-width=\"6\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"M56 38.95A27.5 27.5 0 1 1 36.19 3.2\"/>"
        + "<path d=\"M16.93 27.11L35.82 42.96M29.92 34.75L53.89 6.17M56.69 18.31L42.49 35.24M26.88 22.41L23.36 19.45\"/></g>" + Border("#fff", 2, .18));

    // ---------- what is open now ----------

    private const string Tile = "#34373e", Front = "#2fbf71";

    /// <summary>The spark for AI in a browser, or for an app without an icon.</summary>
    public static string Spark() => Key("<rect width=\"144\" height=\"144\" rx=\"30\" fill=\"#ff8330\"/>"
        + Icon("<path d=\"M11 4l1.9 5.1L18 11l-5.1 1.9L11 18l-1.900-5.100L4 11l5.100-1.900z\" fill=\"#fff\"/><path d=\"M19 3v4M17 5h4M19 17v4M17 19h4\"/>", 38, 38, 2.8));

    /// <summary>What is open: large what is in front, small what the next press goes to.</summary>
    public static string NowOpen(IReadOnlyList<string> pictures, int front)
    {
        string Picture(int i, int x, int y, int size) => $"<image x=\"{x}\" y=\"{y}\" width=\"{size}\" height=\"{size}\" preserveAspectRatio=\"xMidYMid meet\" xlink:href=\"{pictures[i]}\"/>";
        var sb = new StringBuilder($"<rect width=\"144\" height=\"144\" rx=\"20\" fill=\"{Tile}\"/>");
        if (pictures.Count == 0)
            sb.Append("<g opacity=\".4\" fill=\"none\" stroke=\"#fff\" stroke-width=\"6\" stroke-linejoin=\"round\"><rect x=\"38\" y=\"45\" width=\"68\" height=\"54\" rx=\"8\"/><path d=\"M38 61h68\"/></g>");
        else if (pictures.Count == 1)
            sb.Append(Picture(0, 29, 29, 86)).Append($"<circle cx=\"114\" cy=\"31\" r=\"9\" fill=\"{Front}\" stroke=\"{Tile}\" stroke-width=\"4\"/>");
        else
        {
            sb.Append(Picture(front, 16, 16, 80)).Append($"<rect x=\"75\" y=\"75\" width=\"58\" height=\"58\" rx=\"14\" fill=\"{Tile}\"/>").Append(Picture((front + 1) % pictures.Count, 80, 80, 48));
            for (int i = 0; i < pictures.Count; i++) sb.Append($"<circle cx=\"118\" cy=\"{26 + i * 15}\" r=\"4.5\" fill=\"{(i == front ? Front : "#7b808b")}\"/>");
        }
        return Key(sb.ToString());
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
    };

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

    private static string Panel(string fill, bool chosen, string inside) =>
        $"<rect x=\"6\" y=\"8\" width=\"188\" height=\"84\" rx=\"9\" fill=\"{fill}\"/>{inside}<rect x=\"{(chosen ? 7.5 : 6.75).ToString(CultureInfo.InvariantCulture)}\" y=\"{(chosen ? 9.5 : 8.75).ToString(CultureInfo.InvariantCulture)}\" width=\"{(chosen ? 185 : 186.5).ToString(CultureInfo.InvariantCulture)}\" height=\"{(chosen ? 81 : 82.5).ToString(CultureInfo.InvariantCulture)}\" rx=\"8\" fill=\"none\" stroke=\"#fff\" stroke-width=\"{(chosen ? "3" : "1.5")}\" stroke-opacity=\"{(chosen ? "1" : ".18")}\"/>";

    public static string SeriesDial(string name, string? service, (string Light, string Dark) colors, string line, double? done, bool chosen)
    {
        var sb = new StringBuilder($"<path d=\"M15 8H66V92H15A9 9 0 0 1 6 83V17A9 9 0 0 1 15 8z\" fill=\"{colors.Light}\"/>");
        if (service != null) sb.Append(Logo(service, 36, 50, 34, true));
        int size = Enumerable.Range(0, 5).Select(i => 17 - i).FirstOrDefault(n => KeyMedia.Fit(name, n, true, 108) == name.Trim(), 13);
        sb.Append(Text(KeyMedia.Fit(name, size, true, 108), 76, 40, size, "#fff", 700));
        sb.Append(Text(KeyMedia.Fit(line, 13, false, 108), 76, 60, 13, "#c3c8d2", 400));
        if (done is { } part)
        {
            sb.Append("<rect x=\"76\" y=\"73\" width=\"106\" height=\"5\" rx=\"2.5\" fill=\"#fff\" fill-opacity=\".25\"/>");
            if (part > 0) sb.Append($"<rect x=\"76\" y=\"73\" width=\"{N(Math.Max(5, 106 * part))}\" height=\"5\" rx=\"2.5\" fill=\"{Gold}\"/>");
        }
        return Dial(Panel(colors.Dark, chosen, sb.ToString()));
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
            Save($"a{i}", Series(name, service, colors, line, done, line == "Playing", i == 2, i == 0 ? "play" : null));
            if (i < 6) Save($"c{i}", Upcoming(name, colors, DateTime.Now.Date.AddDays(i == 5 ? 9 : i).AddHours(21).ToUniversalTime(), "S3 E9", i == 1));
            if (i < 5) Save($"e{i}", SeriesDial(name, service, colors, line, done, line == "Playing"));
        }
        var parts = new[] { "back", "play", "forward", "next", "fullscreen", "watched" };
        for (int i = 0; i < parts.Length; i++) Save($"b{i}", Control(parts[i], 10, true, i == 5, i > 0, i < 5));
        Save("b6", Control("play", 10, false, false, false, false));
        Save("b7", Trakt());
        Save("d0", NowOpen([], 0));
        Save("d1", NowOpen([Spark()], 0));
        Save("d2", NowOpen([Spark(), Trakt()], 1));
        Save("d3", Nothing());
        Save("d4", Nothing("Connect Trakt"));
        Save("e5", BackDial("Turn: more series"));
        for (int i = 0; i < 4; i++) Save($"f{i}", AppDial(Plugin.ParseTile(new[] { "paramount", "netflix", "disney", "youtube" }[i])!, i == 0 ? "via USA" : "", i == 1));
        Save("f4", BackDial(""));
    }
}
