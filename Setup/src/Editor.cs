using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameVolume;

namespace SetupKey;

/// <summary>
/// The layout window: your monitors at their real size, with the apps and websites of a setup on them. A page (editor.html)
/// in a window of Edge without tabs, served from here: on this PC only, at an address nobody else can guess.
/// </summary>
internal static class Editor
{
    /// <summary>The title of the window: it is never part of a setup. Keep in step with editor.html.</summary>
    public const string Title = "Setup layout ·";

    private static readonly string Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    private static HttpListener? _server;
    private static string _url = "";
    private static string _goto = "";
    private static DateTime _seen;

    /// <summary>Set by the plugin: runs a change on its turn, between those of the keys and the panel.</summary>
    public static Func<Func<Task>, Task> Gate = f => f();
    public static Func<bool> Busy = () => false;
    public static Action<SavedSetup> Try = s => _ = Runner.Apply(s, false);
    /// <summary>What the last press or try of a setup had to say.</summary>
    public static Func<SavedSetup, string> Message = _ => "";
    /// <summary>A setup changed: the keys and the panel show it too.</summary>
    public static Func<Task> Changed = () => Task.CompletedTask;

    // ---------- the window ----------

    public static string Address()
    {
        if (_server != null) return _url;
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        int port = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/{Token}/");
        server.Start();
        _server = server;
        _ = Serve(server);
        return _url = $"http://127.0.0.1:{port}/{Token}/";
    }

    /// <summary>Opens the window on this setup, or brings it to the front.</summary>
    public static void Open(SavedSetup setup)
    {
        try
        {
            var url = Address();
            _goto = setup.Id;
            if (DateTime.UtcNow - _seen < TimeSpan.FromSeconds(6) && Window() is var h && h != 0)
            {
                if (Win.IsIconic(h)) Win.ShowWindowAsync(h, 9);
                Desk.Stack(new() { h });
                return;
            }
            var edge = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
                .Select(f => Path.Combine(Environment.GetFolderPath(f), @"Microsoft\Edge\Application\msedge.exe")).FirstOrDefault(File.Exists) ?? Chrome.Exe(Array.Empty<SavedWindow>());
            // A profile of its own: nothing of your browser is used, and it remembers its size.
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stream Deck Setup Layout");
            if (edge != null) Desk.Run(edge, new[] { "--app=" + url, "--user-data-dir=" + data, "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync", "--disable-background-mode", "--window-size=1560,980" });
            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) { Log.Write("layout window: " + e); }
    }

    private static IntPtr Window()
    {
        IntPtr found = 0;
        Win.EnumWindows((h, _) => { if (Win.IsWindowVisible(h) && Win.TitleOf(h).StartsWith(Title)) found = h; return found == 0; }, 0);
        return found;
    }

    // ---------- the server ----------

    private static async Task Serve(HttpListener server)
    {
        while (server.IsListening)
        {
            try { var c = await server.GetContextAsync(); _ = Task.Run(() => Handle(c)); }
            catch (Exception e) { Log.Write("layout window: " + e.Message); await Task.Delay(500); }
        }
    }

    private static async Task Handle(HttpListenerContext c)
    {
        try
        {
            var path = c.Request.Url!.AbsolutePath[(Token.Length + 2)..];
            var q = c.Request.QueryString;
            if (c.Request.HttpMethod == "POST")
            {
                using var reader = new StreamReader(c.Request.InputStream, Encoding.UTF8);
                var body = JsonNode.Parse(await reader.ReadToEndAsync()) as JsonObject ?? new();
                if (path == "browse")
                {
                    // Not on a turn: the keys keep working while you choose.
                    var chosen = Store.Find((string?)body["setup"] ?? "") is { } into ? await Files.Make(await Files.Browse((bool?)body["folders"] ?? false), into) : new();
                    await SendJson(c, new JsonObject { ["windows"] = new JsonArray(chosen.Select(w => (JsonNode)View(w)).ToArray()) });
                    return;
                }
                JsonObject answer = new() { ["error"] = "Something went wrong. Try again." };
                await Gate(async () => answer = Busy() ? new() { ["error"] = "The setup is being opened. Try again in a moment." } : await Post(path, body));
                await Send(c, "application/json", Encoding.UTF8.GetBytes(answer.ToJsonString()));
                return;
            }
            switch (path)
            {
                case "": await Send(c, "text/html; charset=utf-8", await File.ReadAllBytesAsync(Page("editor.html"))); break;
                case "icon.png": await Send(c, "image/png", await File.ReadAllBytesAsync(Page(@"images\plugin@2x.png"))); break;
                case "state": await SendJson(c, State(q["setup"] ?? "")); break;
                case "apps": await SendJson(c, new JsonArray((await Apps.All()).Select(a => (JsonNode)Tile("app:" + Known(a), a)).ToArray())); break;
                case "files":
                    var used = Store.All.ToList().SelectMany(s => s.Windows.ToList()).Where(w => w.File != null || w.Kind is "folder" or "code" && w.Folder.Length > 0).DistinctBy(w => w.File ?? Desk.StartKey(w), StringComparer.OrdinalIgnoreCase);
                    await SendJson(c, new JsonArray(used.Select(w => { var t = Tile("app:" + Known(w), w); (t["name"], t["title"]) = (NameOf(w), w.File ?? w.Folder); return (JsonNode)t; }).ToArray()));
                    break;
                case "tabs": await SendJson(c, await Tabs()); break;
                case "logo":
                    SavedWindow? app;
                    lock (Logos) Logos.TryGetValue(q["k"] ?? "", out app);
                    if (q["k"] == "chrome") app = new SavedWindow { Kind = "chrome", Name = "Chrome", Exe = Chrome.Exe(Array.Empty<SavedWindow>()) ?? "" };
                    if (app != null && Icons.LogoPng(app) is { } png) { c.Response.Headers["Cache-Control"] = "max-age=3600"; await Send(c, "image/png", png); }
                    else { c.Response.StatusCode = 404; c.Response.Close(); }
                    break;
                default: c.Response.StatusCode = 404; c.Response.Close(); break;
            }
        }
        catch (Exception e)
        {
            Log.Write("layout window: " + e.Message);
            try { c.Response.StatusCode = 500; c.Response.Close(); } catch { }
        }
    }

    private static string Page(string name) => new[] { "..", @"..\sdPlugin" }.Select(d => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, d, name))).First(File.Exists);

    private static Task SendJson(HttpListenerContext c, JsonNode n) => Send(c, "application/json", Encoding.UTF8.GetBytes(n.ToJsonString()));

    private static async Task Send(HttpListenerContext c, string type, byte[] bytes)
    {
        c.Response.ContentType = type;
        c.Response.Headers["Referrer-Policy"] = "no-referrer"; // icons of websites come from those sites
        c.Response.Headers["Content-Security-Policy"] = "default-src 'self' 'unsafe-inline'; img-src 'self' https: data:; frame-ancestors 'none'";
        c.Response.ContentLength64 = bytes.Length;
        await c.Response.OutputStream.WriteAsync(bytes);
        c.Response.Close();
    }

    // ---------- what the page gets ----------

    private static readonly Dictionary<string, SavedWindow> Logos = new(), Found = new();
    /// <summary>Every window the page has seen, so taking one out can be undone.</summary>
    private static readonly Dictionary<string, SavedWindow> Pool = new();

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..12].ToLowerInvariant();

    private static string LogoOf(SavedWindow w)
    {
        var k = Hash(Desk.StartKey(w));
        lock (Logos) Logos.TryAdd(k, w);
        return "logo?k=" + k;
    }

    /// <summary>Keeps an app of the Start menu under a short key.</summary>
    private static string Known(SavedWindow a)
    {
        var k = Hash(a.Name + a.File + Desk.StartKey(a));
        lock (Found) Found[k] = a;
        return k;
    }

    private static JsonObject Tile(string source, SavedWindow w) => new() { ["source"] = source, ["name"] = w.Name, ["title"] = w.Title == w.Name ? "" : w.Title, ["kind"] = w.Kind, ["logo"] = LogoOf(w) };

    private static JsonArray Nums(params double[] v) => new(v.Select(x => (JsonNode)Math.Round(x, 5)).ToArray());

    private static JsonArray TabList(IEnumerable<SavedTab> tabs) => new(tabs.Select(t => (JsonNode)new JsonObject
        { ["url"] = t.Url, ["title"] = t.Title, ["icon"] = t.Icon, ["active"] = t.Active, ["pinned"] = t.Pinned, ["muted"] = t.Muted, ["group"] = t.Group, ["groupTitle"] = t.GroupTitle, ["groupColor"] = t.GroupColor }).ToArray());

    private static string NameOf(SavedWindow w) => w.Kind is "folder" or "code" && w.Folder.Length > 0 ? Path.GetFileName(w.Folder.TrimEnd('\\')) is { Length: > 0 } f ? f : w.Folder : w.Name;

    private static JsonObject View(SavedWindow w)
    {
        lock (Pool) Pool[w.Id] = w;
        var area = Desk.AreaOf(w.At);
        var fits = Desk.Fits(w);
        return new JsonObject
        {
            ["id"] = w.Id, ["kind"] = w.Kind, ["name"] = NameOf(w), ["title"] = w.Title, ["on"] = w.On, ["order"] = w.Order, ["logo"] = LogoOf(w),
            ["mon"] = area?.Monitor ?? "", ["area"] = area is { } a ? Nums(a.Area) : null, ["min"] = w.At.State == "min", ["screenName"] = w.At.MonitorName,
            ["spot"] = w.Spot is { } s ? new JsonObject { ["monitor"] = s.Monitor, ["part"] = s.Part, ["area"] = s.Area is { } r ? Nums(r) : null, ["min"] = s.State == "min" } : null,
            ["least"] = new JsonObject(Desk.Least(w).Select(x => KeyValuePair.Create(x.Key, (JsonNode?)Nums(x.Value)))),
            ["fit"] = fits.Text, ["tabs"] = TabList(w.Tabs), ["profile"] = w.Profile,
            ["profileName"] = w.Kind == "chrome" ? Chrome.Labels().GetValueOrDefault(w.Profile, w.Profile) : "", ["ready"] = w.Kind != "chrome" || Chrome.Connected(w.Profile),
        };
    }

    private static JsonObject State(string id)
    {
        _seen = DateTime.UtcNow;
        var go = Interlocked.Exchange(ref _goto, "");
        if (go.Length > 0) id = go;
        var all = Store.All.ToList();
        var setup = all.FirstOrDefault(s => s.Id == id) ?? all.FirstOrDefault();
        var open = Desk.Windows().Select(w => (H: w.H, S: Desk.Save(w))).ToList();
        foreach (var (h, s) in open) Limits.Read(h, Limits.Key(s));
        return new JsonObject
        {
            ["rev"] = Store.Revision, ["busy"] = Busy(), ["code"] = Code.Exe() != null, ["message"] = setup == null ? "" : Message(setup),
            ["setups"] = new JsonArray(all.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name, ["color"] = s.Color }).ToArray()),
            ["setup"] = setup == null ? null : new JsonObject { ["id"] = setup.Id, ["name"] = setup.Name, ["color"] = setup.Color, ["windows"] = new JsonArray(setup.Windows.ToList().Select(w => (JsonNode)View(w)).ToArray()) },
            ["screens"] = new JsonArray(WindowPlacement.Monitors().Select(m =>
            {
                var (w, h) = Screens.Millimeters(m);
                var own = Screens.Of(m.Id);
                return (JsonNode)new JsonObject
                {
                    ["id"] = m.Id, ["name"] = m.Model, ["main"] = m.Primary, ["px"] = Nums(m.Bounds.Left, m.Bounds.Top, m.Bounds.Right, m.Bounds.Bottom),
                    ["work"] = Nums(m.Work.Left, m.Work.Top, m.Work.Right, m.Work.Bottom), ["mm"] = Nums(w, h), ["x"] = own?.X, ["y"] = own?.Y, ["inch"] = own?.Inch, ["own"] = own?.Name,
                };
            }).ToArray()),
            ["open"] = new JsonArray(open.Select(o => (JsonNode)Tile("open:" + o.H, o.S)).ToArray()),
        };
    }

    /// <summary>The websites to choose from: the tabs that are open now, and the ones in your setups.</summary>
    private static async Task<JsonObject> Tabs()
    {
        var open = await Chrome.OpenTabs();
        var saved = Store.All.ToList().SelectMany(s => s.Windows.ToList()).SelectMany(w => w.Tabs.ToList()).Where(t => t.Url.StartsWith("http")).DistinctBy(t => t.Url).ToList();
        return new JsonObject
        {
            ["open"] = new JsonArray(open.Select(o => (JsonNode)new JsonObject { ["url"] = o.Tab.Url, ["title"] = o.Tab.Title, ["icon"] = o.Tab.Icon, ["profile"] = o.Profile }).ToArray()),
            ["saved"] = TabList(saved),
            ["connected"] = Chrome.AnyConnected,
        };
    }

    // ---------- what the page changes ----------

    private static async Task<JsonObject> Post(string path, JsonObject p)
    {
        string S(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var x) ? x : "";
        var setup = Store.Find(S(p, "setup"));
        if (path == "new")
        {
            var made = Create();
            Store.Save();
            await Changed();
            return new() { ["id"] = made.Id };
        }
        if (path == "screens")
        {
            Screens.Change(p["screens"].Deserialize<Dictionary<string, Screens.Own>>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new());
            return new() { ["ok"] = true };
        }
        if (setup == null) return new() { ["error"] = "This setup is gone." };
        switch (path)
        {
            case "add":
                // Not in the setup yet: the page puts it there with its place.
                return await Make(setup, S(p, "source"), S(p, "profile")) is { } w ? new() { ["window"] = View(w) } : new() { ["error"] = "That window is closed now." };
            case "name":
                if (S(p, "name").Trim() is { Length: > 0 } name) setup.Name = name[..Math.Min(30, name.Length)];
                break;
            case "windows":
                var list = new List<SavedWindow>();
                foreach (var o in (p["windows"] as JsonArray ?? new()).OfType<JsonObject>())
                {
                    SavedWindow? win;
                    lock (Pool) Pool.TryGetValue(S(o, "id"), out win);
                    if (win == null || list.Contains(win)) continue;
                    if (S(o, "kind") is "folder" or "code" && win.Kind is "folder" or "code" && S(o, "kind") != win.Kind)
                        lock (Pool) Pool[win.Id] = win = Code.With(win, S(o, "kind"));
                    win.On = (bool?)o["on"] ?? true;
                    win.Order = Math.Max(0, (int?)o["order"] ?? win.Order);
                    if (o["spot"] is JsonObject spot) win.Spot = Desk.PlaceFor(S(spot, "monitor"), S(spot, "part"), spot["area"]?.Deserialize<double[]>(), (bool?)spot["min"] ?? false) ?? win.Spot; // its monitor is off: as it was
                    else win.Spot = null;
                    if (win.Kind == "chrome" && o["tabs"].Deserialize<List<SavedTab>>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) is { } tabs)
                        win.Tabs = tabs.Where(t => t.Url.Length > 0).Select(Checked).OfType<SavedTab>().ToList();
                    list.Add(win);
                }
                setup.Windows = list;
                // Made by hand from here on: saving again renews the places, and does not replace it with all that is open.
                setup.Pick = true;
                Prefs.Apply(setup);
                Runner.Forget(setup);
                break;
            case "try":
                Try(setup);
                return new() { ["ok"] = true };
            default: return new() { ["error"] = "Unknown" };
        }
        Store.Save();
        await Changed();
        return new() { ["rev"] = Store.Revision, ["windows"] = new JsonArray(setup.Windows.Select(w => (JsonNode)View(w)).ToArray()) };
    }

    /// <summary>What you typed becomes a web address; tabs that were saved, such as chrome://settings, stay as they are.</summary>
    private static SavedTab? Checked(SavedTab t)
    {
        if (t.Url.Contains("://")) return t.Url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ? null : t;
        if (Chrome.PageOf(t.Url) is not { } page) return null;
        (t.Url, t.Title) = (page.Url, page.Title);
        return t;
    }

    public static SavedSetup Create()
    {
        var s = new SavedSetup { Name = "My layout", Color = Plugin.Colors[Store.All.Count % Plugin.Colors.Length], Pick = true, Back = true, Others = "room" };
        for (int i = 2; Store.All.Any(x => x.Name == s.Name); i++) s.Name = $"My layout {i}";
        Store.All.Add(s);
        return s;
    }

    /// <summary>A new Chrome window for this setup, still without websites.</summary>
    public static SavedWindow ChromeWindow(SavedSetup setup, string profile)
    {
        var p = setup.Profile.Length > 0 ? setup.Profile : Prefs.Of(setup);
        if (p.Length == 0) p = setup.Windows.FirstOrDefault(w => w.Kind == "chrome")?.Profile ?? "";
        if (p.Length == 0) p = profile.Length > 0 ? profile : Chrome.LastUsed();
        return new SavedWindow { Kind = "chrome", Name = "Chrome", Title = "Chrome", Exe = Chrome.Exe(Store.All.SelectMany(s => s.Windows).Where(w => w.Kind == "chrome")) ?? "chrome.exe", Profile = p };
    }

    private static async Task<SavedWindow?> Make(SavedSetup setup, string source, string profile)
    {
        if (source == "chrome") return ChromeWindow(setup, profile);
        if (source.StartsWith("open:"))
        {
            if (Desk.Windows().FirstOrDefault(w => w.H.ToString() == source[5..]) is not { } open) return null;
            var s = Desk.Save(open);
            if (s.Kind == "chrome") await Chrome.SaveTabs(new() { (s, open) });
            return s;
        }
        SavedWindow? app;
        lock (Found) Found.TryGetValue(source.StartsWith("app:") ? source[4..] : "", out app);
        // The app may be open: then its window says more than the Start menu does.
        if (app is { Kind: "app", File: null } && Desk.Windows().Select(Desk.Save).FirstOrDefault(w => w.Kind == "app" && Desk.StartKey(w) == Desk.StartKey(app)) is { } now) return now;
        return app == null ? null : new SavedWindow { Kind = app.Kind, File = app.File, Folder = app.Folder, Class = app.Class, Name = app.Name, Title = app.Title, Exe = app.Exe, AppId = app.AppId, Store = app.Store, Profile = app.Profile, Shortcut = app.Shortcut };
    }
}
