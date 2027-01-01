using System.Collections.Concurrent;
using System.Drawing;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace SonosControl;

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
        if (args.Contains("--dump"))
        {
            // Diagnostic, changes nothing: what the plugin sees on the network.
            var home = new Home();
            await home.Refresh(true, search: args.Contains("--search"));
            if (!home.Online) { Console.WriteLine("no speakers found"); return 1; }
            foreach (var g in home.Now.Groups)
            {
                var p = home.Now.PlayOf(g);
                Console.WriteLine($"group of {g.Lead.Name}: {p.State}, {p.Tracks} tracks, \"{p.Title}\" - {p.Artist}, volume {home.Now.GroupLevels.GetValueOrDefault(g.Lead.Id)?.Volume}");
                foreach (var r in g.Rooms) Console.WriteLine($"  {r.Name} {r.Host}{(r.Tv ? " (TV)" : "")} volume {home.Now.RoomLevels.GetValueOrDefault(r.Id)?.Volume}");
            }
            foreach (var f in await Music.Favorites(home.Now.Rooms.First().Host)) Console.WriteLine($"favorite {f.Id} {f.Name}{(f.Uri.Length == 0 ? " (cannot be started)" : "")}");
            return 0;
        }

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }
}

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Action { get; init; }
    public string Device = "";
    public bool Key => !Action.EndsWith(".dial");
    public JsonObject Settings { get; set; } = new();
    public readonly Dictionary<string, string> Sent = new();
    public string? Layout;

    // Click, double-click, triple-click and hold
    public bool Pressed, HoldFired, TurnedWhilePressed;
    public int Count, Seq;
    public DateTime LastUp = DateTime.MinValue;

    /// <summary>The bar is white while you turn, and a moment after.</summary>
    public DateTime TurningUntil = DateTime.MinValue, SkippedAt = DateTime.MinValue;

    // The key: working on it, or what went wrong (shown for a few seconds).
    public bool Busy;
    public string? Failed;
    /// <summary>The room the dial shows when it chooses by itself.</summary>
    public string? Shown;
}

/// <summary>A volume that is being turned: ours counts until the speakers had time to follow.</summary>
internal sealed class Turning
{
    public int Volume;
    public DateTime Until = DateTime.MinValue;
    public bool Sending, Changed, Balanced;
}

/// <summary>
/// Sonos Control. The setup key puts the rooms you choose together, each at its own volume, and starts something if you want.
/// The dial has the volume of a room or of its whole group. Everything goes straight to the speakers on the home network.
/// </summary>
internal sealed partial class Plugin
{
    private readonly int _port;
    private readonly string _uuid, _register;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1), _sendLock = new(1, 1), _work = new(1, 1);
    private readonly Dictionary<string, Ctx> _contexts = new();
    private readonly Dictionary<string, Turning> _turning = new();
    /// <summary>What a key started on a group: its settings, and what the group had then. Something else on it: not that key any more.</summary>
    private readonly ConcurrentDictionary<string, (string What, string Uri, int Tracks)> _started = new();
    private readonly ConcurrentDictionary<string, byte[]?> _covers = new();
    private readonly Home _home = new();
    private List<Favorite> _favorites = [];
    private string? _pi;
    private string _message = "";
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly DialStack.StackLink _stack;
    private readonly StanDialCover.CoverHost _cover;

    public Plugin(int port, string uuid, string register)
    {
        _port = port; _uuid = uuid; _register = register;
        _stack = new("com.stan.sonos", m => WithGate(() => HandleAsync(m)), Log.Write);
        _cover = new("com.stan.sonos", SendAsync, Log.Write);
    }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), CancellationToken.None);
        await SendAsync(new JsonObject { ["event"] = _register, ["uuid"] = _uuid });
        _ = PollLoop();
        _ = _stack.RunAsync();
        _ = _cover.RunAsync();
        if (RemoteName != null) _ = StanRemote.Remote.Serve(RemoteName, OnRemote, Log.Write);
        _ = WatchDialSize();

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
            await WithGate(async () =>
            {
                var m = JsonNode.Parse(text)!.AsObject();
                await GameVolume.Block.Heard(m, SendAsync);
                if (_cover.Take(m)) return;
                await HandleAsync(m);
            });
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
        if (_cover.Holds(msg)) return;
        if (GameVolume.Block.Inks(msg)) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _sendLock.WaitAsync();
        try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    // ---------- settings: keep the defaults in step with DEFAULTS in pi.html ----------

    private static string Str(Ctx c, string key, string fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;

    private static int? Number(JsonNode? n) => n is not JsonValue v ? null : v.TryGetValue<double>(out var d) ? (int)Math.Clamp(d, -1000, 1000) : v.TryGetValue<string>(out var s) && int.TryParse(s, out var i) ? i : null;

    // In a Hold Dial Stack a hold goes to the next dial.
    private static string Gesture(Ctx c, string key) => key == "hold" && DialStack.StackLink.Stacked(c.Id) ? "none" : Str(c, key, key switch
    {
        "press1" or "tap" => "playPause",
        "press2" => "next",
        "press3" => "previous",
        _ => "none",
    });

    private static int Step(Ctx c) => Math.Clamp(Number(c.Settings["step"]) ?? 2, 1, 20);

    /// <summary>The rooms of a setup key: all there are, or the ones you ticked (also when one of them is off now).</summary>
    private static HashSet<string> Wanted(Ctx c, Snapshot now) => Str(c, "rooms", "all") == "all" ? now.Rooms.Select(r => r.Id).ToHashSet()
        : (c.Settings["picked"] as JsonArray ?? []).Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0).ToHashSet();

    private static Dictionary<string, int> Volumes(Ctx c)
    {
        var volumes = new Dictionary<string, int>();
        if (Mode(c) != "rooms") return volumes;
        foreach (var (id, n) in c.Settings["volumes"] as JsonObject ?? []) if (Number(n) is { } v and >= 0 and <= 100) volumes[id] = v;
        return volumes;
    }

    /// <summary>What a key does with the volumes: keep (with your balance, when that is on), one volume for all, or one per room. Keys from before there was a choice have a volume per room when one was filled in.</summary>
    private static string Mode(Ctx c) => Str(c, "volumeMode", c.Settings["volumes"] is JsonObject { Count: > 0 } ? "rooms" : "keep");

    /// <summary>The volumes for the rooms of a key, all known before anything changes.</summary>
    private Dictionary<string, int> VolumesFor(Ctx c, HashSet<string> wanted)
    {
        var here = _home.Now.Rooms.Select(r => r.Id).Where(wanted.Contains).ToList();
        if (Mode(c) == "one") return Balance.On ? Balance.At(here, Level(c)) : here.ToDictionary(r => r, _ => Level(c));
        return Mode(c) == "keep" ? Balanced(here) : Volumes(c);
    }

    private static int Level(Ctx c) => Math.Clamp(Number(c.Settings["level"]) ?? 15, 0, 100);

    /// <summary>The balance over these rooms, together as loud as they are now. Empty when it is off or a volume is not known.</summary>
    private Dictionary<string, int> Balanced(List<string> rooms)
    {
        var levels = rooms.Select(r => _home.Now.RoomLevels.GetValueOrDefault(r)).ToList();
        if (!Balance.On || rooms.Count < 2 || levels.Any(l => l == null || l.Muted)) return [];
        // A room that was turned off completely says nothing about how loud you want it.
        var on = levels.Where(l => l!.Volume > 0).ToList();
        return on.Count == 0 ? [] : Balance.Average(rooms, on.Average(l => l!.Volume));
    }

    private static bool Follows(Ctx c) => Str(c, "start", "keep") is "keep" or "resume" && Str(c, "follow", "on") == "on";

    /// <summary>Music plays in one of these rooms; the sound of a TV does not count.</summary>
    /// <remarks>
    /// Spotify holds on to one speaker, the one that leads its group. Without that speaker the music does not go along to the others
    /// (they would start an old queue of their own), so then Spotify has to be sent to the new group.
    /// </remarks>
    private bool HasMusic(HashSet<string> rooms)
    {
        var playing = _home.Now.Groups.Where(g => _home.Now.PlayOf(g) is { Now: true, OnTv: false }).ToList();
        if (playing.FirstOrDefault(g => _home.Now.PlayOf(g).Connect) is { } spotify) return rooms.Contains(spotify.Lead.Id);
        return playing.Any(g => g.Rooms.Any(r => rooms.Contains(r.Id)));
    }

    /// <summary>These rooms together, with your balance, and with the music that plays there or else on Spotify somewhere.</summary>
    private async Task<Room> TogetherWithMusic(HashSet<string> rooms, bool volumes = true)
    {
        bool bring = await Follow.Elsewhere(HasMusic(rooms));
        var lead = await _home.Together(rooms, volumes ? Balanced(_home.Now.Rooms.Select(r => r.Id).Where(rooms.Contains).ToList()) : [], bring);
        if (bring) await Bring(lead);
        return lead;
    }

    /// <summary>Spotify that plays somewhere else comes to this group.</summary>
    private async Task Bring(Room lead)
    {
        if (await Follow.Bring(lead) is { } wrong) throw new SpotifyException(wrong);
        for (int i = 0; i < 16; i++)
        {
            if (await Home.Plays(lead)) return;
            if (i == 9) try { await Home.Play(lead); } catch (Exception e) when (Soap.Expected(e)) { }
            await Task.Delay(300);
        }
        throw new SpotifyException("the speakers did not start");
    }

    /// <summary>What the key starts, as one text; empty when it starts nothing of its own.</summary>
    private static string Starts(Ctx c) => Str(c, "start", "keep") switch
    {
        "favorite" => "favorite " + Str(c, "favorite", "") + Str(c, "favoriteName", ""),
        "spotify" => "spotify " + Str(c, "link", "").Trim(),
        _ => "",
    };

    /// <summary>Settings version 1: the first. A later change of a default must write the old one into keys and dials that had it.</summary>
    private const int SettingsVersion = 1;

    private static bool Upgrade(Ctx c)
    {
        if (Number(c.Settings["v"]) >= SettingsVersion) return false;
        c.Settings["v"] = SettingsVersion;
        return true;
    }

    private Task SaveSettings(Ctx c) => SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });

    // ---------- events ----------

    private async Task HandleAsync(JsonObject m)
    {
        var ev = (string?)m["event"];
        var id = (string?)m["context"];
        var action = (string?)m["action"];
        var payload = m["payload"] as JsonObject;

        if (ev == "willAppear" && id != null && action != null)
        {
            var c = new Ctx { Id = id, Action = action, Device = (string?)m["device"] ?? "", Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new() };
            _contexts[id] = c;
            if (Upgrade(c) | (!c.Key && DialSize.EnsureId(c.Settings))) await SaveSettings(c);
            await RenderAsync(c);
            Wake();
            return;
        }
        if (ev == "willDisappear" && id != null) { _contexts.Remove(id); return; }
        if (ev == "systemDidWakeUp") { Wake(); return; }
        if (id == null || !_contexts.TryGetValue(id, out var ctx)) return;

        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                if (Upgrade(ctx) | (!ctx.Key && DialSize.EnsureId(ctx.Settings))) await SaveSettings(ctx);
                ctx.Sent.Clear(); ctx.Layout = null; ctx.Failed = null;
                await RenderAsync(ctx);
                await SendPi(ctx);
                break;
            case "dialRotate":
                await OnRotate(ctx, Number(payload?["ticks"]) ?? 0, payload?["pressed"] is JsonValue p && p.TryGetValue<bool>(out var held) && held);
                break;
            case "keyDown":
                if (ctx.Action == OpenAction) OnOpenDown(ctx); else OnKey(ctx);
                break;
            case "keyUp" when ctx.Action == OpenAction && ctx.Pressed:
                ctx.Pressed = false; ctx.Seq++;
                if (!ctx.HoldFired) await TogglePanel(ctx);
                break;
            case "dialDown":
                OnDown(ctx);
                break;
            case "dialUp":
                OnUp(ctx);
                break;
            case "stackCancel":
                // In a Hold Dial Stack: this press became the hold that goes to the next dial.
                ctx.Pressed = false; ctx.HoldFired = false; ctx.TurnedWhilePressed = false; ctx.Count = 0; ctx.Seq++;
                break;
            case "touchTap":
                Do(ctx, Gesture(ctx, payload?["hold"] is JsonValue t && t.TryGetValue<bool>(out var lng) && lng ? "touchHold" : "tap"));
                break;
            case "propertyInspectorDidAppear":
                _pi = ctx.Id; _message = "";
                await SendPi(ctx);
                _ = LoadForPi(ctx);
                break;
            case "propertyInspectorDidDisappear":
                if (_pi == ctx.Id) _pi = null;
                break;
            case "sendToPlugin":
                if ((string?)payload?["cmd"] is "search" or "address") _ = Search(ctx, (string?)payload?["address"]);
                else if ((string?)payload?["cmd"] == "name" && (string?)payload["room"] is { Length: > 0 } named)
                {
                    Names.Set(named, (string?)payload["name"] ?? "");
                    await RenderAll();
                    await SendPi(ctx);
                }
                else if ((string?)payload?["cmd"] == "balance") { SetBalance(payload); await SendPi(ctx); }
                else if ((string?)payload?["cmd"] == "status") { await SendPi(ctx); _ = LoadForPi(ctx); }
                break;
        }
    }

    // ---------- keeping up with the speakers ----------

    private void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    private async Task PollLoop()
    {
        while (_ws.State == WebSocketState.Open)
        {
            try
            {
                if (_contexts.Count > 0 || _panel != null) await Update();
                // Reading takes a few small questions on the home network; without a dial in view it can be slower.
                await _wake.WaitAsync(TimeSpan.FromSeconds(!_home.Online ? 5 : _panel != null || _contexts.Values.Any(c => !c.Key) ? 1.5 : 3));
            }
            catch (InvalidOperationException) { } // the list of keys changed while looking at it
            catch (Exception e) { Log.Write("poll: " + e); await Task.Delay(3000); }
        }
    }

    private async Task Update()
    {
        // While rooms are being put together the speakers get no other questions; whoever does that looks afterwards.
        if (_work.CurrentCount > 0) await _home.Refresh(true);
        await WithGate(async () =>
        {
            foreach (var (id, t) in _turning.ToList()) if (!t.Sending && DateTime.UtcNow > t.Until) _turning.Remove(id);
            await RenderAll();
        });
    }

    private async Task RenderAll()
    {
        foreach (var c in _contexts.Values.ToList()) await RenderAsync(c);
        RenderPanel();
    }

    private int _dialSizeSeen;

    /// <summary>"All dials" in any of the user's plugins changes the shared size file: redraw the dials then.</summary>
    private async Task WatchDialSize()
    {
        _dialSizeSeen = DialSize.Version;
        while (_ws.State == WebSocketState.Open)
        {
            await Task.Delay(2000);
            DialSize.Refresh();
            if (DialSize.Version == _dialSizeSeen) continue;
            _dialSizeSeen = DialSize.Version;
            await WithGate(async () => { foreach (var c in _contexts.Values.ToList()) { c.Sent.Clear(); await RenderAsync(c); } });
        }
    }

    // ---------- the setup key ----------

    /// <summary>These rooms are together now and, when the key starts something, that is what they have.</summary>
    private Group? Active(Ctx c)
    {
        var now = _home.Now;
        var wanted = Wanted(c, now);
        if (wanted.Count == 0 || now.Groups.FirstOrDefault(g => g.Is(wanted)) is not { } g) return null;
        var starts = Starts(c);
        if (starts.Length == 0) return g;
        var play = now.PlayOf(g);
        return _started.TryGetValue(g.Lead.Id, out var s) && s.What == starts && s.Uri == play.Uri && s.Tracks == play.Tracks ? g : null;
    }

    /// <summary>One room is always "together" with itself: its key is only on while something plays there.</summary>
    private bool Lit(Group g) => g.Rooms.Count > 1 || _home.Now.PlayOf(g).Now;

    private void OnKey(Ctx c)
    {
        if (c.Busy) return;
        c.Busy = true; c.Failed = null;
        _ = Task.Run(async () =>
        {
            string? failed = null;
            await _work.WaitAsync(); // one setup at a time
            try
            {
                await WithGate(() => RenderAsync(c));
                await _home.Refresh(true);
                if (!_home.Online) failed = "No speakers";
                else if (Active(c) is { } g && (Lit(g) || Str(c, "again", "") == "playPause"))
                {
                    // Together already, but the music is still on your headphones: that is what this press is for.
                    if (Follows(c) && await Follow.Elsewhere(HasMusic(Wanted(c, _home.Now)))) await Bring(g.Lead);
                    else await Again(c, g);
                }
                else failed = await Start(c);
            }
            catch (SpotifyException e) { Log.Write("spotify: " + e.Message); failed = "No Spotify"; }
            catch (FormatException e) { Log.Write("setup: " + e.Message); failed = "Can't start"; }
            catch (SonosException e) { Log.Write("setup: " + e.Message); failed = e.Message.StartsWith("AddURIToQueue") || e.Message.StartsWith("Play") ? "Can't start" : "Failed"; }
            catch (Exception e) { Log.Write("setup: " + (Soap.Expected(e) ? e.Message : e.ToString())); failed = "Failed"; }
            finally { _work.Release(); }
            await _home.Refresh(true);
            c.Busy = false; c.Failed = failed;
            await Update();
            if (failed == null) return;
            await Task.Delay(4000);
            if (c.Failed == failed) { c.Failed = null; await WithGate(() => RenderAsync(c)); }
        });
    }

    private async Task Again(Ctx c, Group g)
    {
        switch (Str(c, "again", "separate"))
        {
            case "separate" when g.Rooms.Count > 1: await _home.Separate(g); break;
            case "playPause": await PlayPause(g, _home.Now.PlayOf(g)); break;
            default: await Start(c); break;
        }
    }

    private async Task<string?> Start(Ctx c)
    {
        var wanted = Wanted(c, _home.Now);
        if (wanted.Count == 0) return "Choose rooms";
        var start = Str(c, "start", "keep");
        bool shuffle = Str(c, "shuffle", "off") == "on";
        // Before anything changes: is there something to start?
        Favorite? favorite = null;
        if (start == "favorite")
        {
            var all = await Music.Favorites(_home.Now.Rooms.First().Host);
            string id = Str(c, "favorite", ""), name = Str(c, "favoriteName", "");
            favorite = all.FirstOrDefault(f => f.Id == id && f.Name == name) ?? all.FirstOrDefault(f => name.Length > 0 && f.Name == name);
            if (favorite is not { Uri.Length: > 0 }) throw new FormatException($"favorite \"{name}\" is not there or cannot be started");
        }
        if (start == "spotify" && !Music.IsSpotify(Str(c, "link", ""))) throw new FormatException("no Spotify link");

        bool bring = Follows(c) && await Follow.Elsewhere(HasMusic(wanted));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var lead = await _home.Together(wanted, VolumesFor(c, wanted), fresh: bring || favorite != null || start == "spotify");
        long grouped = clock.ElapsedMilliseconds;
        if (favorite != null) await Music.PlayFavorite(lead, favorite, shuffle);
        else if (start == "spotify") await Music.PlaySpotify(lead, Str(c, "link", ""), shuffle);
        else if (bring) await Bring(lead);
        Log.Write($"setup: {wanted.Count} rooms together in {grouped} ms, {(bring ? "Spotify moved" : start)} in {clock.ElapsedMilliseconds - grouped} ms");
        await _home.Refresh(true);
        if (_home.Now.GroupOf(lead.Id) is { } g)
        {
            var play = _home.Now.PlayOf(g);
            if (Starts(c) is { Length: > 0 } what) _started[lead.Id] = (what, play.Uri, play.Tracks);
            else if (start == "resume" && !bring && !play.Now) await Home.Play(lead);
        }
        int missing = wanted.Count(id => _home.Now.Rooms.All(r => r.Id != id));
        return missing > 0 ? $"{missing} not found" : null;
    }

    // ---------- the dial ----------

    /// <summary>The group a dial is about: that of its room, or by itself the one that plays, else the one it showed last.</summary>
    private Group? GroupOf(Ctx c)
    {
        var now = _home.Now;
        if (Str(c, "room", "auto") is var room && room != "auto") return now.GroupOf(room);
        var g = Automatic(c.Shown);
        if (g != null && !g.Rooms.Any(r => r.Id == c.Shown)) c.Shown = g.Lead.Id;
        return g;
    }

    /// <summary>The group that plays music, then one with the TV on (a soundbar says it plays as long as the TV is its source), then the last one shown.</summary>
    private Group? Automatic(string? shown)
    {
        var now = _home.Now;
        return now.Groups.Where(g => now.PlayOf(g).Now).OrderBy(g => now.PlayOf(g).OnTv).ThenByDescending(g => g.Rooms.Any(r => r.Id == shown)).ThenByDescending(g => g.Rooms.Count).FirstOrDefault()
            ?? now.GroupOf(shown) ?? now.Groups.OrderByDescending(g => g.Rooms.Count).FirstOrDefault();
    }

    /// <summary>The one room whose volume the dial has; null: the whole group.</summary>
    private static Room? OnlyRoom(Ctx c, Group g) => Str(c, "volumeOf", "group") == "room" && Str(c, "room", "auto") is var id && id != "auto" ? g.Rooms.FirstOrDefault(r => r.Id == id) : null;

    private static string LevelKey(Group g, Room? only) => only != null ? only.Id : "group " + g.Lead.Id;
    /// <summary>Null while it is not known: then nothing may be set from it.</summary>
    private Level? LevelOf(Group g, Room? only) => only != null ? _home.Now.RoomLevels.GetValueOrDefault(only.Id) : _home.Now.GroupLevels.GetValueOrDefault(g.Lead.Id);

    private async Task OnRotate(Ctx c, int ticks, bool pressed)
    {
        if (ticks == 0) return;
        if (!_home.Online || GroupOf(c) is not { } g) { await Alert(c); return; }
        if (pressed)
        {
            c.TurnedWhilePressed = true;
            // One song for a turn, not one for every click of the dial.
            if (Str(c, "pressTurn", "songs") != "songs" || DateTime.UtcNow - c.SkippedAt < TimeSpan.FromMilliseconds(500)) return;
            c.SkippedAt = DateTime.UtcNow;
            Do(c, ticks > 0 ? "next" : "previous");
            return;
        }
        var only = OnlyRoom(c, g);
        if (!TurnVolume(g, only, ticks * Step(c), c)) { await Alert(c); return; }
        c.TurningUntil = DateTime.UtcNow + TimeSpan.FromSeconds(1.2);
        foreach (var x in _contexts.Values.Where(x => !x.Key).ToList()) await RenderAsync(x);
        RenderPanel();
        // Back to the color on the bar a moment after the last turn.
        var until = c.TurningUntil;
        _ = Task.Delay(1300).ContinueWith(_ => WithGate(async () => { if (c.TurningUntil == until && _contexts.ContainsKey(c.Id)) await RenderAsync(c); }));
    }

    private int? VolumeOf(Group g, Room? only) => _turning.TryGetValue(LevelKey(g, only), out var t) ? t.Volume : LevelOf(g, only)?.Volume;

    /// <summary>False when the volume is not known yet: then there is nothing to count from.</summary>
    private bool TurnVolume(Group g, Room? only, int by, Ctx? c)
    {
        if (LevelOf(g, only) is not { } level) return false;
        var key = LevelKey(g, only);
        if (!_turning.TryGetValue(key, out var t)) _turning[key] = t = new Turning { Volume = level.Volume };
        t.Volume = Math.Clamp(t.Volume + by, 0, 100);
        t.Until = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        t.Changed = true;
        if (!t.Sending) { t.Sending = true; _ = SendVolume(c, g, only, t, level.Muted && by > 0); }
        return true;
    }

    /// <summary>Sends the newest volume, not every step: at most about seven times a second.</summary>
    private async Task SendVolume(Ctx? c, Group g, Room? only, Turning t, bool unmute)
    {
        try
        {
            // Once per turn: a balance taken halfway would add up small roundings.
            bool own = only == null && Balance.On && g.Rooms.Count > 1; // your balance instead of the difference there is now
            if (only == null && !own && !t.Balanced) { await Home.KeepBalance(g.Lead); t.Balanced = true; }
            if (unmute) await (only != null ? Home.SetMute(only, false) : Home.SetGroupMute(g.Lead, false));
            while (true)
            {
                int volume;
                await _gate.WaitAsync();
                try { if (!t.Changed) { t.Sending = false; Wake(); return; } t.Changed = false; volume = t.Volume; }
                finally { _gate.Release(); }
                try { await Set(); }
                catch (Exception e) when (Soap.Expected(e)) { Log.Write($"volume: {e.Message}; once more"); await Set(); }
                Task Set() => own ? Home.SetVolumes(g.Rooms, Balance.Average(g.Rooms.Select(r => r.Id).ToList(), volume)) : only != null ? Home.SetVolume(only, volume) : Home.SetGroupVolume(g.Lead, volume);
                await Task.Delay(140);
            }
        }
        catch (Exception e)
        {
            Log.Write("volume: " + e.Message);
            await WithGate(async () => { t.Sending = false; t.Until = DateTime.MinValue; if (c != null) await Alert(c); });
        }
    }

    private async Task PlayPause(Group g, Playing play)
    {
        // The music you hear somewhere else is what you mean, not what these speakers once played.
        if (!play.Now && !play.OnTv && await Follow.Elsewhere(false)) { await Bring(g.Lead); return; }
        // The TV cannot be paused: silence is what comes closest.
        if (play.OnTv) { await Home.SetGroupMute(g.Lead, (await Soap.Call(g.Lead.Host, "GroupRenderingControl", "GetGroupMute", 4, ("InstanceID", 0))).GetValueOrDefault("CurrentMute") != "1"); return; }
        await (play.Now ? Home.Pause(g.Lead) : Home.Play(g.Lead));
    }

    private void Do(Ctx c, string what)
    {
        if (what == "none") return;
        if (!_home.Online || GroupOf(c) is not { } g) { _ = Alert(c); return; }
        var play = _home.Now.PlayOf(g);
        var only = OnlyRoom(c, g);
        bool muted = LevelOf(g, only)?.Muted == true;
        _ = Task.Run(async () =>
        {
            try
            {
                switch (what)
                {
                    case "playPause": await PlayPause(g, play); break;
                    case "next": await Home.Skip(g.Lead, true); break;
                    case "previous": await Home.Skip(g.Lead, false); break;
                    case "mute": await (only != null ? Home.SetMute(only, !muted) : Home.SetGroupMute(g.Lead, !muted)); break;
                    case "together" or "separate":
                        await _work.WaitAsync();
                        try
                        {
                            if (what == "separate") await _home.Separate(g);
                            else await TogetherWithMusic(_home.Now.Rooms.Select(r => r.Id).ToHashSet());
                        }
                        finally { _work.Release(); }
                        break;
                }
            }
            catch (Exception e)
            {
                Log.Write($"{what}: {(Soap.Expected(e) ? e.Message : e)}");
                await Alert(c);
            }
            await Update();
        });
    }

    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(350), HoldTime = TimeSpan.FromMilliseconds(500);

    /// <summary>How many clicks a gesture can need: a single click acts at once when double- and triple-click do nothing.</summary>
    private static int MaxClicks(Ctx c) => Gesture(c, "press3") != "none" ? 3 : Gesture(c, "press2") != "none" ? 2 : 1;

    private void OnDown(Ctx c)
    {
        c.Pressed = true;
        c.HoldFired = false;
        c.TurnedWhilePressed = false;
        if (DateTime.UtcNow - c.LastUp > ClickWindow) c.Count = 0;
        c.Count++;
        int seq = ++c.Seq;
        if (c.Count == 1 && Gesture(c, "hold") != "none")
            _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(() =>
            {
                if (c.Seq != seq || !c.Pressed || c.TurnedWhilePressed) return Task.CompletedTask;
                c.HoldFired = true;
                Do(c, Gesture(c, "hold"));
                return Task.CompletedTask;
            }));
    }

    private void OnUp(Ctx c)
    {
        c.Pressed = false;
        c.LastUp = DateTime.UtcNow;
        int seq = ++c.Seq;
        // Press and turn, or a hold that already acted: no click.
        if (c.HoldFired || c.TurnedWhilePressed || c.Count == 0) { c.Count = 0; return; }
        if (c.Count >= MaxClicks(c)) { Clicked(c); return; }
        _ = Task.Delay(ClickWindow).ContinueWith(_ => WithGate(() =>
        {
            if (c.Seq == seq && !c.Pressed) Clicked(c);
            return Task.CompletedTask;
        }));
    }

    private void Clicked(Ctx c)
    {
        var key = $"press{Math.Clamp(c.Count, 1, 3)}";
        c.Count = 0;
        Do(c, Gesture(c, key));
    }

    private Task Alert(Ctx c) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    // ---------- drawing ----------

    private static string NameOf(Ctx c, Snapshot now, HashSet<string> wanted)
    {
        if (Str(c, "name", "").Trim() is { Length: > 0 } own) return own;
        if (Str(c, "rooms", "all") == "all") return "All rooms";
        return wanted.Count == 0 ? "Choose rooms" : wanted.Count == 1 ? (now.Rooms.FirstOrDefault(r => wanted.Contains(r.Id)) is { } r ? Names.Of(r, now) : "1 room") : $"{wanted.Count} rooms";
    }

    private async Task RenderKey(Ctx c)
    {
        using var block = GameVolume.Block.Use(GameVolume.Block.Of(c.Id));
        if (c.Action == OpenAction)
        {
            bool open = _panel?.Device == c.Device;
            if (GameVolume.Movement.Show(c.Id, open ? "on" : "off", "#1ed760", SendAsync, _home.Online ? 1 : .4)) { c.Sent.Remove("key"); return; }
            await SendKey(c, PanelTiles.Key(Str(c, "style", "border"), OwnColor(c, Art.Own), Str(c, "logo", ""), open, !_home.Online));
            return;
        }
        var now = _home.Now;
        var wanted = Wanted(c, now);
        var look = c.Busy ? Look.Busy : c.Failed != null ? Look.Failed : !_home.Online ? Look.Offline : Active(c) is { } on && Lit(on) ? Look.On : Look.Off;
        var text = c.Failed ?? (Str(c, "showName", "on") == "off" ? "" : NameOf(c, now, wanted));
        int rooms = Str(c, "rooms", "all") == "all" && now.Groups.Count == 0 ? 3 : wanted.Count;
        if (text.Length == 0 && GameVolume.Movement.Show(c.Id, look == Look.On ? "on" : "off", "#1ed760", SendAsync, look == Look.Offline ? .4 : 1)) { c.Sent.Remove("key"); return; }
        await SendKey(c, Art.Key(Str(c, "style", "border"), OwnColor(c, Art.Own), look, rooms, text));
    }

    private static Color OwnColor(Ctx c, string fallback)
    {
        try { return ColorTranslator.FromHtml(Str(c, "color", fallback)); }
        catch (Exception e) when (e is ArgumentException or FormatException) { return ColorTranslator.FromHtml(fallback); }
    }

    private async Task SendKey(Ctx c, string image)
    {
        if (c.Sent.GetValueOrDefault("key") == image) return;
        c.Sent["key"] = image;
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    private async Task RenderAsync(Ctx c)
    {
        if (c.Key) { await RenderKey(c); return; }
        if (BoldDial.On(c.Id, c.Settings))
        {
            c.Layout = null; c.Sent.Clear(); // for when it gets its own look back
            BoldDial.Show(c.Id, c.Settings, SendAsync, BoldOf(c));
            return;
        }
        if (c.Layout != "layouts/player.json")
        {
            c.Layout = "layouts/player.json";
            c.Sent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = c.Layout } });
        }
        var now = _home.Now;
        var g = _home.Online ? GroupOf(c) : null;
        var play = g != null ? now.PlayOf(g) : Playing.Nothing;
        var only = g != null ? OnlyRoom(c, g) : null;
        var known = g != null ? LevelOf(g, only) : null;
        var level = known ?? new Level(0, false);
        int volume = g != null ? VolumeOf(g, only) ?? 0 : 0;
        bool turning = DateTime.UtcNow < c.TurningUntil, panel = DialSize.IsPanel(c.Settings);

        string title = g == null ? "Sonos" : only != null ? Names.Of(only, now) : g.Rooms.Count > 1 && g.Rooms.Count == now.Rooms.Count() ? "All rooms"
            : (Str(c, "room", "auto") is var own && g.Rooms.FirstOrDefault(r => r.Id == own) is { } mine ? Names.Of(mine, now) : Names.Of(g.Lead, now)) + (g.Rooms.Count > 1 ? $" + {g.Rooms.Count - 1}" : "");
        string song = play.OnTv ? "TV" : play.Artist.Length > 0 && play.Title.Length > 0 ? $"{play.Title} · {play.Artist}" : play.Title;
        string second = !_home.Online ? "No speakers found" : g == null ? "Room not found" : play.Now ? (song.Length > 0 ? song : "Playing") : play.State == "PAUSED_PLAYBACK" && song.Length > 0 ? song : "Stopped";

        string? cover = null;
        if (!play.OnTv && (play.Now || play.State == "PAUSED_PLAYBACK"))
        {
            if (CoverOf(play) is { } bytes) cover = Art.Cover(bytes, play.Now);
        }
        string? ring = Str(c, PanelArt.RingKey, "app") switch { "off" => null, { Length: 7 } hex when hex[0] == '#' => hex, _ => g == null ? "#777777" : Art.Lit };

        var payload = new JsonObject();
        void Item(string key, JsonObject value)
        {
            var json = value.ToJsonString();
            if (c.Sent.GetValueOrDefault(key) == json) return;
            c.Sent[key] = json;
            payload[key] = value;
        }
        Item("base", new() { ["opacity"] = panel ? 0 : 1 });
        Item("cover", new() { ["value"] = cover ?? Art.Tile(g != null) });
        // Not called "title": the app fills and shows a line with that name by itself.
        Item("name", new() { ["value"] = title, ["color"] = g != null ? "#FFFFFF" : "#777777" });
        Item("song", new() { ["value"] = second });
        Item("volumeIcon", new() { ["value"] = Art.VolumeIcon(level.Muted), ["opacity"] = known != null && level.Muted ? 1 : 0 });
        Item("level", new() { ["value"] = known == null || level.Muted ? "" : $"{volume}%" });
        Item("bar", new() { ["value"] = g == null ? 0 : volume, ["bar_fill_c"] = turning ? "#FFFFFF" : level.Muted ? "#777777" : Art.Lit });
        Item("ring", new() { ["value"] = PanelArt.Ring(ring, panel, play.Now ? 1f : 0.4f) });
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    /// <summary>The cover of what plays; null when there is none, or while it is on its way.</summary>
    private byte[]? CoverOf(Playing play)
    {
        if (play.Cover is not { } url) return null;
        if (_covers.TryGetValue(url, out var bytes)) return bytes;
        _ = LoadCover(url);
        return null;
    }

    private async Task LoadCover(string url)
    {
        if (_covers.Count > 12) _covers.Clear();
        if (!_covers.TryAdd(url, null)) return;
        try { _covers[url] = await Soap.Picture(url); }
        catch (Exception e) when (Soap.Expected(e) || e is UriFormatException) { Log.Write("cover: " + e.Message); }
        if (_covers.GetValueOrDefault(url) != null) await WithGate(RenderAll);
    }

    // ---------- settings panel ----------

    private async Task LoadForPi(Ctx c)
    {
        try
        {
            await _home.Refresh(true);
            if (_home.Online && _home.Now.Rooms.FirstOrDefault() is { } r) _favorites = await Music.Favorites(r.Host);
        }
        catch (Exception e) { Log.Write("settings: " + e.Message); }
        await WithGate(() => SendPi(c));
    }

    private async Task Search(Ctx c, string? address)
    {
        _message = "Searching…";
        await WithGate(() => SendPi(c));
        try
        {
            if (address?.Trim() is { Length: > 0 } typed) _message = await _home.Try(typed) ? "" : "No Sonos speaker answers at that address.";
            else
            {
                await _home.Refresh(true, search: true);
                _message = _home.Online ? "" : "No speakers found. Is this PC on the same network? A VPN that hides this PC on your network blocks it too.";
            }
        }
        catch (Exception e) { Log.Write("search: " + e.Message); _message = "Searching failed, see the log."; }
        await LoadForPi(c);
        Wake();
    }

    private void SetBalance(JsonObject p)
    {
        _message = "";
        double? value = p["value"] is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;
        if ((string?)p["what"] == "on") Balance.Switch(value > 0);
        else if ((string?)p["what"] == "learn") { if (!Balance.Learn(_home.Now.RoomLevels.Select(l => (l.Key, l.Value.Volume)))) _message = "Set the volume of two or more rooms first."; }
        else if (value is { } n && (string?)p["room"] is { Length: > 0 } room) { if ((string?)p["what"] == "meters") Balance.SetMeters(room, n); else Balance.SetPercent(room, (int)n); }
        else return;
        if (!Balance.On || !_home.Online) return;
        // Heard at once, on the rooms that play together now.
        foreach (var g in _home.Now.Groups.Where(g => g.Rooms.Count > 1))
        {
            var to = Balanced(g.Rooms.Select(r => r.Id).ToList());
            _ = Task.Run(async () => { try { await Home.SetVolumes(g.Rooms, to); await _home.Refresh(true); await WithGate(RenderAll); } catch (Exception e) { Log.Write("balance: " + e.Message); } });
        }
    }

    private async Task SendPi(Ctx c)
    {
        if (_pi != c.Id) return;
        var now = _home.Now;
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
            ["payload"] = new JsonObject
            {
                ["online"] = _home.Online,
                ["message"] = _message,
                ["rooms"] = new JsonArray(now.Rooms.OrderBy(r => r.Name).Select(r => (JsonNode)new JsonObject { ["id"] = r.Id, ["name"] = Names.Of(r, now), ["sonos"] = r.Name, ["own"] = Names.Own(r.Id) ?? "", ["volume"] = now.RoomLevels.GetValueOrDefault(r.Id)?.Volume, ["meters"] = Balance.Of(r.Id).Meters, ["percent"] = Balance.Of(r.Id).Percent }).ToArray()),
                ["favorites"] = new JsonArray(_favorites.Select(f => (JsonNode)new JsonObject { ["id"] = f.Id, ["name"] = f.Name, ["ok"] = f.Uri.Length > 0 }).ToArray()),
                ["balance"] = Balance.On,
                ["dialSize"] = DialSize.Effective(c.Settings),
            },
        });
    }
}
