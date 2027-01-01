using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace PS5Plugin;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public JsonObject Settings { get; set; } = new();
    public string? LastImage;
    public string? LayoutSet; // the layout last sent
    public int Column;
    /// <summary>A Look window preview: the console's state to draw (else the real one).</summary>
    public Ps5State? Preview;
    public CancellationTokenSource? Hold;
    public bool HoldFired, RotatedWhileDown;
    public int Clicks;
    public CancellationTokenSource? ClickTimer;
    public readonly DialStack.DoubleTap Taps = new();
    public string? Overlay;
    public string SdTitle = ""; // the title typed in Stream Deck itself
    public DateTime OverlayUntil;
    public DateTime DiscordUntil; // just turned Discord: show its level, with a white bar
}

internal static partial class Program
{
    // An own icon in this spot is used by default; otherwise a drawn controller.
    private static readonly string DefaultIcon = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OBS Stream", "icons", "ps5.png");
    private static readonly ClientWebSocket Ws = new();
    private static readonly SemaphoreSlim Gate = new(1, 1), SendLock = new(1, 1);
    private static readonly Dictionary<string, Ctx> Contexts = new();
    private static readonly Audio Sound = new();
    private static readonly Obs Obs = new();
    private static readonly Detector Ps5 = new();
    private static DateTime _startedObs = DateTime.MinValue;
    private static string? _piContext;

    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder. Anything we launch (Steam, a game, Spotify, Chrome)
        // inherits that working folder and keeps it locked for as long as it runs, so Stream Deck can then
        // neither remove nor update the plugin. Work from the user folder instead (all our files use full paths).
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (Arg("--assets") is { } assets) { Art.WriteAssets(assets); return 0; }
        if (Arg("--mark") is { } mark) { Art.MarkPreview(mark); return 0; }
        GameVolume.PanelArt.Log = Log.Write;
        GameVolume.TouchStrip.Log = Log.Write;
        GameVolume.DialSize.Logger = Log.Write;
        if (Arg("--preview") is { } preview) { Art.Preview(preview, File.Exists(DefaultIcon) ? DefaultIcon : null); return 0; }
        if (Arg("--picture-test") is { } pictureOut)
        {
            // Diagnostic: the Picture backdrop with the color ring of each console (on), and the PlayStation one off; Full size.
            using var sheet = new System.Drawing.Bitmap(400, 1000);
            using (var g = System.Drawing.Graphics.FromImage(sheet))
            {
                var icon = File.Exists(DefaultIcon) ? DefaultIcon : null;
                var rows = ConsoleKind.All.Select(x => (k: x, on: true)).Append((k: ConsoleKind.All[0], on: false)).ToList();
                for (int i = 0; i < rows.Count; i++)
                    foreach (var url in new[] { Art.Picture(icon, rows[i].on, rows[i].k, rows[i].k.Light), GameVolume.PanelArt.Ring(rows[i].k.Color, false, rows[i].on ? 1f : 0.4f) })
                    {
                        using var pic = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
                        using var b = new System.Drawing.Bitmap(pic);
                        g.DrawImage(b, 0, i * 200, 400, 200);
                    }
            }
            sheet.Save(pictureOut);
            return 0;
        }
        if (Arg("--card-test") is { } cardOut) { await CardTest(cardOut, Arg("--card")); return 0; }
        Log.Reset();
        if (Arg("--probe") is { } probe) { await Probe(probe); return 0; }

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var reg = Arg("-registerEvent");
        if (port == null || uuid == null || reg == null) return 1;

        await Ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), CancellationToken.None);
        await Send(new JsonObject { ["event"] = reg, ["uuid"] = uuid });
        _ = Task.Run(SlowLoop);
        _ = Task.Run(FastLoop);
        _ = Stack.RunAsync();

        var buffer = new byte[1 << 16];
        using var ms = new MemoryStream();
        while (Ws.State == WebSocketState.Open)
        {
            ms.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                r = await Ws.ReceiveAsync(buffer, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close) return 0;
                ms.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);
            var message = JsonNode.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length))!.AsObject();
            await Locked(() => Handle(message));
        }
        return 0;
    }

    /// <summary>Command-line check without Stream Deck: writes what the plugin sees for 20 seconds.</summary>
    private static async Task Probe(string file)
    {
        var sb = new StringBuilder();
        for (int t = 0; t < 10 && !Obs.Connected; t++) { await Obs.EnsureConnected(); await Task.Delay(1000); }
        var big = await Obs.Request("GetSourceScreenshot", new JsonObject { ["sourceName"] = "PS5 beeld", ["imageFormat"] = "png", ["imageWidth"] = 320, ["imageHeight"] = 180 });
        if (big?["imageData"]?.GetValue<string>() is { } img)
            File.WriteAllBytes(file + ".png", Convert.FromBase64String(img[(img.IndexOf(',') + 1)..]));
        for (int i = 0; i < 8; i++)
        {
            await Obs.EnsureConnected();
            Sound.Refresh();
            for (int k = 0; k < 10; k++) { Ps5.Sample(Sound.InputPeak); await Task.Delay(200); }
            await Ps5.Update(Obs, Sound, "PS5 beeld", "PS5 geluid");
            sb.AppendLine($"{DateTime.Now:HH:mm:ss} obs={Obs.Connected} err={Obs.LastError} state={Ps5.State} detail={Ps5.Detail} video={Ps5.VideoFound} audio={Ps5.AudioFound} vol={Sound.Volume} mute={Sound.Muted} peak={Sound.InputPeak}");
            File.WriteAllText(file, sb.ToString());
        }
    }

    private static async Task Locked(Func<Task> f)
    {
        await Gate.WaitAsync();
        try { await f(); }
        catch (Exception e) { Log.Write("error: " + e); }
        finally { Gate.Release(); }
    }

    private static readonly DialStack.StackLink Stack = new("com.stan.ps5", m => Locked(() => Handle(m)), Log.Write);

    private static async Task Send(JsonObject o)
    {
        if (Captured(o) || Stack.Route(o)) return;
        var bytes = Encoding.UTF8.GetBytes(o.ToJsonString());
        await SendLock.WaitAsync();
        try { if (Ws.State == WebSocketState.Open) await Ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { SendLock.Release(); }
    }

    private static string Str(Ctx c, string key, string fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : fallback;

    private static bool Bool(Ctx c, string key, bool fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    private static int Int(Ctx c, string key, int fallback) =>
        c.Settings[key] is JsonValue v && (v.TryGetValue<int>(out var i) || (v.TryGetValue<string>(out var s) && int.TryParse(s, out i))) ? i : fallback;

    private static string VideoSource => Contexts.Values.Select(c => Str(c, "videoSource", "")).FirstOrDefault(s => s.Length > 0) ?? "PS5 beeld";
    private static string AudioSource => Contexts.Values.Select(c => Str(c, "audioSource", "")).FirstOrDefault(s => s.Length > 0) ?? "PS5 geluid";

    // Sound through: OBS (the default) or Windows, per dial. With Windows the dial works on the chosen capture card itself.
    private static readonly Dictionary<string, WindowsCard> Cards = new(); // by device id; only under the lock
    private static volatile WindowsCard[] _cardList = []; // the same, for the fast loop

    private static bool ThroughWindows(Ctx c) => Str(c, "soundVia", "obs") == "windows";

    private static WindowsCard? Card(Ctx c) => Cards.GetValueOrDefault(Str(c, "card", "")) ?? Cards.GetValueOrDefault(CardByName(c) ?? "");

    /// <summary>In another USB port a card gets a new id, so the name also counts.</summary>
    private static string? CardByName(Ctx c) => Str(c, "cardName", "") is { Length: > 0 } name ? _devices.FirstOrDefault(d => d.Name == name).Id : null;

    private static List<(string Id, string Name)> _devices = new();

    /// <summary>Opens the cards the dials use and closes the ones that are gone or no longer used.</summary>
    private static void RefreshCards()
    {
        var dials = Contexts.Values.Where(ThroughWindows).ToList();
        _devices = dials.Count > 0 || _piContext != null ? WindowsCard.All() : new();
        var wanted = dials.Select(c => _devices.Any(d => d.Id == Str(c, "card", "")) ? Str(c, "card", "") : CardByName(c)).OfType<string>().ToHashSet();
        var gone = Cards.Where(x => !wanted.Contains(x.Key)).ToList();
        foreach (var (id, _) in gone) Cards.Remove(id);
        foreach (var id in wanted)
            if (!Cards.ContainsKey(id) && WindowsCard.Open(id) is { } card) Cards[id] = card;
        _cardList = Cards.Values.ToArray();
        foreach (var (_, card) in gone) card.Dispose();
    }

    private static bool HasSound(Ctx c)
    {
        if (ThroughWindows(c))
        {
            if (Card(c) == null) RefreshCards();
            return Card(c)?.Volume != null;
        }
        if (!Sound.HasSessions) Sound.Refresh();
        return Sound.HasSessions;
    }

    private static float? VolumeOf(Ctx c) => ThroughWindows(c) ? Card(c)?.Volume : Sound.HasSessions ? Sound.Volume : null;
    private static bool MutedOf(Ctx c) => ThroughWindows(c) ? Card(c)?.Muted == true : Sound.HasSessions && Sound.Muted;
    private static void SetVolume(Ctx c, float v) { if (ThroughWindows(c)) Card(c)?.SetVolume(v); else Sound.SetVolume(v); }
    private static void SetMute(Ctx c, bool m) { if (ThroughWindows(c)) Card(c)?.SetMute(m); else Sound.SetMute(m); }
    private static Ps5State StateOf(Ctx c) => ThroughWindows(c) ? Card(c)?.State ?? Ps5State.Unknown : Ps5.State;
    private static string NoSound(Ctx c) => ThroughWindows(c) ? (Str(c, "card", "").Length == 0 ? "Choose card" : _devices.Any(d => d.Id == Str(c, "card", "")) ? "No volume control" : "Card not found") : Obs.Running ? "No audio" : "OBS not running";

    /// <summary>Command-line check of a card without Stream Deck. With --card (part of its name) it also tries the volume and mute, and puts them back.</summary>
    private static async Task CardTest(string file, string? name)
    {
        var sb = new StringBuilder();
        foreach (var d in WindowsCard.All()) sb.AppendLine($"{d.Name} | {d.Id}");
        if (name != null && WindowsCard.All().FirstOrDefault(d => d.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).Id is { } id && WindowsCard.Open(id) is { } card)
        {
            float before = card.Volume ?? 1f; bool muted = card.Muted;
            sb.AppendLine($"before: volume={before} mute={muted} peak={card.Peak}");
            try
            {
                foreach (var v in new[] { 0.35f, 0.4f, 0.7f }) { card.SetVolume(v); using var again = WindowsCard.Open(id); sb.AppendLine($"set {v}: dial={card.Volume} windows={again?.Volume}"); }
                card.SetMute(!muted); sb.AppendLine($"mute toggled: {card.Muted}");
            }
            finally { card.SetVolume(before); card.SetMute(muted); }
            for (int i = 0; i < 15; i++) { card.Sample(); await Task.Delay(100); }
            card.Decide();
            sb.AppendLine($"after: volume={card.Volume} mute={card.Muted} peak={card.Peak} state={card.State}");
            card.Dispose();
        }
        File.WriteAllText(file, sb.ToString());
    }

    /// <summary>Every 2 s: OBS connection, audio sessions and whether the PS5 is on.</summary>
    private static async Task SlowLoop()
    {
        while (Ws.State == WebSocketState.Open)
        {
            try
            {
                if (Contexts.Count > 0)
                {
                    bool useObs = Contexts.Values.ToList().Any(x => !ThroughWindows(x));
                    if (useObs) await Obs.EnsureConnected();
                    var before = Ps5.State;
                    await Locked(async () =>
                    {
                        Sound.Refresh();
                        RefreshCards();
                        foreach (var card in Cards.Values) card.Decide();
                        if (useObs) await Ps5.Update(Obs, Sound, VideoSource, AudioSource);
                        if (Ps5.State != before) Log.Write($"ps5: {before} -> {Ps5.State} ({Ps5.Detail})");
                        foreach (var d in Contexts.Values.ToList())
                            if (TakeLook(d)) await Send(new JsonObject { ["event"] = "setSettings", ["context"] = d.Id, ["payload"] = d.Settings.DeepClone() });
                        await RenderAll();
                        if (_piContext != null && Contexts.TryGetValue(_piContext, out var pi)) await SendPi(pi);
                    });
                }
            }
            catch (Exception e) { Log.Write("slow loop: " + e.Message); }
            await Task.Delay(2000);
        }
    }

    /// <summary>Several times a second: the sound level, for the on/off check.</summary>
    private static async Task FastLoop()
    {
        while (Ws.State == WebSocketState.Open)
        {
            try
            {
                foreach (var card in _cardList) card.Sample();
                if (Contexts.Count > 0 && Obs.Running)
                {
                    var peak = Sound.InputPeak;
                    Ps5.Sample(peak);
                }
            }
            catch (Exception e) { Log.Write("fast loop: " + e.Message); }
            await Task.Delay(150);
        }
    }

    private static async Task RenderAll()
    {
        foreach (var c in Contexts.Values.ToList()) await Render(c);
    }

    private static async Task Handle(JsonObject m)
    {
        var ev = m["event"]?.GetValue<string>();
        var id = m["context"]?.GetValue<string>();
        var payload = m["payload"] as JsonObject;

        if (id != null && ev is ("willAppear" or "willDisappear")) GameVolume.BoldDial.Gone(id);
        if (ev == "willAppear" && id != null)
        {
            var added = new Ctx { Id = id, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(), Column = (int?)payload?["coordinates"]?["column"] ?? 0 };
            Contexts[id] = added;
            if (GameVolume.DialSize.EnsureId(added.Settings) | TakeLook(added))
                await Send(new JsonObject { ["event"] = "setSettings", ["context"] = id, ["payload"] = added.Settings.DeepClone() });
            Sound.Refresh();
            if (ThroughWindows(added)) RefreshCards();
            await Render(added);
            return;
        }
        if (ev == "willDisappear" && id != null) { if (Contexts.Remove(id, out var gone)) gone.Taps.Cancel(); return; }
        if (id == null || !Contexts.TryGetValue(id, out var c)) return;

        switch (ev)
        {
            case "titleParametersDidChange":
                c.SdTitle = payload?["title"]?.GetValue<string>()?.Trim() ?? "";
                Log.Write($"stream deck title: \"{c.SdTitle}\"");
                c.LastImage = null;
                await Render(c);
                break;
            case "didReceiveSettings":
                c.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (GameVolume.DialSize.EnsureId(c.Settings))
                    await Send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
                Ps5.Reset();
                c.LastImage = null;
                await Render(c);
                break;
            case "dialRotate":
                await Rotate(c, payload!["ticks"]!.GetValue<int>(), payload["pressed"]?.GetValue<bool>() ?? false);
                break;
            case "dialDown":
                c.HoldFired = false; c.RotatedWhileDown = false;
                c.ClickTimer?.Cancel(); c.ClickTimer = null;
                if (c.Clicks == 0 && Gesture(c, "hold") != "none") StartHold(c);
                break;
            case "dialUp":
                c.Hold?.Cancel(); c.Hold = null;
                if (c.HoldFired || c.RotatedWhileDown) { c.Clicks = 0; break; }
                c.Clicks++;
                // Without a double-click gesture a press acts at once.
                if (c.Clicks >= 2 || Gesture(c, "press2") == "none")
                {
                    var key = c.Clicks >= 2 ? "press2" : "press1";
                    c.Clicks = 0;
                    await Do(c, Gesture(c, key));
                }
                else
                {
                    var cts = c.ClickTimer = new CancellationTokenSource();
                    _ = Task.Run(async () =>
                    {
                        try { await Task.Delay(300, cts.Token); } catch (OperationCanceledException) { return; }
                        await Locked(async () =>
                        {
                            if (cts.IsCancellationRequested) return;
                            c.ClickTimer = null; c.Clicks = 0;
                            await Do(c, Gesture(c, "press1"));
                        });
                    });
                }
                break;
            case "stackCancel":
                // In a Hold Dial Stack: this press became the hold that goes to the next dial.
                c.Hold?.Cancel(); c.Hold = null;
                c.ClickTimer?.Cancel(); c.ClickTimer = null; c.Clicks = 0;
                break;
            case "touchTap":
                if (payload?["hold"]?.GetValue<bool>() == true) { c.Taps.Cancel(); await Do(c, Gesture(c, "touchHold")); }
                else await c.Taps.Tap(() => Do(c, Gesture(c, "tap")), Gesture(c, "tap2") == "none" ? null : () => Do(c, Gesture(c, "tap2")), Locked);
                break;
            case "propertyInspectorDidAppear":
                _piContext = c.Id;
                await SendPi(c);
                break;
            case "propertyInspectorDidDisappear":
                if (_piContext == c.Id) _piContext = null;
                break;
            case "sendToPlugin":
                await OnPi(c, payload ?? new());
                break;
        }
    }

    private static void StartHold(Ctx c)
    {
        var cts = new CancellationTokenSource();
        c.Hold = cts;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(600, cts.Token); } catch (OperationCanceledException) { return; }
            await Locked(async () =>
            {
                if (cts.IsCancellationRequested || c.RotatedWhileDown) return;
                c.HoldFired = true;
                await Do(c, Gesture(c, "hold"));
            });
        });
    }

    private static async Task Rotate(Ctx c, int ticks, bool pressed)
    {
        if (pressed) c.RotatedWhileDown = true;
        // Without OBS, Discord's volume does not depend on the capture card.
        if (pressed && ThroughWindows(c) && Str(c, "pressedTurn", "discord") != "fine") { await TurnDiscord(c, ticks); return; }
        if (!HasSound(c)) { await Flash(c, NoSound(c)); return; }
        if (pressed && Str(c, "pressedTurn", "discord") != "fine") { await TurnDiscord(c, ticks); return; }
        int step = pressed ? 1 : Math.Clamp(Int(c, "step", 5), 1, 25);
        int now = (int)Math.Round((VolumeOf(c) ?? 0f) * 100f);
        // snap to the step grid so the numbers stay round
        int next = ticks > 0 ? (now / step + ticks) * step : ((now + step - 1) / step + ticks) * step;
        next = Math.Clamp(next, 0, 100);
        SetVolume(c, next / 100f);
        if (ticks > 0 && MutedOf(c)) SetMute(c, false);
        await RenderAll();
    }

    /// <summary>
    /// Pressed turn: Discord's volume (its own entry in the Windows volume mixer, so only what you hear).
    /// Meanwhile the dial shows Discord's level instead of the PlayStation's.
    /// </summary>
    private static async Task TurnDiscord(Ctx c, int ticks)
    {
        if (!Sound.HasDiscord) Sound.Refresh();
        if (!Sound.HasDiscord) { Log.Write("discord: no audio session"); await Flash(c, "No Discord"); return; }
        int step = Math.Clamp(Int(c, "discordStep", 5), 1, 25);
        int now = (int)Math.Round((Sound.DiscordVolume ?? 1f) * 100f);
        int next = ticks > 0 ? (now / step + ticks) * step : ((now + step - 1) / step + ticks) * step;
        next = Math.Clamp(next, 0, 100);
        Sound.SetDiscordVolume(next / 100f);
        c.DiscordUntil = DateTime.UtcNow.AddSeconds(2);
        await Flash(c, "Discord");
    }

    /// <summary>What a gesture does: mute (or start OBS), discord (mute Discord), default (default volume) or none.
    /// These fallbacks are the defaults (also step 5, pressedTurn discord, discordStep 5, defaultVolume 70, accents on);
    /// pi.html shows what SendPi reports, so they live only here. They match the user's own dial, so no settings version is needed.</summary>
    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none" : Str(c, key, key switch
    {
        "press1" or "tap" => "mute",
        "hold" or "touchHold" => "default",
        _ => "none",
    });

    private static Task Do(Ctx c, string gesture) => gesture switch
    {
        "mute" => Press(c),
        "discord" => ToggleDiscord(c),
        "default" => ResetVolume(c),
        _ => Task.CompletedTask,
    };

    private static async Task ToggleDiscord(Ctx c)
    {
        if (!Sound.HasDiscord) Sound.Refresh();
        if (Sound.DiscordMuted is not { } muted) { await Flash(c, "No Discord"); return; }
        Sound.SetDiscordMute(!muted);
        await Flash(c, muted ? "Discord on" : "Discord muted");
    }

    private static async Task Press(Ctx c)
    {
        if (!ThroughWindows(c) && !Obs.Running)
        {
            if (DateTime.UtcNow - _startedObs < TimeSpan.FromSeconds(15)) { await Flash(c, "Starting OBS…"); return; }
            _startedObs = DateTime.UtcNow;
            await Flash(c, Obs.Start() ? "Starting OBS…" : "OBS not found", 6);
            return;
        }
        if (!HasSound(c)) { await Flash(c, NoSound(c)); return; }
        SetMute(c, !MutedOf(c));
        await RenderAll();
    }

    private static async Task ResetVolume(Ctx c)
    {
        if (!HasSound(c)) { await Flash(c, NoSound(c)); return; }
        int target = Math.Clamp(Int(c, "defaultVolume", 70), 0, 100);
        SetVolume(c, target / 100f);
        SetMute(c, false);
        await Flash(c, $"Default {target}%");
    }

    private static async Task Flash(Ctx c, string text, int seconds = 2)
    {
        c.Overlay = text;
        c.OverlayUntil = DateTime.UtcNow.AddSeconds(seconds);
        await Render(c);
    }

    /// <summary>
    /// Built like the Spotify player dial: cover top left with the name beside it, a label bottom left,
    /// the percentage bottom right and the volume bar where Spotify has its timeline.
    /// On or off shows through colour only: blue cover and bar when on, grey when off.
    /// </summary>
    private static async Task Render(Ctx c)
    {
        if (c.Overlay != null && DateTime.UtcNow >= c.OverlayUntil) c.Overlay = null;
        if (c.Preview == null && GameVolume.BoldDial.On(c.Id, c.Settings))
        {
            c.LayoutSet = c.LastImage = null; // for when it gets its own look back
            GameVolume.BoldDial.Show(c.Id, c.Settings, Send, BoldOf(c));
            return;
        }
        // Look → Style: Player (cover top left, like the Spotify player) or Picture (the console's color and icon across the screen).
        bool picture = Str(c, "look", "player") == "picture";
        var layout = picture ? "layouts/ps5-picture.json" : "layouts/ps5.json";
        if (c.LayoutSet != layout)
        {
            c.LayoutSet = layout;
            c.LastImage = null;
            await Send(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }
        var kind = ConsoleKind.Of(Str(c, "console", "ps5"));
        bool panel = GameVolume.DialSize.IsPanel(c.Settings);
        var state = c.Preview ?? StateOf(c);
        bool on = state == Ps5State.On;
        bool closed = state == Ps5State.ObsClosed;
        bool discordShown = DateTime.UtcNow < c.DiscordUntil && Sound.HasDiscord;
        int? volume = discordShown ? (int)Math.Round((Sound.DiscordVolume ?? 0f) * 100f)
            : VolumeOf(c) is { } v ? (int)Math.Round(v * 100f) : null;
        bool muted = !discordShown && MutedOf(c);
        if (c.Preview != null) { volume ??= 60; muted = false; }
        // The title typed in Stream Deck wins, then the one in our own settings.
        var name = c.SdTitle.Length > 0 ? c.SdTitle : Str(c, "title", kind.Name);
        var iconPath = Str(c, "icon", File.Exists(DefaultIcon) ? DefaultIcon : "");
        string? icon = iconPath.Length > 0 ? iconPath : null;

        // Bottom left says what the bar shows; a short message (such as "Default 70%") replaces it briefly.
        // Under the name: whether the capture card gets a signal from the PlayStation.
        string status = state switch
        {
            Ps5State.On => "On",
            Ps5State.Off => "Off",
            _ when ThroughWindows(c) && c.Preview == null && Card(c) == null => NoSound(c),
            _ when muted => "Muted",
            _ => "Checking…",
        };
        if (c.Overlay != null) status = c.Overlay; // short messages such as "Default 70%"

        var payload = new JsonObject
        {
            // Size Full: black under everything, so nothing of the touch-strip background shows through.
            ["base"] = new JsonObject { ["opacity"] = panel ? 0 : 1 },
            ["name"] = new JsonObject { ["value"] = name, ["color"] = on ? "#FFFFFF" : "#8C8C8C" },
            ["status"] = new JsonObject { ["value"] = status },
            // Loudspeaker, with a cross when muted.
            // Small PlayStation badge on the cover corner, like the YouTube and Spotify logos on the media dials.
            ["speaker"] = new JsonObject { ["value"] = Art.Loudspeaker(muted), ["opacity"] = on ? 1 : 0.5 },
            ["percent"] = new JsonObject { ["value"] = volume == null ? "—" : $"{volume}%", ["color"] = on && !muted ? "#FFFFFF" : "#8C8C8C" },
            // PlayStation blue, like Spotify green / YouTube red on the media dials; grey when off or muted.
            ["progress"] = new JsonObject { ["value"] = volume ?? 0, ["bar_fill_c"] = on && !muted && Bool(c, "accentBar", true) && !discordShown ? kind.Color : "#FFFFFF", ["opacity"] = muted ? 0.3 : on ? 1 : 0.4 },
            // Look → Color ring: a line in the console's color on the edge of the panel or screen; faint while the console is
            // off, a little stronger over the black Open OBS screen.
            ["ring"] = new JsonObject { ["value"] = GameVolume.PanelArt.Ring(GameVolume.PanelArt.RingColor(Str(c, "ring", "app"), kind.Color), panel, on ? 1f : closed ? 0.7f : 0.4f) },
            // Look → Size: Panel (default) cuts the cover to the touch-strip background's rounded panel.
            ["overlay"] = new JsonObject
            {
                ["value"] = GameVolume.DialSize.IsPanel(c.Settings)
                    ? GameVolume.PanelArt.Cut(Art.ObsClosed(icon), new System.Drawing.Rectangle(0, 0, 200, 100), AppContext.BaseDirectory)
                    : Art.ObsClosed(icon),
                ["opacity"] = closed && c.Overlay == null ? 1 : 0,
            },
        };
        if (picture)
            payload["backdrop"] = panel
                ? GameVolume.PanelArt.Cut(Art.Picture(icon, on, kind, GlowColor(c, kind)), new System.Drawing.Rectangle(0, 0, 200, 100), AppContext.BaseDirectory)
                : Art.Picture(icon, on, kind, GlowColor(c, kind));
        else
        {
            payload["artwork"] = Art.Tile(icon, on, kind);
            // Small PlayStation mark on the cover corner, like the YouTube and Spotify logos on the media dials (PlayStation only).
            payload["badge"] = new JsonObject { ["value"] = Art.Badge(), ["opacity"] = kind.Mark && Bool(c, "accentLogo", true) ? (on ? 1 : 0.5) : 0 };
        }
        var json = payload.ToJsonString();
        if (json == c.LastImage) return;
        c.LastImage = json;
        await Send(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private static GameVolume.BoldModel BoldOf(Ctx c)
    {
        var state = StateOf(c); var kind = ConsoleKind.Of(Str(c, "console", "ps5"));
        if (state == Ps5State.ObsClosed) return GameVolume.BoldDial.Closed("OBS", GameVolume.BoldArt.AppIcon(Obs.Exe), Obs.Exe == null ? "Not installed" : "Press to open");
        bool on = state == Ps5State.On, discord = DateTime.UtcNow < c.DiscordUntil && Sound.HasDiscord, muted = !discord && MutedOf(c);
        int? volume = discord ? (int)Math.Round((Sound.DiscordVolume ?? 0f) * 100f) : VolumeOf(c) is { } v ? (int)Math.Round(v * 100f) : null;
        string off = state == Ps5State.Off ? "Off" : ThroughWindows(c) && Card(c) == null ? NoSound(c) : "Checking…";
        var own = Str(c, "icon", "") is { Length: > 0 } file ? GameVolume.BoldArt.Load(file) : null;
        return Bold.Dial(c.SdTitle.Length > 0 ? c.SdTitle : Str(c, "title", kind.Name), GameVolume.BoldArt.Hex(Str(c, "ring", "app") is { Length: 7 } ring ? ring : kind.Color), on, discord, volume, muted, c.Overlay, off, own);
    }

    /// <summary>"Same look on": this dial's look in the shared words of <see cref="GameVolume.DialSize.Shared"/>.</summary>
    private static JsonObject SharedLook(Ctx c) => new()
    {
        ["style"] = Str(c, "look", "player") == "picture" ? "picture" : "player",
        ["ring"] = Str(c, "ring", "app"),
        ["glow"] = Str(c, "glow", "app"),
        ["accentTimeline"] = Bool(c, "accentBar", true),
        ["accentLogo"] = Bool(c, "accentLogo", true),
    };

    /// <summary>Takes a "Same look on" from another dial into this one's settings; true when they changed (save them).</summary>
    private static bool TakeLook(Ctx c)
    {
        var before = c.Settings[GameVolume.DialSize.LookSyncKey]?.ToJsonString();
        if (GameVolume.DialSize.TakeLook(c.Settings) is not { } look)
            return c.Settings[GameVolume.DialSize.LookSyncKey]?.ToJsonString() != before;
        if (GameVolume.DialSize.Text(look, "style") is { } style) c.Settings["look"] = style == "picture" ? "picture" : "player";
        if (GameVolume.DialSize.Text(look, "ring") is { } ring) c.Settings["ring"] = ring;
        if (GameVolume.DialSize.Text(look, "glow") is { } glow) c.Settings["glow"] = glow;
        if (GameVolume.DialSize.Flag(look, "accentTimeline") is { } bar) c.Settings["accentBar"] = bar;
        if (GameVolume.DialSize.Flag(look, "accentLogo") is { } logo) c.Settings["accentLogo"] = logo;
        c.LastImage = null;
        Log.Write("same look: " + look.ToJsonString());
        return true;
    }

    /// <summary>Look → Glow of the Picture style: "app" (the console's color, the default), "white", "off" or "#RRGGBB".</summary>
    private static string? GlowColor(Ctx c, ConsoleKind kind) => Str(c, "glow", "app") switch
    {
        "off" => null,
        "white" => "#FFFFFF",
        { Length: 7 } own when own[0] == '#' => own,
        _ => kind.Light,
    };

    private static async Task OnPi(Ctx c, JsonObject p)
    {
        if (p["lookPreview"] is JsonObject draft)
        {
            await Send(new JsonObject
            {
                ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
                ["payload"] = new JsonObject { ["lookPreviews"] = await LookPreviews(c, draft) },
            });
            return;
        }
        if (p["iconLib"] != null)
        {
            await Send(new JsonObject
            {
                ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
                ["payload"] = new JsonObject { ["iconLibrary"] = IconLibrary.All() },
            });
            return;
        }
        if (p["soundPanel"] != null)
        {
            // The Recording tab of the classic Sound window: the card's Properties there have "Listen to this device".
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("rundll32.exe", "shell32.dll,Control_RunDLL mmsys.cpl,,1") { UseShellExecute = true }); }
            catch (Exception e) { Log.Write("sound window: " + e.Message); }
            return;
        }
        bool changed = false;
        // All dials: every dial of the user's plugins takes this size (the slow loop re-renders the others).
        if ((string?)p[GameVolume.DialSize.AllKey] is { } all)
        {
            GameVolume.DialSize.SetAll(all, (string?)p[GameVolume.DialSize.ScopeKey], c.Settings, SharedLook(c));
            changed = true;
            await RenderAll();
        }
        // Reset to defaults: clear the keys of that part, so the fallbacks below (the defaults) apply again.
        // The OBS sources are shared by all dials and never reset.
        if (p["reset"]?.GetValue<string>() is { } part)
        {
            string[] controls = { "step", "pressedTurn", "discordStep", "press1", "press2", "hold", "tap", "tap2", "touchHold", "defaultVolume" };
            string[] look = { "title", "icon", "look", "ring", "glow", "accentBar", "accentLogo", GameVolume.DialSize.Key, GameVolume.DialSize.AtKey };
            foreach (var key in part == "controls" ? controls : part == "look" ? look : part == "all" ? controls.Concat(look) : [])
                changed |= c.Settings.Remove(key);
            Log.Write($"reset {part}");
        }
        foreach (var field in new[] { "title", "icon", "console", "look", "ring", "glow", "step", "defaultVolume", "videoSource", "audioSource", "soundVia", "card", "accentBar", "accentLogo", GameVolume.DialSize.Key, GameVolume.DialSize.AtKey, "pressedTurn", "discordStep", "press1", "press2", "hold", "tap", "tap2", "touchHold" })
            if (p[field] is { } value) { c.Settings[field] = value.DeepClone(); changed = true; }
        if ((string?)p["card"] is { } chosen && _devices.FirstOrDefault(d => d.Id == chosen).Name is { } cardName) c.Settings["cardName"] = cardName;
        if (p["card"] != null || p["soundVia"] != null) RefreshCards();
        if (changed)
        {
            await Send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
            if (p["videoSource"] != null || p["audioSource"] != null) Ps5.Reset();
            c.LastImage = null;
            await Render(c);
        }
        await SendPi(c);
    }

    private static async Task SendPi(Ctx c)
    {
        string obs = !Obs.Running ? "Not running" : Obs.Connected ? "Connected" : $"Not connected{(Obs.LastError.Length > 0 ? ": " + Obs.LastError : "")}";
        string ps5 = Ps5.State switch
        {
            Ps5State.On => "On",
            Ps5State.Off => "Off",
            Ps5State.ObsClosed => "Unknown (OBS not running)",
            _ => "Checking…",
        };
        if (Ps5.Detail.Length > 0 && Ps5.State != Ps5State.ObsClosed) ps5 += $" ({Ps5.Detail})";

        if (_devices.Count == 0) _devices = WindowsCard.All();
        var cards = new JsonArray();
        foreach (var d in _devices) cards.Add(new JsonObject { ["id"] = d.Id, ["name"] = d.Name });
        var card = Card(c);
        var saved = Str(c, "card", "");
        if (saved.Length > 0 && card == null && _devices.All(d => d.Id != saved))
            cards.Insert(0, new JsonObject { ["id"] = saved, ["name"] = Str(c, "cardName", "Capture card") + " (not connected)" });
        string cardStatus = card == null ? NoSound(c) : card.Muted ? "Muted" : card.State switch
        {
            Ps5State.On => "On (sound)",
            Ps5State.Off => "Off (no sound)",
            _ => "Checking…",
        };

        var sources = new JsonArray();
        if (Obs.Connected && await Obs.Request("GetInputList") is { } list && list["inputs"] is JsonArray inputs)
            foreach (var i in inputs) if (i?["inputName"]?.GetValue<string>() is { } n) sources.Add(n);

        await Send(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
            ["payload"] = new JsonObject
            {
                ["title"] = Str(c, "title", ""),
                ["console"] = ConsoleKind.Of(Str(c, "console", "ps5")).Id,
                ["consoleName"] = ConsoleKind.Of(Str(c, "console", "ps5")).Name,
                ["look"] = Str(c, "look", "player") == "picture" ? "picture" : "player",
                ["ring"] = Str(c, "ring", "app"),
                ["glow"] = Str(c, "glow", "app"),
                ["icon"] = Str(c, "icon", File.Exists(DefaultIcon) ? DefaultIcon : ""),
                ["step"] = Int(c, "step", 5).ToString(),
                ["defaultVolume"] = Int(c, "defaultVolume", 70),
                ["accentBar"] = Bool(c, "accentBar", true),
                ["accentLogo"] = Bool(c, "accentLogo", true),
                [GameVolume.DialSize.Key] = GameVolume.DialSize.Effective(c.Settings),
                ["pressedTurn"] = Str(c, "pressedTurn", "discord") == "fine" ? "fine" : "discord",
                ["discordStep"] = Int(c, "discordStep", 5).ToString(),
                ["press1"] = Gesture(c, "press1"), ["press2"] = Gesture(c, "press2"), ["hold"] = Gesture(c, "hold"),
                ["tap"] = Gesture(c, "tap"), ["tap2"] = Gesture(c, "tap2"), ["touchHold"] = Gesture(c, "touchHold"),
                ["discordStatus"] = Sound.HasDiscord ? $"Found ({(int)Math.Round((Sound.DiscordVolume ?? 0f) * 100f)}%)" : "Not running",
                ["discordOk"] = Sound.HasDiscord,
                ["videoSource"] = Str(c, "videoSource", "PS5 beeld"),
                ["audioSource"] = Str(c, "audioSource", "PS5 geluid"),
                ["sources"] = sources,
                ["soundVia"] = ThroughWindows(c) ? "windows" : "obs",
                ["cards"] = cards, ["card"] = card?.Id ?? saved,
                ["cardStatus"] = cardStatus, ["cardOk"] = card != null, ["cardOn"] = card?.State == Ps5State.On,
                ["obsStatus"] = obs, ["obsOk"] = Obs.Connected, ["obsRunning"] = Obs.Running,
                ["ps5Status"] = ps5, ["ps5On"] = Ps5.State == Ps5State.On,
            },
        });
    }
}
