using System.Collections.Concurrent;
using System.Drawing;

namespace GameVolume;

/// <summary>
/// The picture of an episode, film or video, large enough for several keys: the one its page gives when that is a wide one,
/// else the still of the episode from TVmaze, else whatever there is. Lock a picture while drawing it.
/// </summary>
internal static class BigArt
{
    private const int Height = 640;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 25_000_000 };
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Pictures = new();

    public static string KeyOf(Watched w) => $"{w.Series}|{w.Season}|{w.Episode}|{w.Title}|{w.Art}";

    /// <summary>Null while it loads, or when there is none.</summary>
    public static (Bitmap? Picture, bool Loading) Get(Watched w)
    {
        if (!SettingsStore.Current.EpisodeArt) return default;
        if (Pictures.Count > 12) Pictures.Clear();
        var task = Pictures.GetOrAdd(KeyOf(w), k => Task.Run(() => Load(w, k)));
        return (task.IsCompletedSuccessfully ? task.Result : null, !task.IsCompleted);
    }

    private static async Task<Bitmap?> Load(Watched w, string key)
    {
        bool failed = false;
        async Task<Bitmap?> From(string? url)
        {
            if (url == null || !url.StartsWith("https://", StringComparison.Ordinal)) return null;
            try
            {
                using var read = new Bitmap(new MemoryStream(await Http.GetByteArrayAsync(url)));
                double scale = Math.Min(1, (double)Height / read.Height);
                return new Bitmap(read, Math.Max(1, (int)(read.Width * scale)), Math.Max(1, (int)(read.Height * scale)));
            }
            catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.NotFound) { return null; }
            catch (Exception e) { failed = true; SettingsStore.Log("large picture: " + e.Message); return null; }
        }
        // YouTube has a large one of most videos.
        var own = (w.Art.Contains("i.ytimg.com/vi/", StringComparison.Ordinal) ? await From(w.Art.Replace("/mqdefault.jpg", "/maxresdefault.jpg")) : null) ?? await From(w.Art);
        if (own is { Width: >= 400 } && own.Width > own.Height || own != null && w.Info is { VideoSite: true }) return own;
        var (still, poster) = w.Info is { VideoSite: true } ? default : await EpisodeArt.LargeUrls(w.Series, w.Season, w.Episode, w.Title);
        var found = await From(still) ?? own ?? await From(poster);
        // No connection: asked again later.
        if (found == null && failed) _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => Pictures.TryRemove(key, out var _));
        return found;
    }
}
