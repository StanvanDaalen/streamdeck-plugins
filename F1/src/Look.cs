using System.Text.Json.Nodes;

namespace F1;

/// <summary>
/// How one key looks; each key has its own (keep in step with look() in pi.js). Style: "border" (dark with the red
/// rim), "icon" (only the icon), "color" (an own background), and for the keys with an icon also the two from before
/// 1.34: "f1" (the formula1.com card) and "main" (the main menu).
/// </summary>
/// <param name="Color">The background of "color".</param>
/// <param name="Block">Wants to be one block with the keys beside it.</param>
/// <param name="Labels">Text under the icon.</param>
public sealed record Look(string Style, string Color, bool Block, bool Labels)
{
    public static readonly Look Standard = new("border", "#1f3a5f", false, true);

    [ThreadStatic] private static Look? _now;
    /// <summary>The look of the key being drawn (drawing one key never leaves its thread).</summary>
    public static Look Now { get => _now ?? Standard; set => _now = value; }

    public bool Classic => Style is "f1" or "main";
    /// <summary>A background on which dark reads better than white.</summary>
    public bool Light => Style == "color" && Brightness(Color) > 150;

    /// <summary>What is missing or not right gets the standard of the version the key was made in.</summary>
    /// <param name="old">A key from before 1.34: without a choice of its own it has the style all F1 keys had then.</param>
    /// <param name="icons">A key with an icon; the ones that are text themselves came with 1.34 and have no old styles.</param>
    public static Look Of(JsonObject? settings, bool old, bool icons)
    {
        string Text(string key) => settings?[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
        var was = Store.Current.KeyStyle is "main" or "border" ? Store.Current.KeyStyle : "f1";
        var style = Text("look") is var l && (l is "border" or "icon" or "color" || icons && l is "f1" or "main") ? l : old ? was : "border";
        var color = Text("color");
        return new(style, color.Length == 7 && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit) ? color.ToLowerInvariant() : Standard.Color,
            Text("block") == "on",
            // the card always had its text; the main menu style followed the old setting for all keys
            style == "f1" || (Text("labels") is "on" or "off" ? Text("labels") == "on" : style != "icon" && (style != "main" || Store.Current.KeyLabels)));
    }

    private static double Brightness(string color)
    {
        int c = Convert.ToInt32(color[1..], 16);
        return .299 * (c >> 16) + .587 * (c >> 8 & 255) + .114 * (c & 255);
    }
}
