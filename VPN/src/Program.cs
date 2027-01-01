using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace VpnControl;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder; Chrome, started by us, would keep it locked. Work from the user folder.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (Arg("--assets") is { } dir) { Art.WriteAssets(dir); return 0; }
        if (args.Contains("--background")) { await Engine.Run(); return 0; }
        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try
        {
            if (await Engine.Connect(int.Parse(port), uuid, register)) return 0;
            // Without the engine as before: the VPN then works for as long as Stream Deck is open.
            var plugin = new Plugin();
            plugin.Start();
            await plugin.WithDeck(int.Parse(port), uuid, register, CancellationToken.None);
        }
        catch (Exception e) { Store.Log("fatal: " + e); return 1; }
        return 0;
    }
}

internal sealed class Ctx
{
    public required string Id { get; init; }
    public bool Dial;
    /// <summary>"dial", "key", "pause" or "site".</summary>
    public string Kind = "key";
    /// <summary>A Pause key: what goes on now, or went wrong, was asked with this key.</summary>
    public bool Asked;
    public string Device = "";
    public JsonObject Settings = new();
    public string? Sent, Layout;
    /// <summary>The dial: the country it stands on, and until when; then back to the one in use.</summary>
    public string? At;
    public DateTime AtUntil;
    /// <summary>The country at the left of the row.</summary>
    public int First;
    public bool Down;
    public CancellationTokenSource? Hold;
    public readonly DialStack.DoubleTap Taps = new();
    /// <summary>A key with a double click: the first click, that waits for a second one.</summary>
    public CancellationTokenSource? Clicked;
}

/// <summary>NordVPN for Chrome on a key or dial. The extension does the work; this chooses the server and shows the state.</summary>
internal sealed partial class Plugin
{
    /// <summary>To Stream Deck; null while that is closed.</summary>
    private volatile ClientWebSocket? _ws;
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1), _deck = new(1, 1);
    private readonly Dictionary<string, Ctx> _all = new();
    private DialStack.StackLink? _stack;
    private string? _pi, _busy, _error, _errorAt;
    private DateTime _errorUntil, _resumeAt;
    private int _resumeTries;

    /// <summary>Everything that works without Stream Deck.</summary>
    public void Start()
    {
        Store.ReadOldTap(Chrome.FolderVersion());
        Chrome.Sync();
        Login.Load();
        PanelArt.Log = Store.Log;
        DialSize.Logger = Store.Log;
        Login.Changed += () => _ = WithGate(async () => { await RenderAll(); await SendPi(); });
        Chrome.Changed += () => _ = WithGate(async () => { await Resume(); await RenderAll(); await SendPi(); });
        Chrome.SwitchedOff += () => _ = WithGate(async () => { (Relay.Server, Store.On, Store.Pause) = (null, "", null); await RenderAll(); });
        Chrome.Asked += (ask, answer) => _ = Task.Run(() => FromMenu(ask, answer));
        _ = Relay.Serve();
        Nord.FlagLoaded += () => _ = WithGate(RenderAll);
        _ = Chrome.Serve();
        _ = StanVpnLink.VpnLink.Serve(Answer, Store.Log);
        _ = Nord.LoadCountries().ContinueWith(_ => WithGate(async () => { await RenderAll(); await SendPi(); }));
        _host = new("com.stan.vpn", SendAsync, Store.Log);
        _ = _host.RunAsync();
        // As a dial in a Hold Dial Stack. Without this the stack starts a second copy, which Chrome can't connect to.
        _stack = new("com.stan.vpn", m => WithGate(() => HandleAsync(m)), Store.Log);
        _ = _stack.RunAsync();
        _ = Tick();
    }

    /// <summary>Chrome back to its normal connection, before this stops for good.</summary>
    public async Task Leave()
    {
        if (Chrome.State is { On: true }) await Chrome.Tell(() => new JsonObject { ["cmd"] = "off" });
    }

    /// <summary>The keys and dials, until Stream Deck closes. One Stream Deck at a time.</summary>
    public async Task WithDeck(int port, string uuid, string register, CancellationToken stop)
    {
        await _deck.WaitAsync(stop);
        try
        {
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), stop);
            _ws = ws;
            GameVolume.LastPicture.NewDeck();
            await SendAsync(new JsonObject { ["event"] = register, ["uuid"] = uuid });
            await Listen(ws, stop);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException) { } // closed
        finally
        {
            _ws = null;
            await WithGate(async () =>
            {
                ClosePicker();
                _pi = null;
                // Those in a Hold Dial Stack come and go with that plugin.
                foreach (var id in _all.Keys.Where(x => !DialStack.StackLink.Stacked(x)).ToList())
                {
                    var gone = new JsonObject { ["event"] = "willDisappear", ["context"] = id };
                    GameVolume.Block.Heard(gone); // this process stays: its keys would be there twice
                    _host?.Take(gone);
                    await HandleAsync(gone);
                }
            });
            _deck.Release();
        }
    }

    private async Task Listen(ClientWebSocket ws, CancellationToken stop)
    {
        var buffer = new byte[1 << 16];
        using var ms = new MemoryStream();
        while (ws.State == WebSocketState.Open)
        {
            ms.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buffer, stop);
                if (r.MessageType == WebSocketMessageType.Close) return;
                ms.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);
            var m = JsonNode.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length))!.AsObject();
            await GameVolume.Block.Heard(m, SendAsync);
            if (_host!.Take(m)) continue;
            await WithGate(() => HandleAsync(m));
        }
    }

    private async Task Tick() { while (true) { await Task.Delay(1000); await WithGate(async () => { await Resume(); await RenderAll(); if (_all.Values.Any(c => c.Kind == "site")) LookAtSite(); }); } } // an error or a turned dial goes back

    private async Task WithGate(Func<Task> f)
    {
        await _gate.WaitAsync();
        try { await f(); }
        catch (Exception e) { Store.Log("error: " + e); }
        finally { _gate.Release(); }
    }

    private async Task SendAsync(JsonObject msg)
    {
        if (_stack?.Route(msg) == true || _host?.Holds(msg) == true) return;
        if (GameVolume.Block.Inks(msg)) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws is { State: WebSocketState.Open } ws) await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException) { } // Stream Deck was closed
        finally { _sendLock.Release(); }
    }

    // ---------- settings; keep the defaults in step with DEFAULTS in pi.html ----------

    private static readonly string[] Usual = { "NL", "BE", "DE", "GB", "US", "FR", "ES", "IT", "CH", "SE", "CA", "JP" };

    private static string Str(Ctx c, string key) => c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s
        : key switch { "click" => "toggle", "hold" => c.Dial || Picks(c) ? "off" : "new", "tap" => Store.OldTap.Length > 0 ? Store.OldTap : Str(c, "click"), "tap2" or "click2" => "none", "two" => "NL", "minutes" => "15", "showName" => "on", "look" => "player", PanelArt.RingKey => "app", _ => "" };

    private static Style StyleOf(Ctx c) => Style.Of(Str(c, "look"), Str(c, "color"));

    private static List<Country> ListFor(Ctx c, string[]? usual = null)
    {
        var codes = (c.Settings["countries"] as JsonArray)?.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").Where(x => x.Length == 2).ToArray() is { Length: > 0 } own ? own : usual ?? Usual;
        // Your own list, in your order. The country Chrome is on now is there too, so you can always see and turn it off.
        var now = Chrome.State is { On: true, Country.Length: 2 } s ? new[] { s.Country } : [];
        return codes.Concat(now).Distinct().Select(Nord.Find).ToList();
    }

    private static string CountryOf(Ctx c) => c.Dial ? c.At != null && DateTime.UtcNow < c.AtUntil ? c.At : ListFor(c) is var list && list.Any(x => x.Code == Store.Last) ? Store.Last : list[0].Code
        : Str(c, "country") is { Length: 2 } own ? own
        // The one used last can be the second country of this key; then a click is for the one before it.
        : Str(c, "click2") == "two" && Store.Last == Str(c, "two") ? Store.Recent.FirstOrDefault(x => x != Store.Last) ?? Store.Last : Store.Last;

    /// <summary>The country a key shows: the second one while that is on, or busy.</summary>
    private string ShownOf(Ctx c) => c.Kind == "key" && Str(c, "click2") == "two" && Str(c, "two") is { Length: 2 } two && StateOf(two).Look != Look.Off && Login.Ready ? two : CountryOf(c);

    private static int MinutesOf(Ctx c) => int.TryParse(Str(c, "minutes"), out var n) && n is >= 1 and <= 1440 ? n : 15;

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var id = (string?)m["context"];
        var payload = m["payload"] as JsonObject;
        if (id == null) return;
        if (ev == "willAppear")
        {
            var added = _all[id] = new Ctx { Id = id, Dial = (string?)m["action"] == "com.stan.vpn.dial", Kind = ((string?)m["action"] ?? "").Split('.')[^1], Device = (string?)m["device"] ?? "", Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            if (added.Dial)
            {
                if (added.Settings.Count == 0) added.Settings["tap"] = "pick"; // a new dial; one from before has its id by now
                if (DialSize.EnsureId(added.Settings)) await SaveSettings(added);
            }
            await Render(added);
            if (added.Kind == "site") LookAtSite();
            return;
        }
        if (!_all.TryGetValue(id, out var c)) return;
        switch (ev)
        {
            case "willDisappear": c.Hold?.Cancel(); c.Clicked?.Cancel(); c.Taps.Cancel(); _all.Remove(id); break;
            case "didReceiveSettings": c.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(); if (c.Dial && DialSize.EnsureId(c.Settings)) await SaveSettings(c); c.Sent = null; await Render(c); await SendPi(); break;
            case "dialRotate":
                var list = ListFor(c);
                int at = Math.Max(0, list.FindIndex(x => x.Code == CountryOf(c)));
                c.At = list[Math.Clamp(at + ((int?)payload?["ticks"] ?? 0), 0, list.Count - 1)].Code;
                c.AtUntil = DateTime.UtcNow.AddSeconds(15);
                await Render(c);
                break;
            case "keyDown" when c.Kind == "pause": await Pause(c); break;
            case "keyDown" when c.Kind == "site": _ = Task.Run(() => SwitchSite(c)); break;
            case "keyDown" when c.Clicked is { } first: first.Cancel(); c.Clicked = null; await Do(c, Str(c, "click2")); break; // at the press: how long you hold it does not matter
            case "dialDown" or "keyDown": Press(c); break;
            case "dialUp" or "keyUp":
                c.Hold?.Cancel();
                if (!c.Down) break;
                c.Down = false;
                var once = Picks(c) ? "pick" : Str(c, "click");
                // Only a key with something on a double click waits for the second one.
                if (c.Dial || Str(c, "click2") == "none") await Do(c, once);
                else Wait(c, once);
                break;
            case "stackCancel": // in a Hold Dial Stack: this press became the hold that goes to the next dial
                c.Hold?.Cancel();
                c.Down = false;
                break;
            case "touchTap":
                if ((bool?)payload?["hold"] == true) { c.Taps.Cancel(); await Do(c, Str(c, "hold")); }
                else await c.Taps.Tap(() => Do(c, Str(c, "tap")), Str(c, "tap2") == "none" ? null : () => Do(c, Str(c, "tap2")), WithGate);
                break;
            case "propertyInspectorDidAppear": _pi = id; await SendPi(); break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin":
                switch (payload is null ? null : (string?)payload["cmd"])
                {
                    case "autoOff": Store.AutoOff = (string?)payload!["value"] == "on"; await SendPi(); break;
                    case "folder": Chrome.Sync(); Process.Start("explorer.exe", $"\"{Chrome.Folder}\""); break;
                    case "login": Login.Start(); break;
                    case "use" when payload is not null && (string?)payload["text"] is { Length: > 0 } text: _ = Task.Run(() => Login.Use(text)); break;
                    case "logout":
                        Login.Forget();
                        Store.Pause = null;
                        if (Chrome.State is { On: true } && _busy == null) { _busy = "off"; _ = Task.Run(() => Work("", true)); }
                        break;
                    default: await SendPi(); break;
                }
                break;
        }
    }

    private Task SaveSettings(Ctx c) => SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });

    private void Press(Ctx c)
    {
        c.Down = true;
        c.Hold?.Cancel();
        if (DialStack.StackLink.Stacked(c.Id)) return; // there a hold goes to the next dial
        var timer = c.Hold = new CancellationTokenSource();
        _ = Task.Delay(600, timer.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : WithGate(async () =>
        {
            if (!c.Down || timer.IsCancellationRequested) return;
            c.Down = false;
            await Do(c, Str(c, "hold"));
        }));
    }

    /// <summary>A click on a key that also has a double click.</summary>
    private void Wait(Ctx c, string once)
    {
        var first = c.Clicked = new CancellationTokenSource();
        _ = Task.Delay(DialStack.DoubleTap.Window, first.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : WithGate(async () =>
        {
            if (first.IsCancellationRequested) return;
            c.Clicked = null;
            await Do(c, once);
        }));
    }

    private async Task Do(Ctx c, string what)
    {
        if (what == "pick")
        {
            if (_picker?.Device == c.Device) { ClosePicker(); await RenderAll(); return; }
            if (await OpenPicker(c.Device, c)) return;
            if (!c.Dial) { await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id }); return; } // no dials here
            what = Str(c, "click");
        }
        if (what == "none" || _busy != null) return;
        var code = what == "two" ? Str(c, "two") : CountryOf(c);
        if (what is "new" or "off" && !c.Dial) code = ShownOf(c); // the flag you see
        bool here = Chrome.State is { On: true } s && s.Country == code;
        bool off = what == "off" || what is "toggle" or "two" && here;
        await Go(code, off, what == "new");
    }

    /// <summary>Inside the gate. Connects or disconnects, unless it is already doing that.</summary>
    private async Task Go(string code, bool off, bool other = false, TimeSpan? pause = null)
    {
        if (_busy != null) return;
        if (!off && !Login.Ready) { if (!Login.Waiting) Login.Start(); await RenderAll(); return; }
        Store.Auto = ""; // your own choice from here on
        Store.Pause = pause is { } time ? (code, DateTimeOffset.UtcNow + time, (int)time.TotalMinutes) : null;
        if (off && Chrome.State is not { On: true }) { Store.On = ""; await RenderAll(); return; } // also no longer tries to come back on
        _busy = off ? "off" : code;
        _error = null;
        await RenderAll();
        _ = Task.Run(() => Work(code, off, other)); // beside the gate: keys and dials keep answering
    }

    // ---------- the Pause key and the Site key ----------

    /// <summary>Off for a while; the same key again: on now. Another length while it is paused: that long from now.</summary>
    private async Task Pause(Ctx c)
    {
        if (_busy != null) return;
        int minutes = MinutesOf(c);
        var on = Chrome.State is { On: true, Country.Length: 2 } s ? s.Country : null;
        if (on == null && Store.Pause is { } p && p.Minutes == minutes)
        {
            c.Asked = true;
            (Store.On, _resumeAt, _resumeTries) = (p.Code, default, 0); // when connecting fails it tries again, as at the end of a pause
            await Go(p.Code, false);
        }
        else if ((on ?? Store.Pause?.Code) is { } code) { c.Asked = true; await Go(code, true, pause: TimeSpan.FromMinutes(minutes)); }
        else await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id }); // nothing to pause
    }

    /// <summary>Beside the gate: Chrome can take a moment to answer.</summary>
    private void LookAtSite() => _ = Task.Run(async () => { if (FrontSite.Look()) await WithGate(RenderAll); });

    /// <summary>The site in front without VPN, or with it again.</summary>
    private async Task SwitchSite(Ctx c)
    {
        FrontSite.Look(); // it can be another tab since the last look
        var host = FrontSite.Host;
        string? error = "No site";
        if (host.Length > 0 && Chrome.State is { Direct: not null } s)
        {
            bool through = s.Skips(host);
            error = await Chrome.Tell(() => new JsonObject { ["cmd"] = "direct", ["host"] = host, ["through"] = through });
        }
        if (error != null) await SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });
        await WithGate(RenderAll);
    }

    private string DrawPause(Ctx c)
    {
        int minutes = MinutesOf(c);
        bool failed = _error != null && DateTime.UtcNow < _errorUntil, on = Chrome.State is { On: true };
        var look = !c.Asked ? Look.Off : _busy != null ? Look.Busy : failed ? Look.Error : Look.Off;
        if (look == Look.Off) c.Asked = false;
        var left = Store.Pause is { } p && p.Minutes == minutes && !on ? p.Until - DateTimeOffset.UtcNow : (TimeSpan?)null;
        int more = left is { } time ? Math.Clamp((int)Math.Ceiling(time.TotalMinutes), 1, minutes) : 0;
        var text = look == Look.Error ? _error! : more > 0 ? more + " min left" : minutes % 60 == 0 ? minutes == 60 ? "1 hour" : minutes / 60 + " hours" : minutes + " min";
        return Art.PauseKey(look, KeyStyle(c), more / (float)minutes, on || Store.Pause != null, text);
    }

    private string DrawSite(Ctx c)
    {
        var s = Chrome.State;
        var host = FrontSite.Host;
        var problem = s == null ? "Chrome closed" : s.Direct == null ? "Restart Chrome" : host.Length == 0 ? "No site" : null;
        return Art.SiteKey(KeyStyle(c), problem ?? host, problem != null, problem == null && s!.Skips(host), s is { On: true });
    }

    /// <summary>These keys are new since 1.10, so there is no look from before: without a choice they have a border.</summary>
    private static Style KeyStyle(Ctx c) => StyleOf(c) is { Chosen: true } own ? own : Style.Of("border", "");

    // ---------- the menu in Chrome ----------

    private async Task FromMenu(JsonObject ask, Func<JsonObject, Task> answer)
    {
        try
        {
            var code = (string?)ask["country"] ?? "";
            switch ((string?)ask["cmd"])
            {
                case "open":
                    await answer(new JsonObject { ["countries"] = new JsonArray(Nord.Countries.Select(x => (JsonNode)new JsonObject { ["code"] = x.Code, ["name"] = x.Name }).ToArray()) });
                    await WithGate(RenderAll);
                    break;
                case "flag":
                    if (await Nord.LoadFlag(code) == null) break;
                    string? png = null;
                    await WithGate(() => { png = Art.SmallFlag(code); return Task.CompletedTask; }); // one at a time: a picture cannot be drawn twice at once
                    if (png != null) await answer(new JsonObject { ["flag"] = code, ["png"] = png });
                    break;
                case "on" when Nord.Find(code).Id != 0: await WithGate(() => Go(code, false, (bool?)ask["other"] == true)); break;
                case "off": await WithGate(() => Go("", true)); break;
                case "pause" when (int?)ask["minutes"] is >= 1 and <= 1440:
                    var minutes = (int)ask["minutes"]!;
                    await WithGate(() => Chrome.State is { On: true, Country.Length: 2 } s ? Go(s.Country, true, pause: TimeSpan.FromMinutes(minutes))
                        : Store.Pause is { } p ? Go(p.Code, true, pause: TimeSpan.FromMinutes(minutes)) : Task.CompletedTask);
                    break;
                case "login": await WithGate(async () => { if (!Login.Ready && !Login.Waiting) Login.Start(); await RenderAll(); }); break;
            }
        }
        catch (Exception e) { Store.Log("menu: " + e); }
    }

    private void ShowMenu()
    {
        if (!Chrome.Watched) return;
        Chrome.Show(new JsonObject
        {
            ["last"] = Store.Last, ["recent"] = new JsonArray(Store.Recent.Select(x => (JsonNode)x).ToArray()), ["busy"] = _busy ?? "", ["error"] = _error != null && DateTime.UtcNow < _errorUntil ? _error : "",
            ["server"] = (Relay.Server ?? "").Split('.')[0], ["login"] = Login.Ready, ["waiting"] = Login.Waiting, ["text"] = Login.Text,
            ["paused"] = Store.Pause?.Code ?? "", ["until"] = Store.Pause?.Until.ToUnixTimeMilliseconds() ?? 0,
        });
    }

    // ---------- questions of Volume & Launcher ----------

    private async Task<JsonObject> Answer(JsonObject ask)
    {
        if ((string?)ask["use"] is { } code) return new JsonObject { ["error"] = await Use(code) };
        if (ask["free"] != null) return new JsonObject { ["off"] = await Free() };
        // The countries over the dials of a device, for a test without pressing a key.
        if ((string?)ask["pick"] is { } device)
        {
            bool open = false;
            await WithGate(async () => open = await OpenPicker(device, null));
            return new JsonObject { ["open"] = open };
        }
        var list = new JsonArray();
        await WithGate(() =>
        {
            // The usual ones and your own, not all 150: Stream Deck draws a long drop-down empty.
            foreach (var x in Usual.Concat(_all.Values.Where(c => c.Dial).SelectMany(c => ListFor(c)).Select(x => x.Code)).Distinct().Select(Nord.Find).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                list.Add(new JsonObject { ["code"] = x.Code, ["name"] = x.Name });
            return Task.CompletedTask;
        });
        return new JsonObject { ["countries"] = list };
    }

    /// <summary>Chrome through this country, when it is not already. Null when it is on, otherwise what went wrong.</summary>
    private async Task<string?> Use(string code)
    {
        if (code.Length != 2 || !code.All(char.IsAsciiLetterUpper)) return "Unknown country";
        Interlocked.Increment(ref _uses);
        bool forService = false;
        for (var until = DateTime.UtcNow.AddSeconds(45); DateTime.UtcNow < until; await Task.Delay(250))
        {
            bool mine = false, done = false;
            string? error = null;
            await WithGate(async () =>
            {
                if (_busy != null) return; // connecting or disconnecting: after that
                if (Relay.Server != null && Chrome.State is { On: true } s && s.Country == code) { done = true; return; }
                if (!Login.Ready) { (done, error) = (true, "Not logged in"); return; }
                (_busy, _error, mine) = (code, null, true);
                // Turned on by you, or paused by you: that stays yours, also in another country.
                forService = Store.Auto.Length > 0 || Chrome.State is not { On: true } && Store.Pause == null && Store.On.Length == 0;
                Store.Pause = null;
                await RenderAll();
            });
            if (done) return error;
            if (!mine) continue;
            var failed = await Work(code, false);
            if (failed == null && forService) await WithGate(() => { if (Store.On == code) Store.Auto = code; return Task.CompletedTask; });
            return failed;
        }
        return "Busy";
    }

    private int _uses;

    /// <summary>The service that opens now does not need the VPN: off, when that is wanted and it was turned on for a service. True when it goes off.</summary>
    private async Task<bool> Free()
    {
        int uses = _uses;
        for (var until = DateTime.UtcNow.AddSeconds(45); DateTime.UtcNow < until; await Task.Delay(250))
        {
            bool done = false, off = false;
            await WithGate(async () =>
            {
                if (_uses != uses || !Store.AutoOff) { done = true; return; } // a service that does need it came after this one
                if (_busy != null) return;
                done = true;
                if (Store.Auto.Length == 0 || Chrome.State is not { On: true } s || s.Country != Store.Auto) return;
                off = true;
                await Go("", true);
            });
            if (done) return off;
        }
        return false;
    }

    /// <summary>Null when it worked, otherwise what went wrong.</summary>
    private async Task<string?> Work(string code, bool off, bool other = false)
    {
        string? error;
        try
        {
            if (off)
            {
                error = await Chrome.Tell(() => new JsonObject { ["cmd"] = "off" });
                (Relay.Server, Store.On) = (null, "");
            }
            else if (!await Chrome.Ready()) error = "No extension";
            else if (Chrome.Old) error = "Reload extension";
            else
            {
                var before = Relay.Server;
                error = null;
                // A server can be full, down or refuse a login that others accept: up to three.
                for (int i = 0; i < 3; i++)
                {
                    var host = i == 0 && !other && Store.Server(code) is { } known ? known : await Nord.Server(Nord.Find(code), Relay.Server ?? before);
                    Relay.Server = host;
                    error = await Relay.Check();
                    Store.Log($"{code} {host}: {error ?? "works"}");
                    if (error == null) Store.SetServer(code, host);
                    if (error is null or Relay.TooMany) break; // yet another server would only add to it
                }
                error ??= await Chrome.Tell(() => new JsonObject { ["cmd"] = "on", ["country"] = code });
                // Never leaves Chrome behind a server that does not work.
                if (error == null) (Store.On, _resumeTries) = (code, 0);
                else
                {
                    Relay.Server = before;
                    if (before == null && Chrome.State is { On: true }) await Chrome.Tell(() => new JsonObject { ["cmd"] = "off" });
                }
            }
        }
        catch (InvalidOperationException e) { error = e.Message; }
        catch (Exception e) { Store.Log("error: " + e); error = "Failed"; }
        await WithGate(async () =>
        {
            _busy = null;
            (_error, _errorAt, _errorUntil) = (error, code, DateTime.UtcNow.AddSeconds(6));
            if (error == null && !off) { Store.Last = code; Store.Used(code); foreach (var c in _all.Values) c.At = null; PickerChosen(); }
            await RenderAll();
        });
        return error;
    }

    /// <summary>Chrome opened, or this plugin started: on again when it was on. When that fails it tries again, less often each time.</summary>
    private Task Resume()
    {
        // After a pause: on again, now or as soon as Chrome is there. It never opens Chrome for that.
        if (_busy == null && Store.Pause is { } pause && DateTimeOffset.UtcNow >= pause.Until) (Store.On, Store.Pause, _resumeAt, _resumeTries) = (pause.Code, null, default, 0);
        if (_busy != null || Relay.Server != null || Chrome.State is not { Version.Length: > 0 } || DateTime.UtcNow < _resumeAt) return Task.CompletedTask;
        if (Store.On is { Length: 2 } code && Login.Ready)
        {
            _resumeAt = DateTime.UtcNow.AddSeconds(Math.Min(600, 30 << Math.Min(_resumeTries++, 5)));
            _busy = code;
            _error = null;
            _ = Task.Run(() => Work(code, false));
        }
        else if (Chrome.State.On) _ = Chrome.Tell(() => new JsonObject { ["cmd"] = "off" });
        return Task.CompletedTask;
    }

    // ---------- drawing ----------

    private async Task RenderAll() { ShowMenu(); RenderPicker(); foreach (var c in _all.Values.ToList()) await Render(c); }

    /// <summary>The text only when there is something to know or do; on, off and busy show in the ring and the flag.</summary>
    private (Look Look, string Text) StateOf(string code)
    {
        var s = Chrome.State;
        bool on = s is { On: true } && s.Country == code;
        if (_busy != null && (_busy == code || _busy == "off" && on)) return (Look.Busy, "");
        if (_error != null && _errorAt == code && DateTime.UtcNow < _errorUntil) return (Look.Error, _error);
        if (!Login.Ready) return Login.Waiting ? (Look.Busy, "Copy the token") : (Look.Off, "Click to log in");
        if (!on && Store.Pause is { } p && p.Code == code) return (Look.Off, $"Paused, {Math.Max(1, (int)Math.Ceiling((p.Until - DateTimeOffset.UtcNow).TotalMinutes))} min");
        return on ? (Look.On, "") : (Look.Off, s == null ? "Chrome closed" : s.Version.Length == 0 ? "Reload extension" : s.Blocked ? "NordVPN is on" : "");
    }

    private async Task Render(Ctx c)
    {
        using var block = GameVolume.Block.Use(GameVolume.Block.Of(c.Id));
        var code = ShownOf(c);
        var (look, text) = StateOf(code);
        string image;
        if (c.Dial)
        {
            var list = ListFor(c);
            if (BoldDial.On(c.Id, c.Settings))
            {
                c.Sent = c.Layout = null; // for when it gets its own look back
                BoldDial.Show(c.Id, c.Settings, SendAsync, Bold.Dial(Nord.Find(code).Name, code, BoldArt.Copy(Nord.Flag(code)), look, text, Math.Max(0, list.FindIndex(x => x.Code == code)), list.Count));
                return;
            }
            bool picture = Str(c, "look") == "picture", panel = DialSize.IsPanel(c.Settings);
            int index = Math.Max(0, list.FindIndex(x => x.Code == code));
            var on = Chrome.State is { On: true } s ? s.Country : null;
            // Drawn only when something changed: this comes by every second.
            var now = string.Join('|', code, text, look, on, picture, panel, Str(c, PanelArt.RingKey), string.Join(',', list.Select(x => x.Code + x.Name + (Nord.Flag(x.Code) != null))));
            if (now == c.Sent) return;
            c.Sent = now;
            image = Art.Dial(list, index, ref c.First, look, on, picture, panel, text.Length == 0 ? Nord.Find(code).Name : "");
            // Stream Deck remembers the manifest until it restarts: an update still gets its own layout.
            var layout = picture ? "layouts/vpn-picture.json" : "layouts/vpn-flag.json";
            if (c.Layout != layout) await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = c.Layout = layout } });
            await SendAsync(new JsonObject
            {
                ["event"] = "setFeedback", ["context"] = c.Id,
                ["payload"] = new JsonObject
                {
                    ["canvas"] = image, ["title"] = text.Length == 0 ? "" : Nord.Find(code).Name, ["status"] = text,
                    ["ring"] = PanelArt.Ring(PanelArt.RingColor(Str(c, PanelArt.RingKey), Art.Ring(look)), panel, look == Look.Off ? .5f : 1f),
                },
            });
            return;
        }
        text = look == Look.Error || !Login.Ready ? text : Str(c, "showName") == "on" ? Nord.Find(code).Name : "";
        image = c.Kind == "pause" ? DrawPause(c) : c.Kind == "site" ? DrawSite(c) : Picks(c) ? PickKey(c) : StyleOf(c) is { Chosen: true } style ? Art.StyledKey(Nord.Find(code), look, text, style, false) : Art.Key(Nord.Find(code), look, text);
        if (image == c.Sent) return;
        c.Sent = image;
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    private async Task SendPi()
    {
        if (_pi == null) return;
        var s = Chrome.State;
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = _pi,
            ["payload"] = new JsonObject
            {
                ["countries"] = new JsonArray(Nord.Countries.Select(x => (JsonNode)new JsonObject { ["code"] = x.Code, ["name"] = x.Name }).ToArray()),
                ["usual"] = new JsonArray((_all.TryGetValue(_pi, out var shown) && Picks(shown) ? OnDials : Usual).Select(x => (JsonNode)x).ToArray()),
                ["last"] = Store.Last, ["oldTap"] = Store.OldTap, ["dialSize"] = _all.TryGetValue(_pi, out var c) && c.Dial ? DialSize.Effective(c.Settings) : "panel", ["connected"] = s != null, ["old"] = Chrome.Old, ["sites"] = s?.Direct != null, ["autoOff"] = Store.AutoOff ? "on" : "off", ["login"] = Login.Ready, ["waiting"] = Login.Waiting, ["text"] = Login.Text, ["blocked"] = s?.Blocked ?? false,
            },
        });
    }
}
