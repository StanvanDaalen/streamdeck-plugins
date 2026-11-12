using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace F1;

/// <summary>A video playing in a Chrome tab, as the extension reports it.</summary>
public sealed record WebVideo(int Tab, int Frame, string Url, string Title, bool Paused, bool Muted, double Volume,
    bool Live, double? Behind, bool Fullscreen, DateTime Seen)
{
    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : "";
}

/// <summary>
/// The bridge to the "Stream Deck Racing" Chrome extension: a websocket server on 127.0.0.1 that only
/// takes connections from a Chrome extension. The extension reports the videos in its tabs and plays,
/// pauses, seeks and goes fullscreen on command. Used for the series watched in the browser.
/// </summary>
public static class Browser
{
    private static readonly object Lock = new();
    private static WebSocket? _ws;
    private static readonly Dictionary<(int, int), WebVideo> _videos = new();
    private static readonly SemaphoreSlim SendLock = new(1, 1);

    public static bool Connected { get { lock (Lock) return _ws is { State: WebSocketState.Open }; } }

    /// <summary>Starts listening (once). Failures are logged; the rest of the plugin works without it.</summary>
    public static void Start()
    {
        _ = Task.Run(async () =>
        {
            var http = new HttpListener();
            http.Prefixes.Add($"http://127.0.0.1:{Store.Current.BrowserPort}/");
            try { http.Start(); }
            catch (Exception e) { Store.Log("chrome-koppeling niet gestart: " + e.Message); return; }
            Store.Log($"chrome-koppeling luistert op poort {Store.Current.BrowserPort}");
            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = await http.GetContextAsync(); }
                catch (Exception e) { Store.Log("chrome-koppeling: " + e.Message); await Task.Delay(1000); continue; }
                _ = Task.Run(() => AcceptAsync(ctx));
            }
        });
    }

    private static async Task AcceptAsync(HttpListenerContext ctx)
    {
        // Web pages can open websockets to 127.0.0.1 too: only the extension is let in.
        var origin = ctx.Request.Headers["Origin"] ?? "";
        if (!ctx.Request.IsWebSocketRequest || !origin.StartsWith("chrome-extension://"))
        {
            ctx.Response.StatusCode = 403;
            ctx.Response.Close();
            return;
        }
        WebSocket ws;
        try { ws = (await ctx.AcceptWebSocketAsync(null)).WebSocket; }
        catch (Exception e) { Store.Log("chrome-koppeling: " + e.Message); return; }
        lock (Lock) { _ws?.Abort(); _ws = ws; _videos.Clear(); }
        Store.Log("chrome-extensie verbonden");

        var buffer = new byte[1 << 16];
        using var ms = new MemoryStream();
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buffer, CancellationToken.None);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    ms.Write(buffer, 0, r.Count);
                    if (ms.Length > 256 * 1024) throw new InvalidOperationException("bericht te groot");
                } while (!r.EndOfMessage);
                if (r.MessageType == WebSocketMessageType.Close) break;
                Receive(JsonNode.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length)) as JsonObject);
            }
        }
        catch (Exception e) { Store.Log("chrome-extensie: " + e.Message); }
        lock (Lock) { if (_ws == ws) { _ws = null; _videos.Clear(); } }
        Store.Log("chrome-extensie losgekoppeld");
    }

    private static void Receive(JsonObject? m)
    {
        if (m == null) return;
        switch ((string?)m["type"])
        {
            case "video":
                var v = new WebVideo((int?)m["tab"] ?? 0, (int?)m["frame"] ?? 0, (string?)m["url"] ?? "", (string?)m["title"] ?? "",
                    (bool?)m["paused"] ?? true, (bool?)m["muted"] ?? false, (double?)m["volume"] ?? 1,
                    (bool?)m["live"] ?? false, (double?)m["behind"], (bool?)m["fullscreen"] ?? false, DateTime.UtcNow);
                bool isNew;
                lock (Lock) { isNew = !_videos.ContainsKey((v.Tab, v.Frame)); _videos[(v.Tab, v.Frame)] = v; }
                if (isNew) Store.Log($"video in chrome: {v.Host} ({(v.Live ? "live" : "replay")}, {(v.Paused ? "pauze" : "speelt")})");
                break;
            case "gone":
                lock (Lock) _videos.Remove(((int?)m["tab"] ?? 0, (int?)m["frame"] ?? 0));
                break;
            case "tabClosed":
                lock (Lock) foreach (var k in _videos.Keys.Where(k => k.Item1 == ((int?)m["tab"] ?? -1)).ToList()) _videos.Remove(k);
                break;
        }
    }

    /// <summary>Sites per series; a video on one of these is the one the keys work on.</summary>
    private static string[] Hosts(SeriesId s) => s switch
    {
        SeriesId.MotoGP or SeriesId.Moto2 => new[] { "motogp.com" },
        SeriesId.IndyCar => new[] { "odido.nl", "ziggo", "indycar" },
        _ => Array.Empty<string>(),
    };

    /// <summary>
    /// The video the keys work on: the series' own site first, otherwise the last one that played.
    /// Videos not reported for a few seconds (tab gone, page changed) do not count.
    /// </summary>
    public static WebVideo? VideoFor(SeriesId s)
    {
        lock (Lock)
        {
            var fresh = _videos.Values.Where(v => DateTime.UtcNow - v.Seen < TimeSpan.FromSeconds(5)).ToList();
            var hosts = Hosts(s);
            return fresh.Where(v => hosts.Any(h => v.Host.Contains(h, StringComparison.OrdinalIgnoreCase)))
                       .OrderBy(v => v.Paused).ThenByDescending(v => v.Seen).FirstOrDefault()
                   ?? fresh.OrderBy(v => v.Paused).ThenByDescending(v => v.Seen).FirstOrDefault();
        }
    }

    private static async Task<bool> SendAsync(JsonObject cmd)
    {
        WebSocket? ws;
        lock (Lock) ws = _ws;
        if (ws is not { State: WebSocketState.Open }) return false;
        await SendLock.WaitAsync();
        try { await ws.SendAsync(Encoding.UTF8.GetBytes(cmd.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None); return true; }
        catch (Exception e) { Store.Log("chrome-opdracht: " + e.Message); return false; }
        finally { SendLock.Release(); }
    }

    private static Task<bool> ToVideo(WebVideo v, string cmd, JsonNode? value = null) =>
        SendAsync(new JsonObject { ["cmd"] = cmd, ["tab"] = v.Tab, ["frame"] = v.Frame, ["value"] = value });

    public static Task<bool> SetPausedAsync(WebVideo v, bool paused) => ToVideo(v, paused ? "pause" : "play");
    public static Task<bool> SetVolumeAsync(WebVideo v, double volume) => ToVideo(v, "volume", Math.Clamp(volume, 0, 1));
    public static Task<bool> SetMutedAsync(WebVideo v, bool muted) => ToVideo(v, "mute", muted);
    public static Task<bool> SeekAsync(WebVideo v, double seconds) => ToVideo(v, "seek", seconds);
    public static Task<bool> GoLiveAsync(WebVideo v) => ToVideo(v, "live");
    public static Task<bool> SetFullscreenAsync(WebVideo v, bool on) => ToVideo(v, "fullscreen", on);

    public static Task<bool> CloseTabAsync(WebVideo v) => ToVideo(v, "closeTab");

    /// <summary>Opens a page: an existing tab on that site is brought forward, otherwise a new tab is made.</summary>
    public static Task<bool> OpenAsync(string url) => SendAsync(new JsonObject { ["cmd"] = "open", ["value"] = url });
}
