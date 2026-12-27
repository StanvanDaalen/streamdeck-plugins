using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace HueControl;

/// <summary>What one light does in a scene you saved from your lights.</summary>
internal sealed class SavedLight
{
    public bool On { get; set; }
    public int Bri { get; set; } = 254;
    public double[]? Xy { get; set; }
    public int? Ct { get; set; }

    [JsonIgnore] public bool HasColor => Xy is { Length: 2 } || Ct != null;
    [JsonIgnore] public Color Shown => Xy is { Length: 2 } xy ? Art.FromXy(xy[0], xy[1]) : Art.FromCt(Ct ?? 366);

    /// <summary>The command that puts a lamp like this.</summary>
    public JsonObject Body(int transition)
    {
        var body = new JsonObject { ["on"] = On, ["transitiontime"] = transition };
        if (!On) return body;
        body["bri"] = Math.Clamp(Bri, 1, 254);
        if (Xy is { Length: 2 } xy) body["xy"] = new JsonArray(xy[0], xy[1]);
        else if (Ct is { } ct) body["ct"] = ct;
        return body;
    }

    /// <summary>A lamp as it is now.</summary>
    public static SavedLight From(LightState l) => new()
    {
        On = l.On, Bri = l.Bri,
        Xy = l.Mode == "ct" || !l.Color ? null : new[] { Math.Round(l.X, 4), Math.Round(l.Y, 4) },
        Ct = l.Mode == "ct" ? l.Ct : null,
    };
}

/// <summary>
/// A scene made in this plugin (not in the Hue app): one color for the whole room, or the lights as they were when you
/// saved it. Kept in %APPDATA%\StanHue\scenes.json and shared by every Hue dial.
/// </summary>
internal sealed class OwnScene
{
    public string Id { get; set; } = "own:" + Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    /// <summary>"color": one color on the room of the dial that uses it; "lights": each light as saved.</summary>
    public string Kind { get; set; } = "color";
    public string Color { get; set; } = "#FFB46B";
    /// <summary>Brightness in percent (color scenes).</summary>
    public int Percent { get; set; } = 80;
    public Dictionary<string, SavedLight> Lights { get; set; } = new();

    [JsonIgnore] public bool IsColor => Kind != "lights";
}

internal static class OwnScenes
{
    private static readonly string FilePath = Path.Combine(BridgeInfo.Dir, "scenes.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static List<OwnScene> All { get; private set; } = Load();

    private static List<OwnScene> Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<OwnScene>>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) { Log.Write("scenes.json: " + e.Message); }
        return new();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(BridgeInfo.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(All, Json));
        }
        catch (Exception e) { Log.Write("save scenes: " + e.Message); }
    }

    public static OwnScene? Find(string? id) => All.FirstOrDefault(s => s.Id == id);

    /// <summary>Adds or changes a scene; for "lights" the lights of <paramref name="g"/> are saved as they are now.</summary>
    public static OwnScene Put(JsonObject p, Group? g, Bridge bridge)
    {
        var id = (string?)p["id"];
        var s = Find(id) ?? new OwnScene();
        s.Name = ((string?)p["name"])?.Trim() is { Length: > 0 } n ? n : "My scene";
        s.Kind = (string?)p["kind"] == "lights" ? "lights" : "color";
        if ((string?)p["color"] is { Length: 7 } c && c[0] == '#') s.Color = c.ToUpperInvariant();
        if (p["percent"] is JsonValue v && v.TryGetValue<int>(out var pct)) s.Percent = Math.Clamp(pct, 1, 100);
        // Saving the lights again only when asked: editing the name keeps what was saved.
        if (s.Kind == "lights" && g != null && (s.Lights.Count == 0 || (bool?)p["capture"] == true))
        {
            s.Lights = new();
            foreach (var id2 in g.Lights)
                if (bridge.Lights.GetValueOrDefault(id2) is { Lamp: true } l) s.Lights[id2] = SavedLight.From(l);
            var colors = s.Lights.Values.Where(x => x.On).Select(x => x.Shown);
            s.Color = Art.Hex(Art.Average(colors));
        }
        if (Find(s.Id) == null) All.Add(s);
        Save();
        return s;
    }

    public static void Delete(string id)
    {
        All.RemoveAll(s => s.Id == id);
        Save();
    }

    /// <summary>Puts the scene on these lamps: one color, or every saved lamp as it was.</summary>
    public static async Task RecallAsync(OwnScene s, IReadOnlyCollection<string> lamps, Bridge bridge)
    {
        if (s.IsColor)
        {
            var (x, y) = Art.ToXy(ColorTranslator.FromHtml(s.Color));
            await bridge.SetLampsAsync(lamps, new JsonObject
            {
                ["on"] = true, ["xy"] = new JsonArray(x, y),
                ["bri"] = Math.Clamp((int)Math.Round(s.Percent / 100.0 * 254), 1, 254), ["transitiontime"] = 4,
            });
            return;
        }
        // Each light on its own: a bridge takes about ten of these a second, plenty for a room.
        await Task.WhenAll(s.Lights.Where(kv => lamps.Contains(kv.Key)).Select(kv => bridge.SetLightAsync(kv.Key, kv.Value.Body(4))));
    }
}
