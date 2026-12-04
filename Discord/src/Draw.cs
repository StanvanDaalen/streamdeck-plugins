using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DiscordControl;

/// <summary>How the dial's screen and the keys look, in the same style as the other plugins (Volume & Launcher's System Volume dial).</summary>
internal static partial class Program
{
    private const string White = "#FFFFFF", Grey = "#8C8C8C", Green = "#23A55A";

    // ---------- the dial ----------

    private static async Task RenderDial(Ctx c)
    {
        string? overlay = null;
        if (c.Overlay != null)
        {
            if (DateTime.UtcNow < c.OverlayUntil) overlay = c.Overlay; else c.Overlay = null;
        }
        bool keys = UsesKeybinds, connected = DiscordRpc.Connected;
        if (Str(c, "show", "person") == "call" && !keys && connected && DiscordRpc.ChannelId != null
            && DateTime.UtcNow >= c.PersonUntil && DateTime.UtcNow >= c.MicUntil)
        {
            await SetLayout(c, "layouts/discord-call.json");
            var canvas = new JsonObject { ["value"] = CallCanvas(c, overlay) };
            var json = canvas.ToJsonString();
            if (c.Sent.GetValueOrDefault("canvas") == json) return;
            c.Sent["canvas"] = json;
            await Send(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject { ["canvas"] = canvas } });
            return;
        }
        await SetLayout(c, "layouts/discord.json");
        var turn = keys ? "none" : DateTime.UtcNow < c.MicUntil ? "input" : Turn(c);
        // Second line: muted or deafened, and the call you are in.
        var self = DiscordRpc.SelfDeaf ? "Deafened" : DiscordRpc.SelfMute ? "Muted" : null;
        var where = DiscordRpc.ChannelName ?? "Not in a call";
        string status = overlay ?? (keys ? "Keybinds" : !connected ? DiscordRpc.Status : self != null ? self + " · " + where : where);

        string icon, name;
        double iconOpacity = 1;
        int? value = null; // percent shown
        int bar = 0;       // 0-100
        bool off = false, speaking = false;
        switch (turn)
        {
            case "call" or "person":
                var person = PersonFor(c);
                if (person == null)
                {
                    icon = Icon("person");
                    name = turn == "call" ? "Nobody in call" : "Choose a person";
                    iconOpacity = 0.4;
                    break;
                }
                bool inCall = DiscordRpc.Member(person.Id) != null;
                icon = Avatars.Get(person.Id, person.Avatar) ?? Icon("person");
                name = person.Name;
                iconOpacity = inCall ? 1 : 0.4;
                speaking = DiscordRpc.Speaking(person.Id);
                // A person's volume goes up to 200%, like in Discord: the bar is full at 200.
                if (inCall) { value = person.Volume; bar = person.Volume / 2; off = person.Muted; }
                if (!inCall && overlay == null && connected) status = "Not in your call";
                break;
            case "output":
                icon = Icon(DiscordRpc.SelfDeaf ? "headphonesOff" : "headphones");
                name = "Discord volume";
                if (connected) { value = DiscordRpc.OutputVolume; bar = DiscordRpc.OutputVolume / 2; off = DiscordRpc.SelfDeaf; }
                break;
            case "input":
                icon = Icon(DiscordRpc.SelfMute || DiscordRpc.SelfDeaf ? "micOff" : "mic");
                name = "Microphone";
                speaking = DiscordRpc.UserId != null && DiscordRpc.Speaking(DiscordRpc.UserId);
                if (connected) { value = DiscordRpc.InputVolume; bar = DiscordRpc.InputVolume; off = DiscordRpc.SelfMute || DiscordRpc.SelfDeaf; }
                break;
            default:
                icon = Icon(DiscordRpc.SelfDeaf ? "headphonesOff" : DiscordRpc.SelfMute ? "micOff" : "mic");
                name = "Discord";
                break;
        }
        if (!connected && !keys) iconOpacity = 0.4;

        var items = new Dictionary<string, JsonObject>
        {
            ["icon"] = new() { ["value"] = icon, ["opacity"] = iconOpacity },
            ["name"] = new() { ["value"] = name, ["color"] = speaking ? TalkColor(c) : White },
            ["status"] = new() { ["value"] = status },
            ["volumeIcon"] = new() { ["value"] = turn == "input" ? Icon(off ? "micOff" : "mic") : VolumeIcon(value ?? 0, off), ["opacity"] = value == null ? 0.4 : 1 },
            ["percent"] = new() { ["value"] = value == null ? "—" : off ? "Mute" : $"{value}%", ["color"] = value != null && !off ? White : Grey },
            ["progress"] = new() { ["value"] = value == null ? 0 : Math.Clamp(bar, 0, 100), ["bar_fill_c"] = speaking ? TalkColor(c) : White, ["opacity"] = off ? 0.3 : value == null ? 0.4 : 0.8 },
        };
        var payload = new JsonObject();
        foreach (var (key, item) in items)
        {
            var json = item.ToJsonString();
            if (c.Sent.GetValueOrDefault(key) == json) continue;
            c.Sent[key] = json;
            payload[key] = item;
        }
        if (payload.Count > 0) await Send(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private static async Task SetLayout(Ctx c, string layout)
    {
        if (c.Layout == layout) return;
        c.Layout = layout;
        c.Sent.Clear();
        await Send(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
    }

    /// <summary>The color around someone who talks: Discord's green by default, or your own.</summary>
    private static string TalkColor(Ctx c) =>
        Str(c, "talkColor", Green) is var s && Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}$") ? s.ToUpperInvariant() : Green;

    /// <summary>Everyone in the call side by side (you first), up to 10, with a ring around who talks.</summary>
    private static string CallCanvas(Ctx c, string? overlay)
    {
        var people = new List<(string Id, string Name, string? Avatar, bool Talking, bool Muted, bool Deaf)>();
        if (DiscordRpc.UserId is { } me)
            people.Add((me, DiscordRpc.UserName ?? "You", DiscordRpc.UserAvatar, DiscordRpc.Speaking(me), DiscordRpc.SelfMute, DiscordRpc.SelfDeaf));
        foreach (var m in DiscordRpc.Members)
            people.Add((m.Id, m.Name, m.Avatar, DiscordRpc.Speaking(m.Id), m.SelfMute || m.Muted, m.SelfDeaf));
        var chosen = Turn(c) is "call" or "person" ? PersonFor(c)?.Id : null;
        int extra = people.Count > 10 ? people.Count - 9 : 0;
        var shown = extra > 0 ? people.Take(9).ToList() : people;
        int slots = shown.Count + (extra > 0 ? 1 : 0);
        int rows = slots <= 5 ? 1 : 2, perRow = (slots + rows - 1) / rows;
        int size = rows == 1 ? Math.Min(52, (192 - (perRow - 1) * 8) / perRow) : 32;
        int gap = rows == 1 ? 8 : 6;
        var ring = ColorTranslator.FromHtml(TalkColor(c));

        using var bmp = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Black);
            var self = DiscordRpc.SelfDeaf ? "Deafened · " : DiscordRpc.SelfMute ? "Muted · " : "";
            var top = overlay ?? self + (DiscordRpc.ChannelName ?? "Call");
            using (var font = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var brush = new SolidBrush(overlay != null ? Color.White : Color.FromArgb(0xB4, 0xB4, 0xB4)))
                g.DrawString(top, font, brush, new RectangleF(6, 3, 188, 18), fmt);

            int areaTop = 24, areaHeight = 76;
            int blockHeight = rows * size + (rows - 1) * gap;
            int y0 = areaTop + (areaHeight - blockHeight) / 2;
            for (int i = 0; i < slots; i++)
            {
                int row = i / perRow, inRow = Math.Min(perRow, slots - row * perRow), col = i % perRow;
                int rowWidth = inRow * size + (inRow - 1) * gap;
                int x = (200 - rowWidth) / 2 + col * (size + gap), y = y0 + row * (size + gap);
                var box = new Rectangle(x, y, size, size);
                if (i >= shown.Count)
                {
                    using var more = new SolidBrush(Color.FromArgb(0x3A, 0x3C, 0x42));
                    g.FillEllipse(more, box);
                    DrawCentered(g, "+" + extra, box, size * 0.38f, Color.White);
                    continue;
                }
                var p = shown[i];
                var url = Avatars.Get(p.Id, p.Avatar);
                if (url != null)
                {
                    using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
                    using var img = Image.FromStream(ms);
                    g.DrawImage(img, box);
                }
                else
                {
                    using var fill = new SolidBrush(Color.FromArgb(0x58, 0x65, 0xF2));
                    g.FillEllipse(fill, box);
                    DrawCentered(g, p.Name.Length > 0 ? p.Name[..1].ToUpperInvariant() : "?", box, size * 0.45f, Color.White);
                }
                if (p.Talking)
                {
                    using var pen = new Pen(ring, size >= 40 ? 3.5f : 3f);
                    g.DrawEllipse(pen, x - 2.5f, y - 2.5f, size + 5, size + 5);
                }
                if (p.Muted || p.Deaf)
                {
                    // A small red dot bottom right: muted or deafened.
                    float d = size * 0.34f;
                    using var black = new SolidBrush(Color.Black);
                    using var red = new SolidBrush(Color.FromArgb(0xF2, 0x3F, 0x43));
                    g.FillEllipse(black, x + size - d + 1 - 2, y + size - d + 1 - 2, d + 4, d + 4);
                    g.FillEllipse(red, x + size - d + 1, y + size - d + 1, d, d);
                }
                if (p.Id == chosen && slots > 1)
                {
                    // The person you set the volume of by turning.
                    using var line = new SolidBrush(Color.White);
                    g.FillRectangle(line, x + size / 4, y + size + (rows == 1 ? 4 : 2), size / 2, 2);
                }
            }
        }
        using var output = new MemoryStream();
        bmp.Save(output, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(output.ToArray());
    }

    private static void DrawCentered(Graphics g, string text, Rectangle box, float size, Color color)
    {
        using var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, box, fmt);
    }

    // ---------- the keys ----------

    /// <summary>A key shows what its click does: bright while on (or while you are in that call), dim while off.</summary>
    private static async Task RenderKey(Ctx c)
    {
        var action = Gesture(c, "singleAction");
        bool keys = UsesKeybinds, connected = DiscordRpc.Connected || keys;
        string name, icon, value = "";
        bool bright = true, strike = false;
        var person = PersonFor(c);
        switch (action)
        {
            case "mute":
                bool muted = DiscordRpc.SelfMute || DiscordRpc.SelfDeaf;
                (name, icon, bright) = keys ? ("Mute", "mic", true) : (muted ? "Muted" : "Mic on", muted ? "micOff" : "mic", !muted);
                break;
            case "deafen":
                (name, icon, bright) = keys ? ("Deafen", "headphones", true)
                    : (DiscordRpc.SelfDeaf ? "Deafened" : "Hearing", DiscordRpc.SelfDeaf ? "headphonesOff" : "headphones", !DiscordRpc.SelfDeaf);
                break;
            case "personmute" or "personreset" or "nextperson":
                name = person?.Name ?? (Turn(c) == "call" ? "Nobody in call" : "Choose a person");
                icon = person?.Muted == true ? "personOff" : "person";
                bright = person != null && !person.Muted && DiscordRpc.Member(person.Id) != null;
                value = person == null || DiscordRpc.Member(person.Id) == null ? "" : person.Muted ? "Muted" : $"{person.Volume}%";
                break;
            case "join":
                var target = Str(c, "voiceChannelId", "");
                bool inIt = target.Length > 0 && DiscordRpc.ChannelId == target;
                name = Str(c, "voiceChannelName", "Choose a call");
                icon = inIt ? "callEnd" : "call";
                bright = inIt;
                value = target.Length == 0 ? "" : inIt ? "Leave" : "Join";
                break;
            case "leave":
                name = DiscordRpc.ChannelName ?? "Not in a call";
                icon = "callEnd";
                bright = DiscordRpc.ChannelId != null;
                value = bright ? "Leave" : "";
                break;
            case "noise" or "echo" or "agc":
                var flag = action switch { "noise" => "noise_suppression", "echo" => "echo_cancellation", _ => "automatic_gain_control" };
                bright = DiscordRpc.Flag(flag);
                strike = !bright;
                name = action switch { "noise" => "Noise filter", "echo" => "Echo filter", _ => "Auto gain" };
                icon = action switch { "noise" => "noise", "echo" => "echo", _ => "tune" };
                value = bright ? "On" : "Off";
                break;
            case "ptt":
                name = DiscordRpc.PushToTalk ? "Push to talk" : "Voice activity";
                icon = "push";
                bright = DiscordRpc.PushToTalk;
                break;
            case "text":
                name = Str(c, "textChannelName", "Choose a channel");
                icon = "hash";
                break;
            default:
                name = "Discord";
                icon = "chat";
                break;
        }
        if (!connected) { bright = false; strike = false; value = "Offline"; }
        var image = icon is "person" or "personOff" && person != null && Avatars.Get(person.Id, person.Avatar) is { } avatar ? avatar : Icon(icon);
        var svg = KeySvg(name, image, bright, strike, value, KeyStyle(c));
        if (svg == c.KeyHash) return;
        c.KeyHash = svg;
        await Send(new JsonObject
        {
            ["event"] = "setImage", ["context"] = c.Id,
            ["payload"] = new JsonObject { ["image"] = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)), ["target"] = 0 },
        });
    }

    /// <summary>"icon" (only the icon, large), "name" (name and icon) or "full" (also the state below).</summary>
    private static string KeyStyle(Ctx c) => Str(c, "keyStyle", "full") is "icon" or "name" ? Str(c, "keyStyle", "full") : "full";

    /// <summary>A key: the name on top, the icon, and a value below; off is dim, with a stroke through the icon when asked.</summary>
    private static string KeySvg(string name, string icon, bool bright, bool strike, string value, string style)
    {
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"144\" height=\"144\" viewBox=\"0 0 144 144\"><rect width=\"144\" height=\"144\" fill=\"#000\"/>");
        var main = bright ? White : "#777777";
        if (style != "full") value = "";
        if (style != "icon") sb.Append(Text(Fit(name, 19, true), 72, 27, 19, main, 600));
        var (size, top) = style == "icon" ? (92, 26) : value.Length > 0 ? (62, 38) : (80, 44);
        sb.Append(InlineIcon(icon, (144 - size) / 2, top, size, bright ? 1 : 0.4));
        if (strike)
            sb.Append($"<path d=\"M{72 - size / 2 - 2} {top - 2}L{72 + size / 2 + 2} {top + size + 2}\" stroke=\"#000\" stroke-width=\"9\" stroke-linecap=\"round\"/>")
              .Append($"<path d=\"M{72 - size / 2 - 2} {top - 2}L{72 + size / 2 + 2} {top + size + 2}\" stroke=\"#777777\" stroke-width=\"4\" stroke-linecap=\"round\"/>");
        if (value.Length > 0) sb.Append(Text(Fit(value, 17, false), 72, 128, 17, bright ? White : Grey, 400));
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string Text(string value, int x, int y, int size, string fill, int weight) =>
        $"<text x=\"{x}\" y=\"{y}\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{size}\" font-weight=\"{weight}\" fill=\"{fill}\">{WebUtility.HtmlEncode(value)}</text>";

    /// <summary>Shortens text with "…" so it fits on a key.</summary>
    private static string Fit(string text, int size, bool bold)
    {
        text = text.Trim();
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        using var font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var fmt = StringFormat.GenericTypographic;
        bool Fits(string s) => g.MeasureString(s, font, int.MaxValue, fmt).Width <= 126;
        if (Fits(text)) return text;
        for (int n = text.Length - 1; n > 0; n--)
            if (Fits(text[..n].TrimEnd() + "…")) return text[..n].TrimEnd() + "…";
        return "…";
    }

    /// <summary>An icon (SVG data URL) or a profile picture (PNG data URL), drawn into a key's SVG.</summary>
    private static string InlineIcon(string dataUrl, int x, int y, int size, double opacity)
    {
        var op = opacity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        if (dataUrl.StartsWith("data:image/png"))
            return $"<image href=\"{dataUrl}\" x=\"{x}\" y=\"{y}\" width=\"{size}\" height=\"{size}\" opacity=\"{op}\"/>";
        try
        {
            var svg = Encoding.UTF8.GetString(Convert.FromBase64String(dataUrl[(dataUrl.IndexOf(',') + 1)..]));
            var box = Regex.Match(svg, "viewBox=\"[\\d.]+ [\\d.]+ (?<w>[\\d.]+) [\\d.]+\"");
            double w = box.Success ? double.Parse(box.Groups["w"].Value, System.Globalization.CultureInfo.InvariantCulture) : 24;
            var inner = Regex.Match(svg, "<svg[^>]*>(?<i>.*)</svg>", RegexOptions.Singleline).Groups["i"].Value;
            var scale = (size / w).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            return $"<g transform=\"translate({x},{y}) scale({scale})\" opacity=\"{op}\">{inner}</g>";
        }
        catch { return ""; }
    }

    // ---------- icons ----------

    private static readonly Dictionary<string, string> IconFiles = new()
    {
        ["mic"] = "mic", ["micOff"] = "mic-off", ["headphones"] = "headphones", ["headphonesOff"] = "headphones-off",
        ["call"] = "call", ["callEnd"] = "call-end", ["noise"] = "noise", ["echo"] = "echo", ["tune"] = "tune",
        ["person"] = "person", ["personOff"] = "person-off", ["hash"] = "hash", ["push"] = "push", ["chat"] = "chat",
        ["volume0"] = "volume-muted", ["volume33"] = "volume33", ["volume66"] = "volume66", ["volume100"] = "volume",
    };
    private static readonly Dictionary<string, string> IconCache = new();

    /// <summary>One of the plugin's white 24px icons, as an SVG data URL.</summary>
    private static string Icon(string name)
    {
        if (IconCache.TryGetValue(name, out var cached)) return cached;
        var path = Path.Combine(AppContext.BaseDirectory, "..", "images", "icons", IconFiles[name] + ".svg");
        var url = "data:image/svg+xml;base64," + Convert.ToBase64String(File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>());
        return IconCache[name] = url;
    }

    private static string VolumeIcon(int level, bool muted) =>
        Icon(muted || level == 0 ? "volume0" : level <= 33 ? "volume33" : level <= 66 ? "volume66" : "volume100");
}

/// <summary>Profile pictures, round, fetched once from Discord's picture server (only the user id is sent) and kept on disk.</summary>
internal static class Avatars
{
    private static readonly string Dir = Path.Combine(Store.Dir, "avatars");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly Dictionary<string, string?> Cache = new();
    private static readonly HashSet<string> Loading = new();

    /// <summary>Raised when a picture arrived, so the dials and keys can show it.</summary>
    public static event Action? Arrived;

    /// <summary>The picture as a PNG data URL, or null while it is still being fetched.</summary>
    public static string? Get(string userId, string? hash)
    {
        if (string.IsNullOrEmpty(hash)) return null;
        var key = userId + "_" + hash;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var known)) return known;
            var file = Path.Combine(Dir, key + ".png");
            if (File.Exists(file)) return Cache[key] = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(file));
            if (!Loading.Add(key)) return null;
        }
        _ = Task.Run(async () =>
        {
            string? url = null;
            try
            {
                var bytes = await Http.GetByteArrayAsync($"https://cdn.discordapp.com/avatars/{userId}/{hash}.png?size=128");
                var round = Round(bytes);
                Directory.CreateDirectory(Dir);
                await File.WriteAllBytesAsync(Path.Combine(Dir, key + ".png"), round);
                url = "data:image/png;base64," + Convert.ToBase64String(round);
            }
            catch (Exception e) { Store.Log("avatar: " + e.Message); }
            lock (Cache) { Cache[key] = url; Loading.Remove(key); }
            if (url != null) Arrived?.Invoke();
        });
        return null;
    }

    private static byte[] Round(byte[] png)
    {
        using var input = new MemoryStream(png);
        using var source = Image.FromStream(input);
        const int size = 96;
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            using var path = new GraphicsPath();
            path.AddEllipse(0, 0, size - 1, size - 1);
            g.SetClip(path);
            g.DrawImage(source, 0, 0, size, size);
        }
        using var output = new MemoryStream();
        bmp.Save(output, ImageFormat.Png);
        return output.ToArray();
    }
}
