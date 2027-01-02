using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace MonitorPlugin;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public JsonObject Settings { get; set; } = new();
    public string? Hash;
    public CancellationTokenSource? Pending;
    public bool LongFired, Pressed;
    public int Clicks;
    public DateTime LastSeen = DateTime.UtcNow;
    /// <summary>The action, without the name of the plugin: input, side, hdr, night or screen.</summary>
    public string Kind = "input";
    public string Device = "";
    public int Column = -1, Row = -1;
    // Screen dial
    public bool Turned, Due, Bold;
    public DateTime Drawn, ChoosingUntil;
    // PC / Console
    public bool? WasOn;
    public int WasInput;
    public bool Slides;
}

internal static partial class Program
{
    private static readonly ClientWebSocket Ws = new();
    private static readonly SemaphoreSlim Gate = new(1, 1), SendLock = new(1, 1);
    private static readonly Dictionary<string, Ctx> Contexts = new();
    // Buttons seen this session, kept after they leave the screen (another page), so keep-awake keeps working.
    private static readonly Dictionary<string, Ctx> Remembered = new();
    private static readonly Dictionary<string, int> Current = new();
    private static readonly Dictionary<string, DateTime> HoldUntil = new();
    private static HashSet<string> _connected = new();
    /// <summary>Monitors taken out of the Windows desktop because they show another device; kept on disk across restarts.</summary>
    private static readonly string DetachedPath = Path.Combine(Log.Dir, "detached.json");
    private static HashSet<string> _detached = new();

    private static void LoadDetached()
    {
        try { if (File.Exists(DetachedPath)) _detached = System.Text.Json.JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(DetachedPath)) ?? new(); }
        catch (Exception e) { Log.Write("detached: " + e.Message); }
    }

    private static void SaveDetached()
    {
        try { File.WriteAllText(DetachedPath, System.Text.Json.JsonSerializer.Serialize(_detached)); }
        catch (Exception e) { Log.Write("detached save: " + e.Message); }
    }

    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder. Anything we launch (Steam, a game, Spotify, Chrome)
        // inherits that working folder and keeps it locked for as long as it runs, so Stream Deck can then
        // neither remove nor update the plugin. Work from the user folder instead (all our files use full paths).
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (Arg("--assets") is { } assets) { Art.WriteAssets(assets); return 0; }
        if (Arg("--preview") is { } preview) { Art.WritePreviews(preview); ScreenArt.WritePreviews(Path.Combine(preview, "screens")); return 0; }
        if (Arg("--desktop-info") is { } info)   // read-only: main display + desktop icon positions
        {
            var icons = Primary.SaveIcons();
            File.WriteAllText(info, $"main: {Primary.Current()}\nicons: {(icons == null ? "auto-arrange or not found" : icons.Count.ToString())}\n" +
                string.Join("\n", (icons ?? new()).Take(8).Select(k => $"  {k.Key} @ {string.Join(" ", k.Value.Select(p => $"{p.X},{p.Y}"))}")));
            return 0;
        }
        if (Arg("--windows-info") is { } winfo)   // read-only: which windows would move off each monitor
        {
            var keys = Ddc.WithMonitors(l => l.Select(m => m.Key).ToList());
            File.WriteAllText(winfo, string.Join("\n", keys.Select(k =>
            {
                var w = WindowMover.Capture(k);
                return $"{k}\n  {w.Count} windows: " + string.Join(" | ", w.Select(x => $"{WindowMover.Title(x)} @ {x.X},{x.Y} {x.W}x{x.H}"));
            })));
            return 0;
        }
        if (Arg("--follow") is { } follow)   // test: a window in fullscreen whose own numbers are off by dx,dy; the displays stay as they are
        {
            var n = follow.Split(',').Select(long.Parse).ToArray();
            await WindowMover.FollowOnly((IntPtr)n[0], (int)n[1], (int)n[2], (int)n[3]);
            return 0;
        }
        if (Arg("--keep") is { } keep)   // test: keeps only the windows of these processes in place; pid,pid;x,y of a display;x,y of the one its windows go to[;back or tuck], or pid;x,y of the new main display. Says "ready" once it knows them
        {
            var part = keep.Split(';');
            var pids = part[0].Split(',').Select(uint.Parse).ToHashSet();
            WindowMover.Moving? moving = null;
            if (part.Length > 2) { string from = WindowMover.KeyAt(part[1]), to = WindowMover.KeyAt(part[2]); bool tuck = part.Length > 3 && part[3] == "tuck"; moving = new(WindowMover.Capture(from, tuck), from, to, false, tuck); }
            WindowMover.Keeping(part.Length == 2 ? WindowMover.KeyAt(part[1]) : "", () => { Console.WriteLine("ready"); Console.Out.Flush(); return true; }, moving, WindowMover.Trip.Away, pids, wait: false);
            await WindowMover.Settled;
            if (part.Length < 4) return 0;
            // And back again, once the test says so.
            Console.WriteLine("away"); Console.Out.Flush(); Console.ReadLine();
            WindowMover.Keeping("", () => { Console.WriteLine("back"); Console.Out.Flush(); return true; }, new(moving!.Windows, moving.To, moving.From, true), WindowMover.Trip.Back, pids, wait: false);
            await WindowMover.Settled;
            return 0;
        }
        if (Arg("--screens-info") is { } sinfo)   // read-only: the displays, their brightness and HDR, and Night light
        {
            Ddc.LoadCache();
            var light = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            Ddc.ReadBrightness(_ => true, (k, v) => { if (v is { } level) light[k] = level; });
            File.WriteAllText(sinfo, string.Join("\n", Screens.List().Select(s => $"display {s.Display}{(s.Primary ? " (main)" : "")} | {Ddc.EdidName(s.Key)} | at {s.X},{s.Y} | " +
                $"brightness {(light.TryGetValue(s.Key, out var v) ? v + "%" : "-")} | HDR {(s.Hdr == null ? "not supported" : s.Hdr == true ? "on" : "off")} | {s.Key}")) + $"\nNight light: {NightLight.Read()?.ToString() ?? "unknown"}\n");
            return 0;
        }
        if (Arg("--night-check") is { } night) return NightLight.Check(night);   // on a copy of the value, never on Windows
        Log.Reset();
        Ddc.LoadCache();
        LoadDetached();
        if (Arg("--dump") is { } dump) { Dump(dump); return 0; }

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var reg = Arg("-registerEvent");
        if (port == null || uuid == null || reg == null) return 1;

        await Ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), CancellationToken.None);
        await Send(new JsonObject { ["event"] = reg, ["uuid"] = uuid });
        StartScreens();
        _ = Task.Run(PollLoop);
        _ = StanRemote.Remote.Serve(Fake.On ? "monitor.test" : "monitor", OnRemote, Log.Write);
        if (!Fake.On) new Thread(AwakeLoop) { IsBackground = true, Name = "keep-awake" }.Start();

        var buffer = new byte[1 << 16];
        using var ms = new MemoryStream();
        while (Ws.State == WebSocketState.Open)
        {
            ms.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                r = await Ws.ReceiveAsync(buffer, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close) return 0;
                ms.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);
            var message = JsonNode.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length))!.AsObject();
            await GameVolume.Block.Heard(message, Send);
            if (_cover!.Take(message)) continue; // the dial is lent to another plugin
            await Locked(() => Handle(message));
        }
        return 0;
    }

    private static void Dump(string file)
    {
        Ddc.RefreshCaps();
        var read = Ddc.ReadCurrent(Ddc.Known.Keys);
        var sb = new StringBuilder();
        foreach (var (key, c) in Ddc.Known)
            sb.AppendLine($"{Label(key)} | current={(read.TryGetValue(key, out var v) ? Ddc.DefaultInputName(v) : "offline")} | inputs={string.Join(", ", c.Inputs.Select(Ddc.DefaultInputName))} | {key}");
        File.WriteAllText(file, sb.ToString());
    }

    private static async Task Locked(Func<Task> f)
    {
        await Gate.WaitAsync();
        try { await f(); }
        catch (Exception e) { Log.Write("error: " + e); }
        finally { Gate.Release(); }
    }

    private static async Task Send(JsonObject o)
    {
        if (_stack?.Route(o) == true) return; // a dial inside Hold Dial Stack
        if (_cover?.Holds(o) == true) return; // the dial is lent to another plugin
        if (GameVolume.Block.Inks(o)) return;
        var bytes = Encoding.UTF8.GetBytes(o.ToJsonString());
        await SendLock.WaitAsync();
        try { if (Ws.State == WebSocketState.Open) await Ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { SendLock.Release(); }
    }

    private static async Task PollLoop()
    {
        while (Ws.State == WebSocketState.Open)
        {
            try { await Poll(); } catch (Exception e) { Log.Write("poll: " + e.Message); }
            await Locked(PollScreens);
            await Task.Delay(5000);
        }
    }

    /// <summary>Goes up with every switch and every new key: what the monitors said before that no longer counts.</summary>
    private static int _changes;

    /// <summary>Monitors can take seconds to answer. They are asked outside the plugin's own turn, so that dials and keys keep working.</summary>
    private static async Task Poll()
    {
        Ddc.RefreshCaps();
        List<string> used = new();
        int before = 0;
        await Locked(() => { used = InUse(); before = _changes; return Task.CompletedTask; });
        var read = Ddc.ReadCurrent(used);
        await Locked(() => before == _changes ? Polled(read) : Task.CompletedTask);
    }

    private static List<string> InUse() =>
        // Only monitors with a placed button are read, to keep DDC traffic low.
        Contexts.Values.Concat(Remembered.Values.Where(c => Bool(c, "keepAwake", true) || Str(c, "primaryOnPs5", "").Length > 0))
            .Select(c => Str(c, "monitor", "")).Where(k => k.Length > 0).Distinct().ToList();

    private static async Task Polled(Dictionary<string, int> read)
    {
        _connected = read.Keys.ToHashSet();
        // A monitor Windows shows again (after a restart, or put back by hand) is no longer detached.
        if (_detached.RemoveWhere(read.ContainsKey) > 0) SaveDetached();
        _connected.UnionWith(_detached);
        foreach (var (key, value) in read)
            if (value > 0 && DateTime.UtcNow >= HoldUntil.GetValueOrDefault(key)) Current[key] = value;
        foreach (var c in Contexts.Values.ToList())
            try { await Render(c); } catch (Exception e) { Log.Write("render: " + e.Message); }
        await PruneRemembered();
        KeepAwake();
    }

    private static DateTime _lastPing = DateTime.MinValue;

    /// <summary>
    /// Buttons on another page stay remembered, but Stream Deck never says when one is deleted. Off-page buttons are
    /// asked for their settings every minute; one that has not answered for 3 minutes no longer exists and is forgotten.
    /// </summary>
    private static async Task PruneRemembered()
    {
        var now = DateTime.UtcNow;
        foreach (var c in Contexts.Values) c.LastSeen = now;
        foreach (var gone in Remembered.Values.Where(c => now - c.LastSeen > TimeSpan.FromMinutes(3)).ToList())
        {
            Remembered.Remove(gone.Id);
            Log.Write("button forgotten (no answer from Stream Deck)");
        }
        if (now - _lastPing < TimeSpan.FromMinutes(1)) return;
        _lastPing = now;
        foreach (var c in Remembered.Values.Where(c => !Contexts.ContainsKey(c.Id)).ToList())
            await Send(new JsonObject { ["event"] = "getSettings", ["context"] = c.Id });
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
    private const uint EsSystemRequired = 0x1, EsDisplayRequired = 0x2, EsContinuous = 0x80000000;
    private static volatile bool _wantAwake;
    private static bool _awake, _awakeLogged;

    /// <summary>
    /// Holds the wake request on one dedicated thread: ES_CONTINUOUS keeps it in force until it is released here,
    /// independent of how long a DDC poll takes or how short the Windows idle timeout is.
    /// </summary>
    private static void AwakeLoop()
    {
        bool held = false;
        while (true)
        {
            bool want = _wantAwake;
            if (want != held)
            {
                SetThreadExecutionState(want ? EsContinuous | EsSystemRequired | EsDisplayRequired : EsContinuous);
                held = want;
            }
            Thread.Sleep(500);
        }
    }

    /// <summary>
    /// While a button shows a second device (such as a console), the PC has no keyboard or mouse activity, so Windows would turn the
    /// screens off and could even sleep (which stops OBS). The wake request is only held for monitors that answered
    /// the last DDC read, so an unplugged or unreachable screen never keeps the PC awake.
    /// </summary>
    private static void KeepAwake()
    {
        bool awake = Remembered.Values.Any(c =>
            Bool(c, "keepAwake", true) && Str(c, "monitor", "") is { Length: > 0 } key && _connected.Contains(key) &&
            Current.TryGetValue(key, out var cur) && IsSecondDevice(c, cur));
        _wantAwake = awake;
        ApplyPrimary();
        if (awake != _awake || !_awakeLogged)
            Log.Write($"keep awake: {(awake ? "on (second device on screen)" : "off")} | buttons {Remembered.Count} | " +
                      string.Join(", ", Remembered.Values.Select(c => Str(c, "monitor", "") is { Length: > 0 } k && Current.TryGetValue(k, out var v)
                          ? $"{InputName(c, v)}={InputDevice(c, v)}" : "?")));
        _awake = awake; _awakeLogged = true;
    }

    private static Primary.State? _primary;
    private static DateTime _primaryQuietUntil;

    /// <summary>
    /// While a button with "main display while a second device is on screen" shows such an input, that other monitor becomes the Windows
    /// main display (system tray); back on the PC input the original main display returns. Desktop icons are put back
    /// where they were each time. The state is kept on disk so a plugin restart can still switch back.
    /// </summary>
    private static void ApplyPrimary()
    {
        if (Fake.On) return;
        _primary ??= Primary.Load();
        if (DateTime.UtcNow < _primaryQuietUntil) return;   // let Windows settle after a switch
        // Only buttons with a fresh, successful reading count. A second device switches to the target; switching back needs a
        // positive reading of this PC (or an unused input), so a monitor that briefly drops out of one poll can never make the screens flap.
        var readings = Remembered.Values
            .Where(c => Str(c, "primaryOnPs5", "").Length > 0 && Str(c, "monitor", "") is { Length: > 0 } key &&
                        _connected.Contains(key) && Current.TryGetValue(key, out _))
            .Select(c => (Target: Str(c, "primaryOnPs5", ""), Ps5: IsSecondDevice(c, Current[Str(c, "monitor", "")]),
                          Monitor: Str(c, "monitor", ""), Move: Bool(c, "moveWindows", true), Tuck: Bool(c, "minimizeWindows", false)))
            .ToList();
        var switched = readings.FirstOrDefault(r => r.Ps5);
        string want = switched.Target ?? "";
        bool backOnPc = readings.Count > 0 && readings.All(r => !r.Ps5);
        var s = _primary;

        if (want.Length > 0)
        {
            if (s.Applied == want && string.Equals(Primary.Current(), want, StringComparison.OrdinalIgnoreCase)) return;
            if (!Primary.IsActive(want)) return;                       // target off or disconnected: try again later
            if (s.Applied.Length == 0)
            {
                // Recovery information first: no switch without a known original and a safely written state file.
                var original = Primary.Current();
                if (original.Length == 0 || string.Equals(original, want, StringComparison.OrdinalIgnoreCase)) return;
                s.Original = original;
                s.Icons = Primary.Pack(Primary.SaveIcons());
                // Windows on the monitor that now shows the other device would be out of sight: note them, to move them over.
                bool move = switched.Move && switched.Monitor.Length > 0;
                s.Source = move ? switched.Monitor : "";
                s.Windows = move ? WindowMover.Capture(switched.Monitor, switched.Tuck) : new();
            }
            bool first = s.Applied.Length == 0;
            s.Applied = want;
            if (!Primary.Save(s)) { s.Applied = ""; Log.Write("primary: state not saved, not switching"); return; }
            _primaryQuietUntil = DateTime.UtcNow.AddSeconds(8);
            if (WindowMover.Keeping(want, () => Primary.MakeMain(want), first && s.Source.Length > 0 ? new(s.Windows, s.Source, want, Back: false, Tuck: switched.Tuck) : null, first ? WindowMover.Trip.Away : WindowMover.Trip.None)) // on failure Applied stays set, so PC still restores
                RestoreIconsSoon(s.Icons);
        }
        else if (backOnPc && s.Applied.Length > 0)
        {
            if (s.Original.Length > 0 && !Primary.IsActive(s.Original)) return;   // original screen off: keep state, retry
            _primaryQuietUntil = DateTime.UtcNow.AddSeconds(8);
            // Back on the PC: the moved windows return to their old spot, unless the user moved them elsewhere meanwhile.
            if (s.Original.Length > 0 && !WindowMover.Keeping(s.Original, () => Primary.MakeMain(s.Original), s.Source.Length > 0 ? new(s.Windows, s.Applied, s.Source, Back: true) : null, WindowMover.Trip.Back)) return;
            var icons = s.Icons;
            s.Applied = ""; s.Original = ""; s.Icons = new(); s.Source = ""; s.Windows = new();
            if (Primary.Save(s)) RestoreIconsSoon(icons);
        }
    }

    // Explorer re-lays the desktop a moment after the main display changes; put the icons back twice.
    private static void RestoreIconsSoon(Dictionary<string, int[]> packed)
    {
        var icons = Primary.Unpack(packed);
        if (icons.Count == 0) return;
        _ = Task.Run(async () =>
        {
            foreach (var wait in new[] { 2500, 4000 })
            {
                await Task.Delay(wait);
                try { Primary.RestoreIcons(icons); } catch (Exception e) { Log.Write("icons: " + e.Message); }
            }
        });
    }

    private static string Str(Ctx c, string key, string fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;

    private static int Int(Ctx c, string key, int fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;

    private static bool Bool(Ctx c, string key, bool fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    private static string Label(string key)
    {
        var c = Ddc.Known.GetValueOrDefault(key);
        if (c == null) return key;
        if (c.Name.Length > 0) return $"{c.Name} ({c.Model})";
        bool duplicate = Ddc.Known.Values.Count(x => x.Model == c.Model) > 1;
        return duplicate ? $"{c.Model} (display {c.Display})" : c.Model;
    }

    // The per-button name is what earlier versions stored; the monitor's own name replaces it.
    private static string MonitorName(Ctx c, string key)
    {
        var caps = Ddc.Known.GetValueOrDefault(key);
        return caps?.Name is { Length: > 0 } name ? name : Str(c, "monitorName", "");
    }

    private static string? Mapped(Ctx c, string map, int code) =>
        (c.Settings[map] as JsonObject)?[code.ToString()] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static string InputName(Ctx c, int code) => Mapped(c, "names", code) ?? Ddc.DefaultInputName(code);

    private static string InputDevice(Ctx c, int code)
    {
        string configured = Mapped(c, "devices", code) ?? "auto";
        if (configured != "auto") return Art.Devices.Contains(configured) ? configured : "none";
        string name = InputName(c, code);
        if (System.Text.RegularExpressions.Regex.IsMatch(name, @"(^|\W)(ps\s*5|p5|playstation)(\W|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "ps5";
        foreach (var (device, words) in AutoNames)
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"(^|\W)(" + words + @")(\W|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return device;
        if (System.Text.RegularExpressions.Regex.IsMatch(name, @"(^|\W)(pc|computer|desktop)(\W|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "pc";
        return "none";
    }

    /// <summary>A second device (a console, laptop or anything else that is not this PC) is on this input.</summary>
    private static bool IsSecondDevice(Ctx c, int code) => InputDevice(c, code) is not ("pc" or "none");

    /// <summary>Input names that set the device on Automatic.</summary>
    private static readonly (string Device, string Words)[] AutoNames =
    {
        ("xbox", @"xbox|series\s*[xs]"),
        ("switch", @"switch|nintendo"),
        ("steamdeck", @"steam\s*deck|rog\s*ally|legion\s*go"),
        ("laptop", @"laptop|notebook|macbook|work\s*laptop"),
        ("googletv", @"google\s*tv|chromecast"),
        ("media", @"apple\s*tv|shield|fire\s*tv|roku|media\s*player"),
        ("other", @"console|retro|gamecube|wii"),
    };

    /// <summary>Inputs the button cycles through. Until the user ticks some, only the current one counts, so a press can never land on an empty input.</summary>
    private static List<int> Enabled(Ctx c, string key)
    {
        var caps = Ddc.Known.GetValueOrDefault(key);
        if (caps == null) return new();
        if (c.Settings["enabled"] is JsonArray a)
        {
            var chosen = a.Select(x => x is JsonValue v && v.TryGetValue<int>(out var i) ? i : -1).ToHashSet();
            return caps.Inputs.Where(chosen.Contains).ToList();
        }
        return Current.TryGetValue(key, out var cur) && caps.Inputs.Contains(cur) ? new() { cur } : new();
    }

    // Defaults of a new key: the user's own setup. Keep in step with the Look section of pi.html.
    // Keys set up before settings version 2 get the old default (basic) written in, so they don't change.
    private const string DefaultStyle = "tile";
    private const int PinDefaults = 2;

    /// <summary>Writes the old defaults into a key from before settings version 2; a new, empty key only gets the version.</summary>
    private static async Task PinOldDefaults(Ctx c)
    {
        if (c.Settings["defaults"] != null || c.Kind != "input") return;
        if (c.Settings.Count > 0 && c.Settings["style"] == null) c.Settings["style"] = "basic";
        c.Settings["defaults"] = PinDefaults;
        await Send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
    }

    private static async Task Handle(JsonObject m)
    {
        var ev = m["event"]?.GetValue<string>();
        var id = m["context"]?.GetValue<string>();
        var payload = m["payload"] as JsonObject;

        if (ev == "willAppear" && id != null)
        {
            var added = new Ctx { Id = id, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(), Kind = KindOf(m) };
            Place(added, m, payload);
            Contexts[id] = added;
            if (added.Kind is "hdr" or "night" or "screen") { await ScreenAppeared(added); return; }
            Remembered[id] = added;
            _changes++;
            Log.Write($"button: {Str(added, "monitor", "(geen monitor)")}");
            await PinOldDefaults(added);
            await RefreshFor(added);
            if (added.Kind == "side") { RenderSidesSoon(); return; }
            await Render(added);
            return;
        }
        if (ev == "willDisappear" && id != null)
        {
            if (Contexts.Remove(id, out var gone)) { if (gone.Kind != "input") CancelPending(gone); if (gone.Kind == "side") RenderSidesSoon(); }
            return;
        }
        if (ev == "didReceiveSettings" && id != null && !Contexts.ContainsKey(id) && Remembered.TryGetValue(id, out var off))
        {
            off.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
            off.LastSeen = DateTime.UtcNow;
            return;
        }
        if (id == null || !Contexts.TryGetValue(id, out var c)) return;
        if (c.Kind is "hdr" or "night" or "screen") { await HandleScreen(c, ev ?? "", payload); return; }

        switch (ev)
        {
            case "didReceiveSettings":
                c.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                await PinOldDefaults(c);
                await Render(c);
                if (c.Kind == "side") RenderSidesSoon();
                break;
            case "keyDown" when c.Kind == "side": await PressSide(c); break;
            case "keyUp" when c.Kind == "side": break;
            case "keyDown": KeyDown(c); break;
            case "keyUp": await KeyUp(c); break;
            case "propertyInspectorDidAppear": await SendPi(c); break;
            case "sendToPlugin": await OnPi(c, payload ?? new()); break;
        }
    }

    private static async Task RefreshFor(Ctx c)
    {
        var key = Str(c, "monitor", "");
        if (key.Length == 0) return;
        if (_detached.Contains(key)) { _connected.Add(key); return; }
        var read = Ddc.ReadCurrent(new[] { key });
        _connected.Remove(key);
        if (read.TryGetValue(key, out var v))
        {
            _connected.Add(key);
            if (v > 0) Current[key] = v;
        }
    }

    private static void After(Ctx c, int ms, Func<Task> action)
    {
        var cts = new CancellationTokenSource();
        c.Pending = cts;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(ms, cts.Token); } catch (OperationCanceledException) { return; }
            await Locked(() => cts.IsCancellationRequested ? Task.CompletedTask : action());
        });
    }

    private static void CancelPending(Ctx c) { c.Pending?.Cancel(); c.Pending = null; }

    /// <summary>
    /// What a gesture does: next, previous, pc (straight to this PC's input), second (straight to a second device)
    /// or none. Older keys stored only "previous" (double / long / none); that is where their gestures start.
    /// </summary>
    private static string Gesture(Ctx c, string key)
    {
        var old = Str(c, "previous", "double");
        return Str(c, key, key switch
        {
            "click" => "next",
            "doubleClick" => old == "double" ? "previous" : "none",
            "hold" => old == "long" ? "previous" : "none",
            _ => "none",
        });
    }

    private static void KeyDown(Ctx c)
    {
        c.Pressed = true;
        if (c.Pending != null && c.Clicks > 0) return;  // second press of a double-click
        c.LongFired = false;
        c.Clicks = 0;
        if (Gesture(c, "hold") == "none") return;
        After(c, 500, () => { c.Pending = null; c.LongFired = true; return Do(c, Gesture(c, "hold")); });
    }

    private static async Task KeyUp(Ctx c)
    {
        c.Pressed = false;
        if (c.LongFired) { c.LongFired = false; return; }
        CancelPending(c);
        c.Clicks++;
        // Without a double-click gesture a click acts at once.
        if (c.Clicks >= 2 || Gesture(c, "doubleClick") == "none")
        {
            var g = c.Clicks >= 2 ? "doubleClick" : "click";
            c.Clicks = 0;
            await Do(c, Gesture(c, g));
            return;
        }
        After(c, 300, () => { c.Pending = null; c.Clicks = 0; return Do(c, Gesture(c, "click")); });
    }

    private static Task Do(Ctx c, string gesture) => gesture switch
    {
        "next" => Step(c, +1),
        "previous" => Step(c, -1),
        "pc" => Jump(c, pc: true),
        "second" => Jump(c, pc: false),
        _ => Task.CompletedTask,
    };

    /// <summary>Straight to this PC's input, or to the (next) input with a second device on it.</summary>
    private static async Task Jump(Ctx c, bool pc)
    {
        int target = Target(c, pc);
        if (target < 0) { await Alert(c); return; }
        if (target == Current.GetValueOrDefault(Str(c, "monitor", ""), -1)) return;
        await SwitchTo(c, target);
    }

    /// <summary>This PC's input, or the (next) input with a second device on it; -1 when there is none.</summary>
    private static int Target(Ctx c, bool pc)
    {
        var key = Str(c, "monitor", "");
        var list = Enabled(c, key);
        int cur = Current.GetValueOrDefault(key, -1);
        int pcInput = Int(c, "pcInput", -1);
        if (pc) return pcInput > 0 && list.Contains(pcInput) ? pcInput : list.FirstOrDefault(i => InputDevice(c, i) == "pc", -1);
        var seconds = list.Where(i => i != pcInput && IsSecondDevice(c, i)).ToList();
        int at = seconds.IndexOf(cur);
        return seconds.Count == 0 ? -1 : seconds[(at + 1) % seconds.Count];
    }

    private static Task Alert(Ctx c) => c.Id.Length == 0 ? Task.CompletedTask : Send(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    private static async Task Step(Ctx c, int direction)
    {
        var key = Str(c, "monitor", "");
        var list = Enabled(c, key);
        if (key.Length == 0 || list.Count < 2) { await Alert(c); return; }

        int index = list.IndexOf(Current.GetValueOrDefault(key, -1));
        int next = index < 0 ? 0 : (index + direction + list.Count) % list.Count;
        await SwitchTo(c, list[next]);
    }

    /// <param name="pressed">The key to warn when it fails, if that is another one.</param>
    private static async Task SwitchTo(Ctx c, int target, Ctx? pressed = null)
    {
        _changes++;
        var key = Str(c, "monitor", "");
        var list = Enabled(c, key);

        // Optional, per button: take the monitor out of Windows while it shows another device than this PC.
        int pcInput = Int(c, "pcInput", -1);
        bool detach = Bool(c, "detach", false) && pcInput > 0 && list.Contains(pcInput);
        if (_detached.Contains(key))
        {
            // Windows must see the monitor again before it can be switched.
            if (Fake.On) Fake.Call("attach"); else DisplayLayout.Restore();
            _detached.Remove(key);
            SaveDetached();
            for (int i = 0; i < 20 && !Ddc.WithMonitors(l => l.Any(m => m.Key == key)); i++) await Task.Delay(300);
            await Task.Delay(500);
        }

        if (!Ddc.SetInput(key, target))
        {
            Log.Write($"switch failed: {Label(key)} -> {Ddc.DefaultInputName(target)}");
            await Alert(pressed ?? c);
            return;
        }
        Log.Write($"switched: {Label(key)} -> {Ddc.DefaultInputName(target)}");
        Current[key] = target;
        if (detach && target != pcInput && Ddc.Known.TryGetValue(key, out var caps))
        {
            await Task.Delay(800);
            if (Fake.On || DisplayLayout.Detach($@"\\.\DISPLAY{caps.Display}"))
            {
                _detached.Add(key);
                SaveDetached();
                _connected.Add(key);
                Log.Write("detached: " + Label(key));
            }
        }
        HoldUntil[key] = DateTime.UtcNow.AddSeconds(4); // the monitor needs a moment before it reports the new input
        foreach (var x in Contexts.Values.Where(x => Str(x, "monitor", "") == key || x.Kind == "side").ToList()) await Render(x);
        KeepAwake();
    }

    /// <summary>The Setup key: which monitors and inputs there are, or switch one.</summary>
    private static async Task<JsonObject> OnRemote(JsonObject m)
    {
        var reply = new JsonObject();
        await Locked(async () =>
        {
            Ddc.RefreshCaps();
            // The button for this monitor, also on another page: its names and its "take out of Windows" count here too.
            Ctx For(string key) => Contexts.Values.Concat(Remembered.Values).FirstOrDefault(c => Str(c, "monitor", "") == key)
                ?? new Ctx { Id = "", Settings = new JsonObject { ["monitor"] = key } };
            if ((string?)m["cmd"] == "list")
            {
                var list = new JsonArray();
                foreach (var (key, caps) in Ddc.Known.OrderBy(x => x.Value.Display))
                {
                    var c = For(key);
                    list.Add(new JsonObject { ["key"] = key, ["name"] = Label(key),
                        ["inputs"] = new JsonArray(caps.Inputs.Select(i => (JsonNode)new JsonObject { ["code"] = i, ["name"] = InputName(c, i) }).ToArray()) });
                }
                reply["monitors"] = list;
                return;
            }
            var monitor = (string?)m["monitor"] ?? "";
            int input = (int?)m["input"] ?? 0;
            if (!Ddc.Known.TryGetValue(monitor, out var known) || !known.Inputs.Contains(input)) { reply["error"] = "this monitor or input is not known"; return; }
            var ctx = For(monitor);
            var now = Ddc.ReadCurrent(new[] { monitor });
            if (now.TryGetValue(monitor, out int cur) && cur == input) { reply["ok"] = true; return; }
            await SwitchTo(ctx, input);
            if (Current.GetValueOrDefault(monitor, -1) == input) { reply["ok"] = true; reply["switched"] = true; } else reply["error"] = "the monitor did not switch";
        });
        if (reply.Count == 0) reply["error"] = "failed, see the log";
        return reply;
    }

    private static async Task Render(Ctx c)
    {
        if (c.Kind != "input") { await (c.Kind == "side" ? RenderSide(c) : RenderScreen(c)); return; }
        var key = Str(c, "monitor", "");
        bool chosen = key.Length > 0;
        bool online = chosen && _connected.Contains(key);
        int cur = Current.GetValueOrDefault(key, -1);
        bool showText = Bool(c, "showText", true);
        string style = Str(c, "style", DefaultStyle);
        if (style is not ("basic" or "tile" or "glow" or "icon")) style = "basic";

        string? icon = cur > 0 ? Mapped(c, "icons", cur) : null;
        string device = cur > 0 ? InputDevice(c, cur) : "none";
        string inputName = cur > 0 ? InputName(c, cur) : "Monitor";
        var ownName = MonitorName(c, key);
        string line1 = !chosen ? "Choose monitor" : ownName.Length > 0 ? ownName : Ddc.Known.GetValueOrDefault(key)?.Model ?? "Monitor";
        string line2 = !chosen ? "" : !online ? "Not connected" : cur > 0 ? InputName(c, cur) : "";
        if (!showText && online) (line1, line2) = ("", "");

        var hash = $"{icon}|{device}|{style}|{line1}|{line2}|{inputName}|{online}";
        if (hash == c.Hash) return;
        c.Hash = hash;
        await Send(new JsonObject
        {
            ["event"] = "setImage", ["context"] = c.Id,
            ["payload"] = new JsonObject { ["image"] = Art.Key(icon, device, style, line1, line2, inputName, online), ["target"] = 0 },
        });
    }

    private static async Task OnPi(Ctx c, JsonObject p)
    {
        if (p["iconLib"] != null)
        {
            await Send(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["payload"] = new JsonObject { ["iconLibrary"] = Art.IconLibrary() } });
            return;
        }
        if (p["piLog"] != null) { Log.Write("pi file: " + p["piLog"]); return; }

        bool changed = false;
        // Reset to defaults: clear the keys of that part, so the defaults apply again; "defaults" stays,
        // so no old default is written back. The monitor and its inputs (enabled, names, icons, devices) stay.
        if (p["reset"]?.GetValue<string>() is { } part)
        {
            string[] controls = { "click", "doubleClick", "hold", "previous", "keepAwake", "primaryOnPs5", "moveWindows", "minimizeWindows", "detach", "pcInput", "side" };
            string[] look = c.Kind == "side" ? new[] { "look", "color", "block", "blockShows" } : new[] { "style", "showText" };
            foreach (var key in part == "controls" ? controls : part == "look" ? look : part == "all" ? controls.Concat(look) : [])
                changed |= c.Settings.Remove(key);
            c.Settings["defaults"] = PinDefaults;
        }
        foreach (var field in new[] { "monitor", "previous", "click", "doubleClick", "hold", "showText", "enabled", "detach", "pcInput", "style", "keepAwake", "primaryOnPs5", "moveWindows", "minimizeWindows", "side", "look", "color", "block", "blockShows" })
            if (p[field] is { } value) { c.Settings[field] = value.DeepClone(); changed = true; }
        if (p["monitor"] != null) c.Settings.Remove("enabled");

        if (p["monitorName"] is { } newName)
        {
            var named = Str(c, "monitor", "");
            Ddc.SetName(named, newName.GetValue<string>().Trim());
            c.Settings.Remove("monitorName");
            changed = true;
            foreach (var other in Contexts.Values.Where(x => Str(x, "monitor", "") == named).ToList())
            {
                other.Hash = null;
                await Render(other);
            }
        }

        void SetMapped(string map, string value)
        {
            if (c.Settings[map] is not JsonObject o) c.Settings[map] = o = new JsonObject();
            var code = p["code"]!.ToString();
            if (value.Length == 0) o.Remove(code); else o[code] = value;
            changed = true;
        }
        if (p["inputName"] is { } name) SetMapped("names", name.GetValue<string>().Trim());
        if (p["inputIcon"] is { } path) SetMapped("icons", path.GetValue<string>());
        if (p["inputDevice"] is { } device) SetMapped("devices", device.GetValue<string>() == "auto" ? "" : device.GetValue<string>());

        if (changed)
            await Send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
        if (p["refresh"] != null) Ddc.RefreshCaps(force: true);
        await RefreshFor(c);
        c.Hash = null;
        await Render(c);
        if (c.Kind == "side") RenderSidesSoon();
        await SendPi(c);
    }

    private static async Task SendPi(Ctx c)
    {
        Ddc.RefreshCaps();
        var key = Str(c, "monitor", "");
        var connected = Ddc.WithMonitors(l => l.Select(m => m.Key).ToHashSet());
        var monitors = new JsonArray();
        foreach (var (k, _) in Ddc.Known.OrderBy(x => x.Value.Display))
            monitors.Add(new JsonObject { ["key"] = k, ["label"] = Label(k) + (connected.Contains(k) ? "" : " (not connected)") });

        var inputs = new JsonArray();
        if (Ddc.Known.TryGetValue(key, out var caps))
        {
            var enabled = Enabled(c, key);
            foreach (var code in caps.Inputs)
                inputs.Add(new JsonObject
                {
                    ["code"] = code, ["default"] = Ddc.DefaultInputName(code), ["name"] = Mapped(c, "names", code) ?? "",
                    ["icon"] = Mapped(c, "icons", code) ?? "", ["device"] = Mapped(c, "devices", code) ?? "auto", ["enabled"] = enabled.Contains(code),
                });
        }
        await Send(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
            ["payload"] = new JsonObject
            {
                ["monitor"] = key, ["monitors"] = monitors, ["inputs"] = inputs,
                ["current"] = Current.GetValueOrDefault(key, -1),
                ["click"] = Gesture(c, "click"), ["doubleClick"] = Gesture(c, "doubleClick"), ["hold"] = Gesture(c, "hold"),
                ["showText"] = Bool(c, "showText", true),
                ["detach"] = Bool(c, "detach", false),
                ["pcInput"] = Int(c, "pcInput", -1),
                ["style"] = Str(c, "style", DefaultStyle),
                ["keepAwake"] = Bool(c, "keepAwake", true),
                ["primaryOnPs5"] = Str(c, "primaryOnPs5", ""),
                ["moveWindows"] = Bool(c, "moveWindows", true), ["minimizeWindows"] = Bool(c, "minimizeWindows", false),
                ["monitorName"] = MonitorName(c, key),
                ["model"] = Ddc.Known.GetValueOrDefault(key)?.Model ?? "",
                ["side"] = Str(c, "side", "auto"), ["look"] = Str(c, "look", "border"), ["color"] = Str(c, "color", ""), ["block"] = Str(c, "block", "off"), ["blockShows"] = Str(c, "blockShows", "fill"),
            },
        });
    }
}
