using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PS5Plugin;

/// <summary>Every icon pack Stream Deck knows about, for the Library button in the settings (same as Monitor and Scarlett Switch).</summary>
public static class IconLibrary
{
    private static readonly string[] ImageExtensions = { ".svg", ".png", ".jpg", ".jpeg" };

    public static JsonArray All()
    {
        var result = new JsonArray();
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck");
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Elgato", "StreamDeck");
        foreach (var root in new[] { Path.Combine(data, "IconPacks"), Path.Combine(data, "Plugins", "com.elgato.keycreator.sdPlugin", "static") })
            if (Directory.Exists(root))
                foreach (var dir in Directory.EnumerateDirectories(root, "*.sdIconPack")) AddPack(result, dir);
        var pages = Path.Combine(program, "PageIcons");
        if (Directory.Exists(pages))
            foreach (var dir in Directory.EnumerateDirectories(pages, "*.sdIcons")) AddPageIcons(result, dir);
        return result;
    }

    private static string? PackName(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.TryGetProperty("Name", out var n) ? n.GetString() : null;
        }
        catch { return null; }
    }

    private static JsonObject Icon(string name, string file, string tags = "") => new() { ["n"] = name, ["f"] = file, ["t"] = tags };

    private static IEnumerable<string> Images(string dir) =>
        Directory.EnumerateFiles(dir).Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));

    private static void AddPack(JsonArray result, string dir)
    {
        try
        {
            var iconDir = Path.Combine(dir, "icons");
            var icons = new JsonArray();
            var index = Path.Combine(dir, "icons.json");
            if (File.Exists(index))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(index));
                foreach (var i in doc.RootElement.EnumerateArray())
                {
                    var file = i.TryGetProperty("path", out var p) ? p.GetString() : null;
                    if (string.IsNullOrEmpty(file) || !File.Exists(Path.Combine(iconDir, file))) continue;
                    var tags = i.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array
                        ? string.Join(' ', t.EnumerateArray().Select(x => x.ToString())) : "";
                    icons.Add(Icon(i.TryGetProperty("name", out var n) ? n.GetString() ?? file : file, file, tags));
                }
            }
            else if (Directory.Exists(iconDir))
                foreach (var f in Images(iconDir)) icons.Add(Icon(Path.GetFileNameWithoutExtension(f), Path.GetFileName(f)));
            if (icons.Count > 0)
                result.Add(new JsonObject { ["name"] = PackName(Path.Combine(dir, "manifest.json")) ?? Path.GetFileName(dir), ["dir"] = iconDir, ["icons"] = icons });
        }
        catch (Exception e) { Log.Write("icon pack: " + e.Message); }
    }

    private static void AddPageIcons(JsonArray result, string dir)
    {
        try
        {
            var images = Path.Combine(dir, "Images");
            if (!Directory.Exists(images)) return;
            var icons = new JsonArray();
            foreach (var f in Images(images))
            {
                var name = Regex.Replace(Path.GetFileNameWithoutExtension(f), @"^\d*(Icon)?", "");
                icons.Add(Icon(Regex.Replace(name, "(?<=[a-z0-9])(?=[A-Z])", " "), Path.GetFileName(f)));
            }
            if (icons.Count > 0)
                result.Add(new JsonObject { ["name"] = "Stream Deck: " + (PackName(Path.Combine(dir, "en.json")) ?? Path.GetFileName(dir)), ["dir"] = images, ["icons"] = icons });
        }
        catch (Exception e) { Log.Write("icon pack: " + e.Message); }
    }
}
