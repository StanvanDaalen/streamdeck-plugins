using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace DiscordControl;

/// <summary>
/// While you are in no call, the dial with everyone in the call helps you into one: all your servers and then their calls
/// ("any"), the calls of one server ("server"), or one linked call ("call"). Turn to browse, click or tap to open or join,
/// hold or long touch to go back; every call shows who is in it.
/// </summary>
internal static partial class Program
{
    private sealed record LobbyServer(string Id, string Name, string? Icon);
    private sealed record LobbyCall(string Id, string Name, List<DiscordMember> People);

    private static List<LobbyServer>? _servers;
    private static DateTime _serversAt;
    private static readonly ConcurrentDictionary<string, (List<LobbyCall> Calls, DateTime At)> CallsByGuild = new();

    /// <summary>"any" (all your servers), "server" (one server's calls) or "call" (one linked call).</summary>
    private static string JoinMode(Ctx c)
    {
        var fallback = Str(c, "voiceChannelId", "").Length > 0 ? "call" : "any";
        return Str(c, "join", fallback) is "any" or "server" or "call" ? Str(c, "join", fallback) : fallback;
    }

    /// <summary>In no call, with the dial on everyone in the call: the screen helps you into one.</summary>
    private static bool Lobby(Ctx c) => Everyone(c) && !UsesKeybinds && DiscordRpc.Connected && DiscordRpc.ChannelId == null;

    /// <summary>"servers", "calls" or "call": what the screen shows now.</summary>
    private static string Level(Ctx c) => JoinMode(c) switch
    {
        "any" => c.BrowseGuild == null ? "servers" : "calls",
        "server" => "calls",
        _ => "call",
    };

    private static string? LobbyGuild(Ctx c) => JoinMode(c) == "any" ? c.BrowseGuild : Str(c, "guildId", "") is { Length: > 0 } g ? g : null;

    private static List<LobbyCall>? CallsOf(string? guild) => guild != null && CallsByGuild.TryGetValue(guild, out var x) ? x.Calls : null;

    private static LobbyServer? ServerOf(string? guild) => guild == null ? null : _servers?.FirstOrDefault(s => s.Id == guild);

    private static int ListCount(Ctx c) => Level(c) == "servers" ? _servers?.Count ?? 0 : CallsOf(LobbyGuild(c))?.Count ?? 0;

    /// <summary>In the lobby the dial and the screen open, join and go back; outside it the gestures do what is set.</summary>
    private static string Act(Ctx c, string gesture)
    {
        if (!Lobby(c)) return Gesture(c, gesture);
        bool list = Level(c) != "call", canGoBack = Level(c) == "calls" && JoinMode(c) == "any";
        return gesture switch
        {
            "singleAction" or "tapAction" => "open",
            "holdAction" => canGoBack ? "back" : "none",
            "touchHoldAction" => list ? (canGoBack ? "back" : "none") : "open",
            _ => Gesture(c, gesture),
        };
    }

    /// <summary>Opens the chosen server, or joins the chosen (or linked) call.</summary>
    private static async Task LobbyOpen(Ctx c)
    {
        switch (Level(c))
        {
            case "servers":
                if (_servers is not { Count: > 0 } servers) return;
                var server = servers[Math.Clamp(c.BrowseAt, 0, servers.Count - 1)];
                c.BrowseServerAt = c.BrowseAt;
                c.BrowseGuild = server.Id;
                // Start on the busiest call.
                var calls = CallsOf(server.Id);
                c.BrowseAt = calls == null ? 0 : Math.Max(0, calls.FindIndex(x => x.People.Count == calls.Max(y => y.People.Count)));
                await Render(c);
                _ = Task.Run(() => RefreshCalls(server.Id));
                return;
            case "calls":
                if (CallsOf(LobbyGuild(c)) is not { Count: > 0 } list) { await ShowOverlay(c, LobbyGuild(c) == null ? "Choose a server in the settings" : "No calls here"); return; }
                if (!await DiscordRpc.SelectVoiceChannel(list[Math.Clamp(c.BrowseAt, 0, list.Count - 1)].Id)) await Failed(c);
                return;
            default:
                var linked = Str(c, "voiceChannelId", "");
                if (linked.Length == 0) { await ShowOverlay(c, "Choose a call in the settings"); return; }
                if (!await DiscordRpc.SelectVoiceChannel(linked)) await Failed(c);
                return;
        }
    }

    private static async Task LobbyBack(Ctx c)
    {
        if (Level(c) != "calls" || JoinMode(c) != "any") return;
        c.BrowseGuild = null;
        c.BrowseAt = c.BrowseServerAt;
        await Render(c);
    }

    private static async Task LobbyTurn(Ctx c, int ticks)
    {
        if (Level(c) == "call") return;
        int count = ListCount(c);
        if (count == 0) return;
        c.BrowseAt = Math.Clamp(c.BrowseAt + ticks, 0, count - 1);
        await Render(c);
    }

    /// <summary>A tap on the row above or below moves there; a tap on the chosen row opens or joins it.</summary>
    private static async Task<bool> LobbyTap(Ctx c, int x, int y)
    {
        if (!Lobby(c)) return false;
        if (Level(c) == "call") { await LobbyOpen(c); return true; }
        int count = ListCount(c);
        int target = y < 47 ? c.BrowseAt - 1 : y > 77 ? c.BrowseAt + 1 : c.BrowseAt;
        if (target == c.BrowseAt) await LobbyOpen(c);
        else if (target >= 0 && target < count) { c.BrowseAt = target; await Render(c); }
        return true;
    }

    // ---------- keeping the lists fresh (outside the gate: Discord answers take a moment) ----------

    private static async Task RefreshServers()
    {
        if (await DiscordRpc.ServerList() is not { } list) return;
        _servers = list.Select(s => new LobbyServer(s.Id, s.Name, s.Icon)).ToList();
        _serversAt = DateTime.UtcNow;
        await Locked(RenderAll);
    }

    private static async Task RefreshCalls(string guild)
    {
        if (await DiscordRpc.VoiceCalls(guild) is not { } list) return;
        CallsByGuild[guild] = (list.Select(x => new LobbyCall(x.Id, x.Name, x.People)).ToList(), DateTime.UtcNow);
        await Locked(RenderAll);
    }

    /// <summary>While a dial shows the lobby: the server list every minute, the shown server's calls every 8 seconds, and in the
    /// server list one other server every few seconds, so each shows how many people are in its calls.</summary>
    private static async Task LobbyLoop()
    {
        while (Ws.State == System.Net.WebSockets.WebSocketState.Open)
        {
            await Task.Delay(2500);
            var wanted = new List<(string Level, string? Guild)>();
            await Locked(() =>
            {
                foreach (var c in Contexts.Values.Where(Lobby)) wanted.Add((Level(c), LobbyGuild(c)));
                return Task.CompletedTask;
            });
            if (wanted.Count == 0) continue;
            try
            {
                if (_servers == null || DateTime.UtcNow - _serversAt > TimeSpan.FromMinutes(1)) await RefreshServers();
                foreach (var guild in wanted.Select(w => w.Guild).OfType<string>().Distinct())
                    if (!CallsByGuild.TryGetValue(guild, out var known) || DateTime.UtcNow - known.At > TimeSpan.FromSeconds(8))
                        await RefreshCalls(guild);
                if (wanted.Any(w => w.Level == "servers") && _servers != null)
                {
                    var stale = _servers.Where(s => !CallsByGuild.TryGetValue(s.Id, out var k) || DateTime.UtcNow - k.At > TimeSpan.FromSeconds(45))
                        .Select(s => s.Id).FirstOrDefault();
                    if (stale != null) await RefreshCalls(stale);
                }
            }
            catch (Exception e) { Store.Log("lobby: " + e.Message); }
        }
    }

    // ---------- drawing ----------

    private static string LobbyCanvas(Ctx c, string? overlay)
    {
        using var bmp = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            var style = ServerLogo(c);
            var guild = LobbyGuild(c);
            var server = ServerOf(guild);
            var logo = server != null ? ServerLogos.Get(server.Id, server.Icon) : null;
            bool backdrop = logo != null && style is "both" or "backdrop", small = logo != null && style is "both" or "logo";
            switch (Level(c))
            {
                case "servers":
                    DrawServers(g, c, overlay);
                    break;
                case "calls":
                    if (backdrop) GreyBackdrop(g, logo!);
                    DrawCalls(g, c, server, small ? logo : null, overlay);
                    break;
                default:
                    if (backdrop) GreyBackdrop(g, logo!);
                    DrawOneCall(g, c, server, small ? logo : null, overlay);
                    break;
            }
        }
        using var output = new MemoryStream();
        bmp.Save(output, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(output.ToArray());
    }

    private static readonly Color Light = Color.FromArgb(0xEE, 0xEE, 0xEE), Dim = Color.FromArgb(0x9A, 0x9A, 0x9A), Faint = Color.FromArgb(0x80, 0x80, 0x80);

    /// <summary>The header: a logo (or a glyph), a title, and a small grey note on the right.</summary>
    private static void LobbyHeader(Graphics g, Image? logo, Action<float, float>? glyph, string title, bool titleBright, string? right)
    {
        float x = 12;
        if (logo != null)
        {
            using var clip = RoundRect(12, 10, 18, 18, 5);
            g.SetClip(clip);
            g.DrawImage(logo, 12, 10, 18, 18);
            g.ResetClip();
            x = 35;
        }
        else if (glyph != null) { glyph(13, 12); x = 35; }
        float rightWidth = 0;
        using var rf = new Font("Segoe UI", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        if (right != null)
        {
            rightWidth = g.MeasureString(right, rf).Width;
            using var b = new SolidBrush(Dim);
            g.DrawString(right, rf, b, 188 - rightWidth, 11);
        }
        using var f = new Font("Segoe UI Semibold", 15, FontStyle.Regular, GraphicsUnit.Pixel);
        using var tb = new SolidBrush(titleBright ? Light : Dim);
        using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(title, f, tb, new RectangleF(x, 8.5f, 188 - x - rightWidth - 4, 22), fmt);
    }

    /// <summary>A list like a wheel: the row before (small, dim), the chosen row (large, in a soft band) and the row after.</summary>
    private static void Wheel(Graphics g, int count, int at, Action<RectangleF, int, bool> row, string empty)
    {
        if (count == 0)
        {
            using var b = new SolidBrush(Dim);
            using var f = new Font("Segoe UI", 12, FontStyle.Regular, GraphicsUnit.Pixel);
            using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(empty, f, b, new RectangleF(0, HeaderBottom, 200, 96 - HeaderBottom), fmt);
            return;
        }
        at = Math.Clamp(at, 0, count - 1);
        using (var band = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
        using (var path = RoundRect(6, 48, 182, 29, 9)) g.FillPath(band, path);
        if (at > 0) row(new RectangleF(14, 33, 168, 15), at - 1, false);
        row(new RectangleF(12, 48, 172, 29), at, true);
        if (at < count - 1) row(new RectangleF(14, 78, 168, 15), at + 1, false);
        if (count > 1)
        {
            using var track = new SolidBrush(Color.FromArgb(40, 255, 255, 255));
            g.FillRectangle(track, 192, 34, 2, 58);
            float h = Math.Max(6, 58f / count), y = 34 + (58 - h) * at / (count - 1);
            g.FillRectangle(Brushes.White, 192, y, 2, h);
        }
    }

    private static void DrawServers(Graphics g, Ctx c, string? overlay)
    {
        var servers = _servers;
        using var grey = new SolidBrush(Dim);
        LobbyHeader(g, null, (x, y) => Phone(g, x, y, 12, grey), overlay ?? "Join a call", true,
            servers == null ? null : servers.Count == 1 ? "1 server" : $"{servers.Count} servers");
        if (servers == null) { Wheel(g, 0, 0, (_, _, _) => { }, "Loading your servers…"); return; }
        c.BrowseAt = Math.Clamp(c.BrowseAt, 0, Math.Max(0, servers.Count - 1));
        Wheel(g, servers.Count, c.BrowseAt, (r, i, big) =>
        {
            var server = servers[i];
            float s = big ? 24 : 13, y = r.Y + (r.Height - s) / 2;
            var logo = ServerLogos.Get(server.Id, server.Icon);
            using (var clip = RoundRect(r.X, y, s, s, s * 0.3f))
            {
                if (logo != null) { g.SetClip(clip); g.DrawImage(logo, r.X, y, s, s); g.ResetClip(); }
                else
                {
                    using var fill = new SolidBrush(Color.FromArgb(0x3A, 0x3C, 0x42));
                    g.FillPath(fill, clip);
                    DrawCentered(g, server.Name.Length > 0 ? server.Name[..1].ToUpperInvariant() : "?", Rectangle.Round(new RectangleF(r.X, y, s, s)), s * 0.5f, Color.White);
                }
            }
            int people = CallsOf(server.Id)?.Sum(x => x.People.Count) ?? 0;
            float rightWidth = 0;
            using var sf = new Font("Segoe UI", big ? 11 : 10, FontStyle.Regular, GraphicsUnit.Pixel);
            if (people > 0)
            {
                var t = $"{people} in calls";
                rightWidth = g.MeasureString(t, sf).Width + 10;
                using var b = new SolidBrush(big ? Color.FromArgb(0x23, 0xA5, 0x5A) : Color.FromArgb(0x5A, 0x5A, 0x5A));
                g.FillEllipse(b, r.Right - rightWidth - 1, r.Y + r.Height / 2 - 3, 6, 6);
                g.DrawString(t, sf, b, r.Right - rightWidth + 8, r.Y + (r.Height - 14) / 2);
            }
            using var f = new Font("Segoe UI Semibold", big ? 15 : 11, FontStyle.Regular, GraphicsUnit.Pixel);
            using var nb = new SolidBrush(big ? Color.White : Faint);
            using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            float nx = r.X + s + 7;
            g.DrawString(CleanName(server.Name), f, nb, new RectangleF(nx, r.Y + (r.Height - (big ? 20 : 15)) / 2, r.Right - nx - rightWidth - 4, big ? 22 : 16), fmt);
        }, "No servers");
    }

    private static void DrawCalls(Graphics g, Ctx c, LobbyServer? server, Image? logo, string? overlay)
    {
        var guild = LobbyGuild(c);
        using var grey = new SolidBrush(Dim);
        LobbyHeader(g, logo, null, overlay ?? (server != null ? CleanName(server.Name) : guild == null ? "Choose a server" : "Server"), logo != null,
            JoinMode(c) == "any" ? "‹ hold" : null);
        if (guild == null) { Wheel(g, 0, 0, (_, _, _) => { }, "Choose a server in the settings"); return; }
        var calls = CallsOf(guild);
        if (calls == null) { Wheel(g, 0, 0, (_, _, _) => { }, "Loading the calls…"); return; }
        c.BrowseAt = Math.Clamp(c.BrowseAt, 0, Math.Max(0, calls.Count - 1));
        Wheel(g, calls.Count, c.BrowseAt, (r, i, big) =>
        {
            var call = calls[i];
            using var b = new SolidBrush(big ? Color.White : Faint);
            float sp = big ? 13 : 10;
            Speaker(g, r.X + 1, r.Y + (r.Height - sp) / 2, sp, b);
            // Who is in it: small overlapping pictures on the right, or "empty".
            float s = big ? 20 : 12, x = r.Right - 2;
            int shown = Math.Min(call.People.Count, 3);
            using var sf = new Font("Segoe UI", big ? 11 : 10, FontStyle.Regular, GraphicsUnit.Pixel);
            if (call.People.Count > shown)
            {
                var more = $"+{call.People.Count - shown}";
                var w = g.MeasureString(more, sf).Width;
                using var mb = new SolidBrush(big ? Dim : Color.FromArgb(0x60, 0x60, 0x60));
                g.DrawString(more, sf, mb, x - w, r.Y + (r.Height - 14) / 2);
                x -= w + 2;
            }
            for (int k = shown - 1; k >= 0; k--)
            {
                x -= s * 0.72f;
                var m = call.People[k];
                float ax = x - s * 0.28f, ay = r.Y + (r.Height - s) / 2;
                using (var edge = new SolidBrush(Color.FromArgb(0x2A, 0x2A, 0x2A))) g.FillEllipse(edge, ax - 1.5f, ay - 1.5f, s + 3, s + 3);
                DrawAvatar(g, m.Id, m.Avatar, m.Name, Rectangle.Round(new RectangleF(ax, ay, s, s)));
            }
            float right = r.Right - x + (shown > 0 ? s * 0.28f + 4 : 0);
            if (call.People.Count == 0)
            {
                using var eb = new SolidBrush(Color.FromArgb(0x60, 0x60, 0x60));
                var t = "empty";
                right = g.MeasureString(t, sf).Width + 4;
                g.DrawString(t, sf, eb, r.Right - right, r.Y + (r.Height - 14) / 2);
            }
            using var f = new Font("Segoe UI Semibold", big ? 15 : 11, FontStyle.Regular, GraphicsUnit.Pixel);
            using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            float nx = r.X + (big ? 19 : 15);
            g.DrawString(CleanName(call.Name), f, b, new RectangleF(nx, r.Y + (r.Height - (big ? 20 : 15)) / 2, r.Right - nx - right - 4, big ? 22 : 16), fmt);
        }, "No calls in this server");
    }

    /// <summary>One linked call you are not in yet: the server, the call's name, who is in it and an empty dashed seat for you.</summary>
    private static void DrawOneCall(Graphics g, Ctx c, LobbyServer? server, Image? logo, string? overlay)
    {
        using var dim = new SolidBrush(Dim);
        using var white = new SolidBrush(Light);
        var linked = Str(c, "voiceChannelId", "");
        LobbyHeader(g, logo, null, overlay ?? (server != null ? CleanName(server.Name) : "Discord"), logo != null, null);
        if (linked.Length == 0)
        {
            using var f0 = new Font("Segoe UI", 12, FontStyle.Regular, GraphicsUnit.Pixel);
            using var fmt0 = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("Choose a call in the settings", f0, dim, new RectangleF(0, HeaderBottom, 200, 96 - HeaderBottom), fmt0);
            return;
        }
        var call = CallsOf(LobbyGuild(c))?.FirstOrDefault(x => x.Id == linked);
        var people = call?.People ?? new List<DiscordMember>();
        var name = CleanName(call?.Name ?? Str(c, "voiceChannelName", "Call"));

        Speaker(g, 13, 40, 12, dim);
        using (var f = new Font("Segoe UI Semibold", 16, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            g.DrawString(name, f, white, new RectangleF(29, 35, 159, 22), fmt);

        float s = people.Count is 1 or 2 ? 28 : 22, x = 12, y = s == 28 ? 62 : 65, gap = s == 28 ? 5 : 4;
        using var sf = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
        var hint = call == null ? "Click to join" : people.Count == 0 ? "Nobody here yet · click to join" : "Click to join";
        float hintWidth = g.MeasureString(hint, sf).Width;
        // Fewer pictures (and a +N) until the hint fits next to your seat.
        int shown = Math.Min(people.Count, 3);
        float Width(int n) => 12 + n * (s + gap) + (people.Count > n ? 30 : 0) + s + 7 + hintWidth;
        while (shown > 1 && Width(shown) > 190) shown--;
        for (int k = 0; k < shown; k++)
        {
            var m = people[k];
            DrawAvatar(g, m.Id, m.Avatar, m.Name, Rectangle.Round(new RectangleF(x, y, s, s)));
            x += s + gap;
        }
        if (people.Count > shown)
        {
            var more = $"+{people.Count - shown}";
            float mw = g.MeasureString(more, sf).Width + 8;
            using (var chip = new SolidBrush(Color.FromArgb(60, 255, 255, 255)))
            using (var path = Pill(x, y + s / 2 - 9, mw, 18)) g.FillPath(chip, path);
            g.DrawString(more, sf, white, x + 4, y + s / 2 - 7);
            x += mw + 5;
        }
        // Your seat: a dashed ring with a plus.
        using (var dash = new Pen(Dim, 1.6f) { DashPattern = new[] { 2.5f, 2f } })
            g.DrawEllipse(dash, x + 1, y + 1, s - 2, s - 2);
        using (var plus = new Pen(Color.FromArgb(0xC8, 0xC8, 0xC8), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float q = s * 0.32f;
            g.DrawLine(plus, x + s / 2, y + q, x + s / 2, y + s - q);
            g.DrawLine(plus, x + q, y + s / 2, x + s - q, y + s / 2);
        }
        g.DrawString(hint, sf, dim, x + s + 7, y + s / 2 - 7);
    }

    /// <summary>The server's logo blurred and almost without color: you are outside the call (inside it, the backdrop has color).</summary>
    private static void GreyBackdrop(Graphics g, Image logo)
    {
        using var tiny = new Bitmap(8, 4);
        using (var t = Graphics.FromImage(tiny))
        {
            t.InterpolationMode = InterpolationMode.HighQualityBilinear;
            t.DrawImage(logo, new Rectangle(0, 0, 8, 4), new Rectangle(0, logo.Height / 4, logo.Width, logo.Height / 2), GraphicsUnit.Pixel);
        }
        float k = 0.25f, r = 0.3f * (1 - k), gg = 0.59f * (1 - k), b = 0.11f * (1 - k);
        var matrix = new ColorMatrix(new[]
        {
            new[] { r + k, r, r, 0, 0 }, new[] { gg, gg + k, gg, 0, 0 }, new[] { b, b, b + k, 0, 0 },
            new[] { 0f, 0, 0, 0.3f, 0 }, new[] { 0f, 0, 0, 0, 1 },
        });
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(matrix);
        g.DrawImage(tiny, new Rectangle(-30, -20, 260, 140), 0, 0, 8, 4, GraphicsUnit.Pixel, attributes);
        using var fade = new LinearGradientBrush(new Rectangle(0, 0, 200, 100), Color.FromArgb(60, 0, 0, 0), Color.FromArgb(160, 0, 0, 0), 90f);
        g.FillRectangle(fade, 0, 0, 200, 100);
    }

    /// <summary>A phone handset, for "Join a call".</summary>
    private static void Phone(Graphics g, float x, float y, float d, Brush b)
    {
        using var pen = new Pen(b, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, x, y + d * 0.2f, d, d * 0.9f, 200, 140);
        g.FillEllipse(b, x - 1, y + d * 0.45f, d * 0.32f, d * 0.32f);
        g.FillEllipse(b, x + d * 0.7f, y + d * 0.45f, d * 0.32f, d * 0.32f);
    }
}
