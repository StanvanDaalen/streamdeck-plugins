using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// The last picture of every key, and all that a dial showed, in a file, for the first time that its page opens after a start. Stream Deck gives a key the same
/// id every time. Written when the page closes, so a key that changes every second does not keep the disk busy.
/// </summary>
internal static class LastPicture
{
    private sealed class Entry { public string? Now, Saved, Layout, Flat, FlatOf; public JsonObject? Shown; public bool Soon; }

    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanMotion", "last",
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "plugin");
    private static readonly ConcurrentDictionary<string, Entry> All = new();
    private static readonly ConcurrentDictionary<string, bool> Seen = new();

    static LastPicture()
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(Dir))
                    foreach (var f in new DirectoryInfo(Dir).GetFiles().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-60))) f.Delete(); // of keys that are gone
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
    }

    private static string? FileOf(string id) => id.Length is 32 && id.All(char.IsAsciiHexDigit) ? Path.Combine(Dir, id + ".txt") : null;

    /// <summary>For a plugin that goes on while Stream Deck starts again: nothing is on the keys any more.</summary>
    public static void NewDeck() => Seen.Clear();

    /// <summary>What was on the key, when Stream Deck does not know it yet; else null.</summary>
    public static string? First(string id)
    {
        if (!Seen.TryAdd(id, true)) return null;
        if (All.TryGetValue(id, out var known) && known.Now != null) return known.Now;
        if (FileOf(id) is not { } file) return null;
        try
        {
            if (!File.Exists(file)) return null;
            var picture = File.ReadAllText(file);
            if (!picture.StartsWith("data:image/", StringComparison.Ordinal)) return null;
            All.GetOrAdd(id, _ => new()).Saved = picture;
            if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            return picture;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>What is on the key now.</summary>
    public static string? Of(string id) => All.TryGetValue(id, out var entry) ? entry.Now ?? (entry.Saved?.StartsWith("data:image/", StringComparison.Ordinal) == true ? entry.Saved : null) : null;

    /// <summary>The same, in the form that Stream Deck shows the soonest.</summary>
    public static string? Quick(string id) => Of(id) is not { } now ? null : All.TryGetValue(id, out var entry) && entry.FlatOf == now && entry.Flat != null ? entry.Flat : now;

    /// <summary>The page closed: time to make that form.</summary>
    public static void Flatten(string id)
    {
#if !SKIA
        if (Of(id) is not { } now || !All.TryGetValue(id, out var entry) || entry.FlatOf == now) return;
        _ = Task.Run(() => { lock (Turn) { var flat = Flat.Of(now); (entry.Flat, entry.FlatOf) = (flat, now); } });
#endif
    }
#if !SKIA
    private static readonly Lock Turn = new(); // one at a time: it may take a moment, and the PC has better things to do
#endif

    public static void Keep(string id, string? picture)
    {
        var entry = All.GetOrAdd(id, _ => new());
        entry.Now = string.IsNullOrEmpty(picture) ? null : picture;
        SaveSoon(id, entry);
    }

    private static void SaveSoon(string id, Entry entry)
    {
        if (entry.Saved != null || entry.Soon) return;
        entry.Soon = true; // the first one ever does not wait for the page to close
        _ = Task.Delay(5000).ContinueWith(_ => { entry.Soon = false; Save(id); });
    }

    /// <summary>What a dial showed, in parts: a plugin sends only what changed since its layout.</summary>
    public static void KeepDial(string id, bool layout, JsonObject? payload)
    {
        if (payload == null) return;
        var entry = All.GetOrAdd(id, _ => new());
        lock (entry)
        {
            if (layout) { entry.Layout = (string?)payload["layout"]; entry.Shown = null; return; }
            var shown = entry.Shown ??= new();
            foreach (var (name, value) in payload)
                if (value is JsonObject part && shown[name] is JsonObject old) foreach (var (k, v) in part) old[k] = v?.DeepClone();
                else if (value is JsonValue && shown[name] is JsonObject had) had["value"] = value.DeepClone(); // the short way to write it
                else shown[name] = value is JsonObject or null ? value?.DeepClone() : new JsonObject { ["value"] = value.DeepClone() };
        }
        SaveSoon(id, entry);
    }

    /// <summary>What was on the dial, when Stream Deck does not know it yet; else nothing.</summary>
    public static (string? Layout, JsonObject? Shown) FirstDial(string id)
    {
        if (!Seen.TryAdd(id, true)) return default;
        try
        {
            string? text = null;
            if (All.TryGetValue(id, out var known)) lock (known) text = Text(known);
            if (text == null && FileOf(id) is { } file && File.Exists(file))
            {
                text = File.ReadAllText(file);
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            }
            if (text is not ['{', ..] || JsonNode.Parse(text) is not JsonObject o || o["shown"] is not JsonObject shown) return default;
            All.GetOrAdd(id, _ => new()).Saved = text;
            o.Remove("shown");
            return ((string?)o["layout"], shown);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return default; }
    }

    /// <summary>The picture of a dial that is one picture, as in the Bold look.</summary>
    public static (string Layout, string Picture)? Canvas(string id)
    {
        if (!All.TryGetValue(id, out var entry)) return null;
        lock (entry) return entry is { Layout: { } layout, Shown: { Count: 1 } shown } && shown["canvas"] is JsonObject c && c["value"] is JsonValue v && v.TryGetValue<string>(out var picture) ? (layout, picture) : null;
    }

    /// <summary>Whether the plugin drew something on this dial since it started.</summary>
    public static bool Drew(string id) => All.TryGetValue(id, out var entry) && entry.Shown != null;

    private static string? Text(Entry entry) =>
        entry.Shown is { Count: > 0 } shown ? new JsonObject { ["layout"] = entry.Layout, ["shown"] = shown.DeepClone() }.ToJsonString() : null;

    public static void Save(string id)
    {
        if (!All.TryGetValue(id, out var entry)) return;
        string? now;
        lock (entry) now = entry.Now ?? Text(entry);
        if (now is not { } picture || picture == entry.Saved || FileOf(id) is not { } file) return;
        entry.Saved = picture;
        _ = Task.Run(() =>
        {
            try { Directory.CreateDirectory(Dir); File.WriteAllText(file, picture); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // then the next time
        });
    }
}
