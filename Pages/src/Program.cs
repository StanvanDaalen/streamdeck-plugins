using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Pages;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (Arg("--assets") is { } dir) { Art.Write(dir); return 0; }
        // Stream Deck starts this inside the plugin folder; working from there would keep that folder locked.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        if (Arg("-port") is not { } port || Arg("-pluginUUID") is not { } uuid || Arg("-registerEvent") is not { } register) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); return 0; }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
    }
}

internal sealed class Key
{
    public required string Id, Device;
    public int Column = -1, Row = -1;
    public JsonObject Settings = new();
    public string? Shown;

    private string Text(string name) => Settings[name]?.ToString() ?? "";
    /// <summary>The page this key opens, from 1 like Stream Deck shows them.</summary>
    public int Page => int.TryParse(Text("page"), out var p) && p > 0 ? p : 1;
    /// <summary>This is the page you are on: the color is behind this key.</summary>
    public bool Lit => Text("lit") == "on";
    /// <summary>The page this key is on; only on the key that is lit there.</summary>
    public int Here => int.TryParse(Text("here"), out var p) ? p : 0;
    /// <summary>On a page that opens from several others (the lamps): lit when you came from its page, and then it goes back there.</summary>
    public bool Sub => Text("lit") == "from";
    /// <summary>Only goes back to where you came from.</summary>
    public bool Back => Text("page") == "back";
    /// <summary>Open every page once when Stream Deck starts.</summary>
    public bool Warm => Text("warm") == "on";
    /// <summary>The profile that the page is in.</summary>
    public string Profile => Text("profile") is { Length: > 0 } p ? p : "Main XL";
    /// <summary>The same pages in other looks: profiles with "|" between them. Hold the key of the page you are on for the next one.</summary>
    public string[] Looks => Text("looks").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>A key with a film of its own, in a block; not one of the row with the color that slides.</summary>
    public bool Moves => Text("motion").Length > 0;
    public string Icon => Text("icon");
    public string Color => Text("color") is { Length: 7 } c && c[0] == '#' && c.Skip(1).All(Uri.IsHexDigit) ? c : "#4d90ff";
}

/// <summary>
/// Keys that open a page of the profile. The color behind the key of the open page slides to the one you choose. Stream Deck
/// only lets a plugin do that in a profile that came with it: see README.
/// </summary>
internal sealed class Plugin(int port, string uuid, string register)
{
    private const int Time = 300, Frame = 25;

    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Key> _keys = [];
    private readonly Dictionary<string, Row> _rows = [];

    /// <summary>The color behind the keys of one row: where it is, where it goes, and since when.</summary>
    private sealed class Row { public float From, To; public System.Drawing.Color Was, Is; public long Since = -Time; public bool Moving, Known; }

    public async Task RunAsync()
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), CancellationToken.None);
        await WithGate(() => Send(new JsonObject { ["event"] = register, ["uuid"] = uuid }));
        _ = StanRemote.Remote.Serve("pages", OnRemote, Log.Write);
        _ = Task.Run(async () => { try { await Warm(); } catch (Exception e) { Log.Write("warm: " + e.Message); } });
        var buffer = new byte[1 << 16];
        using var ms = new MemoryStream();
        while (_ws.State == WebSocketState.Open)
        {
            ms.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                r = await _ws.ReceiveAsync(buffer, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close) return;
                ms.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);
            var m = JsonNode.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length))!.AsObject();
            await GameVolume.Block.Heard(m, Send);
            await WithGate(() => Handle(m));
        }
    }

    /// <summary>{"cmd":"go","page":3}, with "profile" for the same page in another one: for other plugins of this repo, and for a test.</summary>
    private async Task<JsonObject> OnRemote(JsonObject ask)
    {
        if ((string?)ask["cmd"] != "go" || (int?)ask["page"] is not { } page) return new JsonObject { ["error"] = "Unknown question" };
        if (_keys.Values.FirstOrDefault() is not { } key) return new JsonObject { ["error"] = "No page key in sight" };
        await WithGate(() => Go(key, page, (string?)ask["profile"]));
        return new JsonObject { ["ok"] = true };
    }

    private volatile bool _used;

    /// <summary>
    /// Stream Deck shows a key it has not seen yet with the plain picture of its plugin, until the plugin has drawn it; after that it
    /// remembers it. With "warm" on, every page is opened once right after Stream Deck started, so that is over before you use
    /// it. A press on one of these keys ends it.
    /// </summary>
    private async Task Warm()
    {
        using (var parent = System.Diagnostics.Process.GetProcessesByName("StreamDeck").FirstOrDefault())
            if (parent == null || DateTime.Now - parent.StartTime > TimeSpan.FromMinutes(3)) return; // only this plugin started again
        Key? key = null;
        for (int i = 0; i < 60 && key == null; i++) { await Task.Delay(1000); await WithGate(() => { key = _keys.Values.FirstOrDefault(k => k.Warm); return Task.CompletedTask; }); }
        if (key == null) return;
        await Task.Delay(10000); // the other plugins start too
        var (count, current) = PagesOf(key.Profile);
        if (count < 2) return;
        Log.Write($"warm: {count} pages, back to {current}");
        _warming = true;
        for (int page = 1; page <= count && !_used; page++)
            if (page != current) { await WithGate(() => Go(key, page)); await Task.Delay(700); }
        _warming = false;
        if (!_used) await WithGate(() => Go(key, current));
    }

    /// <summary>How many pages a profile has and which one is open, from the files of Stream Deck.</summary>
    private static (int Count, int Current) PagesOf(string profile)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "ProfilesV3");
        foreach (var dir in Directory.GetDirectories(root, "*.sdProfile"))
        {
            var file = Path.Combine(dir, "manifest.json");
            if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not { } m || (string?)m["Name"] != profile && (string?)m["PreconfiguredName"] != profile) continue; // you can give it another name
            var pages = m["Pages"]?["Pages"]?.AsArray().Select(p => (string?)p ?? "").ToList() ?? [];
            int at = pages.FindIndex(p => p.Equals((string?)m["Pages"]?["Current"], StringComparison.OrdinalIgnoreCase));
            return (pages.Count, at < 0 ? 1 : at + 1);
        }
        return (0, 1);
    }

    private async Task WithGate(Func<Task> f)
    {
        await _gate.WaitAsync();
        try { await f(); }
        catch (Exception e) { Log.Write("error: " + e); }
        finally { _gate.Release(); }
    }

    private async Task Send(JsonObject m)
    {
        GameVolume.Block.Inks(m);
        if (_ws.State == WebSocketState.Open) await _ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    /// <summary>The last page that is not opened from others: its number, and which key is lit there.</summary>
    private (int Page, int Column, string Color) _from = (1, 0, "#7b8495");
    private bool _warming;

    private bool IsLit(Key k) => k.Lit || k.Sub && k.Column == _from.Column;
    private int Target(Key k) => k.Back || k.Sub && IsLit(k) ? _from.Page : k.Page;
    private string ColorOf(Key k) => k.Sub ? _from.Color : k.Color;

    private int _asked;
    private long _askedAt;

    private (string Id, long Since)? _held;
    private long _lookAt = -9999;
    private const int Hold = 700, Told = 2000;

    /// <summary>Held long enough: the next look, on the same page. Its name is on the key for a moment.</summary>
    private async Task NextLook(Key key, (string, long) press)
    {
        await Task.Delay(Hold);
        await WithGate(async () =>
        {
            if (_held != press) return;
            _held = null;
            var next = key.Looks[(Array.IndexOf(key.Looks, key.Profile) + 1) % key.Looks.Length];
            _lookAt = Environment.TickCount64;
            await Go(key, key.Here > 0 ? key.Here : _asked, next);
        });
        await Task.Delay(Told + 100);
        await WithGate(async () => { foreach (var k in _keys.Values.ToList()) await Draw(k); });
    }

    private Task Go(Key key, int page, string? profile = null) => Send(new JsonObject
    {
        ["event"] = "switchToProfile", ["context"] = uuid, ["device"] = key.Device,
        ["payload"] = new JsonObject { ["profile"] = profile ?? key.Profile, ["page"] = page - 1 },
    });

    private async Task Handle(JsonObject m)
    {
        if ((string?)m["context"] is not { } id) return;
        switch ((string?)m["event"])
        {
            case "willAppear":
                var (device, column, row) = GameVolume.Block.Where(m);
                var key = _keys[id] = new Key { Id = id, Device = device, Column = column, Row = row, Settings = m["payload"]?["settings"]?.DeepClone() as JsonObject ?? new() };
                if (key is { Lit: true, Moves: false, Here: > 0 } && !_warming) _from = (key.Here, key.Column, key.Color);
                if (IsLit(key) && !key.Moves) Light(key);
                await Draw(key);
                // The page came: the key that opened it moves there, for on the page before nobody would see it.
                if (key.Lit && _asked == key.Page && Environment.TickCount64 - _askedAt < 1500) GameVolume.Movement.Tap(id);
                break;
            case "didReceiveSettings" when _keys.TryGetValue(id, out var changed):
                changed.Settings = m["payload"]?["settings"]?.DeepClone() as JsonObject ?? new();
                if (IsLit(changed) && !changed.Moves) Light(changed);
                foreach (var k in _keys.Values.ToList()) await Draw(k);
                break;
            case "willDisappear": _keys.Remove(id); break;
            case "keyUp": _held = null; break;
            case "keyDown" when _keys.TryGetValue(id, out var pressed): (_used, _warming) = (true, false); (_asked, _askedAt) = (Target(pressed), Environment.TickCount64); 
                if (pressed is { Lit: true, Moves: false } && pressed.Looks.Length > 1) { _held = (id, _askedAt); _ = NextLook(pressed, (id, _askedAt)); }
                await Go(pressed, _asked); break;
        }
    }

    private static string RowOf(Key k) => $"{k.Device}|{k.Row}";

    /// <summary>The page you see now has its color behind this key: it goes there from where it was.</summary>
    private void Light(Key key)
    {
        if (!_rows.TryGetValue(RowOf(key), out var row)) _rows[RowOf(key)] = row = new();
        var color = System.Drawing.ColorTranslator.FromHtml(ColorOf(key));
        if (!row.Known) { (row.From, row.To, row.Was, row.Is, row.Known) = (key.Column, key.Column, color, color, true); return; }
        if (row.To == key.Column && row.Is == color) return;
        var (at, now) = Now(row);
        (row.From, row.Was, row.To, row.Is, row.Since) = (at, now, key.Column, color, Environment.TickCount64);
        if (row.Moving) return;
        row.Moving = true;
        _ = Move(RowOf(key), row);
    }

    private static (float At, System.Drawing.Color Color) Now(Row row)
    {
        float t = Math.Clamp((Environment.TickCount64 - row.Since) / (float)Time, 0, 1), e = 1 - MathF.Pow(1 - t, 3);
        int Mix(int a, int b) => (int)(a + (b - a) * e);
        return (row.From + (row.To - row.From) * e, System.Drawing.Color.FromArgb(Mix(row.Was.R, row.Is.R), Mix(row.Was.G, row.Is.G), Mix(row.Was.B, row.Is.B)));
    }

    private async Task Move(string name, Row row)
    {
        bool last = false;
        while (!last)
        {
            await Task.Delay(Frame);
            await WithGate(async () =>
            {
                last = Environment.TickCount64 - row.Since >= Time;
                if (last) row.Moving = false;
                foreach (var k in _keys.Values.Where(k => RowOf(k) == name).ToList()) await Draw(k);
            });
        }
    }

    private async Task Draw(Key k)
    {
        if (GameVolume.Movement.Show(k.Id, "off", k.Color, Send, 1, k.Lit)) return;
        float at = -99;
        var color = System.Drawing.Color.Empty;
        if (_rows.TryGetValue(RowOf(k), out var row)) (at, color) = Now(row);
        float away = Math.Clamp(at - k.Column, -1.2f, 1.2f); // further than that nothing of it is on this key
        var name = k is { Lit: true, Moves: false } && k.Looks.Length > 1 && Environment.TickCount64 - _lookAt < Told ? k.Profile.Split(" - ")[^1] : "";
        var looks = $"{name}|{away:0.000}|{(Math.Abs(away) < 1.2f ? color.ToArgb() : 0)}|{k.Icon}|{k.Page}|{k.Sub && IsLit(k)}";
        if (looks == k.Shown) return;
        k.Shown = looks;
        await Send(new JsonObject { ["event"] = "setImage", ["context"] = k.Id, ["payload"] = new JsonObject { ["image"] = Art.Page(k.Icon, k.Page, away, color, k.Sub && IsLit(k), name), ["target"] = 0 } });
    }
}

internal static class Log
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanPages");
    private static readonly Lock Gate = new();

    public static void Write(string text)
    {
        lock (Gate)
            try
            {
                Directory.CreateDirectory(Dir);
                var path = Path.Combine(Dir, "plugin.log");
                if (new FileInfo(path) is { Exists: true, Length: > 500_000 }) File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\n");
            }
            catch { }
    }
}
