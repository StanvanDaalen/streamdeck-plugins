using System.Drawing.Imaging;
using System.IO.Pipes;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace DialStack;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder; staying there would keep it locked.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (Arg("--assets") is { } dir) { WriteAssets(dir); return 0; }
        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register, Arg("-info") ?? "{}").RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }

    /// <summary>A dial with more behind it, in white like the other plugins' icons.</summary>
    private static void WriteAssets(string dir)
    {
        const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><g fill=\"none\" stroke=\"#ffffff\" stroke-width=\"2\" stroke-linecap=\"round\">"
            + "<circle cx=\"8\" cy=\"12\" r=\"6\"/><path d=\"M8 12L5.4 9.4\"/><path d=\"M15.5 6.2A6.8 6.8 0 0 1 15.5 17.8\"/><path d=\"M19.5 6.2A6.8 6.8 0 0 1 19.5 17.8\"/></g></svg>";
        // The picture in the round dial of Stream Deck's window: smaller, so it stays inside the circle.
        foreach (var (suffix, size) in new[] { ("", 72), ("@2x", 144) })
        {
            using var small = Svg.SvgDocument.FromSvg<Svg.SvgDocument>(svg).Draw(size * 5 / 8, size * 5 / 8);
            using var dial = new System.Drawing.Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(dial)) g.DrawImage(small, (size - small.Width) / 2, (size - small.Height) / 2, small.Width, small.Height);
            dial.Save(Path.Combine(dir, "dial" + suffix + ".png"), ImageFormat.Png);
        }
        // The plugin and category logos are drawn files in the repo, not made here.
        foreach (var (name, size) in new[] { ("action", 20) })
            foreach (var (suffix, scale) in new[] { ("", 1), ("@2x", 2) })
            {
                using var bmp = Svg.SvgDocument.FromSvg<Svg.SvgDocument>(svg).Draw(size * scale, size * scale);
                bmp.Save(Path.Combine(dir, name + suffix + ".png"), ImageFormat.Png);
            }
    }
}

internal static class Log
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanDeck");

    public static void Write(string msg)
    {
        lock (Dir)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var path = Path.Combine(Dir, "dialstack.log");
                if (new FileInfo(path) is { Exists: true, Length: > 1_000_000 }) File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
            }
            catch { }
        }
    }
}

/// <summary>A dial that can be in a stack: its action, the plugin it belongs to, its name, and from that plugin's
/// manifest the layout it starts with, its icon for the screen (only used by layouts with an "icon") and its settings panel.</summary>
internal sealed record Kind(string Action, string Plugin, string Name, string Layout, string? Icon = null, string Pi = "pi.html")
{
    /// <summary>Of another maker: runs through <see cref="PluginHost"/>. An empty layout means it has to be guessed.</summary>
    public bool Other { get; init; }
    public JsonObject? Info { get; init; }
}

/// <summary>One dial in a stack, with what it last drew, so it is back at once when you return to it.</summary>
internal sealed class Child
{
    public required string Id { get; init; }
    public required Kind Kind { get; init; }
    public required string Context { get; init; }
    public JsonObject Settings = new();
    public string? Layout;
    public JsonObject Items = new();
    /// <summary>What turning, pressing and touching do now, when the dial told so.</summary>
    public JsonObject? Triggers;
    /// <summary>The plugin chose the layout itself, so there is nothing to guess.</summary>
    public bool Chosen;
    /// <summary>Of another maker, and it left its screen empty: a line about that is shown until it draws.</summary>
    public bool Silent;
    /// <summary>What it was told about the stack icon; null: nothing yet.</summary>
    public bool? Icon;
}

internal sealed class Stack
{
    public required string Context { get; init; }
    public JsonObject Settings = new();
    /// <summary>The small stack icon is in the corner of the screen.</summary>
    public bool Icon => Children.Count > 1 && !(Settings["showIcon"] is JsonValue v && v.TryGetValue<string>(out var on) && on == "off");
    public JsonNode? Coordinates;
    public string? Device;
    public List<Child> Children = new();
    public int Current;
    /// <summary>The child that got the press that is going on; null after it became a hold.</summary>
    public Child? Pressed;
    /// <summary>A press that another maker's dial has not been told yet: it can't take one back when it becomes a hold.</summary>
    public JsonObject? Waiting;
    public int Press;
    public Child? Active => Children.Count == 0 ? null : Children[Math.Clamp(Current, 0, Children.Count - 1)];
}

/// <summary>
/// Hold Dial Stack: Stream Deck's own stack uses every press to go to the next dial. This one only uses a hold and
/// passes the rest on to the dial that is shown. The dials stay in their own plugins, which connect through
/// <see cref="StackLink"/> and get the events Stream Deck would send. Plugins of other makers don't know this one:
/// of those a second copy runs, with this plugin as its Stream Deck (<see cref="PluginHost"/>).
/// </summary>
internal sealed class Plugin(int port, string uuid, string register, string info)
{
    private static readonly Kind[] OwnKinds =
    [
        new("com.stan.gamevolume.app", "com.stan.gamevolume", "App Volume", "layouts/icon.json"),
        new("com.stan.gamevolume.game", "com.stan.gamevolume", "Game Volume", "layouts/icon.json"),
        new("com.stan.gamevolume.system", "com.stan.gamevolume", "System Volume", "layouts/system-player.json", Pi: "system.html"),
        new("com.stan.gamevolume.watch", "com.stan.gamevolume", "Continue Watching", "layouts/watch.json", Pi: "watch.html"),
        new("com.stan.spotify.player", "com.stan.spotify", "Spotify Player", "layouts/player.json"),
        new("com.stan.spotify.lyrics", "com.stan.spotify", "Lyrics", "layouts/lyrics.json", Pi: "extra.html"),
        new("com.stan.spotify.queue", "com.stan.spotify", "Queue", "layouts/browse.json", Pi: "extra.html"),
        new("com.stan.spotify.collection", "com.stan.spotify", "Play Playlist", "layouts/browse.json", Pi: "extra.html"),
        new("com.stan.spotify.playlists", "com.stan.spotify", "Playlists", "layouts/playlists.json", Pi: "extra.html"),
        new("com.stan.spotify.volume", "com.stan.spotify", "Spotify Volume", "layouts/volume.json", Pi: "extra.html"),
        new("com.stan.spotify.search", "com.stan.spotify", "Saved Search", "layouts/browse.json", Pi: "extra.html"),
        new("com.stan.spotify.device", "com.stan.spotify", "Play on Device", "layouts/browse.json", Pi: "extra.html"),
        new("com.stan.discord.dial", "com.stan.discord", "Discord Dial", "layouts/discord.json"),
        new("com.stan.scarlett.switch", "com.stan.scarlett", "Scarlett Switch", "layouts/icon.json"),
        new("com.stan.hue.dial", "com.stan.hue", "Hue Dial", "layouts/player.json"),
        new("com.stan.hue.color", "com.stan.hue", "Hue Color Dial", "layouts/slider.json"),
        new("com.stan.hue.white", "com.stan.hue", "Hue White Dial", "layouts/slider.json"),
        new("com.stan.sonos.dial", "com.stan.sonos", "Sonos Dial", "layouts/player.json"),
        new("com.stan.vpn.dial", "com.stan.vpn", "VPN Dial", "layouts/vpn-flag.json"),
        new("com.stan.pullrequests.dial", "com.stan.pullrequests", "Pull Requests Dial", "layouts/canvas.json"),
        new("com.stan.calendar.dial", "com.stan.calendar", "Calendar Dial", "layouts/canvas.json"),
        new("com.stan.ps5.audio", "com.stan.ps5", "Console Volume", "layouts/ps5.json"),
        new("com.stan.f1.volume", "com.stan.f1", "F1 Volume", "layouts/f1.json", "images/action-volume.svg"),
        new("com.stan.f1.latency", "com.stan.f1", "F1 Live delay", "layouts/f1.json", "images/action-latency.svg"),
        new("com.stan.f1.flags", "com.stan.f1", "F1 Flags", "layouts/f1.json", "images/action-flags.svg"),
        new("com.stan.f1.zone", "com.stan.f1", "F1 Flag lights", "layouts/f1.json", "images/action-zone.svg"),
    ];
    private static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(500);

    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Stack> _stacks = new();
    private readonly Dictionary<string, Action<JsonObject>> _plugins = new();
    private readonly Dictionary<string, PluginHost> _hosts = new();
    private readonly Dictionary<string, JsonObject> _devices = new();
    private static List<Kind> _kinds = [.. OwnKinds];
    private string? _piStack, _piChild;
    /// <summary>Lends the dials to a plugin that shows something on all of them for a moment (VPN\shared\DialCover.cs).</summary>
    private StanDialCover.CoverHost? _cover;

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = register, ["uuid"] = uuid });
        await WithGate(() => { FindKinds(); return Task.CompletedTask; });
        _ = AcceptPlugins();
        _cover = new("com.stan.dialstack", SendAsync, Log.Write);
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
            var message = JsonNode.Parse(text)!.AsObject();
            if (_cover.Take(message)) continue; // the dial is lent to another plugin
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
        if (_cover?.Holds(msg) == true) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    private Task SendAsync(string ev, string context, JsonObject? payload = null)
    {
        var m = new JsonObject { ["event"] = ev, ["context"] = context };
        if (payload != null) m["payload"] = payload;
        return SendAsync(m);
    }

    // ---------- the plugins in the stacks ----------

    private async Task AcceptPlugins()
    {
        while (true)
        {
            try
            {
                var server = new NamedPipeServerStream(JsonPipe.Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync();
                _ = Task.Run(() => ServePlugin(new JsonPipe(server)));
            }
            catch (Exception e) { Log.Write("pipe: " + e.Message); await Task.Delay(2000); }
        }
    }

    private async Task ServePlugin(JsonPipe pipe)
    {
        string? name = null;
        Action<JsonObject> send = pipe.Send;
        try
        {
            await pipe.RunAsync(m => WithGate(async () =>
            {
                if ((string?)m["event"] == "hello")
                {
                    name = (string)m["plugin"]!;
                    await Connected(name, send);
                }
                else await FromChild(m);
            }));
        }
        catch (Exception e) { Log.Write($"{name}: {e.Message}"); }
        await WithGate(() => name == null || _plugins.GetValueOrDefault(name) != send ? Task.CompletedTask : Gone(name));
    }

    private async Task Connected(string name, Action<JsonObject> send)
    {
        _plugins[name] = send;
        Log.Write("connected: " + name);
        foreach (var s in _stacks.Values)
        {
            foreach (var c in s.Children.Where(c => c.Kind.Plugin == name)) Appear(s, c);
            if (s.Active is { Kind.Other: true } now && now.Kind.Plugin == name) await Show(s);
        }
        await SendPi();
    }

    private async Task Gone(string name)
    {
        _plugins.Remove(name);
        Log.Write("gone: " + name);
        foreach (var s in _stacks.Values)
        {
            foreach (var c in s.Children.Where(c => c.Kind.Plugin == name)) { c.Layout = null; c.Items = new(); c.Chosen = c.Silent = false; }
            if (s.Active?.Kind.Plugin == name) await Show(s);
        }
        await SendPi();
    }

    // ---------- plugins of other makers ----------

    private static void FindKinds()
    {
        try { _kinds = [.. OwnKinds, .. OtherPlugins.Find(OwnKinds.Select(k => k.Plugin).ToHashSet())]; }
        catch (Exception e) { Log.Write("dials: " + e.Message); }
    }

    /// <summary>Starts the plugin of a dial when it isn't there yet.</summary>
    private void NeedHost(string plugin)
    {
        if (_hosts.TryGetValue(plugin, out var known) && !known.Failed) return;
        var host = _hosts[plugin] = new PluginHost(plugin, int.TryParse(Environment.GetEnvironmentVariable("STAN_DIALSTACK_DECKPORT"), out var real) ? real : port, info, (h, m) => WithGate(() => FromHost(h, m)), (h, on) => WithGate(async () =>
        {
            if (_hosts.GetValueOrDefault(plugin) != h) return;
            if (!on) { await Gone(plugin); return; }
            foreach (var d in _devices.Values) h.Send((JsonObject)d.DeepClone());
            await Connected(plugin, h.Send);
        }));
        host.Start();
    }

    /// <summary>Stops the plugins no visible stack has used for a while; another page may show the same dial again.</summary>
    private void DropHosts() => _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => WithGate(() =>
    {
        foreach (var (plugin, host) in _hosts.ToList())
        {
            if (_stacks.Values.Any(s => s.Children.Any(c => c.Kind.Plugin == plugin))) continue;
            _hosts.Remove(plugin);
            _plugins.Remove(plugin);
            host.Stop();
        }
        return Task.CompletedTask;
    }));

    /// <summary>What such a plugin sends to its Stream Deck. The rest is the same as for the dials that connect themselves.</summary>
    private async Task FromHost(PluginHost host, JsonObject m)
    {
        var id = m["context"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
        var (s, child) = _stacks.Values.SelectMany(x => x.Children.Select(c => (x, c))).FirstOrDefault(x => x.c.Context == id);
        switch ((string?)m["event"])
        {
            case "getGlobalSettings":
                host.Send(Reply(m, GlobalsMessage(host.Plugin)));
                break;
            case "setGlobalSettings":
                OtherPlugins.SaveGlobals(host.Plugin, m["payload"] as JsonObject ?? new());
                if (_piStack != null && _stacks.TryGetValue(_piStack, out var open) && open.Children.FirstOrDefault(c => c.Id == _piChild) is { } shown && shown.Kind.Plugin == host.Plugin)
                    await ToChildPi(open, shown, GlobalsMessage(host.Plugin));
                break;
            case "getSettings" when child != null:
                host.Send(Reply(m, new JsonObject
                {
                    ["event"] = "didReceiveSettings", ["action"] = child.Kind.Action, ["context"] = child.Context, ["device"] = s.Device, ["payload"] = About(s, child),
                }));
                break;
            case "openUrl":
                await SendAsync(new JsonObject { ["event"] = "openUrl", ["payload"] = m["payload"]?.DeepClone() });
                break;
            case "logMessage":
                Log.Write($"{host.Plugin}: {m["payload"]?["message"]}");
                break;
            default:
                if (child?.Kind.Plugin == host.Plugin) await FromChild(m);
                break;
        }
    }

    private static JsonObject GlobalsMessage(string plugin) =>
        new() { ["event"] = "didReceiveGlobalSettings", ["payload"] = new JsonObject { ["settings"] = OtherPlugins.Globals(plugin) } };

    /// <summary>A question can have an id, which has to be in the answer.</summary>
    private static JsonObject Reply(JsonObject question, JsonObject answer)
    {
        if (question["id"] is { } id) answer["id"] = id.DeepClone();
        return answer;
    }

    private static JsonObject About(Stack s, Child c)
    {
        var about = Basics(s, c);
        // So that a dial of our own can use the corner when the stack icon is not there. Other makers get what Stream Deck sends.
        if (!c.Kind.Other) about["stackIcon"] = c.Icon = s.Icon;
        return about;
    }

    private static JsonObject Basics(Stack s, Child c) => new()
    {
        ["settings"] = c.Settings.DeepClone(), ["controller"] = "Encoder", ["coordinates"] = s.Coordinates?.DeepClone(), ["isInMultiAction"] = false, ["resources"] = new JsonObject(),
    };

    private void ToChild(Child c, string ev, JsonObject? payload = null, string? device = null)
    {
        var m = new JsonObject { ["event"] = ev, ["context"] = c.Context, ["action"] = c.Kind.Action };
        if (device != null) m["device"] = device;
        if (payload != null) m["payload"] = payload;
        _plugins.GetValueOrDefault(c.Kind.Plugin)?.Invoke(m);
    }

    private void Appear(Stack s, Child c)
    {
        if (c.Kind.Other)
        {
            NeedHost(c.Kind.Plugin);
            if (!_plugins.ContainsKey(c.Kind.Plugin)) return; // comes back here when it has started
            // Stream Deck shows the name and the icon until the dial draws something.
            if (c.Layout == null) StartLayout(c, c.Kind.Layout == "" ? "$X1" : c.Kind.Layout);
        }
        ToChild(c, "willAppear", About(s, c), s.Device);
        WatchSilent(s, c);
        if (_piStack == s.Context && _piChild == c.Id) ToChild(c, "propertyInspectorDidAppear");
    }

    /// <summary>
    /// A dial of another maker that waits for a login or a choice may draw nothing at all, as it doesn't get what Stream
    /// Deck keeps for that plugin. An empty screen looks broken, so after a while it says where to look.
    /// </summary>
    private void WatchSilent(Stack s, Child c)
    {
        if (!c.Kind.Other) return;
        _ = Task.Delay(TimeSpan.FromSeconds(6)).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Silent || c.Items.Count > 0 || c.Layout == null || !_stacks.ContainsValue(s) || !s.Children.Contains(c) || !OtherPlugins.StartsEmpty(c.Layout)) return;
            c.Silent = true;
            Log.Write($"{c.Kind.Action}: draws nothing");
            if (s.Active == c) await Show(s);
        }));
    }

    /// <summary>What a stacked dial sends "to Stream Deck": drawn when it is the one shown, kept for later otherwise.</summary>
    private async Task FromChild(JsonObject m)
    {
        var id = (string?)m["context"];
        var s = _stacks.Values.FirstOrDefault(x => x.Children.Any(c => c.Context == id));
        if (s?.Children.First(c => c.Context == id) is not { } child) return;
        var payload = m["payload"] as JsonObject;
        bool shown = s.Active == child;
        switch ((string?)m["event"])
        {
            case "setFeedbackLayout":
                if ((string?)payload?["layout"] is not { } layout) return;
                // Own layouts come from this plugin's copy of that plugin's files; "$A1" and the like are Stream Deck's.
                child.Chosen = true;
                StartLayout(child, layout);
                child.Silent = false;
                WatchSilent(s, child);
                if (!shown) return;
                await SetLayout(s, child.Layout!);
                await SendAsync("setFeedback", s.Context, Drawn(s, child));
                break;
            case "setImage":
                // A dial's image is the "icon" of its layout.
                if (payload?["image"] is not JsonValue image) return;
                if (child.Kind.Other && child.Items.ContainsKey("icon1")) return;
                payload = new JsonObject { ["icon"] = image.DeepClone() };
                goto case "setFeedback";
            case "setTitle":
                if (!child.Kind.Other) return;
                payload = new JsonObject { ["title"] = (string?)payload?["title"] is { Length: > 0 } title ? title : child.Kind.Name };
                goto case "setFeedback";
            case "setFeedback":
                if (payload == null) return;
                payload = (JsonObject)payload.DeepClone();
                if (child.Kind.Other) OtherPictures(payload, child.Kind.Plugin); else OwnPictures(payload, child.Kind.Plugin);
                // Without a layout of its own choice a dial has the one from its manifest.
                bool first = child.Layout == null;
                if (first) StartLayout(child, child.Kind.Layout);
                if (child.Silent) (child.Silent, first) = (false, true); // the line about it goes
                foreach (var (key, value) in payload) Merge(child.Items, key, value);
                if (child.Kind is { Other: true, Layout: "" } && !child.Chosen
                    && OtherPlugins.Layout(child.Kind.Plugin, OtherPlugins.Guess(child.Kind.Plugin, child.Kind.Action, child.Items.Select(i => i.Key).ToList()))?.Path is { } fits && fits != child.Layout)
                {
                    child.Layout = fits;
                    first = true;
                }
                if (!shown) return;
                if (first) await Show(s); else await SendAsync("setFeedback", s.Context, payload);
                break;
            case "setSettings":
                child.Settings = payload?.DeepClone() as JsonObject ?? new();
                await Save(s);
                await ToChildPi(s, child, new JsonObject { ["event"] = "didReceiveSettings", ["payload"] = new JsonObject { ["settings"] = child.Settings.DeepClone() } });
                break;
            case "sendToPropertyInspector":
            case "didReceiveGlobalSettings":
                await ToChildPi(s, child, (JsonObject)m.DeepClone());
                break;
            case "setTriggerDescription":
                if (payload == null) return;
                // Stream Deck's names: rotate, push, touch, longTouch. An empty one means the text of the manifest.
                child.Triggers = (JsonObject)payload.DeepClone();
                await SendPi();
                break;
            case "showAlert":
            case "showOk":
                if (shown) await SendAsync((string)m["event"]!, s.Context);
                break;
        }
    }

    private static void StartLayout(Child c, string layout)
    {
        if (c.Kind.Other)
        {
            var (path, keys) = OtherPlugins.Layout(c.Kind.Plugin, layout) ?? ("$X1", ["title", "icon"]);
            c.Layout = path;
            c.Items = new();
            if (keys.Contains("title")) c.Items["title"] = c.Kind.Name;
            if (keys.Contains("icon") && OtherPlugins.Picture(c.Kind.Plugin, c.Kind.Icon) is { } icon) c.Items["icon"] = icon;
            return;
        }
        c.Layout = layout.StartsWith('$') ? layout : $"bin/children/{c.Kind.Plugin}/{layout}";
        c.Items = new();
        if (c.Kind.Icon != null) c.Items["icon"] = $"bin/children/{c.Kind.Plugin}/{c.Kind.Icon}";
    }

    private static void OtherPictures(JsonObject items, string plugin)
    {
        foreach (var key in items.Select(i => i.Key).ToList())
            if (items[key] is JsonValue v && v.TryGetValue<string>(out var path)) { if (OtherPlugins.Picture(plugin, path) is { } mine) items[key] = mine; }
            else if (items[key] is JsonObject item && item["value"] is JsonValue iv && iv.TryGetValue<string>(out path) && OtherPlugins.Picture(plugin, path) is { } mine2) item["value"] = mine2;
    }

    /// <summary>Pictures from the other plugin's own folder are in this plugin's copy of its files.</summary>
    private static void OwnPictures(JsonObject items, string plugin)
    {
        static bool File(JsonNode? n, out string path) =>
            (path = n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").StartsWith("images/") || path.StartsWith("imgs/");
        foreach (var key in items.Select(i => i.Key).ToList())
            if (File(items[key], out var path)) items[key] = $"bin/children/{plugin}/{path}";
            else if (items[key] is JsonObject item && File(item["value"], out path)) item["value"] = $"bin/children/{plugin}/{path}";
    }

    /// <summary>Keeps every property an item has been given: plugins only send what changed. A bare value is its "value".</summary>
    private static void Merge(JsonObject items, string key, JsonNode? value)
    {
        if (items[key] is not { } old) { items[key] = value?.DeepClone(); return; }
        if (old is not JsonObject all) items[key] = all = new JsonObject { ["value"] = old.DeepClone() };
        if (value is JsonObject now) foreach (var (k, v) in now) all[k] = v?.DeepClone();
        else all["value"] = value?.DeepClone();
    }

    // ---------- Stream Deck ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var id = (string?)m["context"];
        var payload = m["payload"] as JsonObject;
        if (ev is "deviceDidConnect" or "deviceDidDisconnect" or "deviceDidChange" or "systemDidWakeUp")
        {
            if ((string?)m["device"] is { } device)
                if (ev == "deviceDidDisconnect") _devices.Remove(device);
                else if (ev == "deviceDidConnect") _devices[device] = m;
            foreach (var h in _hosts.Values) h.Send((JsonObject)m.DeepClone());
            return;
        }
        if (id == null) return;
        if (ev == "willAppear")
        {
            var stack = _stacks[id] = new Stack { Context = id, Coordinates = payload?["coordinates"]?.DeepClone(), Device = (string?)m["device"] };
            Load(stack, payload?["settings"] as JsonObject);
            foreach (var c in stack.Children) Appear(stack, c);
            await Show(stack);
            return;
        }
        if (!_stacks.TryGetValue(id, out var s)) return;
        switch (ev)
        {
            case "willDisappear":
                foreach (var c in s.Children) ToChild(c, "willDisappear");
                s.Press++;
                _stacks.Remove(id);
                DropHosts();
                break;
            case "didReceiveSettings":
                // Only a change from outside (an undo in Stream Deck): our own saves are already here.
                if (payload?["settings"] is JsonObject now && !JsonNode.DeepEquals(now, s.Settings))
                {
                    foreach (var c in s.Children) ToChild(c, "willDisappear");
                    Load(s, now);
                    foreach (var c in s.Children) Appear(s, c);
                    await Show(s);
                    await SendPi();
                }
                break;
            case "dialDown":
                OnDown(s, payload);
                break;
            case "dialUp":
                s.Press++;
                TellPress(s);
                if (s.Pressed is { } held) ToChild(held, "dialUp", payload?.DeepClone() as JsonObject);
                s.Pressed = null;
                break;
            case "dialRotate":
                if ((bool?)payload?["pressed"] == true)
                {
                    s.Press++; // press and turn belongs to the dial: no hold any more
                    if (s.Pressed == null) break; // already went to the next dial: turning does nothing until you let go
                    TellPress(s);
                }
                if (s.Active is { } turned) ToChild(turned, "dialRotate", payload?.DeepClone() as JsonObject);
                break;
            case "touchTap":
                if (s.Active is { } touched) ToChild(touched, "touchTap", payload?.DeepClone() as JsonObject);
                break;
            case "propertyInspectorDidAppear":
                _piStack = id; _piChild = null;
                FindKinds();
                await SendPi();
                break;
            case "propertyInspectorDidDisappear":
                if (_piStack != id) break;
                OpenChildPi(s, null);
                _piStack = null;
                break;
            case "sendToPlugin":
                _piStack = id;
                await FromPi(s, payload ?? new());
                break;
        }
    }

    private void TellPress(Stack s)
    {
        if (s.Waiting is { } payload && s.Pressed is { } child) ToChild(child, "dialDown", payload);
        s.Waiting = null;
    }

    /// <summary>
    /// The dial gets the press at once; when it turns out to be a hold it is taken back and the stack moves on. A dial of
    /// another maker gets it when it is sure: when the dial is let go or turned.
    /// </summary>
    private void OnDown(Stack s, JsonObject? payload)
    {
        int press = ++s.Press;
        s.Pressed = s.Active;
        if (s.Pressed is not { } child) return;
        s.Waiting = child.Kind.Other && s.Children.Count > 1 ? payload?.DeepClone() as JsonObject ?? new() : null;
        if (s.Waiting == null) ToChild(child, "dialDown", payload?.DeepClone() as JsonObject);
        if (s.Children.Count < 2) return;
        _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(async () =>
        {
            if (s.Press != press || s.Pressed != child || !_stacks.ContainsValue(s)) return;
            s.Pressed = null;
            s.Waiting = null;
            if (!child.Kind.Other) ToChild(child, "stackCancel");
            await Select(s, (s.Current + 1) % s.Children.Count);
        }));
    }

    private async Task Select(Stack s, int index)
    {
        s.Current = index;
        await Show(s);
        await Save(s);
        await SendPi();
    }

    private Task SetLayout(Stack s, string layout) => SendAsync("setFeedbackLayout", s.Context, new JsonObject { ["layout"] = layout });

    /// <summary>Everything on the screen of a dial, with the small stack icon over it when there is more than one.</summary>
    private static JsonObject Drawn(Stack s, Child c)
    {
        var items = (JsonObject)c.Items.DeepClone();
        if (!c.Layout!.StartsWith('$')) items["stackIcon"] = StackIcon(s);
        return items;
    }

    private static JsonObject StackIcon(Stack s) =>
        new() { ["enabled"] = s.Icon };

    private async Task Show(Stack s)
    {
        if (s.Active is { Layout: { } layout, Silent: false } c)
        {
            await SetLayout(s, layout);
            await SendAsync("setFeedback", s.Context, Drawn(s, c));
            return;
        }
        await SetLayout(s, "layouts/stack.json");
        await SendAsync("setFeedback", s.Context, new JsonObject
        {
            ["title"] = s.Active?.Kind.Name ?? "Dial Stack",
            ["second"] = s.Active?.Silent == true ? "Check its settings" : s.Active == null ? "Add dials in the settings" : _plugins.ContainsKey(s.Active.Kind.Plugin) ? ""
                : s.Active.Kind.Other && Installed(s.Active.Kind) ? "Starting…" : "Plugin not running",
            ["stackIcon"] = StackIcon(s),
        });
    }

    // ---------- settings: {"current": 0, "children": [{"id", "action", "settings"}]} ----------

    private static Kind? KindOf(string? action) => _kinds.FirstOrDefault(k => k.Action == action);

    private bool Installed(Kind k) => k.Other ? Directory.Exists(OtherPlugins.Dir(k.Plugin)) && _hosts.GetValueOrDefault(k.Plugin)?.Failed != true : _plugins.ContainsKey(k.Plugin);

    private static Child? Make(Stack s, string? id, string? action, JsonObject? settings, string? plugin = null, string? name = null)
    {
        // A dial whose plugin is not installed now keeps its place and its settings.
        var kind = KindOf(action) ?? (action != null && plugin != null ? OtherPlugins.Get(plugin, action, name) : null);
        if (kind == null || string.IsNullOrEmpty(id)) return null;
        var context = StackLink.Prefix + s.Context + ":" + id;
        // Other makers may expect what Stream Deck gives: letters and digits.
        if (kind.Other) context = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(context)))[..32];
        return new Child { Id = id, Kind = kind, Context = context, Settings = settings?.DeepClone() as JsonObject ?? new() };
    }

    private static void Load(Stack s, JsonObject? settings)
    {
        s.Settings = settings?.DeepClone() as JsonObject ?? new();
        s.Children = (s.Settings["children"] as JsonArray ?? new()).OfType<JsonObject>()
            .Select(c => Make(s, (string?)c["id"], (string?)c["action"], c["settings"] as JsonObject, (string?)c["plugin"], (string?)c["name"])).OfType<Child>().ToList();
        s.Current = s.Settings["current"] is JsonValue v && v.TryGetValue<int>(out var n) ? Math.Clamp(n, 0, Math.Max(0, s.Children.Count - 1)) : 0;
        s.Pressed = null;
        s.Waiting = null;
        s.Press++;
    }

    private Task Save(Stack s)
    {
        s.Settings["current"] = s.Current;
        s.Settings["children"] = new JsonArray(s.Children.Select(c =>
        {
            var saved = new JsonObject { ["id"] = c.Id, ["action"] = c.Kind.Action, ["settings"] = c.Settings.DeepClone() };
            if (c.Kind.Other) { saved["plugin"] = c.Kind.Plugin; saved["name"] = c.Kind.Name; }
            return (JsonNode)saved;
        }).ToArray());
        foreach (var c in s.Children.Where(c => c.Icon != null && c.Icon != s.Icon)) ToChild(c, "didReceiveSettings", About(s, c), s.Device);
        return SendAsync("setSettings", s.Context, (JsonObject)s.Settings.DeepClone());
    }

    // ---------- settings panel ----------

    private void OpenChildPi(Stack s, string? id)
    {
        if (_piChild != null && s.Children.FirstOrDefault(c => c.Id == _piChild) is { } old) ToChild(old, "propertyInspectorDidDisappear");
        _piChild = id;
        if (s.Children.FirstOrDefault(c => c.Id == id) is { } now) ToChild(now, "propertyInspectorDidAppear");
    }

    private async Task FromPi(Stack s, JsonObject p)
    {
        var id = (string?)p["id"];
        int at = s.Children.FindIndex(c => c.Id == id);
        switch ((string?)p["cmd"])
        {
            case "add":
                if (Make(s, Guid.NewGuid().ToString("N")[..8], (string?)p["action"], null) is not { } added) break;
                int place = Math.Clamp((int?)p["at"] ?? s.Children.Count, 0, s.Children.Count);
                s.Children.Insert(place, added);
                Appear(s, added);
                await Select(s, place);
                return;
            case "stacks":
                FindKinds();
                await SendPi();
                await SendAsync("sendToPropertyInspector", s.Context, new JsonObject { ["stacks"] = new JsonArray(NativeStacks.Read().Select(n => (JsonNode)new JsonObject
                {
                    ["key"] = n.Key, ["where"] = n.Where,
                    ["dials"] = new JsonArray(n.Dials.Select(d => (JsonNode)new JsonObject { ["name"] = KindOf(d.Action)?.Name ?? d.Name, ["action"] = d.Action, ["known"] = KindOf(d.Action) != null }).ToArray()),
                }).ToArray()) });
                return;
            case "import":
                if (NativeStacks.Read().FirstOrDefault(n => n.Key == (string?)p["key"]) is not { } source) break;
                int first = Math.Clamp((int?)p["at"] ?? s.Children.Count, 0, s.Children.Count), next = first;
                foreach (var d in source.Dials)
                {
                    var copy = (JsonObject)d.Settings.DeepClone();
                    if (KindOf(d.Action)?.Other == false) copy.Remove("dialId"); // it becomes a dial of its own, the original stays as it is
                    if (Make(s, Guid.NewGuid().ToString("N")[..8], d.Action, copy) is not { } c) continue;
                    s.Children.Insert(next++, c);
                    Appear(s, c);
                }
                if (next > first) { await Select(s, first); return; }
                break;
            case "place":
                StackWindow.Place();
                return;
            case "close":
                OpenChildPi(s, null);
                return;
            case "showIcon":
                s.Settings["showIcon"] = (string?)p["value"] == "off" ? "off" : "on";
                await Save(s);
                await Show(s);
                break;
            case "remove" when at >= 0:
                if (_piChild == id) OpenChildPi(s, null);
                ToChild(s.Children[at], "willDisappear");
                s.Children.RemoveAt(at);
                DropHosts();
                await Select(s, Math.Clamp(s.Current > at ? s.Current - 1 : s.Current, 0, Math.Max(0, s.Children.Count - 1)));
                return;
            case "move" when at >= 0:
                var active = s.Active;
                var moved = s.Children[at];
                s.Children.RemoveAt(at);
                s.Children.Insert(Math.Clamp((int?)p["to"] ?? at, 0, s.Children.Count), moved);
                s.Current = s.Children.IndexOf(active!);
                await Save(s);
                break;
            case "open" when at >= 0:
                // Its settings are open: show that dial too, so you see what you change.
                OpenChildPi(s, id);
                if (s.Current != at) { await Select(s, at); return; }
                break;
            case "child" when at >= 0 && p["msg"] is JsonObject msg:
                // What that dial's own settings panel sends to Stream Deck.
                if ((string?)msg["event"] == "setSettings")
                {
                    s.Children[at].Settings = msg["payload"]?.DeepClone() as JsonObject ?? new();
                    ToChild(s.Children[at], "didReceiveSettings", About(s, s.Children[at]), s.Device);
                    await Save(s);
                }
                else if (s.Children[at].Kind.Other && (string?)msg["event"] is "getGlobalSettings" or "setGlobalSettings")
                {
                    if ((string?)msg["event"] == "getGlobalSettings") { await ToChildPi(s, s.Children[at], Reply(msg, GlobalsMessage(s.Children[at].Kind.Plugin))); return; }
                    OtherPlugins.SaveGlobals(s.Children[at].Kind.Plugin, msg["payload"] as JsonObject ?? new());
                    ToChild(s.Children[at], "didReceiveGlobalSettings", (JsonObject)GlobalsMessage(s.Children[at].Kind.Plugin)["payload"]!.DeepClone());
                }
                else if ((string?)msg["event"] is "sendToPlugin" or "getGlobalSettings" or "setGlobalSettings")
                    ToChild(s.Children[at], (string)msg["event"]!, msg["payload"]?.DeepClone() as JsonObject ?? new());
                return;
        }
        await SendPi();
    }

    private Task ToChildPi(Stack s, Child c, JsonObject msg) =>
        _piStack != s.Context || _piChild != c.Id ? Task.CompletedTask
            : SendAsync("sendToPropertyInspector", s.Context, new JsonObject { ["child"] = c.Id, ["msg"] = msg });

    private static readonly Dictionary<string, JsonObject> Infos = new();

    /// <summary>How Stream Deck shows this dial in its own lists, from this plugin's copy of the other plugin's manifest.</summary>
    private static JsonObject Info(Kind k)
    {
        if (k.Info != null) return (JsonObject)k.Info.DeepClone();
        if (Infos.TryGetValue(k.Action, out var known)) return (JsonObject)known.DeepClone();
        var info = new JsonObject { ["label"] = k.Name, ["category"] = k.Name, ["icon"] = "", ["categoryIcon"] = "", ["dialIcon"] = "" };
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "children", k.Plugin);
            string Find(JsonNode? path)
            {
                if ((string?)path is not { } p) return "";
                var end = new[] { "", ".svg", "@2x.png", ".png" }.FirstOrDefault(e => File.Exists(Path.Combine(dir, p + e)));
                return end == null ? "" : $"bin/children/{k.Plugin}/{p}{end}";
            }
            var m = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json")))!;
            var action = m["Actions"]!.AsArray().First(x => (string?)x!["UUID"] == k.Action)!;
            info["label"] = (string?)action["Name"] ?? k.Name;
            info["category"] = (string?)m["Category"] ?? (string?)m["Name"] ?? k.Name;
            info["icon"] = Find(action["Icon"]);
            info["categoryIcon"] = Find(m["CategoryIcon"]);
            info["dialIcon"] = Find(action["Encoder"]?["Icon"]) is { Length: > 0 } own ? own : Find(action["Icon"]);
            info["triggers"] = action["Encoder"]?["TriggerDescription"]?.DeepClone();
        }
        catch (Exception e) { Log.Write($"manifest of {k.Name}: {e.Message}"); }
        Infos[k.Action] = info;
        return (JsonObject)info.DeepClone();
    }

    private Task SendPi()
    {
        if (_piStack == null || !_stacks.TryGetValue(_piStack, out var s)) return Task.CompletedTask;
        return SendAsync("sendToPropertyInspector", s.Context, new JsonObject
        {
            ["kinds"] = new JsonArray(_kinds.Select(k =>
            {
                var info = Info(k);
                info["action"] = k.Action; info["name"] = k.Name; info["running"] = Installed(k);
                return (JsonNode)info;
            }).ToArray()),
            ["current"] = s.Active?.Id ?? "",
            ["showIcon"] = (string?)s.Settings["showIcon"] ?? "on",
            ["children"] = new JsonArray(s.Children.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["action"] = c.Kind.Action, ["plugin"] = c.Kind.Plugin, ["name"] = c.Kind.Name, ["pi"] = !c.Kind.Other ? $"bin/children/{c.Kind.Plugin}/{c.Kind.Pi}" : c.Kind.Pi == "" ? "" : OtherPlugins.Page(c.Kind.Plugin, c.Kind.Pi),
                ["running"] = Installed(c.Kind), ["other"] = c.Kind.Other, ["info"] = Info(c.Kind), ["context"] = c.Context, ["device"] = s.Device, ["coordinates"] = s.Coordinates?.DeepClone(), ["settings"] = c.Settings.DeepClone(),
                ["triggers"] = c.Triggers?.DeepClone(),
            }).ToArray()),
        });
    }
}
