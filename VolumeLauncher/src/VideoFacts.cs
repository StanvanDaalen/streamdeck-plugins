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
    public sealed record Facts(string Followers, string Views, string Likes, bool Live, DateTime? Out, byte[]? Channel)
    {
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

    /// <summary>Null while it loads, and when there is nothing to tell.</summary>
    public static Facts? Get(Watched w)
    {
        if (!SettingsStore.Current.EpisodeArt || w.Service != "youtube") return null;
        var id = IdIn().Match(w.Url ?? "") is { Success: true } a ? a.Groups[1].Value : IdIn().Match(w.Art) is { Success: true } b ? b.Groups[1].Value : null;
        if (id == null) return null;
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
            if (Kept.Read("video", id) is { } kept && kept.Age < TimeSpan.FromHours(6)) return JsonSerializer.Deserialize<Facts>(kept.Text);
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
                DateTimeOffset.TryParse(live && Of("\"startTimestamp\":\"([^\"]+)\"") is { Length: > 0 } start ? start : Of("\"publishDate\":\"([^\"]+)\""), CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day.UtcDateTime : null, picture);
            if (facts.Views.Length == 0 && facts.Out == null) { SettingsStore.Log("video facts: nothing found"); return null; }
            if (!live) Kept.Write("video", id, JsonSerializer.Serialize(facts));
            return facts;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { SettingsStore.Log("video facts: " + e.Message); return null; }
    }

    /// <summary>As YouTube writes it: 161052 is "161K", 1188 is "1.1K".</summary>
    private static string Short(string count)
    {
        if (!double.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return "";
        foreach (var (size, sign) in new[] { (1e9, "B"), (1e6, "M"), (1e3, "K") })
            if (n >= size) return (n / size >= 10 ? Math.Floor(n / size) : Math.Floor(n / size * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture) + sign;
        return count;
    }
}
