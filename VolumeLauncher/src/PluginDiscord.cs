using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// The Discord dial and the Discord key. Logged in through Discord's own link they mute and deafen you, join and leave
/// calls, set the volume of one person, of everyone or of your microphone, and turn noise suppression and other voice
/// options on and off; every gesture is your choice. With keybinds instead, only mute and deafen work.
/// </summary>
internal sealed partial class Plugin
{
    private const string DiscordAction = "com.stan.gamevolume.discord";
    private const string DiscordGreen = "#23A55A";

    /// <summary>The Discord keys: each starts with its own click (and hold), and every gesture can be changed.</summary>
    private static readonly Dictionary<string, (string Single, string Double, string Hold)> DiscordKeyDefaults = new()
    {
        ["com.stan.gamevolume.discordmute"] = ("mute", "none", "deafen"),
        ["com.stan.gamevolume.discorddeafen"] = ("deafen", "none", "none"),
        ["com.stan.gamevolume.discordcall"] = ("join", "none", "leave"),
        ["com.stan.gamevolume.discordperson"] = ("personmute", "none", "personreset"),
        ["com.stan.gamevolume.discordvoice"] = ("noise", "none", "none"),
        ["com.stan.gamevolume.discordtext"] = ("text", "none", "window"),
    };

    private static bool IsDiscordAction(Ctx c) => c.Action == DiscordAction || DiscordKeyDefaults.ContainsKey(c.Action);

    /// <summary>The person a dial set to "people in the call" is on, per dial.</summary>
    private readonly Dictionary<string, string> _discordPerson = new();

    private static List<(string Id, string Name)> _discordGuilds = new();
    private static readonly Dictionary<string, List<(string Id, string Name, bool Voice)>> DiscordChannels = new();

    private static bool DiscordKeys => DiscordRpc.Load().Mode == "keys";

    /// <summary>What turning does: "call" (people in your call), "person" (one person), "output" (everyone), "input" (your microphone).</summary>
    private static string DiscordTurn(Ctx c) => Str(c, "turn", c.Action == "com.stan.gamevolume.discordperson" ? "person" : "call");

    private static string DiscordGestureDefault(Ctx c, string gesture)
    {
        if (DiscordKeyDefaults.TryGetValue(c.Action, out var key))
            return gesture switch { "singleAction" => key.Single, "doubleAction" => key.Double, "holdAction" => key.Hold, _ => "none" };
        return gesture switch
        {
            "singleAction" or "tapAction" => "mute",
            "holdAction" or "touchHoldAction" => "deafen",
            _ => "none",
        };
    }

    /// <summary>While a Discord dial or key is on the Stream Deck: stay connected (logs in again by itself after Discord restarts).</summary>
    private async Task DiscordLoop()
    {
        while (_ws.State == System.Net.WebSockets.WebSocketState.Open)
        {
            bool wanted = false;
            await WithGate(() => { wanted = _contexts.Values.Any(IsDiscordAction); return Task.CompletedTask; });
            if (wanted && !DiscordRpc.Connected && !DiscordKeys) await DiscordRpc.EnsureAsync();
            await Task.Delay(5000);
        }
    }

    // ---------- who the dial is about ----------

    private DiscordMember? DiscordPersonFor(Ctx c)
    {
        switch (DiscordTurn(c))
        {
            case "person":
                var id = Str(c, "personId", "");
                return id.Length == 0 ? null : DiscordRpc.Member(id) ?? new DiscordMember(id, Str(c, "personName", "Someone"), null, 100, false, false, false);
            case "call":
                var members = DiscordRpc.Members;
                if (members.Count == 0) return null;
                var chosen = _discordPerson.GetValueOrDefault(c.Id);
                return members.FirstOrDefault(m => m.Id == chosen) ?? members[0];
            default:
                return null;
        }
    }

    private async Task NextDiscordPerson(Ctx c, int ticks)
    {
        var members = DiscordRpc.Members;
        if (members.Count == 0) { await ShowOverlay(c, "Nobody in your call"); return; }
        int i = members.FindIndex(m => m.Id == DiscordPersonFor(c)?.Id);
        i = ((i + ticks) % members.Count + members.Count) % members.Count;
        _discordPerson[c.Id] = members[i].Id;
        await RenderDial(c);
    }

    // ---------- turning ----------

    private async Task RotateDiscord(Ctx c, int ticks, bool pressed)
    {
        if (DiscordKeys) { await ShowOverlay(c, "Log in to use this"); return; }
        var turn = DiscordTurn(c);
        if (pressed)
        {
            var press = Str(c, "pressTurn", turn == "call" ? "choose" : "input");
            if (press == "choose" && turn == "call") { await NextDiscordPerson(c, ticks); return; }
            if (press == "input") { await TurnDiscordVolume(c, "input", ticks); return; }
            return;
        }
        await TurnDiscordVolume(c, turn, ticks);
    }

    private async Task TurnDiscordVolume(Ctx c, string what, int ticks)
    {
        int step = Step(c);
        bool ok;
        switch (what)
        {
            case "call" or "person":
                if (DiscordPersonFor(c) is not { } person) { await ShowOverlay(c, what == "call" ? "Nobody in your call" : "Choose a person"); return; }
                ok = await DiscordRpc.SetUserVolume(person.Id, person.Volume + ticks * step);
                break;
            case "output":
                ok = await DiscordRpc.SetOutputVolume(DiscordRpc.OutputVolume + ticks * step);
                break;
            case "input":
                ok = await DiscordRpc.SetInputVolume(DiscordRpc.InputVolume + ticks * step);
                if (ok && what != DiscordTurn(c))
                {
                    // Pressed turn: the dial shows the microphone for a moment.
                    c.MicUntil = DateTime.UtcNow + TimeSpan.FromMilliseconds(1500);
                    _ = Task.Delay(1560).ContinueWith(_ => WithGate(() =>
                        _contexts.ContainsKey(c.Id) && DateTime.UtcNow >= c.MicUntil ? RenderDial(c) : Task.CompletedTask));
                }
                break;
            default: return;
        }
        if (!ok) { await DiscordFailed(c); return; }
        await RenderDial(c);
    }

    // ---------- gestures ----------

    private async Task PerformDiscord(Ctx c, string action)
    {
        if (action is "none" or "dial") return;
        if (action == "window")
        {
            if (WindowControl.FindApp("discord") is { } window) WindowControl.ToggleApp(window);
            return;
        }
        bool ok;
        if (DiscordKeys)
        {
            if (action is not ("mute" or "deafen")) { await ShowOverlay(c, "Log in to use this"); if (!c.Encoder) await Alert(c); return; }
            ok = Discord.Toggle(action == "deafen");
            if (ok && !c.Encoder) await SendAsync(new JsonObject { ["event"] = "showOk", ["context"] = c.Id });
            if (!ok) await DiscordFailed(c);
            return;
        }
        var person = DiscordPersonFor(c);
        var voiceChannel = Str(c, "voiceChannelId", "");
        ok = action switch
        {
            "mute" => await DiscordRpc.ToggleMute(),
            "deafen" => await DiscordRpc.ToggleDeafen(),
            "personmute" => person != null && await DiscordRpc.ToggleUserMute(person.Id),
            "personreset" => person != null && await DiscordRpc.SetUserVolume(person.Id, 100),
            "join" => voiceChannel.Length > 0 && await DiscordRpc.SelectVoiceChannel(DiscordRpc.ChannelId == voiceChannel ? null : voiceChannel),
            "leave" => DiscordRpc.ChannelId == null || await DiscordRpc.SelectVoiceChannel(null),
            "noise" => await DiscordRpc.ToggleFlag("noise_suppression"),
            "echo" => await DiscordRpc.ToggleFlag("echo_cancellation"),
            "agc" => await DiscordRpc.ToggleFlag("automatic_gain_control"),
            "ptt" => await DiscordRpc.TogglePushToTalk(),
            "text" => Str(c, "textChannelId", "") is { Length: > 0 } text && await DiscordRpc.SelectTextChannel(text),
            "nextperson" => true,
            _ => true,
        };
        if (action == "nextperson") { await NextDiscordPerson(c, 1); return; }
        if (!ok)
        {
            if (action is "personmute" or "personreset" && person == null) { await ShowOverlay(c, "Nobody chosen"); if (!c.Encoder) await Alert(c); return; }
            if (action == "join" && voiceChannel.Length == 0) { await ShowOverlay(c, "Choose a channel"); if (!c.Encoder) await Alert(c); return; }
            await DiscordFailed(c);
            return;
        }
        if (action is "noise" or "echo" or "agc" or "ptt" && c.Encoder)
            await ShowOverlay(c, action switch
            {
                "noise" => "Noise suppression " + (DiscordRpc.Flag("noise_suppression") ? "on" : "off"),
                "echo" => "Echo cancellation " + (DiscordRpc.Flag("echo_cancellation") ? "on" : "off"),
                "agc" => "Automatic gain " + (DiscordRpc.Flag("automatic_gain_control") ? "on" : "off"),
                _ => DiscordRpc.PushToTalk ? "Push to talk" : "Voice activity",
            });
        await RenderDiscordAll();
    }

    /// <summary>Discord could not do it: the reason on the dial (not logged in, Discord closed, …), an alert on a key.</summary>
    private async Task DiscordFailed(Ctx c)
    {
        var reason = DiscordKeys ? "Discord is not running" : DiscordRpc.Status;
        if (c.Encoder) await ShowOverlay(c, reason);
        else await Alert(c);
    }

    private async Task RenderDiscordAll()
    {
        foreach (var x in _contexts.Values.Where(IsDiscordAction).ToList()) await RenderDial(x);
    }

    // ---------- drawing ----------

    private async Task RenderDiscord(Ctx c)
    {
        if (!c.Encoder) { await RenderDiscordKey(c); return; }
        const string layout = "layouts/system-player.json";
        if (c.Layout != layout)
        {
            c.Layout = layout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }
        string? overlay = null;
        if (c.Overlay != null)
        {
            if (DateTime.UtcNow < c.OverlayUntil) overlay = c.Overlay; else c.Overlay = null;
        }
        bool connected = DiscordRpc.Connected;
        var turn = DiscordKeys ? "none" : DateTime.UtcNow < c.MicUntil ? "input" : DiscordTurn(c);
        // Your own state, on the second line: muted or deafened, and the call you are in.
        var self = DiscordRpc.SelfDeaf ? "Deafened" : DiscordRpc.SelfMute ? "Muted" : null;
        var where = DiscordRpc.ChannelName is { } ch ? ch : "Not in a call";
        string status = overlay ?? (DiscordKeys ? "Keybinds" : !connected ? DiscordRpc.Status : self != null ? self + " · " + where : where);

        string icon, name;
        double iconOpacity = 1;
        int? value = null;   // percent shown
        int bar = 0;         // 0-100
        bool off = false, speaking = false;
        switch (turn)
        {
            case "call" or "person":
                var person = DiscordPersonFor(c);
                if (person == null)
                {
                    icon = Icons.Get("person");
                    name = turn == "call" ? "Nobody in call" : "Choose a person";
                    iconOpacity = 0.4;
                    break;
                }
                bool inCall = DiscordRpc.Member(person.Id) != null;
                icon = DiscordAvatars.Get(person.Id, person.Avatar, () => _ = WithGate(RenderDiscordAll)) ?? Icons.Get("person");
                name = person.Name;
                iconOpacity = inCall ? 1 : 0.4;
                speaking = DiscordRpc.Speaking(person.Id);
                if (inCall) { value = person.Volume; bar = person.Volume / 2; off = person.Muted; }
                if (!inCall && overlay == null && connected) status = "Not in your call";
                break;
            case "output":
                icon = Icons.Get(DiscordRpc.SelfDeaf ? "headphonesOff" : "headphones");
                name = "Discord volume";
                if (connected) { value = DiscordRpc.OutputVolume; bar = DiscordRpc.OutputVolume / 2; off = DiscordRpc.SelfDeaf; }
                break;
            case "input":
                icon = Icons.Get(DiscordRpc.SelfMute || DiscordRpc.SelfDeaf ? "micOff" : "mic");
                name = "Microphone";
                speaking = DiscordRpc.UserId != null && DiscordRpc.Speaking(DiscordRpc.UserId);
                if (connected) { value = DiscordRpc.InputVolume; bar = DiscordRpc.InputVolume; off = DiscordRpc.SelfMute || DiscordRpc.SelfDeaf; }
                break;
            default:
                icon = Icons.Get(DiscordRpc.SelfDeaf ? "headphonesOff" : DiscordRpc.SelfMute ? "micOff" : "mic");
                name = "Discord";
                break;
        }
        if (!connected && !DiscordKeys) iconOpacity = 0.4;

        var items = new Dictionary<string, JsonObject>
        {
            ["icon"] = new() { ["value"] = icon, ["opacity"] = iconOpacity },
            ["name"] = new() { ["value"] = name, ["color"] = speaking ? DiscordGreen : Standard },
            ["status"] = new() { ["value"] = status },
            ["volumeIcon"] = new() { ["value"] = turn == "input" ? Icons.Get(off ? "micOff" : "mic") : Icons.Volume(value ?? 0, off), ["opacity"] = value == null ? 0.4 : 1 },
            ["percent"] = new() { ["value"] = value == null ? "—" : off ? "Mute" : $"{value}%", ["color"] = value != null && !off ? Standard : "#8C8C8C" },
            ["progress"] = new() { ["value"] = value == null ? 0 : Math.Clamp(bar, 0, 100), ["bar_fill_c"] = speaking ? DiscordGreen : Standard, ["opacity"] = off ? 0.3 : value == null ? 0.4 : 0.8 },
        };
        await SendChanged(c, items);
    }

    /// <summary>A Discord key shows what its click does: bright while on (or in that call), dim while off.</summary>
    private async Task RenderDiscordKey(Ctx c)
    {
        var action = Gesture(c, "singleAction");
        bool connected = DiscordRpc.Connected || DiscordKeys;
        string name, icon, value = "";
        bool bright = true, strike = false;
        var person = DiscordPersonFor(c);
        switch (action)
        {
            case "mute":
                bool muted = DiscordRpc.SelfMute || DiscordRpc.SelfDeaf;
                (name, icon, bright) = DiscordKeys ? ("Mute", "mic", true) : (muted ? "Muted" : "Mic on", muted ? "micOff" : "mic", !muted);
                break;
            case "deafen":
                (name, icon, bright) = DiscordKeys ? ("Deafen", "headphones", true)
                    : (DiscordRpc.SelfDeaf ? "Deafened" : "Deafen", DiscordRpc.SelfDeaf ? "headphonesOff" : "headphones", !DiscordRpc.SelfDeaf);
                break;
            case "personmute" or "personreset":
                name = person?.Name ?? "Nobody";
                icon = person == null ? "person" : person.Muted && action == "personmute" ? "personOff" : "person";
                bright = person != null && !(action == "personmute" && person.Muted);
                value = person == null ? "" : person.Muted ? "Muted" : $"{person.Volume}%";
                break;
            case "join":
                var target = Str(c, "voiceChannelId", "");
                bool inIt = target.Length > 0 && DiscordRpc.ChannelId == target;
                name = Str(c, "voiceChannelName", "Choose a channel");
                icon = inIt ? "callEnd" : "call";
                bright = inIt;
                value = inIt ? "Leave" : "Join";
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
                name = action switch { "noise" => "Noise", "echo" => "Echo", _ => "Gain" };
                icon = action switch { "noise" => "noise", "echo" => "echo", _ => "tune" };
                value = bright ? "On" : "Off";
                strike = !bright;
                break;
            case "ptt":
                name = DiscordRpc.PushToTalk ? "Push to talk" : "Voice";
                icon = "push";
                value = DiscordRpc.PushToTalk ? "PTT" : "Activity";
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
        if (!connected) { bright = false; value = "Offline"; }
        var image = icon == "person" && person != null && DiscordAvatars.Get(person.Id, person.Avatar, () => _ = WithGate(RenderDiscordAll)) is { } avatar
            ? avatar : Icons.Get(icon);
        await SetKeyImage(c, KeySvg(name, image, bright, strike, value, null, KeyStyle(c)));
    }

    // ---------- settings panel ----------

    private async Task SendDiscordPi(Ctx c, bool refreshLists = false)
    {
        var login = DiscordRpc.Load();
        if (refreshLists && DiscordRpc.Connected)
        {
            _discordGuilds = await DiscordRpc.Guilds();
            foreach (var guild in new[] { Str(c, "guildId", ""), Str(c, "textGuildId", "") }.Where(g => g.Length > 0).Distinct())
                DiscordChannels[guild] = await DiscordRpc.Channels(guild);
        }
        JsonArray Channels(string guild, bool voice) => new(DiscordChannels.GetValueOrDefault(guild)?.Where(x => x.Voice == voice)
            .Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["name"] = x.Name }).ToArray() ?? Array.Empty<JsonNode>());
        var people = new JsonArray(DiscordRpc.Members.Select(m => (JsonNode)new JsonObject { ["id"] = m.Id, ["name"] = m.Name }).ToArray());
        var payload = new JsonObject
        {
            ["discord"] = new JsonObject
            {
                ["mode"] = login.Mode,
                ["clientId"] = login.ClientId,
                ["hasSecret"] = login.Secret.Length > 0,
                ["status"] = DiscordRpc.Status,
                ["connected"] = DiscordRpc.Connected,
                ["guilds"] = new JsonArray(_discordGuilds.Select(g => (JsonNode)new JsonObject { ["id"] = g.Id, ["name"] = g.Name }).ToArray()),
                ["voiceChannels"] = Channels(Str(c, "guildId", ""), true),
                ["textChannels"] = Channels(Str(c, "textGuildId", ""), false),
                ["people"] = people,
            },
            ["encoder"] = c.Encoder,
            ["turn"] = DiscordTurn(c),
            ["pressTurn"] = Str(c, "pressTurn", DiscordTurn(c) == "call" ? "choose" : "input"),
            ["personId"] = Str(c, "personId", ""),
            ["personName"] = Str(c, "personName", ""),
            ["guildId"] = Str(c, "guildId", ""),
            ["voiceChannelId"] = Str(c, "voiceChannelId", ""),
            ["voiceChannelName"] = Str(c, "voiceChannelName", ""),
            ["textGuildId"] = Str(c, "textGuildId", ""),
            ["textChannelId"] = Str(c, "textChannelId", ""),
            ["textChannelName"] = Str(c, "textChannelName", ""),
            ["step"] = Str(c, "step", "5"),
            ["keyStyle"] = KeyStyle(c),
        };
        foreach (var g in new[] { "singleAction", "doubleAction", "tripleAction", "holdAction", "tapAction", "touchHoldAction" })
            payload[g] = Gesture(c, g);
        await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action, ["payload"] = payload });
    }

    /// <summary>The login and channel lists of the Discord settings; true when the message was one of those.</summary>
    private async Task<bool> OnDiscordPi(Ctx c, JsonObject p)
    {
        if (p["discordMode"] is JsonValue mode)
        {
            DiscordRpc.SetMode(mode.ToString());
            await RenderDiscordAll();
            await SendDiscordPi(c);
            return true;
        }
        if (p["discordApp"] is JsonObject app)
        {
            DiscordRpc.SetApplication(app["clientId"]?.GetValue<string>() ?? "", app["secret"]?.GetValue<string>() ?? "");
            await SendDiscordPi(c);
            return true;
        }
        if (p["discordLogin"] != null)
        {
            // Discord asks you to allow the app; that can take a while, so outside the gate.
            var id = c.Id;
            _ = Task.Run(async () =>
            {
                await DiscordRpc.EnsureAsync(interactive: true);
                await WithGate(async () =>
                {
                    await RenderDiscordAll();
                    if (_contexts.TryGetValue(id, out var x)) await SendDiscordPi(x, refreshLists: true);
                });
            });
            await SendDiscordPi(c);
            return true;
        }
        if (p["discordLogout"] != null)
        {
            DiscordRpc.LogOut();
            await RenderDiscordAll();
            await SendDiscordPi(c);
            return true;
        }
        if (p["discordRefresh"] != null)
        {
            await SendDiscordPi(c, refreshLists: true);
            return true;
        }
        if (p["discordTest"] is JsonValue test)
        {
            // In 5 seconds, so you can click "Record Keybind" in Discord in the meantime.
            bool deafen = test.ToString() == "deafen";
            _ = Task.Delay(5000).ContinueWith(_ => Discord.Toggle(deafen));
            return true;
        }
        return false;
    }

    private static readonly string[] DiscordFields =
    {
        "turn", "pressTurn", "personId", "personName", "guildId", "voiceChannelId", "voiceChannelName",
        "textGuildId", "textChannelId", "textChannelName",
    };

    /// <summary>A server was picked in the settings: fetch its channels, then show the settings again.</summary>
    private async Task AfterDiscordFields(Ctx c, JsonObject p)
    {
        bool lists = p["guildId"] != null || p["textGuildId"] != null;
        if (p["turn"] != null) _discordPerson.Remove(c.Id);
        await RenderDial(c);
        await SendDiscordPi(c, refreshLists: lists);
    }
}

/// <summary>Profile pictures of the people in your call, round, fetched once from Discord's picture server and kept on disk.</summary>
internal static class DiscordAvatars
{
    private static readonly string Dir = Path.Combine(SettingsStore.Dir, "discord");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly Dictionary<string, string?> Cache = new();
    private static readonly HashSet<string> Loading = new();

    /// <summary>The picture as a PNG data URL, or null while it is still being fetched (then <paramref name="ready"/> runs).</summary>
    public static string? Get(string userId, string? hash, Action ready)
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
            catch (Exception e) { SettingsStore.Log("discord avatar: " + e.Message); }
            lock (Cache) { Cache[key] = url; Loading.Remove(key); }
            if (url != null) ready();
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
