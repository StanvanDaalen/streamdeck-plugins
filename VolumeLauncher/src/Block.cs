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
    /// <summary>A line with round corners instead of the wide rim, which fills the corners.</summary>
    public bool Thin { get; init; }
    /// <summary>The rim of the block has a color of its own, and every key in it keeps the color of its app.</summary>
    public Color? Frame { get; init; }
    /// <summary>The color of what is white on the key, on a block of one color.</summary>
    public Color? Ink { get; init; }
    public static readonly BlockPlace Alone = new(false, false, false, false, 0, 0, 1, 1);
    public bool Joined => Left || Top || Right || Bottom;
}

/// <summary>
/// One block: keys that belong together share one rim and one background. Keys with the same value in "block" that touch
/// each other are a block. "blockAt" (column,row,columns,rows@column,row) names the place outright, for a block with keys
/// of several plugins; it only counts while the key is where it was written for. A block that is no rectangle has the sides where it goes
/// on behind that: "@LT" for left and top.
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
    public static float Edge => Now.Thin ? Line - 2.5f : 7;
    /// <summary>The thin rim: a line along the edge of the key with round corners, black outside them, as on pictures made for a Stream Deck +.</summary>
    private const float Line = 4;
    public const float Round = 20;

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
        if ((string?)message["event"] == "deviceDidConnect") Connected((string?)message["device"], message["deviceInfo"]);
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

    /// <summary>
    /// The same, and a key that comes for the first time since Stream Deck started shows right away what was on it the last time. Until a
    /// plugin has drawn a key, Stream Deck shows the plain picture of the plugin, and it takes no pictures for a page that was never open.
    /// </summary>
    public static async Task Heard(JsonObject message, Func<JsonObject, Task> send)
    {
        Heard(message);
        if ((string?)message["context"] is not { } id) return;
        var what = (string?)message["event"];
        if (what is "willDisappear" or "willAppear") DialGone(id);
        if (what == "willDisappear") Left[id] = Environment.TickCount64;
        if (what == "willAppear") { Left.TryRemove(id, out _); await Together(message, id, send); if (await Stays(message, id, send)) return; }
        if (what == "willDisappear") { LastPicture.Save(id); LastPicture.Flatten(id); Moment.Gone(id); }
        if (what != "willAppear") return;
        if ((string?)message["payload"]?["controller"] == "Encoder")
        {
            // One in the Bold look is drawn at once, so what was on it earlier would only flash by; that is for a plugin that still waits for something.
            if (Text((message["payload"] as JsonObject)?["settings"] as JsonObject, "dialLook") == "bold") { _ = Task.Run(async () => { await Task.Delay(300); if (Keys.ContainsKey(id) && !LastPicture.Drew(id)) await Earlier(id, send); }); return; }
            await Earlier(id, send);
        }
        else if (LastPicture.First(id) is { } picture)
            await send(new JsonObject { ["event"] = "setImage", ["context"] = id, ["again"] = true, ["payload"] = new JsonObject { ["image"] = picture, ["target"] = 0 } });
    }

    // ---------- a whole page at once ----------

    private sealed class Page { public readonly HashSet<string> Ids = new(); public long Last; }
    private static readonly Dictionary<string, Page> PageOf = new(), Opening = new();

    /// <summary>
    /// Stream Deck knows the pictures of the last hundred keys only, so a page that was open a few pages ago comes back black, and it takes no
    /// picture for a key that is not in sight. The keys of a page come one after another, each after the one before was drawn. So at the first one
    /// all keys that came together with it the last time get the picture they had.
    /// </summary>
    private static async Task Together(JsonObject message, string id, Func<JsonObject, Task> send)
    {
        if ((string?)message["payload"]?["controller"] == "Encoder") return;
        var device = (string?)message["device"] ?? "";
        List<string>? others = null;
        lock (PageOf)
        {
            long now = Environment.TickCount64;
            if (!Opening.TryGetValue(device, out var page) || now - page.Last > 150 || !page.Ids.Contains(id) && PageOf.ContainsKey(id))
            {
                if (PageOf.TryGetValue(id, out var before)) others = before.Ids.Where(x => x != id && !Keys.ContainsKey(x)).ToList();
                page = Opening[device] = new();
                if (others != null) foreach (var x in others) page.Ids.Add(x); // the same page, until it shows otherwise
            }
            page.Ids.Add(id); page.Last = now;
            PageOf[id] = page;
        }
        if (others == null) return;
        foreach (var x in others.Prepend(id))
            if (LastPicture.Quick(x) is { } picture)
                await send(new JsonObject { ["event"] = "setImage", ["context"] = x, ["moment"] = true, ["payload"] = new JsonObject { ["image"] = picture, ["target"] = 0 } });
    }

    // ---------- what stays when another page opens ----------

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> Left = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Spots = new();

    /// <summary>
    /// The same key or dial in the same place on the page that was open just before: it gets that picture at once, so nothing is seen of the
    /// other page. Stream Deck itself shows an empty dial until the plugin has drawn it, and on a key what was there the last time.
    /// </summary>
    private static async Task<bool> Stays(JsonObject message, string id, Func<JsonObject, Task> send)
    {
        if (!Keys.TryGetValue(id, out var key) || (message["payload"] as JsonObject)?["coordinates"] is not JsonObject place) return false;
        bool dial = (string?)message["payload"]?["controller"] == "Encoder";
        if (dial && Text(key.Settings, "dialLook") != "bold") return false;
        var own = string.Join("|", (key.Settings ?? new()).Where(s => s.Key != "dialId").OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Key + "=" + s.Value?.ToJsonString()));
        string spot = $"{key.Device}|{dial}|{place["column"]},{place["row"]}|{(string?)message["action"]}|{own}", was = "";
        Spots.AddOrUpdate(spot, id, (_, before) => { was = before; return id; });
        if (was == "" || was == id || !Keys.ContainsKey(was) && !(Left.TryGetValue(was, out var at) && Environment.TickCount64 - at < 3000)) return false;
        if (dial)
        {
            if (LastPicture.Canvas(was) is not { } canvas || !DialStays(id, canvas.Layout, canvas.Picture)) return false;
            await send(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = id, ["payload"] = new JsonObject { ["layout"] = canvas.Layout } });
            await send(new JsonObject { ["event"] = "setFeedback", ["context"] = id, ["payload"] = new JsonObject { ["canvas"] = canvas.Picture } });
            return true;
        }
        if (LastPicture.Of(was) is not { } picture) return false;
        LastPicture.First(id); // Stream Deck knows this key from now on
        LastPicture.Keep(id, picture);
        await send(new JsonObject { ["event"] = "setImage", ["context"] = id, ["again"] = true, ["payload"] = new JsonObject { ["image"] = picture, ["target"] = 0 } });
        return true;
    }

    /// <summary>In BoldDial.cs: it goes on with this picture, and needs no layout any more.</summary>
    static partial void DialGoesOn(string id, string layout, string picture, ref bool done);
    private static bool DialStays(string id, string layout, string picture) { bool done = false; DialGoesOn(id, layout, picture, ref done); return done; }

    private static async Task Earlier(string id, Func<JsonObject, Task> send)
    {
        var (layout, shown) = LastPicture.FirstDial(id);
        if (layout != null) await send(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = id, ["again"] = true, ["payload"] = new JsonObject { ["layout"] = layout } });
        if (shown != null) await send(new JsonObject { ["event"] = "setFeedback", ["context"] = id, ["again"] = true, ["payload"] = shown });
    }

    public static BlockPlace Of(string id) => Keys.TryGetValue(id, out var key) ? Find(key, Keys.Values) : BlockPlace.Alone;

    /// <summary>A setting of a key as text; empty when it has none.</summary>
    public static string Setting(string id, string name) => Keys.TryGetValue(id, out var key) ? Text(key.Settings, name) : "";

    private static Color? Tint(JsonObject? s) => ColorIn(s, "blockColor");
    private static Color? ColorIn(JsonObject? s, string name) =>
        Text(s, name) is { Length: 7 } c && c[0] == '#' && int.TryParse(c[1..], System.Globalization.NumberStyles.HexNumber, null, out int v) ? Color.FromArgb(255, v >> 16, v >> 8 & 255, v & 255) : null;

    private static string Text(JsonObject? s, string name) { try { return s?[name]?.ToString() ?? ""; } catch { return ""; } }
    public static bool Wants(JsonObject? s) => Text(s, "block") is not ("" or "off");

    public static BlockPlace Find(Key me, IEnumerable<Key> all) =>
        Place(me, all) with { Tint = Tint(me.Settings), Bare = NoRim(me.Settings), Thin = ThinRim(me.Settings, me.Device), Frame = ColorIn(me.Settings, "rimColor"), Ink = ColorIn(me.Settings, "ink") };

    public static bool NoRim(JsonObject? s) => Text(s, "rim") == "off";
    /// <summary>"thin" or "thick" in the settings of a key; without them the Stream Deck it is on decides.</summary>
    public static bool ThinRim(JsonObject? s, string device) => Text(s, "rim") switch { "thin" => true, "thick" => false, _ => !WideRims(device) };

    // ---------- which Stream Deck a key is on ----------

    private const int Xl = 2, PlusXl = 13;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Decks = Started();

    /// <summary>The large ones, which you see at an angle at the far keys, have the wide rim; every other Stream Deck has the thin one.</summary>
    private static bool WideRims(string device) => Decks.TryGetValue(device, out var type) && type is Xl or PlusXl;

    private static void Connected(string? device, JsonNode? about)
    {
        if (device != null && about?["type"] is JsonValue v && v.TryGetValue<int>(out var type)) Decks[device] = type;
    }

    /// <summary>The Stream Decks that Stream Deck names when it starts the plugin; one that comes later is in deviceDidConnect.</summary>
    private static System.Collections.Concurrent.ConcurrentDictionary<string, int> Started()
    {
        var decks = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        try
        {
            var args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-info");
            if (at >= 0 && at + 1 < args.Length && JsonNode.Parse(args[at + 1])?["devices"] is JsonArray list)
                foreach (var d in list)
                    if ((string?)d?["id"] is { } id && d["type"] is JsonValue v && v.TryGetValue<int>(out var type)) decks[id] = type;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { }
        return decks;
    }

    private static BlockPlace Place(Key me, IEnumerable<Key> all)
    {
        if (!Wants(me.Settings) || me.Row < 0 || me.Column < 0) return BlockPlace.Alone;
        if (Text(me.Settings, "blockAt").Split('@') is [var place, var at, .. var sides] && at == $"{me.Column},{me.Row}"
            && place.Split(',').Select(t => int.TryParse(t, out var n) ? n : -1).ToArray() is [>= 0 and var c, >= 0 and var r, > 0 and var w, > 0 and var h] && c < w && r < h)
            return sides is [var on] ? new(on.Contains('L'), on.Contains('T'), on.Contains('R'), on.Contains('B'), c, r, w, h) : new(c > 0, r > 0, c < w - 1, r < h - 1, c, r, w, h);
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
    private static (float X, float Y, float W, float H) Whole => Now is { Frame: not null, Ink: null } ? (0, 0, Side, Side) : (-Now.Column * Step, -Now.Row * Step, Now.Columns * Step - Gap, Now.Rows * Step - Gap);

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

    /// <summary>The full color on its way from one key to another: <paramref name="away"/> keys further than this one.</summary>
    public static string LitSvg(string own, double part, double away) => part <= 0 || Math.Abs(away) >= 1 ? ""
        : away == 0 ? LitSvg(own, part, false, true)
        : $"<clipPath id='slide'><rect {Box(0, Round)}/></clipPath><g clip-path='url(#slide)'><rect x='{N(away * Step - Gap / 2)}' y='-60' width='{Step}' height='{Side + 120}' fill='{Hex(Now.Tint ?? ColorTranslator.FromHtml(own))}' fill-opacity='{N(Full * part)}'/></g>";

    // ---------- white in the color of the app ----------

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Image, int Ink), string> Inked = new();

    /// <summary>
    /// Every picture on its way to a key: with "ink" in its settings what is white on it gets that color. Green and red stay, for they
    /// tell that something is on or off. True: the key shows something else for a moment (Moment.cs), which ends with this picture, so do not send it.
    /// </summary>
    public static bool Inks(JsonObject message)
    {
        var what = (string?)message["event"];
        if (message.Remove("moment")) return false; // a part of that
        if (what is not ("setImage" or "setFeedback" or "setFeedbackLayout") || (string?)message["context"] is not { } id) return false;
        // A picture for a key of a page that just closed: Stream Deck would forget what was on it, and show it black the next time.
        if (!Keys.TryGetValue(id, out var key)) return what == "setImage" && Left.ContainsKey(id);
        if (Shots != null && message.ContainsKey("again")) try { File.WriteAllText(Path.Combine(Shots, $"{(what == "setImage" ? "" : "dial")}{key.Column},{key.Row}.again"), ""); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // to see how fast it was
        if (message.Remove("again")) return false; // from the last time, with everything on it, or of a plugin that borrowed the dial
        if (what != "setImage")
        {
            LastPicture.KeepDial(id, what == "setFeedbackLayout", message["payload"] as JsonObject);
            if (Shots != null) try { File.WriteAllText(Path.Combine(Shots, $"dial{key.Column},{key.Row}.txt"), ""); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return false;
        }
        if (ColorIn(key.Settings, "ink") is { } ink) Recolor(message, ink);
        LastPicture.Keep(id, (string?)message["payload"]?["image"]);
        if (Shots != null && key.Column >= 0 && (string?)message["payload"]?["image"] is { } picture)
            try { File.WriteAllText(Path.Combine(Shots, $"{key.Column},{key.Row}.txt"), picture); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // only for a look
        return (string?)message["payload"]?["image"] is { Length: > 0 } && Moment.Holds(id);
    }

    /// <summary>To see what is on the keys without looking at them: when this folder is there at the start, the last picture of every key goes in it.</summary>
    private static readonly string? Shots = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanMotion", "shots") is var dir && Directory.Exists(dir) ? dir : null;

    private static void Recolor(JsonObject message, Color ink)
    {
        if (message["payload"] is not JsonObject p || (string?)p["image"] is not { Length: > 30 } image) return;
        if (!Inked.TryGetValue((image, ink.ToArgb()), out var done))
        {
            done = image;
            try { done = Inking(image, ink); } catch (Exception e) when (e is FormatException or ArgumentException) { } // as it was
            if (Inked.Count > 96) Inked.Clear();
            Inked[(image, ink.ToArgb())] = done;
        }
        p["image"] = done;
    }

    private const string PngUrl = "data:image/png;base64,", SvgUrl = "data:image/svg+xml;base64,";

    private static string Inking(string image, Color ink)
    {
        if (image.StartsWith(PngUrl, StringComparison.Ordinal)) { var png = image[PngUrl.Length..]; InkPng(ref png, ink, true); return PngUrl + png; }
        bool coded = image.StartsWith(SvgUrl, StringComparison.Ordinal);
        int comma = image.IndexOf(',');
        if (!coded && !image.StartsWith("data:image/svg+xml", StringComparison.Ordinal)) return image;
        var svg = coded ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(image[(comma + 1)..])) : Uri.UnescapeDataString(image[(comma + 1)..]);
        var full = Hex(Color.FromArgb((int)(ink.R * .8 + 51), (int)(ink.G * .8 + 51), (int)(ink.B * .8 + 51)));
        svg = System.Text.RegularExpressions.Regex.Replace(svg, "(fill|stroke)=(['\"])(#fff|#ffffff|white)\\2", m => $"{m.Groups[1].Value}='{full}'", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        svg = System.Text.RegularExpressions.Regex.Replace(svg, "data:image/png;base64,([A-Za-z0-9+/=]+)", m => { var png = m.Groups[1].Value; InkPng(ref png, ink, false); return PngUrl + png; });
        return SvgUrl + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg));
    }

    /// <summary>In BoldDial.cs; only for a plugin with dials.</summary>
    static partial void DialGone(string id);

    /// <summary>In BlockDraw.cs; a plugin without it has no pictures of points.</summary>
    static partial void InkPng(ref string png, Color ink, bool rim);

    /// <summary>What the rim there draws.</summary>
    public static string RimSvg(string own, double width = 5, double opacity = 1)
    {
        var at = Now;
        if (at.Bare) return "";
        if (at.Thin)
        {
            string Box(double inset, double r)
            {
                double x = at.Left ? -Out : inset, y = at.Top ? -Out : inset, w = (at.Right ? Side + Out : Side - inset) - x, h = (at.Bottom ? Side + Out : Side - inset) - y, a = w - 2 * r, d = h - 2 * r;
                return $"M{N(x + r)} {N(y)}h{N(a)}a{N(r)} {N(r)} 0 0 1 {N(r)} {N(r)}v{N(d)}a{N(r)} {N(r)} 0 0 1 {N(-r)} {N(r)}h{N(-a)}a{N(r)} {N(r)} 0 0 1 {N(-r)} {N(-r)}v{N(-d)}a{N(r)} {N(r)} 0 0 1 {N(r)} {N(-r)}z";
            }
            var outside = Box(0, Round);
            return $"<path fill-rule='evenodd' d='M-99 -99H243V243H-99z{outside}'/>"
                + $"<path fill-rule='evenodd' fill='{((at.Frame ?? at.Tint) is { } color ? Hex(color) : own)}' fill-opacity='{N(at.Joined ? 1 : opacity)}' d='{outside}{Box(Line, Round - Line)}'/>";
        }
        double i = Edge + width / 2, c = Round - 3 - width / 2, l = at.Left ? -Out : i, t = at.Top ? -Out : i, r = at.Right ? Side + Out : Side - i, b = at.Bottom ? Side + Out : Side - i;
        string arc = $"a{N(c)} {N(c)} 0 0 1 ";
        return $"<path fill-rule='evenodd' fill='{((at.Frame ?? at.Tint) is { } tint ? Hex(tint) : own)}' fill-opacity='{N(at.Joined ? 1 : opacity)}' d='M{N(l - i - 1)} {N(t - i - 1)}H{N(r + i + 1)}V{N(b + i + 1)}H{N(l - i - 1)}z"
            + $"M{N(l + c)} {N(t)}H{N(r - c)}{arc}{N(c)} {N(c)}V{N(b - c)}{arc}{N(-c)} {N(c)}H{N(l + c)}{arc}{N(-c)} {N(-c)}V{N(t + c)}{arc}{N(c)} {N(-c)}z'/>";
    }

    private static string Box(float inset, float radius)
    {
        var at = Now;
        float l = at.Left ? -Out : inset, t = at.Top ? -Out : inset, r = at.Right ? Side + Out : Side - inset, b = at.Bottom ? Side + Out : Side - inset;
        return $"x='{N(l)}' y='{N(t)}' width='{N(r - l)}' height='{N(b - t)}' rx='{N(radius)}'";
    }
}
