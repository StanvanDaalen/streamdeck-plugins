using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace HueControl;

/// <summary>A room or zone in stream light: how it was before, to put it back like that.</summary>
internal sealed class StreamEntry
{
    public Dictionary<string, SavedLight> Before { get; set; } = new();
    /// <summary>The scene each room and zone had, by its id.</summary>
    public Dictionary<string, string> Scenes { get; set; } = new();
    /// <summary>The white each lamp has now, in mired: the White dial can change it.</summary>
    public Dictionary<string, int> White { get; set; } = new();
    /// <summary>The white and brightness from the settings, in mired and percent.</summary>
    public int Mired { get; set; }
    public int Percent { get; set; }
    /// <summary>The bridge needs a moment: until then the lamps count as being in stream light.</summary>
    [JsonIgnore] public DateTime QuietUntil = DateTime.MinValue;
    /// <summary>On the way back: the key is already off.</summary>
    [JsonIgnore] public bool Ending;
}

/// <summary>
/// The Stream Light key: white light for the camera, and back to exactly how every lamp was. Kept in
/// %APPDATA%\StanHue\stream.json, so it can also go back after Stream Deck or the PC restarted.
/// A lamp that got another color or scene in the meantime is no longer part of it: it stays as you put it. A lamp that
/// was only switched off stays in it, but is not switched on again.
/// </summary>
internal sealed class StreamLight
{
    private static string FilePath => Path.Combine(BridgeInfo.Dir, "stream.json");

    private readonly Dictionary<string, StreamEntry> _on;

    private StreamLight(Dictionary<string, StreamEntry> on) => _on = on;

    public static StreamLight Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Dictionary<string, StreamEntry?>>(File.ReadAllText(FilePath)) is { } all)
                return new(all.Where(x => x.Value is { Before.Count: > 0, Scenes: not null, White: not null } e && e.Before.Values.All(l => l != null)).ToDictionary(x => x.Key, x => x.Value!));
        }
        catch (Exception e) { Log.Write("stream.json: " + e.Message); }
        return new(new());
    }

    /// <summary>Written beside it first: a PC that stops halfway does not lose how the lights were.</summary>
    private bool Save()
    {
        try
        {
            Directory.CreateDirectory(BridgeInfo.Dir);
            File.WriteAllText(FilePath + ".new", JsonSerializer.Serialize(_on));
            File.Move(FilePath + ".new", FilePath, true);
            return true;
        }
        catch (Exception e) { Log.Write("save stream light: " + e.Message); return false; }
    }

    public StreamEntry? Of(Group g) => _on.GetValueOrDefault(g.Id);

    /// <summary>The key is on: at least one of its lamps still gives the stream light.</summary>
    public bool Active(Group g, Bridge b) => Of(g) is { Ending: false } e && (DateTime.UtcNow < e.QuietUntil || e.Before.Keys.Any(l => Shows(e, l, b)));

    private static bool Shows(StreamEntry e, string lamp, Bridge b)
    {
        if (!b.IsLamp(lamp) || b.Lights[lamp] is not { On: true } l) return false;
        return Same(e, lamp, l);
    }

    /// <summary>The white of the stream light; how bright it is does not matter, so it may be dimmed.</summary>
    private static bool Same(StreamEntry e, string lamp, LightState l)
    {
        int mired = e.White.GetValueOrDefault(lamp, e.Mired);
        if (l.HasCt && l.Mode == "ct") return Math.Abs(l.Ct - mired) <= 12;
        if (l.HasCt && l.Color) return false;
        if (!l.Color) return true;
        var (x, y) = Art.ToXy(Art.FromCt(mired));
        return Math.Abs(l.X - x) < 0.04 && Math.Abs(l.Y - y) < 0.04;
    }

    /// <summary>The lamps to put back: those that still give the stream light.</summary>
    public List<string> Left(Group g, Bridge b) => Of(g) is not { } e ? new()
        : e.Before.Keys.Where(l => b.IsLamp(l) && (DateTime.UtcNow < e.QuietUntil || Shows(e, l, b))).ToList();

    /// <summary>
    /// Remembers how these lamps are. One that was still remembered and is now off keeps the color from then: what
    /// it has now is the stream light. False when it could not be written down.
    /// </summary>
    public bool Begin(Group g, Dictionary<string, SavedLight> lamps, Dictionary<string, string> scenes, int mired, int percent)
    {
        var old = Of(g);
        foreach (var (id, l) in lamps)
            if (!l.On && old?.Before.GetValueOrDefault(id) is { } was) lamps[id] = new SavedLight { On = false, Bri = was.Bri, Xy = was.Xy, Ct = was.Ct };
        _on[g.Id] = new StreamEntry { Before = lamps, Scenes = scenes, Mired = mired, Percent = percent, QuietUntil = DateTime.UtcNow + TimeSpan.FromSeconds(4) };
        if (Save()) return true;
        if (old == null) _on.Remove(g.Id); else _on[g.Id] = old;
        return false;
    }

    /// <summary>Another white, from the settings or the White dial: still the stream light.</summary>
    public void Follow(IReadOnlyCollection<string> lamps, int mired)
    {
        bool change = false;
        foreach (var e in _on.Values)
            foreach (var l in e.Before.Keys.Where(lamps.Contains))
            {
                e.White[l] = mired;
                e.QuietUntil = DateTime.UtcNow + TimeSpan.FromSeconds(4);
                change = true;
            }
        if (change) Save();
    }

    /// <summary>
    /// These lamps go back. When another Stream Light key gave them its light before this one, they are in that light again.
    /// </summary>
    public void Returned(Group g, Dictionary<string, SavedLight> before)
    {
        foreach (var e in _on.Where(x => x.Key != g.Id).Select(x => x.Value))
            foreach (var (l, was) in before)
                if (e.Before.ContainsKey(l) && was is { On: true, Ct: { } ct } && Math.Abs(ct - e.Mired) <= 12)
                {
                    e.White[l] = ct;
                    e.QuietUntil = DateTime.UtcNow + TimeSpan.FromSeconds(4);
                }
        Save();
    }

    public void End(Group g) { if (_on.Remove(g.Id)) Save(); }

    /// <summary>These lamps got a color or a scene from this plugin.</summary>
    public void Leave(IReadOnlyCollection<string> lamps)
    {
        bool change = false;
        foreach (var (id, e) in _on.ToList())
        {
            foreach (var l in e.Before.Keys.Where(lamps.Contains).ToList()) change |= e.Before.Remove(l);
            if (e.Before.Count == 0) _on.Remove(id);
        }
        if (change) Save();
    }

    /// <summary>After each reading of the lights: lamps that got something else some other way.</summary>
    public void Watch(Bridge b)
    {
        bool change = false;
        foreach (var (id, e) in _on.ToList())
        {
            if (DateTime.UtcNow < e.QuietUntil) continue;
            foreach (var l in e.Before.Keys.Where(l => b.Lights.GetValueOrDefault(l) is { On: true, Reachable: true } now && !Same(e, l, now)).ToList()) change |= e.Before.Remove(l);
            if (e.Before.Count == 0) _on.Remove(id);
        }
        if (change) Save();
    }

    /// <summary>What a lamp gets: a white, or for one without whites the color that looks like it.</summary>
    public static JsonObject Light(LightState l, int mired, int percent)
    {
        var body = new JsonObject { ["on"] = true, ["bri"] = Math.Clamp((int)Math.Round(percent / 100.0 * 254), 1, 254), ["transitiontime"] = 4 };
        if (l.HasCt) body["ct"] = mired;
        else if (l.Color) { var (x, y) = Art.ToXy(Art.FromCt(mired)); body["xy"] = new JsonArray(x, y); }
        return body;
    }

    /// <summary>Whether a lamp is as it was.</summary>
    public static bool Back(SavedLight want, LightState now)
    {
        if (now.On != want.On) return false;
        if (!now.On) return true; // the bridge does not take a color for a lamp that is off
        return Math.Abs(now.Bri - want.Bri) <= 3 && (want.Xy is { Length: 2 } xy ? Math.Abs(now.X - xy[0]) < 0.015 && Math.Abs(now.Y - xy[1]) < 0.015
            : want.Ct is not { } ct || !now.HasCt || Math.Abs(now.Ct - ct) <= 4);
    }
}
