using System.Text.Json;

namespace StanSpotify;

/// <summary>How much later the lyrics of a song should be, set by hand: some texts were timed on another recording. Kept on disk.</summary>
internal static class LyricsShift
{
    private const double Most = 10;
    private static readonly string PathOf = Path.Combine(Log.Dir, "lyrics-shift.json");
    private static readonly object Lock = new();
    private static Dictionary<string, double>? _all;
    private static (Lyrics From, double By, Lyrics To)? _last;

    private static string Key(string song, TimeSpan duration) => $"{song.Replace('\u0001', '|')}|{Math.Round(duration.TotalSeconds)}";

    private static Dictionary<string, double> All()
    {
        if (_all != null) return _all;
        try { if (File.Exists(PathOf)) _all = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(PathOf)); }
        catch (Exception e) { Log.Write("lyrics shift: " + e.Message); }
        return _all ??= new();
    }

    public static double Of(string song, TimeSpan duration) { lock (Lock) return All().GetValueOrDefault(Key(song, duration)); }

    public static void Add(string song, TimeSpan duration, double by)
    {
        lock (Lock)
        {
            var (all, key) = (All(), Key(song, duration));
            double now = Math.Clamp(all.GetValueOrDefault(key) + by, -Most, Most);
            if (now == 0) all.Remove(key); else all[key] = now;
            try { File.WriteAllText(PathOf, JsonSerializer.Serialize(all)); }
            catch (Exception e) { Log.Write("lyrics shift: " + e.Message); }
        }
    }

    /// <summary>The same object as long as nothing changed: what was measured of it is kept with it.</summary>
    public static Lyrics Apply(Lyrics lyrics, string song, TimeSpan duration)
    {
        lock (Lock)
        {
            double by = All().GetValueOrDefault(Key(song, duration));
            if (by == 0) return lyrics;
            if (_last is { } l && ReferenceEquals(l.From, lyrics) && l.By == by) return l.To;
            var to = lyrics.Later(TimeSpan.FromSeconds(by));
            _last = (lyrics, by, to);
            return to;
        }
    }
}
