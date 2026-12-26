using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace SimRacing;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder; anything we launch would keep it locked. Work from the user folder.
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (Arg("--assets") is { } dir) { Art.WriteAssets(dir); return 0; }
        if (Arg("--test") is { } test) return SelfTest.Run(test);
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        if (LmuGame.CheckLayout() is { } bad) { Log.Write("LMU layout: " + bad); return 1; }
        try { await new Plugin(int.Parse(port), uuid, register, new LmuGame()).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }
}

internal static class Log
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanSimRacing");
    private static readonly object Lock = new();

    public static void Write(string msg)
    {
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var path = Path.Combine(Dir, "plugin.log");
                if (new FileInfo(path) is { Exists: true, Length: > 1_000_000 }) File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
            }
            catch { }
        }
    }
}

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Kind { get; init; }
    public JsonObject Settings { get; set; } = new();
    public string Sent = "";
    public bool Pressed, HoldFired, Turned;
    public int Count, Seq;
    public DateTime LastUp = DateTime.MinValue, DetailsUntil = DateTime.MinValue, NoteUntil = DateTime.MinValue;
    public string Note = "";
    public bool Dial => Plugin.DialItems.ContainsKey(Kind);
}

/// <summary>Sim Racing: what the car and the race are doing on keys, and the settings in the car on dials.</summary>
internal sealed class Plugin
{
    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly IGame[] _games;
    private readonly Tracker _tracker = new();
    private readonly Dictionary<string, Pending> _pending = new();
    private readonly Queue<string> _presses = new();
    private IGame? _game;
    private RaceState? _state;
    private Dictionary<string, string> _keys = new(Keys.Defaults);
    private string? _pi;

    /// <summary>What a dial goes through. Keep in step with ITEMS in pi.html.</summary>
    public static readonly Dictionary<string, string[]> DialItems = new()
    {
        ["brake"] = ["bias", "migration"],
        ["aids"] = ["tc", "tcCut", "tcSlip", "abs", "map"],
        ["bars"] = ["barFront", "barRear"],
    };

    /// <summary>A setting we pressed a key for: the game has to show that it changed.</summary>
    private sealed class Pending { public double? Before; public int Dir; public DateTime At; public bool Failed; public CancellationTokenSource? Restore; }

    public Plugin(int port, string uuid, string register, params IGame[] games) => (_port, _uuid, _register, _games) = (port, uuid, register, games);

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        await SendAsync(new JsonObject { ["event"] = "getGlobalSettings", ["context"] = _uuid });
        _ = Task.Run(Keys.RunAsync);
        _ = Task.Run(WatchAsync);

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
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    /// <summary>Looks for a game every two seconds; reads it ten times a second, also while its keys are on another page (use per lap needs every lap).</summary>
    private async Task WatchAsync()
    {
        var looked = DateTime.MinValue;
        for (int tick = 0; _ws.State == WebSocketState.Open; tick++)
        {
            var next = Task.Delay(_game == null ? 1000 : 100);
            await WithGate(async () =>
            {
                if (DateTime.UtcNow - looked > TimeSpan.FromSeconds(2)) { looked = DateTime.UtcNow; Look(); }
                _state = _game?.Read();
                if (_state != null) _tracker.Update(_state);
                CheckPending();
                foreach (var c in _contexts.Values.ToList()) if (c.Dial || tick % 2 == 0 || _game == null) await RenderAsync(c);
            });
            await next;
        }
    }

    private void Look()
    {
        IGame? running = _games.FirstOrDefault(g =>
        {
            var all = Process.GetProcessesByName(g.Process);
            foreach (var p in all) p.Dispose();
            return all.Length > 0;
        });
        if (running == _game) return;
        // Let go of the data of a game that closed, or it would stay in memory with its last values.
        _game?.Close();
        _pending.Clear();
        _game = running;
        Log.Write("game: " + (_game?.Name ?? "none"));
    }

    // ---------- settings: keep in step with DEFAULTS in pi.html ----------

    private static string Str(JsonObject s, string key, string fallback) =>
        s[key] is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? t : fallback;

    private static double Num(JsonObject s, string key, double fallback) => s[key] is JsonValue v && v.TryGetValue<double>(out var n) ? n : fallback;

    private static string Gesture(Ctx c, string key) => Str(c.Settings, key, key switch { "press1" or "tap" => "next", "press2" => "start", "hold" => "first", _ => "none" });

    /// <summary>The settings of a dial that this car has; all of them while no car tells.</summary>
    private List<CarSetting> ItemsOf(Ctx c)
    {
        var all = DialItems[c.Kind].Select(i => CarSetting.Find(i)!).ToList();
        if (_state == null) return all;
        var here = all.Where(s => _state.CarValues.ContainsKey(s.Id)).ToList();
        return here.Count > 0 ? here : all;
    }

    private CarSetting ItemOf(Ctx c)
    {
        var items = ItemsOf(c);
        return items.Find(s => s.Id == Str(c.Settings, "item", "")) ?? items[0];
    }

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var payload = m["payload"] as JsonObject;
        if (ev == "didReceiveGlobalSettings")
        {
            _keys = new(Keys.Defaults);
            if (payload?["settings"]?["keys"] is JsonObject own)
                foreach (var (k, v) in own) if (_keys.ContainsKey(k) && v is JsonValue x && x.TryGetValue<string>(out var name)) _keys[k] = name;
            foreach (var p in _pending.Values) p.Failed = false;
            return;
        }
        var id = (string?)m["context"];
        if (id == null) return;
        if (ev == "willAppear")
        {
            var c = _contexts[id] = new Ctx { Id = id, Kind = ((string?)m["action"] ?? "").Split('.')[^1], Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            await RenderAsync(c);
            return;
        }
        if (ev == "willDisappear") { _contexts.Remove(id); return; }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                ctx.DetailsUntil = DateTime.MinValue;
                await RenderAsync(ctx);
                break;
            case "keyDown": await PressKey(ctx); break;
            case "dialDown": OnDown(ctx); break;
            case "dialUp": await OnUp(ctx); break;
            case "dialRotate":
                if ((bool?)payload?["pressed"] == true) ctx.Turned = true;
                await Turn(ctx, (int?)payload?["ticks"] ?? 0);
                break;
            case "touchTap": await Do(ctx, Gesture(ctx, (bool?)payload?["hold"] == true ? "touchHold" : "tap")); break;
            case "propertyInspectorDidAppear": _pi = id; await SendPi(ctx); break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin":
                if ((string?)payload?["cmd"] == "report") SaveReport();
                await SendPi(ctx);
                break;
        }
    }

    private Task SaveAsync(Ctx c) => SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
    private Task Alert(Ctx c) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    /// <summary>Keys act the moment they go down: a pit limiter cannot wait for a second click.</summary>
    private async Task PressKey(Ctx c)
    {
        switch (c.Kind)
        {
            case "fuel": c.DetailsUntil = c.DetailsUntil > DateTime.UtcNow ? DateTime.MinValue : DateTime.UtcNow.AddSeconds(6); break;
            case "tyres":
                string[] shows = ["temp", "tread", "pressure", "brakes"];
                string next = shows[(Array.IndexOf(shows, Str(c.Settings, "show", "temp")) + 1) % shows.Length];
                // Four keys with a tyre each go together.
                foreach (var other in CornerOf(c) < 0 ? [c] : _contexts.Values.Where(x => x.Kind == "tyres" && CornerOf(x) >= 0).ToList())
                {
                    other.Settings["show"] = next;
                    await SaveAsync(other);
                    if (other != c) await RenderAsync(other);
                }
                break;
            case "position":
                c.Settings["scope"] = Str(c.Settings, "scope", "class") == "class" ? "overall" : "class";
                await SaveAsync(c);
                break;
            case "limiter": case "pit": case "button":
                string what = WhatOf(c), key = what == "own" ? Str(c.Settings, "key", "") : _keys.GetValueOrDefault(what, "");
                bool sent = _game != null && Keys.Send(key, _game.Process);
                Remember($"{what}: {(key.Length > 0 ? key : "no key")}{(sent ? "" : " not sent, game not in front")}");
                if (!sent) await Alert(c);
                break;
        }
        await RenderAsync(c);
    }

    /// <summary>Which tyre a Tyres Key shows; -1: all four.</summary>
    private static int CornerOf(Ctx c) => Array.IndexOf(Art.Corners, Str(c.Settings, "tyre", "all"));

    private static string WhatOf(Ctx c) => c.Kind == "button" ? Str(c.Settings, "what", "lights") : c.Kind;

    private void Remember(string line)
    {
        _presses.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {line}");
        while (_presses.Count > 60) _presses.Dequeue();
    }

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
        if (!c.Dial) return;
        var items = ItemsOf(c);
        int at = items.IndexOf(ItemOf(c));
        switch (what)
        {
            case "next": at = (at + 1) % items.Count; break;
            case "previous": at = (at + items.Count - 1) % items.Count; break;
            case "first": at = 0; break;
            case "last": at = items.Count - 1; break;
            case "start": BackToStart(c, items[at]); await RenderAsync(c); return;
            default: return;
        }
        c.Settings["item"] = items[at].Id;
        await SaveAsync(c);
        await RenderAsync(c);
    }

    // ---------- changing something in the car ----------

    private async Task Turn(Ctx c, int ticks)
    {
        if (ticks == 0) return;
        var set = ItemOf(c);
        if (_pending.TryGetValue(set.Id, out var p)) p.Restore?.Cancel(); // your hand goes first
        // A fast spin is a few steps, not twenty: every step is a key press the game has to follow.
        for (int i = 0; i < Math.Min(Math.Abs(ticks), 4); i++) if (!Step(c, set, Math.Sign(ticks))) break;
        await RenderAsync(c);
    }

    private bool Step(Ctx c, CarSetting set, int dir)
    {
        var key = _keys.GetValueOrDefault(dir > 0 ? set.Up : set.Down, "");
        bool sent = _game != null && Keys.Send(key, _game.Process);
        double? now = _state?.CarValues.GetValueOrDefault(set.Id)?.Now;
        Remember($"{set.Id} {(dir > 0 ? "up" : "down")}: {key} at {now}{(sent ? "" : " not sent")}");
        if (!sent) { (c.Note, c.NoteUntil) = (key.Length == 0 ? "No key chosen" : _game == null ? "No game" : "Click on the game first", DateTime.UtcNow.AddSeconds(2)); return false; }
        if (!_pending.TryGetValue(set.Id, out var p)) p = _pending[set.Id] = new Pending();
        if (p.At == default || p.Dir != dir) (p.Before, p.Dir) = (now, dir);
        p.At = DateTime.UtcNow;
        return true;
    }

    /// <summary>The game is right, not we: a value counts as changed when the game shows it. No change after a press means its key is not linked.</summary>
    private void CheckPending()
    {
        foreach (var (id, p) in _pending)
        {
            if (p.At == default) continue;
            var v = _state?.CarValues.GetValueOrDefault(id);
            if (v == null) { p.At = default; continue; }
            if (p.Before is not { } before || Math.Abs(v.Now - before) > 0.01)
            {
                if (p.Before != null) { p.Failed = false; Remember($"{id}: {p.Before:0.##} became {v.Now:0.##}"); }
                p.Before = v.Now; p.At = default;
            }
            else if (DateTime.UtcNow - p.At > TimeSpan.FromSeconds(1.5))
            {
                bool end = v.Max is { } max && (p.Dir > 0 ? v.Now >= max : v.Now <= 1);
                p.Failed = !end;
                if (!end) Remember($"{id}: no change");
                p.At = default;
            }
        }
    }

    /// <summary>Back to the value you left the pits with: step by step, waiting for the game each time.</summary>
    private void BackToStart(Ctx c, CarSetting set)
    {
        if (_state?.CarValues.ContainsKey(set.Id) != true || !_tracker.StartValues.TryGetValue(set.Id, out double goal)) return;
        if (!_pending.TryGetValue(set.Id, out var p)) p = _pending[set.Id] = new Pending();
        p.Restore?.Cancel();
        var stop = p.Restore = new CancellationTokenSource();
        double? Now() => _state?.CarValues.GetValueOrDefault(set.Id)?.Now;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 60 && !stop.IsCancellationRequested; i++)
            {
                double before = 0; bool go = false;
                await WithGate(() =>
                {
                    if (stop.IsCancellationRequested || Now() is not { } v || Math.Abs(v - goal) < 0.05) return Task.CompletedTask;
                    before = v;
                    go = Step(c, set, Math.Sign(goal - v));
                    return Task.CompletedTask;
                });
                if (!go) break;
                double? after = null;
                for (int w = 0; w < 15 && !stop.IsCancellationRequested; w++)
                {
                    await Task.Delay(100);
                    await WithGate(() => { after = Now(); return Task.CompletedTask; });
                    if (after is not { } a || Math.Abs(a - before) > 0.01) break;
                }
                // No answer, or past the goal because the steps are bigger than what is left: stop.
                if (after is not { } x || Math.Abs(x - before) <= 0.01 || Math.Sign(goal - x) != Math.Sign(goal - before)) break;
            }
            await WithGate(() => { if (p.Restore == stop) p.Restore = null; return Task.CompletedTask; });
        });
    }

    // ---------- drawing ----------

    private string Picture(Ctx c)
    {
        var now = DateTime.UtcNow;
        if (c.Dial)
        {
            var set = ItemOf(c);
            var items = ItemsOf(c);
            var value = _state?.CarValues.GetValueOrDefault(set.Id);
            var p = _pending.GetValueOrDefault(set.Id);
            string? warning = c.NoteUntil > now ? c.Note : value != null && p?.Failed == true ? "Key not linked in the game" : null;
            if (_state == null && warning == null) return Art.DialIdle(set.Name, _game == null ? "No game" : _game.Connected ? "Not in the car" : "Turn on Enable Plugins");
            return Art.Setting(set, value, _tracker.StartValues.TryGetValue(set.Id, out var s) ? s : null, items.IndexOf(set), items.Count, warning, p?.Restore != null || p != null && p.At != default);
        }
        if (c.Kind is "limiter" or "pit" or "button")
        {
            string what = WhatOf(c);
            return what switch
            {
                "limiter" => Art.Button("limiter", _state?.Limiter == true, Art.Cold, _state?.Limiter == true ? "LIMITER" : ""),
                "pit" => _state?.Pit switch
                {
                    PitPhase.Requested => Art.Button("pit", true, Art.Warm, "PIT"),
                    PitPhase.Entering => Art.Button("pit", true, Art.Warm, "PIT IN"),
                    PitPhase.Stopped => Art.Button("pit", true, Art.Hot, "STOPPED"),
                    PitPhase.Exiting => Art.Button("pit", true, Art.Good, "PIT OUT"),
                    _ => Art.Button("pit", false, Art.Warm),
                },
                "lights" => Art.Button("lights", _state?.Lights == true, Art.Cold),
                "wipers" => Art.Button("wipers", false, Art.Cold),
                _ => Art.Button("key", false, Art.Cold, Str(c.Settings, "label", "")),
            };
        }
        if (_state is not { } r)
            return Art.Idle(c.Kind, _game is { Connected: false } ? "ENABLE PLUGINS" : "");
        switch (c.Kind)
        {
            case "fuel" when c.DetailsUntil > now:
                string N(double? v, string f, string unit = "") => v is { } x ? x.ToString(f) + unit : "–";
                var rows = new List<(string, string)> { ("Fuel", N(r.Fuel, "0.0", " L")), ("Per lap", N(_tracker.Fuel.PerLap, "0.00")) };
                if (r.Energy != null) { rows.Add(("Energy", N(r.Energy * 100, "0.0", "%"))); rows.Add(("Per lap", N(_tracker.Energy.PerLap * 100, "0.0"))); }
                rows.Add(("To go", Tracker.LapsToGo(r) is { } go ? $"{go:0.0}" : "–"));
                return Art.Rows("LAPS", Art.Dim, rows.ToArray());
            case "fuel": return Art.LapsLeft(r, _tracker, Num(c.Settings, "warn", 3), Num(c.Settings, "hot", 1.5));
            case "tyres" when CornerOf(c) is >= 0 and var corner && corner < r.Tyres.Length: return Art.Tyre(r.Tyres[corner], corner, Str(c.Settings, "show", "temp"), Str(c.Settings, "unit", "psi"));
            case "tyres": return Art.Tyres(r, Str(c.Settings, "show", "temp"), Str(c.Settings, "unit", "psi"));
            case "position": return Art.Position(r, Str(c.Settings, "scope", "class") == "class");
            case "flag": return Art.Flag(r);
            default: return Art.Laps(r);
        }
    }

    private async Task RenderAsync(Ctx c)
    {
        var image = Picture(c);
        if (c.Sent == image) return;
        c.Sent = image;
        await SendAsync(c.Dial
            ? new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject { ["canvas"] = new JsonObject { ["value"] = image } } }
            : new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    // ---------- settings panel ----------

    private Task SendPi(Ctx c) => _pi != c.Id ? Task.CompletedTask : SendAsync(new JsonObject
    {
        ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
        ["payload"] = new JsonObject
        {
            ["game"] = _game?.Name, ["connected"] = _game?.Connected == true, ["driving"] = _state != null, ["hint"] = _game?.Hint, ["car"] = _state?.Car,
            ["failed"] = new JsonArray(_pending.Where(p => p.Value.Failed).Select(p => (JsonNode)p.Key).ToArray()),
        },
    });

    /// <summary>Everything the plugin sees right now, to send along when something is not right on the rig.</summary>
    private void SaveReport()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Sim Racing report.txt");
            var r = new StringBuilder();
            r.AppendLine($"Sim Racing report {DateTime.Now:yyyy-MM-dd HH:mm:ss}, plugin {typeof(Plugin).Assembly.GetName().Version}");
            r.AppendLine($"game: {_game?.Name ?? "none"}, in front: {_game != null && Keys.InFront(_game.Process)}, driving: {_state != null}");
            if (_state is { } s)
                r.AppendLine($"per lap: fuel {_tracker.Fuel.PerLap:0.000}, energy {_tracker.Energy.PerLap:0.0000}; laps left {_tracker.LapsLeft(s)?.Laps:0.00}, to go {Tracker.LapsToGo(s):0.00}; flag {s.Flag} {s.FlagNote}; class P{s.ClassPlace}/{s.ClassCars}");
            r.AppendLine("start values: " + string.Join(", ", _tracker.StartValues.Select(x => $"{x.Key} {x.Value:0.##}")));
            r.AppendLine("keys: " + string.Join(", ", _keys.Select(x => $"{x.Key} {x.Value}")));
            r.AppendLine("last presses:");
            foreach (var p in _presses) r.AppendLine("  " + p);
            foreach (var g in _games) r.AppendLine().AppendLine(g.Name).AppendLine(g == _game ? g.Report() : "not running");
            File.WriteAllText(path, r.ToString());
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))?.Dispose();
        }
        catch (Exception e) { Log.Write("report: " + e.Message); }
    }
}
