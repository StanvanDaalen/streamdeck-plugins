using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using DialStack;

namespace StanDialCover;

/// <summary>
/// Lets one plugin show something on all dials of a Stream Deck for a moment (countries, the people in a call), also on
/// the dials of the other plugins, without going to another page. Stream Deck lets a plugin draw only on its own dials,
/// so every plugin lends its dials: <see cref="CoverHost"/> is the side that lends, <see cref="Cover"/> the side that
/// borrows. They talk over a pipe per plugin that only this Windows user can open. The dials come back as soon as the
/// borrower closes the pipe, so also when it stops working. Needs DialStack\shared\StackLink.cs (JsonPipe) beside it.
/// </summary>
internal static class CoverPipe
{
    /// <summary>Followed by the UUID of the plugin; another start of the name for a test beside the installed plugins.</summary>
    public static readonly string Prefix = Environment.GetEnvironmentVariable("STAN_COVER_PIPE") is { Length: > 0 } test ? test : "StanDialCover.";
}

/// <summary>
/// Lends the dials of this plugin. To add it to a plugin:
/// make one with the plugin's own SendAsync and call <see cref="RunAsync"/> once connected to Stream Deck;
/// for every message from Stream Deck, before handling it: <c>if (_cover.Take(m)) continue;</c>;
/// for every message to Stream Deck, first in SendAsync (after the one of StackLink): <c>if (_cover.Holds(msg)) return;</c>.
/// The plugin itself does not notice anything: what it draws in the meantime is kept and shown afterwards.
/// </summary>
internal sealed class CoverHost(string plugin, Func<JsonObject, Task> send, Action<string> log)
{
    private const string Mine = "stanCover"; // marks a message of this class on its way through SendAsync

    private sealed class Dial
    {
        public string Device = "", Action = "";
        public int Column;
        public string? Layout;
        /// <summary>Everything the plugin set since its last layout.</summary>
        public JsonObject Shown = new();
        public int Version;
        public JsonPipe? By;
        /// <summary>Who got the press that is going on: it gets the release too.</summary>
        public JsonPipe? Down;
        public bool OwnDown;
    }

    private readonly Dictionary<string, Dial> _dials = new();
    private static readonly Lazy<Dictionary<string, string>> Layouts = new(ReadLayouts);

    /// <summary>An event from Stream Deck. True when it was for whoever borrowed the dial.</summary>
    public bool Take(JsonObject m)
    {
        if ((string?)m["event"] is not { } ev || (string?)m["context"] is not { } id) return false;
        var payload = m["payload"] as JsonObject;
        lock (_dials)
        {
            if (ev == "willAppear")
            {
                if ((string?)payload?["controller"] == "Encoder")
                    _dials[id] = new Dial { Device = (string?)m["device"] ?? "", Action = (string?)m["action"] ?? "", Column = (int?)payload["coordinates"]?["column"] ?? 0 };
                return false;
            }
            if (!_dials.TryGetValue(id, out var d)) return false;
            switch (ev)
            {
                case "willDisappear":
                    _dials.Remove(id);
                    d.By?.Send(new JsonObject { ["event"] = "gone", ["context"] = id });
                    return false;
                case "dialDown":
                    (d.Down, d.OwnDown) = (d.By, d.By == null);
                    break;
                case "dialUp":
                    bool own = d.OwnDown;
                    var down = d.Down;
                    (d.Down, d.OwnDown) = (null, false);
                    if (own) return false; // pressed before it was lent: the plugin has to know that it is over
                    if (down != null && down != d.By) return true; // pressed while it was lent, released after it
                    break;
                case "dialRotate" or "touchTap": break;
                default: return false;
            }
            if (d.By is not { } by) return false;
            var pass = new JsonObject { ["event"] = ev, ["context"] = id };
            foreach (var key in new[] { "ticks", "pressed", "hold", "tapPos" })
                if (payload?[key] is { } v) pass[key] = v.DeepClone();
            by.Send(pass);
            return true;
        }
    }

    /// <summary>A message to Stream Deck. True when the dial is lent, so that it must not be sent now.</summary>
    public bool Holds(JsonObject msg)
    {
        if (msg.Remove(Mine)) return false;
        if (msg["context"] is not JsonValue v || !v.TryGetValue<string>(out var id)) return false;
        lock (_dials)
        {
            if (!_dials.TryGetValue(id, out var d)) return false;
            switch ((string?)msg["event"])
            {
                case "setFeedbackLayout":
                    d.Layout = (string?)msg["payload"]?["layout"];
                    d.Shown = new();
                    d.Version++;
                    break;
                case "setFeedback":
                    if (msg["payload"] is JsonObject p) Merge(d.Shown, p);
                    d.Version++;
                    break;
                case "showAlert" or "showOk": break;
                default: return false;
            }
            return d.By != null;
        }
    }

    private static void Merge(JsonObject into, JsonObject from)
    {
        foreach (var (key, value) in from)
            if (value is JsonObject part && into[key] is JsonObject old) foreach (var (k, v) in part) old[k] = v?.DeepClone();
            else into[key] = value?.DeepClone();
    }

    public async Task RunAsync()
    {
        while (true)
        {
            try
            {
                var pipe = new NamedPipeServerStream(CoverPipe.Prefix + plugin, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.WaitForConnectionAsync(); }
                catch { pipe.Dispose(); throw; }
                _ = Lend(new JsonPipe(pipe));
            }
            catch (Exception e)
            {
                log("dial cover: " + e.Message);
                await Task.Delay(1000);
            }
        }
    }

    private async Task Lend(JsonPipe pipe)
    {
        try { await pipe.RunAsync(m => Asked(pipe, m)); }
        catch (Exception e) { log("dial cover: " + e.Message); }
        List<string> back;
        lock (_dials) back = _dials.Where(x => x.Value.By == pipe).Select(x => x.Key).ToList();
        foreach (var id in back)
            try { await GiveBack(id, pipe); }
            catch (Exception e) { log("dial cover: " + e.Message); }
    }

    private async Task Asked(JsonPipe pipe, JsonObject m)
    {
        switch ((string?)m["cmd"])
        {
            case "dials":
                var list = new JsonArray();
                lock (_dials)
                    foreach (var (id, d) in _dials.Where(x => x.Value.Device == (string?)m["device"]))
                        list.Add(new JsonObject { ["context"] = id, ["column"] = d.Column });
                pipe.Send(new JsonObject { ["event"] = "dials", ["dials"] = list });
                break;
            case "cover":
                foreach (var id in (m["contexts"] as JsonArray ?? []).Select(x => (string?)x ?? ""))
                {
                    lock (_dials)
                    {
                        if (!_dials.TryGetValue(id, out var d)) { pipe.Send(new JsonObject { ["event"] = "gone", ["context"] = id }); continue; }
                        if (d.By != null && d.By != pipe) d.By.Send(new JsonObject { ["event"] = "gone", ["context"] = id }); // the newest goes first
                        d.By = pipe;
                    }
                    await Tell("setFeedbackLayout", id, new JsonObject { ["layout"] = "$A0" }, true); // Stream Deck's own: one picture over the whole dial
                }
                break;
            case "show" when (string?)m["context"] is { } id:
                lock (_dials) if (!_dials.TryGetValue(id, out var d) || d.By != pipe) break;
                await Tell("setFeedback", id, new JsonObject { ["title"] = "", ["full-canvas"] = (string?)m["image"] }, true);
                break;
        }
    }

    private async Task GiveBack(string id, JsonPipe pipe)
    {
        for (int i = 0; ; i++)
        {
            string? layout;
            JsonObject shown;
            int version;
            lock (_dials)
            {
                if (!_dials.TryGetValue(id, out var d) || d.By != pipe) return;
                layout = d.Layout ?? Layouts.Value.GetValueOrDefault(d.Action);
                (shown, version) = ((JsonObject)d.Shown.DeepClone(), d.Version);
            }
            await Tell("setFeedbackLayout", id, new JsonObject { ["layout"] = layout ?? "$X1" });
            if (shown.Count > 0) await Tell("setFeedback", id, shown);
            lock (_dials)
            {
                if (!_dials.TryGetValue(id, out var d) || d.By != pipe) return;
                if (d.Version != version && i < 5) continue; // the plugin drew something new in the meantime
                d.By = null;
                return;
            }
        }
    }

    /// <param name="lent">Drawn by the borrower: the plugin must not remember it as its own picture (Block.Inks).</param>
    private Task Tell(string ev, string id, JsonObject payload, bool lent = false)
    {
        var msg = new JsonObject { ["event"] = ev, ["context"] = id, ["payload"] = payload, [Mine] = true };
        if (lent) msg["again"] = true;
        return send(msg);
    }

    /// <summary>The layout each dial starts with, from the manifest: a plugin that keeps that one never names it.</summary>
    private static Dictionary<string, string> ReadLayouts()
    {
        var found = new Dictionary<string, string>();
        foreach (var dir in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "..") })
            try
            {
                var file = Path.Combine(dir, "manifest.json");
                if (!File.Exists(file)) continue;
                foreach (var a in JsonNode.Parse(File.ReadAllText(file))?["Actions"] as JsonArray ?? [])
                    if ((string?)a?["UUID"] is { } uuid && (string?)a["Encoder"]?["layout"] is { } layout) found[uuid] = layout;
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        return found;
    }
}

/// <summary>Borrows dials: <see cref="Open"/>, then <see cref="Start"/> with the ones to use, <see cref="Show"/>, and Dispose to give them back.</summary>
internal sealed class Cover : IDisposable
{
    public sealed record Dial(string Context, int Column);

    private sealed class Lender(NamedPipeClientStream stream)
    {
        public readonly NamedPipeClientStream Stream = stream;
        public readonly JsonPipe Pipe = new(stream);
        public readonly TaskCompletionSource<List<Dial>> Dials = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly List<Lender> _lenders = new();
    private readonly ConcurrentDictionary<string, (Lender From, string? Shown)> _used = new();
    private volatile bool _closed;
    private long _last;

    /// <summary>All dials on the device that can be borrowed, from left to right.</summary>
    public IReadOnlyList<Dial> Dials { get; private set; } = [];

    /// <summary>dialRotate (ticks, pressed), dialDown, dialUp or touchTap (hold, tapPos) on a borrowed dial, or "gone": its page is no longer shown, or another plugin borrowed it. "idle" (with an empty context): see <see cref="Idle"/>.</summary>
    public event Func<string, JsonObject, Task>? Event;

    /// <summary>
    /// Given to <see cref="Open"/>: after this long without turning, pressing or touching, <see cref="Event"/> gets "idle",
    /// every second until something happens. Dispose then to give the dials back, or leave it when they have to stay.
    /// </summary>
    public TimeSpan? Idle { get; private init; }

    private async Task WatchIdle(TimeSpan idle)
    {
        while (!_closed)
        {
            var left = idle - TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _last));
            if (left <= TimeSpan.Zero && Event is { } tell) await tell("", new JsonObject { ["event"] = "idle", ["context"] = "" });
            await Task.Delay(left > TimeSpan.Zero ? left : TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>Asks every plugin that lends its dials which ones it has on this device.</summary>
    public static async Task<Cover> Open(string device, Action<string> log, TimeSpan? idle = null)
    {
        var cover = new Cover { Idle = idle };
        string[] pipes = [];
        try { pipes = Directory.GetFiles(@"\\.\pipe\").Select(x => x[(x.LastIndexOf('\\') + 1)..]).Where(x => x.StartsWith(CoverPipe.Prefix, StringComparison.Ordinal)).Distinct().ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { log("dial cover: " + e.Message); }
        var found = await Task.WhenAll(pipes.Select(async name =>
        {
            var stream = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await stream.ConnectAsync(300);
                var lender = new Lender(stream);
                _ = cover.Listen(lender, log);
                lender.Pipe.Send(new JsonObject { ["cmd"] = "dials", ["device"] = device });
                return (Lender: lender, Dials: await lender.Dials.Task.WaitAsync(TimeSpan.FromMilliseconds(500)));
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
            {
                log($"dial cover: {name}: {e.Message}");
                stream.Dispose();
                return (Lender: null!, Dials: []);
            }
        }));
        foreach (var (lender, dials) in found)
        {
            if (lender == null) continue;
            cover._lenders.Add(lender);
            foreach (var d in dials) cover._used[d.Context] = (lender, null);
        }
        cover.Dials = found.SelectMany(x => x.Dials).OrderBy(x => x.Column).ToList();
        return cover;
    }

    private async Task Listen(Lender from, Action<string> log)
    {
        try
        {
            await from.Pipe.RunAsync(async m =>
            {
                if ((string?)m["event"] == "dials")
                    from.Dials.TrySetResult((m["dials"] as JsonArray ?? []).Select(x => new Dial((string)x!["context"]!, (int)x["column"]!)).ToList());
                else if (!_closed && Event is { } handle && (string?)m["context"] is { } id)
                {
                    Interlocked.Exchange(ref _last, Environment.TickCount64);
                    await handle(id, m);
                }
            });
        }
        catch (Exception e) { log("dial cover: " + e.Message); }
        from.Dials.TrySetCanceled();
        // The other plugin stopped: its dials are gone.
        if (!_closed && Event is { } tell)
            foreach (var id in _used.Where(x => x.Value.From == from).Select(x => x.Key).ToList()) await tell(id, new JsonObject { ["event"] = "gone", ["context"] = id });
    }

    /// <summary>From now on these dials are ours; the others stay as they are.</summary>
    public void Start(IEnumerable<Dial> dials)
    {
        Interlocked.Exchange(ref _last, Environment.TickCount64);
        if (Idle is { } idle) _ = WatchIdle(idle);
        foreach (var group in dials.GroupBy(d => _used[d.Context].From))
            group.Key.Pipe.Send(new JsonObject { ["cmd"] = "cover", ["contexts"] = new JsonArray(group.Select(d => (JsonNode)d.Context).ToArray()) });
    }

    /// <summary>A picture (data URL) of 200x100, or twice that. Not sent again when it is the same.</summary>
    public void Show(string context, string image)
    {
        if (_closed || !_used.TryGetValue(context, out var d) || d.Shown == image) return;
        _used[context] = (d.From, image);
        d.From.Pipe.Send(new JsonObject { ["cmd"] = "show", ["context"] = context, ["image"] = image });
    }

    public void Dispose()
    {
        _closed = true;
        foreach (var x in _lenders) x.Stream.Dispose();
    }
}
