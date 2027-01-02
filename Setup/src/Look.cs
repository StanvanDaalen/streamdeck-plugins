using System.Drawing;
using System.Text.Json.Nodes;

namespace SetupKey;

/// <summary>
/// How one key looks: border (dark, with a border in the color of the setup), icon (nothing but the icon) or color (a background
/// of your own). The same names as in Video Snap and Volume &amp; Launcher. A setting that is missing or not right gets the standard.
/// </summary>
/// <param name="Color">The background you chose; null = none yet.</param>
/// <param name="Orange">In the same orange as the other keys that have this, with icons to match, instead of the color and icon of the
/// setup. The setting "theme" = "orange": a new key gets it, a key from before 1.10.0 has no "theme" and stays as it was.</param>
/// <param name="Icon">What a Be Right Back key shows.</param>
/// <param name="Slot">It is one of a few keys of which one is chosen, drawn as a switch.</param>
internal sealed record Look(string Style, Color? Color, bool Orange = false, string Icon = "", GameVolume.Slot? Slot = null)
{
    /// <summary>The grey of the first Be Right Back key, without a border: what keys made with 1.8.0 keep.</summary>
    public const string Plain = "plain";
    public static readonly Look Border = new("border", null);

    public static Look Of(JsonObject settings, string standard = "border")
    {
        string Text(string key) => settings[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
        var hex = Text("color");
        bool good = hex.Length == 7 && hex[0] == '#' && hex.Skip(1).All(char.IsAsciiHexDigit);
        return new(Text("look") is "border" or "icon" or "color" ? Text("look") : standard,
            good ? System.Drawing.Color.FromArgb(255, System.Drawing.Color.FromArgb(Convert.ToInt32(hex[1..], 16))) : null, Text("theme") == "orange", Text("icon"));
    }

    /// <summary>What to draw with on this background: black where that reads better than white.</summary>
    public static Color Ink(Color back) => .299 * back.R + .587 * back.G + .114 * back.B > 150 ? System.Drawing.Color.FromArgb(17, 17, 17) : System.Drawing.Color.White;
}
