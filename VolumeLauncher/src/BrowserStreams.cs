using System.Collections.Concurrent;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Every video that is open in the browser, each with its own volume and mute. The Chrome extension
/// (chrome-extension\streams.js, background.js) connects here, on this PC only, and tells what each tab plays.
/// </summary>
internal sealed class BrowserStreams : IStreamSource
{
    public const int Port = 38619; // the same number as in chrome-extension\background.js (28196 is Stream Deck itself)

    private sealed class Video
    {
        public required string Key;
        public required Connection From;
        public required StreamItem Item;
        public DateTime SeenAt, PausedAt = DateTime.MaxValue, SetAt = DateTime.MinValue;
        public string About = "";
        /// <summary>What the page said last; true once the dial was left alone for a moment.</summary>
        public (int Volume, bool Muted, bool Playing) Told;
        public bool Waiting;
        public Func<string?> Cover = () => null, Badge = () => null;
        public string Title = "", Artist = "", Album = "", Art = "";
        public double Position, Duration, Rate;
        public DateTime PositionAt;
        public bool CanSeek;
    }

    private sealed class Connection(WebSocket ws, string app)
    {
        public string App => app;
        private readonly SemaphoreSlim _one = new(1, 1);
        public volatile bool Closed;

        public async Task Send(JsonObject m)
        {
            await _one.WaitAsync();
            try { if (ws.State == WebSocketState.Open) await ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None); }
            catch { } // the browser was closed
            finally { _one.Release(); }
        }
    }

    // A video paused longer than this is a forgotten tab, and one not heard of this long is gone (a browser lets a
    // silent tab in the background speak only once a minute).
    private static readonly TimeSpan PausedFor = TimeSpan.FromMinutes(10), SilentFor = TimeSpan.FromSeconds(150);

    private readonly List<Video> _videos = new();
    private readonly int _port;

    public event Action Changed = () => { };
    /// <summary>The extension with this part has connected since the plugin started.</summary>
    public bool Seen { get; private set; }

    public BrowserStreams(int port = Port) => _port = port;

    public IReadOnlyList<StreamItem> Items
    {
        get
        {
            var now = DateTime.UtcNow;
            lock (_videos)
            {
                _videos.RemoveAll(v => now - v.SeenAt > SilentFor);
                var list = _videos.Where(v => v.Item.Playing || now - v.PausedAt < PausedFor).ToList();
                foreach (var v in list) (v.Item.Cover, v.Item.Badge) = (v.Cover(), v.Badge()); // these load in the background
                return list.Select(v => v.Item).ToList();
            }
        }
    }

    public void Set(StreamItem item, int? volume = null, bool? muted = null)
    {
        var m = new JsonObject();
        if (volume is { } v) { item.Volume = v; m["volume"] = v; }
        if (muted is { } q) { item.Muted = q; m["muted"] = q; }
        Tell(item, m);
    }

    public void Play(StreamItem item, bool on)
    {
        item.Playing = on;
        Tell(item, new JsonObject { ["play"] = on });
    }

    public void ToLive(StreamItem item)
    {
        item.Playing = true;
        Tell(item, new JsonObject { ["live"] = true });
    }

    public void Seek(StreamItem item, TimeSpan position) => Tell(item, new JsonObject { ["seek"] = position.TotalSeconds });

    public void Skip(StreamItem item, string way) => Tell(item, new JsonObject { ["skip"] = way });

    private TaskCompletionSource<string?>? _shown;

    public async Task<string?> Show(StreamItem item)
    {
        var shown = _shown = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Tell(item, new JsonObject { ["show"] = true });
        return await Task.WhenAny(shown.Task, Task.Delay(3000)) == shown.Task ? shown.Task.Result : null;
    }

    private void Tell(StreamItem item, JsonObject m)
    {
        Video? v;
        lock (_videos)
        {
            v = _videos.FirstOrDefault(x => x.Item == item);
            if (v == null) return;
            v.SetAt = DateTime.UtcNow;
            if (!item.Playing && v.PausedAt == DateTime.MaxValue) v.PausedAt = v.SetAt;
        }
        m["key"] = v.Key;
        _ = v.From.Send(m);
    }

    // ---------- the connection ----------

    public async Task RunAsync()
    {
        bool told = false;
        while (true)
        {
            var listener = new TcpListener(IPAddress.Loopback, _port) { ExclusiveAddressUse = true };
            try
            {
                listener.Start();
                while (true)
                {
                    var client = await listener.AcceptTcpClientAsync();
                    _ = Task.Run(() => Serve(client));
                }
            }
            catch (Exception e) { if (!told) SettingsStore.Log("streams: " + e.Message); told = true; }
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
            Seen = true;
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
                catch (Exception e) { SettingsStore.Log("stream message: " + e.Message); }
            }
        }
        catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException or SocketException) { }
        catch (Exception e) { SettingsStore.Log("streams connection: " + e.Message); }
        finally
        {
            if (from != null)
            {
                from.Closed = true;
                // The extension's worker may be back in a moment, with the same videos.
                await Task.Delay(5000);
                int gone;
                lock (_videos) gone = _videos.RemoveAll(v => v.From == from);
                if (gone > 0) Changed();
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

    private void Heard(Connection from, JsonObject m)
    {
        if ((string?)m["key"] is not { } key) return;
        if (m["shown"] is JsonValue title) { _shown?.TrySetResult(title.ToString()); return; }
        var now = DateTime.UtcNow;
        lock (_videos)
        {
            // After a lost connection the same tab comes back over a new one.
            var v = _videos.FirstOrDefault(x => x.Key == key && x.From == from) ?? _videos.FirstOrDefault(x => x.Key == key && x.From.Closed);
            if (m["stream"] is not JsonObject s)
            {
                if (m.ContainsKey("stream") && v != null) _videos.Remove(v);
                else return;
            }
            else
            {
                if (v == null) _videos.Add(v = new Video { Key = key, From = from, Item = new StreamItem { Id = Guid.NewGuid().ToString("N") } });
                v.From = from;
                v.SeenAt = now;
                Take(v, s);
            }
        }
        Changed();
    }

    private static string Text(JsonObject s, string key) => s[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t[..Math.Min(t.Length, 1000)] : "";
    private static double Number(JsonObject s, string key) => s[key] is JsonValue v && v.TryGetValue<double>(out var d) ? Math.Clamp(d, 0, 1e6) : 0;
    private static bool Flag(JsonObject s, string key) => s[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>Takes over what the page said. Right after a turn or press that may still be the old state, so then it waits.</summary>
    private void Settle(Video v)
    {
        var now = DateTime.UtcNow;
        var left = v.SetAt + TimeSpan.FromMilliseconds(700) - now;
        if (left > TimeSpan.Zero)
        {
            if (v.Waiting) return;
            v.Waiting = true;
            _ = Task.Delay(left + TimeSpan.FromMilliseconds(20)).ContinueWith(_ =>
            {
                lock (_videos) { v.Waiting = false; Settle(v); }
                Changed();
            });
            return;
        }
        (v.Item.Volume, v.Item.Muted, v.Item.Playing) = v.Told;
        v.PausedAt = v.Item.Playing ? DateTime.MaxValue : v.PausedAt == DateTime.MaxValue ? now : v.PausedAt;
    }

    private void Take(Video v, JsonObject s)
    {
        var item = v.Item;
        v.Told = (s["volume"] is JsonValue n && n.TryGetValue<int>(out var level) ? Math.Clamp(level, 0, 100) : 100, Flag(s, "muted"), Flag(s, "playing"));
        // Chrome refusing sound is news also right after a press.
        if (Flag(s, "blocked")) v.SetAt = DateTime.MinValue;
        item.Note = Flag(s, "blocked") ? "Click the page" : "";
        item.Live = Flag(s, "live");
        item.CanLive = Flag(s, "canLive");
        item.App = v.From.App;
        (v.Position, v.Duration, v.Rate, v.PositionAt, v.CanSeek) = (Number(s, "position"), Number(s, "duration"), Number(s, "rate"), DateTime.UtcNow, Flag(s, "canSeek"));
        item.Media = () => MediaOf(v);
        Settle(v);

        string title = Text(s, "title"), artist = Text(s, "artist"), host = Text(s, "host"), id = Text(s, "id"), art = Text(s, "art");
        var about = string.Join('\n', title, artist, host, id, art);
        if (about == v.About) return;
        v.About = about;
        var service = StreamingServices.ForUrl(host) ?? (host.Contains("youtube", StringComparison.Ordinal) ? StreamingServices.YouTube : null);
        var info = new MediaInfo(title, artist, true, TimeSpan.Zero, TimeSpan.Zero, null, null, null, false, false, false) { Album = Text(s, "album") };
        if (service != null) info = StreamingServices.Tidy(info, service);
        (v.Title, v.Artist, v.Album, v.Art) = (title, artist, Text(s, "album"), id.Length > 0 ? $"https://i.ytimg.com/vi/{Uri.EscapeDataString(id)}/mqdefault.jpg" : art);
        item.Service = service;
        item.Title = info.Title;
        item.Subtitle = info.Artist.Length > 0 ? info.Artist : service?.Name ?? host;
        item.Color = service == null ? null : StreamingServices.SeriesColor(service, info) ?? service.Color;
        bool online = SettingsStore.Current.EpisodeArt;
        v.Badge = () => service == null ? null : ServiceLogos.TryGet(service.Id, online) ?? service.Badge;
        art = v.Art;
        v.Cover = !online ? () => null
            : service is { Motorsport: true } ? () => (SettingsStore.Current.RaceFlag && info.Country is { } c ? Flags.TryGet(c)?.Cover : null) ?? Picture(art)
            : () => Picture(art) ?? (info.Artist.Length > 0 ? EpisodeArt.TryGet(info.Artist, info.Season, info.Episode, info.Title)?.Cover : null);
    }

    /// <summary>What it plays in the form Windows reports media, so the App Volume dial can show it the same way.</summary>
    private static MediaInfo MediaOf(Video v)
    {
        var item = v.Item;
        var position = v.Position + (item.Playing ? (DateTime.UtcNow - v.PositionAt).TotalSeconds * v.Rate : 0);
        var duration = item.CanLive ? TimeSpan.FromTicks(-1) : TimeSpan.FromSeconds(v.Duration);
        var (cover, backdrop, dim) = SettingsStore.Current.EpisodeArt ? PictureSet(v.Art) : default;
        bool skips = !item.Live;
        return new MediaInfo(v.Title, v.Artist.Length > 0 ? v.Artist : v.Album, item.Playing, item.CanLive ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(position, v.Duration)), duration,
            cover, backdrop, dim, skips, skips, v.CanSeek && !item.CanLive) { Album = v.Album, Service = item.Service, Stream = item };
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 5_000_000 };
    private static readonly ConcurrentDictionary<string, Task<(string?, string?, string?)>> Pictures = new();

    private static string? Picture(string url) => PictureSet(url).Item1;

    /// <summary>The picture as cover and as backdrops; empty until it has loaded.</summary>
    private static (string?, string?, string?) PictureSet(string url)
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
            catch (Exception e) { SettingsStore.Log("stream picture: " + e.Message); return default; }
        }));
        return task.IsCompletedSuccessfully ? task.Result : default;
    }
}
