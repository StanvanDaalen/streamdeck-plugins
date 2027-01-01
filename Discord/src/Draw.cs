using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GameVolume;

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
        if (BoldDial.On(c.Id, c.Settings))
        {
            c.Layout = null; c.Sent.Clear(); // for when it gets its own look back
            BoldDial.Show(c.Id, c.Settings, Send, BoldOf(c, overlay));
            return;
        }
        if (Closed(c))
        {
            // Discord is not running: the same "Open Discord" cover as the Spotify and App Volume dials.
            await SetLayout(c, "layouts/discord-call.json");
            var cover = new JsonObject { ["value"] = ClosedCanvas(c) };
            var coverJson = cover.ToJsonString();
            if (c.Sent.GetValueOrDefault("canvas") == coverJson) return;
            c.Sent["canvas"] = coverJson;
            await Send(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject { ["canvas"] = cover } });
            return;
        }
        bool keys = UsesKeybinds, connected = DiscordRpc.Connected;
        bool focus = c.Focus != null && DateTime.UtcNow < c.FocusUntil && connected && !keys;
        if (!focus) c.Focus = null;
        if (focus || (CallView(c) || Lobby(c)) && DateTime.UtcNow >= c.MicUntil)
        {
            await SetLayout(c, "layouts/discord-call.json");
            var canvas = new JsonObject { ["value"] = focus ? FocusCanvas(c, c.Focus!) : Lobby(c) ? LobbyCanvas(c, overlay) : Picking(c) ? PickerCanvas(c, overlay) : CallCanvas(c, overlay) };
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
        var where = DiscordRpc.ChannelName is { } channel ? CleanName(channel) : "Not in a call";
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
                if (person == null && Everyone(c) && DiscordRpc.ChannelId == null)
                {
                    // Not in a call: the linked call, and how to join it.
                    icon = Icon("call");
                    name = Str(c, "voiceChannelName", "") is { Length: > 0 } linked ? CleanName(linked) : "Not in a call";
                    if (overlay == null && connected) status = JoinHint(c);
                    break;
                }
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
                if (connected && DiscordLevel(c) is { } level) { value = level.Value; bar = level.Value * 100 / level.Max; off = level.Off; }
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
            ["bg"] = new() { ["value"] = LayoutBackground(c) },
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

    /// <summary>How the server's logo shows with everyone in the call: "both" (small logo and backdrop), "logo", "backdrop" or "off".</summary>
    private static string ServerLogo(Ctx c) => Str(c, "serverLogo", "both") is "logo" or "backdrop" or "off" ? Str(c, "serverLogo", "both") : "both";

    /// <summary>The color around someone who talks: Discord's green by default, or your own.</summary>
    private static string TalkColor(Ctx c) =>
        Str(c, "talkColor", Green) is var s && Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}$") ? s.ToUpperInvariant() : Green;

    /// <summary>The header sits 12 pixels in from the edges, like the title on the other plugins' dials; content starts below it.</summary>
    private const int HeaderBottom = 34;

    /// <summary>Where each picture sits on the 200x100 screen, below the header: up to 3 people large with their names, 4 or 5 on
    /// one row (the selected one named), 6 to 10 on two rows (the 10th place says "+N" when more are in the call). Everything,
    /// names and selection mark included, stays clear of the color ring: in Panel size that runs 8 pixels higher.</summary>
    private static (List<Rectangle> Boxes, int Rows, bool Names) CallLayout(int people, bool panel)
    {
        int slots = Math.Min(people, 10);
        bool names = slots <= 3;
        int rows = slots <= 5 ? 1 : 2, perRow = Math.Max(1, (slots + rows - 1) / rows);
        int bottom = panel ? 88 : 96, largest = rows == 1 ? (panel ? 33 : 38) : panel ? 22 : 25;
        int gap = names ? 60 - largest : rows == 1 ? 9 : 7;
        int size = names ? largest : Math.Min(largest, ((panel ? 166 : 176) - (perRow - 1) * gap) / perRow);
        // Below the pictures: the name with the selection mark under it, or only the mark.
        int below = rows == 1 ? 20 : 5;
        int block = rows * size + (rows - 1) * 6 + below;
        int y0 = HeaderBottom + Math.Max(0, (bottom - HeaderBottom - block) / 2);
        var boxes = new List<Rectangle>();
        for (int i = 0; i < slots; i++)
        {
            int row = i / perRow, inRow = Math.Min(perRow, slots - row * perRow), col = i % perRow;
            int rowWidth = inRow * size + (inRow - 1) * gap;
            boxes.Add(new Rectangle((200 - rowWidth) / 2 + col * (size + gap), y0 + row * (size + 6), size, size));
        }
        return (boxes, rows, names);
    }

    /// <summary>The person whose picture is at this spot of the screen, if any.</summary>
    private static string? HitPerson(Ctx c, int x, int y)
    {
        if (BoldPeople.Shown.TryGetValue(c.Id, out var shown) && BoldDial.On(c.Id, c.Settings)) return shown.FirstOrDefault(p => x >= p.X - 4 && x <= p.X + p.Size + 4 && y > 30).Id;
        var order = CallOrder();
        var boxes = CallLayout(order.Count, PanelSize(c)).Boxes;
        for (int i = 0; i < boxes.Count; i++)
        {
            if (order.Count > 10 && i == 9) return null; // "+N"
            var b = boxes[i];
            b.Inflate(5, 5);
            if (b.Contains(x, y)) return order[i];
        }
        return null;
    }

    /// <summary>Everyone in the call: a header with the server's logo, the call's name and how many are in it, over a faint blur of
    /// that logo; below, everyone side by side (you first) with a solid ring around who talks, Discord's mute and deafen marks,
    /// and the selected person named or marked.</summary>
    private static string CallCanvas(Ctx c, string? overlay)
    {
        var order = CallOrder();
        var me = DiscordRpc.UserId;
        bool everyone = EveryoneView(c);
        var selected = everyone ? null : Selected(c);
        var (boxes, rows, names) = CallLayout(order.Count, PanelSize(c));
        int extra = order.Count > 10 ? order.Count - 9 : 0;
        var ring = ColorTranslator.FromHtml(TalkColor(c));
        var logo = DiscordRpc.GuildId is { } guild ? ServerLogos.Get(guild, DiscordRpc.GuildIcon) : null;

        // The header: the call's name; while you pick someone, briefly their name.
        string top = overlay ?? CleanName(DiscordRpc.ChannelName ?? "Call");

        using var bmp = new Bitmap(200 * CanvasScale, 100 * CanvasScale, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.ScaleTransform(CanvasScale, CanvasScale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            var style = ServerLogo(c);
            if (logo != null && style is "both" or "backdrop") Backdrop(g, logo);
            bool smallLogo = logo != null && style is "both" or "logo";

            using (var grey = new SolidBrush(Color.FromArgb(0x9A, 0x9A, 0x9A)))
            using (var white = new SolidBrush(Color.FromArgb(0xEE, 0xEE, 0xEE)))
            {
                if (smallLogo)
                {
                    using var clip = RoundRect(12, 10, 18, 18, 5);
                    g.SetClip(clip);
                    g.DrawImage(logo!, 12, 10, 18, 18);
                    g.ResetClip();
                }
                else Speaker(g, 13, 12.5f, 13, grey);

                // How many are in the call, in a small chip on the right.
                // With Everyone it is how loud you hear them all.
                var count = !everyone ? order.Count.ToString() : DiscordLevel(c) is { } all ? all.Off ? "Mute" : all.Value + "%" : "—";
                using var countFont = new Font("Segoe UI Semibold", 12, FontStyle.Regular, GraphicsUnit.Pixel);
                float countWidth = g.MeasureString(count, countFont).Width, chipWidth = countWidth + (everyone ? 8 : 21), chipX = 188 - chipWidth;
                using (var chip = new SolidBrush(Color.FromArgb(38, 255, 255, 255)))
                using (var path = Pill(chipX, 10.5f, chipWidth, 17)) g.FillPath(chip, path);
                if (!everyone) PersonGlyph(g, chipX + 6, 14, 10, grey);
                g.DrawString(count, countFont, white, chipX + (everyone ? 4 : 16), 11);

                using var font = new Font("Segoe UI Semibold", 15, FontStyle.Regular, GraphicsUnit.Pixel);
                using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(top, font, white, new RectangleF(35, 8.5f, chipX - 39, 22), fmt);
            }

            for (int i = 0; i < boxes.Count; i++)
            {
                var box = boxes[i];
                int size = box.Width;
                if (extra > 0 && i == 9)
                {
                    using var more = new SolidBrush(Color.FromArgb(0x3A, 0x3C, 0x42));
                    g.FillEllipse(more, box);
                    DrawCentered(g, "+" + extra, box, size * 0.36f, Color.White);
                    continue;
                }
                var id = order[i];
                bool isMe = id == me;
                var m = DiscordRpc.Member(id);
                string name = isMe ? DiscordRpc.UserName ?? "You" : m?.Name ?? "?";
                string? avatar = isMe ? DiscordRpc.UserAvatar : m?.Avatar;
                bool deaf = isMe ? DiscordRpc.SelfDeaf : m?.SelfDeaf == true;
                bool muted = isMe ? DiscordRpc.SelfMute : m?.SelfMute == true;
                bool mutedByMe = !isMe && m?.Muted == true;
                bool talking = (DiscordRpc.Speaking(id) || id == _previewTalker) && !mutedByMe;

                DrawAvatar(g, id, avatar, name, box);
                if (mutedByMe)
                {
                    // Muted for you: the picture goes dark.
                    using var shade = new SolidBrush(Color.FromArgb(150, 0, 0, 0));
                    g.FillEllipse(shade, box);
                }
                if (talking)
                {
                    // Like Discord: one solid line, no glow, with a thin dark gap between it and the picture.
                    using var gap = new Pen(Color.FromArgb(0x14, 0x14, 0x14), 1.5f);
                    g.DrawEllipse(gap, box.X - 0.25f, box.Y - 0.25f, size + 0.5f, size + 0.5f);
                    using var pen = new Pen(ring, 2);
                    g.DrawEllipse(pen, box.X - 2, box.Y - 2, size + 4, size + 4);
                }
                // Discord's marks bottom right: deafened (headphones), muted (microphone) or muted by you (speaker).
                // Like Discord: muted by you (a grey microphone with a small "blocked" sign) comes first, then deafened, then muted, in red.
                var mark = mutedByMe ? "local" : deaf ? "deaf" : muted ? "mute" : null;
                if (mark != null) DrawMark(g, mark, box);

                bool isSelected = id == selected && order.Count > 1;
                if (names || rows == 1 && (isSelected || everyone))
                {
                    // Names below: everyone's in a small call, otherwise only the selected person's.
                    using var nameFont = new Font(isSelected ? "Segoe UI Semibold" : "Segoe UI", everyone && !names ? 10 : 11, FontStyle.Regular, GraphicsUnit.Pixel);
                    using var nameBrush = new SolidBrush(isSelected ? Color.White : Color.FromArgb(0x9A, 0x9A, 0x9A));
                    using var fmt = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                    float width = names ? 58 : everyone ? size + 11 : size + 16;
                    g.DrawString(isMe ? "You" : CleanName(name), nameFont, nameBrush, new RectangleF(box.X + size / 2f - width / 2, box.Bottom + 2, width, 16), fmt);
                    if (isSelected && names)
                    {
                        using var pill = Pill(box.X + size * 0.3f, box.Bottom + 17.5f, size * 0.4f, 2);
                        g.FillPath(Brushes.White, pill);
                    }
                }
                else if (isSelected)
                {
                    using var pill = Pill(box.X + size * 0.28f, box.Bottom + 3, size * 0.44f, 2);
                    g.FillPath(Brushes.White, pill);
                }
            }
        }
        return Png(c, bmp);
    }

    /// <summary>The server's logo, very blurred and faint behind everything, darker towards the bottom.</summary>
    private static void Backdrop(Graphics g, Image logo)
    {
        using var tiny = new Bitmap(8, 4);
        using (var t = Graphics.FromImage(tiny))
        {
            t.InterpolationMode = InterpolationMode.HighQualityBilinear;
            t.DrawImage(logo, new Rectangle(0, 0, 8, 4), new Rectangle(0, logo.Height / 4, logo.Width, logo.Height / 2), GraphicsUnit.Pixel);
        }
        using var faint = new ImageAttributes();
        faint.SetColorMatrix(new ColorMatrix { Matrix33 = 0.38f });
        g.DrawImage(tiny, new Rectangle(-30, -20, 260, 140), 0, 0, 8, 4, GraphicsUnit.Pixel, faint);
        using var fade = new LinearGradientBrush(new Rectangle(0, 0, 200, 100), Color.FromArgb(40, 0, 0, 0), Color.FromArgb(150, 0, 0, 0), 90f);
        g.FillRectangle(fade, 0, 0, 200, 100);
    }

    private static void Speaker(Graphics g, float x, float y, float d, Brush b)
    {
        g.FillPolygon(b, new[] { new PointF(x, y + d * 0.35f), new PointF(x + d * 0.3f, y + d * 0.35f), new PointF(x + d * 0.62f, y + d * 0.05f),
            new PointF(x + d * 0.62f, y + d * 0.95f), new PointF(x + d * 0.3f, y + d * 0.65f), new PointF(x, y + d * 0.65f) });
        using var pen = new Pen(b, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, x + d * 0.45f, y + d * 0.22f, d * 0.5f, d * 0.56f, -50, 100);
    }

    private static void PersonGlyph(Graphics g, float x, float y, float d, Brush b)
    {
        g.FillEllipse(b, x + d * 0.28f, y, d * 0.44f, d * 0.44f);
        g.FillPie(b, x, y + d * 0.5f, d, d, 180, 180);
    }

    /// <summary>A profile picture, or the first letter on Discord's blurple when there is none.</summary>
    private static void DrawAvatar(Graphics g, string id, string? avatar, string name, Rectangle box)
    {
        var url = Avatars.Get(id, avatar);
        if (url != null)
        {
            using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            using var img = Image.FromStream(ms);
            g.DrawImage(img, box);
            return;
        }
        using var fill = new SolidBrush(Color.FromArgb(0x58, 0x65, 0xF2));
        g.FillEllipse(fill, box);
        DrawCentered(g, name.Length > 0 ? name[..1].ToUpperInvariant() : "?", box, box.Width * 0.45f, Color.White);
    }

    private static GraphicsPath Pill(float x, float y, float w, float h)
    {
        var path = new GraphicsPath();
        path.AddArc(x, y, h, h, 90, 180);
        path.AddArc(x + w - h, y, h, h, 270, 180);
        path.CloseFigure();
        return path;
    }

    /// <summary>While you turn: who you set (a person, you, or all of Discord) large on the left inside a volume ring that starts
    /// and ends at the bottom, and on the right their name, the percentage and what it is.</summary>
    private static string FocusCanvas(Ctx c, string id)
    {
        string name, caption;
        int value, max;
        bool off;
        string? avatar = null;
        if (id == AllOfDiscord)
        {
            var level = DiscordLevel(c) ?? (0, 100, true);
            (name, caption, value, max, off) = ("Discord", "All of Discord", level.Value, level.Max, level.Off);
        }
        else if (IsMe(id))
        {
            (name, caption, value, max, off) = (DiscordRpc.UserName ?? "You", "Mic", DiscordRpc.InputVolume, 100, DiscordRpc.SelfMute || DiscordRpc.SelfDeaf);
            avatar = DiscordRpc.UserAvatar;
        }
        else
        {
            var m = DiscordRpc.Member(id);
            (name, caption, value, max, off) = (m?.Name ?? "Someone", "Volume", m?.Volume ?? 100, 200, m?.Muted == true);
            avatar = m?.Avatar;
        }
        name = CleanName(name);

        using var bmp = new Bitmap(200 * CanvasScale, 100 * CanvasScale, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.ScaleTransform(CanvasScale, CanvasScale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            const float cx = 50, cy = 50, r = 40, w = 6;
            var inner = new Rectangle((int)(cx - r + w + 3), (int)(cy - r + w + 3), (int)(2 * (r - w - 3)), (int)(2 * (r - w - 3)));
            if (id == AllOfDiscord)
            {
                using var disc = new SolidBrush(Color.FromArgb(0x31, 0x33, 0x38));
                g.FillEllipse(disc, inner);
                DrawHeadphones(g, inner, Color.White);
            }
            else DrawAvatar(g, id, avatar, name, inner);
            if (off)
            {
                using var shade = new SolidBrush(Color.FromArgb(140, 0, 0, 0));
                g.FillEllipse(shade, inner);
            }

            // The ring: a faint track and the level from the bottom clockwise in your speaking color.
            var accent = off ? Color.FromArgb(0xF2, 0x3F, 0x43) : ColorTranslator.FromHtml(TalkColor(c));
            // A small gap at the bottom where 0% and the maximum meet; the level starts flat at the gap and its round end
            // never reaches past the other side of it.
            const float gap = 6f, start = 90 + gap / 2, room = 360 - gap;
            float cap = (float)(w / 2 / r * 180 / Math.PI);
            using (var track = new Pen(Color.FromArgb(46, 255, 255, 255), w))
                g.DrawArc(track, cx - r, cy - r, 2 * r, 2 * r, start, room);
            float sweep = room * Math.Clamp(value, 0, max) / max;
            if (sweep > 0.5f)
            {
                bool full = value >= max;
                using var arc = new Pen(accent, w) { StartCap = LineCap.Flat, EndCap = full ? LineCap.Flat : LineCap.Round };
                g.DrawArc(arc, cx - r, cy - r, 2 * r, 2 * r, start, full ? room : Math.Min(sweep, room - cap));
            }

            // Right: name, a large percentage (or Muted), and what it is.
            var left = 104f;
            using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            using (var font = new Font("Segoe UI Semibold", 14, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(Color.White))
                g.DrawString(name, font, brush, new RectangleF(left, 14, 200 - left - 4, 20), fmt);
            if (off)
            {
                using var font = new Font("Segoe UI Semibold", 22, FontStyle.Regular, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(accent);
                g.DrawString(id == AllOfDiscord ? "Deafened" : "Muted", font, brush, new RectangleF(left - 2, 35, 200 - left, 32), fmt);
            }
            else
            {
                using var big = new Font("Segoe UI Semibold", 30, FontStyle.Regular, GraphicsUnit.Pixel);
                using var small = new Font("Segoe UI Semibold", 15, FontStyle.Regular, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(Color.White);
                using var tight = StringFormat.GenericTypographic;
                var number = value.ToString();
                g.DrawString(number, big, brush, left - 1, 31, tight);
                var width = g.MeasureString(number, big, int.MaxValue, tight).Width;
                g.DrawString("%", small, brush, left + width + 1, 44, tight);
            }
            using (var font = new Font("Segoe UI", 12, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(Color.FromArgb(0x9A, 0x9A, 0x9A)))
            {
                // Your own microphone: a small microphone before "Mic".
                float textLeft = left;
                if (IsMe(id)) { MicGlyph(g, left, 72, 13, brush); textLeft += 13; }
                g.DrawString(caption, font, brush, new RectangleF(textLeft, 70, 200 - textLeft - 4, 18), fmt);
            }
        }
        return Png(c, bmp);
    }

    /// <summary>A small microphone: a capsule, the stand around it and its foot.</summary>
    private static void MicGlyph(Graphics g, float x, float y, float d, Brush b)
    {
        float P(float f) => f * d;
        using (var capsule = RoundRect(x + P(0.36f), y + P(0.04f), P(0.28f), P(0.52f), P(0.14f))) g.FillPath(b, capsule);
        using var pen = new Pen(b, Math.Max(1.3f, d * 0.1f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, x + P(0.22f), y + P(0.20f), P(0.56f), P(0.52f), 0, 180);
        g.DrawLine(pen, x + P(0.5f), y + P(0.72f), x + P(0.5f), y + P(0.92f));
    }

    /// <summary>Headphones, for all of Discord.</summary>
    private static void DrawHeadphones(Graphics g, Rectangle box, Color color)
    {
        float d = box.Width, x = box.X, y = box.Y;
        float P(float f) => f * d;
        using var pen = new Pen(color, Math.Max(2f, d * 0.07f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var brush = new SolidBrush(color);
        g.DrawArc(pen, x + P(0.25f), y + P(0.24f), P(0.50f), P(0.50f), 180, 180);
        g.DrawLine(pen, x + P(0.25f), y + P(0.49f), x + P(0.25f), y + P(0.60f));
        g.DrawLine(pen, x + P(0.75f), y + P(0.49f), x + P(0.75f), y + P(0.60f));
        g.FillPath(brush, RoundRect(x + P(0.21f), y + P(0.50f), P(0.15f), P(0.24f), P(0.05f)));
        g.FillPath(brush, RoundRect(x + P(0.64f), y + P(0.50f), P(0.15f), P(0.24f), P(0.05f)));
    }

    private static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
    {
        var path = new GraphicsPath();
        float d = r * 2;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Discord's marks at the bottom right of a picture: muted (red slashed microphone), deafened (red slashed headphones)
    /// or muted by you (grey microphone with a small "blocked" sign), on a dark disc. The shapes are the plugin's own Discord-style
    /// icons (mic.svg, headphones.svg) on a 24-unit grid, drawn four times larger and scaled down so they stay clean.</summary>
    private static void DrawMark(Graphics g, string mark, Rectangle box)
    {
        float d = Math.Max(16, box.Width * 0.46f);
        float x = box.Right - d + 3, y = box.Bottom - d + 3;
        const int k = 4;
        int n = (int)Math.Ceiling((d + 2) * k);
        using var big = new Bitmap(n, n, PixelFormat.Format32bppArgb);
        using (var b = Graphics.FromImage(big))
        {
            b.SmoothingMode = SmoothingMode.AntiAlias;
            b.Clear(Color.Transparent);
            float D = d * k, o = k;
            var disc = Color.FromArgb(0x1E, 0x1F, 0x22);
            using (var bg = new SolidBrush(disc)) b.FillEllipse(bg, 0, 0, D + 2 * o, D + 2 * o);
            var color = mark == "local" ? Color.FromArgb(0xB5, 0xBA, 0xC1) : Color.FromArgb(0xF2, 0x3F, 0x43);
            // The icon fills 62% of the disc, centered; u is one unit of the 24-unit icon grid.
            float u = D * 0.62f / 24, ox = o + D * 0.19f, oy = o + D * 0.19f;
            DiscordGlyph(b, mark == "deaf" ? "headphones" : "mic", ox, oy, u, color);
            if (mark == "local")
            {
                // The "blocked" sign at the top right, cut free from the microphone.
                float bx = ox + 13 * u, by = oy - 1 * u, bd = 11 * u, line = 1.8f * u;
                using (var cut = new SolidBrush(disc)) b.FillEllipse(cut, bx - 2 * u, by - 2 * u, bd + 4 * u, bd + 4 * u);
                using var thin = new Pen(color, line) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                b.DrawEllipse(thin, bx + line / 2, by + line / 2, bd - line, bd - line);
                float m = bd * 0.3f;
                b.DrawLine(thin, bx + m, by + m, bx + bd - m, by + bd - m);
            }
            else
            {
                // The slash, with a gap in the disc's color on each side, like Discord.
                float x1 = ox + 2 * u, y1 = oy + 2 * u, x2 = ox + 22 * u, y2 = oy + 22 * u;
                using (var gap = new Pen(disc, 6 * u) { StartCap = LineCap.Round, EndCap = LineCap.Round }) b.DrawLine(gap, x1, y1, x2, y2);
                using (var pen = new Pen(color, 2.2f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round }) b.DrawLine(pen, x1, y1, x2, y2);
            }
        }
        var mode = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(big, x - 1, y - 1, d + 2, d + 2);
        g.InterpolationMode = mode;
    }

    /// <summary>The same microphone and headphones as mic.svg and headphones.svg, on a 24-unit grid starting at (ox, oy).</summary>
    private static void DiscordGlyph(Graphics b, string kind, float ox, float oy, float u, Color color)
    {
        float X(float v) => ox + v * u;
        float Y(float v) => oy + v * u;
        using var brush = new SolidBrush(color);
        using var pen = new Pen(color, 2f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (kind == "headphones")
        {
            // A band over the top and two ear cups.
            b.DrawArc(pen, X(4), Y(4), 16 * u, 16 * u, 180, 180);
            b.DrawLine(pen, X(4), Y(12), X(4), Y(14));
            b.DrawLine(pen, X(20), Y(12), X(20), Y(14));
            using (var l = RoundRect(X(3), Y(12), 5.5f * u, 9 * u, 2 * u)) b.FillPath(brush, l);
            using (var r = RoundRect(X(15.5f), Y(12), 5.5f * u, 9 * u, 2 * u)) b.FillPath(brush, r);
            return;
        }
        // A capsule, the curved holder below it, a stem and a foot.
        using (var capsule = RoundRect(X(8), Y(2), 8 * u, 13 * u, 4 * u)) b.FillPath(brush, capsule);
        b.DrawArc(pen, X(5), Y(3.5f), 14 * u, 14 * u, 0, 180);
        b.DrawLine(pen, X(12), Y(17.5f), X(12), Y(21));
        b.DrawLine(pen, X(8), Y(21), X(16), Y(21));
    }

    /// <summary>"Double-click to join", after the gesture that joins the linked call.</summary>
    private static string JoinHint(Ctx c)
    {
        if (ChosenCalls(c).Count == 0) return "Not in a call";
        var names = new[] { ("singleAction", "Click"), ("doubleAction", "Double-click"), ("tripleAction", "Triple-click"), ("holdAction", "Hold"), ("tapAction", "Tap"), ("doubleTapAction", "Double tap"), ("touchHoldAction", "Long touch") };
        foreach (var (g, label) in names)
            if (Gesture(c, g) == "join") return label + " to join";
        return "Not in this call";
    }

    /// <summary>The selected person and their volume, as shown for a moment on top.</summary>
    private static string SelectedLabel(Ctx c)
    {
        var id = Selected(c);
        if (id == null) return "Nobody in your call";
        if (IsMe(id)) return "You";
        return DiscordRpc.Member(id) is { } m ? CleanName(m.Name) : "Someone";
    }

    /// <summary>A channel or person's name without emoji and without the brackets or separators left around them: "【🎮】 Gaming |" → "Gaming".</summary>
    private static string CleanName(string name)
    {
        var sb = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(rune);
            bool emoji = rune.Value >= 0x1F000 || rune.Value is >= 0x2600 and <= 0x27BF or >= 0x2B00 and <= 0x2BFF or >= 0x2190 and <= 0x21FF
                || rune.Value is 0x200D or 0xFE0F or 0xFE0E or 0x20E3 || cat is System.Globalization.UnicodeCategory.OtherSymbol;
            sb.Append(emoji ? " " : rune.ToString());
        }
        var s = sb.ToString();
        // Brackets that only held an emoji (or nothing), then separators left at the start or end.
        string before;
        do
        {
            before = s;
            s = Regex.Replace(s, @"[\(\[\{【「『〔〖⟨<]\s*[\p{P}\p{S}\s]*\s*[\)\]\}】」』〕〗⟩>]", " ");
        } while (s != before);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        s = Regex.Replace(s, @"^[\s\-|·・•┃│:~_=+*.,]+|[\s\-|·・•┃│:~_=+*.,]+$", "").Trim();
        return s.Length > 0 ? s : name.Trim();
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
        if (IsSound(c)) { await RenderSound(c); return; }
        if (FaceOf(c) is { } face) { await RenderFace(c, face); return; }
        c.Face = null;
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
                // The call you are in (of your chosen calls), or the first one.
                var chosen = SelectedCalls(c);
                var inOne = chosen.FirstOrDefault(x => x.Id == DiscordRpc.ChannelId);
                bool inIt = inOne != null;
                var shown = inOne ?? chosen.FirstOrDefault();
                name = shown != null ? CallName(shown) : ChosenCalls(c).Count > 0 ? "No calls" : "Choose calls";
                icon = inIt && chosen.Count == 1 ? "callEnd" : "call";
                bright = inIt;
                value = chosen.Count == 0 ? "" : !inIt ? "Join" : chosen.Count == 1 ? "Leave" : "Next";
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
        var image = icon is "person" or "personOff" && person != null && Avatars.Get(person.Id, person.Avatar) is { } avatar ? avatar
            : icon == "chat" ? Brand.Url(KeyStyle(c) == "color" ? Ink(ColorTranslator.FromHtml(KeyColor(c))) : Color.White) ?? Icon(icon) : Icon(icon);
        var style = KeyStyle(c);
        // On: you are in this call, or this voice option is on. Muted: someone you muted for yourself.
        bool personMuted = icon == "personOff" && connected, on = connected && (action is "personmute" or "personreset" or "nextperson" ? personMuted : action is "join" or "noise" or "echo" or "agc" or "ptt" && bright);
        var svg = style is "rim" or "color"
            ? TileSvg(style, KeyColor(c), name, image, action is "personmute" or "personreset" or "nextperson" or "join" or "leave" or "text", bright, strike, on, personMuted)
            : KeySvg(name, image, bright, strike, value, style);
        if (svg == c.KeyHash) return;
        c.KeyHash = svg;
        await Send(new JsonObject
        {
            ["event"] = "setImage", ["context"] = c.Id,
            ["payload"] = new JsonObject { ["image"] = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)), ["target"] = 0 },
        });
    }

    /// <summary>"rim" (outlined), "icon" (only the icon, large), "name" (name and icon) or "full" (also the state below) or "color" (your own background).</summary>
    private static string KeyStyle(Ctx c)
    {
        var style = Str(c, "keyStyle", "rim");
        return style is "rim" or "icon" or "name" or "color" ? style : "full";
    }

    /// <summary>A key: the name on top, the icon, and a value below; off is dim, with a stroke through the icon when asked.</summary>
    private static string KeySvg(string name, string icon, bool bright, bool strike, string value, string style)
    {
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"144\" height=\"144\" viewBox=\"0 0 144 144\">");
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
    private static string Fit(string text, int size, bool bold, int width = 126)
    {
        text = text.Trim();
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        using var font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var fmt = StringFormat.GenericTypographic;
        bool Fits(string s) => g.MeasureString(s, font, int.MaxValue, fmt).Width <= width;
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
    public static void RaiseArrived() => Arrived?.Invoke();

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

/// <summary>Server logos, fetched once from Discord's picture server and kept on disk.</summary>
internal static class ServerLogos
{
    private static readonly string Dir = Path.Combine(Store.Dir, "servers");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly Dictionary<string, Image?> Cache = new();
    private static readonly HashSet<string> Loading = new();

    /// <summary>The logo, or null when the server has none or it is still being fetched (Avatars.Arrived fires when it is in).</summary>
    public static Image? Get(string guildId, string? url)
    {
        if (string.IsNullOrEmpty(url) || !url.StartsWith("https://cdn.discordapp.com/")) return null;
        var key = guildId + "_" + Path.GetFileNameWithoutExtension(new Uri(url).AbsolutePath);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var known)) return known;
            var file = Path.Combine(Dir, key + ".png");
            if (File.Exists(file)) { try { return Cache[key] = new Bitmap(new MemoryStream(File.ReadAllBytes(file))); } catch { } }
            if (!Loading.Add(key)) return null;
        }
        _ = Task.Run(async () =>
        {
            Image? image = null;
            try
            {
                var address = url.Split('?')[0];
                if (address.EndsWith(".webp") || address.EndsWith(".gif")) address = Path.ChangeExtension(address, ".png");
                var bytes = await Http.GetByteArrayAsync(address + "?size=128");
                image = new Bitmap(new MemoryStream(bytes));
                Directory.CreateDirectory(Dir);
                image.Save(Path.Combine(Dir, key + ".png"), ImageFormat.Png);
            }
            catch (Exception e) { Store.Log("server logo: " + e.Message); }
            lock (Cache) { Cache[key] = image; Loading.Remove(key); }
            if (image != null) Avatars.RaiseArrived();
        });
        return null;
    }
}

