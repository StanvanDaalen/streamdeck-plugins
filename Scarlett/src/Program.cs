using System.Drawing;
using System.Drawing.Imaging;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;
using ScarlettSwitch.Core;

namespace ScarlettSwitch;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder. Anything we launch (Steam, a game, Spotify, Chrome)
        // inherits that working folder and keeps it locked for as long as it runs, so Stream Deck can then
        // neither remove nor update the plugin. Work from the user folder instead (all our files use full paths).
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        SettingsStore.LogFile = "scarlett.log";
        PanelArt.Log = SettingsStore.Log;
        TouchStrip.Log = SettingsStore.Log;
        DialSize.Logger = SettingsStore.Log;
        if (Arg("--assets") is { } dir) { Plugin.WriteAssets(dir); return 0; }
        if (Arg("--dump") is { } file) { Dump(file); return 0; }
        if (Arg("--picture-test") is { } pic)
        {
            // Diagnostic: the Picture look's background for headphones (--speakers for speakers, --icon for an own icon).
            var url = new Plugin(0, "", "").Backdrop(!args.Contains("--speakers"), !args.Contains("--offline"), Arg("--icon"), Arg("--logo"), Arg("--glow"));
            File.WriteAllBytes(pic, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            return 0;
        }

        if (Arg("--tiles-test") is { } tiles)
        {
            // Diagnostic: the Tiles picture at rest (--up 0) or turning (--up 1), headphones active (--speakers for speakers).
            var url = new Plugin(0, "", "").TilesTest(!args.Contains("--speakers"), Arg("--logo"), Arg("--glow"),
                float.Parse(Arg("--up") ?? "0", System.Globalization.CultureInfo.InvariantCulture), args.Contains("--full"));
            File.WriteAllBytes(tiles, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            return 0;
        }

        if (Arg("--split-test") is { } split)
        {
            // Diagnostic: the side-by-side Picture, headphones active (--speakers for speakers), with an optional --logo for the headphones.
            var url = new Plugin(0, "", "").SplitTest(!args.Contains("--speakers"), Arg("--logo"), Arg("--glow"), Arg("--level"));
            File.WriteAllBytes(split, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            return 0;
        }

        if (Arg("--key-test") is { } keyFile)
        {
            // Diagnostic: the key with logos (--logo headphones, --logo2 speakers) at --side 0 (headphones) to 1 (speakers).
            var url = Plugin.KeyTest(Arg("--logo"), Arg("--logo2"), float.Parse(Arg("--side") ?? "0", System.Globalization.CultureInfo.InvariantCulture), !args.Contains("--offline"));
            File.WriteAllBytes(keyFile, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            return 0;
        }

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { SettingsStore.Log("fatal: " + e); return 1; }
        return 0;
    }

    /// <summary>Diagnostic output: what the plugin sees of the Scarlett and the Windows volume.</summary>
    private static void Dump(string file)
    {
        var sb = new StringBuilder();
        var settings = Settings.Load();
        using (var outputs = new OutputController(settings))
        {
            Thread.Sleep(2500);
            sb.AppendLine($"status={outputs.Status} device={outputs.Device?.Name} port={outputs.PortName} output={outputs.Output} speakerMix={settings.SpeakerMix} headphoneMix={settings.HeadphoneMix}");
        }
        using (var master = new EndpointVolume())
        {
            master.Bind();
            sb.AppendLine($"masterVolume={master.Percent} muted={master.Muted}");
        }
        File.WriteAllText(file, sb.ToString());
    }
}

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Action { get; init; }
    public JsonObject Settings { get; set; } = new();
    public bool Encoder;
    public int Column;
    /// <summary>A Look window preview: whether the Scarlett is connected and which output is active (else the real state).</summary>
    public (bool Ready, bool Hp)? Preview;
    public string? Layout, ArtId, LastJson, KeyHash;
    public readonly Dictionary<string, string> Sent = new();

    // Click, double-click and hold detection
    public bool Pressed, HoldFired;
    public int Count, Seq;
    public readonly DialStack.DoubleTap Taps = new();
    public DateTime LastUp = DateTime.MinValue;

    // Tiles: how far the tiles have slid up (0 at rest, 1 while turning), where they are going, and until when they stay up.
    public float Up, UpTarget;
    public DateTime UpUntil = DateTime.MinValue;
    public int UpSeq;

    // Which output it shows (0 headphones, 1 speakers, in between while a switch slides); null when not drawn yet, or on a
    // key without logos. For a dial also where it is going.
    public float? Side;
    public float SideTarget;
    public int SideSeq;

    /// <summary>A key that came without any settings, and when: perhaps just placed (see NewKey).</summary>
    public DateTime? Empty;
}

/// <summary>
/// Scarlett Switch: switches a Focusrite Scarlett between speakers and headphones through Focusrite Control 2
/// (over a MIDI loopback port), and turns the Windows volume on a dial.
/// </summary>
internal sealed partial class Plugin
{
    private const string SwitchAction = "com.stan.scarlett.switch";
    private const string SpeakersAction = "com.stan.scarlett.speakers";
    private const string HeadphonesAction = "com.stan.scarlett.headphones";
    private const string Standard = "#FFFFFF", Dim = "#777777", MutedBar = "#555555";

    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly ArtworkService _art = new(new GameLibrary());
    // Started once one of the actions is placed, so an unused plugin never starts Focusrite Control.
    private Settings? _settings;
    private OutputController? _controller;
    private EndpointVolume? _master;
    private Settings _scarlett => _settings!;
    private OutputController _outputs => _controller!;
    private EndpointVolume _masterVolume => _master!;
    private string? _piContext;
    private LinkStatus? _loggedStatus;
    private bool _masterBound;
    private readonly DialStack.StackLink _stack;
    private readonly StanDialCover.CoverHost _cover;

    public Plugin(int port, string uuid, string register)
    {
        _port = port; _uuid = uuid; _register = register;
        _stack = new("com.stan.scarlett", m => WithGate(() => HandleAsync(m)), SettingsStore.Log);
        _cover = new("com.stan.scarlett", SendAsync, SettingsStore.Log);
    }

    private void EnsureStarted()
    {
        if (_controller != null) return;
        _settings = Settings.Load();
        _master = new EndpointVolume();
        _master.Changed += () => _ = WithGate(RenderAll);
        _controller = new OutputController(_settings);
        _controller.Changed += () => _ = WithGate(OnOutputChanged);
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = WatchDialSize();
        _ = StanRemote.Remote.Serve("scarlett", OnRemote, SettingsStore.Log);
        _ = _stack.RunAsync();
        _ = _cover.RunAsync();

        var buffer = new byte[1 << 16];
        using var ms = new MemoryStream();
        while (_ws.State == WebSocketState.Open)
        {
            ms.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                r = await _ws.ReceiveAsync(buffer, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close) return;
                ms.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);
            var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            var m = JsonNode.Parse(text)!.AsObject();
            await Block.Heard(m, SendAsync);
            if (_cover.Take(m)) continue; // for the plugin that borrowed the dial
            await WithGate(() => HandleAsync(m));
        }
    }

    private int _dialSizeSeen;

    /// <summary>"All dials" in any of the user's plugins changes the shared size file: redraw the dials then.</summary>
    private async Task WatchDialSize()
    {
        _dialSizeSeen = DialSize.Version;
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(2000);
            DialSize.Refresh();
            if (DialSize.Version == _dialSizeSeen) continue;
            _dialSizeSeen = DialSize.Version;
            await WithGate(async () =>
            {
                foreach (var c in _contexts.Values.Where(x => x.Encoder).ToList())
                {
                    if (TakeLook(c)) await SaveSettings(c);
                    c.LastJson = null; c.Sent.Clear();
                    await RenderAsync(c);
                    await SendPi(c);
                }
            });
        }
    }

    private async Task WithGate(Func<Task> f)
    {
        await _gate.WaitAsync();
        try { await f(); }
        catch (Exception e) { SettingsStore.Log("error: " + e); }
        finally { _gate.Release(); }
    }

    private async Task SendAsync(JsonObject msg)
    {
        if (Captured(msg) || _stack.Route(msg) || _cover.Holds(msg)) return;
        if (GameVolume.Block.Inks(msg)) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    private static string Str(Ctx c, string key, string fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = m["event"]?.GetValue<string>();
        var id = m["context"]?.GetValue<string>();
        var action = m["action"]?.GetValue<string>();
        var payload = m["payload"] as JsonObject;

        if (ev == "willAppear" && id != null && action != null)
        {
            var c = new Ctx
            {
                Id = id, Action = action, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(),
                Encoder = payload?["controller"]?.GetValue<string>() == "Encoder",
                Column = (int?)payload?["coordinates"]?["column"] ?? 0,
            };
            _contexts[id] = c;
            if (!c.Encoder && c.Settings.Count == 0) c.Empty = DateTime.UtcNow;
            if (Upgrade(c) | DialSize.EnsureId(c.Settings) | (c.Encoder && TakeLook(c))) await SaveSettings(c);
            EnsureStarted();
            if (c.Encoder && !_masterBound) { _masterVolume.Bind(); _masterBound = true; }
            // The action's own picture is a key's; in the round under a dial the plain white icon belongs. Not in a stack: there it would land on the screen.
            if (c.Encoder && !DialStack.StackLink.Stacked(id)) await SendImage(c, "data:image/png;base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(Path.Combine(PluginDir, "images", "dial", "dial@2x.png"))));
            await RenderAsync(c);
            return;
        }
        if (ev == "willDisappear" && id != null) { if (_contexts.Remove(id, out var gone)) gone.Taps.Cancel(); return; }

        // Keys inside a Multi Action fire keyDown without ever sending willAppear: those simply switch.
        if (ev == "keyDown" && id != null && action != null && (action != SwitchAction || !_contexts.ContainsKey(id)))
        { EnsureStarted(); await Press(action, id); return; }
        if (id == null || !_contexts.TryGetValue(id, out var ctx)) return;

        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (Upgrade(ctx) | DialSize.EnsureId(ctx.Settings)) await SaveSettings(ctx);
                ctx.KeyHash = null; ctx.LastJson = null; ctx.Sent.Clear();
                await RenderAsync(ctx);
                break;
            case "dialRotate":
                _masterVolume.Adjust(payload!["ticks"]!.GetValue<int>() * _scarlett.VolumeStep);
                if (ctx.Encoder && (TilesShown(ctx) || BoldDial.On(ctx.Id, ctx.Settings))) RaiseTiles(ctx);
                await RenderAsync(ctx);
                break;
            case "keyDown":
            case "dialDown":
                OnDown(ctx);
                break;
            case "keyUp":
            case "dialUp":
                await OnUp(ctx);
                break;
            case "stackCancel":
                // In a Hold Dial Stack: this press became the hold that goes to the next dial.
                ctx.Pressed = false; ctx.HoldFired = false; ctx.Count = 0; ctx.Seq++;
                break;
            case "touchTap":
                if (payload?["hold"]?.GetValue<bool>() == true) { ctx.Taps.Cancel(); await Do(ctx, Gesture(ctx, "touchHold")); break; }
                // Side by side: tapping a side makes that output the active one.
                var tap = Gesture(ctx, "tap");
                if (ctx.Encoder && (SplitShown(ctx) || TilesShown(ctx) || BoldDial.On(ctx.Id, ctx.Settings) && DateTime.UtcNow >= ctx.UpUntil) && payload?["tapPos"] is JsonArray { Count: > 0 } pos)
                    tap = pos[0]!.GetValue<int>() < 100 ? "headphones" : "speakers";
                await ctx.Taps.Tap(() => Do(ctx, tap), Gesture(ctx, "tap2") == "none" ? null : () => Do(ctx, Gesture(ctx, "tap2")), WithGate);
                break;
            case "propertyInspectorDidAppear":
                _piContext = ctx.Id;
                await NewKey(ctx);
                await SendPi(ctx);
                break;
            case "propertyInspectorDidDisappear":
                if (_piContext == ctx.Id) _piContext = null;
                break;
            case "sendToPlugin":
                await OnPiMessage(ctx, payload ?? new());
                break;
        }
    }

    // ---------- settings version ----------

    /// <summary>
    /// Settings version 1 made Picture the default style (it was Player). A dial set up before keeps Player: its missing
    /// "look" is written in once. A new, empty dial only gets the version and so the new default.
    /// Keep the default in step with <see cref="Look"/>; pi.html shows what SendPi reports.
    /// </summary>
    private const int SettingsVersion = 1;

    private static bool Upgrade(Ctx c)
    {
        int version = c.Settings["v"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        if (version >= SettingsVersion) return false;
        if (c.Settings.Count > 0 && version < 1) c.Settings["look"] ??= "player";
        c.Settings["v"] = SettingsVersion;
        return true;
    }

    /// <summary>
    /// A key you just placed gets the Border look, written into its settings. Stream Deck opens the settings of an action
    /// the moment you place it; a key from before without settings only appears, and keeps the look it had.
    /// </summary>
    private async Task NewKey(Ctx c)
    {
        var placed = c.Empty;
        c.Empty = null;
        if (placed is not { } at || DateTime.UtcNow - at > TimeSpan.FromSeconds(2) || c.Settings.ContainsKey("look")) return;
        c.Settings["look"] = "border";
        await SaveSettings(c);
        await RenderAsync(c);
    }

    /// <summary>The look of a key; null for the look from before 1.7, also when "look" is a word of the dial (picture, player, classic).</summary>
    private static KeyLook? LookOf(Ctx c) => c.Encoder ? null : KeyLook.Of(Str(c, "look", ""), Str(c, "color", ""));

    private Task SaveSettings(Ctx c) => SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });

    /// <summary>The dial's style: Picture (the default), Player or Classic.</summary>
    private static string Look(Ctx c) => DeviceLook.Style(Str(c, "look", "picture"));

    /// <summary>Picture with both outputs side by side.</summary>
    private static bool SplitShown(Ctx c) => Look(c) == "picture" && DeviceLook.Both(Str(c, DeviceLook.LayoutKey, "one"));

    private static bool TilesShown(Ctx c) => Look(c) == "picture" && DeviceLook.Tiles(Str(c, DeviceLook.LayoutKey, "one"));

    // ---------- gestures (Scarlett Switch key and dial) ----------

    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(350), HoldTime = TimeSpan.FromMilliseconds(500);

    /// <summary>What a gesture does: switch, speakers, headphones, mute (Windows volume) or none.
    /// These fallbacks are the defaults; pi.html shows what SendPi reports, so they live only here.
    /// They match the user's own dials, so no settings version is needed.</summary>
    // In a Hold Dial Stack a hold goes to the next dial.
    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none" : Str(c, key, key switch
    {
        "press1" or "tap" => "switch",
        "touchHold" => "mute",
        _ => "none",
    });

    private void OnDown(Ctx c)
    {
        c.Pressed = true;
        c.HoldFired = false;
        if (DateTime.UtcNow - c.LastUp > ClickWindow) c.Count = 0;
        c.Count++;
        int seq = ++c.Seq;
        if (c.Count == 1 && Gesture(c, "hold") != "none")
            _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(async () =>
            {
                if (c.Seq != seq || !c.Pressed) return;
                c.HoldFired = true;
                await Do(c, Gesture(c, "hold"));
            }));
    }

    private async Task OnUp(Ctx c)
    {
        c.Pressed = false;
        c.LastUp = DateTime.UtcNow;
        int seq = ++c.Seq;
        if (c.HoldFired) { c.Count = 0; return; }
        // Without a double-click gesture a click acts at once.
        if (c.Count >= 2 || Gesture(c, "press2") == "none")
        {
            var key = c.Count >= 2 ? "press2" : "press1";
            c.Count = 0;
            await Do(c, Gesture(c, key));
            return;
        }
        _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Seq != seq || c.Pressed) return;
            c.Count = 0;
            await Do(c, Gesture(c, "press1"));
        }));
    }

    private async Task Do(Ctx c, string gesture)
    {
        switch (gesture)
        {
            case "switch": await Press(c.Action, c.Id); break;
            case "speakers": await Press(SpeakersAction, c.Id); break;
            case "headphones": await Press(HeadphonesAction, c.Id); break;
            case "mute": _masterVolume.ToggleMute(); await RenderAsync(c); break;
        }
    }

    /// <summary>The Setup key: to the speakers or the headphones.</summary>
    private async Task<JsonObject> OnRemote(JsonObject m)
    {
        var reply = new JsonObject();
        await WithGate(async () =>
        {
            if ((string?)m["cmd"] == "list") { reply["ok"] = true; return; }
            EnsureStarted();
            // Just started: it first looks for the Scarlett.
            for (int i = 0; i < 20 && _outputs.Status == LinkStatus.NoDevice; i++) await Task.Delay(100);
            _outputs.Set((string?)m["output"] == "speakers" ? Output.Speakers : Output.Headphones);
            if (_outputs.Status == LinkStatus.Ready) reply["ok"] = true; else reply["error"] = "the Scarlett is not ready (" + _outputs.Status + ")";
        });
        if (reply.Count == 0) reply["error"] = "failed, see the log";
        return reply;
    }

    private async Task Press(string action, string context)
    {
        switch (action)
        {
            case SpeakersAction: _outputs.Set(Output.Speakers); break;
            case HeadphonesAction: _outputs.Set(Output.Headphones); break;
            default: _outputs.Toggle(); break;
        }
        if (_outputs.Status != LinkStatus.Ready)
            await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = context });
    }

    private async Task OnOutputChanged()
    {
        if (_outputs.Status != _loggedStatus)
        {
            _loggedStatus = _outputs.Status;
            SettingsStore.Log("scarlett: " + _outputs.Status);
        }
        await RenderAll();
        if (_piContext != null && _contexts.TryGetValue(_piContext, out var c)) await SendPi(c);
    }

    private static string StatusText(LinkStatus s) => s switch
    {
        LinkStatus.Ready => "Connected",
        LinkStatus.NoDevice => "No Scarlett found",
        LinkStatus.UnsupportedDevice => "This Scarlett generation is not supported by Focusrite Control 2",
        LinkStatus.NoFocusriteControl => FocusriteLauncher.Installed
            ? "Focusrite Control 2 is not running (auto start is off)"
            : "Focusrite Control 2 is not installed",
        LinkStatus.NoMidiPort => "MIDI loopback port not found",
        _ => "MIDI error",
    };

    // ---------- drawing ----------

    private async Task RenderAll()
    {
        foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
    }

    /// <summary>The Bold look: the two next to each other, and the volume while you turn.</summary>
    private BoldModel BoldOf(Ctx c)
    {
        int percent = _masterVolume.Percent; bool hp = Hp(c);
        Bold.Side SideOf(bool x) => new(OwnName(c, x) is { Length: > 0 } own ? own : DeviceLook.Kind(x), KeyArt.Inked(KeyArt.Logo(LogoFile(c, x)) ?? (IconFile(c, x) is { } icon ? KeyArt.Logo(icon) : null)), x);
        if (!Ready(c)) return new() { Kind = BoldModel.Kinds.Media, Color = BoldDial.Grey, Off = true, Title = "Scarlett", Below = "Offline", PictureKey = "off", Picture = BoldDial.Tile(Glyph.Headphones, BoldDial.Grey) };
        return Bold.Switch(SideOf(true), SideOf(false), hp, Math.Max(0, percent), _masterVolume.Muted, percent >= 0 && DateTime.UtcNow < c.UpUntil, BoldArt.Hex(Str(c, PanelArt.RingKey, "app") is { Length: 7 } own2 ? own2 : "#E02A30"));
    }

    private Task RenderAsync(Ctx c)
    {
        if (!c.Encoder || c.Preview != null || !BoldDial.On(c.Id, c.Settings)) return RenderOwn(c);
        c.Layout = c.ArtId = c.LastJson = null; c.Sent.Clear(); // for when it gets its own look back
        BoldDial.Show(c.Id, c.Settings, SendAsync, BoldOf(c));
        return Task.CompletedTask;
    }

    private Task RenderOwn(Ctx c) => !c.Encoder ? RenderKey(c) : Look(c) switch
    {
        "picture" => TilesShown(c) ? RenderTiles(c) : SplitShown(c) ? RenderSplit(c) : RenderPicture(c),
        "classic" => RenderClassic(c),
        _ => RenderPlayer(c),
    };

    /// <summary>Look → Size: Panel (default) keeps the dial inside the touch-strip background's rounded panel.</summary>
    private static bool InPanel(Ctx c) => DialSize.IsPanel(c.Settings);

    /// <summary>The black layer under the Player and Classic looks: shown in Size Full, hidden in Panel.</summary>
    private static JsonObject Base(Ctx c) => new() { ["opacity"] = InPanel(c) ? 0 : 1 };

    private static readonly Rectangle FullScreen = new(0, 0, 200, 100);
    private static readonly string PluginDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    private const string ScarlettRed = "#E4002B";

    private Art DeviceArt(bool headphones, bool on)
    {
        var id = $"output:{(headphones ? "hp" : "sp")}:{(on ? "on" : "off")}";
        var color = on ? Color.White : ColorTranslator.FromHtml(Dim);
        return _art.ForGlyph(id, () => headphones ? Glyphs.Headphones(96, color) : Glyphs.Speakers(96, color));
    }

    /// <summary>The brand logo the user picked for this output (Picture look), or null.</summary>
    private static string? LogoFile(Ctx c, bool headphones) => DeviceLook.Existing(Str(c, headphones ? "logoHeadphones" : "logoSpeakers", ""));

    private static string? IconFile(Ctx c, bool headphones) => DeviceLook.Existing(Str(c, headphones ? "iconHeadphones" : "iconSpeakers", ""));

    /// <summary>Your own name for an output, or empty.</summary>
    private static string OwnName(Ctx c, bool headphones) => Str(c, headphones ? "headphonesName" : "speakersName", "").Trim();

    private async Task RenderKey(Ctx c)
    {
        using var block = Block.Use(Block.Of(c.Id));
        bool ready = Ready(c);
        bool hp = Hp(c);
        if (LookOf(c) is { } look) { await RenderLook(c, look, hp, ready); return; }
        int state = c.Action == SpeakersAction ? (hp ? 0 : 1) : (hp ? 1 : 0);
        var custom = c.Action == SwitchAction ? IconFile(c, hp) : null;
        // An icon of your own comes first, else your logo.
        bool logo = c.Action == SwitchAction && custom == null && KeyArt.Logo(LogoFile(c, hp)) != null;
        var hash = $"{ready}|{state}|{custom}|{(logo ? $"{LogoFile(c, true)}|{LogoFile(c, false)}" : "")}";
        if (hash == c.KeyHash) return;
        c.KeyHash = hash;
        c.SideSeq++;

        await SendAsync(new JsonObject { ["event"] = "setState", ["context"] = c.Id, ["payload"] = new JsonObject { ["state"] = state } });

        if (logo)
        {
            float side = hp ? 0 : 1;
            if (ready && c.Side is { } from && from != side) { SlideKey(c, from, side); return; }
            c.Side = side;
            await SendImage(c, LogoKey(c, side, ready));
            return;
        }
        c.Side = null;

        // Without an image Stream Deck shows the state's own icon, including one the user picked in its editor.
        var image = !ready ? OfflineKey(c.Action switch { SpeakersAction => false, HeadphonesAction => true, _ => hp })
            : custom != null ? ArtworkService.FileImage(custom) : null;
        await SendImage(c, image);
    }

    /// <summary>A key in the Border, Icon or Color look: your own icon, else your logo, else the plain icon.</summary>
    private async Task RenderLook(Ctx c, KeyLook look, bool hp, bool ready)
    {
        bool shown = c.Action switch { SpeakersAction => false, HeadphonesAction => true, _ => hp };
        var hash = $"{Block.Now}{look}|{ready}|{hp}|{IconFile(c, true)}|{IconFile(c, false)}|{LogoFile(c, true)}|{LogoFile(c, false)}";
        if (hash == c.KeyHash) return;
        c.KeyHash = hash;
        c.SideSeq++;
        int state = c.Action == SpeakersAction ? (hp ? 0 : 1) : (hp ? 1 : 0);
        await SendAsync(new JsonObject { ["event"] = "setState", ["context"] = c.Id, ["payload"] = new JsonObject { ["state"] = state } });
        float side = shown ? 0 : 1;
        if (ready && c.Side is { } from && from != side) { SlideKey(c, from, side); return; }
        c.Side = side;
        await SendImage(c, KeyFrame(c, side, ready));
    }

    /// <summary>What a key with pictures shows at rest or while sliding.</summary>
    private string KeyFrame(Ctx c, float side, bool ready)
    {
        if (LookOf(c) is not { } look) return LogoKey(c, side, ready);
        (Bitmap, bool) Picture(bool headphones) => c.Action != SwitchAction ? (DeviceLook.Glyph(headphones), true)
            : KeyArt.Logo(IconFile(c, headphones)) is { } own ? (own, KeyArt.OneGrey(own)) : (KeyArt.Logo(LogoFile(c, headphones)) ?? DeviceLook.Glyph(headphones), true);
        bool on = c.Action switch { SpeakersAction => !Hp(c), HeadphonesAction => Hp(c), _ => true };
        return KeyArt.Draw(look, Picture(true), Picture(false), side, on, ready);
    }

    private Task SendImage(Ctx c, string? image)
    {
        var payload = new JsonObject { ["target"] = 0 };
        if (image != null) payload["image"] = image;
        return SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = payload });
    }

    /// <summary>The key with your logos; an output without one shows its plain icon in the same style.</summary>
    private static string LogoKey(Ctx c, float side, bool ready) =>
        KeyArt.Draw(KeyArt.Logo(LogoFile(c, true)) ?? DeviceLook.Glyph(true), KeyArt.Logo(LogoFile(c, false)) ?? DeviceLook.Glyph(false), side, ready);

    internal static string KeyTest(string? headphones, string? speakers, float side, bool ready) =>
        LogoKey(new Ctx { Id = "", Action = SwitchAction, Settings = new() { ["logoHeadphones"] = headphones, ["logoSpeakers"] = speakers } }, side, ready);

    /// <summary>A switch: the logos slide past each other in a few frames. A newer change of the key stops it.</summary>
    private void SlideKey(Ctx c, float from, float to)
    {
        int seq = c.SideSeq;
        const int Frames = 5;
        _ = Task.Run(async () =>
        {
            for (int k = 1; k <= Frames; k++)
            {
                bool stop = false;
                await WithGate(async () =>
                {
                    if (c.SideSeq != seq || _contexts.GetValueOrDefault(c.Id) != c) { stop = true; return; }
                    c.Side = k == Frames ? to : from + (to - from) * k / Frames;
                    await SendImage(c, KeyFrame(c, c.Side.Value, true));
                });
                if (stop) return;
                await Task.Delay(40);
            }
        });
    }

    private static readonly Bitmap NoIcon = new(1, 1, PixelFormat.Format32bppArgb);
    private static readonly TimeSpan SwitchTime = TimeSpan.FromMilliseconds(280);

    /// <summary>Which output the dial's picture shows now; when the output changed this starts the slide to the other one.</summary>
    private float DialSide(Ctx c, bool hp, bool ready)
    {
        float target = hp ? 0 : 1;
        if (!ready || c.Preview != null || c.Side is not { } now)
        {
            c.SideSeq++;
            c.Side = c.SideTarget = target;
            return target;
        }
        if (c.SideTarget != target) { c.SideTarget = target; SlideDial(c, now, target); }
        return now;
    }

    /// <summary>A switch on the dial: frames by the clock, fewer a second with many dials in view, and always the last one.</summary>
    private void SlideDial(Ctx c, float from, float to)
    {
        int seq = ++c.SideSeq;
        int step = _contexts.Values.Count(x => x.Encoder) > 2 ? 60 : 40;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _ = Task.Run(async () =>
        {
            bool done = false;
            while (!done)
            {
                await Task.Delay(step);
                await WithGate(async () =>
                {
                    if (c.SideSeq != seq || _contexts.GetValueOrDefault(c.Id) != c) { done = true; return; }
                    float t = Math.Min(1f, (float)(clock.Elapsed / SwitchTime));
                    done = t >= 1;
                    c.Side = done ? to : from + (to - from) * t * t * (3 - 2 * t);
                    await RenderAsync(c);
                });
            }
        });
    }

    /// <summary>One picture at rest, or a frame of the one sliding past the other.</summary>
    private static string SlideOf(Func<bool, string> picture, float side, float radius = 0, Color? fill = null) =>
        side <= 0 ? picture(true) : side >= 1 ? picture(false) : DialArt.Slide(picture(true), picture(false), side, radius, fill);

    /// <summary>The two tiles at rest, or a frame of the light moving to the other one; picture(-1) has neither lit.</summary>
    private static string LightOf(Func<int, string> picture, bool ready, float side, (RectangleF Left, RectangleF Right, float Radius) at, string? ring) =>
        !ready ? picture(-1) : side <= 0 ? picture(0) : side >= 1 ? picture(1)
            : DialArt.Light(picture(-1), picture(0), picture(1), at.Left, at.Right, at.Radius, side, ring);

    private string OfflineKey(bool headphones)
    {
        using var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            g.Clear(Color.Black);
            g.DrawImage(DeviceArt(headphones, false).KeyIcon, 18, 18, 108, 108);
        }
        return ArtworkService.DataUrl(bmp);
    }

    private async Task SetLayout(Ctx c, string layout)
    {
        if (c.Layout == layout) return;
        c.Layout = layout; c.ArtId = null; c.LastJson = null; c.Sent.Clear();
        await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
    }

    /// <summary>Sends only the items that changed since the last time.</summary>
    private async Task SendChanged(Ctx c, Dictionary<string, JsonObject> items)
    {
        var payload = new JsonObject();
        foreach (var (key, value) in items)
        {
            var json = value.ToJsonString();
            if (c.Sent.GetValueOrDefault(key) == json) continue;
            c.Sent[key] = json;
            payload[key] = value;
        }
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    /// <summary>Title and second line: your own name with the kind below it, else the kind with the interface's name below it.</summary>
    private (string Title, string Second) Names(Ctx c, bool hp, bool ready)
    {
        string name = OwnName(c, hp), kind = DeviceLook.Kind(hp);
        if (!ready) return ("Scarlett offline", StatusText(_outputs.Status == LinkStatus.Ready ? LinkStatus.NoFocusriteControl : _outputs.Status));
        return name.Length > 0 ? (name, kind) : (kind, _outputs.Device?.Name ?? "Scarlett");
    }

    /// <summary>The volume row shared by the Player and Picture looks: the speaker icon, the switch icons, the level and the bar.</summary>
    private Dictionary<string, JsonObject> VolumeRow(bool ready, bool hp)
    {
        int vol = _masterVolume.Percent;
        bool muted = _masterVolume.Muted;
        return new()
        {
            ["speakersIcon"] = new() { ["value"] = Icons.Get("speakers"), ["opacity"] = ready && !hp ? 1 : 0.35 },
            ["headphonesIcon"] = new() { ["value"] = Icons.Get("headphones"), ["opacity"] = ready && hp ? 1 : 0.35 },
            ["volumeIcon"] = new() { ["value"] = Icons.Volume(vol < 0 ? null : vol, muted), ["opacity"] = vol < 0 ? 0 : 1 },
            ["volumeLevel"] = new() { ["value"] = vol < 0 ? "" : muted ? "Mute" : $"{vol}%" },
            ["volumeBar"] = new() { ["value"] = Math.Max(vol, 0), ["bar_fill_c"] = muted ? MutedBar : Standard },
        };
    }

    /// <summary>Player look: the same design as the media and Spotify dials, with the device name as title.</summary>
    private async Task RenderPlayer(Ctx c)
    {
        await SetLayout(c, "layouts/output-player.json");
        bool ready = Ready(c);
        bool hp = Hp(c);
        var (title, artist) = Names(c, hp, ready);
        var items = new Dictionary<string, JsonObject>
        {
            ["base"] = Base(c),
            ["cover"] = new() { ["value"] = SlideOf(x => DeviceLook.Cover(_art, x, ready, ready ? IconFile(c, x) : null), DialSide(c, hp, ready), 12, Color.FromArgb(0x2E, 0x2E, 0x2E)) },
            ["title"] = new() { ["value"] = title, ["color"] = ready ? Standard : Dim },
            ["artist"] = new() { ["value"] = artist },
        };
        foreach (var (k, v) in VolumeRow(ready, hp)) items[k] = v;
        AddRing(c, items, ready);
        await SendChanged(c, items);
    }

    private const string FocusriteRed = "#CC2128";

    /// <summary>"Same look on": this dial's look in the shared words of <see cref="DialSize.Shared"/>. Scarlett red glow is "app".</summary>
    private static JsonObject SharedLook(Ctx c)
    {
        var glow = Str(c, PictureArt.GlowKey, "white");
        return new JsonObject
        {
            ["style"] = Look(c), ["ring"] = Str(c, PanelArt.RingKey, "app"),
            ["glow"] = glow.Equals(ScarlettRed, StringComparison.OrdinalIgnoreCase) ? "app" : glow,
            ["glowLevel"] = Str(c, PictureArt.GlowLevelKey, "medium"),
        };
    }

    /// <summary>Takes a "Same look on" from another dial into this one's settings; true when they changed (save them).</summary>
    private static bool TakeLook(Ctx c)
    {
        var before = c.Settings[DialSize.LookSyncKey]?.ToJsonString();
        if (DialSize.TakeLook(c.Settings) is not { } look) return c.Settings[DialSize.LookSyncKey]?.ToJsonString() != before;
        if (DialSize.Text(look, "style") is { } style) c.Settings["look"] = DeviceLook.Style(style);
        if (DialSize.Text(look, "ring") is { } ring) c.Settings[PanelArt.RingKey] = ring;
        if (DialSize.Text(look, "glow") is { } glow) c.Settings[PictureArt.GlowKey] = glow == "app" ? ScarlettRed : glow;
        if (DialSize.Text(look, "glowLevel") is { } level) c.Settings[PictureArt.GlowLevelKey] = level;
        SettingsStore.Log("same look: " + look.ToJsonString());
        return true;
    }

    /// <summary>Look → Color ring: Focusrite red (the default), off or your own color.</summary>
    private static string? RingColor(Ctx c) => PanelArt.RingColor(Str(c, PanelArt.RingKey, "app"), FocusriteRed);

    /// <summary>The color ring over the whole dial (Picture with one device, Player, Classic); faint while the Scarlett is offline.</summary>
    private static void AddRing(Ctx c, Dictionary<string, JsonObject> items, bool ready) =>
        items["ring"] = new() { ["value"] = PanelArt.Ring(RingColor(c), InPanel(c), ready ? 1f : 0.4f) };

    /// <summary>The glow chosen under Look (white by default) and its strength.</summary>
    private static (Color? Color, float Level) GlowOf(Ctx c, bool ready, string? glow = null, string? level = null)
    {
        glow ??= Str(c, PictureArt.GlowKey, "white");
        var color = ready ? PictureArt.Glow(glow, ColorTranslator.FromHtml(ScarlettRed)) : PictureArt.Glow(glow, null) is null ? null : Color.FromArgb(0x60, 0x60, 0x60);
        return (color, PictureArt.Level(level ?? Str(c, PictureArt.GlowLevelKey, "medium")));
    }

    /// <summary>
    /// Picture look: like the Picture style of the media and Spotify dials. A picture of the active output fills
    /// the screen (a glow with its icon or your logo at the right), the device name and kind on top, and the
    /// volume with the speakers / headphones switch below.
    /// </summary>
    private async Task RenderPicture(Ctx c)
    {
        await SetLayout(c, "layouts/output-picture.json");
        bool ready = Ready(c);
        bool hp = Hp(c);
        var (title, artist) = Names(c, hp, ready);
        var (glow, level) = GlowOf(c, ready);
        string Shown(bool x) => DeviceLook.Picture(_art, "scarlett", x, ready ? IconFile(c, x) : null, LogoFile(c, x), glow, !ready, level);
        float side = DialSide(c, hp, ready);
        var backdrop = side is > 0 and < 1
            ? DialArt.Swap(PictureArt.Backdrop("scarlett|empty", NoIcon, null, glow, !ready, level), Shown(true), Shown(false), side)
            : Shown(side <= 0);
        var items = new Dictionary<string, JsonObject>
        {
            ["backdrop"] = new() { ["value"] = InPanel(c) ? PanelArt.Cut(backdrop, FullScreen, PluginDir) : backdrop },
            ["title"] = new() { ["value"] = title, ["color"] = ready ? Standard : Dim },
            ["artist"] = new() { ["value"] = artist },
        };
        foreach (var (k, v) in VolumeRow(ready, hp)) items[k] = v;
        AddRing(c, items, ready);
        await SendChanged(c, items);
    }

    /// <summary>
    /// Picture, side by side: headphones on the left, speakers on the right, each with its name, icon or logo; the
    /// active one bright in the glow. Tapping a side switches to it. The volume row below is the Windows volume.
    /// </summary>
    private async Task RenderSplit(Ctx c)
    {
        await SetLayout(c, "layouts/device-split.json");
        bool ready = Ready(c);
        bool hp = Hp(c);
        var (glow, level) = GlowOf(c, ready);
        var backdrop = LightOf(active => DeviceLook.Split(_art, "scarlett",
                new DeviceLook.SideInfo(true, IconFile(c, true), LogoFile(c, true)),
                new DeviceLook.SideInfo(false, IconFile(c, false), LogoFile(c, false)),
                active, glow, !ready, level, !InPanel(c), RingColor(c)),
            ready, DialSide(c, hp, ready), (PictureArt.LeftCard, PictureArt.RightCard, 6), RingColor(c));
        JsonObject Text(string value, bool on) => new() { ["value"] = value, ["color"] = on ? Standard : "#8C8C8C" };
        var items = new Dictionary<string, JsonObject>
        {
            ["backdrop"] = new() { ["value"] = InPanel(c) ? PanelArt.Cut(backdrop, FullScreen, PluginDir) : backdrop },
        };
        foreach (var (side, headphones) in new[] { ("left", true), ("right", false) })
        {
            bool on = ready && hp == headphones;
            string name = OwnName(c, headphones);
            items[side + "Name"] = Text(name.Length > 0 ? name : DeviceLook.Kind(headphones), on);
        }
        foreach (var (k, v) in VolumeRow(ready, hp))
            if (k is "volumeIcon" or "volumeLevel" or "volumeBar") items[k] = v;
        await SendChanged(c, items);
    }

    /// <summary>
    /// The Picture look's picture (also for --picture-test), drawn by the shared <see cref="DeviceLook"/>: the output's
    /// icon large and faint at the right, or the maker's logo when one is set, in the glow chosen under Look.
    /// </summary>
    internal string Backdrop(bool headphones, bool ready, string? iconFile, string? logoFile = null, string? glow = null, string? level = null)
    {
        var (color, strength) = GlowOf(new Ctx { Id = "", Action = "" }, ready, glow ?? "white", level);
        return DeviceLook.Picture(_art, "scarlett", headphones, iconFile, logoFile, color, !ready, strength);
    }

    /// <summary>
    /// Tiles: headphones and speakers as two large squares with their names. Turning the dial slides them up and shows
    /// the volume row below; a moment after the last turn they slide back. Tapping a tile switches to it.
    /// </summary>
    private async Task RenderTiles(Ctx c)
    {
        await SetLayout(c, "layouts/device-tiles.json");
        bool ready = Ready(c);
        bool hp = Hp(c);
        var (glow, level) = GlowOf(c, ready);
        string Name(bool headphones) => OwnName(c, headphones) is { Length: > 0 } n ? n : DeviceLook.Kind(headphones);
        var seam = InPanel(c) ? TouchStrip.Seam("com.stan.scarlett.") : null;
        var backdrop = LightOf(active => DeviceLook.Tiles(_art, "scarlett",
                new DeviceLook.SideInfo(true, IconFile(c, true), LogoFile(c, true)),
                new DeviceLook.SideInfo(false, IconFile(c, false), LogoFile(c, false)),
                Name(true), Name(false), active, glow, !ready, level, !InPanel(c), c.Up, seam, RingColor(c)),
            ready, DialSide(c, hp, ready), DialArt.TileRects(!InPanel(c), c.Up), RingColor(c));
        // Not cut to the panel: the two tiles are the panels, with your background's own seam between them.
        var items = new Dictionary<string, JsonObject> { ["backdrop"] = new() { ["value"] = backdrop } };
        bool shown = c.Up >= 1;
        foreach (var (k, v) in VolumeRow(ready, hp))
            if (k is "volumeIcon" or "volumeLevel" or "volumeBar")
            {
                // The volume row only while the tiles are up (the speaker icon stays hidden without a volume).
                if (!shown) v["opacity"] = 0; else v["opacity"] ??= 1;
                items[k] = v;
            }
        await SendChanged(c, items);
    }

    private static readonly TimeSpan TilesUp = TimeSpan.FromMilliseconds(1500);

    /// <summary>Turning: the tiles slide up (when not up already) and stay up until a moment after the last turn.</summary>
    private void RaiseTiles(Ctx c)
    {
        c.UpUntil = DateTime.UtcNow + TilesUp;
        if (BoldDial.On(c.Id, c.Settings))
        {
            _ = Task.Delay(TilesUp + TimeSpan.FromMilliseconds(60)).ContinueWith(_ => WithGate(() => _contexts.ContainsKey(c.Id) ? RenderAsync(c) : Task.CompletedTask));
            return;
        }
        if (c.UpTarget < 1) SlideTiles(c, 1);
        var until = c.UpUntil;
        _ = Task.Delay(TilesUp + TimeSpan.FromMilliseconds(60)).ContinueWith(_ => WithGate(() =>
        {
            if (_contexts.ContainsKey(c.Id) && c.UpUntil == until && TilesShown(c)) SlideTiles(c, 0);
            return Task.CompletedTask;
        }));
    }

    /// <summary>The slide itself: a few frames, each one a new picture.</summary>
    private void SlideTiles(Ctx c, float target)
    {
        int seq = ++c.UpSeq;
        c.UpTarget = target;
        float from = c.Up;
        const int Frames = 4;
        _ = Task.Run(async () =>
        {
            for (int k = 1; k <= Frames; k++)
            {
                await Task.Delay(30);
                bool stop = false;
                await WithGate(async () =>
                {
                    if (c.UpSeq != seq || !_contexts.ContainsKey(c.Id) || !TilesShown(c)) { stop = true; return; }
                    c.Up = from + (target - from) * k / Frames;
                    await RenderTiles(c);
                });
                if (stop) return;
            }
        });
    }

    internal string TilesTest(bool headphones, string? logo, string? glow, float up, bool full = false)
    {
        var (color, strength) = GlowOf(new Ctx { Id = "", Action = "" }, true, glow ?? "white", null);
        return DeviceLook.Tiles(_art, "test", new DeviceLook.SideInfo(true, null, logo), new DeviceLook.SideInfo(false, null, null),
            "DT 1990 Pro", "Yamaha HS5", headphones ? 0 : 1, color, false, strength, full, up, full ? null : TouchStrip.Seam("com.stan.scarlett."), FocusriteRed);
    }

    internal string SplitTest(bool headphones, string? logo, string? glow, string? level)
    {
        var (color, strength) = GlowOf(new Ctx { Id = "", Action = "" }, true, glow ?? "white", level);
        return DeviceLook.Split(_art, "test", new DeviceLook.SideInfo(true, null, logo), new DeviceLook.SideInfo(false, null, null), headphones ? 0 : 1, color, false, strength, true);
    }

    /// <summary>Classic look: icon, title, percentage and a volume bar.</summary>
    private async Task RenderClassic(Ctx c)
    {
        await SetLayout(c, "layouts/icon.json");
        bool ready = Ready(c);
        bool hp = Hp(c);
        int vol = _masterVolume.Percent;
        bool muted = _masterVolume.Muted;
        string title = !ready ? "Offline" : OwnName(c, hp) is { Length: > 0 } own ? own : DeviceLook.Kind(hp);
        if (ready && Str(c, "titleMode", "app") == "custom" && Str(c, "customTitle", "").Trim() is { Length: > 0 } custom) title = custom;
        float side = DialSide(c, hp, ready);
        var icon = SlideOf(x => DeviceLook.ClassicArt(_art, x, ready, IconFile(c, x)).IconUrl, side);
        var iconId = $"{DeviceLook.ClassicArt(_art, hp, ready, IconFile(c, hp)).Id}|{side:0.000}";

        var payload = new JsonObject
        {
            ["title"] = new JsonObject { ["value"] = title, ["color"] = ready ? Standard : Dim },
            ["value"] = new JsonObject { ["value"] = vol < 0 ? "" : muted ? "Mute" : $"{vol}%", ["color"] = Standard },
            ["indicator"] = new JsonObject { ["value"] = Math.Max(vol, 0), ["bar_fill_c"] = muted ? MutedBar : Standard },
            ["base"] = Base(c),
            ["ring"] = new JsonObject { ["value"] = PanelArt.Ring(RingColor(c), InPanel(c), ready ? 1f : 0.4f) },
        };
        var state = payload.ToJsonString() + iconId;
        if (state == c.LastJson) return;
        c.LastJson = state;
        if (c.ArtId != iconId) { c.ArtId = iconId; payload["icon"] = icon; }
        await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private bool Ready(Ctx c) => c.Preview?.Ready ?? _outputs.Status == LinkStatus.Ready;
    private bool Hp(Ctx c) => c.Preview?.Hp ?? _outputs.Output == Output.Headphones;

    // ---------- settings panel ----------

    private async Task OnPiMessage(Ctx c, JsonObject p)
    {
        if (p["lookPreview"] is JsonObject draft)
        {
            await SendAsync(new JsonObject
            {
                ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
                ["payload"] = new JsonObject { ["lookPreviews"] = await LookPreviews(c, draft) },
            });
            return;
        }
        if (p["iconLib"] != null)
        {
            await SendAsync(new JsonObject
            {
                ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
                ["payload"] = new JsonObject { ["iconLibrary"] = ArtworkService.IconLibrary() },
            });
            return;
        }

        bool perAction = false;
        var s = _scarlett;
        bool any = p["reapply"] != null;
        // Reset to defaults: clear the keys of that part, so the fallbacks (the defaults) apply again.
        // Controls also puts the shared volume step back; the Focusrite settings (mixes, start mode, MIDI) never reset.
        if (p["reset"]?.GetValue<string>() is { } part)
        {
            var keyLook = LookOf(c);
            string[] controls = { "press1", "press2", "hold", "tap", "tap2", "touchHold" };
            string[] look = { "look", "pictureLayout", "size", "sizeAt", "speakersName", "headphonesName", "iconSpeakers", "iconHeadphones", "logoSpeakers", "logoHeadphones", "glow", "glowLevel", "titleMode", "customTitle", "ring" };
            foreach (var key in part == "controls" ? controls : part == "look" ? look : part == "all" ? controls.Concat(look) : [])
                perAction |= c.Settings.Remove(key);
            // A key in one of the new looks goes back to their default, not to the look from before.
            if (keyLook != null && part is ("look" or "all")) { c.Settings.Remove("color"); c.Settings["look"] = "border"; }
            if (part is "controls" or "all") { s.VolumeStep = new Settings().VolumeStep; s.Save(); }
        }
        if (p[DialSize.AllKey]?.GetValue<string>() is { } all) { DialSize.SetAll(all, (string?)p[DialSize.ScopeKey], c.Settings, SharedLook(c)); await SaveSettings(c); _dialSizeSeen = DialSize.Version; await RenderAll(); }
        foreach (var key in new[] { "look", "color", "pictureLayout", "size", "sizeAt", "speakersName", "headphonesName", "iconSpeakers", "iconHeadphones", "logoSpeakers", "logoHeadphones", "glow", "glowLevel", "titleMode", "customTitle", "ring", "press1", "press2", "hold", "tap", "tap2", "touchHold" })
            if (p[key] is { } value) { c.Settings[key] = value.DeepClone(); perAction = true; }
        if (perAction)
        {
            await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
            c.KeyHash = null; c.LastJson = null; c.ArtId = null; c.Sent.Clear();
        }

        if (p["speakerMix"] is { } a) { s.SpeakerMix = (int)a; any = true; }
        if (p["headphoneMix"] is { } b) { s.HeadphoneMix = (int)b; any = true; }
        if (p["volumeStep"] is { } v) { s.VolumeStep = Math.Clamp((int)v, 1, 10); any = true; }
        if (p["focusriteMode"] is { } f) { s.FocusriteMode = (FocusriteMode)Math.Clamp((int)f, 0, 2); any = true; }
        if (p["midiPort"] is { } m && !string.IsNullOrWhiteSpace((string?)m)) { s.MidiPort = ((string)m!).Trim(); any = true; }
        if (any) { s.Save(); _outputs.Reapply(); }

        await RenderAsync(c);
        await SendPi(c);
    }

    private async Task SendPi(Ctx c)
    {
        var d = _outputs.Device;
        var ports = new JsonArray();
        foreach (var n in MidiOut.GetPortNames()) ports.Add(n);
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
            ["payload"] = new JsonObject
            {
                ["encoder"] = c.Encoder,
                ["look"] = Look(c),
                ["keyLook"] = LookOf(c)?.Style ?? "classic",
                ["keyColor"] = KeyLook.Of("color", Str(c, "color", ""))!.Color,
                ["pictureLayout"] = Str(c, DeviceLook.LayoutKey, "one") is "both" or "tiles" ? Str(c, DeviceLook.LayoutKey, "one") : "one",
                ["glowLevel"] = Str(c, PictureArt.GlowLevelKey, "medium"),
                ["size"] = DialSize.Effective(c.Settings),
                ["speakersName"] = Str(c, "speakersName", ""),
                ["headphonesName"] = Str(c, "headphonesName", ""),
                ["iconSpeakers"] = Str(c, "iconSpeakers", ""),
                ["iconHeadphones"] = Str(c, "iconHeadphones", ""),
                ["logoSpeakers"] = Str(c, "logoSpeakers", ""),
                ["logoHeadphones"] = Str(c, "logoHeadphones", ""),
                // Small pictures of what the dial shows, next to Icon and Logo in the settings.
                ["iconSpeakersThumb"] = DeviceLook.Cover(_art, false, true, IconFile(c, false)),
                ["iconHeadphonesThumb"] = DeviceLook.Cover(_art, true, true, IconFile(c, true)),
                ["logoSpeakersThumb"] = DeviceLook.LogoThumb(LogoFile(c, false)),
                ["logoHeadphonesThumb"] = DeviceLook.LogoThumb(LogoFile(c, true)),
                ["glow"] = Str(c, PictureArt.GlowKey, "white"),
                [PanelArt.RingKey] = Str(c, PanelArt.RingKey, "app"),
                ["titleMode"] = Str(c, "titleMode", "app"),
                ["customTitle"] = Str(c, "customTitle", ""),
                ["press1"] = Gesture(c, "press1"), ["press2"] = Gesture(c, "press2"), ["hold"] = Gesture(c, "hold"),
                ["tap"] = Gesture(c, "tap"), ["tap2"] = Gesture(c, "tap2"), ["touchHold"] = Gesture(c, "touchHold"),
                ["switchAction"] = c.Action == SwitchAction,
                ["status"] = StatusText(_outputs.Status),
                ["ready"] = _outputs.Status == LinkStatus.Ready,
                ["device"] = d == null ? "—" : $"{d.Name} (gen {d.Generation})",
                ["port"] = _outputs.PortName ?? "—",
                ["ports"] = ports,
                ["speakerMix"] = _scarlett.SpeakerMix,
                ["headphoneMix"] = _scarlett.HeadphoneMix,
                ["volumeStep"] = _scarlett.VolumeStep,
                ["focusriteMode"] = (int)_scarlett.FocusriteMode,
                ["midiPort"] = _scarlett.MidiPort,
            },
        });
    }

    // ---------- icons in the Stream Deck app ----------

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, Func<int, Bitmap> make, int s)
        {
            using var a = make(s); a.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
            using var b = make(s * 2); b.Save(Path.Combine(dir, name + "@2x.png"), ImageFormat.Png);
        }
        Func<int, Bitmap> OnBlack(Func<int, Color, Bitmap> glyph, Color c) => s =>
        {
            var k = ArtworkService.Solid(s, s, Color.Black);
            using var g = glyph(s, c);
            using var gr = ArtworkService.HighQuality(k);
            int m = s / 8;
            gr.DrawImage(g, m, m, s - m * 2, s - m * 2);
            return k;
        };
        var off = Color.FromArgb(0x70, 0x70, 0x70);
        // The plugin and category logos are drawn files in the repo, not made here.
        Save("action-output", s => Glyphs.Headphones(s, Color.White), 20);
        Save("action-speakers", s => Glyphs.Speakers(s, Color.White), 20);
        Save("action-headphones", s => Glyphs.Headphones(s, Color.White), 20);
        Save("key-speakers-on", OnBlack(Glyphs.Speakers, Color.White), 72);
        Save("key-speakers-off", OnBlack(Glyphs.Speakers, off), 72);
        Save("key-headphones-on", OnBlack(Glyphs.Headphones, Color.White), 72);
        Save("key-headphones-off", OnBlack(Glyphs.Headphones, off), 72);
    }
}
