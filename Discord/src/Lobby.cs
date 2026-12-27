using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace DiscordControl;

/// <summary>
/// While you are in no call, the dial with everyone in the call helps you into one: all your servers and then their calls
/// ("any"), the calls of one server ("server"), or the calls you selected ("selected", see Switch.cs). Turn to browse, click or tap to open or join,
/// hold or long touch to go back; every call shows who is in it.
/// </summary>
internal static partial class Program
{
    private sealed record LobbyServer(string Id, string Name, string? Icon);
    private sealed record LobbyCall(string Id, string Name, List<DiscordMember> People);

    private static List<LobbyServer>? _servers;
    private static DateTime _serversAt;
    private static readonly ConcurrentDictionary<string, (List<LobbyCall> Calls, DateTime At)> CallsByGuild = new();

    /// <summary>"selected" (the calls and whole servers you chose) or, with nothing chosen, "any" (all your servers, then their calls).</summary>
    private static string JoinMode(Ctx c) => ChosenCalls(c).Count > 0 ? "selected" : "any";

    /// <summary>In no call, with the dial on everyone in the call: the screen helps you into one.</summary>
    private static bool Lobby(Ctx c) => Everyone(c) && !UsesKeybinds && DiscordRpc.Connected && DiscordRpc.ChannelId == null;

    /// <summary>"servers", "calls", "selected" (your calls) or "call" (just one selected call): what the screen shows now.</summary>
    private static string Level(Ctx c) => JoinMode(c) switch
    {
        "any" => c.BrowseGuild == null ? "servers" : "calls",
        _ => SelectedCalls(c).Count > 1 ? "selected" : "call",
    };

    private static string? LobbyGuild(Ctx c) => JoinMode(c) switch
    {
        "any" => c.BrowseGuild,
        "selected" => SelectedCalls(c) is { Count: > 0 } sel ? sel[Math.Clamp(c.BrowseAt, 0, sel.Count - 1)].Guild is { Length: > 0 } g ? g : null : null,
        _ => Str(c, "guildId", "") is { Length: > 0 } g ? g : null,
    };

    private static List<LobbyCall>? CallsOf(string? guild) => guild != null && CallsByGuild.TryGetValue(guild, out var x) ? x.Calls : null;

    private static LobbyServer? ServerOf(string? guild) => guild == null ? null : _servers?.FirstOrDefault(s => s.Id == guild);

    private static int ListCount(Ctx c) => Level(c) switch
    {
        "servers" => _servers?.Count ?? 0,
        "selected" => SelectedCalls(c).Count,
        _ => CallsOf(LobbyGuild(c))?.Count ?? 0,
    };

    /// <summary>In the lobby the dial and the screen open, join and go back; outside it the gestures do what is set.</summary>
    private static string Act(Ctx c, string gesture)
    {
        // In a Hold Dial Stack a hold goes to the next dial.
        if (gesture == "holdAction" && DialStack.StackLink.Stacked(c.Id)) return "none";
        // Discord is not running: a click or tap starts it, nothing else.
        if (Closed(c)) return gesture is "singleAction" or "tapAction" ? "launch" : "none";
        // The switch list is open: click or tap chooses, hold or long touch closes it.
        if (Picking(c))
            return gesture switch
            {
                "singleAction" or "tapAction" => "pick",
                "holdAction" or "touchHoldAction" => "pickclose",
                _ => "none",
            };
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
                var sel = SelectedCalls(c);
                if (sel.Count == 0) { await ShowOverlay(c, "Choose calls in the settings"); return; }
                if (!await DiscordRpc.SelectVoiceChannel(sel[Math.Clamp(c.BrowseAt, 0, sel.Count - 1)].Id)) await Failed(c);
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
        int target = TapTarget(c, x, y, c.BrowseAt);
        // Two calls side by side: a tap joins the call you tap.
        if (c.TileSplit && target >= 0 && target < count) { c.BrowseAt = target; await LobbyOpen(c); return true; }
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
                foreach (var c in Contexts.Values)
                {
                    bool lobby = Lobby(c), picking = Picking(c);
                    if (lobby) wanted.Add((Level(c), LobbyGuild(c)));
                    // Your selected calls, each with who is in it.
                    // (a whole server also for a key, which needs its calls to join the next one).
                    var chosen = ChosenCalls(c);
                    if (picking || lobby && chosen.Count > 0 || chosen.Any(s => s.Id == WholeServer))
                        foreach (var s in chosen.Where(s => s.Guild.Length > 0)) wanted.Add(("selected", s.Guild));
                }
                return Task.CompletedTask;
            });
            // An outlined call key shows the server's picture, also while you are in a call.
            bool logos = false;
            await Locked(() => { logos = DiscordRpc.Connected && _servers == null && Contexts.Values.Any(c => !c.Encoder && KeyStyle(c) == "rim" && ChosenCalls(c).Count > 0); return Task.CompletedTask; });
            if (logos) await RefreshServers();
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
            var guild = LobbyGuild(c);
            var server = ServerOf(guild);
            var logo = server != null ? ServerLogos.Get(server.Id, server.Icon) : null;
            bool backdrop = logo != null && style is "both" or "backdrop", small = logo != null && style is "both" or "logo";
            switch (Level(c))
            {
                case "servers":
                    DrawServers(g, c, overlay);
                    break;
                case "selected":
                    DrawSelected(g, c, overlay);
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
        return Png(c, bmp);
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
        if (servers == null) { CallList(g, c, new(), 0, overlay, "Loading your servers…"); return; }
        c.BrowseAt = Math.Clamp(c.BrowseAt, 0, Math.Max(0, servers.Count - 1));
        var rows = servers.Select(server =>
        {
            int people = CallsOf(server.Id)?.Sum(x => x.People.Count) ?? 0;
            return new ListRow(CleanName(server.Name), box => ServerTile(g, server.Id, server.Name, box), null, people > 0 ? $"{people} in calls" : null);
        }).ToList();
        CallList(g, c, rows, c.BrowseAt, overlay, "No servers");
    }

    private static void DrawCalls(Graphics g, Ctx c, LobbyServer? server, Image? logo, string? overlay)
    {
        var guild = LobbyGuild(c);
        if (guild == null) { CallList(g, c, new(), 0, overlay, "Choose a server in the settings"); return; }
        var calls = CallsOf(guild);
        if (calls == null) { CallList(g, c, new(), 0, overlay, "Loading the calls…"); return; }
        c.BrowseAt = Math.Clamp(c.BrowseAt, 0, Math.Max(0, calls.Count - 1));
        var rows = calls.Select(call => new ListRow(CleanName(call.Name), box => ServerTile(g, guild, server?.Name ?? "", box), call.People, Server: server != null ? CleanName(server.Name) : null, Picture: LogoOf(guild))).ToList();
        CallList(g, c, rows, c.BrowseAt, overlay, "No calls in this server", tiles: true);
    }

    /// <summary>The one selected call, which you are not in yet: one tile with the server's logo, the call's name, who is in it and your empty seat.</summary>
    private static void DrawOneCall(Graphics g, Ctx c, LobbyServer? server, Image? logo, string? overlay)
    {
        var one = SelectedCalls(c).FirstOrDefault();
        var rows = one == null ? new List<ListRow>()
            : new List<ListRow> { new(CallName(one), box => ServerTile(g, one.Guild, one.GuildName, box), PeopleIn(one), Server: CleanName(ServerOf(one.Guild)?.Name ?? one.GuildName), Picture: LogoOf(one.Guild)) };
        CallList(g, c, rows, 0, overlay, ChosenCalls(c).Count > 0 ? "Loading the calls…" : "Choose calls in the settings", tiles: true);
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
