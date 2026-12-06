using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace DiscordControl;

/// <summary>
/// Selected calls: calls you pick yourself, from any of your servers. In no call the dial lists them; in a call the
/// "Switch call" gesture goes to the other one (two calls) or opens a list over the call (three or more), with
/// "Leave call" at the bottom. A key with "Switch call" goes to the next one.
/// </summary>
internal static partial class Program
{
    internal sealed record SelCall(string Guild, string GuildName, string Id, string Name);

    /// <summary>Stands for every call of a server, also calls made later ("Whole server" in Choose calls).</summary>
    private const string WholeServer = "*";

    /// <summary>The calls and whole servers chosen in the settings, in their order; an older dial or key with one linked call keeps that call.</summary>
    private static List<SelCall> ChosenCalls(Ctx c)
    {
        var list = new List<SelCall>();
        if (c.Settings["calls"] is JsonArray calls)
            foreach (var x in calls.OfType<JsonObject>())
            {
                string Get(string k) => x[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
                string id = Get("id"), guild = Get("guild");
                if (id.Length > 0 && list.All(y => y.Id != id || y.Guild != guild))
                    list.Add(new SelCall(guild, Get("guildName"), id, Get("name")));
            }
        if (list.Count == 0 && c.Settings["calls"] == null && Str(c, "voiceChannelId", "") is { Length: > 0 } linked)
            list.Add(new SelCall(Str(c, "guildId", ""), "", linked, Str(c, "voiceChannelName", "Call")));
        return list;
    }

    /// <summary>The calls to switch between, in order: a whole server stands for its calls as Discord has them now.</summary>
    private static List<SelCall> SelectedCalls(Ctx c)
    {
        var list = new List<SelCall>();
        foreach (var x in ChosenCalls(c))
        {
            if (x.Id != WholeServer) { if (list.All(y => y.Id != x.Id)) list.Add(x); continue; }
            foreach (var call in CallsOf(x.Guild) ?? new())
                if (list.All(y => y.Id != call.Id)) list.Add(new SelCall(x.Guild, x.GuildName, call.Id, call.Name));
        }
        return list;
    }

    /// <summary>The call's name as Discord has it now, or as it was saved.</summary>
    private static string CallName(SelCall s) => CleanName(CallsOf(s.Guild)?.FirstOrDefault(x => x.Id == s.Id)?.Name ?? s.Name);

    private static List<DiscordMember> PeopleIn(SelCall s) => CallsOf(s.Guild)?.FirstOrDefault(x => x.Id == s.Id)?.People ?? new();

    /// <summary>Picker open on this dial (it closes by itself a few seconds after the last turn or tap).</summary>
    private static bool Picking(Ctx c) => c.Picking && DateTime.UtcNow < c.PickUntil && CallView(c);

    private static readonly TimeSpan PickTime = TimeSpan.FromSeconds(5);

    private static void KeepPicking(Ctx c)
    {
        c.PickUntil = DateTime.UtcNow + PickTime;
        var until = c.PickUntil;
        _ = Task.Delay(PickTime + TimeSpan.FromMilliseconds(80)).ContinueWith(_ => Locked(() =>
        {
            if (!Contexts.ContainsKey(c.Id) || c.PickUntil != until) return Task.CompletedTask;
            c.Picking = false;
            return Render(c);
        }));
    }

    /// <summary>The "Switch call" gesture.</summary>
    private static async Task SwitchCall(Ctx c)
    {
        if (Lobby(c)) { await LobbyOpen(c); return; }
        var calls = SelectedCalls(c);
        if (calls.Count == 0) { await Say(c, "Choose calls in the settings"); return; }
        var here = DiscordRpc.ChannelId;
        int at = calls.FindIndex(x => x.Id == here);
        var next = calls[(at + 1) % calls.Count];
        if (c.Encoder && CallView(c) && calls.Count(x => x.Id != here) > 1)
        {
            // Three or more: choose on the screen, starting on the call after the one you are in.
            c.Picking = true;
            c.PickAt = calls.IndexOf(next);
            KeepPicking(c);
            foreach (var guild in calls.Select(x => x.Guild).Where(g => g.Length > 0).Distinct())
                if (!CallsByGuild.TryGetValue(guild, out var known) || DateTime.UtcNow - known.At > TimeSpan.FromSeconds(8))
                    _ = Task.Run(() => RefreshCalls(guild));
            await Render(c);
            return;
        }
        if (next.Id == here) { await Say(c, "You are in it"); return; }
        if (!await DiscordRpc.SelectVoiceChannel(next.Id)) await Failed(c);
    }

    /// <summary>Joins the chosen row of the picker, or leaves the call on the last row.</summary>
    private static async Task PickChoose(Ctx c)
    {
        var calls = SelectedCalls(c);
        c.Picking = false;
        int at = Math.Clamp(c.PickAt, 0, calls.Count);
        bool ok = at == calls.Count ? await DiscordRpc.SelectVoiceChannel(null)
            : calls[at].Id == DiscordRpc.ChannelId || await DiscordRpc.SelectVoiceChannel(calls[at].Id);
        if (!ok) await Failed(c);
        await Render(c);
    }

    private static async Task PickClose(Ctx c)
    {
        c.Picking = false;
        await Render(c);
    }

    private static async Task PickTurn(Ctx c, int ticks)
    {
        c.PickAt = Math.Clamp(c.PickAt + ticks, 0, SelectedCalls(c).Count);
        KeepPicking(c);
        await Render(c);
    }

    private static async Task<bool> PickTap(Ctx c, int y)
    {
        if (!Picking(c)) return false;
        int target = y < 47 ? c.PickAt - 1 : y > 77 ? c.PickAt + 1 : c.PickAt;
        if (target == c.PickAt) await PickChoose(c);
        else if (target >= 0 && target <= SelectedCalls(c).Count) { c.PickAt = target; KeepPicking(c); await Render(c); }
        return true;
    }

    // ---------- drawing ----------

    /// <summary>An image in a circle with a smooth edge (a clip would leave it jagged and undo the clip of the tile around it).</summary>
    private static void RoundLogo(Graphics g, Image logo, RectangleF box)
    {
        using var brush = new TextureBrush(logo, WrapMode.Clamp);
        brush.TranslateTransform(box.X, box.Y);
        brush.ScaleTransform(box.Width / logo.Width, box.Height / logo.Height);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillEllipse(brush, box);
        g.SmoothingMode = smoothing;
    }

    /// <summary>A server's logo in a circle, as Discord shows it, or its first letter when it has none (or it is still coming in).</summary>
    private static void ServerTile(Graphics g, string guild, string name, RectangleF box)
    {
        var server = ServerOf(guild);
        var logo = server != null ? ServerLogos.Get(server.Id, server.Icon) : null;
        using var clip = new GraphicsPath();
        clip.AddEllipse(box);
        if (logo != null) { RoundLogo(g, logo, box); return; }
        using var fill = new SolidBrush(Color.FromArgb(0x3A, 0x3C, 0x42));
        g.FillPath(fill, clip);
        var n = server?.Name ?? name;
        DrawCentered(g, n.Length > 0 ? n[..1].ToUpperInvariant() : "#", Rectangle.Round(box), box.Width * 0.5f, Color.White);
    }

    /// <summary>Who is in a call, as small overlapping pictures on the right of a row (or "empty"); returns the width used.</summary>
    private static float PeopleRight(Graphics g, RectangleF r, bool big, List<DiscordMember> people)
    {
        float s = big ? 20 : 12, x = r.Right - 2;
        int shown = Math.Min(people.Count, 3);
        using var sf = new Font("Segoe UI", big ? 11 : 10, FontStyle.Regular, GraphicsUnit.Pixel);
        if (people.Count == 0)
        {
            using var eb = new SolidBrush(Color.FromArgb(0x60, 0x60, 0x60));
            var w = g.MeasureString("empty", sf).Width + 4;
            g.DrawString("empty", sf, eb, r.Right - w, r.Y + (r.Height - 14) / 2);
            return w;
        }
        if (people.Count > shown)
        {
            var more = $"+{people.Count - shown}";
            var w = g.MeasureString(more, sf).Width;
            using var mb = new SolidBrush(big ? Dim : Color.FromArgb(0x60, 0x60, 0x60));
            g.DrawString(more, sf, mb, x - w, r.Y + (r.Height - 14) / 2);
            x -= w + 2;
        }
        for (int k = shown - 1; k >= 0; k--)
        {
            x -= s * 0.72f;
            var m = people[k];
            float ax = x - s * 0.28f, ay = r.Y + (r.Height - s) / 2;
            using (var edge = new SolidBrush(Color.FromArgb(0x2A, 0x2A, 0x2A))) g.FillEllipse(edge, ax - 1.5f, ay - 1.5f, s + 3, s + 3);
            DrawAvatar(g, m.Id, m.Avatar, m.Name, Rectangle.Round(new RectangleF(ax, ay, s, s)));
        }
        return r.Right - x + s * 0.28f + 4;
    }

    /// <summary>One selected call in a list: server logo, call name, and who is in it (or "you're here").</summary>
    private static void SelRow(Graphics g, RectangleF r, bool big, SelCall call, bool here)
    {
        float s = big ? 22 : 13, y = r.Y + (r.Height - s) / 2;
        ServerTile(g, call.Guild, call.GuildName, new RectangleF(r.X, y, s, s));
        float right;
        if (here)
        {
            using var hf = new Font("Segoe UI", big ? 11 : 10, FontStyle.Regular, GraphicsUnit.Pixel);
            using var gb = new SolidBrush(big ? Color.FromArgb(0x23, 0xA5, 0x5A) : Color.FromArgb(0x2E, 0x6B, 0x45));
            right = g.MeasureString("you're here", hf).Width + 4;
            g.DrawString("you're here", hf, gb, r.Right - right, r.Y + (r.Height - 14) / 2);
        }
        else right = PeopleRight(g, r, big, PeopleIn(call));
        using var f = new Font("Segoe UI Semibold", big ? 15 : 11, FontStyle.Regular, GraphicsUnit.Pixel);
        using var b = new SolidBrush(big ? Color.White : Faint);
        using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        float nx = r.X + s + 7;
        g.DrawString(CallName(call), f, b, new RectangleF(nx, r.Y + (r.Height - (big ? 20 : 15)) / 2, r.Right - nx - right - 4, big ? 22 : 16), fmt);
    }

    /// <summary>In no call: your selected calls to turn through.</summary>
    private static void DrawSelected(Graphics g, Ctx c, string? overlay)
    {
        var calls = SelectedCalls(c);
        c.BrowseAt = Math.Clamp(c.BrowseAt, 0, Math.Max(0, calls.Count - 1));
        var rows = calls.Select(s => new ListRow(CallName(s), box => ServerTile(g, s.Guild, s.GuildName, box), PeopleIn(s), Server: CleanName(ServerOf(s.Guild)?.Name ?? s.GuildName), Picture: LogoOf(s.Guild))).ToList();
        CallList(g, c, rows, c.BrowseAt, overlay, ChosenCalls(c).Count > 0 ? "No calls in these servers" : "Choose calls in the settings", tiles: true);
    }

    /// <summary>In a call, after the switch gesture: the selected calls and "Leave call".</summary>
    private static string PickerCanvas(Ctx c, string? overlay)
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
            var calls = SelectedCalls(c);
            var here = DiscordRpc.ChannelId;
            var logo = DiscordRpc.GuildId is { } guild ? ServerLogos.Get(guild, DiscordRpc.GuildIcon) : null;
            LobbyHeader(g, logo, null, overlay ?? "Switch call", true, DiscordRpc.ChannelName is { } name ? "in " + CleanName(name) : null);
            c.PickAt = Math.Clamp(c.PickAt, 0, calls.Count);
            Wheel(g, calls.Count + 1, c.PickAt, (r, i, big) =>
            {
                if (i < calls.Count) { SelRow(g, r, big, calls[i], calls[i].Id == here); return; }
                using var red = new SolidBrush(big ? Color.FromArgb(0xF2, 0x3F, 0x43) : Color.FromArgb(0x90, 0x40, 0x40));
                float s = big ? 18 : 12;
                Phone(g, r.X + 2, r.Y + (r.Height - s) / 2 - 1, s, red);
                using var f = new Font("Segoe UI Semibold", big ? 15 : 11, FontStyle.Regular, GraphicsUnit.Pixel);
                g.DrawString("Leave call", f, red, r.X + s + 10, r.Y + (r.Height - (big ? 20 : 15)) / 2);
            }, "");
        }
        return Png(c, bmp);
    }
}
