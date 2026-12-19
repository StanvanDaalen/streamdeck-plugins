using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HueControl;

/// <summary>Where the bridge is and the app key it gave us, in %APPDATA%\StanHue\bridge.json.</summary>
internal sealed class BridgeInfo
{
    public string Ip { get; set; } = "";
    public string Key { get; set; } = "";

    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanHue");
    private static string FilePath => Path.Combine(Dir, "bridge.json");

    public bool Paired => Ip.Length > 0 && Key.Length > 0;

    public static BridgeInfo Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<BridgeInfo>(File.ReadAllText(FilePath)) is { Paired: true } b) return b;
        }
        catch (Exception e) { Log.Write("bridge.json: " + e.Message); }
        // Already paired through F1 Race Control on this PC: use that, so no link button is needed.
        try
        {
            var f1 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanF1", "settings.json");
            if (File.Exists(f1) && JsonNode.Parse(File.ReadAllText(f1)) is JsonObject s
                && (string?)s["BridgeIp"] is { Length: > 0 } ip && (string?)s["AppKey"] is { Length: > 0 } key)
            {
                var b = new BridgeInfo { Ip = ip, Key = key };
                b.Save();
                Log.Write("bridge taken from F1 Race Control: " + ip);
                return b;
            }
        }
        catch (Exception e) { Log.Write("F1 settings: " + e.Message); }
        return new BridgeInfo();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) { Log.Write("save bridge: " + e.Message); }
    }
}

internal static class Log
{
    private static readonly object Lock = new();

    public static void Write(string msg)
    {
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(BridgeInfo.Dir);
                var path = Path.Combine(BridgeInfo.Dir, "plugin.log");
                if (new FileInfo(path) is { Exists: true, Length: > 1_000_000 }) File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
            }
            catch { }
        }
    }
}

/// <summary>A room or zone and what its lights show right now.</summary>
internal sealed record Group(string Id, string Name, string Type, List<string> Lights);

internal sealed record Scene(string Id, string Name, string Group);

internal sealed record LightState(bool On, int Bri, double X, double Y, bool Color, bool Reachable, string Mode = "xy", int Ct = 366);

/// <summary>Philips Hue bridge over the local v1 REST API.</summary>
internal sealed class Bridge
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public BridgeInfo Info { get; private set; } = BridgeInfo.Load();
    public bool Paired => Info.Paired;
    /// <summary>The last time the bridge answered, or failed to.</summary>
    public bool Online { get; private set; } = true;

    public List<Group> Groups { get; private set; } = new();
    public List<Scene> Scenes { get; private set; } = new();
    public Dictionary<string, LightState> Lights { get; private set; } = new();

    private string Base => $"http://{Info.Ip}/api/{Info.Key}";

    private async Task<JsonObject?> GetAsync(string path)
    {
        if (!Paired) return null;
        try
        {
            var node = JsonNode.Parse(await Http.GetStringAsync(Base + path));
            Online = true;
            // A wrong key answers with a list holding an error.
            if (node is JsonArray arr && arr.Count > 0 && arr[0]?["error"] != null)
            {
                Log.Write($"hue GET {path}: {arr[0]!["error"]!["description"]}");
                return null;
            }
            return node as JsonObject;
        }
        catch (Exception e)
        {
            if (Online) Log.Write($"hue GET {path}: {e.Message}");
            Online = false;
            return null;
        }
    }

    public async Task PutAsync(string path, JsonObject body)
    {
        if (!Paired) return;
        try
        {
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var r = await Http.PutAsync(Base + path, content);
            Online = true;
        }
        catch (Exception e) { Online = false; Log.Write($"hue PUT {path}: {e.Message}"); }
    }

    /// <summary>Reads the rooms, zones and scenes (rarely changes).</summary>
    public async Task LoadSetupAsync()
    {
        var groups = await GetAsync("/groups");
        var scenes = await GetAsync("/scenes");
        if (groups != null)
            Groups = groups.Where(g => (string?)g.Value?["type"] is "Room" or "Zone")
                .Select(g => new Group(g.Key, (string?)g.Value!["name"] ?? g.Key, (string)g.Value!["type"]!,
                    g.Value["lights"]?.AsArray().Select(l => (string)l!).ToList() ?? new()))
                .ToList();
        if (scenes != null)
            Scenes = scenes.Where(s => (string?)s.Value?["type"] == "GroupScene" && s.Value?["group"] != null
                                       && !((string?)s.Value["name"] ?? "").Contains("recover", StringComparison.OrdinalIgnoreCase))
                .Select(s => new Scene(s.Key, (string)s.Value!["name"]!, (string)s.Value["group"]!))
                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        if (scenes != null)
            _sceneVersion = scenes.ToDictionary(s => s.Key, s => (string?)s.Value?["lastupdated"] ?? "");
    }

    /// <summary>The average color of each Hue scene (for the small swatch in the Scenes window), read once per scene version.</summary>
    public Dictionary<string, string> Swatches { get; } = new();
    private readonly Dictionary<string, string> _swatchVersion = new();
    private Dictionary<string, string> _sceneVersion = new();

    public async Task LoadSwatchesAsync()
    {
        foreach (var s in Scenes)
        {
            var version = _sceneVersion.GetValueOrDefault(s.Id) ?? "";
            if (_swatchVersion.GetValueOrDefault(s.Id) == version && Swatches.ContainsKey(s.Id)) continue;
            var detail = await GetAsync("/scenes/" + s.Id);
            if (detail?["lightstates"] is not JsonObject states) continue;
            var colors = new List<System.Drawing.Color>();
            foreach (var (_, st) in states)
            {
                if ((bool?)st?["on"] != true) continue;
                if (st["xy"] is JsonArray xy) colors.Add(Art.FromXy((double)xy[0]!, (double)xy[1]!));
                else if ((int?)st["ct"] is { } ct) colors.Add(Art.FromCt(ct));
            }
            Swatches[s.Id] = colors.Count == 0 ? "#333333" : Art.Hex(Art.Average(colors));
            _swatchVersion[s.Id] = version;
        }
    }

    /// <summary>Reads the state of every light.</summary>
    public async Task<bool> LoadLightsAsync()
    {
        var lights = await GetAsync("/lights");
        if (lights == null) return false;
        var map = new Dictionary<string, LightState>();
        foreach (var (id, v) in lights)
        {
            var st = v?["state"];
            if (st == null) continue;
            var xy = st["xy"] as JsonArray;
            map[id] = new LightState(
                (bool?)st["on"] ?? false,
                (int?)st["bri"] ?? -1,
                xy != null ? (double)xy[0]! : 0, xy != null ? (double)xy[1]! : 0,
                xy != null,
                (bool?)st["reachable"] ?? true,
                (string?)st["colormode"] ?? (xy != null ? "xy" : "ct"),
                (int?)st["ct"] ?? 366);
        }
        Lights = map;
        return true;
    }

    /// <summary>Finds bridges on the network through Philips' discovery service.</summary>
    public static async Task<List<string>> DiscoverAsync()
    {
        try
        {
            var list = JsonNode.Parse(await Http.GetStringAsync("https://discovery.meethue.com"))!.AsArray();
            return list.Select(b => (string)b!["internalipaddress"]!).ToList();
        }
        catch (Exception e) { Log.Write("hue discover: " + e.Message); return new(); }
    }

    /// <summary>Asks a bridge for an app key; works only within 30 s after its link button was pressed.</summary>
    public async Task<string?> PairAsync(string ip)
    {
        try
        {
            using var body = new StringContent("{\"devicetype\":\"streamdeck_hue#pc\"}", Encoding.UTF8, "application/json");
            using var r = await Http.PostAsync($"http://{ip}/api", body);
            var n = JsonNode.Parse(await r.Content.ReadAsStringAsync())!.AsArray();
            if ((string?)n[0]?["success"]?["username"] is { Length: > 0 } key)
            {
                Info = new BridgeInfo { Ip = ip, Key = key };
                Info.Save();
                Log.Write("paired with " + ip);
                return null;
            }
            return (string?)n[0]?["error"]?["description"] ?? "No answer from the bridge";
        }
        catch (Exception e) { return e.Message; }
    }

    public void Forget()
    {
        Info = new BridgeInfo();
        Info.Save();
    }
}
