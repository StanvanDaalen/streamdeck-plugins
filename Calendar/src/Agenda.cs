using System.Globalization;

namespace StanCalendar;

internal enum Phase { Later, Soon, Now, Running, AllDay }

/// <summary>An appointment as the key shows it at a moment.</summary>
internal sealed record View(Item Item, Phase Phase, string Big, string Sub, int Minutes, double Part, string Color, bool Alert, bool Other, int More);

/// <summary>Chooses what matters now. No clock and no drawing in here, so every moment of a day can be tested.</summary>
internal static class Agenda
{
    public const string Orange = "#FF9F2E", Red = "#FF4545", Green = "#43C463", Gray = "#5A5E69";
    private static readonly TimeSpan JustStarted = TimeSpan.FromMinutes(2);

    private static DateTime Day(DateTime utc) => utc.ToLocalTime().Date;
    /// <summary>Without a length it stays for two minutes, so you do see "Now".</summary>
    private static DateTime End(Item i) => i.End - i.Start < JustStarted ? i.Start + JustStarted : i.End;

    /// <summary>What to show first, and after it everything a double-click or turn goes through.</summary>
    public static List<Item> Queue(IEnumerable<Item> items, DateTime now, int orange, int red)
    {
        var left = items.Where(i => End(i) > now).ToList();
        var timed = left.Where(i => !i.AllDay).ToList();
        // The one that started last goes first and of those the shortest: a small task inside a long appointment is not missed.
        var running = timed.Where(i => i.Start <= now).OrderByDescending(i => i.Start).ThenBy(i => i.End).ToList();
        var coming = timed.Where(i => i.Start > now).OrderBy(i => i.Start).ThenBy(i => i.End).ToList();
        var today = left.Where(i => i.AllDay && i.Start <= now).ToList();
        var later = left.Where(i => i.AllDay && i.Start > now);

        var queue = new List<Item>();
        if (running.Count > 0)
        {
            var at = running[0];
            // The next one takes over when it is almost time. During a short task that is later, or you would never see the task itself.
            double take = Math.Clamp((at.End - at.Start).TotalMinutes / 3, Math.Min(red, orange), Math.Max(red, orange));
            if (now - at.Start >= JustStarted && coming.Count > 0 && (coming[0].Start - now).TotalMinutes <= take) { queue.Add(coming[0]); coming.RemoveAt(0); }
            queue.AddRange(running);
        }
        // An appointment for the whole day only comes first when nothing else is left today.
        if (queue.Count == 0 && today.Count > 0 && (coming.Count == 0 || Day(coming[0].Start) > Day(now))) { queue.AddRange(today); today.Clear(); }
        int first = queue.Count;
        queue.AddRange(coming.Concat(later).OrderBy(i => i.Start));
        // After what is left today, before tomorrow.
        int place = queue.FindIndex(first, i => Day(i.Start) > Day(now));
        queue.InsertRange(place < 0 ? queue.Count : place, today);
        return queue;
    }

    public static View Look(Item i, IReadOnlyList<Item> queue, DateTime now, int orange, int red, string color)
    {
        bool other = Day(i.Start) > Day(now);
        if (i.AllDay) return new View(i, Phase.AllDay, other ? DayName(i.Start, now) : "Today", "All day", 0, 0, other ? Gray : color, false, other, 0);
        int more = i.Start <= now ? queue.Count(x => x != i && !x.AllDay && x.Start <= now) : queue.Count(x => x != i && !x.AllDay && x.Start == i.Start);
        string start = Clock(i.Start);
        if (i.Start <= now)
        {
            if (now - i.Start < JustStarted) return new View(i, Phase.Now, "Now", start, 0, 1, Red, true, false, more);
            int left = Math.Max(1, (int)Math.Ceiling((i.End - now).TotalMinutes));
            return new View(i, Phase.Running, left > 99 ? Clock(i.End) : left.ToString(), left > 99 ? "Until" : "until " + Clock(i.End), left, Math.Clamp((i.End - now) / (i.End - i.Start), 0, 1), Green, false, false, more);
        }
        int wait = (int)Math.Ceiling((i.Start - now).TotalMinutes);
        if (wait > 60) return new View(i, Phase.Later, start, DayName(i.Start, now), wait, 0, other ? Gray : color, false, other, more);
        return new View(i, Phase.Soon, wait.ToString(), start, wait, wait / 60.0, wait <= red ? Red : wait <= orange ? Orange : color, wait <= red, false, more);
    }

    /// <summary>The rest of today; when that is empty, the next day that has something.</summary>
    public static (string? Day, List<Item> Items) Rest(IEnumerable<Item> items, DateTime now)
    {
        var left = items.Where(i => End(i) > now).OrderBy(i => i.Start).ThenBy(i => i.End).ToList();
        var today = left.Where(i => Day(i.Start) <= Day(now)).OrderBy(i => i.AllDay).ToList();
        if (today.Count > 0) return (null, today);
        if (left.Count == 0) return (null, left);
        var day = Day(left[0].Start);
        return (DayName(left[0].Start, now), left.Where(i => Day(i.Start) == day).OrderBy(i => i.AllDay).ToList());
    }

    public static string Clock(DateTime utc) => utc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    internal static string DayName(DateTime utc, DateTime now)
    {
        int days = (Day(utc) - Day(now)).Days;
        return days <= 0 ? "Today" : days == 1 ? "Tomorrow" : Day(utc).ToString(days < 7 ? "dddd" : "d MMM", CultureInfo.InvariantCulture);
    }
}
