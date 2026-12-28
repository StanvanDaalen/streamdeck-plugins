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
    public string? Image;
    public bool Pressed, HoldFired;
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
    private bool _awayBusy;
    private int _step;
    /// <summary>What the last save or press of each setup had to say, for the panel. Stays until the next one.</summary>
    private readonly Dictionary<string, string> _messages = new();

    public async Task RunAsync()
    {
        Away.Load();
        Chrome.Sync();
        _screens = Art.Screens();
        Chrome.Changed += () => _ = WithGate(SendPi);
        _ = Chrome.Serve();
        Editor.Gate = WithGate;
        Editor.Busy = () => _busy != null;
        Editor.Message = s => _messages.GetValueOrDefault(s.Id, "");
        Editor.Changed = async () => { await RenderAll(); await SendPi(); };
        Editor.Try = s => { _busy = s.Id; _ = Task.Run(() => Work(null, s, "try")); };
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = register, ["uuid"] = uuid });
        _ = WatchScreens();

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
            await RenderAsync(c);
            return;
        }
        if (ev == "willDisappear") { _contexts.Remove(id); return; }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                await RenderAsync(ctx);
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
        if (c.IsAway) { GoAway(c); return; }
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
        if (c.IsAway) return;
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

    /// <summary>Away, or back again. The key changes at once; the other plugins answer in a moment.</summary>
    private void GoAway(Ctx c)
    {
        if (_awayBusy) return;
        _awayBusy = true;
        var settings = (JsonObject)c.Settings.DeepClone();
        var show = !Away.On;
        _ = Task.Run(async () =>
        {
            await WithGate(() => RenderAway(show));
            bool ok = false;
            try { ok = await Away.Toggle(settings); }
            catch (Exception e) { Log.Write("away: " + e); }
            await WithGate(async () =>
            {
                _awayBusy = false;
                await RenderAway(Away.On);
                if (!ok) await Tell(c, false);
                await SendPi();
            });
        });
    }

    private async Task RenderAway(bool on) { foreach (var c in _contexts.Values.Where(c => c.IsAway).ToList()) await Show(c, Away.Key(on, LookOf(c))); }

    private void Do(Ctx c, string what)
    {
        if (what == "none" || _busy != null) return;
        if (what == "next") { _ = WithGate(() => Next(c)); return; }
        if (SetupOf(c) is not { } setup) { _ = Tell(c, false); return; }
        if (what == "edit") { _ = Task.Run(() => Editor.Open(setup)); return; }
        _busy = setup.Id;
        _ = Task.Run(() => Work(c, setup, what));
    }

    /// <summary>The setup of a key. A key that never had one is new and gets the orange style; keep in step with choose() in pi.html.</summary>
    private static void Choose(Ctx c, SavedSetup setup)
    {
        if (Str(c, "setup", "").Length == 0 && c.Settings["theme"] == null) c.Settings["theme"] = "orange";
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
    private async Task Work(Ctx? c, SavedSetup setup, string what)
    {
        using var stop = new CancellationTokenSource();
        var light = Blink(stop.Token);
        var said = new List<string>();
        bool warn = false;
        try
        {
            if (what == "save") said = (await Runner.Save(setup)).Select(p => $"No tabs saved for Chrome {p}: load the extension there").ToList();
            else if (what == "apply" && Runner.IsOn(setup)) await Runner.Undo(setup);
            else
            {
                var report = await Runner.Apply(setup, what == "windows");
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
            _busy = null;
            _messages[setup.Id] = said.Count > 0 ? $"{(what == "save" ? "Saved" : "Used")} at {DateTime.Now:HH:mm}\n" + string.Join("\n", said) : what == "save" ? $"Saved at {DateTime.Now:HH:mm}" : "";
            await RenderAll();
            if (c == null) { } else if (warn) await Tell(c, false); else if (what == "save") await Tell(c, true);
            await SendPi();
        });
    }

    private async Task Blink(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await WithGate(async () => { _step++; await RenderAll(); });
            try { await Task.Delay(300, stop); } catch (OperationCanceledException) { }
        }
    }

    private Task Tell(Ctx c, bool ok) => SendAsync(new JsonObject { ["event"] = ok ? "showOk" : "showAlert", ["context"] = c.Id });

    // ---------- drawing ----------

    private async Task RenderAll() { foreach (var c in _contexts.Values.ToList()) await RenderAsync(c); }

    private async Task RenderAsync(Ctx c)
    {
        if (c.IsAway) { if (!_awayBusy || c.Image == null) await Show(c, Away.Key(Away.On, LookOf(c))); return; }
        var s = SetupOf(c);
        var image = Art.Key(s, _screens, Str(c, "style", "icon"), s != null && Runner.IsOn(s), s != null && s.Id == _busy ? _step : -1, LookOf(c));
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
                if (p["on"] is { } on) w.On = (bool)on;
                if (p["remove"] != null) setup.Windows.Remove(w);
                if (S("addTab") is { Length: > 0 } page && Chrome.PageOf(page) is { } tab) w.Tabs.Add(tab);
                if (p["part"] != null) w.Spot = Desk.PlaceFor(S("monitor"), S("part"), w.Spot?.Area);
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
            _ = Task.Run(async () => await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = context,
                ["payload"] = new JsonObject { ["here"] = await Away.Here(), ["message"] = Away.Message } }));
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
                ["id"] = w.Id, ["on"] = w.On, ["kind"] = w.Kind, ["name"] = w.Name, ["title"] = w.Kind == "folder" ? w.Folder : w.Title, ["screen"] = w.Place.MonitorName, ["screenId"] = w.Place.Monitor, ["state"] = w.Place.State, ["profile"] = w.Profile, ["logo"] = Icons.LogoUrl(w),
                ["spot"] = w.Spot?.Monitor ?? "", ["spotName"] = w.Spot?.MonitorName ?? "", ["part"] = w.Spot?.Part ?? "", ["fit"] = Desk.Fits(w).Text, ["small"] = new JsonArray(Desk.Fits(w).TooSmall.Select(x => (JsonNode)x).ToArray()),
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
