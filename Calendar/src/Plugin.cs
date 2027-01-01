using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace StanCalendar;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required bool Dial { get; init; }
    public JsonObject Settings { get; set; } = new();
    public readonly Dictionary<string, string> Sent = new();
    public string? Drawn;
    public bool LayoutSent, Pressed, HoldFired, Turned;
    public int Count, Seq;
    public DateTime LastUp = DateTime.MinValue;

    /// <summary>For a few seconds: an appointment after the first one, or the list of the day.</summary>
    public DateTime PeekUntil = DateTime.MinValue;
    public Item? Peek;
    public bool List;
    public int Page;
    public DateTime Appeared = DateTime.UtcNow;

    public void Home() { PeekUntil = DateTime.MinValue; Peek = null; List = false; Page = 0; }
}

/// <summary>Your next appointment on a key or a dial.</summary>
internal sealed class Plugin
{
    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(350), HoldTime = TimeSpan.FromMilliseconds(500), PeekKey = TimeSpan.FromSeconds(8), PeekDial = TimeSpan.FromSeconds(10), NewKey = TimeSpan.FromSeconds(1);
    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly Calendars _calendars = new();
    private readonly DialStack.StackLink _stack;
    private string? _pi;
    private readonly DateTime _started = DateTime.UtcNow;

    public Plugin(int port, string uuid, string register)
    {
        (_port, _uuid, _register) = (port, uuid, register);
        _stack = new("com.stan.calendar", m => WithGate(() => HandleAsync(m)), Log.Write);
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
            await Block.Heard(m, SendAsync);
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

    /// <summary>Every second a look at the clock; a picture is only made when it is a different one. Downloads only while a key or dial is in sight.</summary>
    private async Task TickAsync()
    {
        while (_ws.State == WebSocketState.Open)
        {
            var next = Task.Delay(1000);
            await WithGate(async () =>
            {
                if (_contexts.Count == 0) return;
                if (_calendars.Due) Refresh();
                DialSize.Refresh();
                foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
            });
            await next;
        }
    }

    /// <summary>In the background, so that a slow answer never holds up a press.</summary>
    private void Refresh() => Background(_calendars.RefreshAsync);

    private void Background(Func<Task> work) => _ = Task.Run(async () =>
    {
        try { await work(); } catch (Exception e) { Log.Write("calendar: " + e.GetType().Name); }
        await WithGate(async () =>
        {
            foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
            if (_pi != null && _contexts.TryGetValue(_pi, out var pi)) await SendPi(pi);
        });
    });

    // ---------- settings: keep in step with DEFAULTS in pi.html ----------

    private static string Str(JsonObject s, string key, string fallback) =>
        s[key] is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 ? t : fallback;

    private static int Int(JsonObject s, string key, int fallback) => int.TryParse(Str(s, key, ""), out int n) ? n : fallback;

    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none"
        : Str(c.Settings, key, key switch { "press1" or "tap" => "open", "press2" => c.Dial ? "none" : "next", "hold" or "touchHold" => "list", _ => "none" });

    private static int Orange(Ctx c) => Int(c.Settings, "orange", 15);
    private static int Red(Ctx c) => Int(c.Settings, "red", 5);

    /// <summary>The calendars this key shows, or null for all of them (also when those were removed).</summary>
    private HashSet<string>? Only(Ctx c)
    {
        // "calendar" is the single choice from before more than one could be chosen.
        var chosen = (c.Settings["calendars"] as JsonArray)?.Select(x => x?.ToString() ?? "") ?? [Str(c.Settings, "calendar", "all")];
        var ids = chosen.Where(id => _calendars.Find(id) != null).ToHashSet();
        return ids.Count > 0 ? ids : null;
    }

    private IEnumerable<Item> ItemsOf(Ctx c)
    {
        var only = Only(c);
        bool allDay = Str(c.Settings, "allDay", "off") == "on", free = Str(c.Settings, "free", "on") == "on";
        return _calendars.Items.Where(i => (only == null || only.Contains(i.Cal)) && (allDay || !i.AllDay) && (free || !i.Free));
    }

    private string ColorOf(Item i) => _calendars.Find(i.Cal)?.Color ?? "#5B8DEF";

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        if (ev == "systemDidWakeUp") { Refresh(); return; }
        var id = (string?)m["context"];
        var payload = m["payload"] as JsonObject;
        if (id == null) return;
        if (ev == "willAppear")
        {
            var c = _contexts[id] = new Ctx { Id = id, Dial = ((string?)m["action"])?.EndsWith(".dial") == true, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            if (c.Dial && DialSize.EnsureId(c.Settings)) await SaveAsync(c);
            await RenderAsync(c);
            if (!c.Dial && c.Settings["look"] == null)
                _ = Task.Delay(NewKey).ContinueWith(_ => WithGate(async () =>
                {
                    // Nobody just put it there: a key from 1.0.0. Written down, so that a later version leaves it alone as well.
                    if (_contexts.GetValueOrDefault(c.Id) != c || c.Settings["look"] != null) return;
                    c.Settings["look"] = "plain";
                    await SaveAsync(c);
                }));
            return;
        }
        if (ev == "willDisappear") { _contexts.Remove(id); return; }
        if (!_contexts.TryGetValue(id, out var ctx)) return;
        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (ctx.Dial && DialSize.EnsureId(ctx.Settings)) await SaveAsync(ctx);
                ctx.Home();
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
            case "propertyInspectorDidAppear":
                _pi = id;
                // Stream Deck opens the settings of a key at the moment you drop it on the deck. Only a key that is new and empty gets the style and border of now;
                // what is there right after starting was there already, also when its settings are open.
                if (!ctx.Dial && ctx.Settings.Count == 0 && DateTime.UtcNow - ctx.Appeared < NewKey && ctx.Appeared - _started > TimeSpan.FromSeconds(3)) { ctx.Settings["look"] = "border"; ctx.Settings["style"] = "calendar"; await SaveAsync(ctx); await RenderAsync(ctx); }
                await SendPi(ctx);
                break;
            case "propertyInspectorDidDisappear": if (_pi == id) _pi = null; break;
            case "sendToPlugin": await FromPi(ctx, payload ?? new()); break;
        }
    }

    private async Task FromPi(Ctx c, JsonObject p)
    {
        _pi = c.Id;
        var cal = (string?)p["id"] ?? "";
        switch ((string?)p["cmd"])
        {
            case "add":
                var link = (string?)p["link"];
                Background(async () =>
                {
                    var wrong = await _calendars.AddAsync(link);
                    await SendAsync(new JsonObject { ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["payload"] = new JsonObject { ["added"] = wrong == null, ["wrong"] = wrong } });
                });
                return;
            case "remove": Background(() => _calendars.RemoveAsync(cal)); return;
            case "refresh": Refresh(); return;
            case "change": _calendars.Change(cal, (string?)p["name"], (string?)p["color"]); foreach (var x in _contexts.Values.ToList()) await RenderAsync(x); break;
            case "opens": _calendars.SetOpens((string?)p["where"]); break;
        }
        await SendPi(c);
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
            case "open": Open(c, true); break;
            case "calendar": Open(c, false); break;
            case "next": await Step(c, 1); break;
            case "refresh": Refresh(); break;
            case "list":
                if (Peeking(c) && c.List) c.Home(); // again: back
                else { c.Home(); c.List = true; c.PeekUntil = DateTime.UtcNow + (c.Dial ? PeekDial : PeekKey); }
                await RenderAsync(c);
                break;
        }
    }

    private static bool Peeking(Ctx c) => DateTime.UtcNow < c.PeekUntil;

    /// <summary>What is on the key now.</summary>
    private Item? Current(Ctx c, List<Item> queue) => Peeking(c) && c.Peek != null && queue.Contains(c.Peek) ? c.Peek : queue.FirstOrDefault();

    private List<Item> QueueOf(Ctx c) => Agenda.Queue(ItemsOf(c), DateTime.UtcNow, Orange(c), Red(c));

    private async Task Step(Ctx c, int dir)
    {
        if (dir == 0) return;
        if (Peeking(c) && c.List) c.Page += dir;
        else
        {
            var queue = QueueOf(c);
            if (queue.Count == 0) return;
            int at = queue.IndexOf(Current(c, queue)!) + dir;
            // The key only goes forward and starts again; the dial stops at both ends.
            at = c.Dial ? Math.Clamp(at, 0, queue.Count - 1) : at % queue.Count;
            c.Home();
            if (at > 0) c.Peek = queue[at];
        }
        c.PeekUntil = c.Peek != null || c.List ? DateTime.UtcNow + (c.Dial ? PeekDial : PeekKey) : DateTime.MinValue;
        await RenderAsync(c);
    }

    private void Open(Ctx c, bool call)
    {
        if (_calendars.All.Count == 0) return;
        var item = Current(c, QueueOf(c));
        if (call && !(Peeking(c) && c.List) && item?.Call is { } link && Feed.CallLink(link) is { } safe) { Start(safe); return; }
        var day = (item != null && !(Peeking(c) && c.List) && item.Start > DateTime.UtcNow ? item.Start : DateTime.UtcNow).ToLocalTime();
        Start(_calendars.Opens == "outlook" ? "https://outlook.office.com/calendar/view/day" : $"https://calendar.google.com/calendar/r/day/{day.Year}/{day.Month}/{day.Day}");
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
        using var block = Block.Use(Block.Of(c.Id));
        var now = DateTime.UtcNow;
        if (!Peeking(c) && (c.Peek != null || c.List)) c.Home();
        var only = Only(c);
        bool panel = c.Dial && DialSize.IsPanel(c.Settings), stale = _calendars.Stale(only);
        var look = Look.Of(Str(c.Settings, "look", ""), Str(c.Settings, "color", ""));
        string style = c.Dial ? "dial" : Str(c.Settings, "style", "countdown"), ring = Agenda.Gray, sign;
        Func<string> draw;
        BoldModel? bold = null;

        var cals = _calendars.All.Where(x => only == null || only.Contains(x.Id)).ToList();
        if (cals.Count == 0) (sign, draw) = Message(c, panel, "Add calendar", "in the settings");
        else if (cals.All(x => x.LastOk == DateTime.MinValue)) (sign, draw) = cals.Any(x => x.Error != null) ? Message(c, panel, cals.First(x => x.Error != null).Error == Calendars.Offline ? "No connection" : "Check the link", "see the settings") : Message(c, panel, "Loading", "");
        else if (c.List)
        {
            var (day, items) = Agenda.Rest(ItemsOf(c), now);
            int size = day == null ? 4 : 3;
            // More than fits: the last line says how many are left, and a double-click or turn goes to the next page.
            int per = items.Count > size ? size - 1 : size, pages = Math.Max(1, (items.Count + per - 1) / per);
            c.Page = c.Dial ? Math.Clamp(c.Page, 0, pages - 1) : (c.Page % pages + pages) % pages;
            var rows = items.Skip(c.Page * per).Take(per).Select(i => new Row(i.AllDay ? "" : Agenda.Clock(i.Start), i.Title, ColorOf(i))).ToList();
            int more = Math.Max(0, items.Count - (c.Page + 1) * per);
            ring = "#5B8DEF";
            bold = Bold.List(day, rows, more, c.Page);
            sign = "list|" + panel + day + more + string.Join('|', rows);
            draw = () => c.Dial ? Art.DialList(day, rows, more, panel) : Art.KeyList(day, rows, more, look, style == "calendar");
        }
        else
        {
            var queue = QueueOf(c);
            if (Current(c, queue) is not { } item) (sign, draw) = Message(c, panel, "Nothing", "planned");
            else
            {
                var v = Agenda.Look(item, queue, now, Orange(c), Red(c), ColorOf(item));
                string? dot = cals.Count > 1 ? ColorOf(item) : null;
                ring = v.Color;
                if (c.Dial) bold = Bold.Next(v, queue.IndexOf(item), dot, stale);
                sign = $"{style}|{panel}|{stale}|{dot}|{v.Phase}|{v.Big}|{v.Sub}|{v.Minutes}|{v.Color}|{v.More}|{v.Item.Title}|{v.Item.Call != null}";
                draw = () => c.Dial ? Art.Dial(v, dot, stale, panel) : Art.Key(style, v, dot, stale, look);
                if (style == "agenda")
                {
                    int count = Math.Clamp(Int(c.Settings, "count", 2), 1, 4);
                    // One that you looked further to comes first.
                    var next = queue.Skip(Math.Max(0, queue.IndexOf(item))).Take(count).Select(i =>
                    {
                        var day = i.Start.ToLocalTime().Date;
                        return (Day: day == DateTime.Today ? "" : day.ToString("ddd", System.Globalization.CultureInfo.InvariantCulture), Time: i.AllDay ? "All day" : Agenda.Clock(i.Start), i.Title, Color: ColorOf(i));
                    }).ToList();
                    bool alarm = v.Phase is Phase.Now or Phase.Running || v.Color is Agenda.Orange or Agenda.Red;
                    var moment = v.Phase is Phase.Now or Phase.Running || v.Phase == Phase.Soon && v.Minutes < 100 ? Art.Label(v) : Agenda.DayName(item.Start, now);
                    var rim = alarm ? v.Color : next[0].Color;
                    sign = $"agenda|{stale}|{moment}|{rim}|{alarm}|{string.Join('|', next)}";
                    draw = () => Art.KeyAgenda(next, moment, rim, alarm, stale, look);
                }
                if (style == "calendar") { sign = $"{style}|{stale}|{v.Phase}|{Art.Label(v)}|{v.Color}|{v.Other}"; draw = () => Art.KeyCalendar(v, stale, look); }
            }
        }

        if (!c.Dial)
        {
            sign += "|" + style + look;
            if (c.Drawn == sign) return;
            c.Drawn = sign;
            await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = draw(), ["target"] = 0 } });
            return;
        }
        if (BoldDial.On(c.Id, c.Settings))
        {
            c.LayoutSent = false; c.Drawn = null; c.Sent.Clear(); // for when it gets its own look back
            var said = sign.Split('|');
            BoldDial.Show(c.Id, c.Settings, SendAsync, bold ?? Bold.Message(said[2] == "Nothing" ? "Nothing planned" : said[2], said[2] == "Nothing" ? "" : said[3], DateTime.Now));
            return;
        }
        if (!c.LayoutSent)
        {
            c.LayoutSent = true;
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = "layouts/canvas.json" } });
        }
        var payload = new JsonObject();
        if (c.Drawn != sign) { c.Drawn = sign; payload["canvas"] = new JsonObject { ["value"] = draw() }; }
        var line = PanelArt.Ring(Str(c.Settings, "ring", "app") == "off" ? null : ring, panel);
        if (c.Sent.GetValueOrDefault("ring") != line) { c.Sent["ring"] = line; payload["ring"] = new JsonObject { ["value"] = line }; }
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private static (string, Func<string>) Message(Ctx c, bool panel, string first, string second) =>
        ($"message|{panel}|{first}|{second}", () =>
        {
            if (c.Dial) return Art.DialMessage(first, second, panel);
            var look = Look.Of(Str(c.Settings, "look", ""), Str(c.Settings, "color", ""));
            return Str(c.Settings, "style", "") == "calendar" ? Art.KeyCalendarMessage(first == "Nothing" ? "Free" : first, look) : Art.KeyMessage(first, second, look);
        });

    /// <summary>The settings get names, colors and states; never a link.</summary>
    private Task SendPi(Ctx c) => _pi != c.Id ? Task.CompletedTask : SendAsync(new JsonObject
    {
        ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
        ["payload"] = new JsonObject
        {
            ["calendars"] = new JsonArray(_calendars.All.Select(x => (JsonNode)new JsonObject
            {
                ["id"] = x.Id, ["name"] = x.Name, ["color"] = x.Color, ["error"] = x.Error,
                ["at"] = x.LastOk == DateTime.MinValue ? null : Agenda.Clock(x.LastOk),
            }).ToArray()),
            ["opens"] = _calendars.Opens, ["size"] = DialSize.Effective(c.Settings), ["stacked"] = DialStack.StackLink.Stacked(c.Id),
        },
    });
}
