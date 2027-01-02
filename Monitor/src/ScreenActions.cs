using System.Text.Json;
using System.Text.Json.Nodes;

namespace MonitorPlugin;

/// <summary>The newer actions: PC / Console over two keys, the HDR and Night light keys and the Screen dial.</summary>
internal static partial class Program
{
    private const string Uuid = "com.stan.monitor";
    private static DialStack.StackLink? _stack;
    private static StanDialCover.CoverHost? _cover;

    private static List<Screen> _screens = new();
    private static bool? _night;
    private static DateTime _brightnessAt;
    /// <summary>A display that is switching now, and what it goes to: Windows takes a second or two.</summary>
    private static readonly Dictionary<string, bool> HdrBusy = new();

    /// <summary>The evening setting: what to go back to. Kept on disk, so it also works after a restart.</summary>
    private sealed class EveningState { public bool Night { get; set; } public Dictionary<string, double> Screens { get; set; } = new(); }
    private static readonly string EveningPath = Path.Combine(Log.Dir, "evening.json");
    private static EveningState _evening = new();

    private static void StartScreens()
    {
        try { if (File.Exists(EveningPath)) _evening = JsonSerializer.Deserialize<EveningState>(File.ReadAllText(EveningPath)) ?? new(); _evening.Screens ??= new(); }
        catch (Exception e) { Log.Write("evening: " + e.Message); _evening = new(); }
        _stack = new(Uuid, m => Locked(() => Handle(m)), Log.Write);
        _cover = new(Uuid, Send, Log.Write);
        _ = _stack.RunAsync();
        _ = _cover.RunAsync();
        Brightness.Failed = failed => _ = Task.Run(async () =>
        {
            Log.Write("brightness not taken by " + (Ddc.EdidName(failed) ?? failed));
            await Locked(() => RenderAll("screen"));
            await Task.Delay(2100);
            Brightness.Refresh();
            await Locked(() => RenderAll("screen"));
        });
    }

    private static void SaveEvening()
    {
        try { File.WriteAllText(EveningPath, JsonSerializer.Serialize(_evening)); }
        catch (Exception e) { Log.Write("evening save: " + e.Message); }
    }

    private static string KindOf(JsonObject m) => (m["action"] as JsonValue)?.ToString() switch
    {
        Uuid + ".side" => "side", Uuid + ".hdr" => "hdr", Uuid + ".night" => "night", Uuid + ".screen" => "screen", _ => "input",
    };

    private static void Place(Ctx c, JsonObject m, JsonObject? payload)
    {
        c.Device = (m["device"] as JsonValue)?.ToString() ?? "";
        if (payload?["coordinates"] is not JsonObject at) return;
        c.Column = (int?)at["column"] ?? -1;
        c.Row = (int?)at["row"] ?? -1;
    }

    /// <summary>A number, also when it was written as text; the fallback when it is something else or out of range.</summary>
    private static int Num(Ctx c, string key, int fallback, int min, int max) =>
        c.Settings[key] is JsonValue v && double.TryParse(v.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? (int)Math.Round(n) : fallback;

    private static Look LookOf(Ctx c) => Look.Of(Str(c, "look", ""), Str(c, "color", ""));

    private static async Task Show(Ctx c, string hash, Func<string> picture)
    {
        using var block = GameVolume.Block.Use(GameVolume.Block.Of(c.Id));
        hash += GameVolume.Block.Now;
        if (hash == c.Hash) return;
        c.Hash = hash;
        var image = picture();
        await Send(c.Kind == "screen"
            ? new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject { ["canvas"] = image } }
            : new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    private static async Task RenderAll(string kind)
    {
        foreach (var c in Contexts.Values.Where(c => c.Kind == kind).ToList())
            try { await Render(c); } catch (Exception e) { Log.Write($"render {kind}: {e.Message}"); }
    }

    // ---------- PC / Console ----------

    /// <summary>
    /// Whose monitor and inputs count. A key without a monitor of its own takes those of another PC / Console key beside
    /// it, else of any key of this plugin that knows both a PC and a second device: you set it up once.
    /// </summary>
    private static Ctx Base(Ctx c)
    {
        if (Str(c, "monitor", "").Length > 0) return c;
        var set = Contexts.Values.Concat(Remembered.Values).Where(x => x.Kind is "side" or "input" && Str(x, "monitor", "").Length > 0).Distinct().ToList();
        return set.FirstOrDefault(x => x.Kind == "side" && x.Device == c.Device && x.Row == c.Row && Math.Abs(x.Column - c.Column) == 1)
            ?? set.FirstOrDefault(x => Target(x, true) > 0 && Target(x, false) > 0) ?? c;
    }

    private static bool Auto(Ctx c) => Str(c, "side", "auto") is not ("pc" or "second");

    private static Ctx? Beside(Ctx c, int columns) => c.Column < 0 ? null : Contexts.Values.FirstOrDefault(x =>
        x != c && x.Kind == "side" && x.Device == c.Device && x.Row == c.Row && x.Column == c.Column + columns);

    /// <summary>True for the PC side. On automatic the keys next to each other take turns, from the left: PC, second device.</summary>
    private static bool IsPcSide(Ctx c)
    {
        if (!Auto(c)) return Str(c, "side", "") == "pc";
        int before = 0;
        while (Beside(c, -before - 1) is { } left && Auto(left)) before++;
        // One other key beside it that has a side of its own: this is the other side.
        if (before == 0 && !(Beside(c, 1) is { } r && Auto(r)) && (Beside(c, -1) ?? Beside(c, 1)) is { } other) return Str(other, "side", "") != "pc";
        return before % 2 == 0;
    }

    /// <summary>-1, or which part of one frame over two keys this is. Only when both keys want it.</summary>
    private static int BlockPart(Ctx c)
    {
        static bool Wants(Ctx x) => Str(x, "block", "off") == "on" && LookOf(x).Kind == "border";
        if (!Wants(c)) return -1;
        bool pc = IsPcSide(c);
        return Beside(c, pc ? 1 : -1) is { } other && Wants(other) && IsPcSide(other) != pc ? pc ? 0 : 1 : -1;
    }

    private static async Task PressSide(Ctx c)
    {
        var from = Base(c);
        var key = Str(from, "monitor", "");
        bool pc = IsPcSide(c);
        int now = Current.GetValueOrDefault(key, -1), target = Target(from, pc);
        if (key.Length == 0 || target < 0) { await Alert(c); return; }
        // Already on a second device: pressing goes to the next one, if there are more.
        if (target == now) return;
        await SwitchTo(from, target, pressed: c);
    }

    private static async Task RenderSide(Ctx c)
    {
        var from = Base(c);
        var key = Str(from, "monitor", "");
        bool pc = IsPcSide(c), online = key.Length > 0 && _connected.Contains(key);
        int now = Current.GetValueOrDefault(key, -1), pcInput = Int(from, "pcInput", -1);
        bool nowPc = now > 0 && (now == pcInput || InputDevice(from, now) == "pc"), nowSecond = now > 0 && !nowPc && IsSecondDevice(from, now);
        bool on = online && (pc ? nowPc : nowSecond);
        int shown = !pc && nowSecond ? now : Target(from, pc);
        string device = pc ? "pc" : shown > 0 ? InputDevice(from, shown) : "ps5";
        string? icon = shown > 0 ? Mapped(from, "icons", shown) : null;
        var look = LookOf(c);
        int part = BlockPart(c);
        // Only as a switch when both keys want it, as half a slot says nothing.
        static bool Knob(Ctx x) => Str(x, "blockShows", "fill") == "switch";
        look = look with { Switch = part >= 0 && Knob(c) && Beside(c, pc ? 1 : -1) is { } half && Knob(half) };
        if (c.Slides) return; // Slide draws it, and comes back here
        // Only when the monitor went to another input: a key also changes sides when the key beside it arrives, as a page opens.
        bool swapped = c.WasOn is { } was && was != on && now != c.WasInput && online && (pc ? nowSecond : nowPc) == !on;
        (c.WasOn, c.WasInput) = (online && now > 0 ? on : null, now);
        if (swapped && look.Kind == "border" && (Beside(c, -1) ?? Beside(c, 1)) is { } next && IsPcSide(next) != pc)
        {
            c.Slides = true;
            _ = Slide(c, next.Column < c.Column, (t, right) => ScreenArt.Side(device, icon, on, look, part, t, right));
            return;
        }
        await Show(c, $"{pc}|{device}|{icon}|{on}|{look}|{part}", () => ScreenArt.Side(device, icon, on, look, part));
    }

    private const double SlideTime = .7;

    /// <summary>The light goes from one key to the other; both keys draw their own part of it at the same time.</summary>
    private static async Task Slide(Ctx c, bool right, Func<double, bool, string> picture)
    {
        try
        {
            var start = DateTime.UtcNow;
            for (double t = 0; t < 1; t = (DateTime.UtcNow - start).TotalSeconds / SlideTime)
            {
                string image;
                using (GameVolume.Block.Use(GameVolume.Block.Of(c.Id))) image = picture(t, right);
                await Send(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
                await Task.Delay(40);
            }
        }
        catch (Exception e) { Log.Write("slide: " + e.Message); }
        await Locked(() => { c.Slides = false; c.Hash = null; return Contexts.GetValueOrDefault(c.Id) == c ? RenderSide(c) : Task.CompletedTask; });
    }

    private static bool _sidesDue;

    /// <summary>What a key shows also depends on the keys beside it, and those come one by one when you open a page.</summary>
    private static void RenderSidesSoon()
    {
        if (_sidesDue) return;
        _sidesDue = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(40);
            await Locked(() => { _sidesDue = false; return RenderAll("side"); });
        });
    }

    // ---------- the displays ----------

    private static string Model(string key) => Ddc.Known.GetValueOrDefault(key)?.Model is { Length: > 0 } m ? m : Ddc.EdidName(key) ?? "Display";

    /// <summary>Your own name for a display; else its model, with where it stands when there are more of that model.</summary>
    private static string NameOf(string key)
    {
        if (Ddc.Known.GetValueOrDefault(key)?.Name is { Length: > 0 } name) return name;
        var model = Model(key);
        var twins = _screens.Where(s => Model(s.Key) == model).ToList();
        int at = twins.FindIndex(s => s.Key == key);
        if (at >= 0 && twins.Count == 1)
        {
            // The same monitor on another port: Windows sees a new one, but the name you gave it still fits.
            var before = Ddc.Known.Values.Where(k => k.Model == model && k.Name.Length > 0).Select(k => k.Name).Distinct().ToList();
            return before.Count == 1 ? before[0] : model;
        }
        if (at < 0) return model;
        if (twins.Count > 2) return $"{model} {at + 1}";
        var other = twins[1 - at]; var self = twins[at];
        return $"{model} " + (self.X != other.X ? self.X < other.X ? "left" : "right" : self.Y < other.Y ? "top" : "bottom");
    }

    private const string AllScreens = "all";

    /// <summary>The displays that count for "All".</summary>
    private static List<Screen> Included(Ctx c)
    {
        var skip = (c.Settings["skip"] as JsonArray ?? new()).Select(x => (x as JsonValue)?.ToString() ?? "").ToHashSet();
        var list = _screens.Where(s => !skip.Contains(s.Key)).ToList();
        return list.Count > 0 ? list : _screens;
    }

    /// <summary>The chosen display; null for all of them.</summary>
    private static string? Chosen(Ctx c)
    {
        var key = Str(c, "screen", AllScreens);
        if (key == AllScreens || _screens.Any(s => s.Key == key)) return key == AllScreens ? null : key;
        // On another port a monitor gets another key; the part between the first two # is its model.
        static string Type(string k) => k.Split('#') is { Length: > 2 } p ? p[1] : k;
        var same = _screens.Where(s => Type(s.Key) == Type(key)).ToList();
        return same.Count == 1 ? same[0].Key : key;
    }

    private static List<Screen> Targets(Ctx c) => Chosen(c) is { } key ? _screens.Where(s => s.Key == key).ToList() : Included(c);

    private static bool ScreensShown => Contexts.Values.Any(c => c.Kind is "hdr" or "night" or "screen");

    private static void ReadScreens()
    {
        try { _screens = Screens.List(); } catch (Exception e) { Log.Write("displays: " + e.Message); }
        _night = NightLight.Read();
        // For somebody else's log: which displays there are. With HDR on, many do not let their brightness be changed.
        var now = string.Join(", ", _screens.Select(s => $"{Model(s.Key)} (display {s.Display}{(s.Primary ? ", main" : "")}, HDR {(s.Hdr == null ? "no" : s.Hdr == true ? "on" : "off")})"));
        if (now == _screensSaid) return;
        _screensSaid = now;
        Log.Write("displays: " + now);
    }

    private static string _screensSaid = "";

    private static async Task PollScreens()
    {
        if (!ScreensShown) return;
        ReadScreens();
        await RenderAll("hdr");
        await RenderAll("night");
        await RenderAll("screen");
        if (DateTime.UtcNow - _brightnessAt > TimeSpan.FromSeconds(30)) ReadBrightnessSoon();
    }

    private static void ReadBrightnessSoon()
    {
        if (!Contexts.Values.Any(c => c.Kind == "screen")) return;
        _brightnessAt = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            try { Brightness.Refresh(); } catch (Exception e) { Log.Write("brightness: " + e.Message); }
            await Locked(() => RenderAll("screen"));
        });
    }

    private static async Task ScreenAppeared(Ctx c)
    {
        Log.Write("shown: " + c.Kind);
        ReadScreens();
        await Render(c);
        if (c.Kind == "screen") ReadBrightnessSoon();
    }

    // ---------- HDR, Night light and the dial ----------

    private static string ScreenGesture(Ctx c, string key) => Str(c, key, key switch // keep in step with screen.html
    {
        "click" => "hdr", "doubleClick" => "normal", "hold" => "evening", "tap" => "next", "longTouch" => "evening", _ => "none",
    });

    private static async Task HandleScreen(Ctx c, string ev, JsonObject? payload)
    {
        switch (ev)
        {
            case "didReceiveSettings":
                c.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                await Render(c);
                break;
            case "keyDown" when c.Kind == "hdr": await ToggleHdr(c, warn: true); break;
            case "keyDown" when c.Kind == "night": await SetNight(c, !(_night ?? false)); break;
            case "dialRotate": await TurnDial(c, payload); break;
            case "dialDown": DialDown(c); break;
            case "dialUp": await DialUp(c); break;
            case "stackCancel": CancelPending(c); c.Pressed = c.Turned = c.LongFired = false; c.Clicks = 0; break;
            case "touchTap": await DoScreen(c, ScreenGesture(c, payload?["hold"] is JsonValue h && h.TryGetValue<bool>(out var held) && held ? "longTouch" : "tap")); break;
            case "propertyInspectorDidAppear": await SendScreenPi(c); break;
            case "sendToPlugin": await OnScreenPi(c, payload ?? new()); break;
        }
    }

    private static async Task TurnDial(Ctx c, JsonObject? payload)
    {
        int ticks = payload?["ticks"] is JsonValue v && v.TryGetValue<int>(out var t) ? t : 0;
        if (ticks == 0) return;
        bool pressed = payload?["pressed"] is JsonValue p && p.TryGetValue<bool>(out var down) ? down : c.Pressed;
        if (pressed)
        {
            CancelPending(c); // not a hold, and not a click when it comes up
            c.Clicks = 0;
            c.Turned = true;
            if (!Bool(c, "lock", false)) { await ChooseScreen(c, ticks); return; }
        }
        // One step at a time while pressed, for a dial that stays on its display.
        if (Brightness.Turn(Targets(c).Select(s => s.Key).ToList(), ticks, pressed ? 1 : Num(c, "step", 5, 1, 25))) await RenderAll("screen");
        else ReadBrightnessSoon();
    }

    /// <summary>All displays, then each one, and round again.</summary>
    private static async Task ChooseScreen(Ctx c, int steps)
    {
        var list = new List<string> { AllScreens };
        list.AddRange(_screens.Select(s => s.Key));
        int at = Math.Max(0, list.IndexOf(Chosen(c) ?? AllScreens));
        c.Settings["screen"] = list[((at + steps) % list.Count + list.Count) % list.Count];
        c.ChoosingUntil = DateTime.UtcNow.AddSeconds(1.5);
        await Render(c);
        await SaveScreen(c);
        _ = Task.Run(async () => { await Task.Delay(1600); await Locked(() => Render(c)); });
    }

    private static Task SaveScreen(Ctx c) => Send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });

    private static void DialDown(Ctx c)
    {
        c.Pressed = true;
        c.Turned = c.LongFired = false;
        CancelPending(c); // the second press of a double-click
        if (ScreenGesture(c, "hold") == "none") return;
        After(c, 500, () => { c.Pending = null; c.LongFired = true; c.Clicks = 0; return DoScreen(c, ScreenGesture(c, "hold")); });
    }

    private static async Task DialUp(Ctx c)
    {
        bool counts = c.Pressed && !c.Turned && !c.LongFired;
        c.Pressed = c.Turned = c.LongFired = false;
        if (!counts) { c.Clicks = 0; return; }
        CancelPending(c);
        c.Clicks++;
        if (c.Clicks >= 2 || ScreenGesture(c, "doubleClick") == "none")
        {
            var g = c.Clicks >= 2 ? "doubleClick" : "click";
            c.Clicks = 0;
            await DoScreen(c, ScreenGesture(c, g));
            return;
        }
        After(c, 300, () => { c.Pending = null; c.Clicks = 0; return DoScreen(c, ScreenGesture(c, "click")); });
    }

    private static Task DoScreen(Ctx c, string what) => what switch
    {
        "hdr" => ToggleHdr(c, warn: false),
        "normal" => Normal(c),
        "evening" => ToggleEvening(c),
        "night" => SetNight(c, !(_night ?? false)),
        "next" when !Bool(c, "lock", false) => ChooseScreen(c, 1),
        _ => Task.CompletedTask,
    };

    private static bool HdrOn(Screen s) => HdrBusy.TryGetValue(s.Key, out var to) ? to : s.Hdr == true;

    /// <param name="warn">Show that nothing happened when no display has HDR. The dial already shows it by having no HDR mark.</param>
    private static async Task ToggleHdr(Ctx c, bool warn)
    {
        var able = Targets(c).Where(s => s.Hdr != null).ToList();
        if (able.Count == 0) { if (warn) await Alert(c); return; }
        if (able.Any(s => HdrBusy.ContainsKey(s.Key))) return; // still switching
        bool on = !able.Any(s => s.Hdr == true);
        var change = able.Where(s => s.Hdr != on).Select(s => s.Key).ToList();
        foreach (var key in change) HdrBusy[key] = on;
        await RenderAll("hdr");
        await RenderAll("screen");
        _ = Task.Run(async () =>
        {
            bool good = true;
            foreach (var key in change)
                try { good &= Screens.SetHdr(key, on); }
                catch (Exception e) { good = false; Log.Write("HDR: " + e.Message); }
            // Windows says what it did a moment later.
            for (int i = 0; good && i < 20; i++)
            {
                await Task.Delay(200);
                try { if (Screens.List().Where(s => change.Contains(s.Key)).All(s => s.Hdr == on)) break; } catch { }
            }
            await Locked(async () =>
            {
                foreach (var key in change) HdrBusy.Remove(key);
                ReadScreens();
                good &= _screens.Where(s => change.Contains(s.Key)).All(s => s.Hdr == on);
                Log.Write($"HDR {(on ? "on" : "off")}: {string.Join(", ", change.Select(NameOf))}{(good ? "" : " (failed)")}");
                await RenderAll("hdr");
                await RenderAll("screen");
                if (!good) await Alert(c);
            });
            // A display can have another brightness with HDR.
            await Task.Delay(3000);
            await Locked(() => { ReadBrightnessSoon(); return Task.CompletedTask; });
        });
    }

    private static async Task SetNight(Ctx c, bool on)
    {
        if (_night == null || !NightLight.Set(on)) { Log.Write("night light: Windows does not have a state that can be switched"); await Alert(c); return; }
        _night = on;
        Log.Write("night light " + (on ? "on" : "off"));
        await RenderAll("night");
        await RenderAll("screen");
    }

    /// <summary>To your fixed brightness; out of the evening setting first.</summary>
    private static async Task Normal(Ctx c)
    {
        var keys = Targets(c).Select(s => s.Key).ToList();
        if (keys.Any(_evening.Screens.ContainsKey)) await ToggleEvening(c);
        if (!Brightness.Together(keys, Num(c, "normal", 70, 0, 100))) { await Alert(c); return; }
        await RenderAll("screen");
    }

    /// <summary>The evening: dim, with the warm colors of Night light. Once more puts everything back.</summary>
    private static async Task ToggleEvening(Ctx c)
    {
        var keys = Targets(c).Select(s => s.Key).ToList();
        var back = keys.Where(_evening.Screens.ContainsKey).ToList();
        if (back.Count > 0)
        {
            Brightness.Set(back.ToDictionary(k => k, k => _evening.Screens[k]));
            foreach (var k in back) _evening.Screens.Remove(k);
            // Night light is for all displays together, so it stays until the last one is back.
            if (_evening.Screens.Keys.Any(k => _screens.Any(s => s.Key == k))) { SaveEvening(); }
            else
            {
                bool off = _evening.Night;
                _evening = new();
                SaveEvening();
                if (off && _night == true) await SetNight(c, false);
            }
        }
        else
        {
            var now = Brightness.Save(keys);
            if (now.Count == 0) { await Alert(c); return; }
            foreach (var (k, v) in now) _evening.Screens[k] = v;
            if (Bool(c, "warm", true) && _night == false) { await SetNight(c, true); _evening.Night = _night == true; }
            SaveEvening(); // first what to go back to, then the change
            double level = Num(c, "evening", 25, 0, 100);
            Brightness.Set(now.Keys.ToDictionary(k => k, _ => level));
        }
        await RenderAll("screen");
    }

    private static async Task RenderScreen(Ctx c)
    {
        var look = LookOf(c);
        if (c.Kind == "hdr")
        {
            var able = Targets(c).Where(s => s.Hdr != null).ToList();
            bool on = able.Any(HdrOn);
            if (GameVolume.Movement.Show(c.Id, on ? "on" : "off", "#9aa3b2", Send, able.Count > 0 ? on ? 1 : .5 : .4)) { c.Hash = null; return; }
            string text = Str(c, "showText", "on") == "off" ? "" : "HDR";
            await Show(c, $"{on}|{able.Count > 0}|{text}|{look}", () => ScreenArt.Switch(false, on, able.Count > 0, text, false, look));
            return;
        }
        if (c.Kind == "night")
        {
            if (GameVolume.Movement.Show(c.Id, _night == true ? "on" : "off", "#9aa3b2", Send, _night != null ? 1 : .4, _night == true)) { c.Hash = null; return; }
            string text = Str(c, "showText", "on") == "off" ? "" : "Night light";
            await Show(c, $"{_night}|{text}|{look}", () => ScreenArt.Switch(true, _night == true, _night != null, text, true, look));
            return;
        }

        // Stream Deck advises at most 10 pictures a second.
        var wait = c.Drawn.AddMilliseconds(100) - DateTime.UtcNow;
        if (wait > TimeSpan.Zero)
        {
            if (c.Due) return;
            c.Due = true;
            _ = Task.Run(async () => { await Task.Delay(wait); await Locked(() => { c.Due = false; return Contexts.GetValueOrDefault(c.Id) == c ? RenderScreen(c) : Task.CompletedTask; }); });
            return;
        }
        var targets = Targets(c);
        var chosen = Chosen(c);
        bool choosing = DateTime.UtcNow < c.ChoosingUntil;
        int? percent = Brightness.Of(targets.Select(s => s.Key));
        string label = chosen != null ? NameOf(chosen) : choosing ? "All displays" : "Brightness";
        bool hdr = targets.Any(HdrOn), evening = targets.Any(s => _evening.Screens.ContainsKey(s.Key));
        if (GameVolume.BoldDial.On(c.Id, c.Settings))
        {
            c.Hash = null; c.Bold = true;
            GameVolume.BoldDial.Show(c.Id, c.Settings, Send, Bold.Screen(percent, label, hdr, evening, GameVolume.BoldArt.Hex("#E8B93A")));
            c.Drawn = DateTime.UtcNow;
            return;
        }
        if (c.Bold)
        {
            c.Bold = false; // its own layout again
            await Send(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = "layouts/screen.json" } });
        }
        var before = c.Hash;
        await Show(c, $"{percent}|{label}|{choosing}|{hdr}|{evening}|{look}", () => ScreenArt.Dial(percent, label, choosing, hdr, evening, look));
        if (c.Hash != before) c.Drawn = DateTime.UtcNow;
    }

    // ---------- settings panel ----------

    private static readonly string[] ScreenControls = ["screen", "skip", "lock", "step", "normal", "evening", "warm", "click", "doubleClick", "hold", "tap", "longTouch"];
    private static readonly string[] ScreenLook = ["look", "color", "showText"];

    private static async Task OnScreenPi(Ctx c, JsonObject p)
    {
        bool changed = false;
        if ((p["reset"] as JsonValue)?.ToString() is { } part)
            foreach (var key in part == "controls" ? ScreenControls : part == "look" ? ScreenLook : ScreenControls.Concat(ScreenLook)) changed |= c.Settings.Remove(key);
        foreach (var key in ScreenControls.Concat(ScreenLook))
            if (p[key] is { } value) { c.Settings[key] = value.DeepClone(); changed = true; }
        if ((p["rename"] as JsonValue)?.ToString() is { Length: > 0 } monitor)
        {
            Ddc.SetName(monitor, ((p["name"] as JsonValue)?.ToString() ?? "").Trim());
            foreach (var other in Contexts.Values) other.Hash = null;
            foreach (var other in Contexts.Values.ToList()) await Render(other);
        }
        if (changed) await SaveScreen(c);
        await Render(c);
        await SendScreenPi(c);
    }

    private static async Task SendScreenPi(Ctx c)
    {
        ReadScreens();
        var skip = (c.Settings["skip"] as JsonArray ?? new()).Select(x => (x as JsonValue)?.ToString() ?? "").ToHashSet();
        var screens = new JsonArray();
        foreach (var s in _screens)
            screens.Add(new JsonObject { ["key"] = s.Key, ["label"] = NameOf(s.Key), ["name"] = Ddc.Known.GetValueOrDefault(s.Key)?.Name ?? "", ["model"] = Model(s.Key),
                ["known"] = Ddc.Known.ContainsKey(s.Key), ["hdr"] = s.Hdr != null, ["hdrOn"] = s.Hdr == true, ["brightness"] = Brightness.Of(s.Key), ["on"] = !skip.Contains(s.Key) });
        var look = LookOf(c);
        await Send(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
            ["payload"] = new JsonObject
            {
                ["kind"] = c.Kind, ["screens"] = screens, ["screen"] = Chosen(c) ?? AllScreens, ["lock"] = Bool(c, "lock", false),
                ["step"] = Num(c, "step", 5, 1, 25), ["normal"] = Num(c, "normal", 70, 0, 100), ["evening"] = Num(c, "evening", 25, 0, 100), ["warm"] = Bool(c, "warm", true),
                ["click"] = ScreenGesture(c, "click"), ["doubleClick"] = ScreenGesture(c, "doubleClick"), ["hold"] = ScreenGesture(c, "hold"),
                ["tap"] = ScreenGesture(c, "tap"), ["longTouch"] = ScreenGesture(c, "longTouch"), ["night"] = _night != null,
                ["look"] = look.Kind, ["color"] = $"#{look.Back.R:x2}{look.Back.G:x2}{look.Back.B:x2}", ["showText"] = Str(c, "showText", "on") == "off" ? "off" : "on",
            },
        });
    }
}
