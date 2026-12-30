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
        var task = Pictures.GetOrAdd(KeyOf(w), k => Task.Run(async () =>
        {
            var picture = await Load(w, k);
            if (picture != null) await Framing.Look(picture);
            return picture;
        }));
        return (task.IsCompletedSuccessfully ? task.Result : null, !task.IsCompleted);
    }

    private static readonly ConcurrentDictionary<string, Task<string?>> Keys = new();
    private static readonly SemaphoreSlim Few = new(3);
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(14);

    /// <summary>By the episode when that is known: the address of its picture is another one every time on some sites.</summary>
    private static string KeptAs(Watched w) => w.Series.Length > 0 && w.Season != null && w.Episode != null ? $"{w.Series}|{w.Season}|{w.Episode}" : KeyOf(w);

    /// <summary>The same on a single key, 144x144; only that small picture is kept, for a page full of series. Null while it loads.</summary>
    public static string? OnKey(Watched w)
    {
        if (!SettingsStore.Current.EpisodeArt) return null;
        if (Keys.Count > 60) Keys.Clear();
        var task = Keys.GetOrAdd(KeyOf(w), k => Task.Run(async () =>
        {
            if (Kept.Read("key", KeptAs(w)) is { } kept && kept.Age < Fresh) return kept.Text;
            await Few.WaitAsync();
            try
            {
                using var picture = await Load(w, k);
                if (picture == null)
                {
                    _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => Keys.TryRemove(k, out var _));
                    return null;
                }
                await Framing.Look(picture);
                var made = BlockArt.Single(picture, w.Info is { VideoSite: true });
                Kept.Write("key", KeptAs(w), made);
                return made;
            }
            catch (Exception e) { SettingsStore.Log("series picture: " + e.Message); return null; }
            finally { Few.Release(); }
        }));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    /// <summary>A scene of the series on a single key, for an episode that is not out yet; <paramref name="under"/>: to stand below a band. Null while it loads.</summary>
    public static string? Scene(string series, bool under = false)
    {
        if (!SettingsStore.Current.EpisodeArt) return null;
        var kind = under ? "band" : "scene";
        var task = Keys.GetOrAdd(kind + "|" + series, k => Task.Run<string?>(async () =>
        {
            if (Kept.Read(kind, series) is { } kept && kept.Age < Fresh) return kept.Text;
            await Few.WaitAsync();
            try
            {
                if (await EpisodeArt.SceneUrl(series) is { } url)
                {
                    using var read = new Bitmap(new MemoryStream(await Http.GetByteArrayAsync(url)));
                    double scale = Math.Min(1, (double)Height / read.Height);
                    using var picture = new Bitmap(read, Math.Max(1, (int)(read.Width * scale)), Math.Max(1, (int)(read.Height * scale)));
                    await Framing.Look(picture);
                    var made = under ? BlockArt.Under(picture) : BlockArt.Single(picture, false);
                    Kept.Write(kind, series, made);
                    return made;
                }
            }
            catch (Exception e) { SettingsStore.Log("series scene: " + e.Message); }
            finally { Few.Release(); }
            _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => Keys.TryRemove(k, out var _));
            return null;
        }));
        return task.IsCompletedSuccessfully ? task.Result : null;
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
        var found = await From(still) ?? own ?? await From(w.Info is { VideoSite: true } ? null : await EpisodeArt.SceneUrl(w.Series)) ?? await From(poster);
        // No connection: asked again later.
        if (found == null && failed) _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => Pictures.TryRemove(key, out var _));
        return found;
    }
}
