using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using GameVolume;

namespace DiscordControl;

/// <summary>What the Discord dial and keys do: turning, every gesture, and the settings panel.</summary>
internal static partial class Program
{
    private const string DialAction = "com.stan.discord.dial";
    private const string PersonKey = "com.stan.discord.person";

    /// <summary>Each key starts with its own click, double-click and hold; every gesture can be changed.</summary>
    private static readonly Dictionary<string, (string Single, string Double, string Hold)> KeyDefaults = new()
    {
        ["com.stan.discord.mute"] = ("mute", "none", "deafen"),
        ["com.stan.discord.deafen"] = ("deafen", "none", "none"),
        ["com.stan.discord.share"] = ("share", "none", "none"),
        ["com.stan.discord.camera"] = ("camera", "none", "none"),
        ["com.stan.discord.call"] = ("join", "none", "leave"),
        [PersonKey] = ("personmute", "none", "personreset"),
        ["com.stan.discord.voice"] = ("noise", "none", "none"),
        ["com.stan.discord.text"] = ("text", "none", "window"),
        ["com.stan.discord.claude"] = ("automute", "none", "none"),
    };

    private static bool UsesKeybinds => DiscordRpc.Load().Mode == "keys";

    private static string GestureDefault(Ctx c, string gesture)
    {
        if (KeyDefaults.TryGetValue(c.Action, out var key))
            return gesture switch { "singleAction" => key.Single, "doubleAction" => key.Double, "holdAction" => key.Hold, _ => "none" };
        // Everyone: turning is for everyone, and a click or tap opens the people on the dials.
        if (PeopleDial(c))
            return gesture switch { "singleAction" or "tapAction" => "people", "holdAction" => "mute", "touchHoldAction" => "leave", _ => "none" };
        // The dial does everything at once: click and tap mute you, hold and long touch deafen you (the screen also works
        // in a dial stack); with everyone in the call a double-click joins or leaves the linked call and a triple-click
        // mutes the selected person. Turning, a pressed turn and tapping a picture do the rest.
        // With everyone in the call nothing is on both the dial and the screen: the dial mutes you (click), deafens you
        // (double-click) and mutes the selected person (hold); the screen goes to the next person (tap beside the pictures;
        // a tap on a picture selects that person) and joins or leaves the call (long touch).
        if (Everyone(c))
            return gesture switch
            {
                "singleAction" => "mute",
                "doubleAction" => "deafen",
                "holdAction" => "leave",
                "touchHoldAction" => "leave",
                _ => "none",
            };
        return gesture switch
        {
            "singleAction" or "tapAction" => "mute",
            "holdAction" or "touchHoldAction" => "deafen",
            "doubleAction" => "personmute",
            _ => "none",
        };
    }

    /// <summary>What a new dial (or one whose controls you reset) does, saved in its settings so every choice shows in the panel and a
    /// later default never changes it. The screen does the same as the dial: once = mute, twice = deafen, long = leave the call.</summary>
    private static void SetNewDialControls(JsonObject settings)
    {
        foreach (var (key, value) in new[]
        {
            ("controls", "custom"), ("step", "5"), ("pressTurn", "output"), ("volumeVia", "mixer"),
            ("singleAction", "mute"), ("doubleAction", "deafen"), ("tripleAction", "none"), ("holdAction", "leave"),
            ("tapAction", "dial"), ("doubleTapAction", "dial"), ("touchHoldAction", "leave"),
        }) settings[key] = value;
    }

    private static string Gesture(Ctx c, string gesture) => Recommended(c) ? GestureDefault(c, gesture) : Str(c, gesture, GestureDefault(c, gesture));

    private static int Step(Ctx c) => int.TryParse(Str(c, "step", "5"), out var s) && s > 0 ? s : 5;

    /// <summary>What turning does: "call" (people in your call), "person" (one person), "output" (everyone), "input" (your microphone).</summary>
    private static string Turn(Ctx c) => c.Encoder ? (Everyone(c) ? "call" : "person") : Str(c, "turn", c.Action == PersonKey ? "person" : "call");

    /// <summary>What a pressed turn (hold and turn) does: "output" (Discord's volume, the default), "choose" (next person), "input" (your mic) or "none".</summary>
    private static string PressTurn(Ctx c) => PeopleDial(c) ? "input" : Recommended(c) ? "output" : Str(c, "pressTurn", "output");

    /// <summary>The dial is about everyone in the call (the Person key is for one person).</summary>
    private static bool Everyone(Ctx c) => c.Encoder;

    /// <summary>Controls → Recommended or Custom (every gesture your own).</summary>
    private static bool Recommended(Ctx c) => c.Encoder && ControlsMode(c) is "recommended" or "everyone";

    /// <summary>"everyone", "recommended" (one person at a time) or "custom" (new dials). A dial from before this choice whose gestures were changed keeps them (Custom).</summary>
    private static string ControlsMode(Ctx c)
    {
        var mode = Str(c, "controls", "");
        if (mode is "everyone" or "recommended" or "custom") return mode;
        bool changed = new[] { "singleAction", "doubleAction", "tripleAction", "holdAction", "tapAction", "doubleTapAction", "touchHoldAction" }
            .Any(g => Str(c, g, "") is { Length: > 0 } v && v != GestureDefault(c, g)) || Str(c, "pressTurn", "output") != "output";
        return changed ? "custom" : "recommended";
    }

    // ---------- who a dial or key is about ----------

    /// <summary>The person a dial or key set to "people in the call" is on.</summary>
    private static readonly Dictionary<string, string> ChosenPerson = new();

    private static DiscordMember? PersonFor(Ctx c)
    {
        switch (Turn(c))
        {
            case "person":
                var id = Str(c, "personId", "");
                return id.Length == 0 ? null : DiscordRpc.Member(id) ?? new DiscordMember(id, Str(c, "personName", "Someone"), null, 100, false, false, false);
            case "call":
                var members = DiscordRpc.Members;
                if (members.Count == 0) return null;
                var chosen = ChosenPerson.GetValueOrDefault(c.Id);
                return members.FirstOrDefault(m => m.Id == chosen) ?? members[0];
            default:
                return null;
        }
    }

    // ---------- everyone in the call on the dial's screen ----------

    private static bool CallView(Ctx c) => Everyone(c) && !UsesKeybinds
        && DiscordRpc.Connected && DiscordRpc.ChannelId != null;

    /// <summary>The people on the screen, in order: you first, then the others.</summary>
    private static List<string> CallOrder()
    {
        var list = new List<string>();
        if (DiscordRpc.UserId is { } me) list.Add(me);
        list.AddRange(DiscordRpc.Members.Select(m => m.Id));
        return list;
    }

    private static bool IsMe(string? id) => id != null && id == DiscordRpc.UserId;

    /// <summary>Stands for all of Discord when its volume is shown.</summary>
    private const string AllOfDiscord = "*discord";

    /// <summary>The volume of all of Discord: its volume in the Windows mixer (the default, 0-100%) or Discord's own output volume (0-200%).</summary>
    private static bool ViaMixer(Ctx c) => Str(c, "volumeVia", "mixer") != "discord";

    /// <summary>Discord's volume as shown: the level, its maximum and whether it is off; null when Discord is not in the mixer.</summary>
    private static (int Value, int Max, bool Off)? DiscordLevel(Ctx c) => ViaMixer(c)
        ? Mixer.Volume() is { } v ? (v, 100, Mixer.Muted() || DiscordRpc.SelfDeaf) : null
        : (DiscordRpc.OutputVolume, 200, DiscordRpc.SelfDeaf);

    private static async Task<bool> ChangeDiscordVolume(Ctx c, int ticks)
    {
        if (ViaMixer(c))
        {
            var now = Mixer.Volume();
            if (now == null || !Mixer.SetVolume(now.Value + ticks * Step(c))) { await Say(c, "Discord is not in the mixer"); return false; }
            return true;
        }
        if (!await DiscordRpc.SetOutputVolume(DiscordRpc.OutputVolume + ticks * Step(c))) { await Failed(c); return false; }
        return true;
    }

    /// <summary>While you turn: the person (or you, or all of Discord) large on the screen, with a volume ring around them.</summary>
    private static async Task ShowFocus(Ctx c, string id)
    {
        c.Focus = id;
        c.FocusUntil = DateTime.UtcNow.AddMilliseconds(1500);
        await Render(c);
        _ = Task.Delay(1560).ContinueWith(_ => Locked(() =>
            Contexts.ContainsKey(c.Id) && DateTime.UtcNow >= c.FocusUntil ? Render(c) : Task.CompletedTask));
    }

    /// <summary>Who is selected on the screen (that can be you): turning sets their volume, "mute this person" mutes them.</summary>
    private static string? Selected(Ctx c)
    {
        var order = CallOrder();
        if (order.Count == 0) return null;
        var chosen = ChosenPerson.GetValueOrDefault(c.Id);
        if (chosen != null && order.Contains(chosen)) return chosen;
        if (PersonFor(c)?.Id is { } p && order.Contains(p)) return p;
        return order.Count > 1 ? order[1] : order[0];
    }

    private static readonly TimeSpan DoubleTap = TimeSpan.FromMilliseconds(350);

    /// <summary>A tap on a picture selects that person (or you); a tap on who is selected mutes them for you, or mutes you;
    /// a double-tap deafens you (on your own picture) or puts someone back to 100%.</summary>
    private static async Task<bool> TapPerson(Ctx c, int x, int y)
    {
        if (!CallView(c) || EveryoneView(c)) return false;
        KeepPeopleHere(c);
        var id = HitPerson(c, x, y);
        if (id == null) return false;
        var now = DateTime.UtcNow;
        if (c.LastTapId == id && now - c.LastTapAt < DoubleTap)
        {
            c.TapTimer?.Cancel();
            c.TapTimer = null;
            c.LastTapId = null;
            ChosenPerson[c.Id] = id;
            bool done = IsMe(id) ? await DiscordRpc.ToggleDeafen() : await DiscordRpc.SetUserVolume(id, 100);
            if (!done) await Failed(c);
            else if (IsMe(id)) await Render(c);
            else await ShowFocus(c, id);
            return true;
        }
        c.LastTapId = id;
        c.LastTapAt = now;
        // The first tap selects (you too, so turning sets your microphone) at once.
        if (id != Selected(c)) { ChosenPerson[c.Id] = id; await ShowOverlay(c, SelectedLabel(c)); return true; }
        // A tap on who is selected mutes them (or you), unless a second tap follows.
        c.TapTimer?.Cancel();
        var cts = c.TapTimer = new CancellationTokenSource();
        Schedule(c, cts, (int)DoubleTap.TotalMilliseconds, async () =>
        {
            c.TapTimer = null;
            if (!CallView(c)) return;
            bool ok = IsMe(id) ? await DiscordRpc.ToggleMute() : await DiscordRpc.ToggleUserMute(id);
            if (!ok) await Failed(c); else await Render(c);
        });
        return true;
    }

    private static async Task NextPerson(Ctx c, int ticks)
    {
        if (CallView(c))
        {
            var order = CallOrder();
            int at = order.IndexOf(Selected(c) ?? "");
            ChosenPerson[c.Id] = order[((at + ticks) % order.Count + order.Count) % order.Count];
            await ShowOverlay(c, SelectedLabel(c));
            return;
        }
        var members = DiscordRpc.Members;
        if (members.Count == 0) { await Say(c, "Nobody in your call"); return; }
        if (Turn(c) != "call") { await Say(c, "Set to one person"); return; }
        int i = members.FindIndex(m => m.Id == PersonFor(c)?.Id);
        i = ((i + ticks) % members.Count + members.Count) % members.Count;
        ChosenPerson[c.Id] = members[i].Id;
        c.KeyHash = null;
        await Render(c);
    }

    // ---------- turning ----------

    private static async Task Rotate(Ctx c, int ticks, bool pressed)
    {
        if (Closed(c)) return;
        if (UsesKeybinds) { await ShowOverlay(c, "Log in to use this"); return; }
        var turn = Turn(c);
        if (pressed)
        {
            var press = PressTurn(c);
            if (press == "choose") await NextPerson(c, ticks);
            else if (press == "output")
            {
                // Hold and turn: all of Discord louder or quieter.
                if (!await ChangeDiscordVolume(c, ticks)) return;
                await ShowFocus(c, AllOfDiscord);
            }
            else if (press == "input") await TurnVolume(c, "input", ticks);
            return;
        }
        if (Picking(c)) { await PickTurn(c, ticks); return; }
        if (Lobby(c)) { await LobbyTurn(c, ticks); return; }
        if (EveryoneView(c) && CallView(c))
        {
            if (await ChangeDiscordVolume(c, ticks)) await ShowFocus(c, AllOfDiscord);
            return;
        }
        KeepPeopleHere(c);
        if (turn is "call" or "person" && CallView(c))
        {
            // The selected person's volume, or your microphone when you are selected.
            var id = Selected(c);
            if (id == null) { await ShowOverlay(c, "Nobody in your call"); return; }
            bool done = IsMe(id)
                ? await DiscordRpc.SetInputVolume(DiscordRpc.InputVolume + ticks * Step(c))
                : DiscordRpc.Member(id) is { } m && await DiscordRpc.SetUserVolume(id, m.Volume + ticks * Step(c));
            if (!done) { await Failed(c); return; }
            await ShowFocus(c, id);
            return;
        }
        await TurnVolume(c, turn, ticks);
    }

    private static async Task TurnVolume(Ctx c, string what, int ticks)
    {
        int step = Step(c);
        bool ok;
        switch (what)
        {
            case "call" or "person":
                if (PersonFor(c) is not { } person) { await ShowOverlay(c, what == "call" ? "Nobody in your call" : "Choose a person"); return; }
                ok = await DiscordRpc.SetUserVolume(person.Id, person.Volume + ticks * step);
                break;
            case "output":
                if (!await ChangeDiscordVolume(c, ticks)) return;
                ok = true;
                break;
            case "input":
                ok = await DiscordRpc.SetInputVolume(DiscordRpc.InputVolume + ticks * step);
                if (ok && what != Turn(c))
                {
                    // Pressed turn: the dial shows the microphone for a moment.
                    c.MicUntil = DateTime.UtcNow + TimeSpan.FromMilliseconds(1500);
                    _ = Task.Delay(1560).ContinueWith(_ => Locked(() =>
                        Contexts.ContainsKey(c.Id) && DateTime.UtcNow >= c.MicUntil ? Render(c) : Task.CompletedTask));
                }
                break;
            default: return;
        }
        if (!ok) { await Failed(c); return; }
        await Render(c);
    }

    // ---------- gestures ----------

    private static async Task Perform(Ctx c, string action)
    {
        if (action is "none" or "dial") return;
        if (action == "window") { ToggleWindow(c); return; }
        if (action == "launch") { OpenDiscord(c); return; }
        if (action == "people") { await OpenPeople(c); return; }
        if (action == "automute" && !UsesKeybinds)
        {
            // Also while Claude listens: off turns your microphone on again, on mutes you.
            AutoMute.Set(!AutoMute.On);
            if (c.Encoder) await ShowOverlay(c, "Mute for Claude " + OnOff(AutoMute.On));
            await RenderAll();
            return;
        }
        if (action is "share" or "sharescreen" or "camera" && !UsesKeybinds)
        {
            // Outside the gate: the first time Discord asks you to allow it.
            _ = Task.Run(async () =>
            {
                bool done = action == "sharescreen" ? await DiscordRpc.ShareMainScreen(() => ShowForPicker(c)) : await DiscordRpc.ToggleMedia(action == "camera");
                await Locked(() => done || !Contexts.ContainsKey(c.Id) ? RenderAll() : Failed(c));
            });
            return;
        }
        if (action == "nextperson") { await NextPerson(c, 1); return; }
        if (action == "open") { await LobbyOpen(c); return; }
        if (action == "back") { await LobbyBack(c); return; }
        if (action == "pick") { await PickChoose(c); return; }
        if (action == "pickclose") { await PickClose(c); return; }
        if (action == "switch" && !UsesKeybinds) { await SwitchCall(c); return; }
        if (UsesKeybinds)
        {
            if (action is not ("mute" or "deafen")) { await Say(c, "Log in to use this"); return; }
            if (Keybinds.Toggle(action == "deafen")) { if (!c.Encoder) await Ok(c); }
            else await Failed(c);
            return;
        }
        var person = PersonFor(c);
        if (action is "personmute" or "personreset" && CallView(c) && Selected(c) is { } selected)
        {
            if (IsMe(selected))
            {
                // You are selected: mute yourself, or your microphone back to 100%.
                if (!(action == "personmute" ? await DiscordRpc.ToggleMute() : await DiscordRpc.SetInputVolume(100))) await Failed(c);
                await Render(c);
                return;
            }
            person = DiscordRpc.Member(selected) ?? person;
        }
        var voiceChannel = Str(c, "voiceChannelId", "");
        var textChannel = Str(c, "textChannelId", "");
        if (action is "personmute" or "personreset" && person == null) { await Say(c, Turn(c) == "call" ? "Nobody in your call" : "Choose a person"); return; }
        if (action == "join" && c.Encoder)
        {
            // The dial: leave the call you are in, or join the call on the screen.
            if (DiscordRpc.ChannelId == null) await LobbyOpen(c);
            else if (!await DiscordRpc.SelectVoiceChannel(null)) await Failed(c);
            return;
        }
        if (action == "join")
        {
            // A key: one chosen call is joined or left; with more it goes to the next one.
            var chosen = SelectedCalls(c);
            if (chosen.Count == 0) { await Say(c, "Choose calls"); return; }
            if (chosen.Count > 1) { await SwitchCall(c); await RenderAll(); return; }
            voiceChannel = chosen[0].Id;
        }
        if (action == "text" && textChannel.Length == 0) { await Say(c, "Choose a channel"); return; }
        bool ok = action switch
        {
            "mute" => await DiscordRpc.ToggleMute(),
            "deafen" => await DiscordRpc.ToggleDeafen(),
            "personmute" => await DiscordRpc.ToggleUserMute(person!.Id),
            "personreset" => await DiscordRpc.SetUserVolume(person!.Id, 100),
            // Join the chosen call, or leave it when you are in it.
            "join" => await DiscordRpc.SelectVoiceChannel(DiscordRpc.ChannelId == voiceChannel ? null : voiceChannel),
            "leave" => DiscordRpc.ChannelId == null || await DiscordRpc.SelectVoiceChannel(null),
            "noise" => await DiscordRpc.ToggleFlag("noise_suppression"),
            "echo" => await DiscordRpc.ToggleFlag("echo_cancellation"),
            "agc" => await DiscordRpc.ToggleFlag("automatic_gain_control"),
            "ptt" => await DiscordRpc.TogglePushToTalk(),
            "text" => await DiscordRpc.SelectTextChannel(textChannel),
            _ => true,
        };
        if (!ok) { await Failed(c); return; }
        if (action == "text") ToggleWindow(c, onlyShow: true);
        if (c.Encoder && action is "noise" or "echo" or "agc" or "ptt")
            await ShowOverlay(c, action switch
            {
                "noise" => "Noise suppression " + OnOff(DiscordRpc.Flag("noise_suppression")),
                "echo" => "Echo cancellation " + OnOff(DiscordRpc.Flag("echo_cancellation")),
                "agc" => "Automatic gain " + OnOff(DiscordRpc.Flag("automatic_gain_control")),
                _ => DiscordRpc.PushToTalk ? "Push to talk" : "Voice activity",
            });
        await RenderAll();
    }

    private static string OnOff(bool on) => on ? "on" : "off";

    /// <summary>A short message: on the dial's screen, or an alert on a key.</summary>
    private static async Task Say(Ctx c, string text)
    {
        if (c.Encoder) await ShowOverlay(c, text);
        else { Store.Log($"warning on the {c.Action[(c.Action.LastIndexOf('.') + 1)..]} key: {text}"); await Alert(c); }
    }

    /// <summary>Discord could not do it: the reason (not logged in, Discord closed, …) on the dial, an alert on a key.</summary>
    private static Task Failed(Ctx c) => Say(c, UsesKeybinds ? "Discord is not running" : DiscordRpc.Status);

    // ---------- Discord's window ----------

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);

    /// <summary>Brings Discord to the front, or minimizes it when it already is; opens it from the tray or starts it when it has no window.</summary>
    /// <summary>Discord's main window, or zero when it has none (closed, or only in the tray).</summary>
    private static IntPtr DiscordWindow()
    {
        IntPtr window = IntPtr.Zero;
        foreach (var name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
            {
                if (window == IntPtr.Zero && p.MainWindowHandle != IntPtr.Zero) window = p.MainWindowHandle;
                p.Dispose();
            }
        return window;
    }

    /// <summary>Discord does not show its share window while it is minimized or in the tray: brings it back, and returns what puts
    /// a minimized Discord away again (null: Discord was open already).</summary>
    private static Action? ShowForPicker(Ctx? c)
    {
        if (Store.Testing) return null;
        var window = DiscordWindow();
        if (window != IntPtr.Zero && !IsIconic(window)) return null;
        if (window == IntPtr.Zero) { OpenDiscord(c); return () => { }; }
        ShowWindow(window, 9); // restore
        return () => ShowWindow(window, 7); // minimize, without taking the focus
    }

    private static void ToggleWindow(Ctx c, bool onlyShow = false)
    {
        var window = DiscordWindow();
        try
        {
            if (window == IntPtr.Zero) { OpenDiscord(c); return; }
            if (!onlyShow && GetForegroundWindow() == window && !IsIconic(window)) { ShowWindow(window, 6); return; } // minimize
            if (IsIconic(window)) ShowWindow(window, 9); // restore
            SetForegroundWindow(window);
            WindowPlacement.AfterShow(window, WindowPlacement.From(c.Settings));
        }
        catch (Exception e) { Store.Log("window: " + e.Message); }
    }

    // ---------- settings panel ----------

    private static List<(string Id, string Name)> _guilds = new();
    private static readonly Dictionary<string, List<(string Id, string Name, bool Voice)>> ChannelsByGuild = new();

    private static readonly string[] Fields =
    {
        "turn", "pressTurn", "step", "personId", "personName", "guildId", "voiceChannelId", "voiceChannelName",
        "textGuildId", "textChannelId", "textChannelName", "keyStyle", "keyColor", "show", "talkColor", "ring", "serverLogo", "lobbyStyle", "size", "sizeAt", "controls", "volumeVia", "calls",
        "singleAction", "doubleAction", "tripleAction", "holdAction", "tapAction", "doubleTapAction", "touchHoldAction",
        "winMonitor", "winMonitorName", "winPos", "winWhen",
    };

    private static async Task SendPi(Ctx c, bool refreshLists = false)
    {
        var login = DiscordRpc.Load();
        if (refreshLists && DiscordRpc.Connected)
        {
            _guilds = await DiscordRpc.Guilds();
            foreach (var guild in new[] { Str(c, "guildId", ""), Str(c, "textGuildId", "") }.Where(g => g.Length > 0).Distinct())
                ChannelsByGuild[guild] = await DiscordRpc.Channels(guild);
        }
        JsonArray Channels(string guild, bool voice) => new(ChannelsByGuild.GetValueOrDefault(guild)?.Where(x => x.Voice == voice)
            .Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["name"] = x.Name }).ToArray() ?? Array.Empty<JsonNode>());
        var payload = new JsonObject
        {
            ["window"] = WindowPlacement.Panel(c.Settings),
            ["discord"] = new JsonObject
            {
                ["mode"] = login.Mode,
                ["clientId"] = login.ClientId,
                ["hasSecret"] = login.Secret.Length > 0,
                ["status"] = UsesKeybinds ? "Using keybinds" : DiscordRpc.Status,
                ["connected"] = DiscordRpc.Connected,
                ["autoMute"] = AutoMute.On,
                ["guilds"] = new JsonArray(_guilds.Select(g => (JsonNode)new JsonObject { ["id"] = g.Id, ["name"] = g.Name }).ToArray()),
                ["voiceChannels"] = Channels(Str(c, "guildId", ""), true),
                ["textChannels"] = Channels(Str(c, "textGuildId", ""), false),
                // For the Selected calls window: the calls of every server opened there.
                ["callChannels"] = new JsonObject(ChannelsByGuild.Select(x => KeyValuePair.Create(x.Key, (JsonNode?)Channels(x.Key, true)))),
                ["people"] = new JsonArray(DiscordRpc.Members.Select(m => (JsonNode)new JsonObject { ["id"] = m.Id, ["name"] = m.Name }).ToArray()),
                ["names"] = NameList(),
            },
            ["encoder"] = c.Encoder,
            ["turn"] = Turn(c),
            ["pressTurn"] = PressTurn(c),
            ["step"] = Step(c).ToString(),
            ["keyStyle"] = KeyStyle(c),
            ["keyColor"] = KeyColor(c),
            ["size"] = PanelSize(c) ? "panel" : "full",
            ["controls"] = ControlsMode(c),
            ["talkColor"] = TalkColor(c),
            ["ring"] = Str(c, "ring", "app"),
            ["serverLogo"] = ServerLogo(c),
            ["lobbyStyle"] = LobbyStyle(c),
            ["volumeVia"] = ViaMixer(c) ? "mixer" : "discord",
            ["calls"] = new JsonArray(ChosenCalls(c).Select(x => (JsonNode)new JsonObject
            {
                ["guild"] = x.Guild, ["guildName"] = x.GuildName.Length > 0 ? x.GuildName : _guilds.FirstOrDefault(g => g.Id == x.Guild).Name ?? "",
                ["id"] = x.Id, ["name"] = x.Name,
            }).ToArray()),
        };
        foreach (var f in new[] { "personId", "personName", "guildId", "voiceChannelId", "voiceChannelName", "textGuildId", "textChannelId", "textChannelName" })
            payload[f] = Str(c, f, "");
        foreach (var g in new[] { "singleAction", "doubleAction", "tripleAction", "holdAction", "tapAction", "doubleTapAction", "touchHoldAction" })
            payload[g] = Gesture(c, g);
        await Send(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action, ["payload"] = payload });
    }

    /// <summary>For the Names list: you and everyone in your call, then everyone you renamed before.</summary>
    private static JsonArray NameList()
    {
        var list = new JsonArray();
        var seen = new HashSet<string>();
        void Add(string id, string discord)
        {
            if (!seen.Add(id)) return;
            list.Add(new JsonObject { ["id"] = id, ["discord"] = discord, ["nick"] = Nicknames.Get(id) ?? "", ["here"] = DiscordRpc.Member(id) != null || IsMe(id) });
        }
        if (DiscordRpc.UserId is { } me) Add(me, DiscordRpc.DiscordName(me) ?? DiscordRpc.UserName ?? "You");
        foreach (var m in DiscordRpc.Members) Add(m.Id, DiscordRpc.DiscordName(m.Id) ?? m.Name);
        foreach (var (id, entry) in Nicknames.List()) Add(id, entry.Discord);
        return list;
    }

    private static async Task OnPi(Ctx c, JsonObject p)
    {
        // Your own names for people are shared by every Discord dial and key.
        if (p["rename"] is JsonObject rename && rename["id"]?.GetValue<string>() is { Length: > 0 } renameId)
        {
            DiscordRpc.Rename(renameId, rename["name"]?.GetValue<string>() ?? "");
            foreach (var x in Contexts.Values) x.KeyHash = null;
            await RenderAll();
            await SendPi(c);
            return;
        }
        // Shared too: mute while Claude listens.
        if (p["autoMute"] is JsonValue autoMute)
        {
            AutoMute.Set(autoMute.GetValue<bool>());
            await RenderAll();
            await SendPi(c);
            return;
        }
        // The login is shared by every Discord dial and key.
        if (p["discordMode"] is JsonValue mode)
        {
            DiscordRpc.SetMode(mode.ToString());
            await RenderAll();
            await SendPi(c);
            return;
        }
        if (p["discordApp"] is JsonObject app)
        {
            DiscordRpc.SetApplication(app["clientId"]?.GetValue<string>() ?? "", app["secret"]?.GetValue<string>() ?? "");
            await SendPi(c);
            return;
        }
        if (p["discordLogin"] != null)
        {
            // Discord asks you to allow the app; that can take a while, so outside the gate.
            var id = c.Id;
            _ = Task.Run(async () =>
            {
                await DiscordRpc.EnsureAsync(interactive: true, again: true);
                await Locked(async () =>
                {
                    await RenderAll();
                    if (Contexts.TryGetValue(id, out var x)) await SendPi(x, refreshLists: true);
                });
            });
            await SendPi(c);
            return;
        }
        if (p["discordLogout"] != null)
        {
            DiscordRpc.LogOut();
            await RenderAll();
            await SendPi(c);
            return;
        }
        // The Matching background window: the picture, and saving it.
        if (p["backgroundPreview"] != null)
        {
            await Send(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action, ["payload"] = new JsonObject { ["background"] = BackgroundPreview(DialsOf(c)) } });
            return;
        }
        if (p["saveBackground"] != null)
        {
            var saved = SaveBackground(DialsOf(c));
            await Send(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action, ["payload"] = new JsonObject { ["backgroundSaved"] = saved ?? "" } });
            return;
        }
        // The Look window: how the dial would look with the settings being tried there.
        if (p["lookPreview"] is JsonObject draft)
        {
            // Your servers (for their logos) and the calls you chose, when the dial has not loaded them yet.
            if (DiscordRpc.Connected && _servers == null && await DiscordRpc.ServerList() is { } servers)
            {
                _servers = servers.Select(s => new LobbyServer(s.Id, s.Name, s.Icon)).ToList();
                _serversAt = DateTime.UtcNow;
            }
            if (DiscordRpc.Connected)
                foreach (var guild in ChosenCalls(c).Select(x => x.Guild).Where(g => g.Length > 0).Distinct().Take(4))
                    if (!CallsByGuild.ContainsKey(guild) && await DiscordRpc.VoiceCalls(guild) is { } found)
                        CallsByGuild[guild] = (found.Select(x => new LobbyCall(x.Id, x.Name, x.People)).ToList(), DateTime.UtcNow);
            await Send(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action, ["payload"] = new JsonObject { ["lookPreviews"] = LookPreviews(c, draft) } });
            return;
        }
        // "Same look on": this page, this profile or everywhere, for the dials of all your plugins: the size and the color ring.
        if (p[DialSize.AllKey]?.GetValue<string>() is "panel" or "full")
        {
            var look = new JsonObject { ["ring"] = Str(c, "ring", "app") };
            if (!DialSize.SetAll(p[DialSize.AllKey]!.GetValue<string>(), p[DialSize.ScopeKey]?.GetValue<string>(), c.Settings, look))
                await ShowOverlay(c, "Page not found yet, try again");
            // This dial has the look already ("lookSyncAt").
            await Send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
            foreach (var x in Contexts.Values) x.Sent.Clear();
            await RenderAll();
            await SendPi(c);
            return;
        }
        // Reset: one section, or the whole dial (its id stays, and so does which shared look it took, so a reset does not bring that back).
        if (p["reset"]?.GetValue<string>() is { } part)
        {
            string[] keys = part switch
            {
                "controls" => new[] { "controls", "step", "pressTurn", "volumeVia", "singleAction", "doubleAction", "tripleAction", "holdAction", "tapAction", "doubleTapAction", "touchHoldAction" },
                "look" => new[] { "serverLogo", "lobbyStyle", "size", "sizeAt", "talkColor", "ring", "keyStyle", "keyColor" },
                _ => c.Settings.Select(x => x.Key).Where(k => k != DialSize.IdKey && k != DialSize.LookSyncKey).ToArray(),
            };
            foreach (var k in keys) c.Settings.Remove(k);
            // A reset dial starts like a new one, also when it had changed gestures before.
            if (c.Encoder && part is "controls" or "all") SetNewDialControls(c.Settings);
            await Send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
            ChosenPerson.Remove(c.Id);
            c.BrowseGuild = null; c.BrowseAt = 0; c.Picking = false; c.KeyHash = null; c.Sent.Clear();
            await Render(c);
            await SendPi(c);
            return;
        }
        if (p["discordRefresh"] != null) { await SendPi(c, refreshLists: true); return; }
        // The Selected calls window opened (your servers) or opened a server (its calls).
        if (p["loadCalls"]?.GetValue<string>() is { } loadGuild)
        {
            if (DiscordRpc.Connected && _guilds.Count == 0) _guilds = await DiscordRpc.Guilds();
            if (DiscordRpc.Connected && loadGuild.Length > 0) ChannelsByGuild[loadGuild] = await DiscordRpc.Channels(loadGuild);
            await SendPi(c);
            return;
        }

        bool changed = false;
        foreach (var (key, node) in p.ToList())
            if (Fields.Contains(key) && (node is JsonValue || key == "calls" && node is JsonArray)) { c.Settings[key] = node.DeepClone(); changed = true; }
        if (!changed) { await SendPi(c); return; }
        await Send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
        if (p["turn"] != null) ChosenPerson.Remove(c.Id);
        if (p["guildId"] != null || p["calls"] != null) { c.BrowseGuild = null; c.BrowseAt = 0; c.Picking = false; }
        c.KeyHash = null;
        await Render(c);
        await SendPi(c, refreshLists: p["guildId"] != null || p["textGuildId"] != null);
    }
}
