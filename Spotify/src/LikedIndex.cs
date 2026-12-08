using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StanSpotify;

internal sealed record SavedTrack(string Uri, string Name, string[] Artists, string? Isrc);

/// <summary>
/// The songs in Liked Songs, kept on disk. Spotify often plays another release of a song than the one you liked
/// (an anniversary edition, a compilation, a remaster) and the Spotify app still shows it as liked. Searching for
/// other versions only finds the first 10 to 20 releases, so for songs with many releases the liked one was missed.
/// This list finds it by ISRC (the same recording) or by title and artist. Only new songs at the top are read
/// after the first full read; a count that does not add up (a song removed) reads the whole list again.
/// </summary>
internal sealed class LikedIndex
{
    private static readonly string File_ = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanSpotify", "liked-index.json");
    private static readonly TimeSpan SyncEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FullRetry = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private List<SavedTrack> _items = new();
    private int _total = -1;
    // Songs in Liked Songs the list cannot hold (no link: local files, songs no longer on Spotify, doubles). Without
    // them the count never matched Spotify's and the whole list was read again every 10 minutes.
    private int _missing;
    private bool _complete;
    private DateTime _synced = DateTime.MinValue, _fullTried = DateTime.MinValue;
    private int _busy;

    public LikedIndex() => Load();

    /// <summary>Goes up when songs came in from Spotify, so the song that plays is looked up again.</summary>
    public int Version { get; private set; }

    /// <summary>True once the whole list was read: songs not found here are not in Liked Songs.</summary>
    public bool Complete { get { lock (_lock) return _complete; } }

    /// <summary>The liked songs that are this song: same ISRC, or the same title (without feat./remaster notes) by the same artist.</summary>
    public List<string> Matches(string title, string artist, string? isrc)
    {
        var key = Key(title);
        var firstArtist = FirstArtist(artist);
        lock (_lock)
            return _items.Where(t => (isrc != null && t.Isrc == isrc) ||
                                     (key.Length > 0 && Key(t.Name) == key && t.Artists.Any(a => SpotifyApi.Same(a, firstArtist))))
                         .Select(t => t.Uri).ToList();
    }

    /// <summary>Liked or unliked from the dial: keeps the count right, so the next check does not read everything again.</summary>
    public void Added(string uri, string title, string artist)
    {
        lock (_lock)
        {
            if (!_complete || _items.Any(t => t.Uri == uri)) return;
            _items.Insert(0, new SavedTrack(uri, title, new[] { FirstArtist(artist) }, null));
            _total++;
        }
        Save();
    }

    public void Removed(string uri)
    {
        lock (_lock)
        {
            if (!_complete || _items.RemoveAll(t => t.Uri == uri) == 0) return;
            _total--;
        }
        Save();
    }

    public void Clear()
    {
        lock (_lock) { _items = new(); _total = -1; _missing = 0; _complete = false; _synced = _fullTried = DateTime.MinValue; }
        try { File.Delete(File_); } catch { }
    }

    /// <summary>
    /// Reads the newest liked songs (one request when nothing changed), at most every 30 s.
    /// A first or full read runs on in the background, so a song change does not wait for it.
    /// </summary>
    public async Task SyncAsync(SpotifyApi api)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        bool full = false;
        try
        {
            lock (_lock)
            {
                if (DateTime.UtcNow - _synced < SyncEvery) return;
                _synced = DateTime.UtcNow;
            }
            HashSet<string> known;
            bool complete;
            lock (_lock) { known = _items.Select(t => t.Uri).ToHashSet(); complete = _complete; }
            var added = new List<SavedTrack>();
            int total = -1;
            for (int offset = 0; offset < 1000; offset += 50)
            {
                var page = await api.SavedTracks(offset);
                if (page == null) return;
                total = page.Value.Total;
                bool reachedKnown = false;
                foreach (var t in page.Value.Items)
                {
                    if (known.Contains(t.Uri)) { reachedKnown = true; break; }
                    added.Add(t);
                }
                if (reachedKnown || page.Value.Items.Count < 50 || !complete) break;
            }
            lock (_lock)
            {
                if (complete && added.Count + _items.Count + _missing == total)
                {
                    if (added.Count == 0 && _total == total) return;
                    _items.InsertRange(0, added);
                    _total = total;
                    Version++;
                    Log.Write($"liked index: {added.Count} new song(s), {total} in Liked Songs");
                }
                else full = DateTime.UtcNow - _fullTried > FullRetry;
            }
            if (!full) { Save(); return; }
        }
        finally { if (!full) Interlocked.Exchange(ref _busy, 0); }
        _ = Task.Run(async () =>
        {
            try { await ReadAllAsync(api); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });
    }

    private async Task ReadAllAsync(SpotifyApi api)
    {
        lock (_lock) _fullTried = DateTime.UtcNow;
        var all = new List<SavedTrack>();
        var seen = new HashSet<string>();
        int total = 0;
        for (int offset = 0; ; offset += 50)
        {
            if (offset > 0) await Task.Delay(400); // spread the requests: Spotify limits how many come in a short time
            var page = await api.SavedTracks(offset);
            if (page == null) { Log.Write($"liked index: reading stopped at {offset} (status {api.LastStatus}), tried again later"); return; }
            total = page.Value.Total;
            foreach (var t in page.Value.Items) if (seen.Add(t.Uri)) all.Add(t);
            if (page.Value.Items.Count < 50 || offset + 50 >= total) break;
        }
        lock (_lock) { _items = all; _total = total; _missing = Math.Max(0, total - all.Count); _complete = true; _synced = DateTime.UtcNow; Version++; }
        Log.Write($"liked index: read all {all.Count} liked songs ({total} in Liked Songs)");
        Save();
    }

    private static string FirstArtist(string artist) => artist.Split(new[] { ',', '&' }, StringSplitOptions.TrimEntries)[0];

    /// <summary>A title without notes that do not make it another song: "(feat. X)", "- Remastered 2011", "[Mono]".</summary>
    internal static string Key(string title)
    {
        var t = Regex.Replace(title, @"\s*[\(\[](feat|ft|with)\.?\s[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s*(\s-\s|[\(\[])[^\(\[]*\b(remaster(ed)?|mono|stereo|visuali[sz]er|single version|album version|original mix)\b[^\)\]]*[\)\]]?\s*$", "", RegexOptions.IgnoreCase);
        return new string(t.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(File_)) return;
            var o = JsonNode.Parse(File.ReadAllText(File_))!.AsObject();
            var items = new List<SavedTrack>();
            foreach (var n in o["items"]!.AsArray())
                if ((string?)n?["u"] is { } uri)
                    items.Add(new SavedTrack(uri, (string?)n["n"] ?? "", n["a"]?.AsArray().Select(x => (string?)x ?? "").ToArray() ?? Array.Empty<string>(), (string?)n["i"]));
            lock (_lock) { _items = items; _total = (int?)o["total"] ?? -1; _complete = (bool?)o["complete"] ?? false; _missing = (int?)o["missing"] ?? 0; }
        }
        catch (Exception e) { Log.Write("liked index: could not read: " + e.Message); }
    }

    private void Save()
    {
        try
        {
            JsonObject o;
            lock (_lock)
                o = new JsonObject
                {
                    ["total"] = _total, ["complete"] = _complete, ["missing"] = _missing,
                    ["items"] = new JsonArray(_items.Select(t => (JsonNode)new JsonObject
                    {
                        ["u"] = t.Uri, ["n"] = t.Name, ["a"] = new JsonArray(t.Artists.Select(a => (JsonNode)JsonValue.Create(a)!).ToArray()), ["i"] = t.Isrc,
                    }).ToArray()),
                };
            Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
            File.WriteAllText(File_, o.ToJsonString());
        }
        catch (Exception e) { Log.Write("liked index: could not save: " + e.Message); }
    }
}
