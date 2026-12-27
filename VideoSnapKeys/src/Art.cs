using System.Text;

namespace VideoSnapKeys;

/// <summary>The keys, as SVG: keys of this plugin beside each other share one border, so they look like one block.</summary>
internal static class Art
{
    private const string Blue = "#4fb7e8", Screen = "<rect x='2' y='4.5' width='20' height='15' rx='2'/>";

    private static string Icon(string kind) => Screen + kind switch
    {
        "snap" => "<path d='M15.5 4.5v15'/><path d='M6.5 9v6l4.8-3z' fill='#fff'/>",
        "zoom" => "<path d='M5.5 8h4.5L5.5 12.5zM18.500 16H14l4.500-4.500z' fill='#fff' stroke-width='1'/>",
        _ => "<rect x='12' y='11.500' width='7' height='5' rx='.8' fill='#fff'/>",
    };

    /// <summary>left, right: another key of the block is there. known: there is a video to do it with.</summary>
    public static string Key(string kind, bool on, bool known, bool left, bool right)
    {
        int x = left ? -30 : 2, w = (right ? 174 : 142) - x;
        string box = $"<rect x='{x}' y='2' width='{w}' height='140' rx='18'";
        return "<svg xmlns='http://www.w3.org/2000/svg' width='144' height='144' viewBox='0 0 144 144'>"
            + $"{box} fill='#17191e'/>{box} fill='{Blue}' fill-opacity='{(on ? ".6" : ".13")}'/>{box} fill='none' stroke='{Blue}' stroke-width='3'/>"
            + $"<g transform='translate(35.5 35.500) scale(3.040)' fill='none' stroke='#fff' stroke-width='1.7' stroke-linejoin='round' stroke-linecap='round' opacity='{(known ? "1" : ".4")}'>{Icon(kind)}</g></svg>";
    }

    public static string Url(string svg) => "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));

    /// <summary>The pictures for the action list and for a key that is not in sight yet, as SVG files.</summary>
    public static void Write(string dir)
    {
        foreach (var kind in new[] { "snap", "zoom", "pip" })
        {
            File.WriteAllText(Path.Combine(dir, kind + "key.svg"), Key(kind, false, true, false, false));
            File.WriteAllText(Path.Combine(dir, kind + ".svg"), $"<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20' viewBox='1 1 22 22'><g fill='none' stroke='#fff' stroke-width='1.7' stroke-linejoin='round'>{Icon(kind)}</g></svg>");
        }
    }
}
