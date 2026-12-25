using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SetupKey;

/// <summary>A Chrome window as the extension tells it.</summary>
internal sealed record ChromeWindow(int Id, int Left, int Top, int Width, int Height, string State, List<SavedTab> Tabs)
{
    public SavedTab? Front => Tabs.FirstOrDefault(t => t.Active);
    public bool Blank => Tabs.Count == 1 && Chrome.IsBlank(Tabs[0].Url);
}

/// <summary>
/// The tabs of Chrome's windows, through the extension in chrome-extension\. The extension connects here, on this PC only,
/// once for every Chrome profile it is loaded in.
/// </summary>
internal static class Chrome
{
    private const int Port = 38621; // the same number as in chrome-extension\background.js
    /// <summary>Follows from "key" in the extension's manifest. Only this extension may connect: any web page can try.</summary>
    private const string ExtensionId = "cljffmoomikijcahcielkklccoonpbib";

    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stream Deck Setup");
    private static readonly string UserData = Environment.GetEnvironmentVariable("STAN_SETUP_CHROME") is { Length: > 0 } test ? test : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data");

    // ---------- profiles ----------

    private static Dictionary<string, string> _profiles = new();
    private static DateTime _profilesAt;

    /// <summary>The profiles: folder ("Profile 10") and the name you gave it.</summary>
    public static Dictionary<string, string> Profiles()
    {
        if (DateTime.UtcNow - _profilesAt < TimeSpan.FromSeconds(30)) return _profiles;
        try
        {
            var state = JsonNode.Parse(ReadShared(Path.Combine(UserData, "Local State")));
            _profiles = state?["profile"]?["info_cache"]?.AsObject().ToDictionary(p => p.Key, p => (string?)p.Value?["name"] ?? p.Key) ?? new();
            _profilesAt = DateTime.UtcNow;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return _profiles;
    }

    /// <summary>"Chrome.UserData.Profile10" → "Profile 10"; Chrome's first profile has no name in it.</summary>
    public static string ProfileOf(string appId)
    {
        static string Bare(string s) => Regex.Replace(s, "[^A-Za-z0-9]", "");
        var m = Regex.Match(appId, @"UserData\.(?<p>[^.]+)");
        if (!m.Success) return "Default";
        return Profiles().Keys.FirstOrDefault(p => Bare(p) == Bare(m.Groups["p"].Value)) ?? Regex.Replace(m.Groups["p"].Value, @"^Profile(\d+)$", "Profile $1");
    }

    private static string ReadShared(string path) => Encoding.UTF8.GetString(BytesShared(path));

    private static byte[] BytesShared(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        f.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>The profile in whose folder the extension keeps this id.</summary>
    private static string? ProfileWith(string id)
    {
        var needle = Encoding.ASCII.GetBytes(id);
        foreach (var profile in Profiles().Keys)
        {
            var dir = Path.Combine(UserData, profile, "Local Extension Settings", ExtensionId);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.GetFiles(dir).Where(f => f.EndsWith(".log") || f.EndsWith(".ldb")))
                try { if (BytesShared(file).AsSpan().IndexOf(needle) >= 0) return profile; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    // ---------- the connection ----------

    private sealed class Link(WebSocket ws, string id)
    {
        public string Id => id;
        public string? Profile;
        private int _n;
        private readonly Dictionary<int, TaskCompletionSource<JsonNode?>> _waiting = new();
        private readonly SemaphoreSlim _one = new(1, 1);

        public async Task<JsonNode?> Ask(JsonObject m, int seconds = 15)
        {
            var done = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            int n = Interlocked.Increment(ref _n);
            m["n"] = n;
            lock (_waiting) _waiting[n] = done;
            try
            {
                await _one.WaitAsync();
                try { await ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None); }
                finally { _one.Release(); }
                return await done.Task.WaitAsync(TimeSpan.FromSeconds(seconds));
            }
            finally { lock (_waiting) _waiting.Remove(n); }
        }

        public void Answer(JsonObject m)
        {
            TaskCompletionSource<JsonNode?>? t;
            lock (_waiting) if (!_waiting.TryGetValue((int)m["n"]!, out t)) return;
            if (m["error"] is { } e) t.TrySetException(new InvalidOperationException("Chrome: " + e));
            else t.TrySetResult(m["result"]?.DeepClone());
        }
    }

    private static readonly List<Link> Links = new();
    public static event Action? Changed;

    private static Link? For(string profile)
    {
        lock (Links)
        {
            foreach (var l in Links) l.Profile ??= ProfileWith(l.Id);
            return Links.LastOrDefault(l => l.Profile == profile);
        }
    }

    public static bool Connected(string profile) => For(profile) != null;

    public static async Task Serve()
    {
        while (true)
        {
            var server = new TcpListener(IPAddress.Loopback, Port);
            try
            {
                server.Start();
                while (true) _ = Handle(await server.AcceptTcpClientAsync());
            }
            catch (Exception e) { Log.Write("chrome: " + e.Message); }
            finally { server.Stop(); }
            await Task.Delay(5000);
        }
    }

    private static async Task Handle(TcpClient client)
    {
        Link? link = null;
        try
        {
            using var _ = client;
            var stream = client.GetStream();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var head = new StringBuilder();
            var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n") && head.Length < 8192)
            {
                if (await stream.ReadAsync(one, limit.Token) == 0) return;
                head.Append((char)one[0]);
            }
            string Header(string name) => Regex.Match(head.ToString(), $@"(?im)^{name}:\s*(.*?)\s*$").Groups[1].Value;
            if (Header("Origin") != "chrome-extension://" + ExtensionId || Header("Sec-WebSocket-Key") is not { Length: > 0 } key)
            {
                await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                return;
            }
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"));
            using var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(30) });

            var buffer = new byte[1 << 16];
            using var ms = new MemoryStream();
            while (ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buffer, CancellationToken.None);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buffer, 0, r.Count);
                } while (!r.EndOfMessage);
                if (JsonNode.Parse(ms.ToArray()) is not JsonObject m) continue;
                if ((string?)m["hello"] is { } id)
                {
                    link = new Link(ws, id);
                    lock (Links) { Links.RemoveAll(l => l.Id == id); Links.Add(link); }
                    Changed?.Invoke();
                }
                else if (m["n"] != null) link?.Answer(m);
            }
        }
        catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException or JsonException) { } // Chrome was closed
        catch (Exception e) { Log.Write("chrome: " + e); }
        finally
        {
            if (link != null) { lock (Links) Links.Remove(link); Changed?.Invoke(); }
        }
    }

    // ---------- windows and tabs ----------

    public static bool IsBlank(string url) => url.TrimEnd('/') is "" or "about:blank" or "chrome://newtab" or "chrome://new-tab-page";

    private static async Task<List<ChromeWindow>> ListAsync(Link link)
    {
        var list = new List<ChromeWindow>();
        foreach (var w in (await link.Ask(new JsonObject { ["cmd"] = "list" }))?.AsArray() ?? new())
        {
            int N(string k) => (int?)w![k] ?? 0;
            list.Add(new ChromeWindow(N("id"), N("left"), N("top"), N("width"), N("height"), (string?)w!["state"] ?? "",
                w["tabs"]!.Deserialize<List<SavedTab>>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new()));
        }
        return list;
    }

    /// <summary>Which Windows window is which Chrome window: by the title of the tab in front, then by where it is.</summary>
    private static Dictionary<int, OpenWindow> Pair(List<ChromeWindow> windows, List<OpenWindow> open)
    {
        int Score(ChromeWindow c, OpenWindow w)
        {
            var title = c.Front?.Title ?? "";
            int score = title.Length > 0 && w.Title.StartsWith(title, StringComparison.Ordinal) ? 1000 + Math.Min(title.Length, 100) : 0;
            // Chrome counts in scaled pixels: only good enough to choose between two windows with the same title.
            if (Win.GetWindowRect(w.H, out var r))
                score -= Math.Min(500, (Math.Abs(r.Left - c.Left) + Math.Abs(r.Top - c.Top) + Math.Abs(r.W - c.Width) + Math.Abs(r.H - c.Height)) / 10);
            if (Win.IsIconic(w.H) == (c.State == "minimized")) score += 100;
            return score;
        }
        var result = new Dictionary<int, OpenWindow>();
        var used = new HashSet<IntPtr>();
        foreach (var (c, w, s) in windows.SelectMany(c => open.Select(w => (C: c, W: w, S: Score(c, w)))).OrderByDescending(x => x.S))
        {
            // Without the same title only when one window is left on both sides.
            if (s < 500 && !(windows.Count == 1 && open.Count == 1)) continue;
            if (!result.ContainsKey(c.Id) && !used.Contains(w.H)) { result[c.Id] = w; used.Add(w.H); }
        }
        return result;
    }

    /// <summary>Puts the tabs in the saved Chrome windows; the names of profiles whose tabs could not be read.</summary>
    public static async Task<List<string>> SaveTabs(List<(SavedWindow Saved, OpenWindow Open)> windows)
    {
        var missing = new List<string>();
        foreach (var group in windows.GroupBy(w => w.Saved.Profile))
        {
            try
            {
                if (For(group.Key) is not { } link) { missing.Add(ProfileName(group.Key)); continue; }
                var list = await ListAsync(link);
                var pairs = Pair(list, group.Select(g => g.Open).ToList());
                bool all = true;
                foreach (var (saved, open) in group)
                {
                    if (list.FirstOrDefault(c => pairs.GetValueOrDefault(c.Id) == open) is { } c) saved.Tabs = c.Tabs;
                    else all = false;
                }
                if (!all) missing.Add(ProfileName(group.Key));
            }
            catch (Exception e) { Log.Write("save tabs: " + e.Message); missing.Add(ProfileName(group.Key)); }
        }
        return missing;
    }

    private static string ProfileName(string profile) => Profiles().TryGetValue(profile, out var n) ? $"{n} ({profile})" : profile;

    private static string Plain(string url) => Regex.Replace(url, "#.*$", "").TrimEnd('/');

    /// <summary>The part of the saved tabs that is open in this window.</summary>
    private static double Same(SavedWindow s, ChromeWindow c)
    {
        if (s.Tabs.Count == 0) return 0;
        var left = c.Tabs.Select(t => Plain(t.Url)).ToList();
        return (double)s.Tabs.Count(t => left.Remove(Plain(t.Url))) / s.Tabs.Count;
    }

    /// <summary>
    /// Finds or opens the saved windows of one profile. A window with at least a third of the saved tabs is that window:
    /// only missing tabs are added, so pressing twice opens nothing twice. No tab is ever closed.
    /// </summary>
    /// <param name="open">False: only find the windows that are there.</param>
    public static async Task<Dictionary<SavedWindow, IntPtr>> Restore(string profile, List<SavedWindow> saved, bool open, List<string> problems)
    {
        var result = new Dictionary<SavedWindow, IntPtr>();
        List<OpenWindow> Mine() => Desk.Windows().Where(w => w.Kind == "chrome" && w.Profile == profile).ToList();
        var now = Mine();
        var link = For(profile);
        if (link == null && now.Count == 0 && open)
        {
            // Chrome, or this profile, is closed. Started without the pages: the extension opens those.
            if (Exe(saved) is not { } exe) { problems.Add("Chrome was not found"); return result; }
            Desk.Run(exe, new[] { "--profile-directory=" + profile });
            for (int i = 0; i < 40 && (link = For(profile)) == null; i++) await Task.Delay(300);
            for (int i = 0; i < 20 && (now = Mine()).Count == 0; i++) await Task.Delay(200);
            await Task.Delay(700); // "Continue where you left off" brings its windows back now
            now = Mine();
        }

        if (link == null)
        {
            // Without the extension: only the windows that are open, by title.
            problems.Add($"Chrome {ProfileName(profile)}: the extension is not loaded, so its tabs were not checked");
            foreach (var s in saved)
                if ((now.FirstOrDefault(w => w.Title == s.Title) ?? (saved.Count == 1 && now.Count == 1 ? now[0] : null)) is { } w) { result[s] = w.H; now.Remove(w); }
            return result;
        }

        var list = await ListAsync(link);
        var chosen = new Dictionary<SavedWindow, int>();
        foreach (var (s, c, same) in saved.SelectMany(s => list.Select(c => (S: s, C: c, Same: Same(s, c)))).Where(x => x.Same >= 1 / 3.0)
            .OrderByDescending(x => x.Same).ThenByDescending(x => x.C.Front?.Title == x.S.Tabs.FirstOrDefault(t => t.Active)?.Title))
            if (!chosen.ContainsKey(s) && !chosen.ContainsValue(c.Id)) chosen[s] = c.Id;

        // First which Windows window is which: opening tabs changes the titles.
        var pairs = Pair(list, now);
        foreach (var (s, id) in chosen) if (pairs.TryGetValue(id, out var w)) result[s] = w.H;
        if (!open) return result;

        foreach (var (s, id) in chosen) await link.Ask(new JsonObject { ["cmd"] = "fill", ["window"] = id, ["tabs"] = Tabs(s) }, 40);
        foreach (var s in saved.Where(s => !chosen.ContainsKey(s) && s.Tabs.Count > 0))
        {
            // An empty window (Chrome was just started) becomes the saved one.
            if (list.FirstOrDefault(c => c.Blank && !chosen.ContainsValue(c.Id) && pairs.ContainsKey(c.Id)) is { } blank)
            {
                chosen[s] = blank.Id;
                result[s] = pairs[blank.Id].H;
                await link.Ask(new JsonObject { ["cmd"] = "fill", ["window"] = blank.Id, ["tabs"] = Tabs(s) }, 40);
                continue;
            }
            var before = Mine().Select(w => w.H).ToHashSet();
            await link.Ask(new JsonObject { ["cmd"] = "open", ["tabs"] = Tabs(s) }, 40);
            OpenWindow? made = null;
            for (int i = 0; i < 30 && (made = Mine().FirstOrDefault(w => !before.Contains(w.H))) == null; i++) await Task.Delay(100);
            if (made != null) result[s] = made.H; else problems.Add("A Chrome window did not open");
        }
        return result;
    }

    private static JsonNode Tabs(SavedWindow s) => JsonSerializer.SerializeToNode(s.Tabs, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static string? Exe(List<SavedWindow> saved) => saved.Select(s => s.Exe).Concat(new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"),
    }).FirstOrDefault(File.Exists);

    // ---------- the extension's folder ----------

    /// <summary>Chrome loads the extension from a folder that must stay: a copy outside the plugin, renewed after an update.</summary>
    public static void Sync()
    {
        try
        {
            var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "chrome-extension"));
            if (!Directory.Exists(source)) return;
            Directory.CreateDirectory(Folder);
            foreach (var f in Directory.GetFiles(source)) File.Copy(f, Path.Combine(Folder, Path.GetFileName(f)), true);
        }
        catch (Exception e) { Log.Write("extension: " + e.Message); }
    }
}
