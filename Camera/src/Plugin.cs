using System.Drawing;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace CameraControl;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Kind { get; init; } // dial, setups, setup, tracking, away, move or spot
    public bool Dial => Kind is "dial" or "setups";
    public JsonObject Settings { get; set; } = new();
    /// <summary>Which Stream Deck, and where on it; see <see cref="GameVolume.Block"/>.</summary>
    public (string Device, int Column, int Row) At = ("", -1, -1);
    public GameVolume.Block.Key Cell => new(Settings, At.Device, At.Column, At.Row);
    public readonly Dictionary<string, string> Sent = new();
    public bool LayoutSent, Pressed, HoldFired, Turned;
    public int Count, Seq, TurnSeq;
    public DateTime Typing = DateTime.MinValue, SavedUntil = DateTime.MinValue;
    public DateTime LastUp = DateTime.MinValue, ZoomUntil = DateTime.MinValue;
    public string Axis = "pan";
    public string? Chosen; // turned to on the Setups dial, but not gone to yet
    public string? LastShown;
    // The icon on the Setups dial: which film, in what state and since when; and the setup it took the place of.
    public string IconOf = "", IconState = "", IconWas = "";
    public long IconSince = -99999, SlideSince = -99999;
    public Setup? Now, Before;
    public int Way = 1;
    public bool Running;
    public readonly long Born = Environment.TickCount64;
}

/// <summary>Aims an Insta360 Link, goes to its setups and switches AI tracking.</summary>
internal sealed class Plugin
{
    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly Camera _camera = new();
    private readonly Slots _slots = new();
    private readonly DialStack.StackLink _stack;
    private string? _pi;
    private bool _fine; // steps of 1 degree; not remembered, so a restart never leaves the dials slow

    public Plugin(int port, string uuid, string register)
    {
        (_port, _uuid, _register) = (port, uuid, register);
        _stack = new("com.stan.camera", m => WithGate(() => HandleAsync(m)), Log.Write);
        _camera.Changed += () => _ = WithGate(RenderAllAsync);
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = _stack.RunAsync();
        _ = StanRemote.Remote.Serve("camera", OnRemote, Log.Write);
        _ = Refresh();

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
        if (_stack.Route(msg)) return;
        if (GameVolume.Block.Inks(msg)) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    /// <summary>Setups you save, rename or remove in Link Controller show up by themselves.</summary>
    private async Task Refresh()
    {
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(2000);
            await WithGate(async () => { DialSize.Refresh(); await RenderAllAsync(); });
        }
    }

    /// <summary>The Setup plugin asks the camera to look away, and later to go back. Setup keeps "undo", also when we restart.</summary>
    private async Task<JsonObject> OnRemote(JsonObject ask)
    {
        var cmd = (string?)ask["cmd"];
        if (cmd is not ("away" or "back")) return new() { ["error"] = "Unknown command" };
        var undo = new JsonObject();
        var from = ask["undo"] as JsonObject;
        if (cmd == "away" ? ask["parts"] is JsonArray parts && !parts.Any(p => (string?)p == "camera") : from is not { Count: > 0 }) return Done();
        await _camera.Look();
        await _gate.WaitAsync();
        try
        {
            if (cmd == "back")
            {
                double Get(string key, double low, double high) => Math.Clamp((double?)from![key] ?? 0, low, high);
                _camera.ComeBack(new(Get("pan", -Camera.PanMax, Camera.PanMax), Get("tilt", Camera.TiltMin, Camera.TiltMax),
                    (int)Get("zoom", Camera.ZoomMin, Camera.ZoomMax), (int)Get("mode", 0, 6)), (string?)from!["setup"], List);
            }
            else if (_camera.GoAway(List) is var (p, setup))
                undo = new() { ["pan"] = p.Pan, ["tilt"] = p.Tilt, ["zoom"] = p.Zoom, ["mode"] = p.Mode, ["setup"] = setup };
            await RenderAllAsync();
        }
        finally { _gate.Release(); }
        return Done();

        JsonObject Done() => cmd == "away" ? new() { ["ok"] = true, ["undo"] = undo } : new() { ["ok"] = true };
    }

    // ---------- settings: keep in step with DEFAULTS in pi.html ----------

    private static string Str(JsonObject s, string key, string fallback) =>
        s[key] is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? t : fallback;

    private static double Num(JsonObject s, string key, double fallback) =>
        double.TryParse(Str(s, key, ""), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : fallback;

    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none"
        : Str(c.Settings, key, (c.Kind, key) switch
        {
            ("dial", "press1") => "axis",
            ("dial", "tap") => "tracking",
            ("setups", "press1") => Str(c.Settings, "go", "stop") == "press" ? "go" : "tracking",
            ("setups", "tap") => "go",
            (_, "hold" or "touchHold") => "away",
            _ => "none",
        });

    private List<Setup> List => Setups.Load(_camera.Serial);

    /// <summary>What turning does now. With both directions, a click switches between them.</summary>
    private static string Axis(Ctx c) => Str(c.Settings, "turn", "both") is var t and not "both" ? t : c.Axis;

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var id = (string?)m["context"];
        var payload = m["payload"] as JsonObject;
        if (id == null) return;
        if (ev == "willAppear")
        {
            var c = _contexts[id] = new Ctx { Id = id, Kind = ((string?)m["action"] ?? "").Split('.')[^1], Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(), At = GameVolume.Block.Where(m) };
            _camera.Watched = true;
            if (c.Dial && DialSize.EnsureId(c.Settings)) await SaveAsync(c);
            await RenderAsync(c);
            BlocksChanged(c);
            return;
        }
        if (ev == "willDisappear") { if (_contexts.Remove(id, out var gone)) BlocksChanged(gone); _camera.Watched = _contexts.Count > 0; return; }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (ctx.Dial && DialSize.EnsureId(ctx.Settings)) await SaveAsync(ctx);
                await RenderAsync(ctx);
                BlocksChanged(ctx);
                break;
            case "keyDown": await KeyDown(ctx); break;
            case "keyUp":
                bool shortPress = ctx.Pressed && !ctx.HoldFired;
                ctx.Pressed = false;
                ctx.Seq++;
                if (shortPress && ctx.Kind == "spot") await ToSpot(ctx);
                else if (shortPress && ctx.Kind != "move") await Press(ctx);
                break;
            case "dialDown": OnDown(ctx); break;
            case "dialUp": await OnUp(ctx); break;
            case "dialRotate":
                bool pressed = (bool?)payload?["pressed"] == true;
                if (pressed) ctx.Turned = true;
                await Turn(ctx, (int?)payload?["ticks"] ?? 0, pressed);
                break;
            case "touchTap": await Do(ctx, Gesture(ctx, (bool?)payload?["hold"] == true ? "touchHold" : "tap")); break;
            case "stackCancel": ctx.Pressed = ctx.HoldFired = ctx.Turned = false; ctx.Count = 0; ctx.Seq++; break;
            case "propertyInspectorDidAppear": _pi = id; await SendPi(ctx); break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin": await SendPi(ctx); break;
        }
    }

    private Task SaveAsync(Ctx c) => SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });

    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(350), HoldTime = TimeSpan.FromMilliseconds(500);

    private void OnDown(Ctx c)
    {
        c.Pressed = true;
        c.HoldFired = c.Turned = false;
        if (DateTime.UtcNow - c.LastUp > ClickWindow) c.Count = 0;
        c.Count++;
        int seq = ++c.Seq;
        if (c.Count == 1 && Gesture(c, "hold") != "none")
            _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(async () =>
            {
                if (c.Seq != seq || !c.Pressed || c.Turned) return;
                c.HoldFired = true;
                await Do(c, Gesture(c, "hold"));
            }));
    }

    private async Task OnUp(Ctx c)
    {
        c.Pressed = false;
        c.LastUp = DateTime.UtcNow;
        int seq = ++c.Seq;
        if (c.HoldFired || c.Turned) { c.Count = 0; return; }
        // Without a double-click a click acts at once.
        bool twice = Gesture(c, "press2") != "none";
        if (!twice || c.Count >= 2) { var k = twice ? "press2" : "press1"; c.Count = 0; await Do(c, Gesture(c, k)); return; }
        _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Seq != seq || c.Pressed) return;
            c.Count = 0;
            await Do(c, Gesture(c, "press1"));
        }));
    }

    private async Task Do(Ctx c, string what)
    {
        switch (what)
        {
            case "axis":
                if (Str(c.Settings, "turn", "both") == "both") c.Axis = c.Axis == "pan" ? "tilt" : "pan";
                c.ZoomUntil = DateTime.MinValue;
                break;
            case "tracking": _camera.ToggleTracking(); break;
            case "away": _camera.ToggleAway(List); break;
            case "center": _camera.Center(); break;
            case "go": if (Shown(c) is { } s) Go(s); break;
            case "next": case "setup:next": Step(1); break;
            case "previous": Step(-1); break;
            case var x when x.StartsWith("setup:", StringComparison.Ordinal):
                // A key that was never set up takes the first one.
                if (Find(x[6..]) is { } to) Go(to);
                break;
        }
        await RenderAllAsync();
    }

    /// <summary>A key acts at once, unless holding it does something too: then a press only counts when it is let go.</summary>
    private async Task KeyDown(Ctx c)
    {
        if (c.Kind == "move") { await MoveDown(c); return; }
        if (c.Kind == "spot") { SpotDown(c); return; }
        if (c.Kind == "setup" && Str(c.Settings, "icon", "") == "typing") Type(c);
        if (c.Kind == "away" || Str(c.Settings, "hold", "none") != "away") { await Press(c); return; }
        c.Pressed = true;
        c.HoldFired = false;
        int seq = ++c.Seq;
        _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Seq != seq || !c.Pressed || !_contexts.ContainsValue(c)) return;
            c.HoldFired = true;
            await Do(c, "away");
        }));
    }

    /// <summary>The keyboard on the key types a few letters; ten pictures a second is what Stream Deck asks for at most.</summary>
    private void Type(Ctx c)
    {
        var start = c.Typing = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            bool more = true;
            while (more)
            {
                await Task.Delay(100);
                await WithGate(async () =>
                {
                    more = c.Typing == start && _contexts.ContainsValue(c) && DateTime.UtcNow - start < TimeSpan.FromMilliseconds(Art.TypingTime + 150);
                    if (more) await RenderAsync(c);
                });
            }
        });
    }

    // ---------- aiming with keys ----------

    private static string MoveOf(Ctx c) => Str(c.Settings, "does", "up");
    private double Degrees => _fine ? 1 : 5;

    /// <summary>One step, and on and on while you hold the key.</summary>
    private async Task MoveDown(Ctx c)
    {
        switch (MoveOf(c))
        {
            case "ahead": _camera.Center(); break;
            case "page":
                if (int.TryParse(Str(c.Settings, "page", ""), out var page) && page > 0)
                    _ = Task.Run(async () => { try { await StanRemote.Remote.Ask("pages", new JsonObject { ["cmd"] = "go", ["page"] = page }, 4); } catch (Exception e) { Log.Write("page: " + e.Message); } });
                break;
            case "zoom1": _camera.NudgeZoom(-Camera.ZoomMax); break;
            case "fine": _fine = !_fine; break;
            default:
                // Looking away it first goes back to where it was, and moves on from there.
                if (_camera.Away) _camera.ToggleAway(List);
                Move(MoveOf(c));
                c.Pressed = true;
                int seq = ++c.Seq;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(400);
                    bool more = true;
                    while (more)
                    {
                        await WithGate(async () =>
                        {
                            more = c.Seq == seq && c.Pressed && _contexts.ContainsValue(c); // a camera that is gone for a moment does not end it
                            if (!more) return;
                            Move(MoveOf(c));
                            await RenderAllAsync();
                        });
                        await Task.Delay(150);
                    }
                });
                break;
        }
        await RenderAllAsync();
    }

    private void Move(string what)
    {
        switch (what)
        {
            // To the right in the picture is a lower pan.
            case "left": _camera.Nudge(Degrees, 0); break;
            case "right": _camera.Nudge(-Degrees, 0); break;
            case "up": _camera.Nudge(0, Degrees); break;
            case "down": _camera.Nudge(0, -Degrees); break;
            case "zoomIn": _camera.Zoom(_fine ? 10 : 20); break;
            case "zoomOut": _camera.Zoom(_fine ? -10 : -20); break;
        }
    }

    private static string SpotOf(Ctx c) => Str(c.Settings, "spot", "1");

    /// <summary>Holding saves where the camera looks now, while you still hold, so you see that it happened.</summary>
    private void SpotDown(Ctx c)
    {
        c.Pressed = true;
        c.HoldFired = false;
        int seq = ++c.Seq;
        _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Seq != seq || !c.Pressed || !_contexts.ContainsValue(c)) return;
            c.HoldFired = true;
            await _camera.Look(300);
            // Looking away is no place to come back to.
            if (!_camera.Connected || _camera.Asleep || _camera.Away || !Spots.Save(SpotOf(c), _camera.Pose)) { await AlertAsync(c); return; }
            c.SavedUntil = DateTime.UtcNow.AddSeconds(1.2);
            _ = Task.Delay(1300).ContinueWith(_ => WithGate(RenderAllAsync));
            await RenderAllAsync();
        }));
    }

    private async Task ToSpot(Ctx c)
    {
        if (Spots.Get(SpotOf(c)) is not { } p || !_camera.Connected) { await AlertAsync(c); return; }
        _camera.Go(p);
        await RenderAllAsync();
    }

    private Task AlertAsync(Ctx c) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    /// <summary>These keys are new, so without a choice they have the border.</summary>
    private static Look NewLook(Ctx c) => Look.Of(Str(c.Settings, "look", "border") is "icon" or "color" ? Str(c.Settings, "look", "") : "border", Str(c.Settings, "color", ""));

    private string MoveKey(Ctx c, bool connected)
    {
        var what = MoveOf(c);
        var icon = what switch { "page" => "ahead", "zoom1" => "text:1×", "fine" => _fine ? "text:1°" : "text:5°", "down" or "left" or "right" or "zoomIn" or "zoomOut" or "ahead" => what, _ => "up" };
        return Art.LookKey(NewLook(c), null, icon, null, what == "fine" && _fine, false, connected);
    }

    private string SpotKey(Ctx c, bool connected)
    {
        var spot = Spots.Get(SpotOf(c));
        bool saved = DateTime.UtcNow < c.SavedUntil;
        string? name = Str(c.Settings, "name", "on") == "off" ? null : saved ? "Saved" : Str(c.Settings, "label", "Spot " + SpotOf(c));
        return Art.LookKey(NewLook(c), name, saved ? "check" : "spot", null, spot is { } p && _camera.At(p), false, connected, dim: spot == null);
    }

    /// <summary>The key of what is already chosen makes the camera look away, and back with the next press.</summary>
    private async Task Press(Ctx c)
    {
        if (Cycles(c))
        {
            // What it does now, and where it looks now: standing still means still looking at you.
            await _camera.Look(300);
            _camera.Cycle(List);
            await RenderAllAsync();
        }
        else if (LooksAway(c) && KeyState(c).Chosen) { _camera.ToggleAway(List); await RenderAllAsync(); }
        else if (Stops(c) && KeyState(c).Chosen && _camera.StopTracking()) await RenderAllAsync();
        else if (c.Kind == "tracking" && LooksAway(c)) { _camera.Track(); await RenderAllAsync(); }
        else await Do(c, c.Kind switch { "tracking" => "tracking", "away" => "away", _ => "setup:" + Str(c.Settings, "setup", "") });
    }

    /// <summary>The tracking key with all three: follows, stands still, looks away.</summary>
    private static bool Cycles(Ctx c) => c.Kind == "tracking" && Str(c.Settings, "again", "off") == "cycle";

    // Off unless chosen: a key without this setting can be from 1.0.1, where a second press did not look away.
    private static bool LooksAway(Ctx c) => c.Kind is "tracking" or "setup" && Str(c.Settings, "again", "off") == "away" && Str(c.Settings, "setup", "") != "next";

    /// <summary>A setup key that only switches AI tracking off with the next press. A setup without tracking just stays.</summary>
    private static bool Stops(Ctx c) => c.Kind == "setup" && Str(c.Settings, "again", "off") == "stop" && Str(c.Settings, "setup", "") != "next";

    /// <summary>These keys also show that the camera looks away.</summary>
    private static bool ShowsAway(Ctx c) => LooksAway(c) || Stops(c);

    /// <summary>
    /// Whether this key is what was chosen. A setup can track too: then the key of that setup lights up and the
    /// tracking key does not, unless that setup has no key in sight.
    /// </summary>
    private (bool Chosen, bool Away) KeyState(Ctx c)
    {
        var (setup, tracking, away) = _camera.Chosen(List);
        bool mine = c.Kind == "setup" ? setup != null && Find(Str(c.Settings, "setup", ""))?.Id == setup.Id
            : tracking && (setup == null || !_contexts.Values.Any(k => k.Kind == "setup" && Str(k.Settings, "setup", "") != "next" && Find(Str(k.Settings, "setup", ""))?.Id == setup.Id));
        return (mine, away);
    }

    /// <summary>The setups in the order of this dial ("order": ids with | between); one that is not in it yet comes last.</summary>
    private List<Setup> Ordered(Ctx c)
    {
        var order = Str(c.Settings, "order", "").Split('|', StringSplitOptions.RemoveEmptyEntries);
        return order.Length == 0 ? List : List.OrderBy(s => Array.IndexOf(order, s.Id) is >= 0 and var at ? at : int.MaxValue).ToList();
    }

    private Setup? Find(string id) => id.Length == 0 ? List.FirstOrDefault() : List.FirstOrDefault(s => s.Id == id);

    private void Go(Setup s)
    {
        foreach (var c in _contexts.Values) { c.Chosen = null; c.TurnSeq++; }
        _camera.Go(s);
    }

    private void Step(int dir)
    {
        var l = List;
        if (l.Count == 0) return;
        int at = _camera.Active(l) is { } a ? l.IndexOf(a) + dir : dir > 0 ? 0 : -1;
        Go(l[(at % l.Count + l.Count) % l.Count]);
    }

    /// <summary>The setup on the Setups dial: the one you turned to, else where the camera is, else the last one shown.</summary>
    private Setup? Shown(Ctx c)
    {
        var l = Ordered(c);
        var s = l.FirstOrDefault(x => x.Id == c.Chosen) ?? _camera.Active(l);
        if (s != null) c.LastShown = s.Id;
        return s ?? l.FirstOrDefault(x => x.Id == c.LastShown) ?? l.FirstOrDefault();
    }

    /// <summary>The camera follows you without a setup, and you did not turn to one.</summary>
    private bool FollowsOnly(Ctx c) => c.Chosen == null && _camera.Chosen(List) is { Setup: null, Tracking: true, Away: false };

    private async Task Turn(Ctx c, int ticks, bool pressed)
    {
        if (ticks == 0 || !_camera.Connected) return;
        if (c.Kind == "setups")
        {
            var what = pressed ? Str(c.Settings, "pressTurn", "zoom") : "setups";
            if (what == "setups")
            {
                var l = Ordered(c);
                if (l.Count == 0 || Shown(c) is not { } now) return;
                c.Way = Math.Sign(ticks);
                // From "Following" you turn to the first setup, or the last.
                int from = BoldDial.On(c.Id, c.Settings) && FollowsOnly(c) ? ticks > 0 ? -1 : 0 : l.IndexOf(now);
                c.Chosen = l[((from + Math.Sign(ticks)) % l.Count + l.Count) % l.Count].Id;
                int seq = ++c.TurnSeq;
                // The camera only moves once you stop turning, so it does not visit everything on the way.
                if (Str(c.Settings, "go", "stop") == "stop")
                    _ = Task.Delay(600).ContinueWith(_ => WithGate(async () =>
                    {
                        if (c.TurnSeq != seq || Shown(c) is not { } s) return;
                        Go(s);
                        await RenderAllAsync();
                    }));
                else if (BoldDial.On(c.Id, c.Settings)) // not used after all: it shows again what the camera does
                    _ = Task.Delay(4000).ContinueWith(_ => WithGate(async () => { if (c.TurnSeq == seq) { c.Chosen = null; await RenderAsync(c); } }));
                await RenderAsync(c);
            }
            else Move(c, what, ticks);
            return;
        }
        Move(c, pressed ? Str(c.Settings, "pressTurn", "zoom") : Axis(c), ticks);
        await RenderAllAsync();
    }

    private void Move(Ctx c, string what, int ticks)
    {
        if (what == "other") what = Axis(c) == "pan" ? "tilt" : "pan";
        double step = (_fine ? Math.Min(1, Num(c.Settings, "step", 2)) : Num(c.Settings, "step", 2)) * ticks * (Str(c.Settings, "direction", "normal") == "reverse" ? -1 : 1);
        switch (what)
        {
            // To the right in the picture is a lower pan.
            case "pan": _camera.Nudge(-step, 0); break;
            case "tilt": _camera.Nudge(0, step); break;
            case "zoom":
                _camera.NudgeZoom((int)Num(c.Settings, "zoomStep", 10) * ticks);
                c.ZoomUntil = DateTime.UtcNow.AddSeconds(1.5);
                _ = Task.Delay(1600).ContinueWith(_ => WithGate(() => RenderAsync(c)));
                break;
        }
    }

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

    /// <summary>
    /// The camera on the key to its page looks where the real one looks, to your own left and right: "on" while it looks away,
    /// "track" while it follows you, "off" straight ahead and else "look" with how far to the side (-2 to 2) and down (-1 to 2).
    /// </summary>
    private string Looks(bool connected, bool away)
    {
        if (away) return "on";
        if (!connected) return "off";
        if (_camera.Chosen(List).Tracking) return "track";
        var p = _camera.Pose;
        int x = p.Pan switch { < -80 => 2, < -30 => 1, <= 30 => 0, <= 80 => -1, _ => -2 }, y = p.Tilt switch { < -25 => 2, < -8 => 1, <= 25 => 0, _ => -1 };
        return x == 0 && y == 0 ? "off" : $"look{x},{y}";
    }

    /// <summary>A key with a film of its own (Movement.cs): that draws it.</summary>
    private bool Moves(Ctx c, Setup? active, bool connected, bool tracking, bool away)
    {
        if (c.Kind == "spot") return false;
        var (chosen, turned) = ShowsAway(c) ? KeyState(c) : (false, false);
        var s = c.Kind == "setup" ? Find(Str(c.Settings, "setup", "")) : null;
        bool on = c.Kind switch
        {
            "setup" => ShowsAway(c) ? chosen && !turned : s != null && s == active,
            "move" => MoveOf(c) == "fine" && _fine,
            "tracking" => LooksAway(c) ? chosen && !turned : tracking && !away,
            _ => away,
        };
        // With this film the camera on the key that looks away also shows where the real one looks; green is for the other keys.
        bool follows = c.Kind == "away" && Str(c.Settings, "motion", "") == "c.awaymee";
        if (!GameVolume.Movement.Show(c.Id, follows ? Looks(connected, away) is var looks && looks == "track" ? "off" : looks : c.Kind == "move" && MoveOf(c) == "page" ? Looks(connected, away) : chosen && turned ? "away" : on ? "on" : "off", "#b4bfd0", SendAsync, connected || c.Kind == "move" && MoveOf(c) == "page" ? 1 : .4)) return false; // the icon turns green, as on Discord's keys
        c.Sent.Remove("key");
        return true;
    }

    /// <summary>A setup key that is a switch together with the ones beside it.</summary>
    private static bool IsSlot(Ctx c) => c.Kind == "setup" && c.Cell.Row >= 0 && Str(c.Settings, "setup", "") != "next" && Slots.Wants(c.Settings) && Look.Of(Str(c.Settings, "look", ""), "").Style == "border";

    /// <summary>The knob is on the setup that was chosen, also while the camera looks away from it. Aimed somewhere else: nothing is chosen.</summary>
    private string SlotKey(Ctx c, bool connected)
    {
        Movement.Stop(c.Id); // it is drawn here
        var (chosen, turned) = KeyState(c);
        var s = Find(Str(c.Settings, "setup", ""));
        var slot = _slots.Of(c.Id, c.Cell, _contexts.Values.Where(IsSlot).Select(k => (k.Cell, Find(Str(k.Settings, "setup", ""))?.Id ?? "")), Environment.TickCount64 - c.Born < 150,
            connected ? _camera.Chosen(List).Setup?.Id : null, out bool moves);
        string state = !connected || !chosen ? "off" : turned ? "away" : "on"; bool still = true;
        if (c.IconState != state) (c.IconWas, c.IconSince, c.IconState) = (c.IconState, c.IconState == "" ? -99999 : Environment.TickCount64, state);
        var film = Str(c.Settings, "motion", "") is { Length: > 0 } name ? Movement.Picture(name, state, c.IconWas, Environment.TickCount64 - c.IconSince, out still) : null;
        if (moves || !still) Play(c);
        using (Block.Use(PlaceOf(c))) return Art.SlotKey(slot, film, Art.IconOf(s?.Name ?? "", Str(c.Settings, "icon", "auto")), state, connected);
    }

    private async Task RenderAllAsync() { foreach (var c in _contexts.Values.ToList()) await RenderAsync(c); }

    private async Task RenderAsync(Ctx c)
    {
        bool asleep = _camera.Connected && _camera.Asleep, connected = _camera.Connected && !asleep, tracking = _camera.Tracking, away = _camera.Away;
        var list = c.Kind == "setups" ? Ordered(c) : List;
        var active = _camera.Active(list);
        if (!c.Dial)
        {
            bool slot = IsSlot(c);
            if (!slot && Moves(c, active, connected, tracking, away)) return;
            string image;
            if (slot) image = SlotKey(c, connected);
            else using (GameVolume.Block.Use(PlaceOf(c)))
            {
            var (chosen, turned) = ShowsAway(c) ? KeyState(c) : (false, false);
            bool slash = chosen && turned;
            var look = Look.Of(Str(c.Settings, "look", ""), Str(c.Settings, "color", ""));
            if (c.Kind == "setup")
            {
                var id = Str(c.Settings, "setup", "");
                bool photo = Str(c.Settings, "photo", "off") == "on";
                // The Next setup key shows where the camera is now.
                var s = id == "next" ? active : Find(id);
                bool lit = ShowsAway(c) ? chosen && !turned : s != null && s == active;
                string? name = Str(c.Settings, "name", "on") == "off" && s != null ? null : id == "next" ? s?.Name ?? "Next setup" : s?.Name ?? "Removed";
                var icon = Art.IconOf(s?.Name ?? "", id == "next" ? null : Str(c.Settings, "icon", "auto"));
                if (icon == "typing" && DateTime.UtcNow - c.Typing is { TotalMilliseconds: < Art.TypingTime } since) icon = "typing:" + (int)since.TotalMilliseconds;
                image = Art.LookKey(look, name, icon, photo ? s?.Photo : null, lit, slash, connected);
            }
            else if (c.Kind == "move") image = MoveKey(c, connected);
            else if (c.Kind == "spot") image = SpotKey(c, connected);
            else if (Cycles(c)) image = Art.LookKey(look, null, "tracking", null, tracking && !away, away, connected, dim: !tracking && !away);
            else image = c.Kind == "tracking" ? Art.LookKey(look, null, "tracking", null, LooksAway(c) ? chosen && !turned : tracking, slash, connected)
                : Art.LookKey(look, null, "away", null, away, false, connected);
            }
            if (c.Sent.GetValueOrDefault("key") == image) return;
            c.Sent["key"] = image;
            await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
            return;
        }
        if (BoldDial.On(c.Id, c.Settings))
        {
            c.LayoutSent = false; c.Sent.Clear(); // for when it gets its own look back
            BoldDial.Show(c.Id, c.Settings, SendAsync, BoldOf(c, asleep, connected, tracking, away, active, list));
            return;
        }
        if (!c.LayoutSent)
        {
            c.LayoutSent = true;
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = "layouts/canvas.json" } });
        }
        bool panel = DialSize.IsPanel(c.Settings), zooming = DateTime.UtcNow < c.ZoomUntil;
        string canvas;
        if (asleep) canvas = Art.Asleep(panel);
        else if (c.Kind == "setups")
        {
            var s = Shown(c);
            string? note = zooming ? (_camera.Pose.Zoom / 100.0).ToString("0.0") + "×" : s != active && active != null ? null : away ? "Looking away" : tracking ? "AI tracking" : null;
            bool photo = Str(c.Settings, "photo", "off") == "on", moves = false;
            string? icon = null; (Setup, string?)? before = null; float slide = 1;
            if (s != null && !photo && connected)
            {
                long time = Environment.TickCount64;
                string state = s == active ? away ? "away" : "on" : "off";
                if (c.Now?.Id != s.Id)
                {
                    if (c.Now != null) (c.Before, c.SlideSince) = (c.Now, time);
                    // A setup you turn to shows how it is; only going to it plays the film.
                    (c.Now, c.IconState, c.IconWas, c.IconSince) = (s, state, state, -99999);
                }
                else if (c.IconState != state) (c.IconWas, c.IconState, c.IconSince) = (c.IconState, state, time);
                bool still = true;
                if (Art.FilmOf(s.Name) is { } film) icon = state == "away" ? GameVolume.Movement.Picture("c.away", "on", "off", time - c.IconSince, out still) : GameVolume.Movement.Picture(film, state, c.IconWas == "away" ? "off" : c.IconWas, time - c.IconSince, out still);
                double t = Math.Clamp((time - c.SlideSince) / 240.0, 0, 1);
                if (t < 1 && c.Before is { } old)
                {
                    slide = (float)Math.Max(.01, 1 - Math.Pow(1 - t, 3)) * c.Way;
                    before = (old, Art.FilmOf(old.Name) is { } was ? GameVolume.Movement.Picture(was, "off", "off", 99999, out _) : null);
                }
                moves = !still || t < 1;
            }
            canvas = Art.SetupsDial(list, s == null ? 0 : list.IndexOf(s), s != null && s == active, photo, note, zooming ? Color.White : away ? Art.Away : Art.On, connected, panel, icon, before, slide, away ? "away" : tracking ? "tracking" : null);
            if (moves) Play(c);
        }
        else
        {
            // Turning away plays the film of the Look Away key.
            string state = away ? "away" : "here"; bool still = true;
            if (c.IconState != state) (c.IconSince, c.IconState) = (c.IconState == "" ? -99999 : Environment.TickCount64, state);
            string? lens = away ? GameVolume.Movement.Picture("c.away", "on", "off", Environment.TickCount64 - c.IconSince, out still) : null;
            canvas = Art.Dial(_camera.Pose, zooming ? "zoom" : Axis(c), away, connected, panel, Str(c.Settings, "info", "full") == "simple", lens);
            if (!still) Play(c);
        }
        // The ring says what the camera does, on every dial the same; the Setups dial says itself which setup is in use.
        var color = !connected ? (Color?)null : away ? Art.Away : tracking ? Art.On : Art.Accent;
        var payload = new JsonObject();
        void Put(string key, string value) { if (c.Sent.GetValueOrDefault(key) != value) { c.Sent[key] = value; payload[key] = new JsonObject { ["value"] = value }; } }
        Put("canvas", canvas);
        Put("ring", PanelArt.Ring(Str(c.Settings, "ring", "app") == "off" || color == null ? null : ColorTranslator.ToHtml(color.Value), panel));
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private BoldModel BoldOf(Ctx c, bool asleep, bool connected, bool tracking, bool away, Setup? active, List<Setup> list)
    {
        if (asleep || !connected) return Bold.Closed(asleep);
        bool zooming = DateTime.UtcNow < c.ZoomUntil;
        if (c.Kind != "setups") return Bold.Camera(_camera.Pose, Axis(c), away, zooming, _camera.You ?? (List.FirstOrDefault(s => s.Default) is { } own ? (own.Pose.Pan, own.Pose.Tilt) : null));
        if (Shown(c) is not { } s) return new() { Kind = BoldModel.Kinds.Media, Color = BoldDial.Grey, Off = true, Title = "No setups yet", Below = "Save one in the app", PictureKey = "none", Picture = BoldDial.Tile(Glyph.Camera, BoldDial.Grey) };
        string? zoomed = zooming ? (_camera.Pose.Zoom / 100.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "×" : null;
        if (FollowsOnly(c)) { c.Now = null; return Bold.Following(list.Count, zoomed); }
        // What is below a name is about that setup. While the camera looks away: the setup it goes back to.
        var used = _camera.Chosen(list).Setup; if (away && c.Chosen == null && used == null) return Bold.LookingAway();
        if (away && c.Chosen == null) s = used!;
        long time = Environment.TickCount64; bool on = s == used; string state = on ? away ? "away" : "on" : "off";
        // A setup you turn to shows how it is; only going to it plays the film.
        if (c.Now?.Id != s.Id) (c.Now, c.IconState, c.IconWas, c.IconSince) = (s, state, state, -99999);
        else if (c.IconState != state) (c.IconWas, c.IconState, c.IconSince) = (c.IconState, state, time);
        var (was, since, film) = (c.IconWas == "away" ? "off" : c.IconWas, c.IconSince, Art.FilmOf(s.Name));
        string? Film() => film == null ? null : state == "away" ? GameVolume.Movement.Picture("c.away", "on", "off", Environment.TickCount64 - since, out _) : GameVolume.Movement.Picture(film, state, was, Environment.TickCount64 - since, out _);
        string note = zoomed ?? (on ? away ? "Looking away" : tracking ? "AI tracking" : "In use"
            : c.Chosen != null && Str(c.Settings, "go", "stop") == "stop" ? "Selecting…" : Gesture(c, "press1") == "go" ? "Press to use" : Gesture(c, "tap") == "go" ? "Tap to use" : "Not in use");
        return Bold.Setup(s, Math.Max(0, list.IndexOf(s)), list.Count, on, away, tracking, note, Film, Glyph.Camera, Str(c.Settings, "photo", "off") == "on" ? BoldArt.Load(s.Photo) : null, since + 3000);
    }

    /// <summary>Draws the Setups dial again until its icon stands still.</summary>
    private void Play(Ctx c)
    {
        if (c.Running) return;
        c.Running = true;
        _ = Task.Delay(45).ContinueWith(_ => WithGate(async () => { c.Running = false; if (_contexts.GetValueOrDefault(c.Id) == c) await RenderAsync(c); }));
    }

    private Task SendPi(Ctx c) => _pi != c.Id ? Task.CompletedTask : SendAsync(new JsonObject
    {
        ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
        ["payload"] = new JsonObject
        {
            ["connected"] = _camera.Connected, ["asleep"] = _camera.Asleep, ["size"] = DialSize.Effective(c.Settings), ["stacked"] = DialStack.StackLink.Stacked(c.Id),
            ["setups"] = new JsonArray(List.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name }).ToArray()),
        },
    });
}
