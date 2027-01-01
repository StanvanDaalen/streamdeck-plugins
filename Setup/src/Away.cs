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

    /// <summary>Your icon, with orange while you are away.</summary>
    public static string Key(bool on, Look look)
    {
        using var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) Draw(g, 144, on, look);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    public static void Draw(Graphics g, float size, bool on, Look look) => Icon(g, look.Icon, Back(g, size, on, look));

    /// <summary>The key without its icon; says what color goes on it.</summary>
    public static Color Back(Graphics g, float size, bool on, Look look)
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
        return ink;
    }

    /// <summary>The icons to choose from, in a box of 24x24 (Material Design Icons, Apache 2.0): the setting "icon", without one or with
    /// another word the first. Keep in step with ICON in away.html. Only M, L, C and Z with fixed places.</summary>
    private static readonly Dictionary<string, string> Icons = new()
    {
        ["walk"] = "M14.12 10L19 10L19 8.2L15.38 8.2L13.38 4.87C13.08 4.37 12.54 4.03 11.92 4.03C11.74 4.03 11.58 4.06 11.42 4.11L6 5.8L6 11L7.8 11L7.8 7.33L9.91 6.67L6 22L7.8 22L10.67 13.89L13 17L13 22L14.8 22L14.8 15.59L12.31 11.05L13.04 8.18M14 3.8C15 3.8 15.8 3 15.8 2C15.8 1 15 0.2 14 0.2C13 0.2 12.2 1 12.2 2C12.2 3 13 3.8 14 3.8Z",
        ["chair"] = "M22 10L22 13L19 13L19 10L22 10M2 13L5 13L5 10L2 10L2 13M17 5C17 3.9 16.1 3 15 3L9 3C7.9 3 7 3.9 7 5L7 13L17 13L17 5M7 15L6 15L6 17L11 17L11 18L7 22L9.8 22L12 19.8L14.2 22L17 22L13 18L13 17L18 17L18 15L7 15Z",
        ["door"] = "M13.34 8.17C12.41 8.17 11.65 7.4 11.65 6.47C11.65 5.54 12.41 4.78 13.34 4.78C14.28 4.78 15.04 5.54 15.04 6.47C15.04 7.4 14.28 8.17 13.34 8.17M10.3 19.93L4.37 18.75L4.71 17.05L8.86 17.9L10.21 11.04L8.69 11.64L8.69 14.5L7 14.5L7 10.54L11.4 8.67L12.07 8.59C12.67 8.59 13.17 8.93 13.5 9.44L14.36 10.79C15.04 12 16.39 12.82 18 12.82L18 14.5C16.14 14.5 14.44 13.67 13.34 12.4L12.84 14.94L14.61 16.63L14.61 23L12.92 23L12.92 17.9L11.14 16.21L10.3 19.93M21 23L19 23L19 3L6 3L6 16.11L4 15.69L4 1L21 1L21 23M6 23L4 23L4 19.78L6 20.2L6 23Z",
        ["moon"] = "M17.75 4.09L15.22 6.03L16.13 9.09L13.5 7.28L10.87 9.09L11.78 6.03L9.25 4.09L12.44 4L13.5 1L14.56 4L17.75 4.09M21.25 11L19.61 12.25L20.2 14.23L18.5 13.06L16.8 14.23L17.39 12.25L15.75 11L17.81 10.95L18.5 9L19.19 10.95L21.25 11M18.97 15.95C19.8 15.87 20.69 17.05 20.16 17.8C19.84 18.25 19.5 18.67 19.08 19.07C15.17 23 8.84 23 4.94 19.07C1.03 15.17 1.03 8.83 4.94 4.93C5.34 4.53 5.76 4.17 6.21 3.85C6.96 3.32 8.14 4.21 8.06 5.04C7.79 7.9 8.75 10.87 10.95 13.06C13.14 15.26 16.1 16.22 18.97 15.95M17.33 17.97C14.5 17.81 11.7 16.64 9.53 14.5C7.36 12.31 6.2 9.5 6.04 6.68C3.23 9.82 3.34 14.64 6.35 17.66C9.37 20.67 14.19 20.78 17.33 17.97Z",
    };

    /// <summary>The icon, in the middle of a 144x144 box.</summary>
    public static void Icon(Graphics g, string name, Color color)
    {
        using var path = new GraphicsPath { FillMode = FillMode.Winding };
        PointF at = default;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(Icons.GetValueOrDefault(name) ?? Icons["walk"], "([MLCZ])([^MLCZ]*)"))
        {
            var n = m.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => 33 + 3.25f * float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (n.Length == 0) { path.CloseFigure(); continue; }
            var to = new PointF(n[^2], n[^1]);
            if (m.Groups[1].Value == "M") path.StartFigure();
            else if (n.Length == 6) path.AddBezier(at, new(n[0], n[1]), new(n[2], n[3]), to);
            else path.AddLine(at, to);
            at = to;
        }
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }
}
