using System.Net.Http.Headers;

namespace StanSpotify;

internal sealed class ApiCooldown
{
    public DateTimeOffset Until { get; set; }
    public TimeSpan Delay { get; set; }

    public bool Active(DateTimeOffset now) => now < Until;

    public void Observe(RetryConditionHeaderValue? retry, bool quota, DateTimeOffset now)
    {
        var fallback = TimeSpan.FromSeconds(quota ? 3600 : 60);
        var backoff = TimeSpan.FromSeconds(Math.Min(86400, Math.Max(fallback.TotalSeconds, Delay.TotalSeconds * 2)));
        var requested = retry?.Delta ?? (retry?.Date - now) ?? TimeSpan.Zero;
        Delay = requested > TimeSpan.Zero ? requested : backoff;
        Until = now + Delay;
    }

    public void Reset() { Until = default; Delay = default; }
}
