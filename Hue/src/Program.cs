using System.Drawing;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace HueControl;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder; anything we launch would keep it locked. Work from the user folder.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        PanelArt.Log = Log.Write;
        DialSize.Logger = Log.Write;
        if (Arg("--assets") is { } dir) { Art.WriteAssets(dir); return 0; }
        if (Arg("--cover-test") is { } file)
        {
            // Diagnostic: the tile for a color (--color #RRGGBB, or none for off).
            var url = Art.Cover(Arg("--color") is { } hex ? ColorTranslator.FromHtml(hex) : null);
            File.WriteAllBytes(file, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            return 0;
        }
        if (Arg("--key-test") is { } keyDir)
        {
            // Diagnostic: the keys in a few situations.
            void Save(string name, string url) => File.WriteAllBytes(Path.Combine(keyDir, name + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            Save("1-on", Art.LightKey(ColorTranslator.FromHtml("#FFC27A"), "80%", false));
            Save("2-on-blue", Art.LightKey(ColorTranslator.FromHtml("#2A5BFF"), null, false));
            Save("3-off", Art.LightKey(null, null, false));
            Save("4-offline", Art.LightKey(null, null, true));
            Save("5-scene", Art.SceneKey(ColorTranslator.FromHtml("#FF2B2B"), "Red Bull", false));
            Save("6-scene-active", Art.SceneKey(ColorTranslator.FromHtml("#8FD3FF"), "Baby Blue", true));
            Save("7-scene-long", Art.SceneKey(ColorTranslator.FromHtml("#9B30FF"), "Savanna sunset evening", true));
            Save("8-scene-noname", Art.SceneKey(ColorTranslator.FromHtml("#FF8A00"), null, false));
            Save("9-scene-none", Art.SceneKey(null, "Choose a scene", false));
            return 0;
        }
        if (Arg("--art") is { } artDir)
        {
            // Diagnostic: every drawing. With a bridge, the scenes in the colors they really have.
            void Save(string name, string url) => File.WriteAllBytes(Path.Combine(artDir, name + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            Directory.CreateDirectory(artDir);
            var warm = ColorTranslator.FromHtml("#FFB45A");
            foreach (var kind in Pictures.LampKinds)
            {
                Save("lamp-" + kind + "-on", Pictures.LampKey(kind, warm, [ColorTranslator.FromHtml("#2A5BFF"), ColorTranslator.FromHtml("#FF3FA4")], kind == "hue" ? null : "Ceiling", false));
                Save("lamp-" + kind + "-off", Pictures.LampKey(kind, null, [], null, false));
            }
            foreach (int n in new[] { 0, 30, 70, 100 }) Save("ring-" + n, Pictures.Ring(Art.Paper(250), n / 100.0, true, null, false));
            Save("ring-off", Pictures.Ring(Art.Paper(250), 0, false, null, false));
            Save("ring-name", Pictures.Ring(Art.Paper(250), 1, true, "Stream", false));
            Save("sleep", Pictures.Sleep("Sleep", false));
            Save("sleep-on", Pictures.Sleep("29 min", true));
            Save("slider-color", Pictures.Slider(false, Pictures.HuePosition(200), true));
            Save("slider-white", Pictures.Slider(true, 0.3, true));
            Save("slider-off", Pictures.Slider(true, null, false));
            Color[] C(string s) => s.Split(' ').Select(ColorTranslator.FromHtml).ToArray();
            Save("new-a", Pictures.Scene("Beach evening", C("#ff8030 #ff3080 #5030ff"), "Beach evening", false));
            foreach (var (tag, look) in new[] { ("icon", new Pictures.Look("icon", default)), ("dark", new("color", ColorTranslator.FromHtml("#7a1f5c"))), ("light", new("color", ColorTranslator.FromHtml("#f2e2a0"))) })
            {
                foreach (var kind in Pictures.LampKinds)
                {
                    Save($"look-{tag}-{kind}-on", Pictures.LampKey(kind, warm, [warm, ColorTranslator.FromHtml("#FF3FA4")], kind == "hue" ? null : "Ceiling", false, look));
                    Save($"look-{tag}-{kind}-off", Pictures.LampKey(kind, null, [], kind == "hue" ? null : "Ceiling", false, look));
                }
                foreach (var on in new[] { false, true })
                {
                    Save($"look-{tag}-stream-{on}", Pictures.Ring(Art.Paper(250), on ? 1 : 0, on, null, false, look));
                    Save($"look-{tag}-streamname-{on}", Pictures.Ring(Art.Paper(250), on ? 1 : 0, on, "Stream", false, look));
                    Save($"look-{tag}-scene-{on}", Pictures.Scene("Savanna", C("#ff8030 #ff3080 #5030ff"), "Savanna", on, look));
                    Save($"look-{tag}-reading-{on}", Pictures.Scene("Reading", C("#ffc27a"), "Reading", on, look));
                    Save($"look-{tag}-noname-{on}", Pictures.Scene("Blue", C("#2a5bff"), null, on, look));
                    Save($"look-{tag}-sleep-{on}", Pictures.Sleep(on ? "29 min" : "Sleep", on, look));
                }
            }
            var b = new Bridge();
            await b.LoadSetupAsync(); await b.LoadSwatchesAsync();
            foreach (var s in b.Scenes) Save("scene-" + s.Id, Pictures.Scene(Plugin.ShortName(s.Name), b.ColorsOf(s.Id), Plugin.ShortName(s.Name), false));
            foreach (var s in b.Scenes) Save("zon-" + s.Id, Pictures.Scene(Plugin.ShortName(s.Name), b.ColorsOf(s.Id), Plugin.ShortName(s.Name), true));
            return 0;
        }
        if (Arg("--snapshot") is { } snapDir)
        {
            // Diagnostic: what the bridge holds, for a pretend bridge in a test. No address and no key.
            var b = new Bridge();
            Directory.CreateDirectory(snapDir);
            foreach (var what in new[] { "groups", "scenes", "lights" })
                if (await b.RawAsync("/" + what) is { } all)
                {
                    if (what == "scenes") foreach (var id in all.Select(x => x.Key).ToList()) all[id] = (await b.RawAsync("/scenes/" + id))?.DeepClone();
                    File.WriteAllText(Path.Combine(snapDir, what + ".json"), all.ToJsonString());
                }
            return 0;
        }
        if (args.Contains("--dump"))
        {
            // Diagnostic: what the plugin sees of the bridge.
            var b = new Bridge();
            await b.LoadSetupAsync();
            await b.LoadLightsAsync();
            foreach (var g in b.Groups) Console.WriteLine($"group {g.Id} {g.Name} [{g.Type}] lights={string.Join(',', g.Lights)} lamps={string.Join(',', b.Lamps(g))}");
            foreach (var s in b.Scenes) Console.WriteLine($"scene {s.Group} {Plugin.ShortName(s.Name)}  ({s.Name})");
            var auto = Plugin.AutoGroup(b);
            Console.WriteLine("default group: " + auto?.Name);
            return 0;
        }

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }
}

/// <summary>A scene from the Hue app or one of your own, as the dial uses it.</summary>
internal sealed record SceneItem(string Id, string Name, string? Group, OwnScene? Own, string Swatch, Scene? Hue = null);

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Action { get; init; }
    public bool Key => !(Action.EndsWith(".dial") || Slider);
    /// <summary>The Color and White dials.</summary>
    public bool Slider => Action.EndsWith(".color") || Action.EndsWith(".white");
    public JsonObject Settings { get; set; } = new();
    public readonly Dictionary<string, string> Sent = new();
    public string? Layout;

    // Click, double-click, triple-click and hold
    public bool Pressed, HoldFired, TurnedWhilePressed;
    public int Count, Seq;
    public readonly DialStack.DoubleTap Taps = new();
    public DateTime LastUp = DateTime.MinValue;

    /// <summary>"Saved" on the Color dial, for a moment.</summary>
    public DateTime SavedUntil = DateTime.MinValue;
    // The sliders are redrawn at most ten times a second.
    public DateTime DrawnAt = DateTime.MinValue;
    public bool DrawLater;

    /// <summary>The ring of the Stream Light key fills since then.</summary>
    public DateTime FillAt = DateTime.MinValue;

    /// <summary>The bar is white while you turn, and a moment after.</summary>
    public DateTime TurningUntil = DateTime.MinValue;
}

/// <summary>What one room or zone shows right now, shared by every dial on it.</summary>
internal sealed class RoomView
{
    public bool On;
    public int Percent;
    public Color? Color;
    /// <summary>The scene this plugin last recalled here, shown while the lights stay on.</summary>
    public string? SceneId;
    /// <summary>The lights were seen in the colors of that scene; other colors after that mean the scene is over.</summary>
    public bool SceneSeen;
    /// <summary>The color of each light that is on, for the light strip.</summary>
    public List<Color> Each = new();
    // The Color and White dials: where they are, what still has to be sent, and what the lights were before it.
    public double? Hue;
    public int? Mired;
    public JsonObject? PendingColor;
    public bool ColorSending;
    public string? BackScene;
    public Dictionary<string, SavedLight>? Before;
    /// <summary>Our own change wins over what the bridge reports until then (the bridge needs a moment).</summary>
    public DateTime LocalUntil = DateTime.MinValue;
    // Brightness waiting to be sent: group commands go at most about three times a second.
    public int? PendingPercent;
    public bool Sending;
}

/// <summary>
/// Hue Control: a Stream Deck + dial for a room or zone of Philips Hue lights. Turn for brightness, press and turn
/// for the scenes, and click, double-click, triple-click, hold, tap, double tap and long touch each do what you choose.
/// Drawn in the Player style of the other dials. Two keys: the lights of a room (the same gestures) and one scene.
/// </summary>
internal sealed class Plugin
{
    private const string DialAction = "com.stan.hue.dial", LightKey = "com.stan.hue.light", SceneKey = "com.stan.hue.scene",
        HueKey = "com.stan.hue.key", SleepKey = "com.stan.hue.sleep", ColorDial = "com.stan.hue.color", WhiteDial = "com.stan.hue.white", StreamKey = "com.stan.hue.stream";

    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly Dictionary<string, RoomView> _rooms = new();
    private readonly Bridge _bridge = new();
    private readonly SleepTimer _sleep = SleepTimer.Load();
    private readonly StreamLight _stream = StreamLight.Load();
    private DateTime _setupAt = DateTime.MinValue;
    private string? _piContext;
    private string _pairMessage = "";

    private readonly DialStack.StackLink _stack;
    private readonly StanDialCover.CoverHost _cover;

    public Plugin(int port, string uuid, string register)
    {
        _port = port; _uuid = uuid; _register = register;
        _stack = new("com.stan.hue", m => WithGate(() => HandleAsync(m)), Log.Write);
        _cover = new("com.stan.hue", SendAsync, Log.Write);
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = PollLoop();
        // In a test the plugin that really runs keeps its links to the other plugins.
        if (Environment.GetEnvironmentVariable("STANHUE_DIR") is null && Environment.GetEnvironmentVariable("STANHUE_TEST") is null)
        {
            _ = _stack.RunAsync();
            _ = _cover.RunAsync();
            _ = StanRemote.Remote.Serve("hue", OnRemote, Log.Write);
        }
        else if (Environment.GetEnvironmentVariable("STAN_COVER_PIPE") is { Length: > 0 }) _ = _cover.RunAsync();
        _ = WatchDialSize();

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
            var message = JsonNode.Parse(text)!.AsObject();
            await GameVolume.Block.Heard(message, SendAsync);
            if (_cover.Take(message)) continue;
            await WithGate(() => HandleAsync(message));
        }
    }

    private async Task WithGate(Func<Task> f)
    {
        await _gate.WaitAsync();
        try { await f(); }
        catch (Exception e) { Log.Write("error: " + e); }
        finally { _gate.Release(); }
    }

    private async Task SendAsync(JsonObject msg)
    {
        if (_stack.Route(msg)) return;
        if (_cover.Holds(msg)) return;
        if (GameVolume.Block.Inks(msg)) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    private static string Str(Ctx c, string key, string fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;

    private static int Int(Ctx c, string key, int fallback) =>
        c.Settings[key] is JsonValue v ? (v.TryGetValue<int>(out var n) ? n : v.TryGetValue<string>(out var s) && int.TryParse(s, out n) ? n : fallback) : fallback;

    // ---------- defaults: keep in step with DEFAULTS in pi.html ----------

    // In a Hold Dial Stack a hold goes to the next dial.
    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none"
        : c.Action == SceneKey ? (key == "press1" ? "this" : "none")
        : c.Action == SleepKey ? (key == "press1" ? "sleep" : "none")
        : c.Action == StreamKey ? (key == "press1" ? "stream" : "none")
        : Str(c, key, (c.Action, key) switch
    {
        (ColorDial, "press1") => "save",
        (WhiteDial, "press1") => "back",
        (ColorDial or WhiteDial, _) => "none",
        (_, "press1") => "toggle",
        (LightKey or HueKey, "hold") => "here",
        (DialAction, "tap") => "toggle",
        (DialAction, "press2" or "touchHold") => "next",
        _ => "none",
    });

    /// <summary>The drawing: "auto" (the lamp that fits the room), one of Pictures.LampKinds, "rim" for a scene, or "plain" (only the color).</summary>
    private static string Picture(Ctx c) => Str(c, "picture", c.Action switch { SceneKey => "rim", HueKey => "hue", _ => "auto" });

    /// <summary>
    /// The look of a key. "fill" is the whole key in the color of the light, which was the only look before 1.4.0; it is
    /// kept as the picture "plain".
    /// </summary>
    private static Pictures.Look LookOf(Ctx c)
    {
        var back = Str(c, "color", "");
        return Str(c, "look", "") switch
        {
            "icon" => new("icon", default),
            "color" => new("color", ColorTranslator.FromHtml(back.Length == 7 && back[0] == '#' && back.Skip(1).All(char.IsAsciiHexDigit) ? back : "#1F6F94")),
            "border" => Pictures.Look.Border,
            _ => Picture(c) == "plain" ? new("fill", default) : Pictures.Look.Border,
        };
    }

    /// <summary>
    /// A dial from before 1.4.0 without a list of its own has only the scenes of its own room, and a scene of a bigger
    /// zone goes on that whole zone.
    /// </summary>
    private static bool OwnRoomOnly(Ctx c) => Str(c, "scenesFrom", "") == "room";

    private Group Target(Ctx c, Group g, SceneItem s) =>
        OwnRoomOnly(c) && s.Group != null && _bridge.Groups.FirstOrDefault(x => x.Id == s.Group) is { } own ? own : g;

    private static string PressTurn(Ctx c) => Str(c, "pressTurn", "scenes");
    private static int Step(Ctx c) => Math.Clamp(Int(c, "step", c.Action == ColorDial ? 2 : 5), 1, 25);
    private static int Percent(Ctx c) => Math.Clamp(Int(c, "percent", 100), 1, 100);
    /// <summary>The white of the Stream Light, in mired: 4000 K is a little warmer than plain white.</summary>
    private static int Mired(Ctx c) => Math.Clamp((int)Math.Round(1_000_000.0 / Math.Clamp(Int(c, "kelvin", 4000), 2000, 6500)), Coldest, Warmest);
    private static int Minutes(Ctx c) => Math.Clamp(Int(c, "minutes", 30), 1, 100);
    private static string RingSetting(Ctx c) => Str(c, PanelArt.RingKey, "app");

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = m["event"]?.GetValue<string>();
        var id = m["context"]?.GetValue<string>();
        var action = m["action"]?.GetValue<string>();
        var payload = m["payload"] as JsonObject;

        if (ev == "willAppear" && id != null && action != null)
        {
            var c = new Ctx { Id = id, Action = action, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            _contexts[id] = c;
            if (Upgrade(c) | (!c.Key && DialSize.EnsureId(c.Settings))) await SaveSettings(c);
            if (_bridge.Groups.Count == 0) await LoadSetup();
            await RenderAsync(c);
            return;
        }
        if (ev == "willDisappear" && id != null) { if (_contexts.Remove(id, out var gone)) gone.Taps.Cancel(); return; }
        if (id == null || !_contexts.TryGetValue(id, out var ctx)) return;

        switch (ev)
        {
            case "didReceiveSettings":
                // The panel can save before it got the version we wrote.
                var version = ctx.Settings["v"]?.DeepClone();
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                ctx.Settings["v"] ??= version;
                if (Upgrade(ctx) | (!ctx.Key && DialSize.EnsureId(ctx.Settings))) await SaveSettings(ctx);
                ctx.Sent.Clear(); ctx.Layout = null;
                if (ctx.Action == StreamKey) await ChangeStream(ctx);
                await RenderAsync(ctx);
                await SendPi(ctx);
                break;
            case "dialRotate":
                await OnRotate(ctx, payload!["ticks"]!.GetValue<int>(), payload["pressed"]?.GetValue<bool>() == true);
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
                ctx.Pressed = false; ctx.HoldFired = false; ctx.TurnedWhilePressed = false; ctx.Count = 0; ctx.Seq++;
                break;
            case "touchTap":
                if (payload?["hold"]?.GetValue<bool>() == true) { ctx.Taps.Cancel(); await Do(ctx, Gesture(ctx, "touchHold"), "touchHold"); }
                else await ctx.Taps.Tap(() => Do(ctx, Gesture(ctx, "tap"), "tap"), Gesture(ctx, "tap2") == "none" ? null : () => Do(ctx, Gesture(ctx, "tap2"), "tap2"), WithGate);
                break;
            case "propertyInspectorDidAppear":
                _piContext = ctx.Id;
                await LoadSetup();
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

    /// <summary>
    /// Settings version 2: drawn lamps, scenes with a rim, and other gestures on the key. A dial or key from before keeps
    /// how it was: the old defaults are written into it. Every version before wrote its number, so only settings that are
    /// empty are new; anything else without a number counts as old.
    /// </summary>
    private const int SettingsVersion = 2;

    private static bool Upgrade(Ctx c)
    {
        int version = c.Settings["v"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        if (version >= SettingsVersion) return false;
        // Stream Light is newer than the settings that changed.
        if (c.Action != StreamKey && (version == 1 || c.Settings.Any(x => x.Key != "v")))
        {
            void Keep(string key, string old) { if (c.Settings[key] == null) c.Settings[key] = old; }
            Keep("picture", "plain");
            if (c.Action is DialAction or LightKey) Keep("scenesFrom", "room");
            if (c.Action == LightKey) { Keep("press2", "next"); Keep("hold", "none"); Keep("label", Str(c, "showLevel", "on") == "off" ? "none" : "level"); }
        }
        c.Settings["v"] = SettingsVersion;
        return true;
    }

    private Task SaveSettings(Ctx c) => SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });

    // ---------- rooms and scenes ----------

    private async Task LoadSetup()
    {
        if (!_bridge.Paired) return;
        await _bridge.LoadSetupAsync();
        await _bridge.LoadSwatchesAsync();
        // The lights too: the default room is picked by its color lights.
        if (await _bridge.LoadLightsAsync())
            foreach (var g in _contexts.Values.Select(GroupOf).OfType<Group>().DistinctBy(g => g.Id)) UpdateRoom(g);
        _setupAt = DateTime.UtcNow;
    }

    /// <summary>
    /// The room or zone a new dial uses: the one with the most color lights; with a tie the one with the fewest other
    /// devices (so "All lights" without the smart plug wins over the room with it).
    /// </summary>
    internal static Group? AutoGroup(Bridge b) =>
        b.Groups.OrderByDescending(g => g.Lights.Count(l => b.Lights.GetValueOrDefault(l)?.Color == true))
            .ThenBy(g => g.Lights.Count)
            .ThenBy(g => g.Type == "Zone" ? 0 : 1)
            .FirstOrDefault();

    private Group? GroupOf(Ctx c)
    {
        // A key for a scene of the Hue app is about the room that scene is for.
        var id = c.Action == SceneKey && FindScene(Str(c, "scene", ""))?.Group is { } own ? own : Str(c, "group", "");
        return _bridge.Groups.FirstOrDefault(g => g.Id == id) ?? AutoGroup(_bridge);
    }

    /// <summary>Every scene: the Hue app's (with short names) and your own.</summary>
    private IEnumerable<SceneItem> AllScenes() =>
        _bridge.Scenes.Select(s => new SceneItem(s.Id, ShortName(s.Name), s.Group, null, _bridge.Swatches.GetValueOrDefault(s.Id) ?? "#333333", s))
            .Concat(OwnScenes.All.Select(o => new SceneItem(o.Id, o.Name, null, o, o.Color)));

    private SceneItem? FindScene(string? id) => id == null ? null : AllScenes().FirstOrDefault(s => s.Id == id);

    /// <summary>The scenes the dial goes through, in your order; with none chosen, the room's Hue scenes and your own.</summary>
    private List<SceneItem> ScenesOf(Ctx c, Group g)
    {
        if (c.Settings["scenes"] is JsonArray picked && picked.Count > 0)
        {
            var chosen = picked.Select(x => FindScene(x is JsonValue v && v.TryGetValue<string>(out var id) ? id : null)).OfType<SceneItem>().ToList();
            if (chosen.Count > 0) return chosen;
        }
        // A part of a bigger zone can also have the scenes of that zone, on its own lamps only.
        var lamps = _bridge.Lamps(g);
        var wider = _bridge.Groups.Where(x => !OwnRoomOnly(c) && x.Id != g.Id && _bridge.Lamps(x) is var l && l.Count > lamps.Count && lamps.All(l.Contains)).Select(x => x.Id).ToList();
        return AllScenes().Where(s => s.Group == g.Id || s.Own is { IsColor: true } || s.Own?.Lights.Keys.Any(lamps.Contains) == true || s.Group != null && wider.Contains(s.Group))
            .OrderBy(s => s.Group == g.Id ? 0 : s.Own == null ? 1 : 2).ToList();
    }

    /// <summary>"HUE / ALL / RED BULL" → "Red Bull"; a name in capitals gets ordinary capitals.</summary>
    internal static string ShortName(string name)
    {
        var last = name.Split('/').Select(p => p.Trim()).LastOrDefault(p => p.Length > 0) ?? name;
        if (last.Any(char.IsLetter) && last.Where(char.IsLetter).All(char.IsUpper))
            last = string.Join(' ', last.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Length <= 2 && w is "PC" or "TV" ? w : char.ToUpper(w[0]) + w[1..].ToLowerInvariant()));
        return last;
    }

    private RoomView Room(Group g)
    {
        if (!_rooms.TryGetValue(g.Id, out var r)) _rooms[g.Id] = r = new RoomView();
        return r;
    }

    /// <summary>A change we make ourselves shows at once on this room and on every room and zone inside it.</summary>
    private void Local(IReadOnlyCollection<string> lamps, Action<RoomView> change)
    {
        foreach (var g in _bridge.Groups)
            if (_bridge.Lamps(g) is { Count: > 0 } inside && inside.All(lamps.Contains))
            {
                var r = Room(g);
                change(r);
                r.LocalUntil = DateTime.UtcNow + TimeSpan.FromSeconds(2.5);
            }
    }

    /// <summary>What a lamp shows: while Sleep dims it the bridge already says "off", so then it is the level it has by now.</summary>
    private LightState Seen(string lamp)
    {
        var l = _bridge.Lights[lamp];
        return _sleep.LevelOf(lamp) is { } bri ? l with { On = true, Bri = bri } : l;
    }

    /// <summary>Brings a room up to date with what the bridge reports, unless we just changed it ourselves.</summary>
    private void UpdateRoom(Group g)
    {
        var r = Room(g);
        if (DateTime.UtcNow < r.LocalUntil) return;
        var lamps = _bridge.Lamps(g).Where(l => _bridge.Lights[l].Reachable).ToList();
        var on = lamps.Select(Seen).Where(l => l.On).ToList();
        if (on.Count > 0)
        {
            r.Each = on.Where(l => l.Color).Select(l => Art.FromXy(l.X, l.Y)).ToList();
            r.Color = Art.Average(r.Each);
            var (hue, saturation, _) = Pictures.Hsv(r.Color.Value);
            if (saturation < 0.25) r.Hue = null;
            else if (r.Hue is not { } was || Math.Abs(((hue - was) % 360 + 540) % 360 - 180) > 15) r.Hue = hue;
            r.Mired = on.All(l => l.Mode == "ct") ? (int)on.Average(l => l.Ct) : Art.MiredOf(on.Where(l => l.Color).Select(l => (l.X, l.Y)));
        }
        r.On = on.Count > 0;
        if (!r.On) { r.SceneId = null; r.Before = null; r.BackScene = null; return; }
        r.Percent = Math.Clamp((int)Math.Round(on.Average(l => l.Bri) / 254.0 * 100), 1, 100);

        // Which scene is on: also one from the Hue app, a wall switch or another plugin.
        if (FindScene(r.SceneId) is { } now && StatesOf(now) is { } mine)
        {
            if (Shows(mine, lamps, false)) r.SceneSeen = true;
            else if (r.SceneSeen) r.SceneId = null;
        }
        if (r.SceneId != null || lamps.Any(l => _sleep.LevelOf(l) != null)) return;
        r.SceneId = AllScenes().Where(s => StatesOf(s) is { } states && Shows(states, lamps, true))
            .OrderBy(s => s.Id == _sleep.Chosen ? 0 : s.Group == g.Id ? 1 : 2).FirstOrDefault()?.Id;
        r.SceneSeen = r.SceneId != null;
    }

    private Dictionary<string, SavedLight>? StatesOf(SceneItem s) =>
        s.Own is { } own ? own.IsColor ? null : own.Lights : _bridge.SceneStates.GetValueOrDefault(s.Id);

    /// <summary>Whether these lamps are in the colors of a scene (and in its brightness).</summary>
    private bool Shows(Dictionary<string, SavedLight> states, List<string> lamps, bool brightness) => lamps.Count > 0 && lamps.All(id =>
    {
        if (states.GetValueOrDefault(id) is not { } want) return false;
        var l = Seen(id);
        if (l.On != want.On) return false;
        if (!l.On) return true;
        if (brightness && Math.Abs(l.Bri - want.Bri) > 6) return false;
        if (want.Xy is { Length: 2 } xy) return Math.Abs(l.X - xy[0]) < 0.02 && Math.Abs(l.Y - xy[1]) < 0.02;
        return want.Ct is not { } ct || l.Mode == "ct" && Math.Abs(l.Ct - ct) <= 6;
    });

    // ---------- polling ----------

    private async Task PollLoop()
    {
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(1500);
            if (_contexts.Count == 0 || !_bridge.Paired) continue;
            bool setup = DateTime.UtcNow - _setupAt > TimeSpan.FromMinutes(2);
            if (setup) { await _bridge.LoadSetupAsync(); await _bridge.LoadSwatchesAsync(); }
            bool ok = await _bridge.LoadLightsAsync();
            await WithGate(async () =>
            {
                if (setup) _setupAt = DateTime.UtcNow;
                if (ok) { _sleep.Watch(_bridge); _stream.Watch(_bridge); }
                if (ok) foreach (var g in _contexts.Values.Select(GroupOf).OfType<Group>().DistinctBy(g => g.Id)) UpdateRoom(g);
                await RenderAll();
            });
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
                foreach (var c in _contexts.Values.ToList()) { c.Sent.Clear(); await RenderAsync(c); }
            });
        }
    }

    // ---------- turning ----------

    private async Task OnRotate(Ctx c, int ticks, bool pressed)
    {
        if (GroupOf(c) is not { } g) { await Alert(c); return; }
        if (c.Slider) { c.TurnedWhilePressed |= pressed; await Slide(c, g, ticks); return; }
        if (pressed)
        {
            c.TurnedWhilePressed = true;
            if (PressTurn(c) == "scenes") await StepScene(c, g, Math.Sign(ticks));
            return;
        }
        var r = Room(g);
        int pct = r.On ? r.Percent : 0;
        int target = Math.Clamp(pct + ticks * Step(c), 0, 100);
        // Turning up from off starts at the lowest step; turning down to 0 turns the lights off.
        if (!r.On && ticks < 0) return;
        var lamps = _bridge.Lamps(g);
        if (lamps.Count == 0) { await Alert(c); return; }
        _sleep.Leave(lamps, forget: true);
        Local(lamps, x => { x.Percent = Math.Max(target, 1); x.On = target > 0; });
        c.TurningUntil = DateTime.UtcNow + TimeSpan.FromSeconds(1.2);
        foreach (var l in lamps)
            if (_given.TryGetValue(l, out var given) && target > 0)
                _given[l] = (given.At, new SavedLight { On = given.Light.On, Bri = Math.Clamp((int)Math.Round(target / 100.0 * 254), 1, 254), Xy = given.Light.Xy, Ct = given.Light.Ct });
        r.PendingPercent = target;
        if (!r.Sending) _ = SendBrightness(g, r);
        await RenderTurn(c);
        // Back to the lights' color on the bar a moment after the last turn.
        var until = c.TurningUntil;
        _ = Task.Delay(1300).ContinueWith(_ => WithGate(async () => { if (c.TurningUntil == until && _contexts.ContainsKey(c.Id)) await RenderAsync(c); }));
    }

    /// <summary>Sends the newest brightness of a room, at most about three times a second (the bridge's pace for rooms).</summary>
    private async Task SendBrightness(Group g, RoomView r)
    {
        r.Sending = true;
        try
        {
            while (true)
            {
                int? pct;
                await _gate.WaitAsync();
                try { pct = r.PendingPercent; r.PendingPercent = null; if (pct == null) { r.Sending = false; return; } }
                finally { _gate.Release(); }
                var body = pct == 0
                    ? new JsonObject { ["on"] = false }
                    : new JsonObject { ["on"] = true, ["bri"] = Math.Clamp((int)Math.Round(pct.Value / 100.0 * 254), 1, 254), ["transitiontime"] = 2 };
                await _bridge.SetGroupAsync(g, body);
                await Task.Delay(Pace(_bridge.Lamps(g)));
            }
        }
        catch (Exception e) { Log.Write("brightness: " + e.Message); r.Sending = false; }
    }

    /// <summary>The bridge takes about three commands a second for a group and ten for single lamps.</summary>
    private int Pace(IReadOnlyCollection<string> lamps) => _bridge.ExactGroup(lamps) != null ? 330 : Math.Max(150, 100 * lamps.Count);

    // ---------- the Color and White dials ----------

    private const int Coldest = 153, Warmest = 500;

    /// <summary>Turns through every color, or from warm to cool white, on the lights that are on; the others stay off.</summary>
    private async Task Slide(Ctx c, Group g, int ticks)
    {
        var r = Room(g);
        bool white = c.Action == WhiteDial;
        var lamps = SlideLamps(g, white);
        if (!r.On || lamps.Count == 0) return;
        // What it was before the first turn, to go back to.
        if (r.Before == null || r.SceneId != null)
        {
            r.BackScene = r.SceneId;
            r.Before = lamps.ToDictionary(l => l, l => SavedLight.From(_bridge.Lights[l]));
        }
        double hue = r.Hue ?? 0;
        int mired = Math.Clamp(r.Mired ?? 366, Coldest, Warmest);
        Color color;
        JsonObject body;
        if (white)
        {
            mired = Math.Clamp(mired - (int)Math.Round(ticks * Step(c) / 100.0 * (Warmest - Coldest)), Coldest, Warmest);
            color = Art.FromCt(mired);
            body = new JsonObject { ["ct"] = mired, ["transitiontime"] = 2 };
        }
        else
        {
            hue = ((hue + ticks * Step(c) * 3.6) % 360 + 360) % 360;
            color = Pictures.FromHue(hue);
            var (x, y) = Art.ToXy(color);
            body = new JsonObject { ["xy"] = new JsonArray(x, y), ["transitiontime"] = 2 };
        }
        foreach (var l in lamps) _given.Remove(l);
        if (white) _stream.Follow(lamps, mired); else _stream.Leave(lamps);
        void Show(RoomView v)
        {
            v.SceneId = null;
            v.Color = color;
            v.Each = new() { color };
            v.Hue = white ? null : hue;
            v.Mired = white ? mired : null;
        }
        Local(_bridge.Lamps(g), v => { if (v.On) Show(v); });
        c.SavedUntil = DateTime.MinValue;
        r.PendingColor = body;
        if (!r.ColorSending) _ = SendColor(g, r, white);
        await RenderTurn(c);
    }

    /// <summary>The lamps the slider changes: those that are on (and have color).</summary>
    private List<string> SlideLamps(Group g, bool white) =>
        _bridge.Lamps(g).Where(l => Seen(l) is { On: true, Reachable: true } s && (white || s.Color)).ToList();

    private async Task SendColor(Group g, RoomView r, bool white)
    {
        r.ColorSending = true;
        try
        {
            while (true)
            {
                JsonObject? body;
                List<string> lamps;
                await _gate.WaitAsync();
                try
                {
                    body = r.PendingColor; r.PendingColor = null;
                    if (body == null) { r.ColorSending = false; return; }
                    lamps = SlideLamps(g, white);
                }
                finally { _gate.Release(); }
                await _bridge.SetLampsAsync(lamps, body);
                await Task.Delay(Pace(lamps));
            }
        }
        catch (Exception e) { Log.Write("color: " + e.Message); r.ColorSending = false; }
    }

    /// <summary>Keeps the lights as they are now as a scene of your own, named after the color.</summary>
    private async Task SaveColor(Ctx c, Group g, RoomView r)
    {
        if (!r.On) { await Alert(c); return; }
        if (FindScene(r.SceneId)?.Own == null)
        {
            if (r.PendingColor is { } last) { r.PendingColor = null; await _bridge.SetLampsAsync(SlideLamps(g, false), last); }
            await Task.Delay(350);
            if (!await _bridge.LoadLightsAsync()) { await Alert(c); return; }
            string color = r.Hue is { } hue ? Pictures.HueName(hue) : "White", name = "My " + color.ToLowerInvariant();
            for (int n = 2; OwnScenes.All.Any(s => s.Name == name); n++) name = $"My {color.ToLowerInvariant()} {n}";
            var saved = OwnScenes.Put(new JsonObject { ["name"] = name, ["kind"] = "lights" }, g, _bridge);
            r.SceneId = saved.Id;
            r.SceneSeen = false;
            _sleep.Choose(saved.Id);
            Log.Write("scene saved: " + name);
        }
        c.SavedUntil = DateTime.UtcNow + TimeSpan.FromSeconds(1.8);
        await RenderAll();
        _ = Task.Delay(1900).ContinueWith(_ => WithGate(async () => { if (_contexts.ContainsKey(c.Id)) await RenderAsync(c); }));
    }

    /// <summary>Back to the scene from before the Color or White dial; without one, to the colors the lights had.</summary>
    private async Task Back(Ctx c, Group g, RoomView r)
    {
        r.PendingColor = null;
        if (FindScene(r.BackScene ?? r.SceneId) is { } scene) { await Recall(g, scene); return; }
        if (r.Before is not { } before) { await Alert(c); return; }
        await Task.WhenAll(before.Select(x => _bridge.SetLightAsync(x.Key, x.Value.Body(4))));
        r.Before = null;
        await Refresh(_bridge.Lamps(g), null);
    }

    // ---------- Sleep ----------

    /// <summary>Dims the lights to off in the chosen time. The bridge does the dimming, so the PC may be switched off. Again: stop.</summary>
    private async Task ToggleSleep(Ctx c, Group g)
    {
        if (_sleep.Running)
        {
            // Stay at the brightness of this moment.
            var levels = _sleep.Stop();
            await Task.WhenAll(levels.Select(x => _bridge.SetLightAsync(x.Key, new JsonObject { ["on"] = true, ["bri"] = x.Value, ["transitiontime"] = 4 })));
            await Refresh(levels.Keys, null);
            return;
        }
        if (!await _bridge.LoadLightsAsync()) { await Alert(c); return; }
        var on = _bridge.Lamps(g).Where(l => _bridge.Lights[l] is { On: true, Reachable: true }).ToDictionary(l => l, l => _bridge.Lights[l].Bri);
        if (on.Count == 0) { await Alert(c); return; }
        _sleep.Start(on, Minutes(c));
        await RenderAll();
        await _bridge.SetLampsAsync(on.Keys, new JsonObject { ["on"] = false, ["transitiontime"] = Minutes(c) * 600 });
        Log.Write($"sleep: {g.Name}, {on.Count} lamps in {Minutes(c)} minutes");
    }

    // ---------- Stream Light ----------

    /// <summary>
    /// What this plugin gave a lamp last. For some seconds the bridge can tell a color from halfway the change; how a
    /// lamp is then follows from what it was given, as long as another lamp shows that nobody changed them since.
    /// </summary>
    private readonly Dictionary<string, (DateTime At, SavedLight Light)> _given = new();

    private void Give(string lamp, SavedLight light) => _given[lamp] = (DateTime.UtcNow, light);

    private SavedLight Now(string lamp)
    {
        var now = SavedLight.From(_bridge.Lights[lamp]);
        if (!_given.TryGetValue(lamp, out var g) || !g.Light.On || !now.On || !g.Light.HasColor) return now;
        var age = (DateTime.UtcNow - g.At).TotalSeconds;
        bool sure = age < 4 || age < 15 && _given.Any(x => x.Key != lamp && x.Value.Light.On && Math.Abs((x.Value.At - g.At).TotalSeconds) < 1
            && _bridge.Lights.GetValueOrDefault(x.Key) is { } other && StreamLight.Back(x.Value.Light, other));
        return sure ? g.Light : now;
    }

    /// <summary>White light for the camera on all these lamps; again: every lamp as it was, also those that were off.</summary>
    private async Task ToggleStream(Ctx c, Group g)
    {
        if (!await _bridge.LoadLightsAsync()) { await Alert(c); return; }
        _stream.Watch(_bridge);
        if (_stream.Active(g, _bridge)) { await EndStream(c, g); return; }
        var lamps = _bridge.Lamps(g).Where(l => _bridge.Lights[l].Reachable).ToList();
        if (lamps.Count == 0) { await Alert(c); return; }
        // The scene each room and zone inside it has, so it counts as the scene again afterwards.
        var scenes = _bridge.Groups.Where(x => _bridge.Lamps(x) is { Count: > 0 } inside && inside.All(lamps.Contains) && Room(x).SceneId != null).ToDictionary(x => x.Id, x => Room(x).SceneId!);
        if (!_stream.Begin(g, lamps.ToDictionary(l => l, Now), scenes, Mired(c), Percent(c))) { await Alert(c); return; }
        _sleep.Leave(lamps, forget: true);
        _stream.Follow(lamps, Mired(c)); // also for another Stream Light key on a part of these lamps
        _ = Fill(c);
        await ShineStream(lamps, Mired(c), Percent(c));
        Log.Write($"stream light: {g.Name}, {lamps.Count} lamps");
        await Refresh(lamps, null);
    }

    private async Task ShineStream(List<string> lamps, int mired, int percent)
    {
        var color = Art.FromCt(mired);
        foreach (var l in lamps)
            if (_bridge.Lights[l].HasCt) Give(l, new SavedLight { On = true, Bri = Math.Clamp((int)Math.Round(percent / 100.0 * 254), 1, 254), Ct = mired }); else _given.Remove(l);
        Local(lamps, r => { r.SceneId = null; r.SceneSeen = false; r.On = true; r.Percent = percent; r.Color = color; r.Each = new() { color }; r.Hue = null; r.Mired = mired; r.PendingPercent = null; r.PendingColor = null; r.Before = null; r.BackScene = null; });
        await RenderAll();
        // One command for lamps that take the same one.
        foreach (var same in lamps.GroupBy(l => StreamLight.Light(_bridge.Lights[l], mired, percent).ToJsonString()).ToList())
            await _bridge.SetLampsAsync(same.ToList(), JsonNode.Parse(same.Key)!.AsObject());
    }

    /// <summary>Another warmth or brightness in the settings shows at once while the stream light is on.</summary>
    private async Task ChangeStream(Ctx c)
    {
        if (GroupOf(c) is not { } g || _stream.Of(g) is not { } e || e.Mired == Mired(c) && e.Percent == Percent(c) || !_stream.Active(g, _bridge)) return;
        var lamps = _stream.Left(g, _bridge);
        (e.Mired, e.Percent) = (Mired(c), Percent(c));
        _stream.Follow(lamps, e.Mired);
        await ShineStream(lamps, Mired(c), Percent(c));
    }

    /// <summary>
    /// Every lamp back to how it was. A scene of the Hue app is given as that scene, because only that brings back all
    /// colors of a gradient light. A lamp that was off first gets its old color and brightness, for when it goes on again.
    /// </summary>
    private async Task EndStream(Ctx c, Group g)
    {
        var e = _stream.Of(g)!;
        var lamps = _stream.Left(g, _bridge);
        e.Ending = true;
        foreach (var l in lamps) Give(l, e.Before[l]);
        _sleep.Leave(lamps, forget: true);
        var before = lamps.ToDictionary(l => l, l => e.Before[l]);
        // Only a room of which every lamp goes back has its scene again.
        var scenes = _bridge.Groups.Where(x => e.Scenes.ContainsKey(x.Id) && _bridge.Lamps(x) is { Count: > 0 } inside && inside.All(before.ContainsKey) && FindScene(e.Scenes[x.Id]) != null)
            .OrderByDescending(x => x.Lights.Count).ToList();
        _stream.Returned(g, before);
        void Restore(string? keep) => Local(lamps, r => { r.SceneId = keep; r.SceneSeen = false; r.On = before.Values.Any(l => l.On); r.PendingPercent = null; r.PendingColor = null; r.Before = null; r.BackScene = null; });
        Restore(null);
        _ = Fill(c, leaving: true);
        await RenderAll();

        var off = before.Where(x => !x.Value.On).ToList();
        await Task.WhenAll(off.Select(x => _bridge.SetLightAsync(x.Key, OldColor(x.Value))));
        if (off.Count > 0) await Task.Delay(300);
        var left = before.Where(x => x.Value.On).ToDictionary(x => x.Key, x => x.Value);
        foreach (var x in scenes)
        {
            var inside = _bridge.Lamps(x);
            if (FindScene(e.Scenes[x.Id]) is not { Hue: { } hue } scene || StatesOf(scene) is not { } states || !inside.Any(left.ContainsKey) || !inside.All(l => states.GetValueOrDefault(l) is { } s && SameColor(s, before[l]))) continue;
            await _bridge.RecallAsync(hue, inside);
            foreach (var l in inside)
                // Dimmed after the scene was set: that too.
                if (left.Remove(l, out var was) && Math.Abs(was.Bri - states[l].Bri) > 2) await _bridge.SetLightAsync(l, new JsonObject { ["bri"] = Math.Clamp(was.Bri, 1, 254), ["transitiontime"] = 4 });
        }
        await Task.WhenAll(left.Select(x => _bridge.SetLightAsync(x.Key, x.Value.Body(4))).Concat(off.Select(x => _bridge.SetLightAsync(x.Key, new JsonObject { ["on"] = false }))));

        // Look whether it worked, and give what the bridge missed once more.
        await Task.Delay(700);
        bool ok = await _bridge.LoadLightsAsync();
        var missed = ok ? before.Where(x => _bridge.Lights.GetValueOrDefault(x.Key) is { Reachable: true } now && !StreamLight.Back(x.Value, now)).ToList() : new();
        if (missed.Count > 0)
        {
            Log.Write($"stream light: again for {string.Join(',', missed.Select(x => x.Key))}");
            await Task.WhenAll(missed.Select(x => _bridge.SetLightAsync(x.Key, x.Value.On ? x.Value.Body(4) : new JsonObject { ["on"] = false })));
        }
        // Without an answer it stays on, so you can press again.
        if (!_bridge.Online || !ok) { e.Ending = false; await Alert(c); await RenderAll(); return; }
        _stream.End(g);
        Log.Write($"stream light off: {g.Name}, {lamps.Count} lamps back");
        await Refresh(lamps, null);
        foreach (var x in scenes) if (Room(x) is { On: true } r) { r.SceneId = e.Scenes[x.Id]; r.SceneSeen = false; }
        await RenderAll();
    }

    private static JsonObject OldColor(SavedLight l)
    {
        var body = l.Body(1);
        body["bri"] = Math.Clamp(l.Bri, 1, 254);
        if (l.Xy is { Length: 2 } xy) body["xy"] = new JsonArray(xy[0], xy[1]); else if (l.Ct is { } ct) body["ct"] = ct;
        body.Remove("on"); // it is on now, and goes off after this
        return body;
    }

    private static bool SameColor(SavedLight scene, SavedLight was) => scene.On == was.On && (!was.On
        || (scene.Xy is { Length: 2 } a ? was.Xy is { Length: 2 } b && Math.Abs(a[0] - b[0]) < 0.02 && Math.Abs(a[1] - b[1]) < 0.02
            : scene.Ct is not { } ct || was.Ct is { } now && Math.Abs(ct - now) <= 6));

    private const double FillTime = 0.9;

    private string RingImage(Ctx c, double fill, bool on, bool offline, Pictures.Look look, double leaving = 0) =>
        Pictures.Ring(Art.Paper(Mired(c)), fill, on, Str(c, "showName", "off") == "on" ? "Stream" : null, offline, look, leaving);

    /// <summary>The ring fills once, or runs empty when the light goes off, beside the commands to the lamps.</summary>
    private async Task Fill(Ctx c, bool leaving = false)
    {
        try
        {
            c.FillAt = DateTime.UtcNow;
            var look = LookOf(c);
            for (double t = 0; t < FillTime; t = (DateTime.UtcNow - c.FillAt).TotalSeconds)
            {
                double x = t / FillTime, eased = x * x * (3 - 2 * x);
                await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = leaving ? RingImage(c, 1, true, false, look, Math.Round(x * 25) / 25) : RingImage(c, Math.Round(eased * 25) / 25, true, false, look), ["target"] = 0 } });
                await Task.Delay(60);
            }
        }
        catch (Exception e) { Log.Write("ring: " + e.Message); }
        await WithGate(async () => { c.FillAt = DateTime.MinValue; c.Sent.Clear(); if (_contexts.GetValueOrDefault(c.Id) == c) await RenderAsync(c); });
    }

    /// <summary>Reads the lights again shortly after a change and shows what they are.</summary>
    private async Task Refresh(IReadOnlyCollection<string> lamps, string? scene)
    {
        await RenderAll();
        await Task.Delay(400);
        bool ok = await _bridge.LoadLightsAsync();
        foreach (var g in _bridge.Groups)
            if (ok && _bridge.Lamps(g) is { Count: > 0 } inside && inside.Any(lamps.Contains))
            {
                var r = Room(g);
                r.LocalUntil = DateTime.MinValue;
                UpdateRoom(g);
                if (scene != null && inside.All(lamps.Contains)) r.SceneId = scene;
            }
        await RenderAll();
    }

    // ---------- gestures ----------

    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(350), HoldTime = TimeSpan.FromMilliseconds(500);

    /// <summary>How many clicks a gesture can need: a single click acts at once when double- and triple-click do nothing.</summary>
    private static int MaxClicks(Ctx c) => Gesture(c, "press3") != "none" ? 3 : Gesture(c, "press2") != "none" ? 2 : 1;

    private void OnDown(Ctx c)
    {
        c.Pressed = true;
        c.HoldFired = false;
        c.TurnedWhilePressed = false;
        if (DateTime.UtcNow - c.LastUp > ClickWindow) c.Count = 0;
        c.Count++;
        int seq = ++c.Seq;
        if (c.Count == 1 && Gesture(c, "hold") != "none")
            _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(async () =>
            {
                if (c.Seq != seq || !c.Pressed || c.TurnedWhilePressed) return;
                c.HoldFired = true;
                await Do(c, Gesture(c, "hold"), "hold");
            }));
    }

    private async Task OnUp(Ctx c)
    {
        c.Pressed = false;
        c.LastUp = DateTime.UtcNow;
        int seq = ++c.Seq;
        // Press and turn, or a hold that already acted: no click.
        if (c.HoldFired || c.TurnedWhilePressed) { c.Count = 0; return; }
        if (c.Count >= MaxClicks(c))
        {
            var key = $"press{Math.Min(c.Count, 3)}";
            c.Count = 0;
            await Do(c, Gesture(c, key), key);
            return;
        }
        _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Seq != seq || c.Pressed) return;
            var key = $"press{Math.Clamp(c.Count, 1, 3)}";
            c.Count = 0;
            await Do(c, Gesture(c, key), key);
        }));
    }

    private async Task Do(Ctx c, string what, string gesture)
    {
        if (what == "none") return;
        if (what == "page")
        {
            // A page of the profile you are in, for instance the one with all your lights: the Pages plugin goes there.
            int page = int.TryParse(c.Settings[gesture + "Page"]?.ToString(), out var n) && n > 0 ? n : 1;
            _ = Task.Run(async () =>
            {
                try { if ((bool?)(await StanRemote.Remote.Ask("pages", new JsonObject { ["cmd"] = "go", ["page"] = page }, 4))?["ok"] == true) return; }
                catch (Exception e) { Log.Write("page: " + e.Message); }
                await WithGate(() => Alert(c));
            });
            return;
        }
        if (!_bridge.Paired || GroupOf(c) is not { } g || _bridge.Lamps(g).Count == 0) { await Alert(c); return; }
        var r = Room(g);
        switch (what)
        {
            case "toggle": await SetOn(g, r, !r.On); break;
            case "on": await SetOn(g, r, true); break;
            case "off": await SetOn(g, r, false); break;
            case "next": await StepScene(c, g, 1); break;
            case "previous": await StepScene(c, g, -1); break;
            case "this":
                if (FindScene(Str(c, "scene", "")) is not { } mine) await Alert(c);
                else if (r.On && r.SceneId == mine.Id && Str(c, "again", "none") == "off") await SetOn(g, r, false);
                else await Recall(g, mine);
                break;
            case "here":
                // The scene you chose last, on these lights only.
                if ((FindScene(_sleep.Chosen) ?? (AutoGroup(_bridge) is { } all ? FindScene(Room(all).SceneId) : null)) is { } chosen) await Recall(g, chosen, choose: false);
                else await Alert(c);
                break;
            case "save": await SaveColor(c, g, r); break;
            case "back": await Back(c, g, r); break;
            case "sleep": await ToggleSleep(c, g); break;
            case "stream": await ToggleStream(c, g); break;
            case "scene":
                if (FindScene(Str(c, gesture + "Scene", "")) is { } scene) await Recall(Target(c, g, scene), scene);
                else await Alert(c);
                break;
        }
        if (!_bridge.Online) await Alert(c);
    }

    /// <summary>The Setup key: the rooms and scenes there are, a scene, or the lights off.</summary>
    private async Task<JsonObject> OnRemote(JsonObject m)
    {
        var reply = new JsonObject();
        await WithGate(async () =>
        {
            if (!_bridge.Paired) { reply["error"] = "not connected to a bridge"; return; }
            if (_bridge.Groups.Count == 0) await LoadSetup();
            if ((string?)m["cmd"] == "list")
            {
                var names = _bridge.Groups.ToDictionary(g => g.Id, g => g.Name);
                reply["rooms"] = new JsonArray(_bridge.Groups.Where(g => _bridge.Lamps(g).Count > 0).OrderBy(g => g.Name).Select(g => (JsonNode)new JsonObject { ["id"] = g.Id, ["name"] = g.Name }).ToArray());
                reply["scenes"] = new JsonArray(AllScenes().Select(s => (JsonNode)new JsonObject
                    { ["id"] = s.Id, ["name"] = s.Name, ["room"] = s.Group is { } r ? names.GetValueOrDefault(r) ?? "" : "" }).ToArray());
                return;
            }
            var scene = (string?)m["cmd"] == "scene" ? FindScene((string?)m["scene"]) : null;
            if ((string?)m["cmd"] == "scene" && scene == null) { reply["error"] = "the scene no longer exists"; return; }
            var room = scene?.Group ?? (string?)m["room"];
            if ((_bridge.Groups.FirstOrDefault(g => g.Id == room) ?? AutoGroup(_bridge)) is not { } group) { reply["error"] = "no rooms found"; return; }
            if (scene != null) await Recall(group, scene); else await SetOn(group, Room(group), false);
            if (_bridge.Online) reply["ok"] = true; else reply["error"] = "the bridge is offline";
        });
        if (reply.Count == 0) reply["error"] = "failed, see the log";
        return reply;
    }

    private async Task SetOn(Group g, RoomView r, bool on)
    {
        var lamps = _bridge.Lamps(g);
        // After Sleep the lamps would come back at their last, lowest level: give them the brightness from before it.
        var levels = on ? _sleep.LevelsBefore(lamps) : new();
        _sleep.Leave(lamps, forget: on);
        Local(lamps, x => { x.On = on; x.PendingPercent = null; x.PendingColor = null; });
        await RenderAll();
        if (levels.Count == 0) { await _bridge.SetGroupAsync(g, new JsonObject { ["on"] = on }); return; }
        await Task.WhenAll(lamps.Select(l => _bridge.SetLightAsync(l, levels.TryGetValue(l, out int bri)
            ? new JsonObject { ["on"] = true, ["bri"] = bri, ["transitiontime"] = 4 } : new JsonObject { ["on"] = true })));
    }

    private async Task StepScene(Ctx c, Group g, int dir)
    {
        var list = ScenesOf(c, g);
        if (list.Count == 0) { await Alert(c); return; }
        var r = Room(g);
        int i = list.FindIndex(s => s.Id == r.SceneId);
        int next = i < 0 ? (dir > 0 ? 0 : list.Count - 1) : ((i + dir) % list.Count + list.Count) % list.Count;
        await Recall(Target(c, g, list[next]), list[next]);
    }

    /// <summary>
    /// Puts a scene on the lights of a room. A scene of a bigger zone goes on this part of it only; a scene of a room
    /// elsewhere goes on its own room.
    /// </summary>
    private async Task Recall(Group g, SceneItem s, bool choose = true)
    {
        var lamps = _bridge.Lamps(g);
        if (StatesOf(s) is { } states)
        {
            var both = lamps.Where(states.ContainsKey).ToList();
            lamps = both.Count > 0 ? both : states.Keys.Where(_bridge.IsLamp).ToList();
        }
        if (choose) _sleep.Choose(s.Id);
        _stream.Leave(lamps);
        foreach (var l in lamps) if (StatesOf(s)?.GetValueOrDefault(l) is { } gets) Give(l, gets); else _given.Remove(l);
        _sleep.Leave(lamps, forget: true);
        Local(lamps, r => { r.SceneId = s.Id; r.SceneSeen = false; r.On = true; r.PendingPercent = null; r.PendingColor = null; r.Before = null; r.BackScene = null; });
        await RenderAll();
        // Colors and brightness come back with what the bridge says.
        if (s.Own != null) await OwnScenes.RecallAsync(s.Own, lamps, _bridge);
        else if (s.Hue != null) await _bridge.RecallAsync(s.Hue, lamps);
        await Refresh(lamps, s.Id);
    }

    private Task Alert(Ctx c) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    // ---------- drawing ----------

    private DateTime _othersAt = DateTime.MinValue;
    private bool _othersLater;

    /// <summary>While a dial turns: the dial itself follows at most ten times a second, everything else four times.</summary>
    private async Task RenderTurn(Ctx c)
    {
        if (c.Slider) await RenderSlider(c);
        else if (DateTime.UtcNow - c.DrawnAt >= TimeSpan.FromMilliseconds(100)) { c.DrawnAt = DateTime.UtcNow; await RenderAsync(c); }
        if (_othersLater) return;
        _othersLater = true;
        var wait = _othersAt + TimeSpan.FromMilliseconds(250) - DateTime.UtcNow;
        _ = Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(100)).ContinueWith(_ => WithGate(async () =>
        {
            _othersLater = false;
            _othersAt = DateTime.UtcNow;
            await RenderAll();
        }));
    }

    private async Task RenderAll()
    {
        foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
    }

    private const string White = "#FFFFFF", Dim = "#777777", OffBar = "#555555";
    private static readonly string BulbIcon = Art.SvgUrl(Art.BulbSvg("#fff"));

    private async Task RenderKey(Ctx c)
    {
        using var block = GameVolume.Block.Use(GameVolume.Block.Of(c.Id));
        var g = GroupOf(c);
        bool ready = _bridge.Paired && _bridge.Online && g != null;
        var r = g != null ? Room(g) : new RoomView();
        string image;
        var look = LookOf(c);
        if (c.Action == SceneKey)
        {
            var scene = FindScene(Str(c, "scene", ""));
            bool name = Str(c, "showName", "on") != "off";
            bool active = ready && r.On && scene != null && r.SceneId == scene.Id;
            image = scene == null ? Art.SceneKey(null, _bridge.Paired ? "Choose a scene" : "Not set up", false)
                : look.Style != "fill" ? Pictures.Scene(Str(c, "picture", "on") == "off" ? "" : scene.Name, ColorsOf(scene), name ? scene.Name : null, active, look)
                : Art.SceneKey(ColorTranslator.FromHtml(scene.Swatch), name ? scene.Name : null, active);
        }
        else if (c.Action == SleepKey)
            image = Pictures.Sleep(_sleep.Running ? $"{_sleep.MinutesLeft} min" : Str(c, "showName", "on") == "off" ? null : "Sleep", _sleep.Running, look);
        else if (c.Action == StreamKey)
        {
            var filling = (DateTime.UtcNow - c.FillAt).TotalSeconds;
            if (filling < FillTime) return; // Fill draws it
            bool on = ready && _stream.Active(g!, _bridge);
            image = RingImage(c, on ? 1 : 0, on, !ready, look);
        }
        else
        {
            bool on = ready && r.On;
            string? label = Str(c, "label", c.Action == HueKey ? "none" : "name") switch
            {
                "none" => null,
                "level" => on ? r.Percent + "%" : null,
                _ => Str(c, "name", g?.Name ?? "Hue"),
            };
            image = look.Style == "fill" ? Art.LightKey(on ? r.Color ?? Color.White : null, on ? label : null, !ready)
                : Pictures.LampKey(LampKind(c, g), on ? r.Color ?? Color.White : null, r.Each, label, !ready, look);
        }
        if (c.Sent.GetValueOrDefault("key") == image) return;
        c.Sent["key"] = image;
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    private IReadOnlyList<Color> ColorsOf(SceneItem s) =>
        s.Own is { } own ? own.IsColor ? [ColorTranslator.FromHtml(own.Color)] : own.Lights.Values.Where(l => l.On && l.HasColor).Select(l => l.Shown).ToList() : _bridge.ColorsOf(s.Id);

    /// <summary>The lamp to draw: the one you chose, or what fits the name or the lamps of the room.</summary>
    private string LampKind(Ctx c, Group? g)
    {
        var chosen = Picture(c);
        if (Pictures.LampKinds.Contains(chosen)) return chosen;
        if (c.Action == HueKey) return "hue";
        if (g == null || g.Id == AutoGroup(_bridge)?.Id) return "bulb";
        string? Kind(string text) =>
            new[] { "plafond", "ceiling", "pendant", "spot" }.Any(text.Contains) ? "ceiling"
            : new[] { "gradient", "strip", "led", "lightbar" }.Any(text.Contains) ? "strip"
            : new[] { "nacht", "bed", "night", "table", "tafel", "bureau", "desk", "floor" }.Any(text.Contains) ? "bedside" : null;
        return Kind(g.Name.ToLowerInvariant())
            ?? _bridge.Lamps(g).Select(l => Kind(_bridge.Lights[l].Archetype.ToLowerInvariant())).GroupBy(k => k).OrderByDescending(k => k.Count()).FirstOrDefault()?.Key ?? "bulb";
    }

    /// <summary>The Color and White dials: a name, what it is now, and the bar with a ring.</summary>
    private async Task RenderSlider(Ctx c)
    {
        var wait = c.DrawnAt + TimeSpan.FromMilliseconds(100) - DateTime.UtcNow;
        if (wait > TimeSpan.Zero)
        {
            if (c.DrawLater) return;
            c.DrawLater = true;
            _ = Task.Delay(wait).ContinueWith(_ => WithGate(async () => { c.DrawLater = false; if (_contexts.ContainsKey(c.Id)) await RenderSlider(c); }));
            return;
        }
        if (BoldDial.On(c.Id, c.Settings))
        {
            c.Layout = null; c.Sent.Clear(); // for when it gets its own look back
            BoldDial.Show(c.Id, c.Settings, SendAsync, BoldSlider(c));
            return;
        }
        if (c.Layout != "layouts/slider.json")
        {
            c.Layout = "layouts/slider.json";
            c.Sent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = c.Layout } });
        }
        var g = GroupOf(c);
        bool ready = _bridge.Paired && _bridge.Online && g != null, white = c.Action == WhiteDial, panel = DialSize.IsPanel(c.Settings);
        var r = g != null ? Room(g) : new RoomView();
        bool on = ready && r.On;
        double? at = white ? r.Mired is { } m ? (Warmest - Math.Clamp(m, Coldest, Warmest)) / (double)(Warmest - Coldest) : null
            : r.Hue is { } h ? Pictures.HuePosition(h) : null;
        string state = !_bridge.Paired ? "Not set up" : !_bridge.Online ? "Offline" : !on ? "Off"
            : DateTime.UtcNow < c.SavedUntil ? "Saved"
            : white ? at is { } w ? w < 0.35 ? "Warm" : w > 0.65 ? "Cool" : "Neutral" : "" : r.Hue is { } hue ? Pictures.HueName(hue) : "";
        string? ring = RingSetting(c) switch { "off" => null, { Length: 7 } own when own[0] == '#' => own, _ => ready ? Art.Hex(r.Color ?? Color.White) : Dim };
        int before = c.Sent.Count == 0 ? -1 : c.Sent.Values.Sum(v => v.GetHashCode() & 0xFFFFFF);
        await SendChanged(c, new()
        {
            ["base"] = new() { ["opacity"] = panel ? 0 : 1 },
            ["name"] = new() { ["value"] = white ? "White" : "Color", ["color"] = ready ? "#FFFFFF" : Dim },
            ["state"] = new() { ["value"] = state },
            ["strip"] = new() { ["value"] = Pictures.Slider(white, at, on) },
            ["ring"] = new() { ["value"] = PanelArt.Ring(ring, panel, on ? 1f : 0.4f) },
        });
        if (c.Sent.Values.Sum(v => v.GetHashCode() & 0xFFFFFF) != before) c.DrawnAt = DateTime.UtcNow;
    }

    private async Task RenderAsync(Ctx c)
    {
        if (c.Key) { await RenderKey(c); return; }
        if (c.Slider) { await RenderSlider(c); return; }
        if (BoldDial.On(c.Id, c.Settings))
        {
            c.Layout = null; c.Sent.Clear(); // for when it gets its own look back
            BoldDial.Show(c.Id, c.Settings, SendAsync, BoldRoom(c));
            return;
        }
        if (c.Layout != "layouts/player.json")
        {
            c.Layout = "layouts/player.json";
            c.Sent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = c.Layout } });
        }
        var g = GroupOf(c);
        bool ready = _bridge.Paired && _bridge.Online && g != null;
        var r = g != null ? Room(g) : new RoomView();
        bool on = ready && r.On;
        bool turning = DateTime.UtcNow < c.TurningUntil;
        bool panel = DialSize.IsPanel(c.Settings);

        string title = g?.Name ?? "Hue";
        string second = !_bridge.Paired ? "Not set up" : !_bridge.Online ? "Bridge offline" : g == null ? "No rooms found"
            : !r.On ? "Off" : FindScene(r.SceneId) is { } sc ? sc.Name : "On";
        var color = r.Color ?? Color.White;
        string? ring = RingSetting(c) switch
        {
            "off" => null,
            { Length: 7 } own when own[0] == '#' => own,
            _ => ready ? Art.Hex(color) : Dim,
        };

        var items = new Dictionary<string, JsonObject>
        {
            ["base"] = new() { ["opacity"] = panel ? 0 : 1 },
            ["cover"] = new() { ["value"] = Picture(c) == "plain" ? Art.Cover(on ? color : null) : Pictures.LampCover(LampKind(c, g), on ? color : null, r.Each) },
            ["title"] = new() { ["value"] = title, ["color"] = ready ? White : Dim },
            ["artist"] = new() { ["value"] = second },
            ["bulbIcon"] = new() { ["value"] = BulbIcon, ["opacity"] = on ? 1 : 0.45 },
            ["level"] = new() { ["value"] = !ready ? "" : on ? $"{r.Percent}%" : "Off" },
            ["bar"] = new() { ["value"] = on ? r.Percent : 0, ["bar_fill_c"] = turning ? White : on ? Art.Hex(color) : OffBar },
            ["ring"] = new() { ["value"] = PanelArt.Ring(ring, panel, on ? 1f : 0.4f) },
        };
        await SendChanged(c, items);
    }

    private BoldModel BoldRoom(Ctx c)
    {
        var g = GroupOf(c); var r = g != null ? Room(g) : new RoomView(); var lamp = LampKind(c, g) is "bedside" ? "table" : LampKind(c, g);
        if (!_bridge.Paired || !_bridge.Online || g == null) return Bold.Message(g?.Name ?? "Hue", !_bridge.Paired ? "Not set up" : !_bridge.Online ? "Offline" : "No rooms", lamp);
        return Bold.Room(g.Name, !r.On ? "" : FindScene(r.SceneId) is { } sc ? sc.Name : "On", lamp, r.On, r.Percent, RingSetting(c) is { Length: 7 } own ? BoldArt.Hex(own) : r.Color ?? Color.FromArgb(0xFF, 0xC8, 0x78));
    }

    private BoldModel BoldSlider(Ctx c)
    {
        var g = GroupOf(c); bool ready = _bridge.Paired && _bridge.Online && g != null, white = c.Action == WhiteDial; var r = g != null ? Room(g) : new RoomView(); bool on = ready && r.On;
        double? at = white ? r.Mired is { } m ? (Warmest - Math.Clamp(m, Coldest, Warmest)) / (double)(Warmest - Coldest) : null : r.Hue is { } h ? Pictures.HuePosition(h) : null;
        string state = !_bridge.Paired ? "Not set up" : !_bridge.Online ? "Offline" : !on ? "Off" : DateTime.UtcNow < c.SavedUntil ? "Saved"
            : white ? at is { } w ? w < 0.35 ? "Warm" : w > 0.65 ? "Cool" : "Neutral" : "" : r.Hue is { } hue ? Pictures.HueName(hue) : "";
        return Bold.Slider(white, at, state, on, RingSetting(c) is { Length: 7 } own ? BoldArt.Hex(own) : r.Color ?? Color.White);
    }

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

    // ---------- settings panel ----------

    private async Task OnPiMessage(Ctx c, JsonObject p)
    {
        switch ((string?)p["cmd"])
        {
            case "status":
                await LoadSetup();
                break;
            case "pair":
                _pairMessage = "Looking for the bridge…";
                await SendPi(c);
                var ip = ((string?)p["ip"])?.Trim();
                var ips = ip is { Length: > 0 } ? new List<string> { ip } : await Bridge.DiscoverAsync();
                if (ips.Count == 0) _pairMessage = "No bridge found. Type its IP address (Hue app → Settings → My Hue system → Bridge).";
                else
                {
                    string? error = null;
                    foreach (var candidate in ips)
                    {
                        error = await _bridge.PairAsync(candidate);
                        if (error == null) break;
                    }
                    _pairMessage = error == null ? "" : error.Contains("link button", StringComparison.OrdinalIgnoreCase)
                        ? "Press the round button on the bridge, then click Connect again within 30 seconds." : error;
                    if (error == null) { await LoadSetup(); await _bridge.LoadLightsAsync(); }
                }
                break;
            case "forget":
                _bridge.Forget();
                _pairMessage = "";
                break;
            case "sizeAll":
                if ((string?)p["size"] is { } size) { DialSize.SetAll(size, (string?)p["scope"], c.Settings); await SaveSettings(c); _dialSizeSeen = DialSize.Version; }
                break;
            case "test":
                // Show a scene from the Scenes window on the lights.
                if (FindScene((string?)p["scene"]) is { } scene && GroupOf(c) is { } g) await Recall(Target(c, g, scene), scene);
                break;
            case "tryColor":
                // While you pick a color for a new scene: the room shows it straight away.
                if (GroupOf(c) is { } tg && (string?)p["color"] is { Length: 7 } hex)
                    await OwnScenes.RecallAsync(new OwnScene { Color = hex, Percent = (int?)p["percent"] ?? 80 }, _bridge.Lamps(tg), _bridge);
                break;
            case "saveScene":
                if (p["scene"] is JsonObject data)
                {
                    await _bridge.LoadLightsAsync();
                    var saved = OwnScenes.Put(data, GroupOf(c), _bridge);
                    // A new scene goes on the scene key it was made for, or at the end of this dial's own list, when it has one.
                    if (data["id"] == null && c.Action == SceneKey)
                    {
                        c.Settings["scene"] = saved.Id;
                        await SaveSettings(c);
                    }
                    else if (data["id"] == null && c.Settings["scenes"] is JsonArray list && list.Count > 0)
                    {
                        list.Add(saved.Id);
                        await SaveSettings(c);
                    }
                    Log.Write($"scene saved: {saved.Name} ({saved.Kind})");
                }
                break;
            case "deleteScene":
                if ((string?)p["id"] is { } del)
                {
                    OwnScenes.Delete(del);
                    // Off every dial's list.
                    foreach (var x in _contexts.Values)
                        if (x.Settings["scenes"] is JsonArray l && l.FirstOrDefault(n => (string?)n == del) is { } node)
                        {
                            l.Remove(node);
                            await SaveSettings(x);
                        }
                }
                break;
        }
        foreach (var x in _contexts.Values) x.Sent.Clear();
        await RenderAll();
        await SendPi(c);
    }

    private async Task SendPi(Ctx c)
    {
        if (_piContext != c.Id) return;
        var groups = new JsonArray();
        // Only what has lamps: a zone with just a smart plug has nothing to dim or color.
        foreach (var g in _bridge.Groups.Where(g => _bridge.Lamps(g).Count > 0).OrderBy(g => g.Type).ThenBy(g => g.Name))
            groups.Add(new JsonObject { ["id"] = g.Id, ["name"] = g.Name, ["type"] = g.Type });
        var current = GroupOf(c);
        var scenes = new JsonArray();
        foreach (var s in AllScenes())
        {
            var o = new JsonObject
            {
                ["id"] = s.Id, ["name"] = s.Name, ["group"] = s.Group ?? "", ["swatch"] = s.Swatch,
                ["groupName"] = s.Group == null ? "" : _bridge.Groups.FirstOrDefault(g => g.Id == s.Group)?.Name ?? "",
            };
            if (s.Own is { } own)
            {
                o["own"] = true; o["kind"] = own.Kind; o["percent"] = own.Percent;
                // Saved from lights: usable on the rooms that hold those lights.
                o["rooms"] = new JsonArray(_bridge.Groups.Where(g => own.IsColor || own.Lights.Keys.Any(g.Lights.Contains)).Select(g => (JsonNode)g.Id).ToArray());
            }
            scenes.Add(o);
        }
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
            ["payload"] = new JsonObject
            {
                ["paired"] = _bridge.Paired,
                ["online"] = _bridge.Online,
                ["bridgeIp"] = _bridge.Info.Ip,
                ["pairMessage"] = _pairMessage,
                ["groups"] = groups,
                ["group"] = current?.Id ?? "",
                ["scenes"] = scenes,
                ["fits"] = new JsonArray((current == null ? new() : ScenesOf(new Ctx { Id = "", Action = c.Action, Settings = new() { ["scenesFrom"] = Str(c, "scenesFrom", "") } }, current)).Select(s => (JsonNode)s.Id).ToArray()),
                ["dialSize"] = DialSize.Effective(c.Settings),
            },
        });
    }
}
