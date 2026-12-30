using System.Text;
using System.Text.Json.Nodes;

namespace VideoSnapKeys;

/// <summary>How a key looks: keep in step with DEFAULTS in pi.html. What is missing or not right gets the standard.</summary>
internal sealed record Look(string Style, string Color, bool Block)
{
    public static Look Of(JsonNode? settings)
    {
        string Text(string key) => (settings as JsonObject)?[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
        var color = Text("color");
        return new(Text("look") is "icon" or "color" ? Text("look") : "border",
            color.Length == 7 && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit) ? color : "#1f6f94", Text("block") == "on");
    }
}

/// <summary>The keys, as SVG.</summary>
internal static class Art
{
    private const string Blue = "#4fb7e8", Screen = "<rect x='2' y='4.5' width='20' height='15' rx='2'/>";

    /// <summary>ink: the color of the lines and of what is filled in.</summary>
    private static string Icon(string kind, string ink) => Screen + kind switch
    {
        "snap" => $"<path d='M15.5 4.5v15'/><path d='M6.5 9v6l4.8-3z' fill='{ink}'/>",
        "full" => $"<path d='M6.5 11.500V8H10M17.500 12.500V16H14' stroke-width='1.9'/>",
        "zoom" => $"<path d='M5.5 8h4.5L5.5 12.5zM18.5 16H14l4.5-4.5z' fill='{ink}' stroke-width='1'/>",
        _ => $"<rect x='12' y='11.5' width='7' height='5' rx='.8' fill='{ink}'/>",
    };

    /// <summary>known: there is a video to do it with. left, right: the key beside it is part of the same block.</summary>
    public static string Key(string kind, Look look, bool on, bool known, bool left, bool right)
    {
        string back = "", ink = "#fff", under = "";
        switch (look.Style)
        {
            case "icon": // on: the screen in the icon lights up
                if (on) { ink = Blue; under = $"<rect x='2' y='4.5' width='20' height='15' rx='2' fill='{Blue}' fill-opacity='.4' stroke='none'/>"; }
                break;
            case "color": // on: a ring, which shows on every color
                ink = Light(look.Color) ? "#111" : "#fff";
                back = $"<rect width='144' height='144' rx='20' fill='{look.Color}'/>" + (on ? $"<rect x='7' y='7' width='130' height='130' rx='15' fill='none' stroke='{ink}' stroke-width='8'/>" : "");
                break;
            default:
                if (GameVolume.Block.WashSvg(Blue, known ? 1 : .4, on) is { } wash) { back = wash + GameVolume.Block.RimSvg(Blue); break; }
                int x = left ? -30 : 2, w = (right ? 174 : 142) - x;
                string box = $"<rect x='{x}' y='2' width='{w}' height='140' rx='18'";
                back = $"{box} fill='#17191e'/>{box} fill='{Blue}' fill-opacity='{(on ? ".6" : ".13")}'/>{box} fill='none' stroke='{Blue}' stroke-width='3'/>";
                break;
        }
        return "<svg xmlns='http://www.w3.org/2000/svg' width='144' height='144' viewBox='0 0 144 144'>" + back
            + $"<g transform='translate(35.5 35.5) scale(3.04)' fill='none' stroke='{ink}' stroke-width='1.7' stroke-linejoin='round' stroke-linecap='round' opacity='{(known ? "1" : ".4")}'>{under}{Icon(kind, ink)}</g></svg>";
    }

    /// <summary>A background on which black reads better than white.</summary>
    private static bool Light(string color)
    {
        int c = Convert.ToInt32(color[1..], 16);
        return .299 * (c >> 16) + .587 * (c >> 8 & 255) + .114 * (c & 255) > 150;
    }

    public static string Url(string svg) => "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));

    /// <summary>The pictures for the action list and for a key that is not in sight yet, as SVG files.</summary>
    public static void Write(string dir)
    {
        foreach (var kind in new[] { "snap", "zoom", "pip", "full" })
        {
            File.WriteAllText(Path.Combine(dir, kind + "key.svg"), Key(kind, Look.Of(null), false, true, false, false));
            File.WriteAllText(Path.Combine(dir, kind + ".svg"), $"<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20' viewBox='1 1 22 22'><g fill='none' stroke='#fff' stroke-width='1.7' stroke-linejoin='round'>{Icon(kind, "#fff")}</g></svg>");
        }
    }
}
