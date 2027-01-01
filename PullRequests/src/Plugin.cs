using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace StanPullRequests;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required bool Dial { get; init; }
    public JsonObject Settings { get; set; } = new();
    /// <summary>The icon of a Hold Dial Stack is in the corner. An older one does not tell: then it may be.</summary>
    public bool Corner;
    public string? Drawn, Ring;
    public bool LayoutSent, Pressed, HoldFired, Turned;
    public int Count, Seq;
    public DateTime LastUp = DateTime.MinValue;

    /// <summary>The chosen pull request as owner/repo#number, so that it stays chosen when the list changes.</summary>
    public string Chosen = "";
}

/// <summary>The open pull requests of your repositories, on a key or a dial.</summary>
internal sealed class Plugin
{
    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(350), HoldTime = TimeSpan.FromMilliseconds(500);
    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly Watch _watch = new();
    private readonly DialStack.StackLink _stack;
    private string? _pi;

    public Plugin(int port, string uuid, string register)
    {
        (_port, _uuid, _register) = (port, uuid, register);
        _stack = new("com.stan.pullrequests", m => WithGate(() => HandleAsync(m)), Log.Write);
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = _stack.RunAsync();
        _ = TickAsync();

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
        if (_stack.Route(msg)) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    /// <summary>Every second a look at the clock. GitHub is only asked while a key or dial is in sight.</summary>
    private async Task TickAsync()
    {
        while (_ws.State == WebSocketState.Open)
        {
            var next = Task.Delay(1000);
            await WithGate(async () =>
            {
                if (_contexts.Count == 0) return;
                if (_watch.Due) Refresh();
                DialSize.Refresh();
                foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
            });
            await next;
        }
    }

    /// <summary>In the background, so that a slow answer never holds up a press.</summary>
    private void Refresh() => _ = Task.Run(async () =>
    {
        await _watch.RefreshAsync();
        await WithGate(async () =>
        {
            foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
            if (_pi != null && _contexts.TryGetValue(_pi, out var pi)) await SendPi(pi);
        });
    });

    // ---------- settings: keep in step with DEFAULTS in pi.html ----------

    private static string Str(JsonObject s, string key, string fallback) =>
        s[key] is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? t : fallback;

    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none"
        : Str(c.Settings, key, key switch { "press1" => c.Dial ? "open" : "list", "hold" => c.Dial ? "list" : "refresh", "tap" => "refresh", "touchHold" => "list", _ => "none" });

    private static bool CornerTaken(string id, JsonObject? payload) =>
        DialStack.StackLink.Stacked(id) && !(payload?["stackIcon"] is JsonValue v && v.TryGetValue<bool>(out var on) && !on);

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        if (ev == "systemDidWakeUp") { if (_contexts.Count > 0) Refresh(); return; }
        var id = (string?)m["context"];
        var payload = m["payload"] as JsonObject;
        if (id == null) return;
        if (ev is "willAppear" or "willDisappear") GameVolume.BoldDial.Gone(id);
        if (ev == "willAppear")
        {
            var c = _contexts[id] = new Ctx { Id = id, Dial = ((string?)m["action"])?.EndsWith(".dial") == true, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(), Corner = CornerTaken(id, payload) };
            if (c.Dial && DialSize.EnsureId(c.Settings)) await SaveAsync(c);
            if (_watch.Due) Refresh();
            await RenderAsync(c);
            return;
        }
        if (ev == "willDisappear") { _contexts.Remove(id); return; }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                ctx.Corner = CornerTaken(id, payload);
                if (ctx.Dial && DialSize.EnsureId(ctx.Settings)) await SaveAsync(ctx);
                await RenderAsync(ctx);
                break;
            case "keyDown": case "dialDown": OnDown(ctx); break;
            case "keyUp": case "dialUp": await OnUp(ctx); break;
            case "dialRotate":
                if ((bool?)payload?["pressed"] == true) ctx.Turned = true;
                await Turn(ctx, (int?)payload?["ticks"] ?? 0);
                break;
            case "touchTap": Do(ctx, Gesture(ctx, (bool?)payload?["hold"] == true ? "touchHold" : "tap")); break;
            case "stackCancel": ctx.Pressed = ctx.HoldFired = ctx.Turned = false; ctx.Count = 0; ctx.Seq++; break;
            case "propertyInspectorDidAppear": _pi = id; await SendPi(ctx); break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin": await FromPi(ctx, payload ?? new()); break;
        }
    }

    private async Task FromPi(Ctx c, JsonObject p)
    {
        _pi = c.Id;
        switch ((string?)p["cmd"])
        {
            case "token":
                if ((string?)p["token"] is { } token && token.Trim() is { Length: > 0 and < 500 } t && t.All(ch => ch is > ' ' and < (char)127)) Store.SetToken(t);
                await Reload();
                return;
            case "forget": Store.RemoveToken(); await Reload(); return;
            case "save":
                var data = Store.Load();
                foreach (var k in Config.Keys) if (p[k] is JsonValue v && v.TryGetValue<string>(out var s)) data[k] = s;
                Store.Save(data);
                await Reload();
                return;
        }
        await SendPi(c);
    }

    private async Task Reload()
    {
        _watch.Reload();
        if (_watch.Due) Refresh();
        foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
        if (_pi != null && _contexts.TryGetValue(_pi, out var pi)) await SendPi(pi);
    }

    private Task SaveAsync(Ctx c) => SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });

    private void OnDown(Ctx c)
    {
        c.Pressed = true;
        c.HoldFired = c.Turned = false;
        if (DateTime.UtcNow - c.LastUp > ClickWindow) c.Count = 0;
        c.Count++;
        int seq = ++c.Seq;
        if (c.Count == 1 && Gesture(c, "hold") != "none")
            _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(() =>
            {
                if (c.Seq != seq || !c.Pressed || c.Turned) return Task.CompletedTask;
                c.HoldFired = true;
                Do(c, Gesture(c, "hold"));
                return Task.CompletedTask;
            }));
    }

    private Task OnUp(Ctx c)
    {
        c.Pressed = false;
        c.LastUp = DateTime.UtcNow;
        int seq = ++c.Seq;
        if (c.HoldFired || c.Turned) { c.Count = 0; return Task.CompletedTask; }
        // Without a double-click a click acts at once.
        bool twice = Gesture(c, "press2") != "none";
        if (!twice || c.Count >= 2) { c.Count = 0; Do(c, Gesture(c, twice ? "press2" : "press1")); return Task.CompletedTask; }
        _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(() =>
        {
            if (c.Seq != seq || c.Pressed) return Task.CompletedTask;
            c.Count = 0;
            Do(c, Gesture(c, "press1"));
            return Task.CompletedTask;
        }));
        return Task.CompletedTask;
    }

    private void Do(Ctx c, string what)
    {
        switch (what)
        {
            case "open": if (Chosen(c) is { } p) Start(p.Url); break;
            case "list": if (_watch.Config is { } config && !_watch.Now.Setup) Start(config.List); break;
            case "refresh": Refresh(); break;
        }
    }

    private Pull? Chosen(Ctx c) => _watch.Now.Pulls.FirstOrDefault(p => p.Key == c.Chosen) ?? _watch.Now.Pulls.FirstOrDefault();

    private async Task Turn(Ctx c, int ticks)
    {
        var all = _watch.Now.Pulls;
        if (all.Count == 0 || Chosen(c) is not { } now) return;
        c.Chosen = all[Math.Clamp(all.ToList().IndexOf(now) + ticks, 0, all.Count - 1)].Key;
        await RenderAsync(c);
    }

    private static void Start(string url)
    {
        if (Store.Testing) { Log.Write("would open " + url); return; }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Log.Write("open: " + e.GetType().Name); }
    }

    // ---------- drawing ----------

    private async Task RenderAsync(Ctx c)
    {
        var now = _watch.Now;
        var look = Look.Of(Str(c.Settings, "look", ""), Str(c.Settings, "color", ""));
        if (!c.Dial)
        {
            string style = Str(c.Settings, "style", "icon"), sign = $"{style}|{look}|{now.Message}|{now.Stale}|{(now.Groups == null ? -1 : now.Pulls.Count)}";
            if (c.Drawn == sign) return;
            c.Drawn = sign;
            var image = now.Groups != null ? Art.Key(style, now.Pulls.Count, now.Stale, look) : Art.KeyMessage(now.Message ?? "Loading", now.Message != null, look);
            await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
            return;
        }

        bool On(string key, bool usual = true) => Str(c.Settings, key, usual ? "on" : "off") == "on";
        var show = new Art.Show(On("showNumber"), On("showTicket"), On("showTitle", false), On("showReviews"), On("showOwner"), On("showRepository"), On("showCount"));
        var pull = Chosen(c);
        var (first, second) = now.Message is { } wrong ? (wrong, now.Setup ? "in the settings" : "Tap to try again") : now.Groups == null ? ("Loading", "") : ("All clear", now.Stale ? "No connection" : "Nothing open");
        if (GameVolume.BoldDial.On(c.Id, c.Settings))
        {
            c.LayoutSent = false; c.Drawn = c.Ring = null; // for when it gets its own look back
            GameVolume.BoldDial.Show(c.Id, c.Settings, SendAsync, pull == null ? Bold.Message(first, second, now.Message != null) : Bold.List(now.Groups!, pull.Key, now.Stale, show));
            return;
        }
        if (!c.LayoutSent)
        {
            c.LayoutSent = true;
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = "layouts/canvas.json" } });
        }
        bool panel = DialSize.IsPanel(c.Settings);
        var signed = pull == null ? $"{panel}|{first}|{second}" : $"{panel}|{now.Stale}|{c.Corner}|{show}|{pull.Key}|" + string.Join('|', now.Groups!.Select(x => x.Label + ":" + string.Join(',', x.Pulls)));
        var payload = new JsonObject();
        if (c.Drawn != signed) { c.Drawn = signed; payload["canvas"] = new JsonObject { ["value"] = pull == null ? Art.DialMessage(first, second, panel) : Art.Dial(now.Groups!, pull.Key, now.Stale, panel, c.Corner, show) }; }
        var line = PanelArt.Ring(Str(c.Settings, "ring", "app") == "off" ? null : now.Message != null ? Art.Amber : pull != null ? Art.Green : Art.Gray, panel);
        if (c.Ring != line) { c.Ring = line; payload["ring"] = new JsonObject { ["value"] = line }; }
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    /// <summary>The settings hear whether there is a token, never which one.</summary>
    private Task SendPi(Ctx c)
    {
        if (_pi != c.Id) return Task.CompletedTask;
        var saved = Store.Load();
        var data = new JsonObject();
        foreach (var k in Config.Keys) data[k] = saved[k]?.DeepClone();
        return SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
            ["payload"] = new JsonObject
            {
                ["data"] = data, ["token"] = Store.GetToken() != null, ["wrong"] = _watch.Wrong ?? (_watch.Now.Setup ? null : _watch.Now.Message),
                ["ok"] = _watch.LastOk != DateTime.MinValue && _watch.Now.Message == null, ["size"] = DialSize.Effective(c.Settings), ["stacked"] = DialStack.StackLink.Stacked(c.Id),
            },
        });
    }
}
