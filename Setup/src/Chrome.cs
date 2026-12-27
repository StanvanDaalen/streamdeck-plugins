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
    private static readonly int Port = int.TryParse(Environment.GetEnvironmentVariable("STAN_SETUP_PORT"), out int test) ? test : 38621; // the same number as in chrome-extension\background.js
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
            _accounts = state?["profile"]?["info_cache"]?.AsObject().ToDictionary(p => p.Key, p => (string?)p.Value?["user_name"] ?? "") ?? new();
            _profilesAt = DateTime.UtcNow;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return _profiles;
    }

    private static Dictionary<string, string> _accounts = new();

    /// <summary>The profiles by name; those with the same name also by the account Chrome shows for them. Only for the panel.</summary>
    public static Dictionary<string, string> Labels()
    {
        var all = Profiles();
        return all.ToDictionary(p => p.Key, p => all.Values.Count(n => n == p.Value) > 1 ? $"{p.Value} · {(_accounts.GetValueOrDefault(p.Key) is { Length: > 0 } a ? a : p.Key)}" : p.Value);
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
        /// <summary>The files in the folder are newer than what Chrome runs.</summary>
        public bool Old;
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
    public static bool AnyConnected { get { lock (Links) return Links.Count > 0; } }
    public static bool Outdated(string profile) => For(profile)?.Old == true;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Reloaded = new();

    private static bool Older(string? version)
    {
        try { return Version.Parse(version ?? "0.0") < Version.Parse((string?)JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "manifest.json")))?["version"] ?? "0.0"); }
        catch { return false; }
    }

    private static async void Restart(Link link)
    {
        try { await link.Ask(new JsonObject { ["cmd"] = "reload" }); }
        catch (Exception e) { Log.Write("extension: " + e.Message); }
    }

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
                    link = new Link(ws, id) { Old = Older((string?)m["version"]) };
                    lock (Links) { Links.RemoveAll(l => l.Id == id); Links.Add(link); }
                    Changed?.Invoke();
                    ExplainNow(link);
                    // From 1.1 on it can start itself again with the new files; once, in case Chrome uses another folder.
                    if (link.Old && Version.TryParse((string?)m["version"], out var v) && v >= new Version(1, 1) && Reloaded.TryAdd(id, true)) Restart(link);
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

    /// <summary>The tabs that are open now, per profile, for the layout window. Pages of Chrome itself are left out.</summary>
    public static async Task<List<(string Profile, SavedTab Tab)>> OpenTabs()
    {
        List<Link> links;
        lock (Links) { foreach (var l in Links) l.Profile ??= ProfileWith(l.Id); links = Links.ToList(); }
        var all = await Task.WhenAll(links.Where(l => l.Profile != null).Select(async l =>
        {
            try { return (await ListAsync(l)).SelectMany(w => w.Tabs).Where(t => t.Url.StartsWith("http")).Select(t => (l.Profile!, t)).ToList(); }
            catch (Exception e) { Log.Write("open tabs: " + e.Message); return new(); }
        }));
        return all.SelectMany(x => x).DistinctBy(x => x.Item2.Url).ToList();
    }

    /// <summary>The profile you used last in Chrome.</summary>
    public static string LastUsed()
    {
        try { return (string?)JsonNode.Parse(ReadShared(Path.Combine(UserData, "Local State")))?["profile"]?["last_used"] is { Length: > 0 } p ? p : "Default"; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return "Default"; }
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
                    if (list.FirstOrDefault(c => pairs.GetValueOrDefault(c.Id) == open) is { } c) saved.Tabs = KeepSites(saved.Tabs, c, list);
                    else all = false;
                }
                if (!all) missing.Add(ProfileName(group.Key));
            }
            catch (Exception e) { Log.Write("save tabs: " + e.Message); missing.Add(ProfileName(group.Key)); }
        }
        return missing;
    }

    /// <summary>A site in the setup stays that site when it is saved again, not the episode that happens to be open.</summary>
    private static List<SavedTab> KeepSites(List<SavedTab> before, ChromeWindow c, List<ChromeWindow> list)
    {
        var open = Open(before, c);
        for (int i = 0; i < before.Count; i++)
            if (open[i] is { } t && Site(before[i]) != null) (t.Url, t.Title) = (before[i].Url, before[i].Title);
        // One that did not open here because it is open in another window still belongs to the setup.
        for (int i = 0; i < before.Count; i++)
            if (open[i] == null && Site(before[i]) is { } site && list.Any(w => w.Id != c.Id && w.Tabs.Any(o => On(site, o.Url))))
            {
                before[i].Active = false;
                c.Tabs.Insert(Math.Min(i, c.Tabs.Count), before[i]);
            }
        return c.Tabs;
    }

    private static string ProfileName(string profile) => Profiles().TryGetValue(profile, out var n) ? $"{n} ({profile})" : profile;

    private static string Plain(string url) => Regex.Replace(url, "#.*$", "").TrimEnd('/');

    /// <summary>A page you typed, as a tab: "netflix.com" is enough. Null when it is not a web address.</summary>
    public static SavedTab? PageOf(string text)
    {
        if (!text.Contains("://")) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.Host.Contains('.')
            ? new SavedTab { Url = u.AbsoluteUri, Title = u.AbsolutePath == "/" ? Bare(u.Host) : Bare(u.Host) + u.AbsolutePath } : null;
    }

    private static string Bare(string host) => host.StartsWith("www.") ? host[4..] : host;

    /// <summary>The site, when the tab is saved as its front page: then every page of that site is this tab.</summary>
    private static string? Site(SavedTab t) =>
        Uri.TryCreate(t.Url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.PathAndQuery == "/" ? Bare(u.Host) : null;

    private static bool On(string site, string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && (Bare(u.Host) == site || u.Host.EndsWith("." + site));

    /// <summary>More than the front page of a site: an episode or a video.</summary>
    private static bool Watching(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.AbsolutePath == "/watch" || u.AbsolutePath.Trim('/').Contains('/'));

    /// <summary>You are watching something of this setup in this window.</summary>
    private static bool Watching(SavedWindow s, ChromeWindow c) => s.Tabs.Zip(Open(s, c)).Any(x => Site(x.First) != null && x.Second is { } o && Watching(o.Url));

    /// <summary>
    /// The tabs to open, without the sites that are open in another window: an episode there is that site, so it does not
    /// open twice. From a window with nothing but tabs of this setup they come along instead, unless you are watching there.
    /// A window of the same setup that has this site itself does not count.
    /// </summary>
    private static List<SavedTab> NotElsewhere(SavedWindow s, int own, List<ChromeWindow> list, Dictionary<SavedWindow, int> chosen)
    {
        var here = list.FirstOrDefault(c => c.Id == own) is { } c ? Open(s, c) : s.Tabs.Select(_ => (SavedTab?)null).ToList();
        var tabs = new List<SavedTab>();
        foreach (var (t, open) in s.Tabs.Zip(here))
        {
            var there = open != null || Site(t) is not { } site ? null : list.Where(w => w.Id != own && !chosen.Any(x => x.Key != s && x.Value == w.Id && x.Key.Tabs.Any(o => Site(o) == site)))
                .Select(w => (W: w, Tab: w.Tabs.FirstOrDefault(o => On(site, o.Url)))).Where(x => x.Tab != null).OrderByDescending(x => Watching(x.Tab!.Url)).Select(x => ((ChromeWindow W, SavedTab Tab)?)(x.W, x.Tab!)).FirstOrDefault();
            if (there is not { } it) tabs.Add(t);
            else if (own >= 0 && !Watching(s, it.W) && Open(s, it.W).Count(o => o != null) == it.W.Tabs.Count) tabs.Add(Copy(t, it.Tab.Url, t.Active, it.W.Id));
        }
        return tabs;
    }

    private static SavedTab Copy(SavedTab t, string url, bool active, int from = 0) => new()
    {
        Url = url, Title = t.Title, Pinned = t.Pinned, Muted = t.Muted, Active = active, Group = t.Group, GroupTitle = t.GroupTitle, GroupColor = t.GroupColor, From = from,
    };

    /// <summary>For each saved tab the one that is open in this window, or null.</summary>
    private static List<SavedTab?> Open(SavedWindow s, ChromeWindow c) => Open(s.Tabs, c);

    private static List<SavedTab?> Open(List<SavedTab> tabs, ChromeWindow c)
    {
        var left = c.Tabs.ToList();
        SavedTab? Take(Func<SavedTab, bool> fits) { var t = left.FirstOrDefault(fits); if (t != null) left.Remove(t); return t; }
        var found = tabs.Select(t => Take(o => Plain(o.Url) == Plain(t.Url))).ToList();
        for (int i = 0; i < found.Count; i++)
            if (found[i] == null && Site(tabs[i]) is { } site) found[i] = Take(o => On(site, o.Url));
        return found;
    }

    /// <summary>The part of the saved tabs that is open in this window; 0 when that is too little to be the same window.</summary>
    private static double Same(SavedWindow s, ChromeWindow c)
    {
        if (s.Tabs.Count == 0) return 0;
        double part = (double)Open(s, c).Count(t => t != null) / s.Tabs.Count;
        // Half your windows have a YouTube tab somewhere: sites have to match for more than ordinary pages.
        return part >= (s.Tabs.Any(t => Site(t) != null) ? .5 : 1 / 3.0) ? part : 0;
    }

    /// <summary>Adds what is missing and puts the tabs first, in their order. A site that is open on another page counts as open, and what you watch stays in front.</summary>
    private static async Task Fill(Link link, List<SavedTab> tabs, ChromeWindow c)
    {
        if (tabs.Any(t => Site(t) != null))
        {
            var open = Open(tabs, c);
            // An episode or video of the setup in front: you are watching it, so the new tabs open behind it.
            bool watching = tabs.Where((t, i) => Site(t) != null && open[i] is { Active: true } o && Watching(o.Url)).Any();
            tabs = tabs.Select((t, i) => Copy(t, open[i]?.Url ?? t.Url, t.Active && open[i] == null && !watching, t.From)).ToList();
        }
        await link.Ask(new JsonObject { ["cmd"] = "fill", ["window"] = c.Id, ["tabs"] = Tabs(tabs) }, 40);
    }

    /// <summary>Whether the extension was ever loaded in this profile. Then it connects by itself once Chrome runs.</summary>
    private static bool Installed(string profile) => Directory.Exists(Path.Combine(UserData, profile, "Local Extension Settings", ExtensionId));

    /// <summary>
    /// Windows without tabs to know them by: the one with the same title. Titles change all the time, so what is left
    /// is used in order, unless more windows are open than there are saved ones.
    /// </summary>
    private static void ByTitle(List<SavedWindow> saved, List<OpenWindow> open, Dictionary<SavedWindow, IntPtr> result)
    {
        saved = saved.ToList();
        open = open.Where(w => !result.ContainsValue(w.H)).ToList();
        void Take(SavedWindow s, OpenWindow w) { result[s] = w.H; saved.Remove(s); open.Remove(w); }
        foreach (var s in saved.ToList())
            if (open.FirstOrDefault(w => w.Title == s.Title) is { } w) Take(s, w);
        if (open.Count <= saved.Count) while (open.Count > 0) Take(saved[0], open[0]);
    }

    /// <summary>
    /// Finds or opens the saved windows of one profile. A window with enough of the saved tabs is that window:
    /// only missing tabs are added, so pressing twice opens nothing twice. No tab is ever closed.
    /// </summary>
    /// <param name="open">False: only find the windows that are there.</param>
    public static async Task<Dictionary<SavedWindow, IntPtr>> Restore(string profile, List<SavedWindow> saved, bool open, Report report, Func<Dictionary<SavedWindow, IntPtr>, Task>? found = null)
    {
        var problems = report.Problems;
        var result = new Dictionary<SavedWindow, IntPtr>();
        List<OpenWindow> Mine() => Desk.Windows(true).Where(w => w.Kind == "chrome" && w.Profile == profile).ToList();
        var now = Mine();
        var link = For(profile);
        if (link == null && now.Count == 0 && open)
        {
            // Chrome, or this profile, is closed. Started without the pages: the extension opens those.
            if (Exe(saved) is not { } exe) { problems.Add("Chrome was not found"); return result; }
            Desk.Run(exe, new[] { "--profile-directory=" + profile });
            for (int i = 0; i < 40 && Installed(profile) && (link = For(profile)) == null; i++) await Task.Delay(300);
            for (int i = 0; i < 20 && (now = Mine()).Count == 0; i++) await Task.Delay(200);
            await Task.Delay(700); // "Continue where you left off" brings its windows back now
            now = Mine();
        }

        if (link == null)
        {
            // Without the extension: only the windows that are open.
            ByTitle(saved, now, result);
            // A warning only when something is missing because of it.
            (open && (saved.Any(s => s.Tabs.Count > 0) || result.Count < saved.Count) ? problems : report.Notes)
                .Add($"Chrome {ProfileName(profile)}: the extension is not loaded, so its tabs were not checked");
            return result;
        }

        var list = await ListAsync(link);
        // First which Windows window is which: opening tabs changes the titles.
        var pairs = Pair(list, now);
        Explain("press", list, now, pairs, saved);
        var chosen = new Dictionary<SavedWindow, int>();
        // The window on that monitor in which you are watching something of the setup goes before any other.
        if (open)
            foreach (var s in saved)
                if (now.Where(w => !Win.IsIconic(w.H) && Desk.OnMonitor(w.H, s.At)).Select(w => pairs.FirstOrDefault(p => p.Value == w).Key)
                    .Select(id => list.FirstOrDefault(c => c.Id == id)).FirstOrDefault(c => c != null && !chosen.ContainsValue(c.Id) && Watching(s, c)) is { } mine) chosen[s] = mine.Id;
        foreach (var (s, c, same) in saved.SelectMany(s => list.Select(c => (S: s, C: c, Same: Same(s, c)))).Where(x => x.Same > 0)
            .OrderByDescending(x => x.Same).ThenByDescending(x => now.Any(w => pairs.GetValueOrDefault(x.C.Id) == w && Desk.OnMonitor(w.H, x.S.At))).ThenByDescending(x => x.C.Front?.Title == x.S.Tabs.FirstOrDefault(t => t.Active)?.Title))
            if (!chosen.ContainsKey(s) && !chosen.ContainsValue(c.Id)) chosen[s] = c.Id;

        foreach (var (s, id) in chosen) if (pairs.TryGetValue(id, out var w)) result[s] = w.H;
        var without = saved.Where(s => s.Tabs.Count == 0).ToList();
        if (without.Count > 0)
        {
            ByTitle(without, now.Where(w => !result.ContainsValue(w.H)).ToList(), result);
            (open && !without.All(result.ContainsKey) ? problems : report.Notes).Add("A Chrome window has no websites yet: choose them under Edit layout");
        }
        if (!open) return result;

        // Chrome is already open on the monitor where this window goes: its tabs are added there.
        foreach (var s in saved.Where(s => !chosen.ContainsKey(s) && s.Tabs.Count > 0))
            if (now.FirstOrDefault(w => !Win.IsIconic(w.H) && !result.ContainsValue(w.H) && pairs.ContainsValue(w) && Desk.OnMonitor(w.H, s.At)) is { } there)
                (chosen[s], result[s]) = (pairs.First(p => p.Value == there).Key, there.H);
        // Everything is open, but spread over other windows: the one with the most of it is this window.
        foreach (var s in saved.Where(s => !chosen.ContainsKey(s) && s.Tabs.Count > 0 && NotElsewhere(s, -1, list, chosen).Count == 0))
            if (list.Where(c => !chosen.ContainsValue(c.Id) && pairs.ContainsKey(c.Id)).MaxBy(c => Open(s, c).Count(t => t != null)) is { } most)
                (chosen[s], result[s]) = (most.Id, pairs[most.Id].H);
        if (link.Old) report.Notes.Add($"Chrome {ProfileName(profile)}: the extension has an update. Reload it once in chrome://extensions, or restart Chrome.");

        // Those go to their places while the missing tabs open.
        var moving = found?.Invoke(new(result)) ?? Task.CompletedTask;
        foreach (var (s, id) in chosen) await Fill(link, NotElsewhere(s, id, list, chosen), list.First(c => c.Id == id));
        foreach (var s in saved.Where(s => !chosen.ContainsKey(s) && s.Tabs.Count > 0))
        {
            var tabs = NotElsewhere(s, -1, list, chosen);
            if (!tabs.Any(t => t.Active) && tabs.Count > 0) tabs[0] = Copy(tabs[0], tabs[0].Url, true);
            // An empty window (Chrome was just started) becomes the saved one.
            if (list.FirstOrDefault(c => c.Blank && !chosen.ContainsValue(c.Id) && pairs.TryGetValue(c.Id, out var p) && !result.ContainsValue(p.H)) is { } blank)
            {
                chosen[s] = blank.Id;
                result[s] = pairs[blank.Id].H;
                await link.Ask(new JsonObject { ["cmd"] = "fill", ["window"] = blank.Id, ["tabs"] = Tabs(tabs) }, 40);
                continue;
            }
            var before = Mine().Select(w => w.H).ToHashSet();
            var opening = link.Ask(new JsonObject { ["cmd"] = "open", ["tabs"] = Tabs(tabs) }, 40);
            OpenWindow? made = null;
            for (int late = 0; late < 75 && (made = Mine().FirstOrDefault(w => !before.Contains(w.H))) == null; late += opening.IsCompleted ? 1 : 0) await Task.Delay(40);
            if (made != null)
            {
                // To its place as soon as it shows; its tabs load there.
                result[s] = made.H;
                if (found != null) await found(new() { [s] = made.H });
            }
            else problems.Add("A Chrome window did not open");
            await opening;
        }
        await moving;
        return result;
    }

    /// <summary>With a file named "debug" in the plugin's folder: what Chrome told, for finding out why a window was not used. Sites only, no pages.</summary>
    private static void Explain(string when, List<ChromeWindow> list, List<OpenWindow> now, Dictionary<int, OpenWindow> pairs, List<SavedWindow> saved)
    {
        if (!File.Exists(Path.Combine(Store.Dir, "debug"))) return;
        static string Host(SavedTab t) => (t.Active ? "*" : "") + (Uri.TryCreate(t.Url, UriKind.Absolute, out var u) ? u.Host : "?");
        Log.Write($"{when}: Chrome tells {list.Count} windows, Windows shows {now.Count}");
        foreach (var c in list)
            Log.Write($"  {c.Id} {c.State} {c.Left},{c.Top} [{string.Join(" ", c.Tabs.Select(Host))}] = {(pairs.TryGetValue(c.Id, out var w) ? w.H.ToString("x") : "not found")}; "
                + string.Join(", ", saved.Select(s => $"same {Same(s, c):0.##}, there {(w != null && Desk.OnMonitor(w.H, s.At))}")));
        foreach (var w in now) Log.Write($"  window {w.H:x} {(Win.IsIconic(w.H) ? "minimized" : "")} title {w.Title.Length} characters");
    }

    private static async void ExplainNow(Link link)
    {
        try
        {
            if (!File.Exists(Path.Combine(Store.Dir, "debug"))) return;
            await Task.Delay(1500);
            link.Profile ??= ProfileWith(link.Id);
            var now = Desk.Windows(true).Where(w => w.Kind == "chrome" && w.Profile == link.Profile).ToList();
            var list = await ListAsync(link);
            Explain($"connected {link.Profile}", list, now, Pair(list, now), Store.All.SelectMany(s => s.Windows).Where(w => w.Kind == "chrome").ToList());
        }
        catch (Exception e) { Log.Write("explain: " + e.Message); }
    }

    private static JsonNode Tabs(List<SavedTab> tabs) => JsonSerializer.SerializeToNode(tabs, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    public static string? Exe(IEnumerable<SavedWindow> saved) => saved.Select(s => s.Exe).Concat(new[]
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
