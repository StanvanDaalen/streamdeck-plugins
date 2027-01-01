using System.Collections.Concurrent;
using SkiaSharp;

namespace F1;

/// <summary>
/// Every F1 key in one style: a dark tile with slanted light, a bright red rim, a solid white icon and capitals
/// in Bahnschrift. Icons are drawn in a box of 24×24; what moves after a press comes from <see cref="Motion"/>.
/// </summary>
public static partial class Art
{
    /// <summary>The bright rim of every F1 key, the red of a bar, and the tile's own dark colour.</summary>
    public const string Rim = "#FF5349", Bar = "#FF4A3D", Dark = "#15151e", DimRim = "#4a4e59", Soft = "#a9adb8", Lamp = "#ffd400", Rainy = "#6db8ff";
    private const string Face = "Bahnschrift, Segoe UI, DejaVu Sans, sans-serif";


    // ------------------------------------------------------------ text

    private static readonly ConcurrentDictionary<(string, int), double> Widths = new();

    /// <summary>Width of a text at size 1 (cached), so a long name gets smaller instead of running off the key.</summary>
    private static double WidthOf(string s, int weight) => Widths.GetOrAdd((s, weight), k =>
    {
        if (Widths.Count > 500) Widths.Clear();
        using var face = SKTypeface.FromFamilyName("Bahnschrift", (SKFontStyleWeight)k.Item2, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        using var font = new SKFont(face, 100);
        return font.MeasureText(k.Item1) / 100;
    });

    /// <summary>A line of text, made smaller when it would be wider than <paramref name="max"/>.</summary>
    private static string Text(double y, double size, string color, string s, int weight = 600, double x = 72, string anchor = "middle", double max = 122)
    {
        double w = WidthOf(s, weight) * size;
        if (w > max) size *= max / w;
        return $"<text x='{N(x)}' y='{N(y)}' font-family='{Face}' font-size='{N(size)}' font-weight='{weight}' text-anchor='{anchor}' fill='{color}'>{E(s)}</text>";
    }

    // ------------------------------------------------------------ the tile

    /// <summary>The tile itself with its light and rim; <paramref name="top"/> and <paramref name="bottom"/> colour the whole key.</summary>
    private static string Frame(string inner, string? rim = null, string top = "#262633", string bottom = Dark, bool on = false, bool info = false) =>
        Look.Now.Style != "border" ? Plain(inner, on) :
        "<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' width='144' height='144' viewBox='0 0 144 144'>" +
        $"<defs><linearGradient id='tile' x1='0' y1='0' x2='0.25' y2='1'><stop offset='0' stop-color='{top}'/><stop offset='1' stop-color='{bottom}'/></linearGradient></defs>" +
        // A key that is one color by itself (a flag, a session that is on) keeps that in a block too.
        (top == "#262633" && (info ? GameVolume.Block.GlowSvg(rim ?? Rim) : GameVolume.Block.WashSvg(rim ?? Rim, rim == DimRim ? 0 : 1)) is { } wash ? wash :
        "<rect width='144' height='144' rx='20' fill='url(#tile)'/><path d='M144 34V124a20 20 0 0 1-20 20H62z' fill='#fff' opacity='.04'/>") +
        (info && GameVolume.Block.Now.Joined ? inner.Replace(Soft, GameVolume.Block.SoftHex(rim ?? Rim)).Replace("#c9ccd6", GameVolume.Block.SoftHex(rim ?? Rim)).Replace("#c9ccd4", GameVolume.Block.SoftHex(rim ?? Rim)) : inner) + GameVolume.Block.RimSvg(rim ?? Rim) + "</svg>";

    private const string Head = "<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' width='144' height='144' viewBox='0 0 144 144'>";

    /// <summary>
    /// A key without the tile: only what is on it, or that on the user's own colour. On: the icon turns red, or
    /// on a colour a ring, which shows on every one.
    /// </summary>
    private static string Plain(string inner, bool on)
    {
        if (Look.Now.Style == "icon") return Head + (on ? inner.Replace(White, Rim) : inner) + "</svg>";
        string back = Look.Now.Color;
        return Head + $"<rect width='144' height='144' rx='20' fill='{back}'/>" + Ink(inner) +
            (on ? $"<rect x='6' y='6' width='132' height='132' rx='15' fill='none' stroke='{Ink(White)}' stroke-width='7'/>" : "") + "</svg>";
    }

    /// <summary>
    /// The colours of icons and texts so they read on the user's own background. What sits on a dark part of its
    /// own (the light panel, the screen of the party, a red bar) is written in other capitals and stays.
    /// </summary>
    private static string Ink(string art)
    {
        foreach (var (from, to) in Look.Now.Light ? OnLight : OnDark) art = art.Replace(from, to);
        return art.Replace(Dark, Look.Now.Color);
    }

    private static readonly (string, string)[] OnDark = { (Rim, White), (Soft, "#e2e4ea"), ("#8d919c", "#c9ccd2") };
    private static readonly (string, string)[] OnLight =
    {
        (White, "#121218"), (Rim, "#a5120a"), (Amber, "#6b4000"), (Rainy, "#0b4a8f"), ("#1fe06a", "#0a5c2c"), ("#ffc93d", "#8a5200"),
        (Soft, "#3a3d47"), ("#c9ccd6", "#3a3d47"), ("#c9ccd4", "#3a3d47"), ("#aab0bc", "#3a3d47"), ("#d5d8de", "#565b68"), ("#8d919c", "#5a5e69"),
    };

    /// <summary>The key's name at the bottom.</summary>
    private static string Under(string label, string color = White) =>
        Text(124, label.Length > 10 ? 16.5 : label.Length > 8 ? 18 : 20, color, label, 700);

    /// <summary>A key with an icon and its name under it.</summary>
    /// <param name="on">The key is lit: something is switched on that you will want to switch off (F1 hidden).</param>
    /// <param name="dim">Nothing to do for this key now: the icon is faded.</param>
    /// <param name="pill">A small tag top left ("…" while busy).</param>
    /// <param name="caption">A small line under the name (which race a key opens).</param>
    /// <param name="note">The text says how something went: it shows on a key without text too.</param>
    public static string Key(string icon, string label, string? pill = null, string pillColor = Amber, string labelColor = White, bool upper = true,
        string? caption = null, string captionColor = Soft, bool on = false, bool dim = false, bool note = false)
    {
        if (!Look.Now.Labels && !note) { label = ""; caption = null; }
        // In a block every icon is as large and as bright as the ones beside it; the small line only for a session that is live.
        if (GameVolume.Block.Now.Joined) { dim = false; if (captionColor != Rim) caption = null; }
        if (upper) { label = label.ToUpperInvariant(); caption = caption?.ToUpperInvariant(); }
        double y = label.Length == 0 ? 72 : caption != null ? 50 : 57, scale = label.Length == 0 ? 3.3 : caption != null ? 2.6 : 2.9;
        var body = $"<g transform='translate(72 {N(y)}) scale({N(scale)}) translate(-12 -12)'{(dim ? " opacity='.45'" : "")}>{icon}</g>" +
            (label.Length == 0 ? "" : caption == null ? Under(label, labelColor) : Text(110, 20, labelColor, label, 700) + Text(130, 14, captionColor, caption, 600)) +
            Tag(pill, pillColor);
        return on ? Frame(body, null, "#ff4a3d", "#c8140a", true) : Frame(body);
    }

    private static string Tag(string? pill, string color)
    {
        if (pill == null) return "";
        double w = Math.Max(26, 12 + pill.Length * 8);
        return $"<rect x='12' y='12' width='{N(w)}' height='20' rx='10' fill='{color.ToLowerInvariant()}'/>" + Text(pill == "…" ? 24.5 : 27, pill == "…" ? 20 : 14, "#101016", pill, 700, 12 + w / 2);
    }

    /// <summary>A key with one big value (time, laps, a temperature) between a title and a line under it.</summary>
    public static string InfoKey(string title, string big, string caption, string bigColor, string? captionLead = null) =>
        Look.Now.Classic ? Classic.InfoKey(title, big, caption, bigColor, captionLead) :
        Frame(Text(38, 17, Soft, title.ToUpperInvariant()) + Text(86, 40, bigColor, big, 700, max: 120) +
              Text(118, 17, Soft, ((captionLead != null ? captionLead + " · " : "") + caption).ToUpperInvariant(), max: 120), info: true);

    /// <summary>The next session: where, what (FP1, Quali …), when and how long still (amber in the last hour).</summary>
    public static string NextKey(string where, string what, string when, string countdown, bool soon) =>
        Look.Now.Classic ? Classic.NextKey(where, what, when, countdown, soon) :
        Frame(Text(34, 16, Soft, where.ToUpperInvariant()) + Text(72, 34, White, what.ToUpperInvariant(), 700, max: 120) +
              Text(97, 16, Soft, when.ToUpperInvariant()) + Text(124, 20, soon ? Amber : White, countdown.ToUpperInvariant(), 700), info: true);

    /// <summary>The words on an information key give way for a moment after a press.</summary>
    public static string Nudge(string keySvg, Motion m)
    {
        int a = keySvg.IndexOf("<text", StringComparison.Ordinal), b = keySvg.LastIndexOf("</text>", StringComparison.Ordinal) + "</text>".Length;
        return a < 0 || b < a ? keySvg : keySvg[..a] + m.Hit(keySvg[a..b]) + keySvg[b..];
    }

    // ------------------------------------------------------------ icons (24×24)

    private static string Line(string d, double w = 2.5, string color = White) =>
        $"<path d='{d}' fill='none' stroke='{color}' stroke-width='{N(w)}' stroke-linecap='round' stroke-linejoin='round'/>";
    private static string Fill(string d, string color = White, double opacity = 1) => $"<path d='{d}' fill='{color}'{(opacity < 1 ? $" opacity='{N(opacity)}'" : "")}/>";
    private static string Dot(double x, double y, double r, string color = White) => $"<circle cx='{N(x)}' cy='{N(y)}' r='{N(r)}' fill='{color}'/>";
    private static string Box(double x, double y, double w, double h, double r, string color = White) =>
        $"<rect x='{N(x)}' y='{N(y)}' width='{N(w)}' height='{N(h)}' rx='{N(r)}' fill='{color}'/>";

    /// <summary>
    /// Chequered flag (race). The cloth and its squares have one shape, that a wave runs through after a press: still at the
    /// pole and widest at the other end. Between the white squares you see the key.
    /// </summary>
    public static string Chequered(Motion m)
    {
        double run = m.T < 1 ? m.T : 1, size = 1 + 1.1 * Math.Sin(Math.PI * run);
        (double X, double Y) At(double u, double v)
        {
            double lift = Math.Sin(u * 2 * Math.PI * .95 - run * 4 * Math.PI) - Math.Sin(-run * 4 * Math.PI);
            return (5 + u * 16.8 * (1 - .05 * (size - 1)), 2.9 + v * 11.4 - lift * 1.35 * size * Math.Min(1, u * 1.6));
        }
        string Edge(double u0, double v0, double u1, double v1, bool first)
        {
            var s = "";
            for (int i = first ? 0 : 1; i <= 4; i++) { var (x, y) = At(u0 + (u1 - u0) * i / 4, v0 + (v1 - v0) * i / 4); s += (first && i == 0 ? "M" : "L") + N(x) + " " + N(y); }
            return s;
        }
        string Cell(double u, double v, double w, double h) => Edge(u, v, u + w, v, true) + Edge(u + w, v, u + w, v + h, false) + Edge(u + w, v + h, u, v + h, false) + "Z";
        var squares = "";
        for (int r = 0; r < 3; r++) for (int c = 0; c < 4; c++) if ((r + c) % 2 == 0) squares += Cell(c / 4.0, r / 3.0, .25, 1 / 3.0);
        return Line("M4 2.2v20", 2.3) + Fill(squares) + $"<path d='{Edge(0, 0, 1, 0, true)}{Edge(1, 0, 1, 1, false)}{Edge(1, 1, 0, 1, false)}Z' fill='none' stroke='{White}' stroke-width='1.2' stroke-linejoin='round'/>";
    }

    /// <summary>Stopwatch (qualifying): the button goes in and the hand goes round.</summary>
    public static string Stopwatch(Motion m) =>
        m.Push(Line("M9.5 1.5h5M12 1.5v3")) + Line("M18.7 6l1.300 1.300", 2.2) + $"<circle cx='12' cy='13.500' r='8.200' fill='none' stroke='{White}' stroke-width='2.300'/>" +
        m.Round(Line("M12 13.500V8.600", 2.3), .9, 12, 13.5) + Dot(12, 13.5, 1.5);

    /// <summary>The five start lights in two rows; lit = how many columns are red.</summary>
    public static string Lights(int lit)
    {
        var s = $"<rect x='-4.5' y='3' width='33' height='18' rx='4' fill='none' stroke='{White}' stroke-width='1.500'/>";
        for (int i = 0; i < 5; i++)
            foreach (var y in new[] { 8.2, 15.8 })
                s += i < lit ? $"<circle cx='{N(i * 6)}' cy='{N(y)}' r='3.300' fill='#ff2a1a' opacity='.35'/>" + Dot(i * 6, y, 2.4, "#ff2a1a") + Dot(i * 6 - .6, y - .7, .8, "#ffc2b8")
                    : $"<circle cx='{N(i * 6)}' cy='{N(y)}' r='2.300' fill='{White}' opacity='.24'/>";
        return s;
    }

    /// <summary>A dot that sends (live).</summary>
    public static string Live(Motion m) => Dot(12, 12, 3.2) + m.Send(Line(
        "M6.900 17.100a7.200 7.200 0 0 1 0-10.200M17.100 6.900a7.200 7.200 0 0 1 0 10.200M3.400 20.600a12.200 12.200 0 0 1 0-17.200M20.600 3.400a12.200 12.200 0 0 1 0 17.200", 2.4));

    /// <summary>An arrow going back round with the seconds in it.</summary>
    public static string Rewind(int seconds, Motion m) =>
        m.RoundBack(Line("M6 5.400A9.300 9.300 0 1 1 2.800 13.600", 2.4) + Fill("M1.600 1.800l1.200 7.400 6.600-3.500z")) +
        $"<text x='12.2' y='16' font-family='{Face}' font-size='9' font-weight='700' fill='{White}' text-anchor='middle'>{seconds}</text>";

    /// <summary>Two arrows going round; <paramref name="turn"/> turns them further while a refresh runs.</summary>
    public static string Refresh(Motion m, double turn = 0) =>
        $"<g transform='rotate({N(turn)} 12 12)'>" + m.Round(Line("M19.600 9A8.500 8.500 0 0 0 4.300 9.200M4.400 15a8.500 8.500 0 0 0 15.300-.2", 2.6) +
        Fill("M21.500 2.500v8h-8zM2.500 21.500v-8h8z")) + "</g>";

    /// <summary>A screen that grows into its corners; <paramref name="on"/>: it is fullscreen, the corners point back in.</summary>
    public static string Fullscreen(bool on, Motion m) =>
        m.Grow(Line(on ? "M2.500 8.500h6v-6M15.500 2.500v6h6M21.500 15.500h-6v6M8.500 21.500v-6h-6" : "M2.500 8.500v-6h6M15.500 2.500h6v6M21.500 15.500v6h-6M8.500 21.500h-6v-6", 2.8)) +
        (on ? "" : m.Grow(Box(7.5, 8.5, 9, 7, 1.2), 1.7));

    /// <summary>
    /// An eye with an iris; a stroke through it means that a press hides F1. It blinks, and then the stroke is drawn, or the
    /// stroke goes and it opens.
    /// </summary>
    public static string Eye(bool hidden, Motion m)
    {
        static double Part(double t, double from, double to) => Math.Clamp((t - from) / (to - from), 0, 1) is var x ? x * x * (3 - 2 * x) : 0;
        double t = m.T, blink = Math.Sin(Math.PI * (hidden ? Part(t, .3, .75) : Part(t, 0, .45))), open = 1 - .92 * blink;
        double stroke = hidden ? 1 - Part(t, 0, .35) : Part(t, .4, .75), look = hidden ? 1.6 * Math.Sin(2 * Math.PI * Part(t, .7, 1)) : 0;
        string end = $"{N(3.6 + 16.8 * stroke)} {N(3.6 + 16.8 * stroke)}";
        string eye = $"<g transform='translate(0 {N(12 * (1 - open))}) scale(1 {N(open)})'>" +
            $"<path fill='{White}' fill-rule='evenodd' d='M.6 12C3.400 6.600 7.400 3.900 12 3.900S20.600 6.600 23.400 12C20.600 17.400 16.600 20.100 12 20.100S3.400 17.400 .6 12ZM{N(6.7 + look)} 12a5.300 5.300 0 1 0 10.600 0a5.300 5.300 0 1 0 -10.600 0Z'/>" +
            $"<circle cx='{N(12 + look)}' cy='12' r='3.100' fill='{White}'/></g>";
        if (stroke <= 0) return eye;
        return "<defs><mask id='eye' maskUnits='userSpaceOnUse' x='-2' y='-2' width='28' height='28'><rect x='-2' y='-2' width='28' height='28' fill='#fff'/>" +
            $"<path d='M3.600 3.600L{end}' stroke='#000' stroke-width='6.200' stroke-linecap='round' fill='none'/></mask></defs><g mask='url(#eye)'>{eye}</g>" + Line($"M3.600 3.600L{end}", 2.5);
    }

    /// <summary>A paper plane (send the invite).</summary>
    public static string Plane(Motion m) => m.Fly(Fill("M23 1L.5 9.800l8 3.700z") + Fill("M23 1l-8.300 22-4-8.200z", White, .72));

    /// <summary>Power sign (end the session).</summary>
    public static string Power(Motion m) => m.Round(Line("M6.300 5.600a9 9 0 1 0 11.400 0", 2.8)) + m.Drop(Line("M12 1.800v9.500", 2.8));

    /// <summary>A calendar page (start a session: pick one). The days come up one after the other.</summary>
    public static string Calendar(Motion m)
    {
        var days = "";
        for (int r = 0; r < 2; r++)
            for (int c = 0; c < 3; c++) if (m.T > (r * 3 + c) * .09) days += Box(6 + c * 4.6, 12.2 + r * 4.3, 2.8, 2.8, .7);
        return Line("M4.500 4.700h15a2 2 0 0 1 2 2v13a2 2 0 0 1-2 2h-15a2 2 0 0 1-2-2v-13a2 2 0 0 1 2-2zM2.500 9.600h19", 2.2) + days + m.Drop(Line("M7.500 2.200v4M16.500 2.200v4", 2.3));
    }

    public static string Play(Motion m) => m.Pop(Fill("M5.500 2.500v19L21.500 12z"));
    public static string Pause(Motion m) => m.Pop(Box(4.5, 3, 5.5, 18, 1.4) + Box(14, 3, 5.5, 18, 1.4));

    /// <summary>Solid arrow to the left (Back).</summary>
    public static string Back(Motion m) => m.Grow(Fill("M11.500 3.200v5.300h9.200a1.300 1.300 0 0 1 1.300 1.300v4.400a1.300 1.300 0 0 1-1.300 1.300h-9.200v5.300a.8.8 0 0 1-1.350.55L1.900 12.700a1 1 0 0 1 0-1.400l8.250-8.650a.8.8 0 0 1 1.350.55z"), 1.12);

    /// <summary>"F1" with speed lines, in the spirit of F1 graphics (not the trademarked logo).</summary>
    public static string F1Mark(Motion m) => m.Grow($"<g transform='translate(12 12) scale(.29)'>{F1Mark(White)}</g>", 1.12);

    /// <summary>A podium (top 3).</summary>
    public static string Podium() => Box(8.6, 5, 6.8, 16, 1) + Box(1, 10, 6.8, 11, 1) + Box(16.2, 13, 6.8, 8, 1);
    /// <summary>Three bars of a timing tower (session).</summary>
    public static string Tower() => Box(2, 3, 4, 4.6, 1) + Box(7.6, 3, 14.4, 4.6, 1) + Box(2, 9.7, 4, 4.6, 1) + Box(7.6, 9.7, 11.4, 4.6, 1) + Box(2, 16.4, 4, 4.6, 1) + Box(7.6, 16.4, 8.4, 4.6, 1);
    /// <summary>A cup (championship).</summary>
    public static string Cup() => Fill("M6 2h12v2h4v3.500c0 3-2 5-4.700 5.300A6 6 0 0 1 13.400 16v2.500H17V22H7v-3.500h3.600V16a6 6 0 0 1-3.900-3.200C4 12.500 2 10.500 2 7.500V4h4zM4.200 6.200v1.300c0 1.500.8 2.500 2 2.900A12 12 0 0 1 6 8.500V6.200zM19.800 6.200H18v2.300c0 .7-.1 1.300-.2 1.900 1.200-.4 2-1.400 2-2.900z");
    /// <summary>The light panel beside the track, as an icon.</summary>
    public static string PanelIcon()
    {
        var s = "<rect x='1.500' y='4' width='21' height='16' rx='2.500' fill='none' stroke='#fff' stroke-width='2'/>";
        for (int r = 0; r < 3; r++) for (int c = 0; c < 4; c++) s += Dot(5.7 + c * 4.2, 8 + r * 4, 1.3);
        return s;
    }

    // ------------------------------------------------------------ party

    /// <summary>
    /// The party: a screen with how many watch and a person for each (four at most). Green: all in sync, amber:
    /// someone is not yet, red: no connection. Not in a party (null): grey, with a play sign.
    /// </summary>
    public static string PartyIcon(int? count, string color, Motion m, PartyMove move = PartyMove.None)
    {
        string c = count != null ? White : "#8d919c", people = "";
        int n = count is { } k ? Math.Clamp(k, 1, 4) : 4;
        for (int i = 0; i < n; i++)
        {
            double x = (i - (n - 1) / 2.0) * 18;
            var one = Dot(x, 17, 5, c) + Fill($"M{N(x - 7)} 36Q{N(x - 7)} 25 {N(x)} 25Q{N(x + 7)} 25 {N(x + 7)} 36Z", c);
            people += count == null ? one : move switch { PartyMove.Joined => i == n - 1 ? m.Arrive(one, x) : one, PartyMove.Started => m.Hop(one, i), _ => m.Row(one, Math.Min(i, 2)) };
        }
        // on an own background the screen is dark, so the colour of the number reads on every one
        bool own = Look.Now.Style == "color" && count != null;
        if (own) color = color.ToUpperInvariant();
        return (own ? "<rect x='-38' y='-40' width='76' height='46' rx='6' fill='#06060a'/>" : "") +
               $"<rect x='-38' y='-40' width='76' height='46' rx='6' fill='{(count != null ? color : "#000")}' fill-opacity='{(count != null ? ".14" : "0")}' stroke='{c}' stroke-width='5'/>" +
               (count is { } v ? move == PartyMove.Started && m.T < 1 ? m.Swell(Fill("M-9 -29L12 -17L-9 -5Z", c), 0, -17) : m.Swell(Text(-5.5, 33, color, v.ToString(), 700, 0, max: 60), 0, -17) : Fill("M-7 -26L9 -17L-7 -8Z", c)) + people;
    }

    /// <summary>What just happened: someone came in (that one pops up), or the session starts (everyone jumps).</summary>
    public enum PartyMove { None, Joined, Started }

    public static string PartyKey(int? count, string color, Motion m, PartyMove move = PartyMove.None)
    {
        bool named = Look.Now.Labels;
        return Frame($"<g transform='translate(72 {(named ? 59 : 74)}) scale({(named ? "1.06" : "1.2")})'>{PartyIcon(count, color, m, move)}</g>" +
                     (named ? Under("PARTY", count != null ? White : "#8d919c") : ""), count != null ? null : DimRim);
    }

    // ------------------------------------------------------------ track status

    private static string Lamps(Func<int, int, bool> lit, string color, double opacity = 1)
    {
        var s = "";
        for (int y = 0; y < 10; y++)
            for (int x = 0; x < 14; x++)
                if (lit(x, y)) s += $"M{N(19.8 + x * 8.03)} {N(20 + y * 8.03)}h.01";
        return $"<path d='{s}' fill='none' stroke='{color}' stroke-width='6.3' stroke-linecap='round'{(opacity < 1 ? $" opacity='{N(opacity)}'" : "")}/>";
    }

    /// <summary>The light panel beside the track, 14 by 10 lamps, with its glow.</summary>
    private static string Panel(string lamps, string glow, double strength) =>
        "<defs><filter id='glow' x='-40%' y='-40%' width='180%' height='180%'><feGaussianBlur stdDeviation='9'/></filter></defs>" +
        $"<rect x='14' y='14' width='116' height='84' rx='8' fill='{glow}' opacity='{N(strength)}' filter='url(#glow)'/>" +
        $"<rect x='11' y='11' width='122' height='90' rx='9' fill='#06060a' stroke='#3b3c49' stroke-width='2'/>{lamps}";

    /// <summary>The yellow board with SC or VSC.</summary>
    private static string Board(string text, double size) =>
        $"<rect x='13' y='16' width='118' height='80' rx='10' fill='{Lamp}'/><rect x='19' y='22' width='106' height='68' rx='6' fill='none' stroke='#0b0b10' stroke-width='3.5'/>" +
        Text(56 + size * .36, size, "#0b0b10", text, 700, max: 98);

    /// <summary>The state of the track as the light panel beside it.</summary>
    /// <param name="since">Seconds since this state began: the lamps blink a few times and then stay on.</param>
    /// <param name="lightsOff">The Hue lights do not take part: a small crossed-out bulb before the name.</param>
    /// <param name="note">Shown for a moment in place of the name (LIGHTS ON after a press).</param>
    public static string TrackKey(TrackState state, double since, Motion m, bool lightsOff = false, string? note = null)
    {
        double b = Motion.Blink(since), b2 = Motion.Blink(since, .7);
        var (name, art, rim, top, bottom) = state switch
        {
            TrackState.Clear => ("TRACK CLEAR", Panel(Lamps((_, _) => true, "#1fe06a"), "#12c456", .45), (string?)null, "#262633", Dark),
            TrackState.Yellow => ("YELLOW", Panel(Lamps((_, _) => true, Lamp, b), Lamp, .5), Lamp, "#4d4000", "#1f1a04"),
            TrackState.DoubleYellow => ("DOUBLE YELLOW", Panel(Lamps((x, _) => x < 6, Lamp, b) + Lamps((x, _) => x > 7, Lamp, b2), Lamp, .5), Lamp, "#4d4000", "#1f1a04"),
            TrackState.SafetyCar => ("SAFETY CAR", Board("SC", 62), Lamp, "#6b5600", "#241d02"),
            TrackState.Vsc => ("VIRTUAL SC", Board("VSC", 54), Lamp, "#4d4000", "#1f1a04"),
            TrackState.VscEnding => ("VSC ENDING", Board("VSC", 54), Lamp, "#4d4000", "#1f1a04"),
            TrackState.Red => ("RED FLAG", Panel(Lamps((_, _) => true, "#ff2418", b), "#ff2418", .6), "#ff3b2e", "#6a0c08", "#260504"),
            TrackState.Finish => ("FINISH", Panel(Lamps((x, y) => (x / 2 + y / 2) % 2 == 1, "#ffffff"), "#fff", .22), "#fff", "#3a3b47", Dark),
            _ => ("NO SESSION", Panel(Lamps((_, _) => true, "#23242d"), "#000", 0), DimRim, "#262633", Dark),
        };
        var label = note ?? name;
        bool labels = Look.Now.Labels || note != null;
        var bulb = !lightsOff || !labels ? "" :
            $"<g transform='translate(18 118) scale(.25)'>{Bulb(Soft)}</g>" + Line("M10 127L26 109", 5, bottom) + Line("M10 127L26 109", 2.2, Soft);
        return Frame((labels ? "" : "<g transform='translate(0 16)'>") + m.Hit(art) + (labels ? "" : "</g>") +
            bulb + (labels ? bulb.Length > 0 ? Text(124, 16.5, state == TrackState.None ? Soft : White, label, 700, 81, max: 100) : Under(label, state == TrackState.None ? Soft : White) : ""),
            rim, top, bottom, info: true);
    }

    // ------------------------------------------------------------ weather

    public enum Sky { Sun, Cloud, Rain }

    /// <summary>The weather at the track: air large, then two small lines.</summary>
    public static string WeatherKey(Sky sky, string air, string line, string rain, bool wet, Motion m)
    {
        const string cloud = "M6.500 18.500h11a4.700 4.700 0 0 0 .7-9.350A6.600 6.600 0 0 0 5.700 9.900a4.400 4.400 0 0 0 .8 8.600z";
        // the design's sun turns once; clouds nudge
        var icon = sky switch
        {
            Sky.Sun => m.Round(Dot(12, 12, 4.6, "#ffc93d") + Line("M12 2.500v2.300M12 19.200v2.300M2.500 12h2.300M19.200 12h2.300M5.300 5.300l1.600 1.600M17.100 17.100l1.600 1.600M18.700 5.300l-1.600 1.600M6.900 17.100l-1.600 1.600", 2.4, "#ffc93d"), 1),
            Sky.Cloud => m.Grow(Fill(cloud, "#d5d8de"), 1.15),
            _ => $"<g transform='translate(0 -3)'>{Fill(cloud, "#d5d8de")}</g>" + m.Drop(Line("M8 18.500l-1 3M12.500 18.500l-1 3M17 18.500l-1 3", 2.2, Rainy)),
        };
        return Frame($"<g transform='translate(17 22) scale(1.75)'>{icon}</g>" + Text(58, 38, White, air, 700, 97, max: 66) +
            "<rect x='14' y='78' width='116' height='1.5' fill='#fff' opacity='.16'/>" +
            Text(100, 17, "#c9ccd6", line, max: 118) + Text(123, 17, wet ? Rainy : "#c9ccd6", rain, max: 118), info: true);
    }

    // ------------------------------------------------------------ timing towers

    /// <summary>One row of a tower: a driver or team, its colour and what stands behind it.</summary>
    public sealed record TowerRow(string Name, string Color, string Value);

    /// <summary>A red bar with the title and three rows, like the graphics on television.</summary>
    public static string TowerKey(string title, IReadOnlyList<TowerRow> rows, Motion m, string? empty = null)
    {
        var s = Box(14, 14, 116, 23, 4, Bar) + Text(31.5, 16, "#ffffff", title.ToUpperInvariant(), 700, max: 108);
        if (rows.Count == 0) return Frame(s + Text(88, 18, Soft, empty ?? "–", max: 116), info: true);
        for (int i = 0; i < Math.Min(3, rows.Count); i++)
        {
            double y = 62 + i * 31;
            s += m.Row(Text(y, 18, Soft, (i + 1).ToString(), 600, 22) + Box(32, y - 17, 5, 21, 1.5, rows[i].Color) +
                       Text(y, 22, White, rows[i].Name, 700, 43, "start", 44) + Text(y, 16, "#c9ccd4", rows[i].Value, 600, 131, "end", 43), i);
        }
        return Frame(s, info: true);
    }

    // ------------------------------------------------------------ the race weekend

    private static readonly ConcurrentDictionary<string, string?> Flags = new();

    /// <summary>A country's flag (two letters) as a data URL, or null when the plugin has none.</summary>
    private static string? FlagImage(string? iso) => iso == null ? null : Flags.GetOrAdd(iso, k =>
    {
        using var s = typeof(Art).Assembly.GetManifestResourceStream($"flags.{k}.png");
        if (s == null) return null;
        var ms = new MemoryStream();
        s.CopyTo(ms);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    });

    /// <summary>The rim of a key in the weekend block: keys next to each other share one rim.</summary>
    private static string Block(string inner, bool left, bool right, string fill = Rim, double opacity = 0)
    {
        if (Look.Now.Style != "border") return Plain(inner, false);
        if (GameVolume.Block.WashSvg(Rim, .4) is not null)
            return Head + GameVolume.Block.GlowSvg(Rim, always: true) + (opacity > 0 ? $"<rect width='144' height='144' rx='20' fill='{fill}' opacity='{N(opacity)}'/>" : "") +
                "<defs><clipPath id='whole'><rect width='144' height='144' rx='20'/></clipPath></defs>" + $"<g clip-path='url(#whole)'>{inner}</g>" + GameVolume.Block.RimSvg(Rim) + "</svg>";
        double x = left ? -30 : 2, w = (right ? 174 : 142) - x;
        string r = $"x='{N(x)}' y='2' width='{N(w)}' height='140' rx='18'";
        return "<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' width='144' height='144' viewBox='0 0 144 144'>" +
               $"<defs><clipPath id='block'><rect {r}/></clipPath><linearGradient id='tile' x1='0' y1='0' x2='0.25' y2='1'><stop offset='0' stop-color='#262633'/><stop offset='1' stop-color='{Dark}'/></linearGradient></defs>" +
               $"<g clip-path='url(#block)'><rect width='144' height='144' fill='url(#tile)'/><rect width='144' height='144' fill='{fill}' opacity='{N(opacity)}'/>{inner}</g>" +
               $"<rect {r} fill='none' stroke='{Rim}' stroke-width='4'/></svg>";
    }

    /// <summary>The Grand Prix: flag, name and round.</summary>
    public static string GrandPrixKey(string? iso, string name, int round, bool left, bool right, Motion m)
    {
        var flag = FlagImage(iso) is { } url
            ? $"<image href='{url}' xlink:href='{url}' x='0' y='0' width='144' height='96' preserveAspectRatio='xMidYMid slice'/>" : "";
        if (Look.Now.Style != "border") // the flag as a small picture above the words
            return Plain((flag.Length == 0 ? "" : "<defs><clipPath id='flag'><rect x='27' y='14' width='90' height='60' rx='7'/></clipPath></defs>" +
                m.Slide("<g clip-path='url(#flag)'>" + flag.Replace("x='0' y='0' width='144' height='96'", "x='27' y='14' width='90' height='60'") + "</g>")) +
                m.Slide(Text(104, 26, White, name.ToUpperInvariant(), 700, max: 132)) + Text(128, 17, Soft, round > 0 ? "ROUND " + round : "GRAND PRIX", 600), false);
        return Block("<defs><linearGradient id='fade' x1='0' y1='0' x2='0' y2='1'><stop offset='.25' stop-color='#000' stop-opacity='0'/><stop offset='.62' stop-color='#000' stop-opacity='.78'/><stop offset='1' stop-color='#000' stop-opacity='.95'/></linearGradient></defs>" +
            m.Slide(flag) + "<rect width='144' height='144' fill='url(#fade)'/>" +
            (round > 0 ? "<rect x='94' y='12' width='38' height='24' rx='6' fill='#000' opacity='.62'/>" + Text(30, 17, White, "R" + round, 700, 113, max: 34) : "") +
            m.Slide(Text(105, 28, White, name, 700)) + Text(127, 16, "#d5d8de", "Grand Prix", 400), left, right);
    }

    public enum SessionLook { Coming, Next, Live, Done }

    /// <summary>One session of the weekend: name, time and day; the next one is lit and counts down.</summary>
    public static string WeekendKey(string name, string time, string line, SessionLook look, bool race, bool left, bool right, Motion m)
    {
        bool lit = look is SessionLook.Next or SessionLook.Live;
        var blocks = "";
        if (Look.Now.Style != "border") // without the tile a red bar behind the last line lights the session up
            return Plain(m.Hit($"<g opacity='{(look == SessionLook.Done ? ".5" : "1")}'>" + Text(36, 20, race || lit ? White : "#c9ccd4", name.ToUpperInvariant(), race ? 700 : 600) +
                Text(84, 42, White, time, 700) + (lit ? Box(10, 98, 124, 28, 8, look == SessionLook.Live ? "#e2231a" : "#8c1d16") : "") +
                Text(118, 18, lit ? "#ffffff" : "#aab0bc", line.ToUpperInvariant(), 600, max: 114) + "</g>"), false);
        if (race)
            for (int i = 0; i < 18; i++) blocks += Box(i * 8, i % 2 == 1 ? 134 : 126, 8, 8, 0);
        return Block(m.Hit($"<g opacity='{(look == SessionLook.Done ? ".5" : "1")}'>" +
            (race ? $"<g opacity='{(lit ? ".5" : ".32")}'>{blocks}</g>" : "") +
            Text(race ? 32 : 36, 20, lit || race ? White : "#c9ccd4", name, race ? 700 : 600) +
            Text(race ? 78 : 84, 42, White, time, 700) +
            Text(race ? 108 : 117, 18, lit ? White : "#aab0bc", line, 600) + "</g>"),
            left, right, Rim, look == SessionLook.Live ? .85 : look == SessionLook.Next ? .62 : race ? .16 : 0);
    }

    /// <summary>A weekend key without a session (six keys, or no calendar yet).</summary>
    public static string WeekendEmpty(string text, bool left, bool right) => Block(Text(78, 17, Soft, text, max: 116), left, right);

    // ------------------------------------------------------------ hold

    /// <summary>A key with a white line running round its edge, filled to share (0–1): how long it has been held.</summary>
    public static string WithEdgeProgress(string keySvg, double share)
    {
        const double len = 2 * (139 + 139) - (8 - 2 * Math.PI) * 18; // the rounded square's length round
        var ring = $"<rect x='2.5' y='2.5' width='139' height='139' rx='18' fill='none' stroke='{(Look.Now.Light ? "#121218" : White)}' stroke-width='5' " +
                   $"stroke-dasharray='{N(len * Math.Clamp(share, 0, 1))} {N(len)}'/>";
        int end = keySvg.LastIndexOf("</svg>", StringComparison.Ordinal);
        return end < 0 ? keySvg : keySvg[..end] + ring + keySvg[end..];
    }
}
