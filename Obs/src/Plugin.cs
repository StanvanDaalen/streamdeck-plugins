using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace ObsControl;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Kind { get; init; } // scene, source, live, record or clip
    public JsonObject Settings { get; set; } = new();
    /// <summary>Which Stream Deck, and where on it; see <see cref="GameVolume.Block"/>.</summary>
    public (string Device, int Column, int Row) At = ("", -1, -1);
    public GameVolume.Block.Key Cell => new(Settings, At.Device, At.Column, At.Row);
    public Look? Drawn;
    public GameVolume.BlockPlace DrawnAt;
    public bool Pressed, HoldFired;
    public int Seq;
    public string? Note; // a word instead of the name, for a moment
    public DateTime NoteUntil;

    public string Str(string key, string fallback = "") =>
        Settings[key] is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? t : fallback;
}

/// <summary>Keys for OBS: scenes, sources, going live, recording and saving a clip.</summary>
internal sealed partial class Plugin
{
    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly Channel<(string Type, JsonObject Data)> _events = Channel.CreateUnbounded<(string, JsonObject)>();
    private readonly Obs _obs = new();
    private readonly ObsState _state;
    private JsonObject _memory = new();
    private readonly TaskCompletionSource _remembered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _pi, _askedLive;

    public Plugin(int port, string uuid, string register)
    {
        (_port, _uuid, _register) = (port, uuid, register);
        _state = new(_obs, () => _memory, SaveMemory);
        _obs.Event = (type, data) => _events.Writer.TryWrite((type, data));
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        await SendAsync(new JsonObject { ["event"] = "getGlobalSettings", ["context"] = _uuid });
        _ = Watch();
        _ = Events();
        _ = StanRemote.Remote.Serve(RemoteName, OnRemote, Log.Write);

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
            var m = JsonNode.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length))!.AsObject();
            await GameVolume.Block.Heard(m, SendAsync);
            await WithGate(() => HandleAsync(m));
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
        if (GameVolume.Block.Inks(msg)) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    private Task SaveMemory() => SendAsync(new JsonObject { ["event"] = "setGlobalSettings", ["context"] = _uuid, ["payload"] = _memory.DeepClone() });

    /// <summary>Also without a key in sight: the stream mic has to come back whatever page is open.</summary>
    private async Task Watch()
    {
        await Task.WhenAny(_remembered.Task, Task.Delay(3000));
        while (_ws.State == WebSocketState.Open)
        {
            await WithGate(async () => { await _state.Tick(); await RenderAllAsync(); });
            await Task.Delay(200);
        }
    }

    private async Task Events()
    {
        await foreach (var (type, data) in _events.Reader.ReadAllAsync())
            await WithGate(async () =>
            {
                var news = await _state.Handle(type, data);
                if (news == "saved") Note("clip", "Saved");
                if (news == "recorded") Note("record", "Saved");
                if (news == "nolive" && _askedLive != null && _contexts.TryGetValue(_askedLive, out var c)) { _askedLive = null; await Alert(c); }
                await RenderAllAsync();
            });
    }

    // ---------- events of Stream Deck ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var id = (string?)m["context"];
        var payload = m["payload"] as JsonObject;
        if (ev == "didReceiveGlobalSettings")
        {
            // Only at the start: after that this plugin is the one that writes them.
            if (_remembered.Task.IsCompleted) return;
            _memory = payload?["settings"]?.DeepClone() as JsonObject ?? new();
            _remembered.TrySetResult();
            foreach (var c in _contexts.Values) await NoteBreak(c);
            return;
        }
        if (id == null) return;
        if (ev == "willAppear")
        {
            var c = _contexts[id] = new Ctx { Id = id, Kind = ((string?)m["action"] ?? "").Split('.')[^1], Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(), At = GameVolume.Block.Where(m) };
            await NoteBreak(c);
            await RenderAsync(c);
            BlocksChanged(c);
            return;
        }
        if (ev == "willDisappear") { if (_contexts.Remove(id, out var gone)) BlocksChanged(gone); return; }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                await NoteBreak(ctx);
                await RenderAsync(ctx);
                BlocksChanged(ctx);
                await SendPi(ctx);
                break;
            case "keyDown": OnDown(ctx); if (Hold(ctx) == null) await Press(ctx); break;
            case "keyUp": await OnUp(ctx); break;
            case "propertyInspectorDidAppear": _pi = id; await SendPi(ctx); break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin":
                if (payload?["mic"] is JsonValue mic) { _memory["mic"] = (string?)mic ?? ""; await SaveMemory(); }
                await SendPi(ctx);
                break;
        }
    }

    /// <summary>Remembers which scenes switch the stream mic off, also when their key is on another page.</summary>
    private async Task NoteBreak(Ctx c)
    {
        if (c.Kind != "scene" || !_remembered.Task.IsCompleted || c.Str("scene") is not { Length: > 0 } scene) return;
        bool on = TurnsMicOff(c);
        if (on == _state.IsBreak(scene)) return;
        var list = _memory["breaks"] as JsonArray ?? new JsonArray();
        var names = list.Select(x => (string?)x).Where(x => x != scene).ToList();
        if (on) names.Add(scene);
        _memory["breaks"] = new JsonArray(names.Select(n => (JsonNode?)n).ToArray());
        await SaveMemory();
    }

    private static bool TurnsMicOff(Ctx c) => c.Str("micOff", Names.SceneIsBreak(c.Str("scene")) ? "on" : "off") == "on";

    // ---------- pressing ----------

    /// <summary>What holding this key does; null when a press works at once.</summary>
    private static string? Hold(Ctx c) => c.Kind == "clip" ? c.Str("hold", "buffer") == "buffer" ? "buffer" : null : c.Kind == "live" && c.Str("press", "hold") == "hold" ? "live" : null;

    private void OnDown(Ctx c)
    {
        c.Pressed = true;
        c.HoldFired = false;
        int seq = ++c.Seq;
        if (Hold(c) is not { } hold) return;
        _ = Task.Delay(700).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Seq != seq || !c.Pressed || !_contexts.ContainsKey(c.Id)) return;
            c.HoldFired = true;
            if (!_state.Ready) return;
            if (hold == "live") await Live(c);
            else
            {
                bool stop = _state.Replay;
                if (!_state.HasReplay || await _obs.Request(stop ? "StopReplayBuffer" : "StartReplayBuffer") == null) await Alert(c);
                else Note(c, stop ? "Clips off" : "Clips on");
            }
            await RenderAllAsync();
        }));
    }

    private async Task OnUp(Ctx c)
    {
        bool shortPress = c.Pressed && !c.HoldFired && Hold(c) != null;
        c.Pressed = false;
        c.Seq++;
        if (!shortPress || !_state.Ready) return;
        // Going live by accident is worse than pressing a little longer: the key says so.
        if (c.Kind == "live") { Note(c, _state.Stream.Active ? "Hold to stop" : "Hold to start"); await RenderAsync(c); }
        else await Press(c);
    }

    private async Task Press(Ctx c)
    {
        if (!_state.Ready) return; // OBS is closed: the key is grey and does nothing
        bool ok = true;
        switch (c.Kind)
        {
            case "scene":
                ok = await _state.Choose(c.Str("scene"));
                break;
            case "source":
                var (name, sound) = Source(c);
                if (sound) ok = await _state.Toggle(name);
                else ok = _state.Shown(name) is { } on && await _state.Show(new[] { name, c.Str("with") }, !on);
                break;
            case "live": await Live(c); break;
            case "record":
                if (!_state.Record.Busy) ok = await _obs.Request(_state.Record.Active ? "StopRecord" : "StartRecord") != null;
                break;
            case "clip":
                if (!_state.HasReplay) ok = false;
                // Nothing in memory yet: this press starts that.
                else if (!_state.Replay) { ok = await _obs.Request("StartReplayBuffer") != null; if (ok) Note(c, "Clips on"); }
                else ok = await _obs.Request("SaveReplayBuffer") != null;
                break;
        }
        if (!ok) await Alert(c);
        await RenderAllAsync();
    }

    private async Task Live(Ctx c)
    {
        if (_state.Stream.Busy) return;
        bool on = !_state.Stream.Active;
        _askedLive = on ? c.Id : null;
        if (await _obs.Request(on ? "StartStream" : "StopStream") == null) await Alert(c);
    }

    private static (string Name, bool Sound) Source(Ctx c) => c.Str("source") is { Length: > 2 } s ? (s[2..], s[0] == 'a') : ("", true);

    private static void Note(Ctx c, string text) => (c.Note, c.NoteUntil) = (text, DateTime.UtcNow.AddSeconds(1.6));
    private void Note(string kind, string text) { foreach (var c in _contexts.Values.Where(c => c.Kind == kind)) Note(c, text); }
    private Task Alert(Ctx c) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    // ---------- drawing ----------

    // ---------- one block ----------

    private int _blockSeq;

    private GameVolume.BlockPlace PlaceOf(Ctx c) => GameVolume.Block.Find(c.Cell, _contexts.Values.Select(k => k.Cell));

    /// <summary>A key came or went: the keys beside it may be drawn differently. Once, when all keys of a page are there.</summary>
    private void BlocksChanged(Ctx c)
    {
        if (!GameVolume.Block.Wants(c.Settings)) return;
        int seq = ++_blockSeq;
        _ = Task.Delay(60).ContinueWith(_ => WithGate(async () => { if (seq == _blockSeq) await RenderAllAsync(); }));
    }

    private async Task RenderAllAsync() { foreach (var c in _contexts.Values.ToList()) await RenderAsync(c); }

    private async Task RenderAsync(Ctx c)
    {
        if (DateTime.UtcNow > c.NoteUntil) c.Note = null;
        var look = LookOf(c);
        var place = PlaceOf(c);
        if (c.Drawn == look && c.DrawnAt == place) return;
        (c.Drawn, c.DrawnAt) = (look, place);
        // A film of its own, unless the key has something to say: the time, or a word for a moment.
        if (c.Note == null && !(c.Kind is "live" or "record" && (look.Mode is Mode.Lit or Mode.Red || _state.Stream.Busy && c.Kind == "live"))
            && GameVolume.Movement.Show(c.Id, look.Mode is Mode.Off or Mode.Dim ? "off" : "on", look.Color, SendAsync, look.Mode == Mode.Grey ? .3 : 1, look.Mode == Mode.Lit && c.Kind != "source")) return; // a source is on as a rule: only off stands out
        string image;
        using (GameVolume.Block.Use(place)) image = Art.Key(look);
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    private Look LookOf(Ctx c)
    {
        var icon = c.Str("icon", "auto");
        var label = c.Str("label");
        string Icon(string own) => icon == "auto" ? own : icon;
        string Label(string own) => label.Length > 0 ? label : own;
        // Keys from before there was a choice have no "look" and keep their border.
        var style = c.Str("look"); if (style is not ("icon" or "color")) style = "border";
        Look Make(string i, string l, string color, bool usable) => new(i, c.Note ?? l, c.Str("color", style == "color" ? Art.Background : color), !_state.Ready || !usable ? Mode.Grey : Mode.Normal, style);
        switch (c.Kind)
        {
            case "scene":
                var scene = c.Str("scene");
                var s = Make(Icon(Names.SceneIcon(scene)), Label(scene.Length > 0 ? Names.SceneLabel(scene) : "Scene"), Art.Orange, _state.Scenes.Contains(scene));
                return s.Mode == Mode.Normal && _state.Scene == scene ? s with { Mode = Mode.Lit } : s;
            case "source":
                var (name, sound) = Source(c);
                bool? on = sound ? _state.Muted.TryGetValue(name, out var muted) ? !muted : null : _state.Shown(name);
                var o = Make(Icon(Names.SourceIcon(name, sound)), Label(name.Length > 0 ? Names.SourceLabel(name) : "Source"), Art.Purple, on != null);
                return o.Mode == Mode.Normal && on == false ? o with { Mode = Mode.Off } : o;
            case "live":
                var l = Make(Icon("live"), Label("Go live"), Art.Purple, true);
                if (l.Mode == Mode.Grey) return l;
                if (_state.Stream.Reconnecting) return l with { Mode = Mode.Lit, Label = c.Note ?? "Reconnecting" };
                if (_state.Stream.Active) return l with { Mode = Mode.Lit, Label = c.Note ?? "LIVE " + _state.Stream.Time };
                return _state.Stream.Busy ? l with { Label = "Connecting" } : l;
            case "record":
                var r = Make(Icon("record"), Label("OBS record"), Art.Purple, true);
                return r.Mode == Mode.Normal && _state.Record.Active ? r with { Mode = Mode.Red, Label = c.Note ?? _state.Record.Time } : r;
            default:
                var b = Make(Icon("clip"), Label("OBS clip"), Art.Purple, _state.HasReplay);
                if (b.Mode == Mode.Grey) return b;
                // Whether OBS is remembering the last part is what you need to know before something happens.
                return c.Note == "Saved" ? b with { Icon = "check", Mode = Mode.Lit } : _state.Replay ? b : b with { Mode = Mode.Dim, Label = c.Note ?? "Clips off" };
        }
    }

    // ---------- settings window ----------

    private Task SendPi(Ctx c)
    {
        if (_pi != c.Id) return Task.CompletedTask;
        static JsonArray List(IEnumerable<string> items) => new(items.Select(i => (JsonNode?)i).ToArray());
        var scene = c.Str("scene");
        var (source, sound) = Source(c);
        return SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
            ["payload"] = new JsonObject
            {
                ["ready"] = _state.Ready, ["running"] = Obs.Running, ["error"] = _obs.LastError,
                ["scenes"] = List(_state.Scenes), ["sounds"] = List(_state.Muted.Keys.Order()),
                ["pictures"] = List(_state.Items.Where(i => i.Picture).Select(i => i.Source).Distinct().Order()),
                ["mic"] = (string?)_memory["mic"] ?? "", ["micFound"] = _state.Mic ?? "", ["replay"] = _state.HasReplay, ["replayOn"] = _state.Replay,
                ["micOff"] = TurnsMicOff(c),
                ["label"] = c.Kind switch { "scene" => scene.Length > 0 ? Names.SceneLabel(scene) : "", "source" => Names.SourceLabel(source), "live" => "Go live", "record" => "OBS record", _ => "OBS clip" },
            },
        });
    }
}
