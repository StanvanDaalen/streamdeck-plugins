using System.Drawing;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace ClipperControl;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Kind { get; init; } // clip, last or dial
    public bool Dial => Kind == "dial";
    public JsonObject Settings { get; set; } = new();
    /// <summary>Which Stream Deck, and where on it; see <see cref="GameVolume.Block"/>.</summary>
    public (string Device, int Column, int Row) At = ("", -1, -1);
    public GameVolume.Block.Key Cell => new(Settings, At.Device, At.Column, At.Row);
    public readonly Dictionary<string, string> Sent = new();
    public string? Drawn; // what the picture was made of, so it is only drawn again when that changes
    public bool LayoutSent, Pressed, HoldFired, Turned;
    public int Count, Seq;
    public DateTime LastUp = DateTime.MinValue, DownAt = DateTime.MinValue, MarkUntil = DateTime.MinValue, ShownUntil = DateTime.MinValue;
    public string? Mark; // "copy", "bin" or "check" on a key, a word on the dial
    public Clip? Shown; // turned to on the dial
    public int Trim; // seconds to keep, 0 when not cutting
}

/// <summary>Saves clips with Clipper, shows what it is doing, and copies, plays or shortens the clips.</summary>
internal sealed class Plugin
{
    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly ClipperApp _app = new();
    private readonly ClipList _clips = new();
    private readonly DialStack.StackLink _stack;
    private string? _pi;

    public Plugin(int port, string uuid, string register)
    {
        (_port, _uuid, _register) = (port, uuid, register);
        _stack = new("com.stan.clipper", m => WithGate(() => HandleAsync(m)), Log.Write);
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = _stack.RunAsync();
        _ = Watch();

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

    // ---------- watching Clipper ----------

    private DateTime _updated = DateTime.MinValue, _sweepAt = DateTime.MinValue, _askedAt = DateTime.MinValue, _forgotSince;
    private int _saved, _asked;
    private bool _forgot;
    private Clip? _new; // just saved
    private DateTime _newUntil;
    private string? _askedBy, _sweepBy, _newBy, _saver; // the key that was pressed: only that one flashes and shows the clip

    private async Task Watch()
    {
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(100);
            if (_contexts.Count > 0) await WithGate(async () => { Look(); DialSize.Refresh(); await RenderAllAsync(); if (_askedBy is { } id) await Check(id); });
        }
    }

    private void Look()
    {
        var now = DateTime.UtcNow;
        if (now - _updated < TimeSpan.FromMilliseconds(180)) return;
        // No key was in sight for a while: what was saved in the meantime is not news any more.
        bool stale = now - _updated > TimeSpan.FromSeconds(3);
        _updated = now;
        _app.Update();
        bool news = _app.SavedCount != _saved;
        _saved = _app.SavedCount;
        if (stale) _asked = _app.RequestCount;
        if (news && !stale && _app.SavedPath is { } path && path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && new FileInfo(path) is { Exists: true } f)
        {
            _new = new Clip(f.FullName, f.LastWriteTime, f.Length);
            _newUntil = now.AddSeconds(3.7);
            _sweepAt = DateTime.MinValue;
            // Saved some other way, such as the keyboard: every Clip Key shows it.
            _newBy = _saver != null && now - _askedAt < TimeSpan.FromMinutes(1) && _contexts.TryGetValue(_saver, out var s) && !s.Dial ? _saver : null;
            _saver = null;
        }
        _clips.Refresh(_app.ClipsDir, news || stale);
        bool forgot = _app.Running && !_app.Editing && _app.Game != null && !_app.Enabled && _app.BufferSince == null && _app.RecordingSince == null;
        if (forgot && !_forgot) _forgotSince = now;
        _forgot = forgot;
    }

    /// <summary>Clipper says in its log that it got the shortcut. When it stays silent, the key says so.</summary>
    private async Task Check(string id)
    {
        if (_app.RequestCount != _asked) { _asked = _app.RequestCount; _askedBy = null; return; }
        if (DateTime.UtcNow - _askedAt < TimeSpan.FromSeconds(3)) return;
        _askedBy = null;
        Log.Write("Clipper did not react to its clip shortcut");
        if (_contexts.TryGetValue(id, out var c)) await Alert(c);
    }

    // ---------- settings: keep in step with DEFAULTS in pi.html ----------

    private static string Str(JsonObject s, string key, string fallback) =>
        s[key] is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? t : fallback;

    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none"
        : Str(c.Settings, key, (c.Kind, key) switch
        {
            ("clip", "press1") => "clip",
            ("clip", "press2") => "record",
            ("clip", "hold") => "toggle",
            ("last", "press1") => "copy",
            ("last", "press2") => "play",
            ("last", "hold") => "delete",
            ("dial", "press1") => "auto",
            ("dial", "hold") => "toggle",
            ("dial", "tap") => "play",
            _ => "none",
        });

    /// <summary>Which clip this key or dial is about: the first gesture that saves one. "clip", "short" or "long".</summary>
    private static string SizeOf(Ctx c) =>
        new[] { "press1", "press2", "hold" }.Select(k => Gesture(c, k)).FirstOrDefault(g => g is "clip" or "short" or "long" or "auto") is { } g && g != "auto" ? g : "clip";

    public static string Length(int s) => s < 60 ? $"{s} s" : s % 60 == 0 ? $"{s / 60} min" : $"{s / 60}:{s % 60:00}";

    private bool Press(string name) => _app.Press(name) || _app.Suggest(name);

    private Color ColorOf(Ctx c) => AccentColor.Hex(Str(c.Settings, "color", "")) ?? _app.Accent;

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var id = (string?)m["context"];
        var payload = m["payload"] as JsonObject;
        if (id == null) return;
        if (ev == "willAppear")
        {
            var c = _contexts[id] = new Ctx { Id = id, Kind = ((string?)m["action"] ?? "").Split('.')[^1], Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(), At = GameVolume.Block.Where(m) };
            if (c.Dial && DialSize.EnsureId(c.Settings)) await SaveAsync(c);
            Look();
            await RenderAsync(c);
            BlocksChanged(c);
            return;
        }
        if (ev == "willDisappear") { if (_contexts.Remove(id, out var gone)) BlocksChanged(gone); return; }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (ctx.Dial && DialSize.EnsureId(ctx.Settings)) await SaveAsync(ctx);
                await RenderAsync(ctx);
                BlocksChanged(ctx);
                break;
            case "keyDown": case "dialDown": OnDown(ctx); break;
            case "keyUp": case "dialUp": await OnUp(ctx); break;
            case "dialRotate":
                bool pressed = (bool?)payload?["pressed"] == true;
                if (pressed) ctx.Turned = true;
                Turn(ctx, (int?)payload?["ticks"] ?? 0, pressed);
                await RenderAsync(ctx);
                break;
            case "touchTap": await Do(ctx, Gesture(ctx, (bool?)payload?["hold"] == true ? "touchHold" : "tap")); break;
            case "stackCancel": ctx.Pressed = ctx.HoldFired = ctx.Turned = false; ctx.Count = 0; ctx.Seq++; break;
            case "propertyInspectorDidAppear": _pi = id; await SendPi(ctx); break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin": await SendPi(ctx); break;
        }
    }

    private Task SaveAsync(Ctx c) => SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
    private Task Alert(Ctx c) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(320), HoldTime = TimeSpan.FromMilliseconds(500), BinTime = TimeSpan.FromMilliseconds(1300);

    private void OnDown(Ctx c)
    {
        c.Pressed = true;
        c.HoldFired = c.Turned = false;
        if (DateTime.UtcNow - c.LastUp > ClickWindow) c.Count = 0;
        c.DownAt = DateTime.UtcNow;
        if (!c.Dial && Tells(c)) Move(c);
        c.Count++;
        int seq = ++c.Seq;
        var hold = Gesture(c, "hold");
        if (c.Count == 1 && hold != "none")
            // The recycle bin wants a longer hold, and the rim shows how long.
            _ = Task.Delay(hold == "delete" ? BinTime : HoldTime).ContinueWith(_ => WithGate(async () =>
            {
                if (c.Seq != seq || !c.Pressed || c.Turned) return;
                c.HoldFired = true;
                await Do(c, hold);
            }));
    }

    private async Task OnUp(Ctx c)
    {
        c.Pressed = false;
        c.LastUp = DateTime.UtcNow;
        int seq = ++c.Seq;
        // Let go before the recycle bin: you changed your mind.
        bool stopped = c.Count == 1 && Gesture(c, "hold") == "delete" && c.LastUp - c.DownAt > HoldTime;
        if (c.HoldFired || c.Turned || stopped) { c.Count = 0; await RenderAsync(c); return; }
        bool twice = Gesture(c, "press2") != "none";
        if (!twice || c.Count >= 2) { var k = twice ? "press2" : "press1"; c.Count = 0; await Do(c, Gesture(c, k)); return; }
        _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(async () =>
        {
            if (c.Seq != seq || c.Pressed) return;
            c.Count = 0;
            await Do(c, Gesture(c, "press1"));
        }));
    }

    // ---------- what the gestures do ----------

    private Clip? Newest => _clips.All.Count > 0 ? _clips.All[0] : null;

    /// <summary>The clip on this dial, else the newest one.</summary>
    private Clip? Target(Ctx c) => c.Shown ?? Newest;

    private static void Mark(Ctx c, string mark, double seconds = 1.6) => (c.Mark, c.MarkUntil) = (mark, DateTime.UtcNow.AddSeconds(seconds));

    private async Task Do(Ctx c, string what)
    {
        // Whatever a click does on the dial, while you choose the end of a clip it makes that copy.
        if (c.Dial && c.Trim > 0 && what == Gesture(c, "press1")) { await Cut(c); return; }
        if (what == "auto") what = c.Shown != null ? "copy" : "clip";
        // On the dial you first see which clip it is.
        if (c.Dial && what is "play" or "delete" && c.Shown == null) { if (Newest is { } n) Show(c, n); await RenderAsync(c); return; }
        bool ok = true;
        var clip = Target(c);
        switch (what)
        {
            case "none": return;
            case "clip" or "short" or "long": ok = Save(c, what == "clip" ? "hotkey" : what + "_hotkey"); break;
            case "record": ok = Ready() ?? Press("record_hotkey"); break;
            case "toggle": ok = Ready() ?? Press("master_hotkey"); break;
            case "screenshot": ok = Ready() ?? _app.Press("screenshot_hotkey"); if (ok) Mark(c, c.Dial ? "Screenshot" : "check", 1); break;
            case "open": ok = ClipperApp.Start(false); break;
            case "folder": ok = clip != null ? Try(() => Shell.Reveal(clip.Path)) : _app.ClipsDir is { } dir && Try(() => Shell.Open(dir)); break;
            case "copy": ok = clip != null && File.Exists(clip.Path) && FileClipboard.Copy(clip.Path); if (ok) Mark(c, c.Dial ? "Copied" : "copy"); break;
            case "play": ok = clip != null && File.Exists(clip.Path) && Try(() => Shell.Open(clip.Path)); break;
            case "delete":
                ok = clip != null && File.Exists(clip.Path) && Shell.Recycle(clip.Path);
                if (!ok) break;
                Mark(c, c.Dial ? "Deleted" : "bin", 1.2);
                int at = Math.Max(0, _clips.All.ToList().IndexOf(clip!));
                _clips.Forget(clip!);
                if (_new?.Path == clip!.Path) _new = null;
                if (c.Dial) { if (_clips.All.Count == 0) c.Shown = null; else Show(c, _clips.All[Math.Min(at, _clips.All.Count - 1)]); }
                _clips.Refresh(_app.ClipsDir, true);
                break;
        }
        if (!ok) await Alert(c);
        await RenderAllAsync();
    }

    private static bool Try(Action a) { try { a(); return true; } catch (Exception e) { Log.Write(e.Message); return false; } }

    /// <summary>Null when Clipper can clip. Closed: a press starts it. In editor mode: a press opens its window. That is all this press does.</summary>
    private bool? Ready() => _app.Running && !_app.Editing ? null : ClipperApp.Start(!_app.Running);

    private bool Save(Ctx c, string key)
    {
        if (Ready() is { } started) return started;
        if (!_app.HasKey(key)) return _app.Suggest(key);
        // Off: the press switches it on instead of only failing.
        if (_app.BufferSince == null) return !_app.Enabled && _app.Press("master_hotkey");
        _asked = _app.RequestCount;
        if (!_app.Press(key)) return false;
        (_askedAt, _sweepAt, _askedBy, _sweepBy, _saver) = (DateTime.UtcNow, DateTime.UtcNow, c.Id, c.Id, c.Id);
        return true;
    }

    // ---------- the dial ----------

    private static void Show(Ctx c, Clip clip) => (c.Shown, c.Trim, c.ShownUntil) = (clip, 0, DateTime.UtcNow.AddSeconds(8));

    private void Turn(Ctx c, int ticks, bool pressed)
    {
        var all = _clips.All;
        if (ticks == 0 || all.Count == 0) return;
        if (!pressed)
        {
            int at = c.Shown == null ? -1 : all.ToList().FindIndex(x => x.Path == c.Shown.Path);
            // The first tick shows the newest clip, whichever way you turn.
            Show(c, all[at < 0 ? 0 : Math.Clamp(at + ticks, 0, all.Count - 1)]);
            c.Mark = null;
            return;
        }
        if (Str(c.Settings, "pressTurn", "trim") != "trim") return;
        var clip = c.Shown ?? all[0];
        int step = int.TryParse(Str(c.Settings, "step", "5"), out var s) && s > 0 ? s : 5, trim = c.Trim;
        int most = _clips.Length(clip) is { } l ? Math.Max(1, (int)l - 1) : 60;
        Show(c, clip);
        c.Mark = null;
        c.ShownUntil = DateTime.UtcNow.AddSeconds(15);
        c.Trim = Math.Clamp(trim == 0 ? 15 : (trim / step + (trim % step != 0 && ticks < 0 ? 1 : 0) + ticks) * step, Math.Min(step == 1 ? 2 : 5, most), most);
    }

    private async Task Cut(Ctx c)
    {
        var clip = c.Shown!;
        int seconds = c.Trim;
        Show(c, clip);
        Mark(c, "Cutting…", 120);
        c.ShownUntil = DateTime.UtcNow.AddSeconds(125);
        await RenderAsync(c);
        // Not inside the gate: a long recording on a slow disk must not hold up the other keys.
        _ = Task.Run(async () =>
        {
            var path = await ClipList.Cut(clip, seconds);
            await WithGate(async () =>
            {
                if (path == null) { c.Mark = null; Show(c, clip); await Alert(c); return; }
                var f = new FileInfo(path);
                bool copied = FileClipboard.Copy(path);
                Show(c, new Clip(path, f.LastWriteTime, f.Length));
                Mark(c, copied ? "Copied" : "Saved", 3);
                _clips.Refresh(_app.ClipsDir, true);
                await RenderAsync(c);
            });
        });
    }

    // ---------- drawing ----------

    public static string Time(double s) => s >= 3600 ? $"{(int)s / 3600}:{(int)s / 60 % 60:00}:{(int)s % 60:00}" : $"{(int)s / 60}:{(int)s % 60:00}";

    // ---------- one block ----------

    private int _blockSeq;

    private GameVolume.BlockPlace PlaceOf(Ctx c) => GameVolume.Block.Find(c.Cell, _contexts.Values.Select(k => k.Cell));

    /// <summary>A key came or went: the keys beside it may be drawn differently. Once, when all keys of a page are there.</summary>
    private void BlocksChanged(Ctx c)
    {
        if (!GameVolume.Block.Wants(c.Settings)) return;
        int seq = ++_blockSeq;
        _ = Task.Delay(60).ContinueWith(_ => WithGate(async () => { if (seq == _blockSeq) await RenderAllAsync(); }));
    }

    private async Task RenderAllAsync() { foreach (var c in _contexts.Values.ToList()) await RenderAsync(c); }

    private async Task RenderAsync(Ctx c)
    {
        var now = DateTime.UtcNow;
        if (now > c.MarkUntil) c.Mark = null;
        if (now > c.ShownUntil) { c.Shown = null; c.Trim = 0; }
        if (c.Dial) { await RenderDial(c); return; }
        var (state, draw) = c.Kind == "last" ? LastKey(c, now) : ClipKey(c, now);
        var place = PlaceOf(c);
        state += place;
        if (c.Drawn == state) return;
        c.Drawn = state;
        string image;
        using (GameVolume.Block.Use(place)) image = draw();
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    private Bitmap? Logo(Ctx c) => Str(c.Settings, "logo", "on") == "on" ? GameLogo.Of(_app.Game, _app.GamePid) : null;

    private (string State, Func<string> Draw) ClipKey(Ctx c, DateTime now)
    {
        var color = ColorOf(c);
        var tint = ColorTranslator.ToHtml(color);
        if (!_app.Running) return ("closed", () => Art.IconKey("power", color, false));
        if (_app.Editing) return ("editing " + tint, () => Art.IconKey("edit", color, true));
        if (_new is { } saved && now < _newUntil && (_newBy == null || _newBy == c.Id)) { var image = _clips.End(saved); return ($"saved {saved.Key} {image != null} {tint}", () => Art.Picture(color, image, saved.Name, null, "check")); }
        if (c.Mark == "check") return ("done " + tint, () => Art.Picture(color, null, "", null, "check"));
        if (_app.RecordingSince is { } since) { var t = Time(Math.Max(0, (DateTime.Now - since).TotalSeconds)); return ("rec " + t, () => Art.Recording(t)); }
        var size = SizeOf(c);
        double? filled = _app.Filled(size) is { } f ? Math.Floor(f * 60) / 60 : null;
        float? sweep = (_sweepBy == c.Id ? now - _sweepAt : TimeSpan.MaxValue).TotalMilliseconds is >= 0 and < 600 and var ms ? (float)Math.Floor(ms / 100) / 5 : null;
        if (_app.SoundProblem && filled != null && sweep == null) return ("sound", () => Art.IconKey("sound", Art.Orange, true));
        // The reminder fades in and out for two minutes and then stays lit.
        float? pulse = null;
        if (_forgot && Str(c.Settings, "remind", "on") == "on")
            pulse = now - _forgotSince > TimeSpan.FromMinutes(2) ? 1 : (float)Math.Round(.6 + .4 * Math.Cos((now - _forgotSince).TotalSeconds * Math.PI / 1.2), 1);
        if (Tells(c))
        {
            double t = Moved(c, now);
            if (Gesture(c, "press1") == "record") return ($"record {tint} {_app.Game != null || _app.Enabled} {t}", () => Art.RecordKey(color, true, t));
            var (number, unit) = Parts(_app.Length(size));
            var sub = Gesture(c, "press2") is ("clip" or "short" or "long") and var two && two != size ? "2\u00d7 " + Length(_app.Length(two)) : null;
            return ($"time {number}{unit}{sub} {tint} {filled:0.00} {_app.Enabled} {t}", () => Art.TimeKey(color, number, unit, sub, filled, _app.Enabled, t));
        }
        var length = size == "clip" ? null : Length(_app.Length(size));
        var logo = length == null ? Logo(c) : null;
        return ($"{length} {tint} {filled:0.000} {_app.Enabled} {(logo == null ? "" : _app.Game)} {pulse} {sweep}", () => Art.ClipKey(color, filled, _app.Enabled, logo, pulse, sweep, length));
    }

    /// <summary>The style that says what a press does: how much it saves, record, or copy.</summary>
    private static bool Tells(Ctx c) => Str(c.Settings, "style", "film") == "time";

    private static (string Number, string Unit) Parts(int s) => s < 60 ? ($"{s}", "sec") : s % 60 == 0 ? ($"{s / 60}", "min") : ($"{s / 60}:{s % 60:00}", "min");

    /// <summary>Seconds since the press while the picture moves, else 9.</summary>
    private static double Moved(Ctx c, DateTime now) => (now - c.DownAt).TotalSeconds is >= 0 and < .85 and var t ? Math.Round(t, 2) : 9;

    /// <summary>Twenty pictures a second for as long as it moves.</summary>
    private void Move(Ctx c) => _ = Task.Run(async () =>
    {
        for (int i = 0; i < 19; i++)
        {
            await WithGate(async () => { if (_contexts.GetValueOrDefault(c.Id) == c) await RenderAsync(c); });
            await Task.Delay(48);
        }
    });

    private (string State, Func<string> Draw) LastKey(Ctx c, DateTime now)
    {
        var color = ColorOf(c);
        var tint = ColorTranslator.ToHtml(color);
        var clip = Newest;
        if (Tells(c) && c.Mark == null && !(c.Pressed && Gesture(c, "hold") == "delete" && now - c.DownAt > TimeSpan.FromMilliseconds(400)))
        {
            double t = Moved(c, now);
            // The sign for copy, with the newest clip behind it as soon as there is a picture.
            var seen = clip == null ? null : _clips.End(clip);
            return ($"copy {clip?.Key} {seen != null} {tint} {t}", () => Art.CopyKey(color, seen, clip != null, t));
        }
        if (clip == null) return ("none", () => Art.Picture(color, null, null, "No clips", null));
        var image = _clips.End(clip);
        var held = (now - c.DownAt - TimeSpan.FromMilliseconds(400)) / (BinTime - TimeSpan.FromMilliseconds(400));
        double hold = c.Pressed && !c.HoldFired && c.Count == 1 && Gesture(c, "hold") == "delete" && held > 0 ? Math.Round(Math.Min(1, held), 1) : 0;
        var age = Str(c.Settings, "age", "on") == "on" ? clip.Age(DateTime.Now) : null;
        return ($"{clip.Key} {image != null} {age} {c.Mark} {hold} {tint}", () => Art.Picture(color, image, clip.Name, c.Mark == null ? age : null, c.Mark, hold));
    }

    private async Task RenderDial(Ctx c)
    {
        if (BoldDial.On(c.Id, c.Settings))
        {
            c.LayoutSent = false; c.Drawn = null; c.Sent.Clear(); // for when it gets its own look back
            BoldDial.Show(c.Id, c.Settings, SendAsync, BoldOf(c));
            return;
        }
        if (!c.LayoutSent)
        {
            c.LayoutSent = true;
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = "layouts/canvas.json" } });
        }
        bool panel = DialSize.IsPanel(c.Settings);
        var color = ColorOf(c);
        Color? ring = color;
        string state;
        Func<string> draw;
        if (c.Shown is { } clip && c.Trim > 0)
        {
            _clips.End(clip); // finds the length as well
            var moments = Enumerable.Range(0, 4).Select(i => _clips.Moment(clip, i)).ToList();
            double length = _clips.Length(clip) ?? 60;
            state = $"trim {clip.Key} {c.Trim} {length} {string.Join(',', moments.Select(x => x != null))}";
            draw = () => Art.Trim(color, moments, c.Trim / length, $"Last {(c.Trim >= 60 ? Time(c.Trim) : c.Trim + " s")}", panel);
        }
        else if (c.Shown is { } shown)
        {
            var image = _clips.End(shown);
            var length = _clips.Length(shown) is { } s ? Time(Math.Round(s)) : "";
            var age = shown.Age(DateTime.Now);
            int at = Math.Max(0, _clips.All.ToList().FindIndex(x => x.Path == shown.Path)), count = Math.Max(1, _clips.All.Count);
            state = $"clip {shown.Key} {image != null} {length} {age} {c.Mark} {at}/{count}";
            draw = () => Art.Browse(color, shown, image, length, age, c.Mark, at, count, panel);
        }
        else (state, draw, ring) = StatusOf(c, color, panel);

        var payload = new JsonObject();
        void Put(string key, string value) { if (c.Sent.GetValueOrDefault(key) != value) { c.Sent[key] = value; payload[key] = new JsonObject { ["value"] = value }; } }
        state += $" {ColorTranslator.ToHtml(color)} {panel}";
        if (c.Drawn != state) { c.Drawn = state; Put("canvas", draw()); }
        Put("ring", PanelArt.Ring(Str(c.Settings, "ring", "app") == "off" || ring == null ? null : ColorTranslator.ToHtml(ring.Value), panel));
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private BoldModel BoldOf(Ctx c)
    {
        var color = ColorOf(c); int count = Math.Max(1, _clips.All.Count);
        int At(Clip x) => Math.Max(0, _clips.All.ToList().FindIndex(y => y.Path == x.Path));
        string Long(Clip x) => _clips.Length(x) is { } s ? Time(Math.Round(s)) : "";
        if (c.Shown is { } clip && c.Trim > 0)
        {
            _clips.End(clip);
            return Bold.Trim(color, Enumerable.Range(0, 4).Select(i => BoldArt.Copy(_clips.Moment(clip, i))).ToList(), c.Trim / (_clips.Length(clip) ?? 60), c.Trim);
        }
        if (c.Shown is { } shown) return Bold.Browse(color, shown.Name, BoldArt.Copy(_clips.End(shown)), c.Mark ?? string.Join(" · ", new[] { Long(shown), shown.Age(DateTime.Now) }.Where(x => x != "")), At(shown), count, shown.Key);
        if (!_app.Running) return BoldDial.Closed("Clipper", BoldArt.AppIcon(ClipperApp.Exe), _app.Installed ? "Press to open" : "Not installed");
        if (_app.Editing) return Bold.Status(color, "Clipper", c.Mark ?? "Editor mode", "", BoldArt.AppIcon(ClipperApp.Exe), null, false);
        if (_new is { } saved && DateTime.UtcNow < _newUntil) return Bold.Browse(color, saved.Name, BoldArt.Copy(_clips.End(saved)), "Clip saved", 0, 1, saved.Key);
        var logo = BoldArt.Copy(Logo(c)) ?? BoldArt.AppIcon(ClipperApp.Exe); var title = _app.Game ?? "Desktop";
        if (_app.RecordingSince is { } since) return Bold.Status(BoldDial.Red, title, "Recording", Time(Math.Max(0, (DateTime.Now - since).TotalSeconds)), logo, 1, false);
        if (_app.Filled(SizeOf(c)) is { } f)
        {
            int secs = _app.Length(SizeOf(c)), ready = (int)(f * secs);
            return _app.SoundProblem ? Bold.Status(Art.Orange, title, "Sound problem", "", logo, f, false) : Bold.Status(color, title, c.Mark ?? "Clip of " + Length(secs), f >= .999 ? "Ready" : secs < 120 ? $"{ready} s" : Time(ready), logo, f, false);
        }
        return Bold.Status(color, _app.Game ?? "Clipper", c.Mark ?? (_app.Enabled ? "Waits for a game" : "Clipping is off"), "", logo, null, !_app.Enabled);
    }

    private (string, Func<string>, Color?) StatusOf(Ctx c, Color color, bool panel)
    {
        if (!_app.Running) return ("closed", () => Art.Status(color, "power", false, "Clipper", _app.Installed ? "Not running" : "Not installed", null, 0, color, panel), null);
        if (_app.Editing) return ("editing " + c.Mark, () => Art.Status(color, "edit", true, "Clipper", c.Mark ?? "Editor mode", null, 0, color, panel), null);
        var title = _app.Game ?? "Desktop";
        var now = DateTime.UtcNow;
        if (_new is { } saved && now < _newUntil)
        {
            var image = _clips.End(saved);
            return ($"saved {saved.Key} {image != null}", () => Art.Browse(color, saved, image, "", "", "Saved", 0, 1, panel), color);
        }
        if (_app.RecordingSince is { } since) { var t = Time(Math.Max(0, (DateTime.Now - since).TotalSeconds)); return ("rec " + t, () => Art.Status(color, "record", true, "Recording", t, null, 1, Art.Red, panel), Art.Red); }
        var logo = Logo(c);
        if (_app.Filled(SizeOf(c)) is { } f)
        {
            int secs = _app.Length(SizeOf(c)), ready = (int)(f * secs);
            if (_app.SoundProblem) return ($"sound {title} {ready}", () => Art.Status(Art.Orange, "sound", true, title, "Sound problem", null, f, color, panel), Art.Orange);
            var line = c.Mark ?? (secs < 120 ? $"{ready} s ready" : Time(ready) + " ready");
            return ($"on {title} {line} {logo != null}", () => Art.Status(color, "film", true, title, line, logo, f, color, panel), color);
        }
        if (_app.Enabled) return ("wait " + c.Mark, () => Art.Status(color, "film", true, "Clipper", c.Mark ?? "Waits for a game", null, 0, color, panel), null);
        return ($"off {title} {c.Mark}", () => Art.Status(color, "film", false, _app.Game ?? "Clipper", c.Mark ?? "Clipping is off", null, 0, color, panel), null);
    }

    private Task SendPi(Ctx c) => _pi != c.Id ? Task.CompletedTask : SendAsync(new JsonObject
    {
        ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
        ["payload"] = new JsonObject
        {
            ["installed"] = _app.Installed, ["running"] = _app.Running, ["editing"] = _app.Editing, ["accent"] = ColorTranslator.ToHtml(_app.Accent),
            ["size"] = DialSize.Effective(c.Settings), ["stacked"] = DialStack.StackLink.Stacked(c.Id),
            ["keys"] = new JsonObject { ["clip"] = _app.HasKey("hotkey"), ["record"] = _app.HasKey("record_hotkey"), ["toggle"] = _app.HasKey("master_hotkey"), ["screenshot"] = _app.HasKey("screenshot_hotkey"), ["short"] = _app.HasKey("short_hotkey"), ["long"] = _app.HasKey("long_hotkey") },
            ["lengths"] = new JsonObject { ["clip"] = Length(_app.Length("clip")), ["short"] = Length(_app.Length("short")), ["long"] = Length(_app.Length("long")) },
        },
    });
}
