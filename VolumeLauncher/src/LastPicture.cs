using System.Collections.Concurrent;

namespace GameVolume;

/// <summary>
/// The last picture of every key, in a file, for the first time that its page opens after a start. Stream Deck gives a key the same
/// id every time. Written when the page closes, so a key that changes every second does not keep the disk busy.
/// </summary>
internal static class LastPicture
{
    private sealed class Entry { public string? Now, Saved; public bool Soon; }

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

    public static void Keep(string id, string? picture)
    {
        var entry = All.GetOrAdd(id, _ => new());
        entry.Now = string.IsNullOrEmpty(picture) ? null : picture;
        if (entry.Saved != null || entry.Soon) return;
        entry.Soon = true; // the first one ever does not wait for the page to close
        _ = Task.Delay(5000).ContinueWith(_ => { entry.Soon = false; Save(id); });
    }

    public static void Save(string id)
    {
        if (!All.TryGetValue(id, out var entry) || entry.Now is not { } picture || picture == entry.Saved || FileOf(id) is not { } file) return;
        entry.Saved = picture;
        _ = Task.Run(() =>
        {
            try { Directory.CreateDirectory(Dir); File.WriteAllText(file, picture); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // then the next time
        });
    }
}
