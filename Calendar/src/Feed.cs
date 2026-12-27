using System.Net;
using System.Text.RegularExpressions;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;

namespace StanCalendar;

/// <summary>One appointment. Times are UTC; an all-day one starts and ends at local midnight.</summary>
internal sealed record Item(string Cal, string Title, DateTime Start, DateTime End, bool AllDay, bool Free, string? Call);

/// <summary>Turns the text of an iCal link into the appointments of the coming two weeks.</summary>
internal static partial class Feed
{
    public const int Days = 15;

    public static string? Name(string text) => NameLine().Match(text) is { Success: true } m ? Plain(m.Groups[1].Value.Replace("\\,", ",").Replace("\\;", ";")) is { Length: > 0 } n ? n : null : null;

    [GeneratedRegex(@"^X-WR-CALNAME[^:\r\n]*:(.+?)\r?$", RegexOptions.Multiline)] private static partial Regex NameLine();
    [GeneratedRegex(@"TZID=(?:""([^""\r\n]+)""|([^:;\r\n]+))")] private static partial Regex ZoneName();

    [GeneratedRegex(@"^BEGIN:VEVENT\r?\n.*?^END:VEVENT[^\n]*(?:\n|\z)", RegexOptions.Multiline | RegexOptions.Singleline)] private static partial Regex Block();
    [GeneratedRegex(@"^UID[^:\r\n]*:(.+?)\r?$", RegexOptions.Multiline)] private static partial Regex UidLine();

    public static List<Item> Read(string id, string text, DateTime utcNow, Action<string> log)
    {
        // Outlook can name a time zone of its own ("Customized Time Zone"); those times are taken as the time of this PC.
        text = text.Replace("\r\n ", "").Replace("\r\n\t", "").Replace("\n ", "").Replace("\n\t", "");
        foreach (var zone in ZoneName().Matches(text).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct().ToList())
            if (!Known(zone))
                text = text.Replace($"TZID=\"{zone}\"", "TZID=" + LocalZone).Replace("TZID=" + zone + ":", "TZID=" + LocalZone + ":").Replace("TZID=" + zone + ";", "TZID=" + LocalZone + ";");

        var from = utcNow.ToLocalTime().Date.AddDays(-1).ToUniversalTime();
        var until = from.AddDays(Days + 1);
        var items = new List<Item>();
        int bad = 0;
        // One appointment at a time (with its changed repeats), so that one that cannot be read does not take the others with it.
        foreach (var group in Block().Matches(text).Select(m => m.Value).GroupBy(b => UidLine().Match(b) is { Success: true } m ? m.Groups[1].Value : Guid.NewGuid().ToString()))
        {
            try
            {
                var one = Calendar.Load("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-\r\n" + string.Concat(group) + "END:VCALENDAR\r\n")!;
                // A long appointment that started before today still counts; the longest that is looked back for is a month.
                foreach (var o in one.GetOccurrences<CalendarEvent>(new CalDateTime(from.AddDays(-31), "UTC")).TakeWhile(o => Utc(o.Period.StartTime) < until))
                {
                    var e = (CalendarEvent)o.Source;
                    DateTime start = Utc(o.Period.StartTime), end = o.Period.EffectiveEndTime is { } x ? Utc(x) : start;
                    if (end < from || string.Equals(e.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
                    bool allDay = !o.Period.StartTime.HasTime || end - start >= TimeSpan.FromHours(24);
                    items.Add(new Item(id, Plain(e.Summary) is { Length: > 0 } t ? t : "Busy", start, end, allDay, string.Equals(e.Transparency, "TRANSPARENT", StringComparison.OrdinalIgnoreCase), Call(e)));
                }
            }
            catch (Exception e) { if (bad++ == 0) log("an appointment could not be read: " + e.GetType().Name); }
        }
        if (bad > 1) log(bad + " appointments could not be read");
        return items;
    }

    private static readonly string LocalZone = TimeZoneInfo.Local.Id;

    private static bool Known(string zone) => NodaTime.DateTimeZoneProviders.Tzdb.GetZoneOrNull(zone) != null || NodaTime.TimeZones.TzdbDateTimeZoneSource.Default.WindowsMapping.PrimaryMapping.ContainsKey(zone);

    private static DateTime Utc(CalDateTime t) => !t.HasTime || t.IsFloating ? DateTime.SpecifyKind(t.Value, DateTimeKind.Local).ToUniversalTime() : t.AsUtc;

    private static string Plain(string? s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();

    // ---------- the video call ----------

    [GeneratedRegex(@"https://[^\s<>""'\\\]\)]+", RegexOptions.IgnoreCase)] private static partial Regex Link();

    private static string? Call(CalendarEvent e)
    {
        var from = e.Properties.Where(p => p.Name is "X-GOOGLE-CONFERENCE" or "X-MICROSOFT-SKYPETEAMSMEETINGURL" or "X-MICROSOFT-ONLINEMEETINGCONFLINK").Select(p => p.Value?.ToString())
            .Append(e.Url?.ToString()).Append(e.Location).Append(e.Description);
        return from.Where(s => s != null).SelectMany(s => Link().Matches(WebUtility.HtmlDecode(s!)).Select(m => CallLink(m.Value))).FirstOrDefault(l => l != null);
    }

    /// <summary>The link when it is one of a known video service, otherwise null: nothing else in an invitation is ever opened.</summary>
    public static string? CallLink(string link)
    {
        if (!Uri.TryCreate(link.TrimEnd('.', ',', ';'), UriKind.Absolute, out var u) || u.Scheme != "https" || u.UserInfo.Length > 0) return null;
        string host = u.Host.ToLowerInvariant(), path = u.AbsolutePath;
        // Outlook wraps links in invitations.
        if (host.EndsWith(".safelinks.protection.outlook.com"))
        {
            var inner = u.Query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith("url="));
            return inner == null ? null : Uri.UnescapeDataString(inner[4..]) is var real && real.Contains("safelinks.protection") ? null : CallLink(real);
        }
        bool Site(string s) => host == s || host.EndsWith("." + s);
        bool call = host == "meet.google.com" && path.Length > 5
            || (host is "teams.microsoft.com" or "teams.live.com" or "teams.cloud.microsoft") && (path.StartsWith("/l/meetup-join/") || path.StartsWith("/meet/"))
            || Site("zoom.us") && Regex.IsMatch(path, "^/(j|my|w|s)/")
            || Site("webex.com") && path.Length > 1;
        return call ? u.AbsoluteUri : null;
    }

    /// <summary>What people paste is not always the iCal link itself. Null when it is not a link at all.</summary>
    public static string? Clean(string? pasted)
    {
        var s = (pasted ?? "").Trim().Trim('<', '>', '"');
        if (s.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s[9..];
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme != "https" && !(Store.Testing && u.IsLoopback)) return null;
        // Outlook gives two links, and the first one is a web page.
        if (u.Host.StartsWith("outlook.", StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.EndsWith("/calendar.html", StringComparison.OrdinalIgnoreCase)) return s.Replace("/calendar.html", "/calendar.ics", StringComparison.OrdinalIgnoreCase);
        return s;
    }
}
