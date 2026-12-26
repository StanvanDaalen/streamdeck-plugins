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
        if (args.Contains("--dump"))
        {
            // Diagnostic: what the plugin sees of the bridge.
            var b = new Bridge();
            await b.LoadSetupAsync();
            await b.LoadLightsAsync();
            foreach (var g in b.Groups) Console.WriteLine($"group {g.Id} {g.Name} [{g.Type}] lights={string.Join(',', g.Lights)}");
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
internal sealed record SceneItem(string Id, string Name, string? Group, OwnScene? Own, string Swatch);

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Action { get; init; }
    public bool Key => !Action.EndsWith(".dial");
    public JsonObject Settings { get; set; } = new();
    public readonly Dictionary<string, string> Sent = new();
    public string? Layout;

    // Click, double-click, triple-click and hold
    public bool Pressed, HoldFired, TurnedWhilePressed;
    public int Count, Seq;
    public readonly DialStack.DoubleTap Taps = new();
    public DateTime LastUp = DateTime.MinValue;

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
    private const string DialAction = "com.stan.hue.dial", LightKey = "com.stan.hue.light", SceneKey = "com.stan.hue.scene";

    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly Dictionary<string, RoomView> _rooms = new();
    private readonly Bridge _bridge = new();
    private DateTime _setupAt = DateTime.MinValue;
    private string? _piContext;
    private string _pairMessage = "";

    private readonly DialStack.StackLink _stack;

    public Plugin(int port, string uuid, string register)
    {
        _port = port; _uuid = uuid; _register = register;
        _stack = new("com.stan.hue", m => WithGate(() => HandleAsync(m)), Log.Write);
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = PollLoop();
        _ = _stack.RunAsync();
        _ = StanRemote.Remote.Serve("hue", OnRemote, Log.Write);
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
            await WithGate(() => HandleAsync(JsonNode.Parse(text)!.AsObject()));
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
        : c.Action == SceneKey ? (key == "press1" ? "this" : "none") : Str(c, key, key switch
    {
        "press1" or "tap" => "toggle",
        "press2" or "touchHold" => "next",
        _ => "none",
    });

    private static string PressTurn(Ctx c) => Str(c, "pressTurn", "scenes");
    private static int Step(Ctx c) => Math.Clamp(Int(c, "step", 5), 1, 25);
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
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (Upgrade(ctx) | (!ctx.Key && DialSize.EnsureId(ctx.Settings))) await SaveSettings(ctx);
                ctx.Sent.Clear(); ctx.Layout = null;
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

    /// <summary>Settings version 1: the first. A later change of a default must write the old one into dials that had it.</summary>
    private const int SettingsVersion = 1;

    private static bool Upgrade(Ctx c)
    {
        int version = c.Settings["v"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        if (version >= SettingsVersion) return false;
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
        _bridge.Scenes.Select(s => new SceneItem(s.Id, ShortName(s.Name), s.Group, null, _bridge.Swatches.GetValueOrDefault(s.Id) ?? "#333333"))
            .Concat(OwnScenes.All.Select(o => new SceneItem(o.Id, o.Name, null, o, o.Color)));

    private SceneItem? FindScene(string? id) => id == null ? null : AllScenes().FirstOrDefault(s => s.Id == id);

    /// <summary>The scenes the dial goes through, in your order; with none chosen, the room's Hue scenes and your own.</summary>
    private List<SceneItem> ScenesOf(Ctx c, Group g)
    {
        if (c.Settings["scenes"] is JsonArray picked && picked.Count > 0)
        {
            var chosen = picked.Select(x => FindScene((string?)x)).OfType<SceneItem>().ToList();
            if (chosen.Count > 0) return chosen;
        }
        return AllScenes().Where(s => s.Group == g.Id || s.Own is { IsColor: true } || s.Own?.Lights.Keys.Any(g.Lights.Contains) == true).ToList();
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

    /// <summary>Brings a room up to date with what the bridge reports, unless we just changed it ourselves.</summary>
    private void UpdateRoom(Group g)
    {
        var r = Room(g);
        var lights = g.Lights.Select(l => _bridge.Lights.GetValueOrDefault(l)).OfType<LightState>().Where(l => l.Bri >= 0 && l.Reachable).ToList();
        var on = lights.Where(l => l.On).ToList();
        if (on.Count > 0) r.Color = Art.Average(on.Where(l => l.Color).Select(l => Art.FromXy(l.X, l.Y)));
        if (DateTime.UtcNow < r.LocalUntil) return;
        bool wasOn = r.On;
        r.On = on.Count > 0;
        if (r.On) r.Percent = Math.Clamp((int)Math.Round(on.Average(l => l.Bri) / 254.0 * 100), 1, 100);
        if (wasOn && !r.On) r.SceneId = null;
    }

    // ---------- polling ----------

    private async Task PollLoop()
    {
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(1500);
            if (_contexts.Count == 0 || !_bridge.Paired) continue;
            bool setup = DateTime.UtcNow - _setupAt > TimeSpan.FromMinutes(2);
            if (setup) await _bridge.LoadSetupAsync();
            bool ok = await _bridge.LoadLightsAsync();
            await WithGate(async () =>
            {
                if (setup) _setupAt = DateTime.UtcNow;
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
        r.Percent = Math.Max(target, 1);
        r.On = target > 0;
        r.LocalUntil = DateTime.UtcNow + TimeSpan.FromSeconds(2.5);
        c.TurningUntil = DateTime.UtcNow + TimeSpan.FromSeconds(1.2);
        r.PendingPercent = target;
        if (!r.Sending) _ = SendBrightness(g, r);
        await RenderRoom(g);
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
                await _bridge.PutAsync($"/groups/{g.Id}/action", body);
                await Task.Delay(330);
            }
        }
        catch (Exception e) { Log.Write("brightness: " + e.Message); r.Sending = false; }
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
        if (!_bridge.Paired || GroupOf(c) is not { } g) { await Alert(c); return; }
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
            case "scene":
                if (FindScene(Str(c, gesture + "Scene", "")) is { } scene) await Recall(g, scene);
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
                reply["rooms"] = new JsonArray(_bridge.Groups.OrderBy(g => g.Name).Select(g => (JsonNode)new JsonObject { ["id"] = g.Id, ["name"] = g.Name }).ToArray());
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
        r.On = on;
        r.LocalUntil = DateTime.UtcNow + TimeSpan.FromSeconds(2.5);
        r.PendingPercent = null;
        await RenderRoom(g);
        await _bridge.PutAsync($"/groups/{g.Id}/action", new JsonObject { ["on"] = on });
    }

    private async Task StepScene(Ctx c, Group g, int dir)
    {
        var list = ScenesOf(c, g);
        if (list.Count == 0) { await Alert(c); return; }
        var r = Room(g);
        int i = list.FindIndex(s => s.Id == r.SceneId);
        int next = i < 0 ? (dir > 0 ? 0 : list.Count - 1) : ((i + dir) % list.Count + list.Count) % list.Count;
        await Recall(g, list[next]);
    }

    private async Task Recall(Group g, SceneItem s)
    {
        var r = Room(g);
        r.SceneId = s.Id;
        r.On = true;
        r.PendingPercent = null;
        await RenderRoom(g);
        // A Hue scene on its own room or zone, your own on this room; colors and brightness come back with the poll.
        if (s.Own != null) await OwnScenes.RecallAsync(s.Own, g, _bridge);
        else await _bridge.PutAsync($"/groups/{s.Group}/action", new JsonObject { ["scene"] = s.Id });
        await Task.Delay(400);
        if (await _bridge.LoadLightsAsync()) { r.LocalUntil = DateTime.MinValue; UpdateRoom(g); r.SceneId = s.Id; }
        await RenderRoom(g);
    }

    private Task Alert(Ctx c) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    // ---------- drawing ----------

    private async Task RenderAll()
    {
        foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
    }

    private async Task RenderRoom(Group g)
    {
        foreach (var c in _contexts.Values.Where(x => GroupOf(x)?.Id == g.Id).ToList()) await RenderAsync(c);
    }

    private static readonly string PluginDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    private const string White = "#FFFFFF", Dim = "#777777", OffBar = "#555555";
    private static readonly string BulbIcon = Art.SvgUrl(Art.BulbSvg("#fff"));

    private async Task RenderKey(Ctx c)
    {
        var g = GroupOf(c);
        bool ready = _bridge.Paired && _bridge.Online && g != null;
        var r = g != null ? Room(g) : new RoomView();
        string image;
        if (c.Action == SceneKey)
        {
            var scene = FindScene(Str(c, "scene", ""));
            bool name = Str(c, "showName", "on") != "off";
            image = scene == null ? Art.SceneKey(null, _bridge.Paired ? "Choose a scene" : "Not set up", false)
                : Art.SceneKey(ColorTranslator.FromHtml(scene.Swatch), name ? scene.Name : null, ready && r.On && r.SceneId == scene.Id);
        }
        else image = Art.LightKey(ready && r.On ? r.Color ?? Color.White : null, ready && r.On && Str(c, "showLevel", "on") != "off" ? r.Percent + "%" : null, !ready);
        if (c.Sent.GetValueOrDefault("key") == image) return;
        c.Sent["key"] = image;
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    private async Task RenderAsync(Ctx c)
    {
        if (c.Key) { await RenderKey(c); return; }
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
            ["cover"] = new() { ["value"] = Art.Cover(on ? color : null) },
            ["title"] = new() { ["value"] = title, ["color"] = ready ? White : Dim },
            ["artist"] = new() { ["value"] = second },
            ["bulbIcon"] = new() { ["value"] = BulbIcon, ["opacity"] = on ? 1 : 0.45 },
            ["level"] = new() { ["value"] = !ready ? "" : on ? $"{r.Percent}%" : "Off" },
            ["bar"] = new() { ["value"] = on ? r.Percent : 0, ["bar_fill_c"] = turning ? White : on ? Art.Hex(color) : OffBar },
            ["ring"] = new() { ["value"] = PanelArt.Ring(ring, panel, on ? 1f : 0.4f) },
        };
        await SendChanged(c, items);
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
                if (FindScene((string?)p["scene"]) is { } scene && GroupOf(c) is { } g) await Recall(g, scene);
                break;
            case "tryColor":
                // While you pick a color for a new scene: the room shows it straight away.
                if (GroupOf(c) is { } tg && (string?)p["color"] is { Length: 7 } hex)
                    await OwnScenes.RecallAsync(new OwnScene { Color = hex, Percent = (int?)p["percent"] ?? 80 }, tg, _bridge);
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
        foreach (var g in _bridge.Groups.OrderBy(g => g.Type).ThenBy(g => g.Name))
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
                ["dialSize"] = DialSize.Effective(c.Settings),
            },
        });
    }
}
