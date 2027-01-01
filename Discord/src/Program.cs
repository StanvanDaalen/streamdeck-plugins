using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace DiscordControl;

internal sealed class Ctx
{
    public required string Id { get; init; }
    public required string Action { get; init; }
    public JsonObject Settings { get; set; } = new();
    /// <summary>Its place among the keys; see <see cref="GameVolume.Block"/>.</summary>
    public int Row = -1;
    public GameVolume.Block.Key Cell => new(Settings, Device, Column, Row);
    public string Device { get; init; } = "";
    /// <summary>Which dial (0 is the left one).</summary>
    public int Column;
    public bool Encoder, HoldFired, RotatedWhilePressed;
    public string? KeyHash, Overlay, Layout;
    /// <summary>What a mute, deafen, share, camera or call key shows, and its movement to it.</summary>
    public Program.KeyFace? Face;
    public string? FaceShown;
    public CancellationTokenSource? FaceAnim;
    /// <summary>The people on this one dial, until then; see People.cs.</summary>
    public DateTime PeopleUntil;
    public string? Focus;
    /// <summary>In no call: the server opened in the list (null: the server list) and the chosen row.</summary>
    public string? BrowseGuild;
    public int BrowseAt, BrowseServerAt;
    /// <summary>In a call: the switch list is open, on this row (the last row is "Leave call").</summary>
    public bool Picking;
    public int PickAt;
    /// <summary>Where the chosen row's band is on the screen, for taps above and below it.</summary>
    public float BandTop, BandBottom;
    public bool TileSplit;
    /// <summary>The canvas being drawn already has its own panels (two tiles); see Png().</summary>
    public bool DrewPanel;
    /// <summary>Two tiles side by side: a ring per tile (the chosen one bright) instead of one around the dial; see Png().</summary>
    public List<(System.Drawing.RectangleF Rect, bool Chosen)>? Rings;
    public DateTime PickUntil;
    public DateTime OverlayUntil, MicUntil, FocusUntil;
    public CancellationTokenSource? HoldTimer, ClickTimer, TapTimer;
    /// <summary>The last picture tapped and when, for a double-tap.</summary>
    public string? LastTapId;
    public DateTime LastTapAt;
    public int Clicks;
    public readonly DialStack.DoubleTap Taps = new();
    public readonly Dictionary<string, string> Sent = new();
}

/// <summary>Talks with Stream Deck: one dial and six keys, all handled here; what they do is in Actions.cs, how they look in Draw.cs.</summary>
internal static partial class Program
{
    private static readonly ClientWebSocket Ws = new();
    private static readonly SemaphoreSlim Gate = new(1, 1), SendLock = new(1, 1);
    private static readonly Dictionary<string, Ctx> Contexts = new();

    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder. Anything we launch (Steam, a game, Spotify, Chrome)
        // inherits that working folder and keeps it locked for as long as it runs, so Stream Deck can then
        // neither remove nor update the plugin. Work from the user folder instead (all our files use full paths).
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        GameVolume.TouchStrip.Log = Store.Log;
        if (Arg("--preview") is { } preview) return Preview(preview);
        if (Arg("--keysheet") is { } keysheet) return KeySheet(keysheet, Arg("--logos"));
        if (Arg("--assets") is { } assets) return Assets(assets);
        // install.ps1: Discord's own logo in the installed pictures, so Stream Deck shows it right away.
        if (Arg("--brand") is { } brand) { Console.WriteLine($"Discord logo used for {Brand.Write(brand)} pictures."); return 0; }
        if (args.Contains("--sharescreens")) { Console.WriteLine(ScreenPicker.Inspect()); return 0; }
        if (args.Contains("--sharewindow")) { Console.WriteLine(ScreenPicker.Dump()); return 0; }
        if (args.Contains("--shared")) { Console.WriteLine(SharedSource.Now(null).ToJsonString() + "\n" + string.Join("\n", ScreenPicker.Screens())); return 0; }
        if (Arg("--choosescreen") is { } choose) { Console.WriteLine(ScreenPicker.ChooseMainScreen(TimeSpan.FromSeconds(60), () => false, press: choose == "press") ?? "ok"); return 0; }
        if (Arg("--soundlength") is { } measured) { Console.WriteLine(SoundLength.Measure(File.ReadAllBytes(measured))); return 0; }
        if (Arg("--soundkeys") is { } soundkeys) return SoundArt.Write(soundkeys);
        if (Arg("--listening") is { } seconds) return AutoMute.Watch(double.Parse(seconds));
        if (Arg("--clipcheck") is { } clipcheck) return ClipCheck(clipcheck);
        if (Array.IndexOf(args, "--tilesample") is var ts and >= 0) return TileSample(args[ts + 1], args[ts + 2], args[ts + 3], args.Contains("full"));
        if (Arg("--callsheet") is { } callsheet) return CallSheet(callsheet);
        if (Arg("--bold") is { } bold) return BoldSheet(bold);
        Store.ResetLog();
        GameVolume.WindowPlacement.Logger = Store.Log;
        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var reg = Arg("-registerEvent");
        if (port == null || uuid == null || reg == null) return 1;

        await Ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), CancellationToken.None);
        await Send(new JsonObject { ["event"] = reg, ["uuid"] = uuid });
        DiscordRpc.Changed += () => Redraw.Release();
        AutoMute.Changed += () => Redraw.Release();
        _ = Task.Run(RedrawLoop);
        // Also after an update from GitHub: Stream Deck shows the logo from its next start.
        _ = Task.Run(() => { try { if (Brand.Write(Path.Combine(AppContext.BaseDirectory, "..", "images")) is > 0 and var n) Store.Log($"Discord logo put in {n} pictures"); } catch (Exception e) { Store.Log("logo pictures: " + e.Message); } });
        Avatars.Arrived += () => _ = Locked(() => { foreach (var c in Contexts.Values) c.KeyHash = null; return RenderAll(); });
        AutoMute.Load();
        StartSounds();
        _ = Task.Run(ConnectLoop);
        _ = Task.Run(AutoMute.Loop);
        _ = Task.Run(LobbyLoop);
        _ = Task.Run(ClosedLoop);
        _ = Task.Run(SharedSizeLoop);
        _ = Stack.RunAsync();
        _ = Lend.RunAsync();
        _ = StanRemote.Remote.Serve(RemoteName, OnRemote, Store.Log);

        var buffer = new byte[1 << 16];
        using var ms = new MemoryStream();
        try
        {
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
                await Locked(() => Handle(message));
            }
            return 0;
        }
        catch (WebSocketException) { return 0; } // Stream Deck stopped
        finally { await AutoMute.Stop(); }
    }

    private static readonly SemaphoreSlim Redraw = new(0);

    /// <summary>Discord says it for every word someone speaks: draw at most ten times a second, the last state always.</summary>
    private static async Task RedrawLoop()
    {
        while (Ws.State == WebSocketState.Open)
        {
            await Redraw.WaitAsync();
            while (Redraw.Wait(0)) { }
            await Locked(RenderAll);
            await Task.Delay(100);
        }
    }

    private static async Task Locked(Func<Task> f)
    {
        await Gate.WaitAsync();
        try { await f(); }
        catch (Exception e) { Store.Log("error: " + e); }
        finally { Gate.Release(); }
    }

    private static readonly DialStack.StackLink Stack = new("com.stan.discord", m => Locked(() => Handle(m)), Store.Log);

    private static async Task Send(JsonObject msg)
    {
        if (Stack.Route(msg) || Lend.Holds(msg)) return;
        if (GameVolume.Block.Inks(msg)) return;
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await SendLock.WaitAsync();
        try { if (Ws.State == WebSocketState.Open) await Ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { SendLock.Release(); }
    }

    /// <summary>While a Discord dial or key is on the Stream Deck: stay connected, also after Discord restarts.</summary>
    private static async Task ConnectLoop()
    {
        while (Ws.State == WebSocketState.Open)
        {
            bool wanted = false;
            await Locked(() => { wanted = Contexts.Count > 0 || AutoMute.On; return Task.CompletedTask; });
            if (wanted && !DiscordRpc.Connected && !UsesKeybinds) await DiscordRpc.EnsureAsync();
            await Task.Delay(5000);
        }
    }

    /// <summary>Stream Deck's device type for the Stream Deck + XL, the one with six dials.</summary>
    private const int PlusXl = 13;
    private static readonly HashSet<string> SixDials = new();
    private static int DialsOf(Ctx c) => c.Column >= 4 || SixDials.Contains(c.Device) ? 6 : 4;

    private static async Task Handle(JsonObject m)
    {
        // A dial that is part of the people (or of another plugin's dials that opened up).
        if (Lend.Take(m)) return;
        var ev = m["event"]?.GetValue<string>();
        var id = m["context"]?.GetValue<string>();
        var action = m["action"]?.GetValue<string>();
        var payload = m["payload"] as JsonObject;

        if (ev == "deviceDidConnect" && (string?)m["device"] is { } device)
        {
            if ((int?)m["deviceInfo"]?["type"] == PlusXl) SixDials.Add(device); else SixDials.Remove(device);
            return;
        }
        if (ev == "willAppear" && id != null && action != null)
        {
            var c = new Ctx
            {
                Id = id, Action = action, Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new(),
                Encoder = payload?["controller"]?.GetValue<string>() == "Encoder",
                Device = (string?)m["device"] ?? "", Column = (int?)payload?["coordinates"]?["column"] ?? 0, Row = GameVolume.Block.Where(m).Row,
            };
            Contexts[id] = c;
            await KeepDialId(c);
            await Render(c);
            BlocksChanged(c);
            SoundsChanged(c);
            return;
        }
        if (ev == "willDisappear" && id != null) { if (Contexts.Remove(id, out var gone)) { DropTap(gone); BlocksChanged(gone); SoundsChanged(gone); } return; }
        if (id == null || !Contexts.TryGetValue(id, out var ctx)) return;

        switch (ev)
        {
            case "didReceiveSettings":
                ctx.Settings = payload?["settings"]?.DeepClone() as JsonObject ?? new();
                await KeepDialId(ctx);
                ctx.KeyHash = null;
                await Render(ctx);
                BlocksChanged(ctx);
                break;
            case "dialRotate":
                bool pressed = payload?["pressed"]?.GetValue<bool>() ?? false;
                if (pressed) { ctx.RotatedWhilePressed = true; ctx.HoldTimer?.Cancel(); ctx.HoldTimer = null; }
                await Rotate(ctx, payload!["ticks"]!.GetValue<int>(), pressed);
                break;
            case "keyDown" when IsSound(ctx): await PressSound(ctx); break;
            case "keyUp" when IsSound(ctx): await ReleaseSound(ctx); break;
            case "dialDown" or "keyDown":
                OnDown(ctx);
                break;
            case "dialUp" or "keyUp":
                await OnUp(ctx);
                break;
            case "stackCancel":
                // In a Hold Dial Stack: this press became the hold that goes to the next dial.
                ctx.HoldTimer?.Cancel(); ctx.HoldTimer = null;
                ctx.ClickTimer?.Cancel(); ctx.ClickTimer = null; ctx.Clicks = 0;
                break;
            case "touchTap" when Closed(ctx):
                OpenDiscord(ctx);
                break;
            case "touchTap":
                // The screen has its own gestures, or ("dial") does what pressing the dial does.
                if (payload?["hold"]?.GetValue<bool>() == true)
                {
                    DropTap(ctx);
                    await Perform(ctx, Act(ctx, "touchHoldAction") is var th && th != "dial" ? th : Act(ctx, "holdAction"));
                }
                else if (payload?["tapPos"] is JsonArray pos && pos.Count == 2
                    && (await PickTap(ctx, pos[1]!.GetValue<int>())
                        || await LobbyTap(ctx, pos[0]!.GetValue<int>(), pos[1]!.GetValue<int>())
                        || await TapPerson(ctx, pos[0]!.GetValue<int>(), pos[1]!.GetValue<int>()))) { }
                else await OnTap(ctx);
                break;
            case "propertyInspectorDidAppear":
                await SendPi(ctx, refreshLists: true);
                break;
            case "sendToPlugin":
                await OnPi(ctx, payload ?? new());
                break;
        }
    }

    /// <summary>A dial gets its own id in its settings, so "Same look on this page / profile" can find where it is; and it
    /// takes a look given with "Same look on" by any of your plugins that it has not taken yet. Names that were saved garbled
    /// are repaired, on keys too.</summary>
    private static async Task KeepDialId(Ctx c)
    {
        bool fresh = c.Settings.Count == 0, changed = NameRepair.Settings(c.Settings);
        if (c.Encoder)
        {
            // Only a new dial gets the default gestures; dials from before keep what they do.
            if (fresh) SetNewDialControls(c.Settings);
            changed |= DialSize.EnsureId(c.Settings);
            changed |= TakeSharedLook(c);
        }
        if (changed)
            await Send(new JsonObject { ["event"] = "setSettings", ["context"] = c.Id, ["payload"] = c.Settings.DeepClone() });
    }

    /// <summary>The shared look in Discord's own settings: the color ring ("app" is Discord's color). Discord has no
    /// Picture/Player style, glow or accents, so those are left to the other plugins. True when the settings changed.</summary>
    private static bool TakeSharedLook(Ctx c)
    {
        var look = DialSize.TakeLook(c.Settings);
        if (look == null) return false;
        if (DialSize.Text(look, "ring") is { } ring && (ring is "app" or "off" || System.Text.RegularExpressions.Regex.IsMatch(ring, "^#[0-9A-Fa-f]{6}$")))
            c.Settings["ring"] = ring.ToUpperInvariant() is var u && u.StartsWith('#') ? u : ring;
        c.Sent.Clear();
        return true;
    }

    internal static string Str(Ctx c, string key, string fallback) =>
        c.Settings[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;

    // ---------- gestures: click, double-click, triple-click and hold; the touch strip and keys behave the same ----------

    private static void Schedule(Ctx c, CancellationTokenSource cts, int ms, Func<Task> action) =>
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(ms, cts.Token); } catch (OperationCanceledException) { return; }
            await Locked(() => cts.IsCancellationRequested || !Contexts.ContainsKey(c.Id) ? Task.CompletedTask : action());
        });

    private static void OnDown(Ctx c)
    {
        c.RotatedWhilePressed = false;
        c.HoldFired = false;
        c.HoldTimer?.Cancel();
        var hold = Act(c, "holdAction");
        if (hold == "none") return;
        var cts = c.HoldTimer = new CancellationTokenSource();
        Schedule(c, cts, 1000, () =>
        {
            c.HoldTimer = null;
            c.HoldFired = true;
            return Perform(c, hold);
        });
    }

    private static async Task OnUp(Ctx c)
    {
        c.HoldTimer?.Cancel();
        c.HoldTimer = null;
        if (!c.RotatedWhilePressed && !c.HoldFired) await OnClick(c);
    }

    /// <summary>
    /// A tap beside the pictures. "Same as the dial" for both tap and double tap, or a tap like the dial without a double
    /// tap: taps count as clicks. A double tap of its own wins over the dial's double-click.
    /// </summary>
    private static Task OnTap(Ctx c)
    {
        string tap = Act(c, "tapAction"), twice = Act(c, "doubleTapAction");
        if (tap == "dial" && twice is "dial" or "none") return OnClick(c);
        if (tap == "dial") tap = Act(c, "singleAction");
        if (twice == "dial") twice = Act(c, "doubleAction");
        return c.Taps.Tap(() => Perform(c, tap), twice == "none" ? null : () => Perform(c, twice), Locked);
    }

    /// <summary>A long touch, or the dial went away: a tap that still waits for a second one does nothing.</summary>
    private static void DropTap(Ctx c)
    {
        c.Taps.Cancel();
        c.TapTimer?.Cancel(); c.TapTimer = null; c.LastTapId = null;
    }

    private static async Task OnClick(Ctx c)
    {
        var actions = new[] { Act(c, "singleAction"), Act(c, "doubleAction"), c.Encoder ? Act(c, "tripleAction") : "none" };
        int most = actions[2] != "none" ? 3 : actions[1] != "none" ? 2 : 1;
        c.ClickTimer?.Cancel();
        c.ClickTimer = null;
        c.Clicks = Math.Min(c.Clicks + 1, most);
        if (c.Clicks >= most)
        {
            // Nothing more can follow: act now instead of waiting.
            var n = c.Clicks;
            c.Clicks = 0;
            await Perform(c, actions[n - 1]);
            return;
        }
        var cts = c.ClickTimer = new CancellationTokenSource();
        Schedule(c, cts, 300, () =>
        {
            c.ClickTimer = null;
            var n = c.Clicks;
            c.Clicks = 0;
            return Perform(c, actions[n - 1]);
        });
    }

    private static async Task ShowOverlay(Ctx c, string text)
    {
        c.Overlay = text;
        c.OverlayUntil = DateTime.UtcNow.AddMilliseconds(1500);
        await Render(c);
        _ = Task.Delay(1600).ContinueWith(_ => Locked(() =>
            Contexts.ContainsKey(c.Id) && DateTime.UtcNow >= c.OverlayUntil ? Render(c) : Task.CompletedTask));
    }

    private static Task Alert(Ctx c) => Send(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });
    private static Task Ok(Ctx _) => Task.CompletedTask; // no check mark of Stream Deck: the key shows it itself

    // ---------- one block ----------

    private static int _blockSeq;

    private static GameVolume.BlockPlace PlaceOf(Ctx c) => GameVolume.Block.Find(c.Cell, Contexts.Values.Select(k => k.Cell));

    /// <summary>A key came or went: the keys beside it may be drawn differently. Once, when all keys of a page are there.</summary>
    private static void BlocksChanged(Ctx c)
    {
        if (!GameVolume.Block.Wants(c.Settings)) return;
        int seq = ++_blockSeq;
        _ = Task.Delay(60).ContinueWith(_ => Locked(async () => { if (seq == _blockSeq) await RenderAll(); }));
    }

    private static async Task RenderAll()
    {
        foreach (var c in Contexts.Values.ToList()) await Render(c);
        RenderPeople();
    }

    private static Task Render(Ctx c) => !Contexts.ContainsKey(c.Id) ? Task.CompletedTask : c.Encoder ? RenderDial(c) : RenderKey(c);
}
