using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DialStack;

/// <summary>
/// The dials of every other plugin that is installed. Most plugins say in their manifest which dials they have. Plugins
/// from the Marketplace often have a protected manifest: that stays closed. Their dials are known from their translation
/// file or because one is used somewhere in a profile, and the layout and settings panel are picked from their files.
/// </summary>
internal static class OtherPlugins
{
    private const string Own = "com.stan.dialstack";
    private static readonly JsonDocumentOptions Loose = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>This plugin's own folder: Stream Deck only loads layouts and pictures from there.</summary>
    private static readonly string Home = Environment.GetEnvironmentVariable("STAN_DIALSTACK_HOME")
        ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    public static readonly string Plugins = Path.GetFullPath(Environment.GetEnvironmentVariable("STAN_DIALSTACK_PLUGINS") ?? Path.Combine(Home, ".."));

    public static string HostPage => Path.Combine(Home, "host.html");
    public static string Dir(string plugin) => Path.Combine(Plugins, plugin + ".sdPlugin");

    /// <summary>The manifest, or null when it is protected or not there.</summary>
    public static JsonObject? Manifest(string plugin) => Json(Path.Combine(Dir(plugin), "manifest.json"));

    private static JsonObject? Json(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            return reader.Peek() is '{' or ' ' or '\r' or '\n' or '\t' or '/' ? JsonNode.Parse(reader.ReadToEnd(), null, Loose) as JsonObject : null;
        }
        catch { return null; }
    }

    // ---------- which dials there are ----------

    public static List<Kind> Find(ISet<string> skip)
    {
        var found = new Dictionary<string, Kind>();
        if (!Directory.Exists(Plugins)) return [];
        var closed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.GetDirectories(Plugins, "*.sdPlugin"))
        {
            var plugin = Path.GetFileNameWithoutExtension(dir);
            if (plugin == Own || skip.Contains(plugin)) continue;
            try
            {
                if (Manifest(plugin) is { } m)
                {
                    foreach (var a in (m["Actions"] as JsonArray ?? new()).OfType<JsonObject>())
                        if (IsDial(a) && FromManifest(plugin, m, a) is { } kind) found.TryAdd(kind.Action, kind);
                    continue;
                }
                closed.Add(plugin);
                foreach (var (id, text) in Json(Path.Combine(dir, "en.json")) ?? new())
                    if (text is JsonObject t && t["Encoder"] is JsonObject) found.TryAdd(id, Closed(plugin, id, (string?)t["Name"], null));
            }
            catch (Exception e) { Log.Write($"dials of {plugin}: {e.Message}"); }
        }
        foreach (var d in NativeStacks.Dials())
            if (closed.Contains(d.Plugin)) found[d.Action] = Closed(d.Plugin, d.Action, d.Name, d.PluginName);
        return found.Values.ToList();
    }

    /// <summary>A dial that is in a stack, also when it was not found (now): then its plugin is not installed.</summary>
    public static Kind Get(string plugin, string action, string? name)
    {
        try
        {
            if (Manifest(plugin) is { } m && (m["Actions"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(a => (string?)a["UUID"] == action) is { } a
                && FromManifest(plugin, m, a) is { } kind) return kind;
        }
        catch (Exception e) { Log.Write($"manifest of {plugin}: {e.Message}"); }
        return Closed(plugin, action, name, null);
    }

    private static bool IsDial(JsonObject a) =>
        (a["Controllers"] as JsonArray)?.Any(c => (string?)c == "Encoder") == true && a["VisibleInActionsList"]?.GetValueKind() != JsonValueKind.False;

    private static Kind? FromManifest(string plugin, JsonObject m, JsonObject a)
    {
        if ((string?)a["UUID"] is not { } id) return null;
        var name = (string?)a["Name"] ?? id;
        var encoder = a["Encoder"] as JsonObject;
        var state = (a["States"] as JsonArray)?.FirstOrDefault()?["Image"];
        string Icon(params JsonNode?[] paths) => paths.Select(p => Existing(plugin, (string?)p)).FirstOrDefault(p => p != null) is { } hit ? Page(plugin, hit) : "";
        return new Kind(id, plugin, name, (string?)encoder?["layout"] ?? "$X1",
            Existing(plugin, (string?)encoder?["Icon"]) ?? Existing(plugin, (string?)state) ?? Existing(plugin, (string?)a["Icon"]),
            Existing(plugin, (string?)a["PropertyInspectorPath"] ?? (string?)m["PropertyInspectorPath"]) ?? "")
        {
            Other = true,
            Info = new JsonObject
            {
                ["label"] = name, ["category"] = (string?)m["Category"] ?? (string?)m["Name"] ?? plugin,
                ["icon"] = Icon(a["Icon"], state), ["categoryIcon"] = Icon(m["CategoryIcon"], m["Icon"]),
                ["dialIcon"] = Icon(encoder?["Icon"], state, a["Icon"]), ["triggers"] = encoder?["TriggerDescription"]?.DeepClone(),
            },
        };
    }

    private static Kind Closed(string plugin, string action, string? name, string? pluginName)
    {
        var text = Json(Path.Combine(Dir(plugin), "en.json"));
        name ??= (string?)text?[action]?["Name"] ?? action.Split('.')[^1];
        // "com.elgato.volume-controller" is called "Volume Controller" when nothing else is known.
        pluginName ??= (string?)text?["Name"] ?? string.Join(' ', plugin.Split('.')[^1].Split('-', '_').Where(w => w != "").Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
        return new Kind(action, plugin, name, "", null, Panel(plugin, action) ?? "")
        {
            Other = true,
            Info = new JsonObject
            {
                ["label"] = name, ["category"] = pluginName, ["icon"] = "images/action@2x.png", ["categoryIcon"] = "", ["dialIcon"] = "images/action@2x.png",
                ["triggers"] = text?[action]?["Encoder"]?["TriggerDescription"]?.DeepClone(),
            },
        };
    }

    private static string Letters(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static IEnumerable<string> Files(string plugin, string pattern)
    {
        var dir = Dir(plugin);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).Where(f => !f.Contains("node_modules/") && !f.StartsWith("logs/"));
    }

    private static readonly Dictionary<string, List<string>> Panels = new();

    /// <summary>The settings panel that has the name of the action, or the only one there is. A wrong one is worse than none.</summary>
    private static string? Panel(string plugin, string action)
    {
        if (!Panels.TryGetValue(plugin, out var pages))
            Panels[plugin] = pages = Files(plugin, "*.html").Where(f =>
            {
                try { var t = File.ReadAllText(Path.Combine(Dir(plugin), f)); return t.Contains("sdpi", StringComparison.OrdinalIgnoreCase) || t.Contains("connectElgatoStreamDeckSocket"); }
                catch { return false; }
            }).ToList();
        if (pages.Count == 1) return pages[0];
        var last = Letters(action.Split('.')[^1]);
        if (last.Length < 3) return null;
        var hits = pages.Where(p => p[..^5].Split('/').Any(part => Letters(part) == last)).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    // ---------- pictures and layouts ----------

    /// <summary>A file of the plugin by the name it uses itself: often without extension, or "@2x" only.</summary>
    private static string? Existing(string plugin, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 200 || path.StartsWith("data:") || path.Contains('<') || path.Contains("..")) return null;
        try
        {
            path = path.Replace('\\', '/');
            while (path.StartsWith("./")) path = path[2..];
            path = path.TrimStart('/');
            if (Path.IsPathRooted(path)) return null;
            var dir = Dir(plugin);
            if (Path.HasExtension(path) && File.Exists(Path.Combine(dir, path))) return path;
            return path.Contains('/') || !path.Contains(' ') ? new[] { ".svg", "@2x.png", ".png" }.Select(e => path + e).FirstOrDefault(p => File.Exists(Path.Combine(dir, p))) : null;
        }
        catch { return null; }
    }

    /// <summary>The address of a plugin's file for the settings window, which is a page in this plugin's folder.</summary>
    public static string Page(string plugin, string path) => $"../{plugin}.sdPlugin/{path}";

    private static string Copy(string plugin, string path, string? text = null)
    {
        var to = $"bin/other/{plugin}/{path}";
        var full = Path.Combine(Home, to);
        var from = new FileInfo(Path.Combine(Dir(plugin), path));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (text != null) { if (!File.Exists(full) || File.ReadAllText(full) != text) File.WriteAllText(full, text); }
        else if (new FileInfo(full) is var old && (!old.Exists || old.Length != from.Length || old.LastWriteTimeUtc != from.LastWriteTimeUtc)) from.CopyTo(full, true);
        return to;
    }

    /// <summary>The place of this plugin's copy of a picture, or null when it is not a picture file of that plugin.</summary>
    public static string? Picture(string plugin, string? path)
    {
        if (Existing(plugin, path) is not { } file || Path.GetExtension(file).ToLowerInvariant() is not (".svg" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp")) return null;
        try { return Copy(plugin, file); }
        catch (Exception e) { Log.Write($"picture {file} of {plugin}: {e.Message}"); return null; }
    }

    /// <summary>This plugin's copy of a layout, with the stack icon in it, and the items it has.</summary>
    public static (string Path, HashSet<string> Keys)? Layout(string plugin, string layout)
    {
        if (BuiltIn.TryGetValue(layout, out var keys)) return (layout, [.. keys]);
        if (layout.StartsWith('$')) return (layout, ["title", "icon"]);
        if (Existing(plugin, layout) is not { } file || Json(Path.Combine(Dir(plugin), file)) is not { } json || json["items"] is not JsonArray items) return null;
        try
        {
            var used = new HashSet<int>();
            foreach (var item in items.OfType<JsonObject>())
            {
                used.Add(item["zOrder"] is JsonValue z && z.TryGetValue<int>(out var n) ? n : 0);
                foreach (var key in new[] { "value", "background" })
                    if (item[key] is JsonValue v && v.TryGetValue<string>(out var s) && Picture(plugin, s) is { } mine) item[key] = mine;
            }
            var all = items.OfType<JsonObject>().Select(i => (string?)i["key"] ?? "").ToHashSet();
            // Overlapping items with the same zOrder make the whole screen blank.
            items.Add(new JsonObject
            {
                ["key"] = "stackIcon", ["type"] = "pixmap", ["rect"] = new JsonArray(166, 7, 26, 18), ["zOrder"] = Enumerable.Range(0, 700).Select(i => 700 - i).First(i => !used.Contains(i)),
                ["enabled"] = false, ["value"] = "images/stack.svg",
            });
            return (Copy(plugin, file, json.ToJsonString()), all);
        }
        catch (Exception e) { Log.Write($"layout {file} of {plugin}: {e.Message}"); return null; }
    }

    /// <summary>Whether this plugin's copy of a layout shows nothing by itself.</summary>
    public static bool StartsEmpty(string layout) => !layout.StartsWith('$') && Json(Path.Combine(Home, layout))?["items"] is JsonArray items
        && items.OfType<JsonObject>().All(i => (string?)i["key"] == "stackIcon" || i["background"] == null && (i["value"] is not { } v || v.GetValueKind() == JsonValueKind.String && (string?)v == ""));

    /// <summary>Stream Deck's own layouts and what is in them.</summary>
    private static readonly Dictionary<string, string[]> BuiltIn = new()
    {
        ["$X1"] = ["title", "icon"],
        ["$A1"] = ["title", "icon", "value"],
        ["$B1"] = ["title", "icon", "value", "indicator"],
        ["$B2"] = ["title", "icon", "value", "indicator"],
        ["$C1"] = ["title", "icon1", "icon2", "indicator1", "indicator2"],
        ["$A0"] = ["title", "full-canvas", "canvas"],
    };

    private static readonly Dictionary<string, List<(string Path, HashSet<string> Keys)>> Layouts = new();

    /// <summary>The layout that fits what a dial draws, for a plugin whose manifest doesn't tell.</summary>
    public static string Guess(string plugin, string action, IReadOnlyCollection<string> drawn)
    {
        if (!Layouts.TryGetValue(plugin, out var own))
            Layouts[plugin] = own = Files(plugin, "*.json").Select(f => (f, (Json(Path.Combine(Dir(plugin), f))?["items"] as JsonArray)?.OfType<JsonObject>()
                .Select(i => i["key"] is JsonValue v && v.TryGetValue<string>(out var k) ? k : "").Where(k => k != "").ToHashSet() ?? [])).Where(l => l.Item2.Count > 0).ToList();
        var last = Letters(action.Split('.')[^1]);
        return own.Concat(BuiltIn.Select(b => (Path: b.Key, Keys: b.Value.ToHashSet())))
            .OrderBy(l => drawn.Count(d => !l.Keys.Contains(d)))
            .ThenBy(l => Letters(Path.GetFileNameWithoutExtension(l.Path)) == last ? 0 : 1)
            .ThenBy(l => l.Keys.Count(k => !drawn.Contains(k))).First().Path;
    }

    // ---------- settings a plugin keeps for all its dials ----------

    private static string GlobalFile(string plugin) => Path.Combine(Environment.GetEnvironmentVariable("STAN_DIALSTACK_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanDeck"), "dialstack", plugin + ".json");

    public static JsonObject Globals(string plugin) => Json(GlobalFile(plugin)) ?? new();

    public static void SaveGlobals(string plugin, JsonObject settings)
    {
        var path = GlobalFile(plugin);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".new", settings.ToJsonString(), new UTF8Encoding(false));
        File.Move(path + ".new", path, true);
    }
}
