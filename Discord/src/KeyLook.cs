using System.Drawing;
using System.Text;

namespace DiscordControl;

/// <summary>
/// The looks with a tile behind the icon, for every key: "rim" (Outlined: dark with a rim in Discord's color) and "color" (your
/// own background). Everything on your own color is black or white, whichever reads best, and a ring shows that it is on.
/// Mute, deafen, share, camera and outlined calls are drawn in KeyArt.cs, the other keys here. A key about something you
/// chose (a person, a call, a text channel) also shows its name.
/// </summary>
internal static partial class Program
{
    private const string OwnColorDefault = "#5865F2";

    /// <summary>The background of a key with the Color look.</summary>
    private static string KeyColor(Ctx c) => Str(c, "keyColor", "") is { Length: 7 } s && s[0] == '#' && s.Skip(1).All(char.IsAsciiHexDigit) ? s : OwnColorDefault;

    /// <summary>Black or white: what reads best on this color.</summary>
    private static Color Ink(Color back) => .299 * back.R + .587 * back.G + .114 * back.B > 150 ? Color.FromArgb(0x11, 0x11, 0x11) : Color.White;

    /// <summary>named: with the name below the icon. on: it is on (a ring, or a bright rim). muted: someone you muted for yourself.</summary>
    private static string TileSvg(string style, string back, string name, string icon, bool named, bool bright, bool strike, bool on, bool muted)
    {
        bool own = style == "color", picture = icon.StartsWith("data:image/png");
        string ink = own ? ColorTranslator.ToHtml(Ink(ColorTranslator.FromHtml(back))) : White, behind = own ? back : "#17181F", rim = ColorTranslator.ToHtml(Rim), red = own ? ink : ColorTranslator.ToHtml(Red);
        if (ink.Equals("White", StringComparison.OrdinalIgnoreCase)) ink = "#FFFFFF";
        var sb = new StringBuilder("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"144\" height=\"144\" viewBox=\"0 0 144 144\">");
        if (own)
        {
            sb.Append($"<rect width=\"144\" height=\"144\" rx=\"20\" fill=\"{back}\"/>");
            if (on) sb.Append($"<rect x=\"7\" y=\"7\" width=\"130\" height=\"130\" rx=\"15\" fill=\"none\" stroke=\"{ink}\" stroke-width=\"8\"/>");
        }
        else
            sb.Append($"<defs><radialGradient id=\"g\" cx=\"72\" cy=\"72\" r=\"80\" gradientUnits=\"userSpaceOnUse\"><stop offset=\"0\" stop-color=\"{rim}\" stop-opacity=\"{(on ? ".3" : ".11")}\"/><stop offset=\"1\" stop-color=\"{rim}\" stop-opacity=\"0\"/></radialGradient></defs>")
              .Append("<rect width=\"144\" height=\"144\" rx=\"20\" fill=\"#111215\"/><rect width=\"144\" height=\"144\" rx=\"20\" fill=\"url(#g)\"/>")
              .Append($"<rect x=\"2\" y=\"2\" width=\"140\" height=\"140\" rx=\"18\" fill=\"none\" stroke=\"{rim}\" stroke-opacity=\"{(on ? "1" : ".45")}\" stroke-width=\"4\"/>");
        int size = named ? 64 : 72, left = (144 - size) / 2, top = named ? 24 : 36;
        bool dim = !bright && !muted;
        // The icons are white with a black gap beside a stroke.
        var drawn = InlineIcon(icon, left, top, size, dim || muted && picture ? .45 : 1);
        if (!picture) drawn = drawn.Replace("#fff\"", (muted ? red : ink) + "\"").Replace("#000\"", behind + "\"");
        sb.Append(drawn);
        if (strike || muted && picture)
        {
            var line = $"M{left - 2} {top - 2}L{left + size + 2} {top + size + 2}";
            sb.Append($"<path d=\"{line}\" stroke=\"{behind}\" stroke-width=\"13\" stroke-linecap=\"round\"/>")
              .Append($"<path d=\"{line}\" stroke=\"{(muted ? red : ink)}\" stroke-opacity=\"{(muted ? "1" : ".6")}\" stroke-width=\"6\" stroke-linecap=\"round\"/>");
        }
        if (named) sb.Append($"<g opacity=\"{(dim ? ".6" : "1")}\">").Append(Text(Fit(name, 15, true, 118), 72, 118, 15, ink, 600)).Append("</g>");
        return sb.Append("</svg>").ToString();
    }
}
