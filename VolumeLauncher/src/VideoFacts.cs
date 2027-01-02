using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// What YouTube says under a video: the picture and followers of its channel, how often it was watched and liked and when it
/// came out. Read from the public page of the video, without an account, and kept for a few hours.
/// </summary>
internal static partial class VideoFacts
{
    public sealed record Chapter(double At, string Title);

    public sealed record Facts(string Followers, string Views, string Likes, bool Live, DateTime? Out, byte[]? Channel, Chapter[]? Chapters = null)
    {
        /// <summary>The chapter that comes after this moment; null in the last one and without chapters.</summary>
        public Chapter? After(double at) => Chapters?.FirstOrDefault(c => c.At > at + .5);

        /// <summary>Which chapter plays at this moment, counted from 1; null without chapters.</summary>
        public (int Number, string Title)? Playing(double at) => Chapters is { Length: > 0 } all && Math.Max(0, Array.FindLastIndex(all, c => c.At <= at + .5)) is var i ? (i + 1, all[i].Title) : null;

        /// <summary>"5 years", "3 weeks", "Today".</summary>
        public string Age()
        {
            if (Out is not { } day) return "";
            int days = Math.Max(0, (int)(DateTime.UtcNow - day).TotalDays);
            static string Of(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
            return days < 1 ? "Today" : days < 14 ? Of(days, "day") : days < 61 ? Of(days / 7, "week") : days < 365 ? Of(days / 30, "month") : Of((int)(days / 365.25) is var y && y > 0 ? y : 1, "year");
        }
    }

    private static readonly HttpClient Http = Client();
    private static readonly ConcurrentDictionary<string, Task<Facts?>> Known = new();
    private static readonly ConcurrentDictionary<string, Facts> Last = new();

    private static HttpClient Client()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 10_000_000 };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36");
        c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        c.DefaultRequestHeaders.Add("Cookie", "SOCS=CAI"); // "Reject all" on the page about cookies, which comes first otherwise
        return c;
    }

    [GeneratedRegex(@"(?:[?&]v=|/vi/|/shorts/|/live/|youtu\.be/)([\w-]{11})")] private static partial Regex IdIn();

    private static string? IdOf(Watched w) =>
        !SettingsStore.Current.EpisodeArt || w.Service != "youtube" ? null
            : IdIn().Match(w.Url ?? "") is { Success: true } a ? a.Groups[1].Value : IdIn().Match(w.Art) is { Success: true } b ? b.Groups[1].Value : null;

    private static readonly ConcurrentDictionary<string, Task<string>> Down = new();

    /// <summary>YouTube does not tell the dislikes any more; this is the estimate of Return YouTube Dislike. Only asked when a key shows it. Empty while it loads, and when it is not known.</summary>
    public static string Dislikes(Watched w)
    {
        if (IdOf(w) is not { } id) return "";
        if (Down.Count > 40) Down.Clear();
        var task = Down.GetOrAdd(id, k => Task.Run(async () =>
        {
            var found = await LoadDislikes(k);
            if (found.Length == 0) _ = Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ => Down.TryRemove(k, out var _));
            return found;
        }));
        return task.IsCompletedSuccessfully ? task.Result : "";
    }

    public static async Task<string> LoadDislikes(string id)
    {
        try
        {
            if (Kept.Read("dislikes", id) is { } kept && kept.Age < TimeSpan.FromHours(6)) return kept.Text;
            using var answer = JsonDocument.Parse(await Http.GetStringAsync("https://returnyoutubedislikeapi.com/votes?videoId=" + id));
            if (!answer.RootElement.TryGetProperty("dislikes", out var count) || !count.TryGetInt64(out var n) || n < 0) return "";
            var text = Short(n.ToString(CultureInfo.InvariantCulture));
            Kept.Write("dislikes", id, text);
            return text;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { SettingsStore.Log("dislikes: " + e.Message); return ""; }
    }

    /// <summary>Null while it loads, and when there is nothing to tell.</summary>
    public static Facts? Get(Watched w)
    {
        if (IdOf(w) is not { } id) return null;
        if (Known.Count > 40) { Known.Clear(); Last.Clear(); }
        var task = Known.GetOrAdd(id, k => Task.Run(async () =>
        {
            var found = await Load(k);
            if (found != null) Last[k] = found;
            // How many watch a live stream changes all the time.
            if (found is null or { Live: true }) _ = Task.Delay(TimeSpan.FromMinutes(found == null ? 5 : 2)).ContinueWith(_ => Known.TryRemove(k, out var _));
            return found;
        }));
        return (task.IsCompletedSuccessfully ? task.Result : null) ?? Last.GetValueOrDefault(id);
    }

    public static async Task<Facts?> Load(string id)
    {
        try
        {
            if (Kept.Read("video", id) is { } kept && kept.Age < TimeSpan.FromHours(6)
                && JsonSerializer.Deserialize<Facts>(kept.Text) is { Chapters: not null } known) return known; // kept by an older version: without chapters
            var page = await Http.GetStringAsync("https://www.youtube.com/watch?v=" + id);
            string Of(string pattern) => Regex.Match(page, pattern) is { Success: true } m ? m.Groups[1].Value : "";
            bool live = Of("\"videoViewCountRenderer\":\\{.{0,600}?\"(isLive)\":true").Length > 0;
            var channel = Of("\"videoOwnerRenderer\":\\{\"thumbnail\":\\{\"thumbnails\":\\[\\{\"url\":\"(https://yt3\\.[a-z]+\\.com/[^\"=]+)");
            byte[]? picture = null;
            if (channel.Length > 0)
                try { picture = await Http.GetByteArrayAsync(channel + "=s176-c-k-c0x00ffffff-no-rj"); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { SettingsStore.Log("channel picture: " + e.Message); }
            var facts = new Facts(
                Of("\"subscriberCountText\":.{0,200}?\"simpleText\":\"([\\d.,]+[KMB]?) subscriber"),
                Short(Of("\"originalViewCount\":\"(\\d+)\"") is { Length: > 0 } now && now != "0" ? now : Of("\"viewCount\":\"(\\d+)\"")),
                Short(Of("\"likeCount\":\"(\\d+)\"")), live,
                DateTimeOffset.TryParse(live && Of("\"startTimestamp\":\"([^\"]+)\"") is { Length: > 0 } start ? start : Of("\"publishDate\":\"([^\"]+)\""), CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day.UtcDateTime : null, picture, ChaptersIn(page));
            if (facts.Views.Length == 0 && facts.Out == null) { SettingsStore.Log("video facts: nothing found"); return null; }
            if (!live) Kept.Write("video", id, JsonSerializer.Serialize(facts));
            return facts;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { SettingsStore.Log("video facts: " + e.Message); return null; }
    }

    [GeneratedRegex("\"chapterRenderer\":\\{\"title\":\\{\"simpleText\":(\"(?:[^\"\\\\]|\\\\.)*\")\\},\"timeRangeStartMillis\":(\\d+)")] private static partial Regex ChapterIn();

    /// <summary>The chapters of the maker, or those YouTube found itself.</summary>
    private static Chapter[] ChaptersIn(string page) => ChapterIn().Matches(page)
        .Select(m => new Chapter(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 1000, JsonSerializer.Deserialize<string>(m.Groups[1].Value) ?? ""))
        .DistinctBy(c => c.At).OrderBy(c => c.At).ToArray();

    /// <summary>As YouTube writes it: 161052 is "161K", 1188 is "1.1K".</summary>
    private static string Short(string count)
    {
        if (!double.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return "";
        foreach (var (size, sign) in new[] { (1e9, "B"), (1e6, "M"), (1e3, "K") })
            if (n >= size) return (n / size >= 10 ? Math.Floor(n / size) : Math.Floor(n / size * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture) + sign;
        return count;
    }
}
