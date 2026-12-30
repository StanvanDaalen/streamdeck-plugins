using System.Drawing;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>Where a key is in a block of keys, and on which sides it goes on in the key beside it.</summary>
internal readonly record struct BlockPlace(bool Left, bool Top, bool Right, bool Bottom, int Column, int Row, int Columns, int Rows)
{
    /// <summary>The color of the whole block; null: every key has its own.</summary>
    public Color? Tint { get; init; }
    /// <summary>No rims at all.</summary>
    public bool Bare { get; init; }
    public static readonly BlockPlace Alone = new(false, false, false, false, 0, 0, 1, 1);
    public bool Joined => Left || Top || Right || Bottom;
}

/// <summary>
/// One block: keys that belong together share one rim and one background. Keys with the same value in "block" that touch
/// each other are a block. "blockAt" (column,row,columns,rows@column,row) names the place outright, for a block with keys
/// of several plugins; it only counts while the key is where it was written for.
/// A key is drawn inside <see cref="Use"/>; what is drawn with the rest of this class then follows the block.
/// </summary>
internal static partial class Block
{
    /// <summary>
    /// A key and the space to the next one, on the same scale. On a Stream Deck + XL a key is 112 pixels and the space
    /// between two of them 31.5 (docs.elgato.com/streamdeck/hid/stream-deck-plus-xl).
    /// </summary>
    public const int Side = 144, Gap = 40, Step = Side + Gap;
    private const int Out = 60;
    /// <summary>The middle of a rim: far enough from the edge to see it when you look at the keys at an angle.</summary>
    public const float Edge = 7, Round = 20;

    private static readonly AsyncLocal<BlockPlace?> Current = new(); // goes along over an await
    public static BlockPlace Now => Current.Value ?? BlockPlace.Alone;

    public static Scope Use(BlockPlace place) { var before = Current.Value; Current.Value = place; return new Scope(before); }
    public readonly struct Scope(BlockPlace? before) : IDisposable { public void Dispose() => Current.Value = before; }

    public readonly record struct Key(JsonObject? Settings, string Device, int Column, int Row);

    /// <summary>The device, column and row in a message of Stream Deck; -1 in a multi action, which has no place.</summary>
    public static (string Device, int Column, int Row) Where(JsonObject message)
    {
        var p = message["payload"] as JsonObject;
        bool multi = (bool?)p?["isInMultiAction"] == true || (string?)p?["controller"] == "Encoder";
        var at = multi ? null : p?["coordinates"] as JsonObject;
        return ((string?)message["device"] ?? "", (int?)at?["column"] ?? -1, (int?)at?["row"] ?? -1);
    }

    // ---------- the keys of this plugin, for plugins that do not keep the place themselves ----------

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Key> Keys = new();

    /// <summary>Hears every message of Stream Deck, before the plugin does.</summary>
    public static void Heard(JsonObject message)
    {
        if ((string?)message["context"] is not { } id) return;
        var settings = (message["payload"] as JsonObject)?["settings"] as JsonObject;
        switch ((string?)message["event"])
        {
            case "willAppear": var (device, column, row) = Where(message); Keys[id] = new(settings?.DeepClone() as JsonObject, device, column, row); break;
            case "didReceiveSettings" when Keys.TryGetValue(id, out var key): Keys[id] = key with { Settings = settings?.DeepClone() as JsonObject }; break;
            case "willDisappear": Keys.TryRemove(id, out _); break;
        }
        Movement.Heard(id, (string?)message["event"]);
    }

    public static BlockPlace Of(string id) => Keys.TryGetValue(id, out var key) ? Find(key, Keys.Values) : BlockPlace.Alone;

    /// <summary>A setting of a key as text; empty when it has none.</summary>
    public static string Setting(string id, string name) => Keys.TryGetValue(id, out var key) ? Text(key.Settings, name) : "";

    private static Color? Tint(JsonObject? s) =>
        Text(s, "blockColor") is { Length: 7 } c && c[0] == '#' && int.TryParse(c[1..], System.Globalization.NumberStyles.HexNumber, null, out int v) ? Color.FromArgb(255, v >> 16, v >> 8 & 255, v & 255) : null;

    private static string Text(JsonObject? s, string name) { try { return s?[name]?.ToString() ?? ""; } catch { return ""; } }
    public static bool Wants(JsonObject? s) => Text(s, "block") is not ("" or "off");

    public static BlockPlace Find(Key me, IEnumerable<Key> all) =>
        Place(me, all) with { Tint = Tint(me.Settings), Bare = NoRim(me.Settings) };

    public static bool NoRim(JsonObject? s) => Text(s, "rim") == "off";

    private static BlockPlace Place(Key me, IEnumerable<Key> all)
    {
        if (!Wants(me.Settings) || me.Row < 0 || me.Column < 0) return BlockPlace.Alone;
        if (Text(me.Settings, "blockAt").Split('@') is [var place, var at] && at == $"{me.Column},{me.Row}"
            && place.Split(',').Select(t => int.TryParse(t, out var n) ? n : -1).ToArray() is [>= 0 and var c, >= 0 and var r, > 0 and var w, > 0 and var h] && c < w && r < h)
            return new(c > 0, r > 0, c < w - 1, r < h - 1, c, r, w, h);
        var group = Text(me.Settings, "block");
        var cells = all.Where(k => k.Device == me.Device && k.Row >= 0 && Text(k.Settings, "block") == group).Select(k => (k.Column, k.Row)).ToHashSet();
        var mine = (me.Column, me.Row);
        cells.Add(mine);
        var found = new HashSet<(int Column, int Row)>();
        var todo = new Queue<(int Column, int Row)>([mine]);
        while (todo.TryDequeue(out var k))
            if (cells.Contains(k) && found.Add(k))
                foreach (var next in new[] { (k.Column - 1, k.Row), (k.Column + 1, k.Row), (k.Column, k.Row - 1), (k.Column, k.Row + 1) }) todo.Enqueue(next);
        int left = found.Min(k => k.Column), top = found.Min(k => k.Row);
        return new(found.Contains((me.Column - 1, me.Row)), found.Contains((me.Column, me.Row - 1)), found.Contains((me.Column + 1, me.Row)), found.Contains((me.Column, me.Row + 1)),
            me.Column - left, me.Row - top, found.Max(k => k.Column) - left + 1, found.Max(k => k.Row) - top + 1);
    }

    /// <summary>The color of the block, or that of the key itself.</summary>
    public static Color Tinted(Color own) => Now.Tint ?? own;

    private static readonly Color Ground = System.Drawing.Color.FromArgb(0x11, 0x12, 0x16);
    private const int From = 128, To = 34, CalmFrom = 84, CalmTo = 26;
    /// <summary>How full the color of a key is that is on: the rim stays visible around it.</summary>
    private const double Full = .65;
    private static (float X, float Y, float W, float H) Whole => (-Now.Column * Step, -Now.Row * Step, Now.Columns * Step - Gap, Now.Rows * Step - Gap);

    // ---------- the same for a key that is an SVG ----------

    private static string N(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    private static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    /// <summary>What the wash in BlockDraw.cs draws; null when it would do nothing.</summary>
    public static string? WashSvg(string own, double strength = 1, bool lit = false, bool always = false)
    {
        var at = Now;
        if (!always && !at.Joined && at.Tint == null && !at.Bare) return null;
        var c = Hex(at.Tint ?? ColorTranslator.FromHtml(own));
        var (x, y, w, h) = Whole;
        string A(int a) => N(lit ? Full : a / 255.0 * (.55 + .45 * Math.Min(1, strength)));
        return $"<defs><linearGradient id='block' gradientUnits='userSpaceOnUse' x1='{N(x)}' y1='{N(y)}' x2='{N(x + w)}' y2='{N(y + h)}'><stop offset='0' stop-color='{c}' stop-opacity='{A(From)}'/><stop offset='1' stop-color='{c}' stop-opacity='{A(To)}'/></linearGradient></defs>"
            + $"<rect {Box(0, Round)} fill='{Hex(Ground)}'/><rect {Box(0, Round)} fill='url(#block)'/>";
    }

    /// <summary>What Glow in BlockDraw.cs draws; null when not in a block, unless always.</summary>
    public static string? GlowSvg(string own, bool always = false)
    {
        if (!always && !Now.Joined && Now.Tint == null && !Now.Bare) return null;
        var c = Hex(Tinted(ColorTranslator.FromHtml(own)));
        var (x, y, w, h) = Whole;
        return $"<defs><linearGradient id='calm' gradientUnits='userSpaceOnUse' x1='{N(x)}' y1='{N(y)}' x2='{N(x + w)}' y2='{N(y + h)}'><stop offset='0' stop-color='{c}' stop-opacity='{N(CalmFrom / 255.0)}'/><stop offset='1' stop-color='{c}' stop-opacity='{N(CalmTo / 255.0)}'/></linearGradient></defs>"
            + $"<rect {Box(0, Round)} fill='{Hex(Ground)}'/><rect {Box(0, Round)} fill='url(#calm)'/>";
    }

    /// <summary>The second line of text on such a key: nearly white, with a little of its color.</summary>
    public static Color Soft(Color own)
    {
        var c = Tinted(own);
        int P(int v) => (int)(v * .34 + 255 * .66);
        return Color.FromArgb(P(c.R), P(c.G), P(c.B));
    }
    public static string SoftHex(string own) => Hex(Soft(ColorTranslator.FromHtml(own)));

    /// <summary>The full color on its way in or out over the wash. <paramref name="part"/>: 0-1.</summary>
    public static string LitSvg(string own, double part, bool wipe, bool coming)
    {
        var c = Hex(Now.Tint ?? ColorTranslator.FromHtml(own));
        double full = wipe ? .78 : Full;
        if (!wipe || part >= 1) return $"<rect {Box(0, Round)} fill='{c}' fill-opacity='{N(full * part)}'/>";
        return $"<clipPath id='wipe'><rect x='{N(coming ? 0 : Side * (1 - part))}' y='0' width='{N(Side * part)}' height='{Side}'/></clipPath><g clip-path='url(#wipe)'><rect {Box(0, Round)} fill='{c}' fill-opacity='{N(full)}'/></g>";
    }

    /// <summary>What the rim there draws.</summary>
    public static string RimSvg(string own, double width = 5, double opacity = 1)
    {
        var at = Now;
        if (at.Bare) return "";
        double i = Edge + width / 2, c = Round - 3 - width / 2, l = at.Left ? -Out : i, t = at.Top ? -Out : i, r = at.Right ? Side + Out : Side - i, b = at.Bottom ? Side + Out : Side - i;
        string arc = $"a{N(c)} {N(c)} 0 0 1 ";
        return $"<path fill-rule='evenodd' fill='{(at.Tint is { } tint ? Hex(tint) : own)}' fill-opacity='{N(at.Joined ? 1 : opacity)}' d='M{N(l - i - 1)} {N(t - i - 1)}H{N(r + i + 1)}V{N(b + i + 1)}H{N(l - i - 1)}z"
            + $"M{N(l + c)} {N(t)}H{N(r - c)}{arc}{N(c)} {N(c)}V{N(b - c)}{arc}{N(-c)} {N(c)}H{N(l + c)}{arc}{N(-c)} {N(-c)}V{N(t + c)}{arc}{N(c)} {N(-c)}z'/>";
    }

    private static string Box(float inset, float radius)
    {
        var at = Now;
        float l = at.Left ? -Out : inset, t = at.Top ? -Out : inset, r = at.Right ? Side + Out : Side - inset, b = at.Bottom ? Side + Out : Side - inset;
        return $"x='{N(l)}' y='{N(t)}' width='{N(r - l)}' height='{N(b - t)}' rx='{N(radius)}'";
    }
}
