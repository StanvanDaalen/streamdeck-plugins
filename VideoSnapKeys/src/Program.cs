using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace VideoSnapKeys;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder; anything we launch would keep it locked. Work from the user folder.
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (Arg("--assets") is { } dir) { Art.Write(dir); return 0; }
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }
}

internal sealed class Key
{
    public required string Id, Kind, Device;
    public int Column = -9, Row; // off the grid: in a multi action
    public Look Look = Look.Of(null);
    public string Shown = "";
    public JsonObject? Settings;
    public int Press; // counts the presses, so what waits knows whether another one came
    public bool Down, Held;
    /// <summary>What a press, a double press or holding the Video key does; the other keys do one thing.</summary>
    public string Does(string gesture) => Kind != "video" ? gesture == "press1" ? Kind : "none"
        : Settings?[gesture] is JsonValue v && v.TryGetValue<string>(out var t) && t is "best" or "snap" or "full" or "zoom" or "pip" or "none" ? Settings[gesture]!.ToString()
        : gesture switch { "press1" => "best", "press2" => "pip", _ => "full" };
    /// <summary>Wants to be one block with the keys beside it; only a border can go on over two keys.</summary>
    public bool Joins => Look is { Style: "border", Block: true } && Column >= 0;
}

internal sealed class Plugin(int port, string uuid, string register)
{
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Key> _keys = [];
    private readonly Chrome _chrome = new();
    private string? _panel; // the key whose settings are open

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), CancellationToken.None);
        await WithGate(() => Send(new JsonObject { ["event"] = register, ["uuid"] = uuid }));
        _chrome.Changed += () => _ = WithGate(Render);
        _ = _chrome.RunAsync();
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
            await GameVolume.Block.Heard(m, Send);
            await WithGate(() => Handle(m));
        }
    }

    private async Task WithGate(Func<Task> f)
    {
        await _gate.WaitAsync();
        try { await f(); }
        catch (Exception e) { Log.Write("error: " + e); }
        finally { _gate.Release(); }
    }

    private async Task Send(JsonObject m)
    {
        if (GameVolume.Block.Inks(m)) return;
        if (_ws.State == WebSocketState.Open) await _ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    private async Task Handle(JsonObject m)
    {
        if ((string?)m["context"] is not { } id) return;
        switch ((string?)m["event"])
        {
            case "willAppear":
                var at = m["payload"]?["coordinates"];
                _keys[id] = new Key { Id = id, Kind = ((string?)m["action"] ?? "").Split('.')[^1], Device = (string?)m["device"] ?? "", Column = (int?)at?["column"] ?? -9, Row = (int?)at?["row"] ?? 0, Look = Look.Of(m["payload"]?["settings"]), Settings = m["payload"]?["settings"]?.DeepClone() as JsonObject };
                await Render();
                break;
            case "didReceiveSettings" when _keys.TryGetValue(id, out var changed): (changed.Look, changed.Settings) = (Look.Of(m["payload"]?["settings"]), m["payload"]?["settings"]?.DeepClone() as JsonObject); await Render(); break;
            case "willDisappear": _keys.Remove(id); await Render(); break;
            case "keyDown" when _keys.TryGetValue(id, out var key): _ = Down(key); break;
            case "keyUp" when _keys.TryGetValue(id, out var up): _ = Up(up); break;
            case "propertyInspectorDidAppear" or "sendToPlugin": _panel = id; await TellPanel(); break;
            case "propertyInspectorDidDisappear": if (_panel == id) _panel = null; break;
        }
    }

    private const int HoldTime = 450, DoubleTime = 280;

    private async Task Down(Key key)
    {
        int press = ++key.Press;
        (key.Down, key.Held) = (true, false);
        if (key.Does("press2") == "none" && key.Does("hold") == "none") { key.Held = true; await Do(key, key.Does("press1")); return; }
        if (key.Does("hold") == "none") return;
        await Task.Delay(HoldTime);
        if (key.Press != press || !key.Down) return;
        key.Held = true;
        await Do(key, key.Does("hold"));
    }

    private DateTime _up;

    private async Task Up(Key key)
    {
        key.Down = false;
        if (key.Held) return;
        if (key.Does("press2") == "none") { await Do(key, key.Does("press1")); return; }
        if (DateTime.UtcNow - _up < TimeSpan.FromMilliseconds(DoubleTime + 120) && _second == key.Id) { (_up, _second) = (default, null); await Do(key, key.Does("press2")); return; }
        (_up, _second) = (DateTime.UtcNow, key.Id);
        int press = key.Press;
        await Task.Delay(DoubleTime);
        if (key.Press != press) return; // the second press came
        _second = null;
        await Do(key, key.Does("press1"));
    }

    private string? _second; // the key that waits for a second press

    private async Task Do(Key key, string what)
    {
        if (what == "none") return;
        string result;
        try
        {
            result = await _chrome.Do(what);
            if (what == "best" && result == "unknown") result = await _chrome.Do("snap"); // an extension from before 1.16
        }
        catch (Exception e) { result = e.Message; }
        Log.Write($"{what}: {result}");
        if (result is not ("ok" or Chrome.Busy)) await WithGate(() => Send(new JsonObject { ["event"] = "showAlert", ["context"] = key.Id }));
    }

    private Task TellPanel() => _panel == null ? Task.CompletedTask
        : Send(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = _panel, ["payload"] = new JsonObject { ["video"] = _chrome.State.Video } });

    private async Task Render()
    {
        var s = _chrome.State;
        foreach (var k in _keys.Values)
        {
            using var block = GameVolume.Block.Use(GameVolume.Block.Of(k.Id));
            bool Beside(int step) => k.Joins && _keys.Values.Any(o => o.Joins && o.Device == k.Device && o.Row == k.Row && o.Column == k.Column + step);
            var art = Art.Key(k.Kind != "video" ? k.Kind : !s.Video || s.Beside ? "snap" : "full", k.Look, s.On(k.Kind), s.Video, Beside(-1), Beside(1));
            if (GameVolume.Movement.Show(k.Id, s.On(k.Kind) ? "on" : "off", "#4fb7e8", Send, s.Video ? 1 : .4, s.On(k.Kind))) { k.Shown = ""; continue; }
            if (art == k.Shown) continue;
            k.Shown = art;
            await Send(new JsonObject { ["event"] = "setImage", ["context"] = k.Id, ["payload"] = new JsonObject { ["image"] = Art.Url(art), ["target"] = 0 } });
        }
        await TellPanel();
    }
}

internal static class Log
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanVideoSnap");
    private static readonly Lock Gate = new();

    public static void Write(string text)
    {
        lock (Gate)
            try
            {
                Directory.CreateDirectory(Dir);
                var path = Path.Combine(Dir, "plugin.log");
                if (new FileInfo(path) is { Exists: true, Length: > 500_000 }) File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\n");
            }
            catch { }
    }
}
