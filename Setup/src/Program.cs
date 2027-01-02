using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;
using StanRemote;

namespace SetupKey;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder; anything we launch would keep it locked. Work from the user folder.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        WindowPlacement.Logger = Log.Write;
        if (Arg("--peeksheet") is { } sheet) { Peek.Sheet(sheet, false); return 0; }
        if (Arg("--rollsheet") is { } rolls) { Peek.Sheet(rolls, true); return 0; }
        if (Arg("--assets") is { } dir) { Art.WriteAssets(dir); return 0; }
        Store.Load();
        if (args.Contains("--console"))
        {
            // Diagnostic, without Stream Deck: lines "save Name", "apply Name", "only Name", "back Name" (STAN_SETUP_DIR: another folder).
            _ = Chrome.Serve();
            if (args.Contains("--editor")) Console.WriteLine(Editor.Address());
            while (await Console.In.ReadLineAsync() is { } line)
            {
                var name = line[(line.IndexOf(' ') + 1)..];
                var s = Store.All.FirstOrDefault(x => x.Name == name);
                if (line.StartsWith("save "))
                {
                    if (s == null) Store.All.Add(s = new SavedSetup { Name = name });
                    foreach (var m in await Runner.Save(s)) Console.WriteLine("no tabs: " + m);
                    var url = Art.Key(s, Art.Screens(), "screens", false);
                    File.WriteAllBytes(Path.Combine(Store.Dir, "key.png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
                }
                else if (line.StartsWith("file "))
                {
                    // "file Name|C:\\path": as if you chose it in Explorer.
                    var at = name.Split('|', 2);
                    if ((s = Store.All.FirstOrDefault(x => x.Name == at[0])) == null) Store.All.Add(s = new SavedSetup { Name = at[0], Pick = true, Others = "leave" });
                    foreach (var w in await Files.Make(new[] { at[1] }, s)) { s.Windows.Add(w); Console.WriteLine($"{w.Kind} {w.Name} | exe {w.Exe} | file {w.File} | {w.AppId}{w.Folder} | home {Files.Home(w)} | logo {Icons.LogoPng(w)?.Length}"); }
                    Store.Save();
                }
                else if (line.StartsWith("code "))
                {
                    // "code Name|C:\\folder": as if you chose the folder and then VS Code.
                    var at = name.Split('|', 2);
                    if ((s = Store.All.FirstOrDefault(x => x.Name == at[0])) == null) Store.All.Add(s = new SavedSetup { Name = at[0], Pick = true, Others = "leave" });
                    foreach (var w in await Files.Make(new[] { at[1] }, s)) s.Windows.Add(Code.With(w, "code"));
                    Store.Save();
                }
                else if (line.StartsWith("browse")) foreach (var f in await Files.Browse(line.EndsWith("folders"))) Console.WriteLine("chosen: " + f);
                else if (s != null && line.StartsWith("back ")) { Console.WriteLine(Runner.IsOn(s) ? "was on" : "was off"); await Runner.Undo(s); }
                else if (s != null) {
                    var report = await Runner.Apply(s, line.StartsWith("only "));
                    foreach (var p in report.Problems) Console.WriteLine("warning: " + p);
                    foreach (var p in report.Notes) Console.WriteLine("note: " + p);
                }
                Console.WriteLine("done");
            }
            return 0;
        }

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }
}

internal sealed class Ctx
{
    public required string Id { get; init; }
    /// <summary>The Be Right Back key (<see cref="SetupKey.Away"/>) instead of a setup.</summary>
    public bool IsAway { get; init; }
    /// <summary>One from 1.8.0, no longer in the list: grey without a border unless you choose another look.</summary>
    public bool Plain { get; init; }
    public JsonObject Settings { get; set; } = new();
    /// <summary>Which Stream Deck, and where on it; see <see cref="GameVolume.Block"/>.</summary>
    public (string Device, int Column, int Row) At = ("", -1, -1);
    public GameVolume.Block.Key Cell => new(Settings, At.Device, At.Column, At.Row);
    public string? Image;
    public readonly long Born = Environment.TickCount64;
    /// <summary>Its place in a switch, as it was drawn last.</summary>
    public GameVolume.Slot? Slot;
    /// <summary>Left: this press of a Be Right Back key has done its work, letting go does nothing more.</summary>
    public bool Pressed, HoldFired, Left;
    public int Count, Seq;
    public DateTime LastUp = DateTime.MinValue;
}

/// <summary>The Setup key: your windows, the tabs of each Chrome window and your devices, saved and put back with one press.</summary>
internal sealed class Plugin(int port, string uuid, string register)
{
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private List<Art.Screen> _screens = new();
    private string? _pi, _busy;
    /// <summary>For keys that are a switch: the setup that is open, and the one that is opening now.</summary>
    private string? _open, _opening;
    private readonly GameVolume.Slots _slots = new();
    private bool _sliding;
    private bool _awayBusy;
    /// <summary>What moves now, on the keys of its setup that want that. Stays a moment after the setup is ready, to finish.</summary>
    private Motion? _motion;
    /// <summary>One key that only shows how its animation looks.</summary>
    private (string Key, Motion Motion)? _demo;
    /// <summary>The change of the Be Right Back keys: from which share of away, to what, since when; Only = just this key, as an example.</summary>
    private sealed record Turn(double From, bool To, System.Diagnostics.Stopwatch Clock, string? Only = null, double? Place = null)
    {
        /// <summary>For "peek": how far along the figure is (see Peek.cs).</summary>
        public double Peek => SetupKey.Peek.Place(Place ?? From, To, Clock.Elapsed.TotalSeconds);
    }
    private Turn? _turn;
    /// <summary>What the Be Right Back keys show, or are on their way to.</summary>
    private bool _awayShown;
    private int _step;
    /// <summary>What the last save or press of each setup had to say, for the panel. Stays until the next one.</summary>
    private readonly Dictionary<string, string> _messages = new();

    public async Task RunAsync()
    {
        Away.Load();
        _awayShown = Away.On;
        Chrome.Sync();
        _screens = Art.Screens();
        Chrome.Changed += () => _ = WithGate(SendPi);
        _ = Chrome.Serve();
        Editor.Gate = WithGate;
        Editor.Busy = () => _busy != null;
        Editor.Message = s => _messages.GetValueOrDefault(s.Id, "");
        Editor.Changed = async () => { await RenderAll(); await SendPi(); };
        Editor.Try = s => Start(null, s, "try");
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = register, ["uuid"] = uuid });
        _ = WatchScreens();
        _ = WatchOpen();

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

    /// <summary>A monitor that goes on or off changes the picture on the keys.</summary>
    private async Task WatchScreens()
    {
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(4000);
            if (_contexts.Count == 0) continue;
            var now = Art.Screens();
            await WithGate(async () =>
            {
                if (now.Count > 0) _screens = now;
                if (_busy == null) await RenderAll(); // also: a window you moved ends "put back"
                if (_pi != null && _contexts.TryGetValue(_pi, out var c) && SetupOf(c) != null)
                    await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = _pi, ["payload"] = new JsonObject { ["open"] = OpenList() } });
            });
        }
    }

    /// <summary>You closed or moved a window of the setup that is open: then it is not open any more. Seen twice, as an app may move its window itself and is put back.</summary>
    private async Task WatchOpen()
    {
        string? last = null;
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(1000);
            if (_busy != null || !_contexts.Values.ToArray().Any(IsSlot)) continue;
            var now = Runner.Open;
            bool sure = now == last;
            last = now;
            if (sure && now != _open) await WithGate(async () => { if (_busy == null) { _open = now; await RenderAll(); } });
        }
    }

    private static string Str(Ctx c, string key, string fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;

    // Keep in step with DEFAULTS in pi.html.
    private static string Gesture(Ctx c, string key) => Str(c, key, key switch { "press1" => "apply", "hold" => "windows", _ => "none" });

    private static Look LookOf(Ctx c) => Look.Of(c.Settings, c.Plain ? Look.Plain : "border");

    private static SavedSetup? SetupOf(Ctx c) => Store.Find(Str(c, "setup", ""));

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var id = (string?)m["context"];
        var payload = m["payload"] as JsonObject;
        if (id == null) return;
        if (ev == "willAppear")
        {
            var c = _contexts[id] = new Ctx { Id = id, IsAway = (string?)m["action"] is "com.stan.setup.away" or "com.stan.setup.brb", Plain = (string?)m["action"] == "com.stan.setup.away", Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            c.At = GameVolume.Block.Where(m);
            await RenderAsync(c);
            BlocksChanged(c);
            return;
        }
        if (ev == "willDisappear") { if (_contexts.Remove(id, out var gone)) { gone.Pressed = false; BlocksChanged(gone); } if (_demo?.Key == id) EndDemo(); return; }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                await RenderAsync(ctx);
                BlocksChanged(ctx);
                await SendPi();
                break;
            case "keyDown": OnDown(ctx); break;
            case "keyUp": OnUp(ctx); break;
            case "propertyInspectorDidAppear": _pi = id; await SendPi(); break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin": await OnPi(ctx, payload ?? new()); break;
        }
    }

    // ---------- pressing ----------

    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(350), HoldTime = TimeSpan.FromMilliseconds(500);

    private void OnDown(Ctx c)
    {
        if (_demo?.Key == c.Id) EndDemo();
        if (c.IsAway) { AwayDown(c); return; }
        c.Pressed = true;
        c.HoldFired = false;
        if (DateTime.UtcNow - c.LastUp > ClickWindow) c.Count = 0;
        c.Count++;
        int seq = ++c.Seq;
        if (c.Count == 1 && Gesture(c, "hold") != "none")
            _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(() =>
            {
                if (c.Seq == seq && c.Pressed) { c.HoldFired = true; Do(c, Gesture(c, "hold")); }
                return Task.CompletedTask;
            }));
    }

    private void OnUp(Ctx c)
    {
        if (c.IsAway) { AwayUp(c); return; }
        c.Pressed = false;
        c.LastUp = DateTime.UtcNow;
        int seq = ++c.Seq;
        if (c.HoldFired) { c.Count = 0; return; }
        if (c.Count >= 2 || Gesture(c, "press2") == "none") { var k = c.Count >= 2 && Gesture(c, "press2") != "none" ? "press2" : "press1"; c.Count = 0; Do(c, Gesture(c, k)); return; }
        _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(() =>
        {
            if (c.Seq == seq && !c.Pressed) { c.Count = 0; Do(c, Gesture(c, "press1")); }
            return Task.CompletedTask;
        }));
    }

    /// <summary>Going away starts at once, and holding on locks the PC as well. Coming back waits until you let go: holding the key while
    /// you are away locks the PC too, and you stay away.</summary>
    private void AwayDown(Ctx c)
    {
        bool holds = c.Settings["lock"] is not JsonValue v || !v.TryGetValue(out bool on) || on;
        c.Pressed = true;
        c.HoldFired = false;
        int seq = ++c.Seq;
        if (c.Left = !holds || !_awayShown) GoAway(c);
        if (holds) _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(() =>
        {
            if (c.Seq == seq && c.Pressed) { c.HoldFired = true; _ = Lock(); }
            return Task.CompletedTask;
        }));
    }

    private void AwayUp(Ctx c)
    {
        bool back = c.Pressed && !c.Left && !c.HoldFired;
        c.Pressed = false;
        c.Seq++;
        if (back) GoAway(c);
    }

    /// <summary>Locks the PC, once everything is off: Discord may need its window for that. It does not wait forever.</summary>
    private async Task Lock()
    {
        for (int i = 0; i < 50 && _awayBusy; i++) await Task.Delay(100);
        Log.Write("lock");
        if (Environment.GetEnvironmentVariable("STAN_SETUP_DIR") is { Length: > 0 }) return; // a test
        if (!LockWorkStation()) Log.Write("lock: error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    /// <summary>Away, or back again. The key changes at once; the other plugins answer in a moment.</summary>
    private void GoAway(Ctx c)
    {
        if (_awayBusy) return;
        _awayBusy = true;
        var settings = (JsonObject)c.Settings.DeepClone();
        var show = !Away.On;
        _ = Task.Run(async () =>
        {
            await WithGate(() => TurnTo(show));
            bool ok = false;
            try { ok = await Away.Toggle(settings); }
            catch (Exception e) { Log.Write("away: " + e); }
            await WithGate(async () =>
            {
                _awayBusy = false;
                await TurnTo(Away.On);
                if (!ok) await Tell(c, false);
                await SendPi();
            });
        });
    }

    /// <summary>All Be Right Back keys go to this state, each in its own way; one that is halfway turns around there.</summary>
    private async Task TurnTo(bool on)
    {
        var old = _turn is { Only: null } ? _turn : null; // an example on one key just ends
        if (old?.To == on) return;
        _turn = null;
        if (old != null || _awayShown != on)
        {
            double from = old == null ? on ? 0 : 1 : Math.Clamp(old.From + (old.To ? 1 : -1) * old.Clock.Elapsed.TotalSeconds / .8, 0, 1);
            _awayShown = on;
            _turn = new(from, on, System.Diagnostics.Stopwatch.StartNew(), Place: old?.Peek);
            _ = Turning(_turn);
        }
        await RenderAway();
    }

    private async Task RenderAway() { foreach (var c in _contexts.Values.Where(c => c.IsAway).ToList()) await Show(c, AwayImage(c)); }

    private string AwayImage(Ctx c)
    {
        var look = LookOf(c);
        if (Peeks(c))
        {
            var mine = _turn is { } now && (now.Only == null || now.Only == c.Id) ? now : null;
            double place = mine?.Peek ?? (_awayShown ? 1 : 0), t = mine?.Clock.Elapsed.TotalSeconds ?? 9;
            if (mine == null && _awayShown) StartPeeking();
            return Motion.AwayKey(Motion.AwayMoves(c.Settings, c.Plain), look, 0, t, g => Peek.Draw(g, look, place, mine?.To ?? true, _peeking?.Elapsed.TotalSeconds ?? 0, Motion.AwayMoves(c.Settings, c.Plain).Contains("roll")));
        }
        if (_turn is { } turn && (turn.Only == null || turn.Only == c.Id) && Motion.AwayMoves(c.Settings, c.Plain) is { Length: > 0 } moves)
        {
            double t = turn.Clock.Elapsed.TotalSeconds, time = Motion.AwayTime(moves), v = Math.Clamp(turn.From + (turn.To ? 1 : -1) * t / time, 0, 1);
            if (t < Math.Max(time, .3)) return Motion.AwayKey(moves, look, v, t + .04);
            return Away.Key(turn.To, look);
        }
        return Away.Key(_awayShown, look);
    }

    private static bool Peeks(Ctx c) => c.IsAway && Motion.AwayMoves(c.Settings, c.Plain).Any(m => m is "peek" or "roll");
    private bool AnyPeeks => _contexts.Values.Any(Peeks);

    private System.Diagnostics.Stopwatch? _peeking;

    /// <summary>The figure around the corner moves now and then, for as long as you are away and see the key.</summary>
    private void StartPeeking()
    {
        if (_peeking != null) return;
        var mine = _peeking = System.Diagnostics.Stopwatch.StartNew();
        _ = Task.Run(async () =>
        {
            for (bool on = true; on;)
            {
                await Task.Delay(Peek.Step);
                await WithGate(async () =>
                {
                    on = _awayShown && _turn == null && AnyPeeks && _ws.State == WebSocketState.Open;
                    if (!on) { if (_peeking == mine) _peeking = null; return; }
                    foreach (var c in _contexts.Values.Where(Peeks).ToList()) await Show(c, AwayImage(c));
                });
            }
        });
    }

    private async Task Turning(Turn turn)
    {
        bool peek = AnyPeeks;
        while (turn.Clock.Elapsed.TotalSeconds < (peek ? Math.Max(Peek.Going, Peek.Coming) + .05 : .85))
        {
            await Task.Delay(peek ? Peek.Step : Motion.Step);
            if (_turn != turn) return;
            await WithGate(() => _turn == turn ? RenderAway() : Task.CompletedTask);
        }
        await WithGate(() => { if (_turn != turn) return Task.CompletedTask; _turn = null; return RenderAway(); });
    }

    private void Do(Ctx c, string what)
    {
        if (what == "none") return;
        // Pressed again while it opens: it goes on, but nothing moves any more.
        if (_busy != null) { if (SetupOf(c)?.Id == _busy) { StopMotion(); _ = WithGate(RenderAll); } return; }
        if (what == "next") { _ = WithGate(() => Next(c)); return; }
        if (SetupOf(c) is not { } setup) { _ = Tell(c, false); return; }
        if (what == "edit") { _ = Task.Run(() => Editor.Open(setup)); return; }
        Start(c, setup, what);
    }

    private void Start(Ctx? c, SavedSetup setup, string what)
    {
        _busy = setup.Id;
        // The knob goes there at once; its light around the keys says that it is still busy.
        if (what == "apply" && !Runner.IsOn(setup) || what == "try") _opening = setup.Id;
        StopMotion();
        var motion = _motion = new Motion(setup, _screens, new Progress(), Runner.IsOn(setup));
        _ = Task.Run(() => Work(c, setup, what, motion));
    }

    private void StopMotion() { _motion?.Dispose(); _motion = null; }
    private void EndDemo() { _demo?.Motion.Dispose(); _demo = null; }

    private static MotionChoice MotionOf(Ctx c) => MotionChoice.Of(c.Settings);

    /// <summary>The animation that this key shows now.</summary>
    private Motion? MotionFor(Ctx c, SavedSetup? s) => s == null || MotionOf(c).Moves == Moves.None ? null
        : _demo is { } demo && demo.Key == c.Id ? demo.Motion : _motion?.Setup == s ? _motion : null;

    /// <summary>The setup of a key. A key that never had one is new and gets the orange style and the new animation; keep in step with choose() in pi.html.</summary>
    private static void Choose(Ctx c, SavedSetup setup)
    {
        if (Str(c, "setup", "").Length == 0)
        {
            if (c.Settings["theme"] == null) c.Settings["theme"] = "orange";
            if (c.Settings["motion"] == null) c.Settings["motion"] = "border+icon";
        }
        c.Settings["setup"] = setup.Id;
    }

    /// <summary>Puts the next setup on this key; nothing opens until you press.</summary>
    private async Task Next(Ctx c)
    {
        if (Store.All.Count == 0) { await Tell(c, false); return; }
        var next = Store.All[(Store.All.FindIndex(s => s.Id == Str(c, "setup", "")) + 1) % Store.All.Count];
        Choose(c, next);
        await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
        await RenderAsync(c);
        await SendPi();
    }

    /// <summary>Runs beside the gate, so keys keep answering while apps start.</summary>
    private async Task Work(Ctx? c, SavedSetup setup, string what, Motion motion)
    {
        using var stop = new CancellationTokenSource();
        var light = Blink(stop.Token);
        var said = new List<string>();
        bool warn = false;
        try
        {
            if (what == "save") said = (await Runner.Save(setup)).Select(p => $"No tabs saved for Chrome {p}: load the extension there").ToList();
            else if (what == "apply" && Runner.IsOn(setup)) await Runner.Undo(setup, motion.Progress);
            else
            {
                var report = await Runner.Apply(setup, what == "windows", motion.Progress);
                said = report.All.ToList();
                warn = report.Problems.Count > 0;
            }
            if (what == "save") warn = said.Count > 0;
        }
        catch (Exception e) { Log.Write("error: " + e); said.Add(e.Message); warn = true; }
        stop.Cancel();
        await light;
        await WithGate(async () =>
        {
            _busy = _opening = null;
            _open = Runner.Open;
            bool moved = c != null && _motion == motion && MotionOf(c).Moves != Moves.None;
            motion.End(!warn, Runner.IsOn(setup));
            _messages[setup.Id] = said.Count > 0 ? $"{(what == "save" ? "Saved" : "Used")} at {DateTime.Now:HH:mm}\n" + string.Join("\n", said) : what == "save" ? $"Saved at {DateTime.Now:HH:mm}" : "";
            await RenderAll();
            if (c == null || moved) { } // its animation says it
            else if (warn) await Tell(c, false); else if (what == "save") await Tell(c, true);
            await SendPi();
        });
        // The last movement: ready, or failed.
        await Play(motion, () => _motion == motion, () => StopMotion());
    }

    private async Task Blink(CancellationToken stop)
    {
        for (int i = 0; !stop.IsCancellationRequested; i++)
        {
            int now = i;
            await WithGate(async () =>
            {
                if (now % 3 == 0) { _step++; await RenderAll(); }
                else foreach (var c in _contexts.Values.ToList()) if (_motion != null && !c.IsAway && (MotionFor(c, SetupOf(c)) == _motion || PlaceOf(c).Joined)) await RenderAsync(c);
            });
            try { await Task.Delay(Motion.Step, stop); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>Pictures until it is over or something else took its place; then the keys are at rest.</summary>
    private async Task Play(Motion motion, Func<bool> mine, Action end)
    {
        bool on = true;
        while (on)
        {
            await Task.Delay(Motion.Step);
            await WithGate(async () =>
            {
                on = mine() && !motion.Over;
                if (!on && mine()) end();
                else if (!on) return;
                foreach (var c in _contexts.Values.ToList())
                    if (!c.IsAway && (MotionOf(c).Moves != Moves.None && SetupOf(c) == motion.Setup || PlaceOf(c).Joined)) await RenderAsync(c);
            });
        }
    }

    /// <summary>Shows on this key how its animation looks; nothing opens.</summary>
    private void Demo(Ctx c)
    {
        if (c.IsAway)
        {
            if (_awayBusy || _turn != null) return;
            bool peek = Peeks(c);
            var there = _turn = new(_awayShown ? 1 : 0, !_awayShown, System.Diagnostics.Stopwatch.StartNew(), c.Id);
            _ = Task.Run(async () =>
            {
                async Task Run(Turn turn, double seconds)
                {
                    while (_turn == turn && turn.Clock.Elapsed.TotalSeconds < seconds) { await WithGate(() => _turn == turn ? RenderAway() : Task.CompletedTask); await Task.Delay(peek ? Peek.Step : Motion.Step); }
                }
                await Run(there, peek ? 5 : 1.6);
                Turn? back = null;
                await WithGate(() => { if (_turn == there) _turn = back = new(there.To ? 1 : 0, !there.To, System.Diagnostics.Stopwatch.StartNew(), c.Id); return Task.CompletedTask; });
                if (back == null) return;
                await Run(back, peek ? Peek.Going : .85);
                await WithGate(() => { if (_turn != back) return Task.CompletedTask; _turn = null; return RenderAway(); });
            });
            return;
        }
        if (_busy != null || SetupOf(c) is not { } setup || MotionOf(c).Moves == Moves.None) return;
        EndDemo();
        var progress = new Progress();
        var windows = setup.Windows.Where(w => w.On).ToList();
        progress.Start(windows.Select(w => ((object)w, Desk.Spot(w.At))));
        bool isOn = Runner.IsOn(setup);
        var motion = new Motion(setup, _screens, progress, isOn);
        _demo = (c.Id, motion);
        bool Mine() => _demo?.Motion == motion;
        _ = Task.Run(async () =>
        {
            const double all = 3;
            for (int done = 0; Mine() && progress.Now < all;)
            {
                while (done < windows.Count && progress.Now > .4 + (all - .8) * (done + 1) / windows.Count) progress.Ready(windows[done++]);
                await WithGate(async () => { if (Mine()) foreach (var k in c.Slot == null ? [c] : _contexts.Values.Where(k => k == c || k.Slot != null && BlockOf(k) == BlockOf(c)).ToList()) await RenderAsync(k); });
                await Task.Delay(Motion.Step);
            }
            await WithGate(() => { if (Mine()) motion.End(true, isOn); return Task.CompletedTask; });
            await Play(motion, Mine, EndDemo);
        });
    }

    private Task Tell(Ctx c, bool ok) => ok ? Task.CompletedTask : SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    // ---------- drawing ----------

    // ---------- one block ----------

    private int _blockSeq;

    private GameVolume.BlockPlace PlaceOf(Ctx c)
    {
        var p = GameVolume.Block.Find(c.Cell, _contexts.Values.Select(k => k.Cell));
        // A switch that is the whole block is one, also when every key was told to have a background of its own: the light goes around all of it.
        return c.Slot is { } s && !p.Top && !p.Bottom && p.Left == (s.Index > 0) && p.Right == (s.Index < s.Count - 1) ? p with { Column = s.Index, Columns = s.Count } : p;
    }

    /// <summary>A key came or went: the keys beside it may be drawn differently. Once, when all keys of a page are there.</summary>
    private void BlocksChanged(Ctx c)
    {
        if (!GameVolume.Block.Wants(c.Settings)) return;
        int seq = ++_blockSeq;
        _ = Task.Delay(60).ContinueWith(_ => WithGate(async () => { if (seq == _blockSeq) await RenderAll(); }));
    }

    private async Task RenderAll() { foreach (var c in _contexts.Values.ToList()) await RenderAsync(c); }

    /// <summary>The first cell of the block a key is in; null when it stands alone.</summary>
    private (string, int, int)? BlockOf(Ctx c) => PlaceOf(c) is { Joined: true } p ? (c.Cell.Device, c.Cell.Column - p.Column, c.Cell.Row - p.Row) : null;

    /// <summary>A key in the same block opens its setup with a moving rim: that goes around the whole block, so over this key too.</summary>
    private (Motion Motion, Look Look)? Around(Ctx c)
    {
        if (BlockOf(c) is not { } block) return null;
        foreach (var o in _contexts.Values)
            if (o != c && !o.IsAway && MotionOf(o).Moves.HasFlag(Moves.Border) && MotionFor(o, SetupOf(o)) is { } motion && BlockOf(o) == block) return (motion, LookOf(o));
        return null;
    }

    private static bool IsSlot(Ctx c) => !c.IsAway && c.Cell.Row >= 0 && GameVolume.Slots.Wants(c.Settings) && LookOf(c).Style == "border";

    private GameVolume.Slot? SlotOf(Ctx c)
    {
        if (!IsSlot(c)) return null;
        var slot = _slots.Of(c.Id, c.Cell, _contexts.Values.Where(IsSlot).Select(k => (k.Cell, Str(k, "setup", ""))), Environment.TickCount64 - c.Born < 150, _demo is { } demo && _contexts.TryGetValue(demo.Key, out var shown) ? SetupOf(shown)?.Id : _opening ?? _open, out bool moves);
        if (moves && !_sliding)
        {
            _sliding = true;
            _ = Task.Delay(45).ContinueWith(_ => WithGate(async () => { _sliding = false; foreach (var k in _contexts.Values.Where(IsSlot).ToList()) await RenderAsync(k); }));
        }
        return slot;
    }

    private async Task RenderAsync(Ctx c)
    {
        if (c.IsAway) { await Show(c, AwayImage(c)); return; }
        var look = LookOf(c) with { Slot = c.Slot = SlotOf(c) };
        var s = SetupOf(c);
        var choice = MotionOf(c);
        // With "off", or once you stopped the animation, the picture stands still.
        int step = s == null || s.Id != _busy ? -1 : choice.Off ? -1 : choice.Moves != Moves.None ? 1 : _step;
        string image;
        using (GameVolume.Block.Use(PlaceOf(c)))
            image = MotionFor(c, s) is { } motion ? motion.Key(choice.Moves, Str(c, "style", "icon"), look)
            : Around(c) is { } near ? near.Motion.Beside(s, Str(c, "style", "icon"), s != null && Runner.IsOn(s), look, near.Look)
            : Art.Key(s, _screens, Str(c, "style", "icon"), s != null && Runner.IsOn(s), step, look);
        await Show(c, image);
    }

    private async Task Show(Ctx c, string image)
    {
        if (image == c.Image) return;
        c.Image = image;
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    // ---------- settings panel ----------

    private async Task OnPi(Ctx c, JsonObject p)
    {
        if ((string?)p["cmd"] == "demo") { Demo(c); return; }
        if (c.IsAway) { await SendPi(); return; }
        var setup = SetupOf(c);
        string S(string k) => p[k] is JsonValue v && v.TryGetValue<string>(out var x) ? x : "";
        var cmd = S("cmd");
        // While a setup is being put back, its windows are read: no changes then.
        if (_busy != null && cmd != "status") { await SendPi(); return; }
        switch (cmd)
        {
            case "new":
                setup = new SavedSetup { Name = $"Setup {Store.All.Count + 1}", Color = Colors[Store.All.Count % Colors.Length] };
                Store.All.Add(setup);
                Choose(c, setup);
                await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
                Do(c, "save");
                break;
            case "pick":
                // A setup of windows you choose yourself: one app, or a few.
                setup = Editor.Create();
                Store.Save();
                Choose(c, setup);
                await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
                Do(c, "edit");
                break;
            case "layout": Do(c, "edit"); break;
            case "add" when setup != null && Desk.Windows().FirstOrDefault(w => w.H.ToString() == S("h")) is { } add:
                var without = await Runner.Add(setup, add);
                Store.Save();
                _messages[setup.Id] = string.Join("\n", without.Select(p => $"No tabs saved for Chrome {p}: load the extension there"));
                break;
            case "browse" when setup != null:
                // Not on this turn: the keys keep working while you choose.
                var folders = (bool?)p["folders"] ?? false;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var chosen = await Files.Make(await Files.Browse(folders), setup);
                        if (chosen.Count == 0) return;
                        while (_busy != null) await Task.Delay(200);
                        await WithGate(async () =>
                        {
                            if (Store.Find(setup.Id) != setup) return; // deleted meanwhile
                            setup.Windows.InsertRange(0, chosen);
                            Prefs.Apply(setup);
                            Runner.Forget(setup);
                            Store.Save();
                            await RenderAll();
                            await SendPi();
                        });
                    }
                    catch (Exception e) { Log.Write("browse: " + e); }
                });
                return;
            case "save": Do(c, "save"); break;
            case "delete" when setup != null:
                Store.All.Remove(setup);
                Store.Save();
                break;
            case "edit" when setup != null:
                if (S("name").Trim() is { Length: > 0 } name) setup.Name = name;
                if (System.Text.RegularExpressions.Regex.IsMatch(S("color"), "^#[0-9A-Fa-f]{6}$")) setup.Color = S("color");
                if (S("others") is "leave" or "room" or "minimize") setup.Others = S("others");
                if (p["start"] is { } start) setup.Start = (bool)start;
                if (p["back"] is { } back) { setup.Back = (bool)back; Runner.Forget(setup); }
                if (p["icon"] != null) setup.Icon = S("icon");
                if (p["profile"] != null) Prefs.Choose(setup, S("profile"));
                Prefs.Apply(setup);
                if (p["lights"] != null) setup.Devices.Lights = S("lights");
                if (p["room"] != null) setup.Devices.Room = S("room");
                if (p["sound"] != null) setup.Devices.Sound = S("sound");
                if (p["monitor"] != null) { setup.Devices.Monitor = S("monitor"); setup.Devices.Input = (int?)p["input"] ?? 0; }
                Store.Save();
                break;
            case "window" when setup?.Windows.FirstOrDefault(w => w.Id == S("id")) is { } w:
                if (S("with") is "folder" or "code" && w.Kind is "folder" or "code" && S("with") != w.Kind)
                {
                    if (S("with") == "code" && Code.Exe() == null) _messages[setup.Id] = Code.Missing;
                    else setup.Windows[setup.Windows.IndexOf(w)] = Code.With(w, S("with"));
                }
                if (p["on"] is { } on) w.On = (bool)on;
                if (p["remove"] != null) setup.Windows.Remove(w);
                if (S("addTab") is { Length: > 0 } page && Chrome.PageOf(page) is { } tab) w.Tabs.Add(tab);
                if (p["part"] != null) w.Spot = Desk.PlaceFor(S("monitor"), S("part"), w.Spot?.Area, (bool?)p["min"] ?? w.At.State == "min");
                Runner.Forget(setup);
                if ((int?)p["removeTab"] is { } t && t >= 0 && t < w.Tabs.Count) w.Tabs.RemoveAt(t);
                Store.Save();
                break;
            case "folder":
                Chrome.Sync();
                Desk.Run("explorer.exe", new[] { Chrome.Folder });
                break;
        }
        await RenderAll();
        await SendPi();
    }

    /// <summary>The windows that are open, to add to a setup.</summary>
    private static JsonArray OpenList() => new(Desk.Windows().Select(w =>
    {
        var s = Desk.Save(w);
        Limits.Read(w.H, Limits.Key(s));
        return (JsonNode)new JsonObject { ["h"] = w.H.ToString(), ["name"] = s.Name, ["title"] = w.Title };
    }).ToArray());

    public static readonly string[] Colors = { "#4C8DFF", "#A66BFF", "#2FC27A", "#FF8A3D", "#FF5C7A", "#25BFD0" };

    private async Task SendPi()
    {
        if (_pi == null || !_contexts.TryGetValue(_pi, out var c)) return;
        var context = _pi;
        if (c.IsAway)
        {
            _ = Task.Run(async () =>
            {
                var (here, obs) = await Away.Here();
                await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = context,
                    ["payload"] = new JsonObject { ["here"] = here, ["obs"] = obs, ["message"] = Away.Message } });
            });
            return;
        }
        var setup = SetupOf(c);
        JsonObject? Show(SavedSetup? s) => s == null ? null : new JsonObject
        {
            ["id"] = s.Id, ["name"] = s.Name, ["color"] = s.Color, ["start"] = s.Start, ["others"] = s.Others,
            ["pick"] = s.Pick, ["back"] = s.Back, ["profile"] = s.Profile, ["autoProfile"] = Prefs.Of(s), ["icon"] = s.Icon, ["auto"] = Icons.Of(s),
            ["lights"] = s.Devices.Lights, ["room"] = s.Devices.Room, ["sound"] = s.Devices.Sound, ["monitor"] = s.Devices.Monitor, ["input"] = s.Devices.Input,
            ["windows"] = new JsonArray(s.Windows.Select(w => (JsonNode)new JsonObject
            {
                ["id"] = w.Id, ["on"] = w.On, ["kind"] = w.Kind, ["name"] = w.Name, ["title"] = w.Kind is "folder" or "code" ? w.Folder : w.File ?? w.Title, ["screen"] = w.Place.MonitorName, ["screenId"] = w.Place.Monitor, ["state"] = w.Place.State, ["profile"] = w.Profile, ["logo"] = Icons.LogoUrl(w),
                ["spot"] = w.Spot?.Monitor ?? "", ["spotName"] = w.Spot?.MonitorName ?? "", ["part"] = w.Spot?.Part ?? "", ["min"] = w.At.State == "min", ["fit"] = Desk.Fits(w).Text, ["small"] = new JsonArray(Desk.Fits(w).TooSmall.Select(x => (JsonNode)x).ToArray()),
                ["tabs"] = new JsonArray(w.Tabs.Select(t => (JsonNode)new JsonObject { ["title"] = t.Title, ["url"] = t.Url }).ToArray()),
            }).ToArray()),
        };
        var used = Desk.Windows().Where(w => w.Kind == "chrome").Select(w => w.Profile).Concat(Store.All.SelectMany(s => s.Windows).Where(w => w.Kind == "chrome").Select(w => w.Profile)).ToHashSet();
        var payload = new JsonObject
        {
            ["setups"] = new JsonArray(Store.All.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name }).ToArray()),
            ["open"] = OpenList(), ["setup"] = Show(setup), ["busy"] = _busy != null,
            ["monitors"] = new JsonArray(WindowPlacement.Monitors().Select(m => (JsonNode)new JsonObject { ["id"] = m.Id, ["name"] = m.Label }).ToArray()), ["message"] = setup == null ? "" : _messages.GetValueOrDefault(setup.Id, ""),
            ["allProfiles"] = new JsonArray(Chrome.Labels().Select(p => (JsonNode)new JsonArray(p.Key, p.Value)).ToArray()),
            ["profiles"] = new JsonArray(used.Order().Select(p => (JsonNode)new JsonObject
                { ["name"] = Chrome.Profiles().GetValueOrDefault(p) ?? p, ["folder"] = p, ["connected"] = Chrome.Connected(p), ["old"] = Chrome.Outdated(p) }).ToArray()),
        };
        await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = context, ["payload"] = payload });
        // The other plugins may need a moment to answer: their choices follow.
        _ = Task.Run(async () =>
        {
            var hue = Remote.Ask("hue", new JsonObject { ["cmd"] = "list" }, 6);
            var monitor = Remote.Ask("monitor", new JsonObject { ["cmd"] = "list" }, 6);
            var sound = Remote.Ask("scarlett", new JsonObject { ["cmd"] = "list" }, 6);
            await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = context,
                ["payload"] = new JsonObject { ["devices"] = new JsonObject { ["hue"] = await hue, ["monitor"] = await monitor, ["sound"] = await sound } } });
        });
    }
}
