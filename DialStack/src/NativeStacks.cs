using System.Text.Json.Nodes;

namespace DialStack;

internal sealed record NativeDial(string Action, string Name, JsonObject Settings);
internal sealed record UsedDial(string Action, string Name, string Plugin, string PluginName);
internal sealed record NativeStack(string Key, string Where, List<NativeDial> Dials);

/// <summary>
/// Stream Deck's own Dial Stacks, read from its profiles, so their dials can be taken over with all their settings.
/// Only reads; the original stack stays as it is.
/// </summary>
internal static class NativeStacks
{
    private static readonly string Root = Environment.GetEnvironmentVariable("STAN_DIALSTACK_PROFILES")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "ProfilesV3");

    public static List<NativeStack> Read()
    {
        var found = new List<NativeStack>();
        if (!Directory.Exists(Root)) return found;
        foreach (var profile in Directory.GetDirectories(Root, "*.sdProfile"))
        {
            if (Json(Path.Combine(profile, "manifest.json")) is not { } top || !Directory.Exists(Path.Combine(profile, "Profiles"))) continue;
            var pages = (top["Pages"]?["Pages"] as JsonArray ?? new()).Select(p => (string?)p ?? "").ToList();
            foreach (var page in Directory.GetDirectories(Path.Combine(profile, "Profiles")))
            {
                if (Json(Path.Combine(page, "manifest.json")) is not { } m) continue;
                var id = Path.GetFileName(page);
                int number = pages.FindIndex(p => p.Equals(id, StringComparison.OrdinalIgnoreCase)) + 1;
                foreach (var c in (m["Controllers"] as JsonArray ?? new()).OfType<JsonObject>().Where(c => (string?)c["Type"] == "Encoder"))
                    foreach (var (at, a) in c["Actions"] as JsonObject ?? new())
                    {
                        if ((string?)a?["UUID"] != "com.elgato.streamdeck.dial.stack" || a["Actions"] is not JsonArray list) continue;
                        var dials = list.OfType<JsonObject>().Select(d => new NativeDial((string?)d["UUID"] ?? "", (string?)d["Name"] ?? "?", d["Settings"] as JsonObject ?? new())).ToList();
                        if (dials.Count == 0) continue;
                        int dial = int.TryParse(at.Split(',')[0], out var n) ? n + 1 : 1;
                        found.Add(new($"{Path.GetFileName(profile)}/{id}/{at}", $"{(string?)top["Name"]} · {(number > 0 ? "page " + number : "folder")} · dial {dial}", dials));
                    }
            }
        }
        return found.OrderBy(f => f.Where, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Every kind of dial that is on a dial or in a Dial Stack somewhere, with the plugin it belongs to.</summary>
    public static List<UsedDial> Dials()
    {
        var found = new Dictionary<string, UsedDial>();
        if (!Directory.Exists(Root)) return [];
        foreach (var file in Directory.EnumerateFiles(Root, "manifest.json", SearchOption.AllDirectories))
            foreach (var c in (Json(file)?["Controllers"] as JsonArray ?? new()).OfType<JsonObject>().Where(c => (string?)c["Type"] == "Encoder"))
                foreach (var (_, a) in c["Actions"] as JsonObject ?? new())
                    foreach (var d in (a?["Actions"] as JsonArray ?? new()).Prepend(a?.DeepClone()).OfType<JsonObject>())
                        if ((string?)d["UUID"] is { } id && (string?)d["Plugin"]?["UUID"] is { } plugin)
                            found.TryAdd(id, new(id, (string?)d["Name"] ?? id, plugin, (string?)d["Plugin"]?["Name"] ?? plugin));
        return found.Values.ToList();
    }

    private static JsonObject? Json(string path)
    {
        try
        {
            // Stream Deck may be writing it at this moment.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            return JsonNode.Parse(reader.ReadToEnd()) as JsonObject;
        }
        catch { return null; }
    }
}
