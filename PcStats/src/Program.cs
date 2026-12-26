using System.Diagnostics;
using System.Drawing;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace PcStats;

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
        if (Arg("--test") is { } test)
        {
            // Diagnostic: reads for a few seconds, writes the values and the pictures to a folder.
            var s = new Sensors();
            for (int i = 0; i < int.Parse(Arg("--seconds") ?? "5"); i++) { s.Read(true, Plugin.PingHost); s.TopApps(false); await Task.Delay(1000); }
            foreach (var x in Stat.All) Console.WriteLine($"{x.Id,-9} {x.Text(s[x.Id].Now)} {x.Unit}");
            Console.WriteLine("programs: " + Programs.State().ToJsonString());
            Console.WriteLine($"cpu temperature from: {s.CpuTempFrom ?? "nothing"}, gpu: {s.GpuName}, fps from: {s.FpsFrom ?? "nothing"}");
            Console.WriteLine("cpu: " + string.Join(", ", s.TopApps(false).Select(a => $"{a.Name} {a.Value:0.0}%")) + " | ram: " + string.Join(", ", s.TopApps(true).Select(a => $"{a.Name} {a.Value:0.0} GB")));
            var empty = new JsonObject();
            void Save(string name, string url) => File.WriteAllBytes(Path.Combine(test, name + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            var four = new[] { "cpuLoad", "gpuTemp", "ram", "ping" }.Select(i => Plugin.Show(Stat.Find(i)!, s, empty)).ToList();
            foreach (var style in new[] { "graph", "gauge", "list" }) Save("key-" + style, Art.Key(style, four, null));
            Save("key-temp", Art.Key("graph", new[] { four[1] }, null));
            Save("key-hot", Art.Key("graph", new[] { Plugin.Show(four[1].Stat, s, new JsonObject { ["gpuHot"] = 20 }) }, null));
            Save("key-none", Art.Key("graph", new[] { Plugin.Show(Stat.Find("cpuTemp")!, s, empty) }, null));
            Save("key-details", Art.Key("graph", four, Plugin.Details(four[1].Stat, s)));
            foreach (var style in new[] { "graph", "overview" }) Save("dial-" + style, Art.Dial(style, four, four[0], false, 0, 4, null));
            // The same stat with other values: nothing but the digits may move.
            foreach (var v in new[] { "5", "42", "100" }) { var x = four[0] with { Value = v }; Save("same-key-" + v, Art.Key("graph", new[] { x }, null)); Save("same-gauge-" + v, Art.Key("gauge", new[] { x }, null)); Save("same-dial-" + v, Art.Dial("graph", four, x, false, 0, 4, null)); }
            Save("dial-details", Art.Dial("graph", four, four[0], false, 0, 4, Plugin.Details(four[0].Stat, s)));
            return 0;
        }

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }
}

internal static class Log
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanPcStats");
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
    public required bool Dial { get; init; }
    public JsonObject Settings { get; set; } = new();
    public readonly Dictionary<string, string> Sent = new();
    public bool LayoutSent, Pressed, HoldFired, Turned;
    public int Count, Seq;
    public DateTime LastUp = DateTime.MinValue, DetailsUntil = DateTime.MinValue;
}

/// <summary>PC Stats: temperature, load, speed, FPS, memory, network, ping and disk on a key or a dial.</summary>
internal sealed class Plugin
{
    public const string PingHost = "1.1.1.1";
    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly Sensors _sensors = new();
    private readonly DialStack.StackLink _stack;
    private string? _pi;

    public Plugin(int port, string uuid, string register)
    {
        (_port, _uuid, _register) = (port, uuid, register);
        _stack = new("com.stan.pcstats", m => WithGate(() => HandleAsync(m)), Log.Write);
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = _stack.RunAsync();
        _ = Measure();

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

    /// <summary>Once a second, and only while a key or dial is in sight (nothing is measured behind your back).</summary>
    private async Task Measure()
    {
        while (_ws.State == WebSocketState.Open)
        {
            var next = Task.Delay(1000);
            await WithGate(async () =>
            {
                if (_contexts.Count == 0) return;
                bool ping = _contexts.Values.Any(c => StatsOf(c).Any(s => s.Id == "ping"));
                _sensors.Read(ping, PingHost);
                DialSize.Refresh();
                foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
            });
            await next;
        }
    }

    // ---------- settings: keep in step with DEFAULTS in pi.html ----------

    private static string Str(JsonObject s, string key, string fallback) =>
        s[key] is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? t : fallback;

    private static int Int(JsonObject s, string key, int fallback) =>
        s[key] is JsonValue v ? v.TryGetValue<int>(out var n) ? n : v.TryGetValue<string>(out var t) && int.TryParse(t, out n) ? n : fallback : fallback;

    private static List<Stat> StatsOf(Ctx c)
    {
        var list = (c.Settings["stats"] as JsonArray)?.Select(x => Stat.Find((string?)x)).OfType<Stat>().Distinct().ToList() ?? new();
        if (list.Count == 0) list = new[] { "gpuTemp", "cpuLoad", "gpuLoad", "ram" }.Select(i => Stat.Find(i)!).ToList();
        return Together(c) ? list.Take(4).ToList() : list;
    }

    /// <summary>List and Overview show the first four stats at once.</summary>
    private static bool Together(Ctx c) => Str(c.Settings, "style", "graph") is "list" or "overview";

    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none"
        : Str(c.Settings, key, key switch { "press1" or "tap" => "details", "press2" => c.Dial ? "none" : "next", "hold" or "touchHold" => "taskmgr", _ => "none" });

    /// <summary>Which stat a key or dial shows now; remembered in its settings.</summary>
    private static int IndexOf(Ctx c, List<Stat> stats) => Math.Max(0, stats.FindIndex(s => s.Id == Str(c.Settings, "shown", "")));

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var id = (string?)m["context"];
        var payload = m["payload"] as JsonObject;
        if (id == null) return;
        if (ev == "willAppear")
        {
            var c = _contexts[id] = new Ctx { Id = id, Dial = ((string?)m["action"])?.EndsWith(".dial") == true, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            if (c.Dial && DialSize.EnsureId(c.Settings)) await SaveAsync(c);
            await RenderAsync(c);
            return;
        }
        if (ev == "willDisappear") { _contexts.Remove(id); return; }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (ctx.Dial && DialSize.EnsureId(ctx.Settings)) await SaveAsync(ctx);
                ctx.DetailsUntil = DateTime.MinValue;
                await RenderAsync(ctx);
                break;
            case "keyDown": case "dialDown": OnDown(ctx); break;
            case "keyUp": case "dialUp": await OnUp(ctx); break;
            case "dialRotate":
                if ((bool?)payload?["pressed"] == true) ctx.Turned = true;
                await Step(ctx, Math.Sign((int?)payload?["ticks"] ?? 0));
                break;
            case "touchTap": await Do(ctx, Gesture(ctx, (bool?)payload?["hold"] == true ? "touchHold" : "tap")); break;
            case "stackCancel": ctx.Pressed = ctx.HoldFired = ctx.Turned = false; ctx.Count = 0; ctx.Seq++; break;
            case "propertyInspectorDidAppear": _pi = id; await SendPi(ctx); break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin":
                switch ((string?)payload?["cmd"])
                {
                    case "download": Programs.Download((string?)payload?["program"]); break;
                    case "start": Programs.Start((string?)payload?["program"]); break;
                }
                await SendPi(ctx);
                break;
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
            case "details":
                if (c.DetailsUntil > DateTime.UtcNow) c.DetailsUntil = DateTime.MinValue; // again: back
                else Open(c);
                await RenderAsync(c);
                break;
            case "next": await Step(c, 1); break;
            case "previous": await Step(c, -1); break;
            case "taskmgr":
                try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true })?.Dispose(); }
                catch (Exception e) { Log.Write("task manager: " + e.Message); }
                break;
        }
    }

    private void Open(Ctx c)
    {
        c.DetailsUntil = DateTime.UtcNow.AddSeconds(6);
        if (Current(c).Group == "cpu") _sensors.TopApps(false); // measures from here
    }

    private static Stat Current(Ctx c) { var s = StatsOf(c); return s[IndexOf(c, s)]; }

    private async Task Step(Ctx c, int dir)
    {
        var stats = StatsOf(c);
        if (dir == 0 || stats.Count < 2) return;
        // With all stats in sight, going to the next one goes through their numbers; the first step opens them.
        if (Together(c) && c.DetailsUntil < DateTime.UtcNow) { Open(c); await RenderAsync(c); return; }
        c.Settings["shown"] = stats[((IndexOf(c, stats) + dir) % stats.Count + stats.Count) % stats.Count].Id;
        if (Together(c)) Open(c); else c.DetailsUntil = DateTime.MinValue;
        await SaveAsync(c);
        await RenderAsync(c);
    }

    // ---------- drawing ----------

    private static readonly Color Good = ColorTranslator.FromHtml("#43C463"), Warm = ColorTranslator.FromHtml("#FF9F2E"), HotColor = ColorTranslator.FromHtml("#FF4545"), None = Color.FromArgb(90, 94, 104);

    public static Shown Show(Stat s, Sensors sensors, JsonObject settings)
    {
        var h = sensors[s.Id];
        var values = h.Values;
        var color = ColorTranslator.FromHtml(s.Color);
        bool hot = false;
        if (h.Now is not { } v) color = None;
        else if (s.Temp)
        {
            // An X3D runs warmer than a graphics card under load, so each has its own limits.
            int warm = Int(settings, s.Group + "Warm", s.Group == "cpu" ? 75 : 70), top = Int(settings, s.Group + "Hot", s.Group == "cpu" ? 88 : 83);
            hot = v >= top;
            color = hot ? HotColor : v >= warm ? Warm : Good;
        }
        else if (s.Id is "ram" or "vram" && v >= 93) { hot = true; color = HotColor; }
        double max = s.Top(values);
        return new Shown(s, s.Text(h.Now), h.Now == null ? "" : s.Unit == "Mb" ? "Mb/s" : s.Unit, color, values, Math.Clamp((h.Now ?? 0) / max, 0, 1), hot);
    }

    /// <summary>What a click shows for a few seconds: the numbers behind the stat, or the apps that use it.</summary>
    public static List<(string Left, string Right)> Details(Stat s, Sensors x)
    {
        string V(string id) { var t = Stat.Find(id)!; var v = x[id].Now; return v == null ? "–" : t.Text(v) + (t.Unit is "°" or "%" ? t.Unit : " " + t.Unit); }
        string Gb(ulong b) => (b / 1073741824.0).ToString("0.0");
        double[] h = x[s.Id].Values;
        switch (s.Group)
        {
            case "cpu" when s.Id == "cpuTemp" && x.CpuTempFrom == null: return new() { ("See Sources", ""), ("in the settings", "") };
            case "cpu":
                var rows = new List<(string, string)> { (V("cpuLoad"), V("cpuClock")) };
                rows.AddRange(x.TopApps(false).Take(3).Select(a => (a.Name, a.Value.ToString("0") + "%")));
                return rows;
            case "gpu": return new() { ("Load", V("gpuLoad")), ("Power", V("gpuPower")), ("VRAM", $"{Gb(x.VramUsed)} GB"), s.Temp ? ("Highest", s.Text(x[s.Id].Top) + "°") : ("Fan", V("gpuFan")) };
            case "ram":
                var ram = new List<(string, string)> { ("Used", $"{Gb(x.RamUsed)} / {x.RamTotal / 1073741824.0:0} GB") };
                ram.AddRange(x.TopApps(true).Select(a => (a.Name, a.Value.ToString("0.0"))));
                return ram;
            case "net": return new() { ("Down", V("netDown") + "/s"), ("Up", V("netUp") + "/s"), ("Highest", s.Text(x[s.Id].Top) + " Mb/s") };
            case "disk":
                var disk = new List<(string, string)> { ("Now", $"{x.DiskMb:0} MB/s") };
                foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Take(3)) disk.Add((d.Name[..2] + " free", $"{d.AvailableFreeSpace / 1073741824.0:0} GB"));
                return disk;
            case "fps" when h.Length == 0: return new() { x.FpsFrom == null ? ("See Sources", "") : ("No game running", "") };
            default: return h.Length == 0 ? new() { ("No answer", "") } : new() { ("Average", s.Text(h.Average())), ("Lowest", s.Text(h.Min())), ("Highest", s.Text(h.Max())) };
        }
    }

    private async Task RenderAsync(Ctx c)
    {
        var stats = StatsOf(c);
        int at = IndexOf(c, stats);
        List<(string, string)>? details = DateTime.UtcNow < c.DetailsUntil ? Details(stats[at], _sensors) : null;
        var now = Show(stats[at], _sensors, c.Settings);
        string style = Str(c.Settings, "style", "graph");
        if (!c.Dial)
        {
            // In the list all of them, otherwise the one that is shown.
            var list = style == "list" ? stats.Take(4).Select(s => Show(s, _sensors, c.Settings)).ToList() : new List<Shown> { now };
            if (style == "list" && details != null) list[0] = now;
            var image = Art.Key(style, list, details);
            if (c.Sent.GetValueOrDefault("key") == image) return;
            c.Sent["key"] = image;
            await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
            return;
        }
        if (!c.LayoutSent)
        {
            c.LayoutSent = true;
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = "layouts/canvas.json" } });
        }
        bool panel = DialSize.IsPanel(c.Settings);
        var all = style == "overview" ? stats.Take(4).Select(s => Show(s, _sensors, c.Settings)).ToList() : new List<Shown>();
        var payload = new JsonObject();
        void Put(string key, string value) { if (c.Sent.GetValueOrDefault(key) != value) { c.Sent[key] = value; payload[key] = new JsonObject { ["value"] = value }; } }
        Put("canvas", Art.Dial(style, all, now, panel, at, stats.Count, details));
        Put("ring", PanelArt.Ring(Str(c.Settings, "ring", "app") == "off" ? null : ColorTranslator.ToHtml(now.Color), panel));
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private Task SendPi(Ctx c) => _pi != c.Id ? Task.CompletedTask : SendAsync(new JsonObject
    {
        ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
        ["payload"] = new JsonObject
        {
            ["cpuTemp"] = _sensors.CpuTempFrom, ["gpu"] = _sensors.HasGpu ? _sensors.GpuName : null, ["fps"] = _sensors.FpsFrom, ["programs"] = Programs.State(),
            ["size"] = DialSize.Effective(c.Settings), ["stacked"] = DialStack.StackLink.Stacked(c.Id),
            ["all"] = new JsonArray(Stat.All.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name }).ToArray()),
        },
    });
}
