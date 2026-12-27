using System.Collections.Concurrent;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>A video open in a browser tab, as its page tells it.</summary>
internal sealed class BrowserVideo
{
    public required string Key, App;
    /// <summary>The browser tab it is in (the key is "tab:frame").</summary>
    public string Tab => Key.Split(':')[0];
    public string Host = "", Title = "", Artist = "", Album = "", Art = "", Page = "";
    /// <summary>The address of the tab, for Continue Watching.</summary>
    public string Url = "";
    public bool Playing, Muted, Live, CanSeek;
    /// <summary>The site counts the episode, not the whole file as Windows does (Paramount+ has half a minute in front).</summary>
    public bool OwnTime;
    public double Position, Duration, Rate;
    public DateTime PositionAt;
    /// <summary>When you last started or clicked it, and when it last played (Unix time in ms; 0 = never).</summary>
    public double Used, Stopped;
    public StreamingService? Service;

    /// <summary>Windows' title is this video's.</summary>
    public bool Is(string? title) => title != null && Plain(title) is { Length: > 0 } t && (t == Plain(Title) || t == Plain(Page));
    private static string Plain(string s) => StreamingServices.WithoutCount(string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).ToLowerInvariant();
}

/// <summary>
/// The videos open in the browser's tabs. The Chrome extension (chrome-extension\videos.js, background.js) connects here,
/// on this PC only. Chrome gives Windows just one of them, not always the one that plays.
/// </summary>
internal sealed class BrowserVideos
{
    private const int Port = 38619; // the same number as in chrome-extension\background.js (28196 is Stream Deck itself)

    private sealed class Connection(WebSocket ws, string app)
    {
        public string App => app;
        public volatile bool Closed;
        private readonly SemaphoreSlim _one = new(1, 1);

        public async Task Send(JsonObject m)
        {
            await _one.WaitAsync();
            try { if (ws.State == WebSocketState.Open) await ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None); }
            catch { } // the browser was closed
            finally { _one.Release(); }
        }
    }

    private readonly List<(Connection From, BrowserVideo Video)> _videos = new();
    /// <summary>Per browser the video its dial is for, since when (or the last press on the dial), and when it was last there.</summary>
    private readonly Dictionary<string, (BrowserVideo Video, DateTime Since, DateTime Seen)> _shown = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What Windows says plays while no page told about it, and since when.</summary>
    private readonly Dictionary<string, (string Title, DateTime Since)> _unknown = new(StringComparer.OrdinalIgnoreCase);

    // ---------- which one the dial is for ----------

    /// <summary>
    /// The dial stays with its video, also while that is paused and another one plays on, until you start or click another
    /// one that plays. Without a video yet: the one that plays (of several the one you started or clicked last), else the
    /// one that played last. Muted videos are left out.
    /// </summary>
    public BrowserVideo? Best(string app)
    {
        var now = DateTime.UtcNow;
        lock (_videos)
        {
            var all = _videos.Where(v => v.Video.App.Equals(app, StringComparison.OrdinalIgnoreCase) && !v.Video.Muted).Select(v => v.Video).ToList();
            var newest = all.Where(v => v.Playing).MaxBy(v => v.Used);
            if (_shown.TryGetValue(app, out var shown))
            {
                // The next episode may load a new page: the video comes back in the same tab.
                var s = all.Contains(shown.Video) ? shown.Video : all.Where(v => v.Tab == shown.Video.Tab).MaxBy(v => v.Playing);
                var used = Math.Max(shown.Video.Used, (shown.Since - DateTime.UnixEpoch).TotalMilliseconds);
                if (newest == null || newest == s || newest.Used <= used)
                {
                    if (s != null) { _shown[app] = (s, shown.Since, now); return s; }
                    if (now - shown.Seen < TimeSpan.FromSeconds(15)) return shown.Video;
                }
            }
            var best = newest ?? all.Where(v => v.Stopped > 0).MaxBy(v => v.Stopped);
            if (best == null) { _shown.Remove(app); return null; }
            SettingsStore.Log($"video: {app} shows {best.Host} ({all.Count} open, {all.Count(v => v.Playing)} playing)");
            _shown[app] = (best, now, now);
            return best;
        }
    }

    /// <summary>A press on the dial counts as using this video: what you clicked before it no longer takes over.</summary>
    public void Hold(BrowserVideo v)
    {
        var now = DateTime.UtcNow;
        lock (_videos) _shown[v.App] = (v, now, now);
    }

    /// <summary>Windows reports a playing video that no page told about: a site the extension does not run on, or another
    /// browser profile. Only after a few seconds, as the title of a known video may be newer here or there.</summary>
    private bool Unknown(string app, MediaInfo windows)
    {
        lock (_videos)
        {
            if (!windows.Playing || _videos.Any(v => v.Video.App.Equals(app, StringComparison.OrdinalIgnoreCase) && v.Video.Is(windows.Title))) { _unknown.Remove(app); return false; }
            if (!_unknown.TryGetValue(app, out var u) || u.Title != windows.Title) _unknown[app] = u = (windows.Title, DateTime.UtcNow);
            return DateTime.UtcNow - u.Since > TimeSpan.FromSeconds(3);
        }
    }

    /// <summary>
    /// What to show for the browser: Windows' own information when that is about the right video, otherwise what its page
    /// told. Also the video itself; null when the extension does not know it.
    /// </summary>
    public (MediaInfo? Info, BrowserVideo? Video) Choose(string app, MediaInfo? windows)
    {
        if (Best(app) is not { } v) return (windows, null);
        if (windows != null && v.Is(windows.Title))
        {
            var info = windows with { Playing = v.Playing, Video = v, PageTitle = v.Page };
            return (v.OwnTime ? info with { Position = At(v), Duration = TimeSpan.FromSeconds(v.Duration) } : info, v);
        }
        // While this one is paused Chrome tells Windows about another video that plays: no reason to leave this one.
        // A series paused just now stays, so the Continue Watching dial can go on with it when Windows forgot it.
        bool series = KeepPaused && windows == null && v.Service is { VideoSite: false } s && WatchHistory.Counted(s)
            && DateTime.UtcNow - DateTime.UnixEpoch.AddMilliseconds(v.Stopped) < TimeSpan.FromMinutes(10);
        if (!v.Playing && !series && (windows == null || Unknown(app, windows))) return (windows, null);
        return (Info(v), v);
    }

    internal static TimeSpan At(BrowserVideo v) =>
        TimeSpan.FromSeconds(Math.Min(v.Position + (v.Playing ? (DateTime.UtcNow - v.PositionAt).TotalSeconds * v.Rate : 0), v.Duration));

    /// <summary>In the form Windows reports media, so the dial shows it the same way.</summary>
    internal static MediaInfo Info(BrowserVideo v)
    {
        var (cover, backdrop, dim) = SettingsStore.Current.EpisodeArt ? Picture(v.Art) : default;
        bool timeline = !v.Live && v.Duration > 0;
        return new MediaInfo(v.Title, v.Artist.Length > 0 ? v.Artist : v.Album, v.Playing, timeline ? At(v) : TimeSpan.Zero,
            v.Live ? TimeSpan.FromTicks(-1) : TimeSpan.FromSeconds(v.Duration), cover, backdrop, dim, !v.Live, !v.Live, v.CanSeek && timeline)
        { Album = v.Album, Video = v, PageTitle = v.Page, Guide = v.Album.StartsWith("guide:", StringComparison.Ordinal) ? v.Album[6..] : null };
    }

    public void Act(BrowserVideo v, string action) => Tell(v, action == "playpause" ? new JsonObject { ["play"] = !v.Playing } : new JsonObject { ["skip"] = action });

    /// <summary>Playing or paused, whatever it does now.</summary>
    public void Play(BrowserVideo v, bool on) => Tell(v, new JsonObject { ["play"] = on });

    /// <summary>The video with this key ("tab:frame") in this browser, or null.</summary>
    public BrowserVideo? Get(string app, string key)
    {
        lock (_videos) return _videos.Select(x => x.Video).FirstOrDefault(v => v.Key == key && v.App.Equals(app, StringComparison.OrdinalIgnoreCase));
    }

    public void Seek(BrowserVideo v, TimeSpan position) => Tell(v, new JsonObject { ["seek"] = position.TotalSeconds });

    /// <summary>So many seconds on or back from where it is; for a player that only lets its own page do that (Netflix, Disney+). Extension 1.13.0.</summary>
    public void Jump(BrowserVideo v, int seconds) => Tell(v, new JsonObject { ["jump"] = seconds });

    /// <summary>A video started, stopped, went away or became another one.</summary>
    public event Action? Changed;

    /// <summary>Every video the extension told about.</summary>
    public List<BrowserVideo> All() { lock (_videos) return _videos.Select(v => v.Video).ToList(); }

    /// <summary>The one you watch: what plays with sound, of several the one you used last; else the one that stopped last.</summary>
    public BrowserVideo? Watching()
    {
        var all = All().Where(v => !v.Muted && !v.Live).ToList();
        return all.Where(v => v.Playing).MaxBy(v => v.Used) ?? all.Where(v => v.Stopped > 0).MaxBy(v => v.Stopped);
    }

    /// <summary>A Continue Watching dial shows what plays.</summary>
    public bool KeepPaused { get; set; }

    /// <summary>The browsers with a video open that the extension told about.</summary>
    public List<string> Apps() { lock (_videos) return _videos.Select(v => v.Video.App).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }

    /// <summary>Every video that plays now.</summary>
    public List<BrowserVideo> Playing() { lock (_videos) return _videos.Select(v => v.Video).Where(v => v.Playing && !v.Live).ToList(); }

    /// <summary>The video open in this browser on this page (WatchHistory.cs), or null.</summary>
    public BrowserVideo? At(string app, string page)
    {
        lock (_videos)
            return _videos.Select(x => x.Video).FirstOrDefault(v => v.App.Equals(app, StringComparison.OrdinalIgnoreCase)
                && v.Service is { } s && WatchHistory.PlayPage(s, v.Url) == page);
    }

    private void Tell(BrowserVideo v, JsonObject m)
    {
        Connection? from;
        lock (_videos) from = _videos.FirstOrDefault(x => x.Video == v).From;
        m["key"] = v.Key;
        if (from != null) _ = from.Send(m);
    }

    // ---------- the connection ----------

    public async Task RunAsync()
    {
        int port = int.TryParse(Environment.GetEnvironmentVariable("GAMEVOLUME_STREAMS_PORT"), out var p) ? p : Port; // for a test
        bool told = false;
        while (true)
        {
            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try
            {
                listener.Start();
                while (true)
                {
                    var client = await listener.AcceptTcpClientAsync();
                    _ = Task.Run(() => Serve(client));
                }
            }
            catch (Exception e) { if (!told) SettingsStore.Log("videos: " + e.Message); told = true; }
            finally { listener.Stop(); }
            await Task.Delay(5000); // the plugin's previous run may still be closing
        }
    }

    private async Task Serve(TcpClient client)
    {
        Connection? from = null;
        try
        {
            using var _ = client;
            client.NoDelay = true;
            var net = client.GetStream();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (await Headers(net, limit.Token) is not { } headers) return;
            // Only a browser extension: a web page could also reach this address, but can't pretend to be one.
            if (!headers.GetValueOrDefault("origin", "").StartsWith("chrome-extension://", StringComparison.Ordinal)
                || !headers.TryGetValue("sec-websocket-key", out var key))
            {
                await net.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                return;
            }
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await net.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"));
            using var ws = WebSocket.CreateFromStream(net, new WebSocketCreationOptions { IsServer = true });
            var agent = headers.GetValueOrDefault("user-agent", "");
            from = new Connection(ws, agent.Contains("Edg/") ? "msedge" : agent.Contains("OPR/") ? "opera" : "chrome");
            var buffer = new byte[1 << 16];
            while (ws.State == WebSocketState.Open)
            {
                int length = 0;
                WebSocketReceiveResult r;
                do
                {
                    if (length == buffer.Length) return; // never this large
                    r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), CancellationToken.None);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    length += r.Count;
                } while (!r.EndOfMessage);
                try { if (JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, length)) is JsonObject m) Heard(from, m); }
                catch (Exception e) { SettingsStore.Log("video message: " + e.Message); }
            }
        }
        catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException or SocketException) { }
        catch (Exception e) { SettingsStore.Log("videos connection: " + e.Message); }
        finally
        {
            if (from != null)
            {
                from.Closed = true;
                await Task.Delay(5000); // the extension's worker may be back in a moment, with the same videos
                lock (_videos) _videos.RemoveAll(v => v.From == from);
            }
        }
    }

    private static async Task<Dictionary<string, string>?> Headers(NetworkStream net, CancellationToken stop)
    {
        // One byte at a time, so nothing of the first message behind it is lost.
        var bytes = new List<byte>();
        var one = new byte[1];
        while (bytes.Count < 8192)
        {
            if (await net.ReadAsync(one, stop) == 0) return null;
            bytes.Add(one[0]);
            if (one[0] == '\n' && bytes.Count > 3 && bytes[^3] == '\n') break;
        }
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n").Skip(1))
            if (line.IndexOf(':') is > 0 and var at) found[line[..at].Trim()] = line[(at + 1)..].Trim();
        return found;
    }

    // ---------- what a tab tells ----------

    private static string Text(JsonObject s, string key) => s[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t[..Math.Min(t.Length, 1000)] : "";
    private static double Number(JsonObject s, string key, double most = 1e6) => s[key] is JsonValue v && v.TryGetValue<double>(out var d) ? Math.Clamp(d, 0, most) : 0;
    private static bool Flag(JsonObject s, string key) => s[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private void Heard(Connection from, JsonObject m)
    {
        if ((string?)m["key"] is not { } key || !m.ContainsKey("stream")) return;
        BrowserVideo heard;
        lock (_videos)
        {
            // After a lost connection the same tab comes back over a new one.
            int at = _videos.FindIndex(x => x.Video.Key == key && (x.From == from || x.From.Closed && x.From.App == from.App));
            if (m["stream"] is not JsonObject s) 
            {
                if (at < 0) return;
                _videos[at].Video.Playing = false;
                _videos.RemoveAt(at);
                _ = Task.Run(() => Changed?.Invoke());
                return;
            }
            var v = at >= 0 ? _videos[at].Video : new BrowserVideo { Key = key, App = from.App };
            if (at >= 0) _videos[at] = (from, v); else _videos.Add((from, v));
            var before = (v.Playing, v.Title, v.Url);
            string host = Text(s, "host"), id = Text(s, "id");
            (v.Host, v.Title, v.Artist, v.Album, v.Page) = (host, Text(s, "title"), Text(s, "artist"), Text(s, "album"), Text(s, "page"));
            v.Art = id.Length > 0 ? $"https://i.ytimg.com/vi/{Uri.EscapeDataString(id)}/mqdefault.jpg" : Text(s, "art");
            (v.Playing, v.Muted, v.Live, v.CanSeek) = (Flag(s, "playing"), Flag(s, "muted"), Flag(s, "live"), Flag(s, "canSeek"));
            (v.Position, v.Duration, v.Rate, v.PositionAt) = (Number(s, "position"), Number(s, "duration"), Number(s, "rate"), DateTime.UtcNow);
            v.OwnTime = Flag(s, "ownTime") && v.Duration > 0;
            (v.Used, v.Stopped) = (Number(s, "used", 1e14), Number(s, "stopped", 1e14));
            v.Service = StreamingServices.ForUrl(host) ?? (host.Contains("youtube", StringComparison.Ordinal) ? StreamingServices.YouTube : null);
            v.Url = Text(s, "url");
            heard = v;
            if (before != (v.Playing, v.Title, v.Url)) _ = Task.Run(() => Changed?.Invoke());
        }
        WatchHistory.Saw(heard);
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 5_000_000 };
    private static readonly ConcurrentDictionary<string, Task<(string?, string?, string?)>> Pictures = new();

    /// <summary>The picture as cover and as backdrops; empty until it has loaded.</summary>
    internal static (string?, string?, string?) Picture(string url)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) return default;
        if (Pictures.Count > 100) Pictures.Clear();
        var task = Pictures.GetOrAdd(url, u => Task.Run(async () =>
        {
            try
            {
                using var src = new Bitmap(new MemoryStream(await Http.GetByteArrayAsync(u)));
                return MediaControl.RenderArt(src);
            }
            catch (Exception e) { SettingsStore.Log("video picture: " + e.Message); return default; }
        }));
        return task.IsCompletedSuccessfully ? task.Result : default;
    }
}
