using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using StanRemote;

namespace SetupKey;

/// <summary>
/// The Be Right Back key: one press asks the other plugins to mute, deafen, pause and look away; the next press puts back
/// only what they changed. What to put back is kept in away.json, so it survives a restart. All these keys share one state.
/// </summary>
internal static class Away
{
    /// <summary>The parts and the plugin that does each. Keep in step with PARTS in away.html. On unless a key turns one off.</summary>
    private static readonly (string Part, string Plugin)[] Parts =
        { ("mic", "discord"), ("deafen", "discord"), ("music", "spotify"), ("series", "volume"), ("camera", "camera") };
    /// <summary>These came later: off until a key turns them on, so existing keys keep doing what they did.</summary>
    private static readonly (string Part, string Plugin)[] Extra = { ("video", "discord"), ("share", "discord") };
    /// <summary>What to do in OBS while live, by the name it has there; empty is nothing. The setting and what OBS Control calls it.</summary>
    private static readonly (string Setting, string Name)[] Obs = { ("obsScene", "scene"), ("obsMic", "mic"), ("obsCamera", "camera"), ("obsWith", "with") };
    private static readonly string FilePath = Path.Combine(Store.Dir, "away.json");
    /// <summary>For a test with plugins that are not real: goes before their names.</summary>
    private static readonly string Prefix = Environment.GetEnvironmentVariable("STAN_SETUP_PLUGINS") ?? "";

    /// <summary>You are away; stays true until everything is back.</summary>
    public static bool On { get; private set; }
    /// <summary>What went wrong the last time, one line each, for the panel.</summary>
    public static string Message { get; private set; } = "";
    /// <summary>Per plugin what it wants to hear to put things back.</summary>
    private static readonly Dictionary<string, JsonObject> Undo = new();
    /// <summary>Coming back failed for a part of it: the next press is the last try.</summary>
    private static bool _retry;

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath) || JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject o) return;
            foreach (var (plugin, undo) in o["undo"] as JsonObject ?? new())
                if (undo is JsonObject u) Undo[plugin] = (JsonObject)u.DeepClone();
            _retry = (bool?)o["retry"] ?? false;
            On = true;
        }
        catch (Exception e) { Log.Write("away.json: " + e.Message); }
    }

    private static void Save()
    {
        try
        {
            if (!On) { File.Delete(FilePath); return; }
            Directory.CreateDirectory(Store.Dir);
            var undo = new JsonObject();
            foreach (var (plugin, u) in Undo) undo[plugin] = u.DeepClone();
            File.WriteAllText(FilePath + ".new", new JsonObject { ["retry"] = _retry, ["undo"] = undo }.ToJsonString());
            File.Move(FilePath + ".new", FilePath, true);
        }
        catch (Exception e) { Log.Write("away.json: " + e.Message); }
    }

    /// <summary>Goes away or comes back. False when something did not work.</summary>
    public static Task<bool> Toggle(JsonObject settings) => On ? Back() : Go(settings);

    private static async Task<bool> Go(JsonObject settings)
    {
        bool Wanted(string part) => settings[part] is not JsonValue v || !v.TryGetValue(out bool on) || on;
        var said = new List<string>();
        int done = 0;
        Undo.Clear();
        _retry = false;
        On = true;
        bool Chosen(string part) => settings[part] is JsonValue v && v.TryGetValue(out bool on) && on;
        var questions = Parts.Where(p => Wanted(p.Part)).Concat(Extra.Where(p => Chosen(p.Part))).GroupBy(p => p.Plugin).ToDictionary(g => g.Key,
            g => new JsonObject { ["cmd"] = "away", ["parts"] = new JsonArray(g.Select(p => (JsonNode)p.Part).ToArray()) });
        var obs = new JsonObject { ["cmd"] = "away" };
        foreach (var (setting, name) in Obs)
            if (settings[setting] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 && (name != "with" || obs["camera"] != null)) obs[name] = s;
        if (obs.Count > 1) questions["obs"] = obs;
        var asked = questions.Select(async g =>
        {
            var reply = await Ask(g.Key, g.Value, g.Key == "discord" ? 12 : 8);
            lock (Undo)
            {
                if (reply == null) return; // not installed, or it does not run
                if (Error(reply) is { } error) { said.Add($"{Name(g.Key)}: {error}"); return; }
                done++;
                if (reply["say"] is { } say) said.Add($"{Name(g.Key)}: {say}");
                if (reply["undo"] is JsonObject { Count: > 0 } undo) { Undo[g.Key] = (JsonObject)undo.DeepClone(); Save(); }
            }
        }).ToList();
        await Task.WhenAll(asked);
        // Nobody did anything: you are not away, whatever the key would say.
        if (done == 0)
        {
            On = false;
            if (said.Count == 0) said.Add(asked.Count == 0 ? "Turn on at least one part" : "None of the plugins for this key is running");
        }
        Save();
        return Report("away", said);
    }

    private static async Task<bool> Back()
    {
        var said = new List<string>();
        await Task.WhenAll(Undo.ToList().Select(async u =>
        {
            var reply = await Ask(u.Key, new JsonObject { ["cmd"] = "back", ["undo"] = u.Value.DeepClone() }, u.Key == "discord" ? 19 : 8);
            lock (Undo)
            {
                var error = reply == null ? "is not running" : Error(reply);
                if (error == null)
                {
                    Undo.Remove(u.Key);
                    Save();
                    if (reply!["say"] is { } say) said.Add($"{Name(u.Key)}: {say}");
                }
                else said.Add($"{Name(u.Key)}: {error}");
            }
        }));
        // What failed may work in a moment (Discord was closed). A second failure ends it, so the key never stays stuck.
        if (Undo.Count > 0 && !_retry) _retry = true;
        else { Undo.Clear(); _retry = false; On = false; }
        Save();
        return Report("back", said);
    }

    private static bool Report(string what, List<string> said)
    {
        Message = string.Join("\n", said);
        Log.Write($"{what}: {(said.Count == 0 ? "ok" : string.Join(", ", said))}{(On ? ", to put back: " + string.Join(" ", Undo.Keys) : "")}");
        return said.Count == 0;
    }

    private static string? Error(JsonObject reply) => reply["error"] is { } e ? e.ToString() : null;

    private static string Name(string plugin) => plugin switch
        { "discord" => "Discord Control", "spotify" => "Spotify", "volume" => "Volume & Launcher", "obs" => "OBS Control", _ => "Camera Control" };

    private static async Task<JsonObject?> Ask(string plugin, JsonObject question, int seconds = 8)
    {
        try { return await Remote.Ask(Prefix + plugin, question, seconds); }
        catch (Exception e) { Log.Write($"{plugin}: {e.Message}"); return new JsonObject { ["error"] = "gave no clear answer" }; }
    }

    /// <summary>The parts whose plugin answers now, and what there is in OBS (null without OBS Control), for the panel.</summary>
    public static async Task<(JsonArray Here, JsonObject? Obs)> Here()
    {
        var obs = Ask("obs", new JsonObject { ["cmd"] = "list" }, 3);
        var plugins = Parts.Select(p => p.Plugin).Distinct().ToList();
        var replies = await Task.WhenAll(plugins.Select(p => Ask(p, new JsonObject { ["cmd"] = "list" }, 3)));
        return (new JsonArray(Parts.Concat(Extra).Where(p => replies[plugins.IndexOf(p.Plugin)] != null).Select(p => (JsonNode)p.Part).ToArray()), await obs);
    }

    // ---------- drawing ----------

    private static readonly Color Orange = Color.FromArgb(0xC9, 0x8A, 0x1B), Grey = Color.FromArgb(0x34, 0x37, 0x3E);

    /// <summary>A cup, with orange while you are away.</summary>
    public static string Key(bool on, Look look)
    {
        using var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) Draw(g, 144, on, look);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    public static void Draw(Graphics g, float size, bool on, Look look)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(size / 144, size / 144);
        var ink = Color.White;
        switch (look.Style)
        {
            case Look.Plain: g.Clear(on ? Orange : Grey); break;
            case "icon": if (on) ink = Orange; break;
            case "color":
                var back = look.Color ?? Grey;
                ink = Look.Ink(back);
                Art.Plate(g, back, on ? ink : null);
                break;
            default: if (on) Art.Plate(g, Orange, null); else Art.Tile(g, Orange, 60); break;
        }
        Cup(g, ink);
    }

    /// <summary>The cup, in the middle of a 144x144 box.</summary>
    public static void Cup(Graphics g, Color color)
    {
        using var pen = new Pen(color, 5.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var edge = new Pen(color, 2f) { LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        using var cup = new GraphicsPath();
        cup.AddLine(42, 62, 86, 62);
        cup.AddArc(50, 63, 36, 36, 0, 90);
        cup.AddArc(42, 63, 36, 36, 90, 90);
        cup.CloseFigure();
        g.FillPath(brush, cup);
        g.DrawPath(edge, cup);
        using var ear = new GraphicsPath();
        ear.AddLine(88, 68, 91.5f, 68);
        ear.AddArc(83, 68, 17, 17, -90, 180);
        ear.AddLine(91.5f, 85, 86, 85);
        g.DrawPath(pen, ear);
        g.DrawLine(pen, 56, 45.5f, 56, 52.5f);
        g.DrawLine(pen, 72, 45.5f, 72, 52.5f);
    }
}
