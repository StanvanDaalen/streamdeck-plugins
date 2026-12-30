using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace VideoSnapKeys;

/// <summary>What the extension tells about the video you watch.</summary>
internal readonly record struct State(bool Video, bool Playing, double Used, bool Snap, bool Zoom, bool Pip, bool Full, bool Same)
{
    public bool On(string kind) => kind switch { "snap" => Snap, "zoom" => Zoom, "full" => Full, "video" => Snap || Full, _ => Pip };
    /// <summary>What the first press of the Video key does now: the same rule as "best" in deck.js.</summary>
    public bool Beside => Snap || !Full && !Same;
}

/// <summary>The Video Snap extension (VideoSnap\extension\deck.js) connects here, on this PC only; one connection per Chrome profile.</summary>
internal sealed class Chrome
{
    private const int Port = 38624; // the same number as in deck.js

    private sealed class Connection(WebSocket ws)
    {
        public State State;
        public IntPtr Before, Window; // the window in front before a key press, and the one with the video
        public TaskCompletionSource<string>? Done;
        private readonly SemaphoreSlim _one = new(1, 1);

        public async Task Send(JsonObject m)
        {
            await _one.WaitAsync();
            try { if (ws.State == WebSocketState.Open) await ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None); }
            catch { } // Chrome was closed
            finally { _one.Release(); }
        }
    }

    private readonly List<Connection> _all = [];
    public event Action? Changed;

    private Connection? Best() { lock (_all) return _all.Where(c => c.State.Video).OrderByDescending(c => c.State.Playing).ThenByDescending(c => c.State.Used).FirstOrDefault(); }
    public State State => Best()?.State ?? default;

    /// <summary>The press before this one is not done yet: this one does nothing.</summary>
    public const string Busy = "busy with the press before";

    /// <summary>"ok", or why nothing came of it.</summary>
    public async Task<string> Do(string kind)
    {
        Connection? c;
        // A small window that is there already is the one to close, also when another profile plays something.
        lock (_all) c = kind == "pip" ? _all.FirstOrDefault(x => x.State.Pip) : null;
        c ??= Best();
        if (c == null) return "no video";
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref c.Done, done, null) != null) return Busy;
        try
        {
            c.Before = Windows.Front;
            c.Window = IntPtr.Zero;
            await c.Send(new JsonObject { ["do"] = kind });
            var result = await done.Task.WaitAsync(TimeSpan.FromSeconds(12));
            // The small window is there to go on with something else: back to that.
            if (kind == "pip" && result == "ok" && c.Window != IntPtr.Zero && c.Before != c.Window && Windows.Front == c.Window) await Windows.Activate(c.Before);
            return result;
        }
        catch (TimeoutException) { return "no answer"; }
        finally { c.Done = null; }
    }

    private async Task Heard(Connection c, JsonObject m)
    {
        if (m["state"] is JsonObject s)
        {
            bool Is(string key) => (bool?)s[key] == true;
            c.State = new State(Is("video"), Is("playing"), (double?)s["used"] ?? 0, Is("snap"), Is("zoom"), Is("pip"), Is("full"), Is("same"));
            Changed?.Invoke();
        }
        else if ((string?)m["note"] is { } note) Log.Write(note.Length > 200 ? note[..200] : note);
        else if ((string?)m["done"] != null) c.Done?.TrySetResult((string?)m["result"] ?? "no answer");
        else if (c.Done == null) return; // only right after a press on the Stream Deck
        else if ((string?)m["front"] is { } title)
        {
            c.Window = Windows.Find(title);
            bool front = await Windows.Activate(c.Window);
            if (!front) Log.Write(c.Window == IntPtr.Zero ? "the window with the video was not found" : "the window with the video did not come to the front");
            await c.Send(new JsonObject { ["front"] = front });
        }
        else if ((bool?)m["press"] == true && c.Window != IntPtr.Zero && Windows.Front == c.Window) Windows.PressKey(); // never keys to another window
    }

    // ---------- the connection ----------

    public async Task RunAsync()
    {
        int port = int.TryParse(Environment.GetEnvironmentVariable("STAN_VIDEOSNAP_PORT"), out var p) ? p : Port; // for a test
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
            catch (Exception e) { if (!told) Log.Write("listening: " + e.Message); told = true; }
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
            from = new Connection(ws);
            lock (_all) _all.Add(from);
            var buffer = new byte[1 << 14];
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
                try { if (JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, length)) is JsonObject m) await Heard(from, m); }
                catch (Exception e) { Log.Write("message: " + e.Message); }
            }
        }
        catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException or SocketException) { }
        catch (Exception e) { Log.Write("connection: " + e.Message); }
        finally
        {
            if (from != null)
            {
                lock (_all) _all.Remove(from);
                from.Done?.TrySetResult("no answer");
                Changed?.Invoke();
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
}
