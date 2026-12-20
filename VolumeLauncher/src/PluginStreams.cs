using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Several streams at once. The streams panel: a hold on App Volume switches to the plugin's own Stream Deck + profile,
/// where every dial is one stream (turn: volume, press: play/pause, hold: mute) and the key above it and its screen let you
/// hear only that one (hold: fullscreen). The upper keys are for all streams at once. A swipe goes to the next four. Choose stream: press and turn on App Volume itself lets the sound jump from
/// stream to stream, without leaving the page.
/// </summary>
internal sealed partial class Plugin
{
    private const string StreamAction = "com.stan.gamevolume.stream", StreamBackAction = "com.stan.gamevolume.streamback",
        StreamKeyAction = "com.stan.gamevolume.streamkey", StreamAllAction = "com.stan.gamevolume.streamall";
    private const string StreamTurnKey = "appPressTurn", StreamOthersKey = "streamOthers", StreamBackKey = "streamBack";
    private const string StreamProfile = "profiles/Streams Plus", StreamLayout = "layouts/stream.json";
    private const int StreamDeckPlus = 7;

    /// <summary>One key of the streams panel: a stream (<see cref="Slot"/>), or something for all streams (<see cref="Do"/>).</summary>
    private sealed class StreamKey
    {
        public required string Id, Do;
        public string? Device, Sent;
        public int Slot;
        public StreamItem? Pressed;
        public CancellationTokenSource? Hold;
    }

    /// <summary>One dial of the streams panel.</summary>
    private sealed class StreamDial
    {
        public required string Id;
        public string? Device;
        /// <summary>Which stream: four per page.</summary>
        public int Slot;
        /// <summary>The stream it showed when the press began, so a press never lands on another one.</summary>
        public StreamItem? Pressed;
        public bool Used;
        public CancellationTokenSource? Hold;
        public readonly Dictionary<string, string> Sent = new();
    }

    // Another port only for tests beside the installed plugin.
    private readonly BrowserStreams _browserStreams = new(int.TryParse(Environment.GetEnvironmentVariable("GAMEVOLUME_STREAMS_PORT"), out var port) ? port : BrowserStreams.Port);
    private IStreamSource _streams = null!;
    private readonly Dictionary<string, StreamDial> _streamDials = new();
    private readonly Dictionary<string, StreamKey> _streamKeys = new();
    private readonly Dictionary<string, int> _deviceTypes = new();
    /// <summary>The settings of the App Volume dial that opened the panel.</summary>
    private Ctx? _streamsOpener;
    private DateTime _streamsUsed = DateTime.UtcNow, _streamsEmpty = DateTime.MaxValue;
    /// <summary>"Only this one": the stream, and which were muted before it.</summary>
    private StreamItem? _solo;
    private readonly Dictionary<StreamItem, bool> _beforeSolo = new();
    private readonly HashSet<StreamItem> _pausedByUs = new();
    /// <summary>What the keys for all streams muted or paused, to bring back.</summary>
    private readonly HashSet<StreamItem> _mutedByAll = new(), _pausedByAll = new();
    private int _streamsDirty;

    private void StartStreams()
    {
        _streams = _browserStreams;
        // Many small changes at once (a fast turn, three tabs) become one drawing.
        _streams.Changed += () =>
        {
            if (Interlocked.Exchange(ref _streamsDirty, 1) == 1) return;
            _ = Task.Delay(40).ContinueWith(_ => { Interlocked.Exchange(ref _streamsDirty, 0); return WithGate(RenderStreams); });
        };
        _ = Task.Run(_browserStreams.RunAsync);
        _ = Task.Run(async () =>
        {
            while (_ws.State == System.Net.WebSockets.WebSocketState.Open)
            {
                await Task.Delay(1000);
                if (_streamDials.Count > 0) await WithGate(StreamsTick);
            }
        });
    }

    private static string StreamTurn(Ctx c) => Str(c, StreamTurnKey, StreamingServices.IsBrowser(Str(c, "app", "")) ? "streams" : "seek");

    // ---------- the streams panel ----------

    private async Task OpenStreams(Ctx c)
    {
        if (!StreamingServices.IsBrowser(Str(c, "app", ""))) return;
        if (_streams.Items.Count == 0) { await ShowOverlay(c, _browserStreams.Seen ? "No streams" : "Reload extension"); return; }
        var device = c.Device != null && _deviceTypes.ContainsKey(c.Device) ? c.Device : _deviceTypes.FirstOrDefault(d => d.Value == StreamDeckPlus).Key;
        if (device == null || _deviceTypes[device] != StreamDeckPlus) { await ShowOverlay(c, "Stream Deck + only"); return; }
        _streamsOpener = c;
        _streamsUsed = DateTime.UtcNow;
        _streamsEmpty = DateTime.MaxValue;
        await SendAsync(new JsonObject
        {
            ["event"] = "switchToProfile", ["context"] = _uuid, ["device"] = device,
            ["payload"] = new JsonObject { ["profile"] = StreamProfile, ["page"] = 0 },
        });
    }

    /// <summary>Back to the profile you came from (Stream Deck remembers it), unless you already left yourself.</summary>
    private async Task CloseStreams(string? device)
    {
        if (device == null) return;
        await SendAsync(new JsonObject { ["event"] = "switchToProfile", ["context"] = _uuid, ["device"] = device, ["payload"] = new JsonObject() });
    }

    private async Task StreamsTick()
    {
        var dial = _streamDials.Values.FirstOrDefault();
        if (dial == null) return;
        await RenderStreams();
        var now = DateTime.UtcNow;
        _streamsEmpty = _streams.Items.Count > 0 ? DateTime.MaxValue : _streamsEmpty == DateTime.MaxValue ? now : _streamsEmpty;
        int idle = _streamsOpener != null && int.TryParse(Str(_streamsOpener, StreamBackKey, "60"), out var s) ? s : 60; // 0: never
        if ((_streamsEmpty != DateTime.MaxValue && now - _streamsEmpty > TimeSpan.FromSeconds(4)) || (idle > 0 && now - _streamsUsed > TimeSpan.FromSeconds(idle)))
        {
            _streamsUsed = now; // asked once, not every second
            _streamsEmpty = DateTime.MaxValue;
            await CloseStreams(dial.Device);
        }
    }

    /// <summary>The events of the panel's own dials and key; false for everything else.</summary>
    private async Task<bool> HandleStreams(string? ev, string? id, string? action, JsonObject m, JsonObject? payload)
    {
        if (ev == "deviceDidConnect" && (string?)m["device"] is { } connected) { _deviceTypes[connected] = (int?)m["deviceInfo"]?["type"] ?? -1; return true; }
        if (ev == "deviceDidDisconnect" && (string?)m["device"] is { } left) { _deviceTypes.Remove(left); return true; }
        if (id == null || action is not (StreamAction or StreamBackAction or StreamKeyAction or StreamAllAction)) return false;
        if (action is StreamKeyAction or StreamAllAction) { await HandleStreamKey(ev, id, action, m, payload); return true; }
        if (action == StreamBackAction)
        {
            if (ev == "keyUp") await CloseStreams((string?)m["device"]);
            return true;
        }
        if (ev == "willAppear")
        {
            int column = (int?)payload?["coordinates"]?["column"] ?? 0;
            int page = payload?["settings"]?["page"] is JsonValue p && p.TryGetValue<int>(out var n) ? n : 0;
            _streamDials[id] = new StreamDial { Id = id, Device = (string?)m["device"], Slot = page * 4 + column };
            _streamsUsed = DateTime.UtcNow; // also a swipe to the next page
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = id, ["payload"] = new JsonObject { ["layout"] = StreamLayout } });
            await RenderStream(_streamDials[id], _streams.Items);
            return true;
        }
        if (!_streamDials.TryGetValue(id, out var d)) return true;
        if (ev == "willDisappear") { d.Hold?.Cancel(); _streamDials.Remove(id); return true; }
        if (ev is not ("dialRotate" or "dialDown" or "dialUp" or "touchTap")) return true;

        _streamsUsed = DateTime.UtcNow;
        var items = _streams.Items;
        var item = d.Slot < items.Count ? items[d.Slot] : null;
        bool longTouch = payload?["hold"] is JsonValue h && h.TryGetValue<bool>(out var held) && held;
        switch (ev)
        {
            case "dialDown":
                d.Pressed = item;
                d.Used = false;
                d.Hold?.Cancel();
                var hold = d.Hold = new CancellationTokenSource();
                _ = Task.Delay(500, hold.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : WithGate(() =>
                {
                    if (hold.IsCancellationRequested || d.Pressed == null) return Task.CompletedTask;
                    d.Used = true;
                    EndSolo();
                    SetMuted(d.Pressed, !d.Pressed.Muted);
                    return RenderStreams();
                }));
                break;
            case "dialUp":
                d.Hold?.Cancel();
                if (!d.Used && d.Pressed is { } pressed)
                {
                    _pausedByUs.Remove(pressed);
                    _streams.Play(pressed, !pressed.Playing);
                }
                d.Pressed = null;
                break;
            case "dialRotate" when item != null:
                d.Used = true;
                d.Hold?.Cancel();
                int ticks = (int?)payload?["ticks"] ?? 0, volume = Math.Clamp(item.Volume + ticks * (_streamsOpener != null ? Step(_streamsOpener) : 5), 0, 100);
                if (item.Muted && ticks > 0) { EndSolo(); SetMuted(item, false); }
                _streams.Set(item, volume: volume);
                break;
            case "touchTap" when item != null && longTouch:
                _ = StreamFullscreen(item);
                return true;
            case "touchTap" when item != null:
                HearOnly(item);
                break;
        }
        await RenderStreams();
        return true;
    }

    private async Task HandleStreamKey(string? ev, string id, string action, JsonObject m, JsonObject? payload)
    {
        if (ev == "willAppear")
        {
            var settings = payload?["settings"];
            int column = (int?)payload?["coordinates"]?["column"] ?? 0;
            int page = settings?["page"] is JsonValue p && p.TryGetValue<int>(out var n) ? n : 0;
            var what = action == StreamAllAction && settings?["do"] is JsonValue w && w.TryGetValue<string>(out var text) ? text : "";
            await RenderStreamKey(_streamKeys[id] = new StreamKey { Id = id, Do = what, Device = (string?)m["device"], Slot = page * 4 + column }, _streams.Items);
            return;
        }
        if (!_streamKeys.TryGetValue(id, out var k)) return;
        if (ev == "willDisappear") { k.Hold?.Cancel(); _streamKeys.Remove(id); return; }
        if (ev is not ("keyDown" or "keyUp")) return;
        _streamsUsed = DateTime.UtcNow;
        var items = _streams.Items;
        if (ev == "keyDown")
        {
            k.Pressed = k.Do.Length == 0 && k.Slot < items.Count ? items[k.Slot] : null;
            if (k.Pressed == null) return;
            k.Hold?.Cancel();
            var hold = k.Hold = new CancellationTokenSource();
            _ = Task.Delay(500, hold.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : WithGate(() =>
            {
                if (hold.IsCancellationRequested || k.Pressed is not { } held) return Task.CompletedTask;
                k.Pressed = null;
                _ = StreamFullscreen(held);
                return Task.CompletedTask;
            }));
            return;
        }
        k.Hold?.Cancel();
        switch (k.Do)
        {
            case "mute": MuteAll(items); break;
            case "pause": PauseAll(items); break;
            case "live": foreach (var x in items.Where(x => x.CanLive)) _streams.ToLive(x); break;
            default: if (k.Pressed is { } pressed) HearOnly(pressed); k.Pressed = null; break;
        }
        await RenderStreams();
    }

    /// <summary>Only this stream, and it plays; once more: everything as it was.</summary>
    private void HearOnly(StreamItem item)
    {
        bool back = _solo == item;
        Solo(item);
        if (!back && !item.Playing) { _pausedByUs.Remove(item); _streams.Play(item, true); }
    }

    /// <summary>No sound at all, and back to what you heard.</summary>
    private void MuteAll(IReadOnlyList<StreamItem> items)
    {
        EndSolo();
        if (items.Any(x => !x.Muted))
        {
            _mutedByAll.Clear();
            foreach (var x in items.Where(x => !x.Muted)) { _mutedByAll.Add(x); SetMuted(x, true); }
            return;
        }
        var back = items.Where(_mutedByAll.Contains).ToList();
        foreach (var x in back.Count > 0 ? back : items) SetMuted(x, false);
        _mutedByAll.Clear();
    }

    private void PauseAll(IReadOnlyList<StreamItem> items)
    {
        if (items.Any(x => x.Playing))
        {
            _pausedByAll.Clear();
            foreach (var x in items.Where(x => x.Playing)) { _pausedByAll.Add(x); _streams.Play(x, false); }
            return;
        }
        var back = items.Where(_pausedByAll.Contains).ToList();
        foreach (var x in back.Count > 0 ? back : items) _streams.Play(x, true);
        _pausedByAll.Clear();
    }

    /// <summary>Brings this stream's own tab and window to the front and makes it fullscreen; once more: out of it.</summary>
    private async Task StreamFullscreen(StreamItem item)
    {
        try
        {
            var front = Native.GetForegroundWindow();
            bool wasFull = Native.FillsMonitor(front);
            if (await _streams.Show(item) is not { Length: > 1 } title) return;
            // A browser that calls itself Chrome (Brave, Vivaldi) is known by the dial that opened the panel.
            var apps = new[] { item.App, _streamsOpener != null ? Str(_streamsOpener, "app", "") : "" }.Distinct();
            var hwnd = apps.SelectMany(WindowControl.AppWindows).FirstOrDefault(h => Native.WindowTitle(h).Contains(title.Trim(), StringComparison.OrdinalIgnoreCase));
            if (hwnd == IntPtr.Zero) { SettingsStore.Log("stream fullscreen: no window with its title"); return; }
            if (Native.FillsMonitor(hwnd) && !Native.IsIconic(hwnd))
            {
                // Already fullscreen: out of it when you were looking at it, otherwise in front is enough.
                if (front == hwnd && wasFull) await WindowControl.ToggleFullscreen(hwnd, browser: true);
                else WindowControl.Activate(hwnd);
                return;
            }
            await WindowControl.ToggleFullscreen(hwnd, refocus: true, browser: true);
        }
        catch (Exception e) { SettingsStore.Log("stream fullscreen: " + e.Message); }
    }

    private async Task RenderStreamKey(StreamKey k, IReadOnlyList<StreamItem> items)
    {
        bool any = items.Count > 0;
        var image = k.Do switch
        {
            "mute" => StreamKeys.Mute(any, items.All(x => x.Muted)),
            "pause" => StreamKeys.PauseAll(any, items.All(x => !x.Playing)),
            "live" => StreamKeys.Live(items.Any(x => x.CanLive)),
            _ => StreamKeys.Stream(k.Slot < items.Count ? items[k.Slot] : null),
        };
        if (image == k.Sent) return;
        k.Sent = image;
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = k.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    /// <summary>Sound on or off; sound on at 0% would still be silent, so that starts at half.</summary>
    private void SetMuted(StreamItem item, bool muted) => _streams.Set(item, !muted && item.Volume == 0 ? 50 : null, muted);

    /// <summary>Only this stream, the rest muted. Once more on the same one: everything as it was before.</summary>
    private void Solo(StreamItem item)
    {
        var items = _streams.Items;
        if (_solo == item)
        {
            foreach (var x in items) if (_beforeSolo.TryGetValue(x, out var was) && x.Muted != was) SetMuted(x, was);
            EndSolo();
            return;
        }
        if (_solo == null) foreach (var x in items) _beforeSolo[x] = x.Muted;
        _solo = item;
        Listen(item, false);
    }

    private void EndSolo() { _solo = null; _beforeSolo.Clear(); }

    /// <summary>The sound goes to this stream. The others are muted, or paused when they can be: a live stream runs on.</summary>
    private void Listen(StreamItem item, bool pauseOthers)
    {
        foreach (var x in _streams.Items)
        {
            if (x == item) continue;
            if (pauseOthers && !x.Live) { if (x.Playing) { _pausedByUs.Add(x); _streams.Play(x, false); } }
            else if (!x.Muted) SetMuted(x, true);
        }
        if (item.Muted) SetMuted(item, false);
        if (_pausedByUs.Remove(item) && !item.Playing) _streams.Play(item, true);
    }

    private async Task RenderStreams()
    {
        if (_streamDials.Count + _streamKeys.Count > 0)
        {
            var items = _streams.Items;
            foreach (var k in _streamKeys.Values.ToList()) await RenderStreamKey(k, items);
            foreach (var d in _streamDials.Values.ToList()) await RenderStream(d, items);
        }
        foreach (var c in _contexts.Values.Where(c => c.Stream != null).ToList()) await RenderDial(c);
    }

    private async Task RenderStream(StreamDial d, IReadOnlyList<StreamItem> items)
    {
        var parts = d.Slot < items.Count
            ? StreamParts(items[d.Slot], items[d.Slot].Note.Length > 0 ? items[d.Slot].Note : _solo == items[d.Slot] ? "Only this" : "")
            : NoStream(d.Slot % 4 == 0 && items.Count <= d.Slot ? (d.Slot == 0 ? "No streams" : "No more streams") : "");
        // The ring says which streams you hear.
        bool panel = _streamsOpener == null || InPanel(_streamsOpener); // the same size as the dial you came from
        bool heard = d.Slot < items.Count && items[d.Slot] is { Muted: false, Playing: true, Volume: > 0 };
        parts["ring"] = new() { ["value"] = PanelArt.Ring(heard ? items[d.Slot].Color ?? "#FFFFFF" : null, panel) };
        parts["base"] = new() { ["opacity"] = panel ? 0 : 1 };
        await SendParts(d.Id, d.Sent, parts);
    }

    private async Task SendParts(string context, Dictionary<string, string> sent, Dictionary<string, JsonObject> parts)
    {
        var payload = new JsonObject();
        foreach (var (key, value) in parts)
        {
            var json = value.ToJsonString();
            if (sent.GetValueOrDefault(key) == json) continue;
            sent[key] = json;
            payload[key] = value;
        }
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = context, ["payload"] = payload });
    }

    private static Dictionary<string, JsonObject> StreamParts(StreamItem s, string note)
    {
        bool silent = s.Muted;
        // Without a picture the service's logo takes its place.
        var picture = s.Cover ?? s.Badge;
        return new()
        {
            ["icon"] = new() { ["value"] = picture ?? "images/media/play.svg", ["opacity"] = silent ? 0.45 : 1 },
            ["badge"] = new() { ["value"] = s.Badge ?? "images/media/panel.svg", ["opacity"] = s.Cover != null && s.Badge != null ? 1 : 0 },
            ["name"] = new() { ["value"] = s.Title, ["color"] = silent ? "#9A9A9A" : Standard },
            ["status"] = new() { ["value"] = s.Subtitle },
            ["note"] = new() { ["value"] = note.Length > 0 ? note : s.Playing ? "" : "Paused" },
            ["volumeIcon"] = new() { ["value"] = Icons.Volume(s.Volume, silent), ["opacity"] = 1 },
            ["percent"] = new() { ["value"] = silent ? "Mute" : $"{s.Volume}%", ["color"] = silent ? "#8C8C8C" : Standard },
            ["progress"] = new() { ["value"] = s.Volume, ["bar_fill_c"] = silent ? MutedBar : Standard, ["opacity"] = silent ? 0.6 : 1 },
        };
    }

    private static Dictionary<string, JsonObject> NoStream(string text) => new()
    {
        ["icon"] = new() { ["value"] = "images/media/play.svg", ["opacity"] = 0 },
        ["badge"] = new() { ["value"] = "images/media/panel.svg", ["opacity"] = 0 },
        ["name"] = new() { ["value"] = "", ["color"] = Standard },
        ["status"] = new() { ["value"] = "" },
        ["note"] = new() { ["value"] = text },
        ["volumeIcon"] = new() { ["value"] = Icons.Volume(0, true), ["opacity"] = 0 },
        ["percent"] = new() { ["value"] = "", ["color"] = Standard },
        ["progress"] = new() { ["value"] = 0, ["bar_fill_c"] = MutedBar, ["opacity"] = 0 },
    };

    // ---------- which of several videos the App Volume dial shows ----------

    private readonly Dictionary<string, StreamItem> _shownStream = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Windows knows one video per browser, and with several open that is often not the one you hear. The extension knows
    /// them all: the dial shows the video you hear, and one you paused stays until you hear another. Returns also which
    /// video it is, so its service is known and not guessed from the open tabs.
    /// </summary>
    private (MediaInfo? Info, StreamItem? Item) HeardStream(string app, MediaInfo? reported)
    {
        static bool Heard(StreamItem x) => x is { Muted: false, Playing: true, Volume: > 0 };
        var items = _streams.Items.Where(x => x.Media != null && x.App.Equals(app, StringComparison.OrdinalIgnoreCase)).ToList();
        if (items.Count == 0) return (reported, null);
        lock (_shownStream)
        {
            var title = reported?.Title.Trim() ?? "";
            var same = title.Length == 0 ? null : items.Where(x => x.Media!().Title.Trim().Equals(title, StringComparison.OrdinalIgnoreCase)).OrderByDescending(Heard).FirstOrDefault();
            var last = _shownStream.GetValueOrDefault(app) is { } l && items.Contains(l) ? l : null;
            // Something else that plays in this browser, on a site the extension does not read.
            if (reported is { Playing: true } && same == null) return (reported, null);
            var pick = same != null && Heard(same) ? same
                : last != null && Heard(last) ? last
                : items.FirstOrDefault(Heard) ?? last ?? same;
            if (pick == null) return (reported, null);
            _shownStream[app] = pick;
            return pick == same ? (reported, same) : (pick.Media!(), pick);
        }
    }

    // ---------- choosing a stream on the App Volume dial itself ----------

    /// <summary>Press and turn with two or more streams: to the next or previous one, and the sound follows.</summary>
    private async Task<bool> ChooseStream(Ctx c, int ticks)
    {
        if (c.Action != AppAction || StreamTurn(c) != "streams" || !StreamingServices.IsBrowser(Str(c, "app", ""))) return false;
        var items = _streams.Items.ToList();
        if (items.Count < 2 || ticks == 0) return false;
        int now = ChosenStream(c) is { } shown ? items.IndexOf(shown) : items.FindIndex(x => x is { Muted: false, Playing: true });
        // Nothing heard yet: the first step is the first stream (or the last).
        int next = now < 0 ? (ticks > 0 ? 0 : items.Count - 1) : (now + Math.Sign(ticks) + items.Count) % items.Count;
        c.Stream = items[next];
        c.StreamUntil = DateTime.UtcNow.AddSeconds(3);
        int turn = ++c.StreamTurn;
        // Turning past a stream does not let it be heard.
        _ = Task.Delay(250).ContinueWith(_ => WithGate(() =>
        {
            if (turn != c.StreamTurn || c.Stream == null) return Task.CompletedTask;
            EndSolo();
            Listen(c.Stream, Str(c, StreamOthersKey, "mute") == "pause");
            return RenderStreams();
        }));
        _ = Task.Delay(3050).ContinueWith(_ => WithGate(() => turn == c.StreamTurn && _contexts.ContainsKey(c.Id) ? RenderDial(c) : Task.CompletedTask));
        await RenderDial(c);
        return true;
    }

    private StreamItem? ChosenStream(Ctx c) => c.Stream != null && DateTime.UtcNow < c.StreamUntil && _streams.Items.Contains(c.Stream) ? c.Stream : null;

    private async Task<bool> RenderChosenStream(Ctx c)
    {
        if (ChosenStream(c) is not { } s) { c.Stream = null; return false; }
        if (c.Layout != StreamLayout)
        {
            c.Layout = StreamLayout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = StreamLayout } });
        }
        var items = _streams.Items.ToList();
        var parts = StreamParts(s, s.Note.Length > 0 ? s.Note : $"{items.IndexOf(s) + 1} of {items.Count}");
        parts["base"] = Base(c);
        await SendParts(c.Id, c.MediaSent, parts);
        return true;
    }
}
