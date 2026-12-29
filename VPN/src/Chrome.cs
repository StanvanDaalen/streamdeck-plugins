using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VpnControl;

/// <summary>What the extension says: whether Chrome goes through the VPN now, to where, if it can, and its version ("" for the first one).</summary>
/// <param name="Direct">The sites without VPN; null for an extension from before 2.2, which cannot change them for a key.</param>
internal sealed record ChromeState(bool On, string Country, bool Blocked, string Version, IReadOnlyList<string>? Direct = null)
{
    public bool Skips(string host) => Direct?.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal)) == true;
}

/// <summary>
/// The extension in chrome-extension\, which connects here on this PC only, once for every Chrome profile it is loaded in.
/// </summary>
internal static class Chrome
{
    private static readonly int Port = Store.TestPort ?? 38622; // the same number as in chrome-extension\background.js
    /// <summary>Follows from "key" in the extension's manifest. Only this extension may connect: any web page can try.</summary>
    private const string ExtensionId = "hclmhdbkaoamalmbmedliagmhecemnpb";

    public static readonly string Folder = Store.Testing ? Path.Combine(Store.Dir, "extension") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stream Deck VPN");

    /// <summary>Version 1.0 has to be reloaded by hand once; later ones are renewed when Chrome starts (see Sync).</summary>
    public static bool Old => State is { Version: "" };

    private sealed class Link(WebSocket ws)
    {
        public ChromeState? State;
        /// <summary>The menu in Chrome is open, and what it was last told.</summary>
        public bool Watching;
        public string? Told;
        private readonly Dictionary<int, TaskCompletionSource<string?>> _waiting = new();
        private readonly SemaphoreSlim _one = new(1, 1);
        private int _n;

        /// <summary>Null when it worked, otherwise what went wrong.</summary>
        public async Task<string?> Ask(JsonObject m)
        {
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            int n = Interlocked.Increment(ref _n);
            m["n"] = n;
            lock (_waiting) _waiting[n] = done;
            try
            {
                await Send(m.ToJsonString());
                return await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
            }
            catch (Exception e) when (e is TimeoutException or WebSocketException or ObjectDisposedException or InvalidOperationException) { return "No answer"; }
            finally { lock (_waiting) _waiting.Remove(n); }
        }

        private async Task Send(string text)
        {
            await _one.WaitAsync();
            try { await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None); }
            finally { _one.Release(); }
        }

        /// <summary>For the menu; nothing waits for an answer.</summary>
        public async Task Show(JsonObject m)
        {
            try { await Send(m.ToJsonString()); }
            catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException) { } // Chrome was closed
        }

        public void Answer(int n, string? error) { lock (_waiting) if (_waiting.TryGetValue(n, out var t)) t.TrySetResult(error); }
        public void Gone() { lock (_waiting) foreach (var t in _waiting.Values) t.TrySetResult("Chrome closed"); }
    }

    private static readonly List<Link> Links = new();
    public static event Action? Changed;
    /// <summary>"VPN off" was pressed in the extension.</summary>
    public static event Action? SwitchedOff;
    /// <summary>A question or a click in the menu, and the way to answer it.</summary>
    public static event Action<JsonObject, Func<JsonObject, Task>>? Asked;

    public static bool Watched { get { lock (Links) return Links.Any(l => l.Watching); } }

    /// <summary>The state for the menus that are open, when it changed.</summary>
    public static void Show(JsonObject state)
    {
        var text = state.ToJsonString();
        List<Link> links;
        lock (Links) links = Links.Where(l => l.Watching && l.Told != text).ToList();
        foreach (var l in links) { l.Told = text; _ = l.Show(new JsonObject { ["show"] = state.DeepClone() }); }
    }

    /// <summary>Null while no Chrome with the extension is open. With several profiles: the one that is on.</summary>
    public static ChromeState? State
    {
        get { lock (Links) return Links.Select(l => l.State).Where(s => s != null).OrderByDescending(s => s!.On).ThenBy(s => s!.Blocked).FirstOrDefault(); }
    }

    /// <summary>To every profile that can use it. Null when one of them did it, otherwise what went wrong.</summary>
    public static async Task<string?> Tell(Func<JsonObject> message)
    {
        List<Link> links;
        lock (Links) links = Links.Where(l => l.State != null).ToList();
        if (links.Count == 0) return "No extension";
        var answers = await Task.WhenAll(links.Select(l => l.Ask(message())));
        return answers.Contains(null) ? null : answers[0];
    }

    /// <summary>Starts Chrome when it is closed and waits for the extension.</summary>
    public static async Task<bool> Ready()
    {
        if (State != null) return true;
        if (Process.GetProcessesByName("chrome").Length == 0)
        {
            try { Process.Start(new ProcessStartInfo("chrome.exe") { UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }); }
            catch (Exception e) { Store.Log("start chrome: " + e.Message); return false; }
        }
        // The extension looks for the plugin every 5 seconds, or every 30 when Chrome put it to sleep.
        for (int i = 0; i < 60 && State == null; i++) await Task.Delay(250);
        return State != null;
    }

    public static async Task Serve()
    {
        bool told = false;
        while (true)
        {
            var server = new TcpListener(IPAddress.Loopback, Port) { ExclusiveAddressUse = true };
            try
            {
                server.Start();
                while (true) _ = Handle(await server.AcceptTcpClientAsync());
            }
            catch (Exception e) { if (!told) Store.Log("chrome: " + e.Message); told = true; }
            finally { server.Stop(); }
            await Task.Delay(3000);
        }
    }

    private static async Task Handle(TcpClient client)
    {
        Link? link = null;
        try
        {
            using var closing = client;
            client.NoDelay = true;
            var stream = client.GetStream();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var head = new StringBuilder();
            var one = new byte[1];
            while (!(head.Length > 3 && head[^1] == '\n' && head[^3] == '\n') && head.Length < 8192)
            {
                if (await stream.ReadAsync(one, limit.Token) == 0) return;
                head.Append((char)one[0]);
            }
            var text = head.ToString();
            string Header(string name) => Regex.Match(text, $@"(?im)^{name}:\s*(.*?)\s*$").Groups[1].Value;
            if (Header("Origin") != "chrome-extension://" + ExtensionId || Header("Sec-WebSocket-Key") is not { Length: > 0 } key)
            {
                await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                return;
            }
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"));
            using var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(30) });
            link = new Link(ws);
            lock (Links) Links.Add(link);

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
                if (JsonNode.Parse(buffer.AsSpan(0, length)) is not JsonObject m) continue;
                if (m["status"] is JsonObject s)
                {
                    link.State = new ChromeState((bool)s["on"]!, (string)s["country"]!, (bool)s["blocked"]!, (string?)s["version"] ?? "",
                        (s["direct"] as JsonArray)?.Select(x => x is JsonValue v && v.TryGetValue<string>(out var d) ? d : "").Where(d => d.Length > 0).ToList());
                    Changed?.Invoke();
                }
                else if (m["off"] != null) SwitchedOff?.Invoke();
                else if (m["ask"] is JsonObject ask)
                {
                    if ((string?)ask["cmd"] is "open" or "close") (link.Watching, link.Told) = ((string?)ask["cmd"] == "open", null);
                    Asked?.Invoke(ask, link.Show);
                }
                else if (m["n"] is { } n) link.Answer((int)n, (bool)m["ok"]! ? null : (string?)m["error"] ?? "Failed");
            }
        }
        catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException or JsonException) { } // Chrome was closed
        catch (Exception e) { Store.Log("chrome: " + e); }
        finally
        {
            if (link != null) { lock (Links) Links.Remove(link); link.Gone(); Changed?.Invoke(); }
        }
    }

    /// <summary>The version in the folder that Chrome uses.</summary>
    public static string? FolderVersion()
    {
        try { return (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "manifest.json")))?["version"]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Copies the extension to its own folder, which stays when the plugin is updated. Chrome takes a new version when it
    /// starts. The extension is not told to reload: Chrome lets the extension that was installed or reloaded last control
    /// the connection, so after a reload the NordVPN extension would say "Incompatible extension found" again. Chrome keeps
    /// running the old code as long as the background file has the same name, so that name carries the version here.
    /// </summary>
    public static void Sync()
    {
        try
        {
            var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "chrome-extension"));
            if (!Directory.Exists(source)) return;
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(source, "manifest.json")))!;
            var background = $"background-{(string)manifest["version"]!}.js";
            manifest["background"]!["service_worker"] = background;
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(source, file);
                if (name != "manifest.json") Put(name == "background.js" ? background : name, File.ReadAllBytes(file));
            }
            // Last, so that it never names a file that is not there yet.
            Put("manifest.json", Encoding.UTF8.GetBytes(manifest.ToJsonString(new() { WriteIndented = true })));
            foreach (var old in Directory.GetFiles(Folder, "background*.js")) if (Path.GetFileName(old) != background) File.Delete(old);
        }
        catch (Exception e) { Store.Log("extension: " + e.Message); }
    }

    private static void Put(string name, byte[] content)
    {
        var target = Path.Combine(Folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (!File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(content)) File.WriteAllBytes(target, content);
    }
}
