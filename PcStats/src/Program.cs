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
        if (Arg("--compare") is { } seconds)
        {
            // Diagnostic: a line per second, to lay beside Task Manager.
            var s = new Sensors();
            for (int i = 0; i < int.Parse(seconds); i++)
            {
                await Task.Delay(1000);
                s.Read(false, Plugin.PingHost);
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} cpu utility {s._counters.Both.Utility:0.0} time {s._counters.Both.Time:0.0} | ram {s["ram"].Now:0.0}% {s.RamUsed / 1073741824.0:0.0} GB | gpu {s["gpuLoad"].Now}% {s["gpuTemp"].Now} | down {s["netDown"].Now:0.00} up {s["netUp"].Now:0.00}");
                Console.WriteLine("   " + string.Join(", ", s.Apps.Read().OrderByDescending(a => a.Memory).Take(5).Select(a => $"{a.Name} {Apps.Size(a.Memory)}")));
                Console.Out.Flush();
            }
            return 0;
        }
        DialSize.Logger = Log.Write;
        if (Arg("--assets") is { } dir) { Art.WriteAssets(dir); return 0; }
        if (Arg("--test") is { } test)
        {
            // Diagnostic: reads for a few seconds, writes the values and the pictures to a folder.
            var s = new Sensors();
            for (int i = 0; i < int.Parse(Arg("--seconds") ?? "5"); i++) { s.Read(true, Plugin.PingHost); s.TopApps(false); await Task.Delay(1000); }
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 20; i++) s.Read(false, Plugin.PingHost);
            Console.WriteLine($"one measurement takes {clock.Elapsed.TotalMilliseconds / 20:0.0} ms");
            clock.Restart();
            for (int i = 0; i < 20; i++) s.Apps.Read(true);
            Console.WriteLine($"all programs take {clock.Elapsed.TotalMilliseconds / 20:0.0} ms");
            await Task.Delay(1000); s.Read(true, Plugin.PingHost); s.Apps.Read();
            foreach (var x in Stat.All) Console.WriteLine($"{x.Id,-9} {x.Text(s[x.Id].Now)} {x.Unit}");
            Console.WriteLine("programs: " + Programs.State().ToJsonString());
            Console.WriteLine($"cpu temperature from: {s.CpuTempFrom ?? "nothing"}, gpu: {s.GpuName}, fps from: {s.FpsFrom ?? "nothing"}");
            Console.WriteLine("cpu: " + string.Join(", ", s.TopApps(false).Select(a => $"{a.Name} {a.Value:0.0}%")) + " | ram: " + string.Join(", ", s.TopApps(true).Select(a => $"{a.Name} {a.Value:0.0} GB")));
            var empty = new JsonObject();
            void Save(string name, string url) => File.WriteAllBytes(Path.Combine(test, name + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            var four = new[] { "cpuLoad", "gpuTemp", "ram", "ping" }.Select(i => Plugin.Show(Stat.Find(i)!, s, empty)).ToList();
            foreach (var style in new[] { "graph", "small", "gauge", "list" }) Save("key-" + style, Art.Key(style, four, null));
            Save("key-temp", Art.Key("graph", new[] { four[1] }, null));
            Save("key-hot", Art.Key("graph", new[] { Plugin.Show(four[1].Stat, s, new JsonObject { ["gpuHot"] = 20 }) }, null));
            Save("key-none", Art.Key("graph", new[] { Plugin.Show(Stat.Find("cpuTemp")!, s, empty) }, null));
            Save("key-details", Art.Key("graph", four, Plugin.Details(four[1].Stat, s)));
            foreach (var style in new[] { "graph", "overview" }) Save("dial-" + style, Art.Dial(style, four, four[0], false, 0, 4, null));
            Plugin.TestXl(test, s, Save);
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
    /// <summary>The last part of the action: "dial", "key", "wide", "history" or "programs".</summary>
    public required string Kind { get; init; }
    public bool Dial => Kind is "dial" or "history" or "programs";
    /// <summary>Where a key sits; null when Stream Deck does not say (in a multi action).</summary>
    public (string Device, int Row, int Column)? Place;
    public JsonObject Settings { get; set; } = new();
    public readonly Dictionary<string, string> Sent = new();
    public bool LayoutSent, Pressed, HoldFired, Turned;
    public int Count, Seq;
    public readonly DialStack.DoubleTap Taps = new();
    public DateTime LastUp = DateTime.MinValue, DetailsUntil = DateTime.MinValue;

    // The programs dial.
    public List<App> List = new();
    public string? Chosen;
    public App? Asking;
    public string? Note;
    public bool Answering;
    public DateTime ListAt = DateTime.MinValue, TurnedAt = DateTime.MinValue, AskedAt = DateTime.MinValue, NoteUntil = DateTime.MinValue;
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
        _background = File.Exists(BackgroundFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(BackgroundFile) < TimeSpan.FromDays(14);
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

    /// <summary>Once a second, and only while a key or dial is in sight (nothing is measured behind your back).</summary>
    private async Task Measure()
    {
        while (_ws.State == WebSocketState.Open)
        {
            var next = Task.Delay(1000);
            await WithGate(async () =>
            {
                // The history dials also show what happened while you were on another page.
                if (_contexts.Count == 0 && !_background) return;
                bool ping = _contexts.Values.Any(c => StatsOf(c).Any(s => s.Id == "ping"));
                _sensors.Read(ping, PingHost);
                DialSize.Refresh();
                foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
            });
            await next;
        }
    }

    /// <summary>Measuring goes on out of sight from the moment a history dial was seen, also after a restart, until none was seen for two weeks.</summary>
    private bool _background;
    private static readonly string BackgroundFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanPcStats", "history-dial-seen");

    private void KeepMeasuring()
    {
        if (_background) return;
        _background = true;
        try { Directory.CreateDirectory(Path.GetDirectoryName(BackgroundFile)!); File.WriteAllText(BackgroundFile, ""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("history: " + e.Message); }
    }

    // ---------- settings: keep in step with DEFAULTS in pi.html ----------

    private static string Str(JsonObject s, string key, string fallback) =>
        s[key] is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? t : fallback;

    private static int Int(JsonObject s, string key, int fallback) =>
        s[key] is JsonValue v ? v.TryGetValue<int>(out var n) ? n : v.TryGetValue<string>(out var t) && int.TryParse(t, out n) ? n : fallback : fallback;

    private static string? Id(JsonNode? x) => x is JsonValue v && v.TryGetValue<string>(out var id) ? id : null;

    /// <summary>What came after 1.2.1 has the new colors; a key or dial from before keeps its own.</summary>
    private static bool IsNew(Ctx c) => c.Kind is not ("dial" or "key") || c.Kind == "key" && Str(c.Settings, "style", "graph") == "small";

    private static List<Stat> StatsOf(Ctx c)
    {
        var list = (c.Settings["stats"] as JsonArray)?.Select(x => Stat.Find(Id(x))).OfType<Stat>().Distinct().ToList() ?? new();
        if (c.Kind == "wide") return new() { list.Count > 0 ? list[0] : Stat.Find("cpuLoad")! };
        if (c.Kind == "history") return new() { Stat.Find(Str(c.Settings, "show", "cpu") switch { "gpu" => "gpuLoad", "net" => "netDown", _ => "cpuLoad" })! };
        if (list.Count == 0) list = new[] { "gpuTemp", "cpuLoad", "gpuLoad", "ram" }.Select(i => Stat.Find(i)!).ToList();
        return Together(c) ? list.Take(4).ToList() : list;
    }

    /// <summary>List and Overview show the first four stats at once.</summary>
    private static bool Together(Ctx c) => c.Kind is "dial" or "key" && Str(c.Settings, "style", "graph") is "list" or "overview";

    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none"
        : Str(c.Settings, key, c.Kind == "programs" ? key switch { "press1" or "tap" => "focus", "hold" or "touchHold" => "close", _ => "none" }
            : key switch { "press1" or "tap" => "details", "press2" => c.Kind == "key" ? "next" : "none", "hold" or "touchHold" => "taskmgr", _ => "none" });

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
            var c = _contexts[id] = new Ctx { Id = id, Kind = ((string?)m["action"])?.Split('.').Last() ?? "key", Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            if (payload?["coordinates"] is JsonObject at && (bool?)payload["isInMultiAction"] != true)
                c.Place = ((string?)m["device"] ?? "", (int?)at["row"] ?? 0, (int?)at["column"] ?? 0);
            if (c.Kind == "history") KeepMeasuring();
            if (c.Kind == "wide") { PairSoon(); return; }
            if (c.Dial && DialSize.EnsureId(c.Settings)) await SaveAsync(c);
            await RenderAsync(c);
            return;
        }
        if (ev == "willDisappear")
        {
            if (!_contexts.Remove(id, out var gone)) return;
            gone.Taps.Cancel();
            if (gone.Kind == "wide") PairSoon();
            return;
        }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (ctx.Dial && DialSize.EnsureId(ctx.Settings)) await SaveAsync(ctx);
                ctx.DetailsUntil = DateTime.MinValue;
                ctx.ListAt = DateTime.MinValue;
                if (ctx.Kind == "wide")
                {
                    // One wide key has one set of settings, whichever half you change.
                    if (OtherHalf(ctx) is { } other && !JsonNode.DeepEquals(other.Settings, ctx.Settings)) { other.Settings = (JsonObject)ctx.Settings.DeepClone(); await SaveAsync(other); }
                    PairSoon();
                }
                await RenderAsync(ctx);
                break;
            case "keyDown": case "dialDown": OnDown(ctx); break;
            case "keyUp": case "dialUp": await OnUp(ctx); break;
            case "dialRotate":
                if ((bool?)payload?["pressed"] == true) ctx.Turned = true;
                if (ctx.Kind == "programs") await Choose(ctx, (int?)payload?["ticks"] ?? 0);
                else if (ctx.Kind == "history") await Longer(ctx, Math.Sign((int?)payload?["ticks"] ?? 0));
                else await Step(ctx, Math.Sign((int?)payload?["ticks"] ?? 0));
                break;
            case "touchTap" when ctx.Asking != null:
                // The two buttons on the screen; a long touch is the one that asked, so it answers nothing.
                if ((bool?)payload?["hold"] != true) await Answer(ctx, ((payload?["tapPos"] as JsonArray)?[0]?.GetValue<double>() ?? 0) > 100);
                break;
            case "touchTap":
                if ((bool?)payload?["hold"] == true) { ctx.Taps.Cancel(); await Do(ctx, Gesture(ctx, "touchHold")); }
                else await ctx.Taps.Tap(() => Do(ctx, Gesture(ctx, "tap")), Gesture(ctx, "tap2") == "none" ? null : () => Do(ctx, Gesture(ctx, "tap2")), WithGate);
                break;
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
        c.Answering = c.Asking != null;
        if (c.Answering) { c.Turned = false; c.Count = 0; c.Seq++; return; }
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
        if (c.Answering) { c.Answering = false; await Answer(c, true); return; }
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
            case "focus": await Focus(c); break;
            case "close": await Ask(c); break;
            case "sort":
                c.Settings["sort"] = ByCpu(c) ? "memory" : "cpu";
                (c.Chosen, c.ListAt) = (null, DateTime.MinValue);
                await SaveAsync(c);
                await RenderAsync(c);
                break;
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

    // ---------- the wide key ----------

    private readonly Dictionary<string, (string Left, string Right)> _pairs = new();
    private int _pairing;

    private Ctx? OtherHalf(Ctx c) => _pairs.TryGetValue(c.Id, out var p) ? _contexts.GetValueOrDefault(p.Left == c.Id ? p.Right : p.Left) : null;

    /// <summary>Keys of a page come one by one: look at them once they are all there.</summary>
    private void PairSoon()
    {
        int turn = ++_pairing;
        _ = Task.Delay(120).ContinueWith(_ => WithGate(async () =>
        {
            if (turn != _pairing) return;
            _pairs.Clear();
            var wide = _contexts.Values.Where(c => c.Kind == "wide").ToList();
            foreach (var (left, right) in Pairs(wide.Where(c => c.Place != null).Select(c => (c.Id, c.Place!.Value, Id((c.Settings["stats"] as JsonArray)?.FirstOrDefault()))).ToList()))
            {
                _pairs[left] = _pairs[right] = (left, right);
                var (l, r) = (_contexts[left], _contexts[right]);
                if (JsonNode.DeepEquals(l.Settings, r.Settings)) continue;
                // A new half takes over what the other one shows.
                var (from, to) = l.Settings["stats"] == null && r.Settings["stats"] != null ? (r, l) : (l, r);
                to.Settings = (JsonObject)from.Settings.DeepClone();
                await SaveAsync(to);
            }
            foreach (var c in wide) await RenderAsync(c);
            if (_pi != null && _contexts.TryGetValue(_pi, out var open) && open.Kind == "wide") await SendPi(open);
        }));
    }

    /// <summary>
    /// Which wide keys belong together: neighbours in a row that show the same, from left to right. A key without a stat of its
    /// own (new) goes with the one beside it.
    /// </summary>
    public static List<(string Left, string Right)> Pairs(List<(string Id, (string Device, int Row, int Column) At, string? Stat)> keys)
    {
        var pairs = new List<(string, string)>();
        var free = keys.OrderBy(k => k.At.Device, StringComparer.Ordinal).ThenBy(k => k.At.Row).ThenBy(k => k.At.Column).ToList();
        foreach (bool loose in new[] { false, true })
            for (int i = 0; i + 1 < free.Count; i++)
            {
                var (a, b) = (free[i], free[i + 1]);
                if (a.At.Device != b.At.Device || a.At.Row != b.At.Row || a.At.Column + 1 != b.At.Column) continue;
                if (!(loose ? a.Stat == null || b.Stat == null : a.Stat != null && a.Stat == b.Stat)) continue;
                pairs.Add((a.Id, b.Id));
                free.RemoveRange(i--, 2);
            }
        return pairs;
    }

    // ---------- the history dial ----------

    private static readonly int[] Spans = { 1, 5, 30 };

    private static int SpanOf(Ctx c) => Int(c.Settings, "span", 5) is var m && Spans.Contains(m) ? m : 5;

    private async Task Longer(Ctx c, int dir)
    {
        int next = Spans[Math.Clamp(Array.IndexOf(Spans, SpanOf(c)) + dir, 0, Spans.Length - 1)];
        c.DetailsUntil = DateTime.MinValue;
        if (next != SpanOf(c)) { c.Settings["span"] = next; await SaveAsync(c); }
        await RenderAsync(c);
    }

    public static string HistoryArt(string show, int minutes, Sensors s, bool panel, double now)
    {
        string time = minutes + " min";
        double span = minutes * 60;
        List<List<(double, double)>> Of(string id) => s[id].Lines(span, now);
        if (show == "net")
        {
            Color down = ColorTranslator.FromHtml(Stat.Find("netDown")!.Color), up = ColorTranslator.FromHtml("#8FA0FF");
            var (d, u) = (Of("netDown"), Of("netUp"));
            double max = Math.Max(10, d.Concat(u).SelectMany(x => x).Select(p => p.Item2).DefaultIfEmpty().Max() * 1.05);
            return Art.Network(Stat.Find("netDown")!.Text(s["netDown"].Now) + " Mb", Stat.Find("netUp")!.Text(s["netUp"].Now) + " Mb", time, down, up,
                new Art.Line[] { new(up, 1.8f, u, max), new(down, 2.4f, d, max) }, panel);
        }
        string load = show == "gpu" ? "gpuLoad" : "cpuLoad", temp = show == "gpu" ? "gpuTemp" : "cpuTemp";
        var warm = Color.FromArgb(255, 184, 77);
        return Art.Trend(show == "gpu" ? "GPU" : "CPU", s[load].Now is { } v ? $"{v:0}%" : "–", s[temp].Now is { } t ? $"{t:0}°" : null, time, warm,
            new Art.Line[] { new(warm, 1.6f, Of(temp), 100), new(ColorTranslator.FromHtml(Stat.Find(load)!.Color), 2.4f, Of(load), 100) }, panel);
    }

    // ---------- the programs dial ----------

    private static bool ByCpu(Ctx c) => Str(c.Settings, "sort", "memory") == "cpu";

    private static readonly TimeSpan AskTime = TimeSpan.FromSeconds(6);

    private static int ChosenAt(Ctx c) => Math.Max(0, c.List.FindIndex(a => a.Key == c.Chosen));

    /// <summary>The heaviest programs that you can close. While you choose, the order stays as it is.</summary>
    private void Refresh(Ctx c)
    {
        var now = DateTime.UtcNow;
        if (c.Asking != null || now - c.TurnedAt < TimeSpan.FromSeconds(4) || now - c.ListAt < TimeSpan.FromSeconds(1.9)) return;
        if (now - c.TurnedAt > TimeSpan.FromSeconds(15)) c.Chosen = null; // back to the heaviest
        c.ListAt = now;
        c.List = Heaviest(_sensors.Apps.Read(), ByCpu(c));
    }

    public static List<App> Heaviest(List<App> all, bool cpu) =>
        all.Where(a => a.Own && a.Memory > 20 * 1048576.0).OrderByDescending(a => cpu ? a.Cpu : a.Memory).ThenByDescending(a => a.Memory).Take(12).ToList();

    private async Task Choose(Ctx c, int ticks)
    {
        if (c.Asking != null) { await Answer(c, false); return; }
        if (c.List.Count == 0 || ticks == 0) return;
        int at = Math.Clamp(ChosenAt(c) + ticks, 0, c.List.Count - 1);
        (c.Chosen, c.TurnedAt, c.NoteUntil) = (c.List[at].Key, DateTime.UtcNow, DateTime.MinValue);
        await RenderAsync(c);
    }

    /// <summary>The chosen program as it is now, null when it is gone.</summary>
    private App? Fresh(string? key) => _sensors.Apps.Read(true).FirstOrDefault(a => a.Key == key && a.Own);

    private App? ChosenApp(Ctx c) => c.List.Count == 0 ? null : c.List[ChosenAt(c)];

    private async Task Say(Ctx c, string text)
    {
        (c.Note, c.NoteUntil) = (text, DateTime.UtcNow.AddSeconds(2.5));
        await RenderAsync(c);
    }

    private async Task Focus(Ctx c)
    {
        if (ChosenApp(c) is not { } chosen) return;
        (c.Chosen, c.TurnedAt) = (chosen.Key, DateTime.UtcNow);
        if (Fresh(chosen.Key) is not { } app) { await Say(c, "Already closed"); return; }
        var windows = Apps.WindowsOf(app);
        if (windows.Count == 0) { await Say(c, "No window open"); return; }
        Apps.Show(windows[0]);
    }

    private async Task Ask(Ctx c)
    {
        if (ChosenApp(c) is not { } app) return;
        (c.Asking, c.AskedAt, c.Chosen, c.DetailsUntil) = (app, DateTime.UtcNow, app.Key, DateTime.MinValue);
        Log.Write($"close {app.Name}? asked");
        await RenderAsync(c);
    }

    private async Task Answer(Ctx c, bool close)
    {
        if (c.Asking is not { } asked) return;
        c.Asking = null;
        c.TurnedAt = DateTime.UtcNow;
        if (!close) { await RenderAsync(c); return; }
        if (Fresh(asked.Key) is not { } app) { await Say(c, "Already closed"); return; }
        bool window = Apps.WindowsOf(app).Count > 0;
        Log.Write($"close {app.Name} ({app.Key}), {(window ? "asked its windows" : "no window, ended")}");
        if (window) Apps.AskToClose(app); else Apps.End(app);
        await Say(c, "Closing…");
        _ = Watch(c, app.Key, window);
    }

    /// <summary>Follows a program that was asked to close. One that asks something itself (save?) is left alone and brought to the front.</summary>
    private async Task Watch(Ctx c, string key, bool window)
    {
        int without = 0;
        for (int i = 1; ; i++)
        {
            await Task.Delay(500);
            bool done = false;
            await WithGate(async () =>
            {
                var app = Fresh(key);
                if (app == null) { done = true; (c.ListAt, c.TurnedAt, c.NoteUntil, c.Chosen) = (DateTime.MinValue, DateTime.MinValue, DateTime.MinValue, null); await RenderAsync(c); return; }
                var windows = Apps.WindowsOf(app);
                without = windows.Count == 0 ? without + 1 : 0;
                // Without a window for five seconds it stays behind beside the clock, as Discord does: end that too.
                if (window && without == 10) { Log.Write($"close {app.Name}: still there without a window, ended"); Apps.End(app); }
                if (i < 16) { (c.Note, c.NoteUntil) = ("Closing…", DateTime.UtcNow.AddSeconds(2.5)); return; }
                done = true;
                if (windows.Count > 0) Apps.Show(windows[0]);
                await Say(c, windows.Count > 0 ? "Still open" : "Not allowed to close");
            });
            if (done) return;
        }
    }

    // ---------- drawing ----------

    private static readonly Color Good = ColorTranslator.FromHtml("#43C463"), Warm = ColorTranslator.FromHtml("#FF9F2E"), HotColor = ColorTranslator.FromHtml("#FF4545"), None = Color.FromArgb(90, 94, 104);

    public static Shown Show(Stat s, Sensors sensors, JsonObject settings, bool newColors = false)
    {
        var h = sensors[s.Id];
        var values = h.Values;
        var color = ColorTranslator.FromHtml(newColors ? s.NewColor : s.Color);
        bool hot = false, warmNow = false;
        if (h.Now is not { } v) color = None;
        else if (s.Temp)
        {
            // An X3D runs warmer than a graphics card under load, so each has its own limits.
            int warm = Int(settings, s.Group + "Warm", s.Group == "cpu" ? 75 : 70), top = Int(settings, s.Group + "Hot", s.Group == "cpu" ? 88 : 83);
            hot = v >= top;
            warmNow = !hot && v >= warm;
            color = hot ? HotColor : v >= warm ? Warm : Good;
        }
        else if (s.Id is "ram" or "vram" && v >= 93) { hot = true; color = HotColor; }
        double max = s.Top(values);
        return new Shown(s, s.Text(h.Now), h.Now == null ? "" : s.Unit == "Mb" ? "Mb/s" : s.Unit, color, values, Math.Clamp((h.Now ?? 0) / max, 0, 1), hot, warmNow);
    }

    /// <summary>What a click shows for a few seconds: the numbers behind the stat, or the apps that use it.</summary>
    public static List<(string Left, string Right)> Details(Stat s, Sensors x, bool brief = false)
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
                var ram = new List<(string, string)> { ("Used", brief ? $"{Gb(x.RamUsed)} GB" : $"{Gb(x.RamUsed)} / {x.RamTotal / 1073741824.0:0} GB") };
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

    private Task SendImage(Ctx c, string image)
    {
        if (c.Sent.GetValueOrDefault("key") == image) return Task.CompletedTask;
        c.Sent["key"] = image;
        return SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    private async Task RenderAsync(Ctx c)
    {
        using var block = GameVolume.Block.Use(GameVolume.Block.Of(c.Id));
        if (OtherHalf(c) is { } other)
        {
            // Drawn once for both, so the two halves always fit.
            var (left, right) = _pairs[c.Id].Left == c.Id ? (c, other) : (other, c);
            var stat = StatsOf(left)[0];
            var until = left.DetailsUntil > right.DetailsUntil ? left.DetailsUntil : right.DetailsUntil;
            var (l, r) = Art.WideKey(Show(stat, _sensors, left.Settings, true), DateTime.UtcNow < until ? Details(stat, _sensors, true) : null, Look.Of(left.Settings));
            await SendImage(left, l);
            await SendImage(right, r);
            return;
        }
        var stats = StatsOf(c);
        int at = IndexOf(c, stats);
        List<(string, string)>? details = DateTime.UtcNow < c.DetailsUntil ? Details(stats[at], _sensors) : null;
        var now = Show(stats[at], _sensors, c.Settings, IsNew(c));
        string style = Str(c.Settings, "style", "graph");
        if (!c.Dial && Calm.Is(c.Settings)) { await SendImage(c, Calm.Key(stats[at], _sensors, c.Settings, details != null)); return; }
        if (!c.Dial)
        {
            // In the list all of them, otherwise the one that is shown.
            var list = style == "list" ? stats.Take(4).Select(s => Show(s, _sensors, c.Settings)).ToList() : new List<Shown> { now };
            if (style == "list" && details != null) list[0] = now;
            var image = Art.Key(c.Kind == "wide" ? "alone" : style, list, details, Look.Of(c.Settings));
            await SendImage(c, image);
            return;
        }
        if (BoldDial.On(c.Id, c.Settings))
        {
            c.LayoutSent = false; c.Sent.Clear(); // for when it gets its own look back
            BoldDial.Show(c.Id, c.Settings, SendAsync, BoldOf(c, stats, at, now, details));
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
        var ring = now.Color;
        if (c.Kind == "programs")
        {
            if (c.Asking != null && DateTime.UtcNow - c.AskedAt > AskTime) c.Asking = null; // no answer is no
            Refresh(c);
            ring = c.Asking != null ? HotColor : Art.ProgramColor;
            bool cpu = ByCpu(c);
            Put("canvas", c.Asking is { } app ? Art.AskClose(app.Name, Apps.WindowsOf(app).Count == 0, panel)
                : Art.ProgramList(c.List.Select(a => (a.Name, cpu ? a.Cpu.ToString("0.0") + "%" : Apps.Size(a.Memory))).ToList(), ChosenAt(c), DateTime.UtcNow < c.NoteUntil ? c.Note : null, panel));
        }
        else if (c.Kind == "history")
        {
            ring = ColorTranslator.FromHtml(now.Stat.Color);
            Put("canvas", details != null ? Art.Dial(style, all, now, panel, 0, 1, details)
                : HistoryArt(Str(c.Settings, "show", "cpu"), SpanOf(c), _sensors, panel, Environment.TickCount64 / 1000.0));
        }
        else Put("canvas", Art.Dial(style, all, now, panel, at, stats.Count, details));
        Put("ring", PanelArt.Ring(Str(c.Settings, "ring", "app") == "off" ? null : ColorTranslator.ToHtml(ring), panel));
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private BoldModel BoldOf(Ctx c, IReadOnlyList<Stat> stats, int at, Shown now, List<(string, string)>? details)
    {
        if (c.Kind == "programs")
        {
            if (c.Asking != null && DateTime.UtcNow - c.AskedAt > AskTime) c.Asking = null;
            Refresh(c);
            bool cpu = ByCpu(c);
            return c.Asking is { } app ? Bold.Ask(app.Name, Apps.WindowsOf(app).Count == 0)
                : Bold.Programs(c.List.Select(a => (a.Name, cpu ? a.Cpu.ToString("0.0") + "%" : Apps.Size(a.Memory), (double)(cpu ? a.Cpu : a.Memory))).ToList(), ChosenAt(c), DateTime.UtcNow < c.NoteUntil ? c.Note : null);
        }
        if (details != null) return Bold.Details(now.Color, details);
        if (c.Kind == "history") return Bold.History(Str(c.Settings, "show", "cpu"), SpanOf(c), _sensors, Environment.TickCount64 / 1000.0);
        return Str(c.Settings, "style", "graph") == "overview" ? Bold.Overview(stats.Take(4).Select(s => Show(s, _sensors, c.Settings)).ToList()) : Bold.One(now, at, stats.Count);
    }

    /// <summary>Diagnostic: the wide keys and the dials with half an hour of made-up values, and the pairing.</summary>
    public static void TestXl(string dir, Sensors real, Action<string, string> save)
    {
        var s = new Sensors();
        const double now = 100_000;
        static double wave(double t, double a, double b) => Math.Sin(t / a) + .6 * Math.Sin(t / b + 2);
        for (int i = History.Longest; i >= 0; i--)
        {
            double t = now - i;
            if (i is > 700 and < 900) continue; // the PC slept
            void Add(string id, double v) => s[id].Add(Math.Max(0, v), t);
            Add("cpuLoad", 30 + 14 * wave(t, 7, 3) + 10 * wave(t, 160, 71)); Add("cpuTemp", 61 + 4 * wave(t, 90, 31)); Add("gpuLoad", 55 + 20 * wave(t, 9, 4)); Add("gpuTemp", 58 + 3 * wave(t, 120, 50));
            Add("ram", 45 + 2 * wave(t, 20, 9)); Add("fps", 144 + 8 * wave(t, 5, 2)); Add("netDown", 60 + 30 * wave(t, 8, 3)); Add("netUp", 12 + 4 * wave(t, 11, 5));
        }
        foreach (var id in new[] { "cpuLoad", "ram", "gpuLoad", "fps", "netDown" })
        {
            var (l, r) = Art.WideKey(Show(Stat.Find(id)!, s, new(), true), null, new Look());
            save($"wide-{id}-1", l); save($"wide-{id}-2", r);
        }
        var (dl, dr) = Art.WideKey(Show(Stat.Find("ram")!, real, new()), Details(Stat.Find("ram")!, real, true), new Look());
        save("wide-details-1", dl); save("wide-details-2", dr);
        foreach (var show in new[] { "cpu", "gpu", "net" }) foreach (int m in Spans) save($"history-{show}-{m}", HistoryArt(show, m, s, false, now));
        save("history-real", HistoryArt("cpu", 1, real, false, Environment.TickCount64 / 1000.0));
        var list = Heaviest(real.Apps.Read(), false);
        var rows = list.Select(a => (a.Name, Apps.Size(a.Memory))).ToList();
        foreach (int i in new[] { 0, 1, rows.Count - 1 }) save("programs-" + i, Art.ProgramList(rows, i, null, false));
        save("programs-note", Art.ProgramList(rows, 1, "Closing…", false));
        // Every look with every style, normal and too hot.
        var hot = new JsonObject { ["gpuWarm"] = 20, ["gpuHot"] = 30 };
        foreach (var (name, look) in new[] { ("border", new Look()), ("plain", new Look("icon")), ("dark", new Look("color", "#7a1f5c")), ("light", new Look("color", "#f0d060")) })
        {
            foreach (var style in new[] { "graph", "small", "gauge", "list" })
                save($"look-{name}-{style}", Art.Key(style, new[] { "cpuLoad", "gpuTemp", "ram", "netDown" }.Select(i => Show(Stat.Find(i)!, s, hot, true)).ToList(), null, look));
            save($"look-{name}-hot", Art.Key("graph", new[] { Show(Stat.Find("gpuTemp")!, s, hot, true) }, null, look));
            save($"look-{name}-warm", Art.Key("small", new[] { Show(Stat.Find("gpuTemp")!, s, new JsonObject { ["gpuWarm"] = 40 }, true) }, null, look));
            save($"look-{name}-alone", Art.Key("alone", new[] { Show(Stat.Find("netDown")!, s, hot, true) }, null, look));
            foreach (var parts in new[] { "number", "graph" }) save($"look-{name}-{parts}", Art.Key("graph", new[] { Show(Stat.Find("cpuLoad")!, s, hot, true) }, null, look with { Parts = parts }));
            foreach (var parts in new[] { "both", "graph" })
            {
                var (l, r) = Art.WideKey(Show(Stat.Find("netDown")!, s, hot, true), null, look with { Parts = parts });
                save($"look-{name}-wide-{parts}-1", l); save($"look-{name}-wide-{parts}-2", r);
            }
        }
        foreach (var tone in new[] { "", "less", "none" })
        {
            var look = new JsonObject { [BoldDial.ColorKey] = tone };
            void Bolds(string name, BoldModel m) { using var b = BoldDial.Still(look, m); save($"bold{tone}-{name}", Art.Url(b)); }
            var some = new[] { "cpuLoad", "gpuLoad", "ram", "gpuPower" }.Select(i => Show(Stat.Find(i)!, real, new())).ToList();
            Bolds("one", Bold.One(Show(Stat.Find("gpuTemp")!, s, new()), 0, 4)); Bolds("overview", Bold.Overview(some)); Bolds("history-cpu", Bold.History("cpu", 5, s, now)); Bolds("history-net", Bold.History("net", 5, s, now));
            Bolds("programs", Bold.Programs(list.Select(a => (a.Name, Apps.Size(a.Memory), (double)a.Memory)).ToList(), 1, null)); Bolds("ask", Bold.Ask("Discord", true)); Bolds("details", Bold.Details(Color.MediumPurple, Details(Stat.Find("ram")!, real)));
        }
        save("programs-ask", Art.AskClose(list[0].Name, false, false));
        foreach (var a in list) Console.WriteLine($"  {a.Name,-24} {Apps.Size(a.Memory),8} {a.Cpu,5:0.0}%  {a.Pids.Count,3} processes, {Apps.WindowsOf(a).Count} windows  {a.Key}");
        (string, (string, int, int), string?) K(string id, int row, int col, string? stat) => (id, ("xl", row, col), stat);
        void Pair(string what, string expect, params (string, (string, int, int), string?)[] keys)
        {
            var got = string.Join(" ", Pairs(keys.ToList()).Select(p => p.Left + p.Right));
            Console.WriteLine($"{(got == expect ? "ok  " : "FAIL")} {what}: {got}");
        }
        Pair("two beside each other", "ab", K("b", 0, 1, "cpuLoad"), K("a", 0, 0, "cpuLoad"));
        Pair("two pairs in a row", "ab cd", K("a", 2, 0, "fps"), K("b", 2, 1, "fps"), K("c", 2, 2, "netDown"), K("d", 2, 3, "netDown"));
        Pair("a new key beside a pair", "bc", K("a", 0, 0, null), K("b", 0, 1, "ram"), K("c", 0, 2, "ram"));
        Pair("a new key takes over", "ab", K("a", 0, 0, "ram"), K("b", 0, 1, null));
        Pair("different stats, below each other, a gap", "", K("a", 0, 0, "ram"), K("b", 0, 1, "fps"), K("c", 1, 1, "fps"), K("d", 0, 3, "fps"));
    }

    private Task SendPi(Ctx c) => _pi != c.Id ? Task.CompletedTask : SendAsync(new JsonObject
    {
        ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
        ["payload"] = new JsonObject
        {
            ["cpuTemp"] = _sensors.CpuTempFrom, ["gpu"] = _sensors.HasGpu ? _sensors.GpuName : null, ["fps"] = _sensors.FpsFrom, ["programs"] = Programs.State(),
            ["half"] = c.Kind != "wide" ? null : !_pairs.TryGetValue(c.Id, out var pair) ? "alone" : pair.Left == c.Id ? "left" : "right",
            ["size"] = DialSize.Effective(c.Settings), ["stacked"] = DialStack.StackLink.Stacked(c.Id),
            ["all"] = new JsonArray(Stat.All.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name }).ToArray()),
        },
    });
}
