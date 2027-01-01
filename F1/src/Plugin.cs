using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace F1;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Action { get; init; }
    public bool Encoder;
    public string? Hash;
    public CancellationTokenSource? Hold, Click;
    public bool HoldFired;
    /// <summary>In a Hold Dial Stack: the dial was turned during this press, so letting go is not a click.</summary>
    public bool Turned;
    public DateTime? HoldStart; // Hide: held since (its edge fills up until the hold counts)
    public int Clicks;
    public bool DialImageSet, Bold;
    public DateTime TurnedAt;
    public string Device = "";
    /// <summary>The dial's own Stream Deck settings (only Look → Size lives there).</summary>
    public JsonObject? Settings;
    /// <summary>Made before 1.34: without a look of its own the key keeps the one it had.</summary>
    public bool Old;
    /// <summary>Where the key is on the Stream Deck (-1: not on a fixed place, such as in a multi action).</summary>
    public int Col = -1, Row = -1;
    /// <summary>When the key was pressed last: its icon moves for a moment.</summary>
    public DateTime PressedAt = DateTime.MinValue;
    /// <summary>Track status: what the key shows and since when, so the lamps blink when it changes.</summary>
    public TrackState? Track;
    public DateTime TrackAt = DateTime.MinValue;
    /// <summary>Until then the key shows something else for a moment (LIGHTS ON, the time left).</summary>
    public DateTime NoteUntil = DateTime.MinValue;
    /// <summary>1 while the key's movement runs, so there is never a second one.</summary>
    public int Moving;
    /// <summary>Look → Size: this dial's own choice or "All dials" (DialSize); Panel by default.</summary>
    public bool Panel => GameVolume.DialSize.IsPanel(Settings);
}

internal sealed partial class Plugin
{
    private const string P = "com.stan.f1.", New = P + "new.";
    private const string Mode = P + "mode", Flags = P + "flags", Zone = P + "zone",
        Volume = P + "volume", Latency = P + "latency", Live = P + "live", Sync = P + "sync",
        Pause = P + "pause", Race = P + "race", Quali = P + "quali", Fullscreen = P + "fullscreen", Session = P + "session", Close = P + "close", Start = P + "start",
        Replay = P + "replay", Hide = P + "hide", Invite = P + "invite", Back = P + "back", Profile = P + "profile",
        RefreshKey = P + "refresh", GrandPrix = P + "gp", Weekend = P + "weekend", Weather = P + "weather", TopThree = P + "top3", Championship = P + "standings";

    /// <summary>
    /// The profiles this plugin brings along (manifest "Profiles"), by Stream Deck device type: 0 Stream Deck,
    /// 2 XL, 7 Stream Deck +. Stream Deck offers to install them with the plugin.
    /// </summary>
    private static readonly Dictionary<int, string> Profiles = new()
    {
        [0] = "profiles/F1 Race Control", [2] = "profiles/F1 Race Control XL", [7] = "profiles/F1 Race Control Plus",
    };

    /// <summary>Device id → Stream Deck device type (from deviceDidConnect).</summary>
    private readonly Dictionary<string, int> _deviceTypes = new();

    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Ctx> _contexts = new(); // keys that move read it outside the gate
    private readonly FlagEngine _flags;
    private readonly DialStack.StackLink _stack;
    private readonly Channel<JsonObject> _inbox = Channel.CreateUnbounded<JsonObject>();
    private bool _pairing, _busy;
    /// <summary>True while Close F1 runs: no new flags on the lights it just restored.</summary>
    private bool _closing;
    private string? _latencyPlayer;
    /// <summary>F1 Mode state: MultiViewer or the viewer is open; hidden = minimised and muted by a double click.</summary>
    private bool _f1Running, _hidden;
    /// <summary>F1 Mode's steps have run (desktop, apps, flags) since the last Close F1.</summary>
    private bool _f1ModeOn;
    /// <summary>Meeting (race weekend) of the session Race/Quali opened, for the expected order.</summary>
    private int? _sessionMeeting;
    private List<IntPtr> _hiddenWindows = new();
    private Dictionary<string, bool> _mutedBefore = new();
    /// <summary>Session key: 0 = clock or laps, 1 = weather.</summary>
    private string _sessionPage = SessionPages.Main;
    private DateTime _sessionPageAt;

    private MvState _mv = new();
    private List<string> _zones = new();
    /// <summary>Seconds of delay this plugin added on top of live (dial + pauses).</summary>
    private double _latency;
    private DateTime? _pausedAt;
    private string? _pairStatus;

    private static F1Settings S => Store.Current;

    public Plugin(int port, string uuid, string register)
    {
        _port = port; _uuid = uuid; _register = register;
        _flags = new FlagEngine(WithGate);
        _stack = new("com.stan.f1", m => { _inbox.Writer.TryWrite(m); return Task.CompletedTask; }, Store.Log);
    }

    // ------------------------------------------------------------ plumbing

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = Task.Run(PollLoop);
        _ = Task.Run(HandleLoop);
        _ = Task.Run(RestLoop);
        if (OperatingSystem.IsWindows() && Store.TestDir == null) _ = _stack.RunAsync();
        Remote.Hide = () => WithGateResult(HideAsync);
        Remote.Refresh = _ => RefreshStreamsAsync();
        MvSetups.OutOfSight = () => OutOfSight; // not under the gate: it takes the gate itself to redraw
        Remote.OpenProfile = () => WithGateResult(async () =>
        {
            foreach (var (dev, type) in _deviceTypes)
                if (Profiles.TryGetValue(type, out var profile))
                {
                    await SendAsync(new JsonObject { ["event"] = "switchToProfile", ["context"] = _uuid, ["device"] = dev, ["payload"] = new JsonObject { ["profile"] = profile } });
                    Store.Log($"F1-profiel: '{profile}' gevraagd op {dev} (type {type})");
                    return $"asked for '{profile}' (device type {type})";
                }
            return "no Stream Deck with a profile of this plugin (" + string.Join(",", _deviceTypes.Values) + ")";
        });
        Remote.Start(RequestRemote, () => { lock (_jobLock) return _busy; }, async () =>
        {
            // Only for a setup Race/Quali opened, and not while a job (opening, closing) runs.
            lock (_jobLock) if (_busy) return false;
            if (!MvSetups.Active) return false;
            await MvSetups.UpdateRestSlotsAsync(force: true);
            return true;
        });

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
            var message = JsonNode.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length))!.AsObject();
            await GameVolume.Block.Heard(message, SendAsync);
            _inbox.Writer.TryWrite(message);
        }
    }

    /// <summary>Handles events one by one and in order, off the receive loop.</summary>
    private async Task HandleLoop()
    {
        await foreach (var msg in _inbox.Reader.ReadAllAsync())
            await WithGate(() => HandleAsync(msg));
    }

    private Task WithGate(Func<Task> f) => WithGate(f, CancellationToken.None);

    /// <summary>Runs f under the gate and returns its result.</summary>
    private async Task<T> WithGateResult<T>(Func<Task<T>> f)
    {
        T result = default!;
        await WithGate(async () => result = await f());
        return result;
    }

    /// <summary>Runs f under the gate; a cancelled token gives up while still waiting (throws OperationCanceledException).</summary>
    private async Task WithGate(Func<Task> f, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try { await f(); }
        catch (Exception e) { Store.Log("error: " + e); }
        finally { _gate.Release(); }
    }

    /// <summary>Long jobs (apps, desktops, layouts) run outside the gate so dials and flags keep working.</summary>
    /// <remarks>
    /// One job runs at a time, and every press looks at what is running or waiting first:
    /// - the same job again (Race while Race is starting): nothing, it is already on its way;
    /// - F1 Mode while Race/Quali starts: nothing, those include F1 Mode;
    /// - Race while Quali starts (or the other way round): the one starting stops, the new one follows;
    /// - Race/Quali while F1 Mode starts: follows right after it (F1 Mode then skips its own layout);
    /// - Close (hold): stops whatever runs, forgets what waits, and closes;
    /// - anything while closing: nothing.
    /// The keys involved show "…" meanwhile.
    /// </remarks>
    /// <summary>
    /// Race / Quali / Practice asked for by another app (F1 Party), optionally for a given F1 TV session.
    /// Runs as if the key was pressed; that key (when it is on the Stream Deck) shows the result.
    /// </summary>
    private bool RequestRemote(string kind, string? contentId)
    {
        var action = kind == "quali" ? Quali : Race;
        Ctx? key = null;
        try { key = _contexts.Values.ToArray().FirstOrDefault(x => x.Action == action); } // keys may appear meanwhile
        catch (InvalidOperationException) { }
        var c = key ?? new Ctx { Id = "", Action = action };
        Request(c, kind, contentId);
        return true;
    }

    /// <param name="contentId">Open this F1 TV session instead of the live or latest one (F1 Party, a weekend key).</param>
    /// <param name="meeting">The race weekend of that session when a weekend key chose it: then it also starts where
    /// you left off, as with Race and Quali (F1 Party decides that itself).</param>
    private void Request(Ctx c, string kind, string? contentId = null, int? meeting = null)
    {
        Func<Task<bool>> job = kind switch
        {
            "close" => CloseF1Async,
            "mode" => StartF1Async,
            _ => () => OpenLayoutAsync(kind, closeCurrent: true, contentId, meeting),
        };
        lock (_jobLock)
        {
            string? run = _running?.Kind, pend = _pending?.Kind;
            if (kind == "close")
            {
                if (run == "close") return;
                if (_busy)
                {
                    _pending = (c, kind, job);
                    _jobCts?.Cancel();
                    Store.Log($"Close F1: {run} wordt afgebroken");
                    return;
                }
            }
            else
            {
                if (run == "close" || pend == "close") { Store.Log($"{kind}: genegeerd, F1 wordt gesloten"); return; }
                if (run == kind || pend == kind) { Store.Log($"{kind}: is al bezig"); return; }
                if (kind == "mode" && (run is "race" or "quali" or "practice" || pend is "race" or "quali" or "practice"))
                { Store.Log($"F1 Mode: zit al in {pend ?? run}"); return; }
                if (_busy)
                {
                    _pending = (c, kind, job);
                    if (run is "race" or "quali" or "practice") { _jobCts?.Cancel(); Store.Log($"{kind}: {run} stopt, {kind} komt ervoor in de plaats"); }
                    else Store.Log($"{kind}: na {run}");
                    return;
                }
                // Already done and still there: no second round of windows, just to F1's desktop.
                if (kind is "race" or "quali" or "practice" && _layoutOpen == kind && _f1ModeOn && _f1Running && contentId == null)
                {
                    Store.Log($"{kind}: staat al open");
                    _ = Task.Run(async () =>
                    {
                        if (S.ModeDesktop != "current") await Desktops.GoToNamedAsync(S.DesktopName);
                        await Ok(c);
                    });
                    return;
                }
            }
            _busy = true;
            _running = (c, kind, job);
        }
        _ = Task.Run(RunJobsAsync);
    }

    private async Task RunJobsAsync()
    {
        while (true)
        {
            Ctx c; string kind; Func<Task<bool>> job; CancellationTokenSource cts;
            lock (_jobLock)
            {
                (c, kind, job) = _running!.Value;
                cts = _jobCts = new CancellationTokenSource();
            }
            // Close itself is never cancelled; it is what the others are cancelled for.
            Job.Token = kind == "close" ? CancellationToken.None : cts.Token;
            bool ok = false, cancelled = false;
            try { Store.Log($"{kind}: start"); ok = await job(); Store.Log($"{kind}: {(ok ? "klaar" : "mislukt")}"); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { cancelled = true; Store.Log($"{kind}: afgebroken"); }
            catch (Exception e) { Store.Log($"{kind}: {e}"); }
            Job.Token = CancellationToken.None;
            if (!cancelled) await (ok ? Ok(c) : Alert(c));
            lock (_jobLock)
            {
                _jobCts = null;
                cts.Dispose();
                if (_pending is not { } next) { _busy = false; _running = null; return; }
                _pending = null;
                _running = next;
            }
        }
    }

    private readonly object _jobLock = new();
    private (Ctx Ctx, string Kind, Func<Task<bool>> Job)? _running, _pending;
    private CancellationTokenSource? _jobCts;
    /// <summary>Race or Quali whose layout opened completely (since the last Close F1).</summary>
    private volatile string? _layoutOpen;
    /// <summary>F1 TV session (content id) the open layout belongs to.</summary>
    private volatile string? _layoutContent;

    /// <summary>Race or Quali waits for the running F1 Mode: that then leaves the layout to it.</summary>
    private bool LayoutWaiting
    {
        get { lock (_jobLock) return _pending?.Kind is "race" or "quali" or "practice"; }
    }

    /// <summary>The key's job is running or waiting: show "…" on it.</summary>
    private bool IsBusy { get { lock (_jobLock) return _busy; } }
    /// <summary>The Race/Quali being opened has its session in MultiViewer (kept or opened).</summary>
    private bool _sessionOk;

    private bool IsWorking(string action)
    {
        lock (_jobLock) return _running?.Ctx.Action == action || _pending?.Ctx.Action == action;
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

    // A remote request without its key on the Stream Deck has no context to show the result on.
    private Task Alert(Ctx c) => c.Id == "" ? Task.CompletedTask : SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });
    /// <summary>It worked: the key itself moves and shows it, without the check mark of Stream Deck over it.</summary>
    private static Task Ok(Ctx _) => Task.CompletedTask;

    private async Task PollLoop()
    {
        while (_ws.State == WebSocketState.Open)
        {
            var state = await MultiViewer.StateAsync();
            if (state.Online) await MainAudio.RefreshAsync(); // sound of the stream on the main monitor
            else MainAudio.Reset();
            _ = Schedule.RefreshAsync(); // at most every 30 minutes
            PollBoards(state);
            await WithGate(async () =>
            {
                bool wasOnline = _mv.Online;
                _mv = state;
                if (!state.Online)
                {
                    if (wasOnline) { _latency = 0; _pausedAt = null; _latencyPlayer = null; MvSetups.Active = false; }
                    if (_flags.Active) await _flags.BackToNormalAsync();
                }
                else if (!_closing) await _flags.UpdateAsync(state);
                TrackNewStream(state.Main);
                FollowPause(state.Main);
                _f1Running = state.Online || Desktops.IsRunning(Uf1.Process);
                if (!_f1Running && _hidden) { _hidden = false; _hiddenWindows = new(); _mutedBefore = new(); }
                await RenderAllAsync();
                // Size set for all dials (here or in another plugin): the open settings page shows it too.
                GameVolume.DialSize.Refresh();
                if (GameVolume.DialSize.Version != _dialSizeSeen)
                {
                    _dialSizeSeen = GameVolume.DialSize.Version;
                    if (_piContext != null && _contexts.TryGetValue(_piContext, out var shown)) await SendPi(shown);
                }
            });
            // the Session key's page may need more than the basic state (leader, fastest lap, chance of rain)
            if (_sessionPage != SessionPages.Main) _ = SessionPages.RefreshAsync(_sessionPage, state);
            // F1 Party for the Party and Start together keys, every 2 s (every tick while the lights count down)
            if ((_ticks % 4 == 0 || _party?.Countdown > 0) && (F1Party.Installed || _contexts.Values.Any(c => c.Action is Sync or Start or Close)))
            {
                var party = await F1Party.InfoAsync();
                await WithGate(async () =>
                {
                    TakeParty(party);
                    // F1 Party decides where F1 opens: its own desktop (with its name) or the current one
                    if (party?.Desktop is { } d)
                    {
                        S.ModeDesktop = d.Length == 0 ? "current" : "f1";
                        if (d.Length > 0) S.DesktopName = d;
                    }
                    await RenderAllAsync();
                });
            }
            // where you are in the session, for Race/Quali to pick up there next time (not while a key is opening one)
            if (_ticks % 10 == 0 && state.Online && !IsBusy) await StartPoint.RememberAsync();
            if (++_ticks % 4 == 0 && _f1Running)
            {
                try { Apps.KeepBattleModeOnTop(); } catch (Exception e) { Store.Log("battle mode voor: " + e.Message); }
            }
            // Windows' own edge and rounded corners off on every F1 window (new ones included), so the
            // desktop never shows through as a thin line between them.
            if (_ticks % 10 == 0 && _f1Running)
            {
                try { Seams.Flatten(); } catch (Exception e) { Store.Log("randen: " + e.Message); }
            }
            await Task.Delay(state.Online ? 500 : 2000);
        }
    }

    private int _ticks, _dialSizeSeen;
    private string? _piContext;

    /// <summary>Every 30 s: keep the best-of-the-rest onboards on the two best drivers outside the top teams.</summary>
    private async Task RestLoop()
    {
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(30_000);
            if (!_mv.Online || _mv.Timing == null || _closing) continue;
            try { await MvSetups.UpdateRestSlotsAsync(); }
            catch (Exception e) { Store.Log("best of the rest: " + e.Message); }
            // Battle mode follows the order during a race opened with the Race key.
            if (MvSetups.Active && S.BattleLive && _mv.Timing?["SessionInfo"]?["Type"]?.ToString() == "Race")
            {
                try { await UpdateBattleAsync(); }
                catch (Exception e) { Store.Log("battle mode: " + e.Message); }
            }
        }
    }

    // ------------------------------------------------------------ events

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var ctxId = (string?)m["context"];
        // Since 1.34 the action list has its own ids for the keys that existed already (com.stan.f1.new.race), so a
        // key from before is known by its old id and keeps its look. Everything else about them is the same.
        var given = (string?)m["action"];
        bool made = given?.StartsWith(New) == true;
        var action = made ? P + given![New.Length..] : given;
        var payload = m["payload"] as JsonObject;

        if (ev == "deviceDidConnect" && (string?)m["device"] is { } dev)
        {
            _deviceTypes[dev] = (int?)m["deviceInfo"]?["type"] ?? -1;
            return;
        }
        if (ev == "willAppear" && ctxId != null && action != null)
        {
            _contexts[ctxId] = new Ctx
            {
                Id = ctxId, Action = action, Old = !made && action is not (GrandPrix or Weekend or Weather or TopThree or Championship), Encoder = (string?)payload?["controller"] == "Encoder", Device = (string?)m["device"] ?? "",
                Settings = payload?["settings"]?.DeepClone() as JsonObject,
                Col = (int?)payload?["coordinates"]?["column"] ?? -1, Row = (int?)payload?["coordinates"]?["row"] ?? -1,
            };
            var added = _contexts[ctxId];
            added.Settings ??= new JsonObject();
            if (added.Encoder && GameVolume.DialSize.EnsureId(added.Settings))
                await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = ctxId, ["payload"] = added.Settings.DeepClone() });
            if (action == Zone && _zones.Count == 0) await LoadZonesAsync();
            await RenderAsync(added);
            if (action is GrandPrix or Weekend) await RenderWeekendAsync();
            return;
        }
        if (ev == "willDisappear" && ctxId != null)
        {
            // A Race/Quali key that leaves the screen while held must not save two seconds later.
            if (_contexts.Remove(ctxId, out var gone)) { gone.Hold?.Cancel(); gone.Hold = null; gone.Click?.Cancel(); gone.Click = null; }
            if (gone?.Action is GrandPrix or Weekend) await RenderWeekendAsync();
            return;
        }
        if (ctxId == null || !_contexts.TryGetValue(ctxId, out var c)) return;

        switch (ev)
        {
            case "keyDown": await KeyDown(c); break;
            case "keyUp": await KeyUp(c); break;
            case "dialRotate": c.Turned = true; c.TurnedAt = DateTime.UtcNow; await Rotate(c, (int?)payload?["ticks"] ?? 0); break;
            // In a Hold Dial Stack a hold goes to the next dial: act on letting go, which never comes after a hold.
            case "dialDown" when DialStack.StackLink.Stacked(c.Id): c.Turned = false; return;
            case "dialUp" when DialStack.StackLink.Stacked(c.Id): if (!c.Turned) await Push(c); break;
            case "dialDown": await Push(c); break;
            case "touchTap": await Touch(c); break;
            case "propertyInspectorDidAppear": _piContext = c.Id; await SendPi(c); break;
            case "sendToPlugin": await FromPi(c, payload ?? new()); break;
            case "didReceiveSettings": c.Settings = payload?["settings"]?.DeepClone() as JsonObject; c.Hash = null; if (c.Action is GrandPrix or Weekend) await RenderWeekendAsync(); break;
        }
        await RenderAllAsync();
    }

    private async Task KeyDown(Ctx c)
    {
        c.PressedAt = DateTime.UtcNow;
        if (c.Action == Sync) _partyMove = Art.PartyMove.None;
        Move(c);
        if (c.Action is Race or Quali or Mode or Sync or Hide)
        {
            // Hold 1 s = close F1 (F1 Mode, Race and Quali alike), for the Party key: leave the party, for
            // Hide: refresh every stream.
            // A short press is handled on key up.
            c.HoldFired = false;
            c.Hold?.Cancel();
            var cts = c.Hold = new CancellationTokenSource();
            const double hold = 1.0;
            if (c.Action == Hide)
            {
                // the key's edge fills up while you hold it, so you see when the refresh will start
                c.HoldStart = DateTime.UtcNow;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(150); // a short press shows nothing
                    while (!cts.IsCancellationRequested && !c.HoldFired && c.HoldStart != null)
                    {
                        await WithGate(() => RenderKey(c));
                        await Task.Delay(50);
                    }
                });
            }
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(TimeSpan.FromSeconds(hold), cts.Token); }
                catch (OperationCanceledException) { return; }
                // Key-up cancels under the gate first, so a release right at the limit never does both.
                await WithGate(async () =>
                {
                    if (cts.IsCancellationRequested) return;
                    c.HoldFired = true;
                    c.HoldStart = null;
                    c.Click?.Cancel();
                    c.Clicks = 0;
                    if (c.Action == Sync) _ = Task.Run(async () => await (await F1Party.CommandAsync("leave") ? Ok(c) : Alert(c)));
                    else if (c.Action == Hide) _ = Task.Run(() => RefreshStreamsKeyAsync(c));
                    else CloseF1Key(c);
                    await Task.CompletedTask;
                });
            });
            return;
        }

        switch (c.Action)
        {
            case Close:
                // The same as holding Race, Quali or F1 Mode: stop what is starting and close everything.
                CloseF1Key(c);
                await RenderAsync(c);
                break;
            case Session:
                // A session on track: open it with its own layout (practice, qualifying or race).
                // Nothing on track: the next page (weather, wind, rain, leader, fastest lap, incidents).
                if (Schedule.OnTrackNow() is { } onTrack)
                {
                    if (F1Party.Installed) _ = Task.Run(async () => { await MainWindowsFirstAsync(); await (await F1Party.CommandAsync("watch", "live") ? Ok(c) : Alert(c)); });
                    else Request(c, Schedule.KindOf(onTrack.Type, onTrack.Name));
                    break;
                }
                _sessionPage = SessionPages.Next(_sessionPage, _mv);
                _sessionPageAt = DateTime.UtcNow;
                await SessionPages.RefreshAsync(_sessionPage, _mv);
                await RenderAsync(c);
                break;
            case Flags:
                if (Hue.Paired || LookOf(c).Classic) await ToggleFlags();
                Note(c, 2);
                break;
            case GrandPrix:
                // One weekend further, a double-click one back; after 15 seconds the one that is on or comes next again.
                _prixClicks++;
                int click = ++_prixClick;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(280);
                    await WithGate(async () =>
                    {
                        if (click != _prixClick) return;
                        _ahead += _prixClicks == 2 ? -1 : _prixClicks;
                        _prixClicks = 0;
                        await RenderWeekendAsync();
                    });
                });
                var until = _aheadUntil = DateTime.UtcNow.AddSeconds(15);
                _ = Task.Run(async () =>
                {
                    await Task.Delay(15_000);
                    await WithGate(async () => { if (_aheadUntil == until) { _ahead = 0; await RenderWeekendAsync(); } });
                });
                foreach (var k in _contexts.Values.Where(k => k.Action == Weekend).ToList()) { k.PressedAt = DateTime.UtcNow; Move(k); }
                break;
            case Weekend: PressWeekend(c); break;
            case Championship:
                c.Settings ??= new JsonObject();
                c.Settings["teams"] = !ShowsTeams(c);
                await SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
                break;
            case Weather: _weatherAt = DateTime.MinValue; PollBoards(_mv); break; // look again now
            case Start:
                // Start together (F1 Party): the five lights for the whole party, then everyone plays
                if (!F1Party.Installed) { await Alert(c); break; }
                _ = Task.Run(async () => await (await F1Party.CommandAsync("start") ? Ok(c) : Alert(c)));
                break;
            case RefreshKey:
                _ = Task.Run(() => RefreshStreamsKeyAsync(c));
                break;
            case Replay:
                // 10 s back on the main stream; the onboards follow (F1 Party), and as the host the party too
                if (_mv.Main is not { } rp || !await MultiViewer.SeekRelativeAsync(rp.Id, -10)) { await Alert(c); break; }
                if (rp.Live) _latency += 10;
                await MultiViewer.SyncAsync(rp.Id);
                break;
            case Back:
                // back to the profile you came from (Stream Deck remembers it)
                await SendAsync(new JsonObject { ["event"] = "switchToProfile", ["context"] = _uuid, ["device"] = c.Device, ["payload"] = new JsonObject() });
                break;
            case Profile:
                // the F1 Race Control profile made for this Stream Deck, when the plugin brings one for it
                if (_deviceTypes.TryGetValue(c.Device, out var type) && Profiles.TryGetValue(type, out var profile))
                    await SendAsync(new JsonObject { ["event"] = "switchToProfile", ["context"] = _uuid, ["device"] = c.Device, ["payload"] = new JsonObject { ["profile"] = profile } });
                else { Store.Log($"F1-profiel: geen profiel voor dit type Stream Deck ({(_deviceTypes.TryGetValue(c.Device, out var t) ? t : -1)})"); await Alert(c); }
                break;
            case Invite:
                if (!F1Party.Installed) { await Alert(c); break; }
                _ = Task.Run(async () => await (await F1Party.CommandAsync("invite") ? Ok(c) : Alert(c)));
                break;
            case Live: await GoLive(c); break;
            case Pause: await TogglePause(c); break;
            case Fullscreen:
                if (_mv.Main is { } fs && await MultiViewer.SetFullscreenAsync(fs.Id, !fs.Fullscreen))
                    _mv.Players[_mv.Players.IndexOf(fs)] = fs with { Fullscreen = !fs.Fullscreen };
                else await Alert(c);
                break;
        }
    }

    private async Task KeyUp(Ctx c)
    {
        if (c.Action is not (Race or Quali or Mode or Sync or Hide)) return;
        c.Hold?.Cancel();
        c.Hold = null;
        c.HoldStart = null;
        if (c.HoldFired) return;
        if (c.Action == Hide) { await HideKeyAsync(c); return; }
        if (c.Action == Sync) { PartyClick(c); return; }
        if (c.Action != Mode)
        {
            // With F1 Party: it opens the race or qualifying the way its "Open with" says
            if (F1Party.Installed) _ = Task.Run(async () => { await MainWindowsFirstAsync(); await (await F1Party.CommandAsync("watch", LayoutKind(c)) ? Ok(c) : Alert(c)); });
            else Request(c, LayoutKind(c));
            return;
        }

        // F1 Mode: a second click within 350 ms makes a double click (hide/show); otherwise a single click.
        if (c.Click != null)
        {
            c.Click.Cancel();
            c.Click = null;
            await ToggleHiddenAsync(c);
            return;
        }
        var click = c.Click = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(350, click.Token); }
            catch (OperationCanceledException) { return; }
            await WithGate(async () =>
            {
                if (click.IsCancellationRequested) return;
                c.Click = null;
                if (_hidden) await ToggleHiddenAsync(c);           // hidden: bring it back
                else if (_f1ModeOn && _f1Running) await Ok(c);     // already running: nothing to do
                else Request(c, "mode");                           // start (or nothing when it already is)
            });
        });
    }

    /// <summary>
    /// Close F1 (the Close F1 key, or holding Race or Quali): F1 Party closes it when it runs, unless this plugin
    /// opened F1 itself (F1 Mode, or F1 Party's "Open with: Stream Deck"); then the plugin closes its own.
    /// </summary>
    private void CloseF1Key(Ctx c)
    {
        // F1 opened by this plugin: also after a restart of the plugin, when only the settings still know
        if (!F1Party.Installed || _f1ModeOn || S.F1DesktopId != null) { Request(c, "close"); return; }
        // the Start / end session key with nothing open: F1 Party comes up on its calendar to pick a session
        if (c.Action == Close && NoSession)
        {
            _ = Task.Run(async () => await (await F1Party.CommandAsync("calendar") ? Ok(c) : Alert(c)));
            return;
        }
        _ = Task.Run(async () =>
        {
            bool partyClosed = await F1Party.CommandAsync("close");
            // F1 Party ends its session and MultiViewer; Ultimate F1 Viewer, the lights and the F1 desktop are
            // this plugin's, so they are closed here as well (what is already closed is skipped).
            Store.Log($"End session: F1 Party {(partyClosed ? "gesloten" : "niet bereikbaar")}, nu de rest");
            Request(c, "close");
        });
    }

    /// <summary>
    /// Party key, counted over 350 ms: 1× not in a party: host one, in one: sync (a guest to the host; a host
    /// has everyone sync); 2× copy the party code; 3× send the Discord invite. Without F1 Party: 1× syncs the
    /// streams here.
    /// </summary>
    private void PartyClick(Ctx c)
    {
        c.Click?.Cancel();
        c.Clicks++;
        if (c.Clicks >= 3) { c.Click = null; c.Clicks = 0; _ = Task.Run(() => PartyGesture(c, 3)); return; }
        var click = c.Click = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(350, click.Token); }
            catch (OperationCanceledException) { return; }
            int n = 0;
            await WithGate(async () =>
            {
                if (click.IsCancellationRequested) return;
                c.Click = null;
                (n, c.Clicks) = (c.Clicks, 0);
                await Task.CompletedTask;
            });
            if (n > 0) await PartyGesture(c, n);
        });
    }

    private async Task PartyGesture(Ctx c, int clicks)
    {
        if (!F1Party.Installed) { if (clicks == 1) await SyncKeyAsync(c); else await Alert(c); return; }
        bool ok = clicks switch
        {
            1 => await F1Party.CommandAsync("party"),
            2 => await F1Party.CommandAsync("copy"),
            _ => await F1Party.CommandAsync("invite"),
        };
        await (ok ? Ok(c) : Alert(c));
        var party = await F1Party.InfoAsync();
        await WithGate(async () => { TakeParty(party); await RenderAllAsync(); });
    }

    /// <summary>
    /// Sync, one press: as a guest in an F1 Party, first to the host (F1 Party jumps and takes the onboards
    /// along); otherwise every stream to the main stream on the main monitor.
    /// </summary>
    private async Task SyncKeyAsync(Ctx c)
    {
        if (await F1Party.ModeAsync() == "guest")
        {
            Store.Log("sync: via F1 Party naar de host");
            await (await F1Party.SyncAsync() ? Ok(c) : Alert(c));
            return;
        }
        if (_mv.Main is { } main && await MultiViewer.SyncAsync(main.Id)) await Ok(c); else await Alert(c);
    }

    /// <summary>
    /// F1's own desktop while F1 runs on it ("F1", or the name in the settings), with its place in the list and
    /// whether it shows now. Null when F1 doesn't use its own desktop.
    /// </summary>
    private (int Index, bool OnIt)? F1Desktop()
    {
        if (!OperatingSystem.IsWindows() || S.ModeDesktop == "current" || !_f1Running) return null;
        // by name, else the desktop this plugin made for F1 (when Windows lost its name), also after the plugin
        // restarted (OpenDeck restarts plugins more often than Stream Deck does): that one is in the settings
        var (ids, cur) = Desktops.Info();
        Guid? saved = _f1Desk ?? (Guid.TryParse(S.F1DesktopId, out var g) ? g : null);
        // and else the desktop MultiViewer / the viewer are on (the name only in another registry view, or lost)
        Guid? found = Desktops.FindByName(S.DesktopName) ?? (saved is { } m && ids.IndexOf(m) > 0 ? m : (Guid?)null)
                      ?? Desktops.DesktopWithWindowsOf(MultiViewer.Process, Uf1.Process);
        if (found is not { } id) return null;
        int i = ids.IndexOf(id);
        return i > 0 ? (i, cur == i) : null;
    }

    /// <summary>
    /// Hide: with F1 on its own desktop, over to the first desktop (where F1 Party is) and back again; otherwise
    /// minimise F1's windows and mute everything, and back.
    /// </summary>
    private async Task HideKeyAsync(Ctx c) => await (await HideAsync() == "failed" ? Alert(c) : Ok(c));

    /// <summary>The Hide key without a key (also for the local test door): returns what it did.</summary>
    private async Task<string> HideAsync()
    {
        if (F1Desktop() is not { } fd)
        {
            var ctx = new Ctx { Id = "", Action = Hide };
            bool was = _hidden;
            await ToggleHiddenAsync(ctx);
            Store.Log($"hide: geen eigen F1-bureaublad, {(was ? "terug" : "geminimaliseerd")}");
            return was == _hidden ? "failed" : was ? "restored" : "minimised";
        }
        await Desktops.GoToAsync(fd.OnIt ? 0 : fd.Index);
        Store.Log($"hide: naar bureaublad {(fd.OnIt ? 1 : fd.Index + 1)}");
        return fd.OnIt ? "to desktop 1" : "to the F1 desktop";
    }

    private Guid? _f1Desk;

    /// <summary>
    /// Before F1 Party opens a session (Race, Quali, Session): first onto F1's desktop, then MultiViewer's and the
    /// viewer's main windows in view in their saved place, and only then the setup with its streams. Moving
    /// MultiViewer's main window while a setup opens put every stream in one place.
    /// </summary>
    private async Task MainWindowsFirstAsync()
    {
        if (!OperatingSystem.IsWindows() || !(Desktops.IsRunning(MultiViewer.Process) || Desktops.IsRunning(Uf1.Process))) return;
        try
        {
            var fd = await WithGateResult(() => Task.FromResult(F1Desktop()));
            if (fd is { OnIt: false } d) { await Desktops.GoToAsync(d.Index); await Task.Delay(400); }
            // MultiViewer's main window: its session page (#/content/…) or home, never a player or timing window
            var mains = (await Cdp.PagesAsync(S.MvPort))
                .Where(p => ((string?)p["url"] ?? "") is var u && u.Contains("main_window") &&
                            (u.Contains("#/content/") || u.EndsWith("main_window") || u.EndsWith("main_window#/")))
                .Select(p => (string?)p["title"] ?? "").Where(t => t.Length > 0).ToHashSet();
            if (MainWindows.ShowAndPlace(mains) > 0) await Task.Delay(500);
        }
        catch (Exception e) { Store.Log("hoofdvensters eerst: " + e.Message); }
    }

    /// <summary>Refresh running (the Hide key shows … meanwhile).</summary>
    private volatile bool _refreshing;

    /// <summary>Hold Hide: the stuck streams in MultiViewer reload and missing ones start again. A guest in an F1
    /// Party then syncs to the host's moment (also when the host is far behind live), like the Sync key.</summary>
    private async Task RefreshStreamsKeyAsync(Ctx c)
    {
        var done = await RefreshStreamsAsync();
        if (done != "failed" && await F1Party.ModeAsync() == "guest")
        {
            var synced = await F1Party.SyncAsync();
            Store.Log("Hide vasthouden: " + done + (synced ? ", sync met de host" : ", sync met de host mislukt"));
            if (synced && _refreshNote == "All OK") _refreshNote = "Synced";
        }
        _refreshNoteUntil = DateTime.UtcNow.AddSeconds(3);
        await WithGate(RenderAllAsync);
        _ = Task.Run(async () => { await Task.Delay(3100); await WithGate(RenderAllAsync); }); // back to Hide / Refresh
        await (done == "failed" ? Alert(c) : Ok(c));
    }

    /// <summary>What the last refresh did, shown on the key for a moment ("All OK", "2 fixed", "Synced").</summary>
    private string _refreshNote = "";
    private DateTime _refreshNoteUntil;
    private int _spin; // the refresh arrows' turn while it is busy

    /// <summary>The Hide key: Show / Hide; while held its edge fills up; refreshing: the
    /// arrows turn; then what it did. The Refresh key alike, without the Show / Hide part.</summary>
    private string RefreshStateKey(Ctx c, Motion m, string idle)
    {
        if (_refreshing) return Art.Key(Art.Refresh(Motion.Rest, _spin * 30), "Refresh", labelColor: Art.Amber);
        if (DateTime.UtcNow < _refreshNoteUntil)
            return Art.Key(Art.Refresh(m), _refreshNote, labelColor: _refreshNote == "Failed" ? Art.Rim : "#1fe06a", note: true);
        if (c.HoldStart is { } held && DateTime.UtcNow - held > TimeSpan.FromMilliseconds(150))
            return Art.WithEdgeProgress(idle, (DateTime.UtcNow - held).TotalSeconds / 1.0);
        return idle;
    }

    /// <summary>F1 is out of sight: hidden (minimised) or its own desktop is not the one showing.</summary>
    private bool OutOfSight => _hidden || (F1Desktop() is { } fd && !fd.OnIt);

    /// <summary>The refresh without a key (also for the local test door): returns what it did.</summary>
    private async Task<string> RefreshStreamsAsync()
    {
        if (_refreshing) return "busy";
        _refreshing = true;
        _refreshNote = "";
        await WithGate(RenderAllAsync);
        _ = Task.Run(async () => // the arrows turn while it works
        {
            while (_refreshing)
            {
                await Task.Delay(120);
                _spin++;
                await WithGate(async () => { foreach (var k in _contexts.Values.Where(k => k.Action is Hide or RefreshKey).ToList()) await RenderKey(k); });
            }
        });
        try
        {
            // out of sight (hidden, or on another desktop): new windows would land in the wrong place, so
            // missing streams and the best of the rest wait until F1 shows again
            bool away = await WithGateResult(() => Task.FromResult(OutOfSight));
            var (online, n, restarted) = await MultiViewer.RefreshStreamsAsync(restartMissing: !away);
            if (!online) { _refreshNote = "Failed"; return "failed"; }
            _refreshNote = n + restarted == 0 ? "All OK" : $"{n + restarted} fixed";
            var what = $"reloaded {n} stuck, restarted {restarted} missing";
            if (away) return what + " (F1 out of sight: nothing new started)";
            // and the best of the rest picked again (the setup Race/Quali opened, not while it is still opening)
            bool busy; lock (_jobLock) busy = _busy;
            if (S.RestEnabled && MvSetups.Active && !busy) { await MvSetups.UpdateRestSlotsAsync(force: true); return what + ", best of the rest updated"; }
            return what;
        }
        finally
        {
            _refreshing = false;
            await WithGate(RenderAllAsync);
        }
    }

    /// <summary>Double click on F1 Mode: minimise F1's windows and mute everything, or bring it all back.</summary>
    private async Task ToggleHiddenAsync(Ctx c)
    {
        if (!_hidden)
        {
            if (!_f1Running) { await Alert(c); return; }
            _hiddenWindows = Desktops.AppWindows(MultiViewer.Process, Uf1.Process);
            Desktops.Minimize(_hiddenWindows);
            _mutedBefore = _mv.Players.ToDictionary(p => p.Id, p => p.Muted);
            foreach (var p in _mv.Players.Where(p => !p.Muted)) await MultiViewer.SetMutedAsync(p.Id, true);
            _hidden = true;
        }
        else
        {
            Desktops.Restore(_hiddenWindows);
            foreach (var p in _mv.Players)
                if (_mutedBefore.TryGetValue(p.Id, out var wasMuted) && !wasMuted) await MultiViewer.SetMutedAsync(p.Id, false);
            _hiddenWindows = new(); _mutedBefore = new();
            _hidden = false;
        }
        await Ok(c);
    }

    private async Task Rotate(Ctx c, int ticks)
    {
        switch (c.Action)
        {
            case Flags:
                S.Brightness = Math.Clamp(S.Brightness + ticks * 13, 25, 254);
                Store.Save();
                await _flags.RefreshAsync();
                break;
            case Zone:
                if (_zones.Count == 0) await LoadZonesAsync();
                if (_zones.Count == 0) { await Alert(c); return; }
                if (_flags.Active) await _flags.BackToNormalAsync(); // old zone back first
                int i = Math.Max(0, _zones.IndexOf(S.Group));
                S.Group = _zones[((i + ticks) % _zones.Count + _zones.Count) % _zones.Count];
                Store.Save();
                _flags.InvalidateLights();
                break;
            case Volume:
            {
                // The stream on the main monitor (see MainAudio); turning down while muted stays muted.
                if (MainAudio.Current is not { } a) { await Alert(c); return; }
                double v = Math.Clamp(a.Volume + ticks * S.VolumeStep / 100.0, 0, 1);
                if (a.Muted && ticks <= 0) break;
                if (!await MainAudio.SetVolumeAsync(v)) await Alert(c);
                break;
            }
            case Latency:
                await ShiftLatency(c, ticks);
                break;
        }
    }

    private async Task Push(Ctx c)
    {
        if (SaysClosed(c))
        {
            if (!Apps.MultiViewerInstalled) { await Alert(c); return; }
            GameVolume.BoldDial.Opens("MultiViewer");
            _ = Task.Run(Apps.LaunchMultiViewerAsync);
            return;
        }
        switch (c.Action)
        {
            case Flags: await ToggleFlags(); break;
            case Volume:
                if (!await MainAudio.ToggleMuteAsync()) await Alert(c);
                break;
            case Latency:
                if (S.LatencyPush == "pause") await TogglePause(c); else await GoLive(c);
                break;
        }
    }

    private async Task Touch(Ctx c)
    {
        if (SaysClosed(c)) { await Push(c); return; }
        switch (c.Action)
        {
            case Flags: await RunTest(c); break;
            case Latency: // touch does the other one of live / pause
                if (S.LatencyPush == "pause") await GoLive(c); else await TogglePause(c);
                break;
            case Zone: break;
            default: await Push(c); break;
        }
    }

    // ------------------------------------------------------------ F1 mode

    /// <summary>
    /// Empty desktop 2 (or a new desktop), the F1 workspace on it, flags on, and once the viewer is up
    /// the race or qualifying layout for the session that is live.
    /// </summary>
    private Task<bool> StartF1Async() => StartF1Async(openLayout: true);

    /// <summary>
    /// MultiViewer is required (without it: a message with its download page, and nothing starts).
    /// Ultimate F1 Viewer is optional (a message with its download page once, then it is skipped).
    /// </summary>
    private static bool CheckApps()
    {
        if (!Apps.MultiViewerInstalled)
        {
            Apps.OfferDownload("MultiViewer", "This plugin uses MultiViewer to watch F1 TV: flags, latency, volume and the race and quali setups.",
                Apps.MultiViewerDownload, oncePerRun: false);
            return false;
        }
        if (Apps.Uf1Exe == null && !Desktops.IsRunning(Uf1.Process))
            Apps.OfferDownload("Ultimate F1 Viewer", "It is optional: it adds flag bars, battle mode and overlays. Without it the rest of the plugin works fine.",
                Apps.Uf1Download, oncePerRun: true);
        return true;
    }

    private static bool Uf1Available => Apps.Uf1Exe != null || Desktops.IsRunning(Uf1.Process);

    /// <param name="openLayout">False when Race/Quali start F1 themselves and open their own layout afterwards.</param>
    private async Task<bool> StartF1Async(bool openLayout)
    {
        if (!CheckApps()) return false;
        Taskbar.ApplyForF1(); // straight away and silently: no settings window
        Guid? desk = S.ModeDesktop == "current" ? null : await Desktops.GoToNamedAsync(S.DesktopName);
        if (desk != null) _f1Desk = desk;
        await WithGate(async () =>
        {
            S.F1DesktopId = desk?.ToString();
            if (S.ModeFlagsOn && !S.FlagsEnabled) S.FlagsEnabled = true;
            Store.Save();
            await Task.CompletedTask;
        });
        await Job.Delay(300);
        // MultiViewer and the viewer are started here (the viewer with its debug port) and put in place.
        if (!await Apps.LaunchF1AppsAsync()) return false;
        _f1ModeOn = true;

        // Wait for Ultimate F1 Viewer; one that was already running without the debug port is restarted.
        if (Uf1Available)
            for (int i = 0; i < 30 && !await Uf1.ReadyAsync(); i++) await Job.Delay(1000);
        Job.Check();
        // Race or Quali was pressed meanwhile: it opens its own layout right after this.
        if (!openLayout || S.ModeLayout == "none" || LayoutWaiting) return true;

        string kind;
        if (S.ModeLayout is "race" or "quali") kind = S.ModeLayout;
        else
        {
            // Finding the live session uses Ultimate F1 Viewer; without it F1 Mode leaves the layout to the keys.
            if (!Uf1Available || !await Uf1.EnsureAsync()) { Store.Log("F1 Mode: geen Ultimate F1 Viewer, layout via Race/Quali"); return true; }
            // Automatic: the live session decides; without one no layout is opened.
            var (live, type) = await Uf1.WaitLiveSessionAsync();
            if (!live) { Store.Log("F1 Mode: geen live sessie, geen layout geopend"); return true; }
            kind = Schedule.KindOf(type); // practice, quali (incl. sprint) or race (incl. sprint)
            Store.Log($"F1 Mode: live {type} -> layout {kind}");
        }
        if (LayoutWaiting) return true;
        return await OpenLayoutAsync(kind, closeCurrent: false);
    }

    /// <summary>Lights back, MultiViewer and the viewer closed, F1's desktop removed when empty, back to desktop 1.</summary>
    private async Task<bool> CloseF1Async()
    {
        await WithGate(async () => { _closing = true; await _flags.BackToNormalAsync(); });
        try
        {
            var closing = new List<Task>();
            if (S.CloseUf1) closing.Add(Desktops.CloseAppAsync(Uf1.Process));
            if (S.CloseMultiViewer) closing.Add(Desktops.CloseAppAsync(MultiViewer.Process));
            await Task.WhenAll(closing);
            await Job.Delay(500);
            if (S.CloseDesktop && Guid.TryParse(S.F1DesktopId, out var desk)) await Desktops.CloseIfEmptyAsync(desk);
            else await Desktops.GoToAsync(0);
            Taskbar.RestoreAfterF1();
        }
        finally
        {
            // Restore once more in case a flag slipped in, then allow flags again.
            await WithGate(async () =>
            {
                await _flags.BackToNormalAsync();
                S.F1DesktopId = null; Store.Save();
                _latency = 0; _pausedAt = null; _latencyPlayer = null;
                _hidden = false; _hiddenWindows = new(); _mutedBefore = new();
                MvSetups.Active = false;
                _f1ModeOn = false;
                _layoutOpen = null;
                MultiViewer.Expect(null, null);
                _closing = false;
            });
        }
        return true;
    }

    private static string LayoutKind(Ctx c) => c.Action == Race ? "race" : "quali";

    /// <summary>
    /// Race / Quali, from any starting point:
    /// 1. F1 not running yet → start it (desktop, apps, flags), MultiViewer with its debug port;
    /// 2. the right session in MultiViewer: the one already open if it is that kind, else the live
    ///    race/qualifying, else the latest race/qualifying replay on F1 TV;
    /// 3. the MultiViewer setup (best of the rest filled in), then the Ultimate F1 Viewer layout,
    ///    then the battle mode drivers (race).
    /// </summary>
    private async Task<bool> OpenLayoutAsync(string kind, bool closeCurrent, string? onlyContent = null, int? meeting = null)
    {
        // F1 Party asking for the session whose layout is already fully open: just to F1's desktop.
        if (onlyContent != null && _layoutOpen == kind && _layoutContent == onlyContent && _f1ModeOn && _f1Running
            && await MvSetups.OpenContentAsync() == onlyContent)
        {
            Store.Log($"{kind}: staat al open voor {onlyContent}");
            if (S.ModeDesktop != "current") await Desktops.GoToNamedAsync(S.DesktopName);
            return true;
        }
        bool any = false;
        _layoutOpen = null;
        if (!CheckApps()) return false;
        Taskbar.ApplyForF1();

        // Race/Quali include F1 Mode: run all its steps when it has not been started yet (even when an
        // app was already open by hand); otherwise just make sure we are on the F1 desktop.
        if (closeCurrent)
        {
            if (!_f1ModeOn)
            {
                if (!await StartF1Async(openLayout: false)) Store.Log($"layout {kind}: F1 Mode starten mislukt");
            }
            else if (S.ModeDesktop != "current") await Desktops.GoToNamedAsync(S.DesktopName);
        }
        Job.Check();
        if (!await MvSetups.EnsureAsync()) { Store.Log($"layout {kind}: MultiViewer niet bereikbaar"); return false; }
        if (Uf1Available) await Uf1.EnsureAsync();
        await OpenSessionAsync(kind, onlyContent);
        if (meeting != null) _sessionMeeting = meeting;
        MultiViewer.Expect(_sessionMeeting, kind); // only this session's timing counts from here
        Job.Check();

        if (MvSetups.Find(kind) is { } setup)
        {
            await MvSetups.Lock.WaitAsync();
            try
            {
                MvSetups.Active = false; // slots of a previous setup no longer count
                MvSetups.Kind = kind;
                // Practice: no best of the rest, the slots keep the drivers saved in the setup.
                bool restOn = S.RestEnabled && kind != "practice";
                var rest = restOn ? await MvSetups.BestOfRestAsync() : new List<int>();
                // No timing yet (a session just opened): use the grid / last practice, so the slots
                // open with the right drivers instead of being swapped later.
                if (restOn && rest.Count == 0 && _sessionMeeting is { } weekend)
                {
                    rest = await Replays.ExpectedRestAsync(kind, weekend);
                    Store.Log($"best of the rest vooraf ({(kind == "race" ? "startopstelling" : "laatste training")}): {string.Join(",", rest.Take(4))}");
                }
                var r = await MvSetups.RestoreAsync(setup, rest);
                Store.Log($"MultiViewer-setup {setup}: {r} (best of the rest: {string.Join(",", rest.Take(4))})");
                if (r == "ok") { any = true; MvSetups.Active = true; }
            }
            finally { MvSetups.Lock.Release(); }
        }
        else Store.Log($"layout {kind}: geen MultiViewer-setup gevonden");

        // The setup's players are starting; MultiViewer's timing for the session follows within seconds.
        // Wait for it before anything that needs positions or the driver list.
        bool timing = false;
        for (int i = 0; i < 25 && !timing; i++)
        {
            timing = MultiViewer.ByPosition(await MultiViewer.TimingAsync()).Count >= 8;
            if (!timing) await Job.Delay(1000);
        }
        Store.Log(timing ? "timing geladen" : "timing na 25 s nog niet geladen");
        Job.Check();

        // Where to start: where you left off, else a minute before the session starts (also when it is already
        // running). Not when F1 Party asked for the session: the party decides where everyone is.
        if ((onlyContent == null || meeting != null) && S.StartFromBeginning && _sessionOk && kind is "race" or "quali") await StartPoint.ApplyAsync();

        // Best of the rest right away (the setup may have opened before positions were known).
        if (timing && MvSetups.Active) await MvSetups.UpdateRestSlotsAsync(force: true);

        // Higher windows in front of lower ones, so overlapping edges hide the title bars below.
        Store.Log($"vensters op hoogte gestapeld: {await MvSetups.StackAsync()}");
        Store.Log($"naden dicht: {Seams.Close()} vensters bijgezet");
        // The rows are there now (timing loaded): let the Live Timing fill its window to the bottom.
        if (S.FitLiveTiming) Store.Log($"live timing passend: {await MvSetups.FitLiveTimingAsync()}");

        // Only now the viewer's layout: battle mode and crash detection read the driver list once,
        // when their window opens, so they must open after the timing is there.
        if (!Uf1Available) { if (any) { _layoutOpen = kind; _layoutContent = await MvSetups.OpenContentAsync(); } return any; } // optional app not installed: the MultiViewer part is all there is
        var id = Uf1.FindLayout(kind);
        if (id == null) { Store.Log($"layout {kind}: geen layout gevonden in Ultimate F1 Viewer"); return any; }
        var replayContent = await MultiViewer.ContentIdAsync();
        if (!await Uf1.EnsureAsync()) { Store.Log($"layout {kind}: Ultimate F1 Viewer niet bereikbaar"); return any; }
        var (live, type) = await Uf1.LiveSessionAsync();
        var contentId = live ? null : replayContent;
        Store.Log($"layout {kind} (id {id}): live={live} {type} replay={(contentId ?? "-")}");
        Job.Check();
        if (closeCurrent && S.LayoutCloseCurrent) await Uf1.CloseExtraWindowsAsync();
        var ok = await Uf1.RestoreLayoutAsync(id, contentId);
        if (!ok) Store.Log($"layout {kind}: openen in Ultimate F1 Viewer mislukt");

        // Battle mode and crash detection open in move mode; switch that off (as pressing Escape does).
        for (int i = 0; i < 8; i++)
        {
            await Job.Delay(1000);
            if (await Uf1.LockWindowsAsync() == 0) break;
        }

        // Battle mode: its windows need a moment to load their driver list.
        if (kind == "race")
        {
            bool battleOk = false;
            for (int i = 0; i < 10 && !battleOk; i++)
            {
                battleOk = await UpdateBattleAsync();
                if (battleOk) break;
                if (i == 3)
                {
                    // Still not ready after a few tries: the window gave up loading; reload it, lock it again.
                    await Uf1.ReloadBattleModeAsync();
                    await Job.Delay(3000);
                    await Uf1.LockWindowsAsync();
                }
                await Job.Delay(1500);
            }
            Store.Log(battleOk ? "battle mode: coureurs gezet" : "battle mode: lukte niet");
            Apps.KeepBattleModeOnTop(); // in front of the flag display behind it
        }
        // Once more now that the viewer's windows are there too (its main window joins F1 Live and MultiViewer).
        Store.Log($"naden dicht (na layout): {Seams.Close()} vensters bijgezet");
        if (any | ok) { _layoutOpen = kind; _layoutContent = await MvSetups.OpenContentAsync(); }
        return any | ok;
    }

    /// <summary>
    /// Makes MultiViewer show a session of the wanted kind: keeps one that is already open, else opens
    /// the live race/qualifying, else the latest replay of it (when that setting is on).
    /// </summary>
    private async Task OpenSessionAsync(string kind, string? onlyContent = null)
    {
        bool wanted(string? type) => kind switch
        {
            "quali" => (type ?? "").Contains("Qualifying", StringComparison.OrdinalIgnoreCase),
            "practice" => (type ?? "").Contains("Practice", StringComparison.OrdinalIgnoreCase),
            _ => string.Equals(type, "Race", StringComparison.OrdinalIgnoreCase),
        };

        _sessionOk = false;
        var openNow = await MvSetups.OpenContentAsync();
        _sessionMeeting = int.TryParse(_mv.Timing?["SessionInfo"]?["Meeting"]?["Key"]?.ToString(), out var mk) ? mk : null;
        if (onlyContent == null && openNow != null && wanted((string?)_mv.Timing?["SessionInfo"]?["Type"]))
        {
            Store.Log($"sessie: al open ({_mv.Session})");
            _sessionOk = true;
            return;
        }

        string? contentId = null, what = null;
        if (onlyContent != null)
        {
            // Asked for one session (F1 Party: the host's): that one, whatever kind it is.
            if (openNow == onlyContent) { Store.Log($"sessie: al open ({_mv.Session})"); _sessionOk = true; return; }
            contentId = onlyContent; what = "gevraagde sessie";
            _sessionMeeting = null;
        }
        else
        {
            var (live, type) = Uf1Available ? await Uf1.WaitLiveSessionAsync(5) : (false, (string?)null);
            if (live && wanted(type) && await Uf1.LiveContentIdAsync() is { } liveId) { contentId = liveId; what = $"live {type}"; }
            // Practice is only opened live (or as it is already open): there is no "latest practice" replay to look for.
            else if (kind != "practice" && S.OpenLatestReplay && await Replays.LatestAsync(kind) is { } latest)
            {
                contentId = latest.Id; what = latest.Title;
                _sessionMeeting = Replays.LastMeetingKey;
            }
        }
        if (contentId == null || contentId == openNow) { Store.Log($"sessie: niets nieuws te openen voor {kind}"); return; }

        Store.Log($"sessie openen: {what} ({contentId})");
        Replays.Open(contentId);
        // Wait until MultiViewer shows that session page, so the setup can find its streams.
        bool opened = false;
        for (int i = 0; i < 30 && !opened; i++)
        {
            await Job.Delay(1000);
            opened = await MvSetups.OpenContentAsync() == contentId;
        }
        if (!opened) Store.Log("sessie: pagina niet op tijd geopend");
        _sessionOk = opened;
        // No waiting for timing here: MultiViewer only loads a replay's timing once a player runs,
        // and the players come with the setup that opens next.
    }

    /// <summary>Battle mode: left = top 4 of the session, right = top 3 of the championship (or P5-8).</summary>
    private static async Task<bool> UpdateBattleAsync()
    {
        if (!S.BattleEnabled) return true;
        var timing = await MultiViewer.TimingAsync();
        var pos = MultiViewer.ByPosition(timing);
        if (pos.Count < 8) { Store.Log($"battle mode: nog geen posities ({pos.Count})"); return false; }
        var champ = MultiViewer.ByChampionship(timing);
        var right = S.BattleRight == "p5to8" || champ.Count < 3 ? pos.Skip(4).Take(4).ToList() : champ.Take(3).ToList();
        return await Uf1.SetBattleDriversAsync(pos.Take(4).ToList(), right);
    }

    private static async Task<bool> SaveLayoutAsync(string kind)
    {
        var id = Uf1.FindLayout(kind);
        // No restart here: that would close the very windows that should be saved.
        if (id == null || !await Uf1.ReadyAsync()) { Store.Log($"layout {kind} opslaan: viewer niet bereikbaar of geen layout"); return false; }
        var ok = await Uf1.SaveLayoutAsync(id);
        Store.Log($"layout {kind} (id {id}) opgeslagen: {ok}");
        return ok;
    }

    // ------------------------------------------------------------ flags, latency, pause

    private async Task ToggleFlags()
    {
        S.FlagsEnabled = !S.FlagsEnabled;
        Store.Save();
        if (!S.FlagsEnabled) await _flags.BackToNormalAsync();
        else await _flags.UpdateAsync(_mv);
    }

    private async Task RunTest(Ctx c)
    {
        if (!Hue.Paired) { await Alert(c); return; }
        await _flags.TestAsync(RenderAllAsync);
    }

    /// <summary>The dial's zones whose Hue groups exist on the bridge, in dial order.</summary>
    private async Task LoadZonesAsync()
    {
        var all = await Hue.GroupNamesAsync();
        // Own zone list when set up (e.g. "Ambient" = all lights minus the ceiling), else simply every
        // room and zone on the bridge, so a new install works with anyone's lights.
        _zones = S.ZoneList.Count > 0
            ? S.ZoneList.Where(z => all.Contains(z.Group) && (z.Except == null || all.Contains(z.Except))).Select(z => z.Name).ToList()
            : all;
        if (_zones.Count > 0 && !_zones.Contains(S.Group))
        {
            S.Group = _zones[0];
            Store.Save();
            _flags.InvalidateLights();
        }
    }

    private double VolumeScale => _mv.Players.Any(x => x.Volume > 1) ? 100 : 1;

    private async Task ShiftLatency(Ctx c, int ticks)
    {
        if (_mv.Main is not { } main) { await Alert(c); return; }
        // Clockwise = more delay (seek back); you cannot get ahead of live.
        // Live streams cannot get ahead of live; in a replay you can shift both ways.
        double step = ticks * Math.Max(1, S.LatencyStep);
        double shift = main.Live ? Math.Max(step, -_latency) : step;
        if (shift == 0) return;
        // Only count what MultiViewer actually did, so the dial keeps matching the picture.
        if (!await MultiViewer.SeekRelativeAsync(main.Id, -shift)) { await Alert(c); return; }
        _latency += shift;
        await MultiViewer.SyncAsync(main.Id);
    }

    private async Task GoLive(Ctx c)
    {
        if (_mv.Main is not { } main) { await Alert(c); return; }
        if (_pausedAt != null || main.Paused) await SetPaused(main, false);
        // Live: back to live. Replay: undo the shift made with the dial.
        if (Math.Abs(_latency) >= 0.5 && !await MultiViewer.SeekRelativeAsync(main.Id, _latency)) { await Alert(c); return; }
        _latency = 0;
        // Optionally pull every onboard and extra feed along to the main feed.
        if (S.LiveSyncAll) await MultiViewer.SyncAsync(main.Id);
        await Ok(c);
    }

    private async Task TogglePause(Ctx c)
    {
        if (_mv.Main is not { } main) { await Alert(c); return; }
        bool paused = !main.Paused;
        // In an F1 Party: tell the app first, so it pauses the whole party or lets it play on without you.
        if (await F1Party.ModeAsync() is "host" or "guest") await F1Party.PauseAsync(paused, S.PauseParty);
        await SetPaused(main, paused);
    }

    private async Task SetPaused(PlayerInfo main, bool paused)
    {
        // The main player decides: if it did not change, the latency bookkeeping must not either.
        if (!await MultiViewer.SetPausedAsync(main.Id, paused)) return;
        if (S.PauseAll)
            foreach (var p in _mv.Players.Where(p => p.Id != main.Id)) await MultiViewer.SetPausedAsync(p.Id, paused);
        if (paused) _pausedAt = DateTime.UtcNow;
        else if (_pausedAt is { } at) { _latency += (DateTime.UtcNow - at).TotalSeconds; _pausedAt = null; }
        if (!paused) _playedAt = DateTime.UtcNow;
        for (int i = 0; i < _mv.Players.Count; i++) _mv.Players[i] = _mv.Players[i] with { Paused = paused };
    }

    /// <summary>
    /// A new live main stream starts at MultiViewer's own start delay (its setting, e.g. 40 s), so the
    /// dial shows that and "go live" removes it too. Replays have no distance to live.
    /// </summary>
    private void TrackNewStream(PlayerInfo? main)
    {
        if (main == null) { _latencyPlayer = null; return; }
        if (main.Id == _latencyPlayer) return;
        _latencyPlayer = main.Id;
        _latency = main.Live ? S.BaseLatency : 0;
        _pausedAt = null;
    }

    /// <summary>
    /// The dial follows MultiViewer's own pause: paused or played elsewhere (in MultiViewer itself, or by F1
    /// Party for the party) it would otherwise stay on "Paused" and keep counting. A pause counts towards the
    /// distance to live from when it was seen; a moment after the dial's own press is left alone (MultiViewer
    /// reports the change a little later).
    /// </summary>
    private void FollowPause(PlayerInfo? main)
    {
        if (main == null) return;
        if (_pausedAt is { } at && !main.Paused && DateTime.UtcNow - at > TimeSpan.FromSeconds(2))
        {
            _latency += (DateTime.UtcNow - at).TotalSeconds;
            _pausedAt = null;
        }
        else if (_pausedAt == null && main.Paused && DateTime.UtcNow - _playedAt > TimeSpan.FromSeconds(2))
            _pausedAt = DateTime.UtcNow;
    }

    /// <summary>When the dial last played (so a late "paused" from MultiViewer doesn't start a pause again).</summary>
    private DateTime _playedAt;

    private double ShownLatency => _latency + (_pausedAt is { } at ? (DateTime.UtcNow - at).TotalSeconds : 0);

    // ------------------------------------------------------------ property inspector (Hue pairing)

    /// <summary>Everything the settings panel shows: the settings themselves plus live status and choices.</summary>
    private async Task SendPi(Ctx c)
    {
        if (_zones.Count == 0 && Hue.Paired) await LoadZonesAsync();
        var settings = JsonSerializer.SerializeToNode(S)!.AsObject();
        settings.Remove("AppKey"); // the bridge key never goes to the panel
        settings.Remove("ZoneList");
        var layouts = new JsonArray(Uf1.Layouts().Select(l => (JsonNode)new JsonObject
        {
            ["id"] = l.Id, ["name"] = l.Name, ["windows"] = l.Windows, ["streams"] = l.Streams,
        }).ToArray());
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id,
            ["payload"] = new JsonObject
            {
                ["settings"] = settings,
                ["paired"] = Hue.Paired,
                ["zones"] = new JsonArray(_zones.Select(g => (JsonNode)g).ToArray()),
                ["layouts"] = layouts,
                ["raceFound"] = Uf1.FindLayout("race"), ["qualiFound"] = Uf1.FindLayout("quali"),
                ["mvSetups"] = new JsonArray(MvSetups.List().Select(s => (JsonNode)new JsonObject
                {
                    ["name"] = s.Name, ["windows"] = s.Windows, ["players"] = s.Players,
                }).ToArray()),
                ["raceSetupFound"] = MvSetups.Find("race"), ["qualiSetupFound"] = MvSetups.Find("quali"),
                ["mvReady"] = await MvSetups.ReadyAsync(),
                ["uf1Ready"] = await Uf1.ReadyAsync(),
                ["uf1Running"] = Desktops.IsRunning(Uf1.Process),
                ["placeMv"] = S.PlaceMultiViewer?.ToString() ?? "not set",
                ["placeUf1"] = S.PlaceUf1?.ToString() ?? "not set",
                ["mvOnline"] = _mv.Online,
                ["status"] = _pairStatus ?? "",
                ["dialSize"] = GameVolume.DialSize.Effective(c.Settings),
            },
        });
    }

    private async Task FromPi(Ctx c, JsonObject p)
    {
        // All dials: every dial of the user's plugins takes this size.
        if ((string?)p[GameVolume.DialSize.AllKey] is { } all) { GameVolume.DialSize.SetAll(all, (string?)p[GameVolume.DialSize.ScopeKey], c.Settings); await SendPi(c); return; }
        static bool B(JsonNode n) => n.GetValueKind() == JsonValueKind.True || n.ToString() is "true" or "1";
        static double D(JsonNode n, double min, double max, double fallback) =>
            double.TryParse(n.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
                ? Math.Clamp(v, min, max) : fallback;
        static string? Id(JsonNode n) => n.ToString() is { Length: > 0 } s ? s : null;

        // Reset to defaults: the panel names the settings of that part; each goes back to its value in a fresh
        // F1Settings and then through the switch below, so changing it has the same effect as choosing it.
        if (p["reset"] is JsonArray resetKeys)
        {
            var fresh = JsonSerializer.SerializeToNode(new F1Settings())!.AsObject();
            p.Remove("reset");
            foreach (var name in resetKeys.Select(k => k?.ToString()).OfType<string>())
            {
                if (name is "Group" or "AppKey" or "BridgeIp" or "SavePlaces") continue; // pairing and positions never reset
                p[name] = fresh[name] switch
                {
                    null => "",
                    JsonArray list => string.Join(", ", list.Select(x => x?.ToString())),
                    var value => value.DeepClone(),
                };
            }
            Store.Log("reset: " + string.Join(", ", resetKeys));
        }

        bool restyle = false;
        foreach (var (key, v) in p.ToList())
        {
            if (v == null) continue;
            switch (key)
            {
                case "Group":
                    if (_flags.Active) await _flags.BackToNormalAsync();
                    S.Group = v.ToString(); _flags.InvalidateLights(); break;
                case "GreenSeconds": S.GreenSeconds = D(v, 0, 30, S.GreenSeconds); break;
                case "SavePlaces":
                    var (mvPlace, uf1Place) = Apps.Capture(_mv.Players.Select(x => x.Title ?? "").Where(t => t.Length > 0).ToList());
                    if (mvPlace != null) S.PlaceMultiViewer = mvPlace;
                    if (uf1Place != null) S.PlaceUf1 = uf1Place;
                    _pairStatus = mvPlace == null && uf1Place == null ? "No F1 windows found to save." : "Positions saved.";
                    break;
                case "ModeDesktop": S.ModeDesktop = v.ToString(); break;
                case "ModeLayout": S.ModeLayout = v.ToString(); break;
                case "ModeFlagsOn": S.ModeFlagsOn = B(v); break;
                case "CloseMultiViewer": S.CloseMultiViewer = B(v); break;
                case "CloseUf1": S.CloseUf1 = B(v); break;
                case "CloseDesktop": S.CloseDesktop = B(v); break;
                case "TaskbarMode":
                    S.TaskbarMode = v.ToString();
                    // Changed mid-session: undo what F1 did and apply the new choice straight away.
                    Taskbar.RestoreAfterF1();
                    if (_f1ModeOn) Taskbar.ApplyForF1();
                    break;
                case "ShowYellow": S.ShowYellow = B(v); break;
                case "ShowSafetyCar": S.ShowSafetyCar = B(v); break;
                case "ShowRed": S.ShowRed = B(v); break;
                case "ShowChequered": S.ShowChequered = B(v); break;
                case "VscPulse": S.VscPulse = B(v); await _flags.RefreshAsync(); break;
                case "VolumeStep": S.VolumeStep = (int)D(v, 1, 10, S.VolumeStep); break;
                case "LatencyStep": S.LatencyStep = (int)D(v, 1, 10, S.LatencyStep); break;
                case "BaseLatency": S.BaseLatency = D(v, 0, 300, S.BaseLatency); break;
                case "LatencyPush": S.LatencyPush = v.ToString(); break;
                case "KeyLabels": S.KeyLabels = B(v); restyle = true; break;
                case "LiveSyncAll": S.LiveSyncAll = B(v); break;
                case "PauseAll": S.PauseAll = B(v); break;
                case "PauseParty": S.PauseParty = B(v); break;
                case "RaceMvSetup": S.RaceMvSetup = Id(v); break;
                case "QualiMvSetup": S.QualiMvSetup = Id(v); break;
                case "RestEnabled": S.RestEnabled = B(v); break;
                case "RestLive": S.RestLive = B(v); break;
                case "FitLiveTiming":
                    S.FitLiveTiming = B(v);
                    // Straight away on the open Live Timing windows (nothing happens when there are none).
                    _ = Task.Run(async () => Store.Log($"live timing: {await MvSetups.FitLiveTimingAsync(S.FitLiveTiming)}"));
                    break;
                case "BattleEnabled": S.BattleEnabled = B(v); break;
                case "BattleRight": S.BattleRight = v.ToString(); break;
                case "BattleLive": S.BattleLive = B(v); break;
                case "OpenLatestReplay": S.OpenLatestReplay = B(v); break;
                case "StartFromBeginning": S.StartFromBeginning = B(v); break;
                case "TopTeams":
                    var teams = v.ToString().Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
                    if (teams.Count > 0) S.TopTeams = teams;
                    break;
                case "RaceLayout": S.RaceLayout = Id(v); break;
                case "QualiLayout": S.QualiLayout = Id(v); break;
                case "HoldSeconds": S.HoldSeconds = D(v, 1, 5, S.HoldSeconds); break;
                case "LayoutCloseCurrent": S.LayoutCloseCurrent = B(v); break;
                case "FlagsEnabled":
                    S.FlagsEnabled = B(v);
                    if (!S.FlagsEnabled) await _flags.BackToNormalAsync(); else await _flags.UpdateAsync(_mv);
                    break;
            }
        }
        Store.Save();
        if (restyle) await RenderAllAsync();
        if (p["test"] != null && Hue.Paired) await _flags.TestAsync(RenderAllAsync);
        // Race/Quali settings: save the viewer's current windows as that layout (was: holding the key).
        if (p["saveLayout"] != null && c.Action is Race or Quali)
        {
            var kind = LayoutKind(c);
            _pairStatus = await SaveLayoutAsync(kind)
                ? $"Current windows saved as layout {(kind == "race" ? "Race" : "Qualifying")}."
                : "Saving failed: Ultimate F1 Viewer cannot be reached.";
        }
        if (p["pair"] != null && !_pairing)
        {
            _pairing = true;
            _ = Task.Run(() => PairAsync(c)); // waits up to a minute; must not hold the gate
        }
        await SendPi(c);
    }

    private async Task PairAsync(Ctx c)
    {
        async Task Status(string s) => await WithGate(async () => { _pairStatus = s; await SendPi(c); });
        try
        {
            await Status("Searching for bridges…");
            var bridges = await Hue.DiscoverAsync();
            if (bridges.Count == 0) { await Status("No bridge found."); return; }
            await Status("Press the round button on your Hue Bridge now…");
            string? key = null, ip = null;
            for (int i = 0; i < 30 && key == null; i++)
            {
                foreach (var b in bridges)
                    if ((key = await Hue.TryPairAsync(b)) != null) { ip = b; break; }
                if (key == null) await Task.Delay(2000);
            }
            if (key == null) { await Status("Not paired: button not pressed in time."); return; }
            await WithGate(async () =>
            {
                if (_flags.Active) await _flags.BackToNormalAsync();
                S.BridgeIp = ip; S.AppKey = key; Store.Save();
                await LoadZonesAsync();
                _flags.InvalidateLights();
                _pairStatus = $"Paired with {ip}.";
                await SendPi(c);
                await RenderAllAsync();
            });
        }
        finally { _pairing = false; }
    }

    // ------------------------------------------------------------ rendering

    /// <summary>The ring on the very edge of the panel (Size Panel: 6,8 188x84, radius 6) or the screen (radius 8), 2 px.</summary>
    private static string Ring(string color, bool panel)
    {
        var shape = panel
            ? $"<rect x=\"6.8\" y=\"8.8\" width=\"186.4\" height=\"82.4\" rx=\"5.2\" fill=\"none\" stroke=\"{color}\" stroke-width=\"2\"/>"
            : $"<rect x=\"0.8\" y=\"0.8\" width=\"198.4\" height=\"98.4\" rx=\"7.2\" fill=\"none\" stroke=\"{color}\" stroke-width=\"2\"/>";
        var svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"200\" height=\"100\" viewBox=\"0 0 200 100\">{shape}</svg>";
        return "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
    }

    private async Task RenderAllAsync()
    {
        foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
    }

    private async Task RenderAsync(Ctx c)
    {
        if (c.Encoder)
        {
            // Flags is a key and a dial: as a dial its image is the plain white flag, like the other dials
            if (c.Action == Flags && !c.DialImageSet)
            {
                c.DialImageSet = true;
                await SendAsync(new JsonObject
                {
                    ["event"] = "setImage", ["context"] = c.Id,
                    ["payload"] = new JsonObject { ["image"] = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "images", "dial", "flags@2x.png"))), ["target"] = 0 },
                });
            }
            await RenderDial(c);
        }
        else await RenderKey(c);
    }

    private async Task RenderKey(Ctx c)
    {
        using var block = GameVolume.Block.Use(GameVolume.Block.Of(c.Id));
        var look = Look.Now = LookOf(c);
        var m = MotionOf(c);
        string? svg = look.Classic && c.Action != Session ? ClassicKey(c) : c.Action switch
        {
            Flags => FlagsKey(c, m),
            Pause => _mv.Main?.Paused == true ? Art.Key(Art.Play(m), "Play") : Art.Key(Art.Pause(m), "Pause", dim: _mv.Main == null),
            Live => LiveKey(m),
            Fullscreen => FullscreenKey(m),
            Session => look.Classic ? SessionKey() : Art.Nudge(SessionKey(), m),
            Sync => SyncKey(m),
            Race => Art.Key(Art.Chequered(m), "Race", IsWorking(Race) ? "…" : null, caption: Opens("race", out var rc), captionColor: rc),
            Quali => Art.Key(Art.Stopwatch(m), "Quali", IsWorking(Quali) ? "…" : null, caption: Opens("quali", out var qc), captionColor: qc),
            Close => StartEndKey(m),
            Start => StartKey(m),
            Replay => Art.Key(Art.Rewind(10, m), GameVolume.Block.Now.Joined ? "Back" : "Replay", dim: _mv.Main == null),
            Hide => HideKey(c, m),
            RefreshKey => RefreshStateKey(c, m, Art.Key(Art.Refresh(m), "Refresh", dim: !_mv.Online)),
            Invite => Art.Key(Art.Plane(m), "Invite"),
            Back => Art.Key(Art.Back(m), "Back"),
            Profile => Art.Key(Art.F1Mark(m), "F1"),
            Mode when !Art.HasLogo => Art.Key(Art.F1Mark(m), "F1 Mode", ModePill, ModePillColor),
            GrandPrix => GrandPrixKey(c, m),
            Weekend => WeekendKey(c, m),
            Weather => WeatherKey(m),
            TopThree => Art.TowerKey("Top 3", Top3.From(_board), m, _board == null ? "NO SESSION" : "…"),
            Championship => ChampionshipKey(c, m),
            _ => null,
        };
        // F1 Mode shows the user's own logo file when there is one.
        string? image = svg ?? (c.Action != Mode ? null : look.Classic ? Classic.KeyWithLogo("F1 Mode", ModePill, ModePillColor) : Art.KeyWithLogo("F1 Mode", ModePill, ModePillColor));
        if (image == null || image == c.Hash) return;
        c.Hash = image;
        if (svg != null) image = look.Classic ? Art.DataUrl(svg) : Art.Png(svg, 144, keep: c.Moving == 0);
        await SendAsync(new JsonObject
        {
            ["event"] = "setImage", ["context"] = c.Id,
            ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 },
        });
    }

    private static bool HasIcon(string action) => action is not (Session or GrandPrix or Weekend or Weather or TopThree or Championship);
    /// <summary>The Session key is text, but had the old styles too.</summary>
    private static Look LookOf(Ctx c) => Look.Of(c.Settings, c.Old, HasIcon(c.Action) || c.Action == Session);

    // ------------------------------------------------------------ movement

    private static Motion MotionOf(Ctx c)
    {
        double t = (DateTime.UtcNow - c.PressedAt).TotalSeconds;
        return t < Motion.Seconds ? new Motion(t) : Motion.Rest;
    }

    /// <summary>
    /// Draws the key while something on it moves: a second after a press (20 pictures a second), or a few
    /// seconds of blinking lamps after a change (10). Outside the gate, so a press that waits for MultiViewer
    /// does not hold up its own movement. A picture that stayed the same is not sent.
    /// </summary>
    private void Move(Ctx c)
    {
        if (c.Id == "" || c.Encoder || LookOf(c).Classic || Interlocked.Exchange(ref c.Moving, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                while (_contexts.ContainsKey(c.Id))
                {
                    bool pressed = (DateTime.UtcNow - c.PressedAt).TotalSeconds < Motion.Seconds;
                    if (!pressed && (DateTime.UtcNow - c.TrackAt).TotalSeconds >= Motion.BlinkSeconds) break;
                    try { await RenderKey(c); }
                    catch (InvalidOperationException) { } // a list changed meanwhile: the next picture has it
                    await Task.Delay(pressed ? 50 : 100);
                }
            }
            catch (Exception e) { Store.Log("beweging: " + e.Message); }
            finally { Interlocked.Exchange(ref c.Moving, 0); }
            await WithGate(async () =>
            {
                if (!_contexts.ContainsKey(c.Id)) return;
                c.Hash = null; // the last word: the key at rest, whatever order the pictures went out in
                await RenderKey(c);
            });
        });
    }

    /// <summary>Shows the key's passing text for a few seconds and then draws it as usual again.</summary>
    private void Note(Ctx c, double seconds)
    {
        c.NoteUntil = DateTime.UtcNow.AddSeconds(seconds);
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds + .05));
            await WithGate(() => _contexts.ContainsKey(c.Id) ? RenderKey(c) : Task.CompletedTask);
        });
    }

    // ------------------------------------------------------------ the race weekend

    /// <summary>How many weekends further the Grand Prix key was pressed, and until when.</summary>
    private int _ahead, _prixClicks, _prixClick;
    private DateTime _aheadUntil;

    private async Task RenderWeekendAsync()
    {
        foreach (var k in _contexts.Values.Where(k => k.Action is GrandPrix or Weekend).ToList()) await RenderKey(k);
    }

    /// <summary>
    /// Which sides go on in the key beside it: only between keys that both chose One block. Without such a
    /// neighbour the rim is whole.
    /// </summary>
    private (bool Left, bool Right) Neighbours(Ctx c)
    {
        static bool Joins(Ctx k) => LookOf(k) is { Style: "border", Block: true };
        bool At(int col) => c.Col >= 0 && Joins(c) && _contexts.Values.ToArray().Any(k => k.Action is GrandPrix or Weekend && Joins(k) && k.Device == c.Device && k.Row == c.Row && k.Col == col);
        return (At(c.Col - 1), At(c.Col + 1));
    }

    private string GrandPrixKey(Ctx c, Motion m)
    {
        var (left, right) = Neighbours(c);
        if (Schedule.Weekend(_ahead, DateTimeOffset.UtcNow) is not { } w) return Art.WeekendEmpty("NO CALENDAR", left, right);
        var name = w.Meeting.Name switch { "Saudi Arabian" => "Saudi Arabia", "United States" => "USA", var n => n };
        return Art.GrandPrixKey(Schedule.Iso(w.Meeting.Country), name, w.Meeting.Round, left, right, m);
    }

    /// <summary>
    /// The session on a weekend key: the one chosen in its settings, else by its place among the weekend keys
    /// (the first key the first session, and so on).
    /// </summary>
    private CalSession? SessionOf(Ctx c)
    {
        if (Schedule.Weekend(_ahead, DateTimeOffset.UtcNow) is not { } w) return null;
        int slot = int.TryParse(c.Settings?["slot"]?.ToString(), out var n) && n > 0 ? n - 1
            : _contexts.Values.ToArray().Where(k => k.Action == Weekend && k.Device == c.Device).OrderBy(k => k.Row).ThenBy(k => k.Col).ToList().IndexOf(c);
        return slot >= 0 && slot < w.Sessions.Count ? w.Sessions[slot] : null;
    }

    private string WeekendKey(Ctx c, Motion m)
    {
        var (left, right) = Neighbours(c);
        if (SessionOf(c) is not { } s) return Art.WeekendEmpty("–", left, right);
        var now = DateTimeOffset.UtcNow;
        var next = Schedule.Weekend(0, now)?.Sessions.FirstOrDefault(x => Schedule.OverAt(x) > now);
        var look = Schedule.OverAt(s) <= now ? Art.SessionLook.Done : s.Start <= now ? Art.SessionLook.Live : s == next ? Art.SessionLook.Next : Art.SessionLook.Coming;
        var local = s.Start.ToLocalTime();
        bool opening; lock (_jobLock) opening = _running?.Ctx.Id == c.Id || _pending?.Ctx.Id == c.Id;
        var line = opening ? "Opening…" : look switch
        {
            Art.SessionLook.Done => "Replay",
            Art.SessionLook.Live => "Live now",
            _ when look == Art.SessionLook.Next != DateTime.UtcNow < c.NoteUntil => Schedule.InWords(s.Start - now),
            _ => local.ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture),
        };
        return Art.WeekendKey(Schedule.Medium(s.Name), local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), line, look, s.Name == "Race", left, right, m);
    }

    /// <summary>
    /// A weekend key: on now → live; over → its replay; still to come → how long that takes (the next one, which
    /// already counts down, shows its day), for a few seconds.
    /// </summary>
    private void PressWeekend(Ctx c)
    {
        if (SessionOf(c) is not { } s) return;
        var now = DateTimeOffset.UtcNow;
        var kind = Schedule.KindOf(s.Type, s.Name);
        if (now < s.Start) { Note(c, 4); return; }
        bool live = now < Schedule.OverAt(s);
        // F1 Party opens what it can (live, the latest race, the latest qualifying), so a party you host comes along.
        string? party = s.Name is "Race" or "Qualifying" && (live || s == Schedule.LatestDone(kind)) ? kind : live ? "live" : null;
        _ = Task.Run(async () =>
        {
            if (party != null && F1Party.Installed)
            {
                await MainWindowsFirstAsync();
                if (!await F1Party.CommandAsync("watch", party)) await Alert(c);
            }
            else if (live) Request(c, kind);
            else if (await Replays.FindOnF1TvAsync(s.Meeting, s.Key, s.Name) is { } hit) Request(c, kind, hit.Id, s.Meeting);
            else await Alert(c);
            await WithGate(RenderWeekendAsync);
        });
    }

    // ------------------------------------------------------------ weather, top 3, championship

    /// <summary>Timing for the top 3 and the championship, only while such a key shows and a stream is open.</summary>
    private volatile JsonObject? _board;
    private DateTime _boardAt = DateTime.MinValue, _weatherAt = DateTime.MinValue;
    private bool _boardBusy, _weatherBusy;
    private (CalSession Session, Forecast.Hour? Hour)? _expected;
    private int? _rainChance;

    /// <summary>
    /// A stream is open. Without one MultiViewer keeps the last live session's timing, which is not what you are
    /// watching and could give away a result.
    /// </summary>
    private bool Watching => _mv.Players.Count > 0 || MainAudio.Current != null;

    private void PollBoards(MvState state)
    {
        var shown = _contexts.Values.ToArray().Select(c => c.Action).ToHashSet();
        if (shown.Contains(TopThree) || shown.Contains(Championship))
        {
            if (!state.Online || state.Players.Count == 0) _board = null;
            // Paused: the timing may run on, the picture does not, so the order stays as it was.
            else if (!_boardBusy && state.Main?.Paused != true && DateTime.UtcNow - _boardAt > TimeSpan.FromSeconds(1))
            {
                _boardBusy = true;
                _boardAt = DateTime.UtcNow;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var timing = await MultiViewer.TimingAsync();
                        // closed or paused while MultiViewer answered: that stays as it is
                        if (_mv.Players.Count > 0 && (_board == null || _mv.Main?.Paused != true)) _board = timing;
                    }
                    finally { _boardBusy = false; }
                });
            }
        }
        if (shown.Contains(Championship)) _ = Standings.RefreshAsync();
        if (shown.Contains(Weather) && !_weatherBusy && DateTime.UtcNow - _weatherAt > TimeSpan.FromMinutes(15))
        {
            _weatherBusy = true;
            _weatherAt = DateTime.UtcNow;
            _ = Task.Run(async () =>
            {
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    var next = Schedule.Weekend(0, now)?.Sessions.FirstOrDefault(s => Schedule.OverAt(s) > now);
                    if (next == null) { _weatherAt = DateTime.UtcNow.AddMinutes(-15).AddSeconds(3); return; } // no calendar yet: soon again
                    _expected = (next, await Forecast.AtAsync(next.Location, next.Start));
                    _rainChance = next.Start <= now ? await Forecast.RainChanceAsync(next.Location) : null;
                }
                finally { _weatherBusy = false; }
            });
        }
    }

    private string WeatherKey(Motion m)
    {
        static string Deg(double v) => $"{Math.Round(v):0}°";
        static Art.Sky SkyOf(int code) => code >= 51 ? Art.Sky.Rain : code >= 2 ? Art.Sky.Cloud : Art.Sky.Sun;
        var (track, air, rain) = _mv.Weather;
        var hour = _expected?.Hour;
        if (Watching && air is { } a)
        {
            // The chance of rain only means something while it really is that moment; a replay says wet or dry.
            var chance = SessionPages.IsLiveish(_mv) ? _rainChance : null;
            var sky = rain ? Art.Sky.Rain : chance != null && hour != null && SkyOf(hour.Code) != Art.Sky.Sun ? Art.Sky.Cloud : Art.Sky.Sun;
            return Art.WeatherKey(sky, Deg(a), track is { } t ? "TRACK " + Deg(t) : "TRACK –", rain ? "RAIN" : chance is { } p ? $"RAIN {p}%" : "DRY", rain || chance != null, m);
        }
        if (_expected is not { } e) return Art.WeatherKey(Art.Sky.Sun, "–", "FORECAST", "…", false, m);
        var local = e.Session.Start.ToLocalTime();
        var en = System.Globalization.CultureInfo.InvariantCulture;
        if (hour == null)
            return Art.WeatherKey(Art.Sky.Sun, "–", "FORECAST", e.Session.Start - DateTimeOffset.UtcNow > Forecast.Reach
                ? "FROM " + (local - Forecast.Reach).ToString("d MMM", en).ToUpperInvariant() : "LATER", false, m);
        return Art.WeatherKey(SkyOf(hour.Code), Deg(hour.Temp), (Schedule.Short(e.Session.Name) + " " + local.ToString("ddd HH:mm", en)).ToUpperInvariant(), $"RAIN {hour.Chance}%", true, m);
    }

    private static bool ShowsTeams(Ctx c) => c.Settings?["teams"]?.ToString() is "true" or "True";

    private string ChampionshipKey(Ctx c, Motion m)
    {
        bool teams = ShowsTeams(c);
        if (Standings.AsItStands(_board, teams) is { } now) return Art.TowerKey("As it stands", now, m);
        var table = Standings.Current;
        return Art.TowerKey(teams ? "Teams" : "Standings", (teams ? table?.Teams : table?.Drivers) ?? new(), m, "…");
    }

    /// <summary>
    /// Time against the reference point, the same everywhere: "0s", "-40s" (behind), "+3s" (ahead).
    /// The plugin's own latency counts seconds behind, so it is shown negated.
    /// </summary>
    private static string Offset(double behind)
    {
        var s = Math.Round(-behind);
        return s == 0 ? "0s" : $"{(s > 0 ? "+" : "-")}{Math.Abs(s):0}s";
    }

    /// <summary>Live key: where you are, not what the key does (LIVE, -40s, replay offset). Lit only when live.</summary>
    private string LiveKey(Motion m)
    {
        var main = _mv.Main;
        double shown = ShownLatency;
        var icon = Art.Live(m);
        if (main == null) return GameVolume.Block.Now.Joined ? Art.Key(icon, "Live") : Art.Key(icon, "No stream", labelColor: Art.Soft, dim: true);
        if (!main.Live)
            return Math.Abs(shown) < 1
                ? Art.Key(icon, "Replay", labelColor: Art.Soft, dim: true)
                : Art.Key(icon, "REPLAY " + Offset(shown), labelColor: Art.Amber, upper: false, dim: true);
        return shown < 1
            ? Art.Key(icon, "You're live")
            : Art.Key(icon, Offset(shown), labelColor: Art.Amber, upper: false, dim: true);
    }

    /// <summary>Track status as the light panel beside the track; whether the Hue lights join in shows as a small bulb.</summary>
    private string FlagsKey(Ctx c, Motion m)
    {
        // Without a session only the colour test (from the dial or the settings) shows something.
        var state = Watching ? Track.From(_mv.Timing) : _flags.Current switch
        {
            Flag.Yellow => TrackState.Yellow, Flag.SafetyCar => TrackState.SafetyCar, Flag.Vsc => TrackState.Vsc,
            Flag.Red => TrackState.Red, Flag.Chequered => TrackState.Finish, _ => TrackState.None,
        };
        if (state != c.Track)
        {
            c.Track = state;
            if (state is TrackState.Yellow or TrackState.DoubleYellow or TrackState.Red) { c.TrackAt = DateTime.UtcNow; Move(c); }
        }
        var note = DateTime.UtcNow < c.NoteUntil ? !Hue.Paired ? "PAIR HUE" : S.FlagsEnabled ? "LIGHTS ON" : "LIGHTS OFF" : null;
        return Art.TrackKey(state, (DateTime.UtcNow - c.TrackAt).TotalSeconds, m, Hue.Paired && !S.FlagsEnabled, note);
    }

    // Only "hidden" gets a tag: whether F1 runs you can see on screen, a hidden F1 you cannot.
    private string? ModePill => IsWorking(Mode) ? "…" : _hidden ? "HID" : null;
    private string ModePillColor => Art.Amber;

    /// <summary>
    /// Session key: session name on top, then the clock (qualifying, practice) or laps (race), or —
    /// after a press — the weather.
    /// </summary>
    /// <summary>
    /// Which session Race/Quali would open, for the small line on the key: the one open in MultiViewer,
    /// a live one ("LIVE"), or the latest replay (its location). Null when unknown.
    /// </summary>
    private string? Opens(string kind, out string color)
    {
        color = Look.Now.Classic ? Art.Grey : Art.Soft;
        var type = (string?)_mv.Timing?["SessionInfo"]?["Type"];
        bool open = kind == "quali" ? (type ?? "").Contains("Qualifying", StringComparison.OrdinalIgnoreCase) : type == "Race";
        if (open && (string?)_mv.Timing?["SessionInfo"]?["Meeting"]?["Location"] is { Length: > 0 } here) return here;
        if (Schedule.LiveNow(kind) is { } live) { color = Look.Now.Classic ? Art.Red : Art.Rim; return "LIVE · " + live.Location; }
        return S.OpenLatestReplay ? Schedule.LatestDone(kind)?.Location : null;
    }

    private string SessionKey()
    {
        var name = _mv.SessionShort ?? "Session";
        // Nothing playing (no stream open), or no session at all: the next one on the calendar
        // ("NEXT", "Quali", "Sat 16:00"). MultiViewer keeps the last live session's timing around
        // after it ended, which is not what you are watching.
        if ((_mv.Timing == null || !Watching) && Schedule.Next() is { } next)
            return Art.NextKey(next.Location, Schedule.Short(next.Name), Schedule.When(next.Start),
                Schedule.Countdown(next.Start), next.Start - DateTimeOffset.UtcNow < TimeSpan.FromHours(1));
        if (_mv.Timing == null) return Art.InfoKey("Session", "–", _mv.Online ? "No session" : "Offline", Art.Grey);
        // After 30 seconds on another page, back to laps / time left.
        if (_sessionPage != SessionPages.Main && DateTime.UtcNow - _sessionPageAt > TimeSpan.FromSeconds(30)) _sessionPage = SessionPages.Main;
        if (SessionPages.Render(_sessionPage, _mv) is { } page) return page;
        bool race = _mv.IsRace && _mv.Lap != null;
        return race
            ? Art.InfoKey(name, _mv.LapShort ?? "–", "Laps", Art.White)
            : Art.InfoKey(name, _mv.Remaining ?? "–", "Remaining", Art.White);
    }

    /// <summary>
    /// Party key: how many people watch on a small screen with a person for each (green: everyone in sync, amber:
    /// someone isn't yet, red: no connection); grey while you are not in a party.
    /// </summary>
    private string SyncKey(Motion m)
    {
        if (!F1Party.Installed) return Art.Key(Art.Refresh(m), "Sync");
        if (_party is not { Mode: "host" or "guest" } p) return Art.PartyKey(null, Art.Grey, m);
        // Alone in it: open, but nothing to count yet.
        if (p.Members < 2) return Art.PartyKey(null, Art.White, m);
        return Art.PartyKey(p.Members, p.Sync switch { "ok" => "#1fe06a", "warn" => "#ffc21a", _ => Art.Bar }, m, _partyMove);
    }

    private F1Party.Info? _party;
    private Art.PartyMove _partyMove;

    /// <summary>What F1 Party says now. The Party key moves when someone comes in, when the party begins and when the session starts.</summary>
    private void TakeParty(F1Party.Info? now)
    {
        static int In(F1Party.Info? p) => p is { Mode: "host" or "guest" } ? Math.Max(1, p.Members) : 0;
        int before = In(_party), after = In(now);
        bool starts = now?.Countdown > 0 && !(_party?.Countdown > 0), known = _party != null;
        _party = now;
        if (!known || after == 0 || !starts && after <= before) return;
        _partyMove = starts ? Art.PartyMove.Started : before > 0 ? Art.PartyMove.Joined : Art.PartyMove.None;
        foreach (var k in _contexts.Values.Where(k => k.Action == Sync).ToList()) { k.PressedAt = DateTime.UtcNow; Move(k); }
    }

    /// <summary>With F1 Party: no session open (F1 Party says so, or it doesn't run and MultiViewer shows nothing).</summary>
    private bool NoSession => _party is { } p ? !p.Session : _mv.Main == null;

    /// <summary>Start / end session: a calendar (pick a session) while none is open, else the power symbol.</summary>
    private string StartEndKey(Motion m)
    {
        if (IsWorking(Close)) return Art.Key(Art.Power(m), "End session", "…");
        if (F1Party.Installed && !_f1ModeOn && NoSession) return Art.Key(Art.Calendar(m), "Pick session");
        return Art.Key(Art.Power(m), "End session");
    }

    /// <summary>Start together: five dark lights; while F1 Party counts down they come on one by one (after a press
    /// they run up once). Only the host can start.</summary>
    private string StartKey(Motion m)
    {
        int left = _party?.Countdown ?? 0;
        bool guest = _party is { Mode: "guest" };
        int lit = left > 0 ? Math.Clamp(6 - left, 1, 5) : m.T < .9 ? Math.Min(5, (int)(m.T / .15) + 1) : 0;
        return Art.Key(Art.Lights(lit), guest && left == 0 ? "Host starts" : "Start", labelColor: guest && left == 0 ? Art.Soft : Art.White);
    }

    private string FullscreenKey(Motion m) =>
        _mv.Main is { Fullscreen: true } ? Art.Key(Art.Fullscreen(true, m), "Exit full") : Art.Key(Art.Fullscreen(false, m), "Fullscreen", dim: _mv.Main == null);

    /// <summary>Hide: an eye with a stroke. While F1 is out of sight the key is lit, with an open eye.</summary>
    private string HideKey(Ctx c, Motion m)
    {
        bool hidden = F1Desktop() is { } fd ? !fd.OnIt : _hidden;
        return RefreshStateKey(c, m, Art.Key(Art.Eye(hidden, m), hidden ? "Show" : "Hide", on: hidden));
    }

    private async Task RenderDial(Ctx c)
    {
        if (GameVolume.BoldDial.On(c.Id, c.Settings))
        {
            c.Hash = null; c.Bold = true;
            GameVolume.BoldDial.Show(c.Id, c.Settings, SendAsync, BoldOf(c));
            return;
        }
        if (c.Bold)
        {
            c.Bold = false; // its own layout again
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = "layouts/f1.json" } });
        }
        string icon, title, value, detail, valueColor = Art.White, accent = Art.Red;
        // Right of the value, like the percentage on the other dials.
        string number = "", numberColor = Art.White;
        int bar;
        bool online = _mv.Online;
        var main = _mv.Main;
        // Short enough for the value line; the reason goes on the detail line below it.
        string noPlayer = online ? "No stream" : "Offline";
        string noPlayerWhy = online ? "No stream open" : "MultiViewer closed";

        switch (c.Action)
        {
            case Flags:
            {
                var f = _flags.Current;
                bool on = S.FlagsEnabled && Hue.Paired;
                string color = on ? (f == Flag.Green ? Art.Green : FlagEngine.Color(f)) : Art.Grey;
                icon = Art.Flag(on ? Art.White : Art.Grey); // white like the other dials; the colour is in the value and bar
                title = !Hue.Paired ? "Flags" : S.FlagsEnabled ? "Track status" : "Flags off";
                value = !online ? "Offline" : _mv.Timing == null ? "No session" : FlagEngine.Label(f);
                if (on && _mv.Timing != null) valueColor = color;
                detail = !Hue.Paired ? "Pair Hue first" : !online ? "MultiViewer closed"
                    : _mv.Timing == null ? "No session"
                    : _mv.Lap ?? _mv.Session ?? "–";
                number = $"{Math.Round(S.Brightness / 254.0 * 100)}%";
                accent = color;
                bar = (int)Math.Round(S.Brightness / 254.0 * 100);
                break;
            }
            case Zone:
            {
                icon = Art.Bulb(Hue.Paired ? Art.White : Art.Grey);
                title = "Flag lights";
                value = Hue.Paired ? S.Group : "Not set up";
                detail = !Hue.Paired ? "Pair Hue first" : _flags.LightCount > 0 ? $"{_flags.LightCount} lights" : "";
                if (!Hue.Paired) valueColor = Art.Grey;
                // Fills by share of the lights: ceiling 1/3, all but ceiling 2/3, all lamps full.
                int idx = _zones.IndexOf(S.Group);
                if (Hue.Paired && idx >= 0) number = $"{idx + 1}/{_zones.Count}";
                bar = idx >= 0 && _zones.Count > 0 ? (int)Math.Round((idx + 1) * 100.0 / _zones.Count) : 100;
                accent = "#F5C400";
                break;
            }
            case Volume:
            {
                var a = MainAudio.Current; // the stream on the main monitor
                int pct = a == null ? 0 : (int)Math.Round(a.Volume * 100);
                icon = Art.Speaker(Art.White, a?.Muted == true);
                title = "Volume";
                value = a == null ? noPlayer : a.Muted ? "Muted" : "Main stream";
                if (a == null) valueColor = Art.Grey;
                number = a == null ? "—" : a.Muted ? "Mute" : $"{pct}%";
                if (a?.Muted == true) numberColor = Art.Grey;
                detail = a == null ? noPlayerWhy : a.Title;
                bar = a?.Muted == true ? 0 : pct;
                accent = "#2D9CDB";
                break;
            }
            case Latency:
            {
                double shown = ShownLatency;
                bool paused = _pausedAt != null || main?.Paused == true;
                bool replay = main != null && !main.Live;
                icon = Art.Clock(!replay && shown < 1 && !paused ? Art.Red : Art.White);
                // Live: distance to live ("LIVE" or "-40s"). Replay: how far it was moved ("0s", "-3s", "+3s").
                title = replay ? "Replay offset" : "Live delay";
                value = main == null ? noPlayer : paused ? "Paused" : replay ? "Replay" : shown < 1 ? "LIVE" : "Behind live";
                if (value == "LIVE") valueColor = Art.Red;
                else if (main == null) valueColor = Art.Grey;
                number = main == null ? "" : replay ? Offset(shown) : shown < 1 ? "0s" : Offset(shown);
                if (main != null && Math.Abs(shown) >= 1) numberColor = Art.Amber;
                detail = string.Join(" · ", new[] { _mv.Session, _mv.Lap }.Where(s => s != null));
                if (main == null) detail = noPlayerWhy;
                else if (detail.Length == 0) detail = replay ? "Push = 0s" : "Push = live";
                bar = (int)Math.Min(100, Math.Abs(shown) / (replay ? 30 : 60) * 100);
                break;
            }
            default:
                return;
        }

        var payload = new JsonObject
        {
            // Size Full: black under everything, so nothing of the touch-strip background shows through.
            ["base"] = new JsonObject { ["opacity"] = c.Panel ? 0 : 1 },
            // A thin ring in the dial's own colour round the panel (or the screen), like the other dials' Color ring.
            ["ring"] = Ring(accent, c.Panel),
            ["icon"] = Art.Png(Art.Icon(icon), 72),
            ["heading"] = title,
            ["value"] = new JsonObject { ["value"] = value, ["color"] = valueColor },
            ["detail"] = detail,
            ["number"] = new JsonObject { ["value"] = number, ["color"] = numberColor },
            ["indicator"] = new JsonObject { ["value"] = bar, ["bar_fill_c"] = accent },
        };
        var json = payload.ToJsonString();
        if (json == c.Hash) return;
        c.Hash = json;
        await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }
}
