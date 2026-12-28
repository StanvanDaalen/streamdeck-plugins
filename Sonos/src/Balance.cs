using System.Text.Json;

namespace SonosControl;

/// <summary>
/// How loud each room is compared with the others, so that the music seems to come from all sides where you sit: a speaker
/// close by gets less. For every key and dial; without it the rooms keep the difference they have.
/// </summary>
internal static class Balance
{
    /// <param name="Meters">How far it is from you; 0: not filled in.</param>
    /// <param name="Percent">100 is as loud as the volume says.</param>
    public sealed record Share(double Meters, int Percent);
    private sealed record Saved(bool On, Dictionary<string, Share> Rooms);

    private static readonly string File_ = Path.Combine(Log.Dir, "balance.json");
    private static volatile Saved _now = Load();

    private static Saved Load()
    {
        try { return JsonSerializer.Deserialize<Saved>(File.ReadAllText(File_)) is { Rooms: not null } s ? s : new(false, new()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(false, new()); }
    }

    public static bool On => _now.On;
    public static Share Of(string room) => _now.Rooms.GetValueOrDefault(room) ?? new(0, 100);
    private static double Part(string room) => Math.Clamp(Of(room).Percent, 5, 100) / 100.0;

    /// <summary>
    /// What a room at this distance needs, compared with the one farthest away. In a room sound gets about 3.5 dB less for twice
    /// the distance, and 10 dB is what sounds twice as loud, which is about twice the volume.
    /// </summary>
    internal static int PercentAt(double meters, double farthest) => (int)Math.Round(100 * Math.Clamp(Math.Pow(Math.Max(meters, .3) / Math.Max(farthest, .3), .35), .05, 1));

    public static void Switch(bool on) => Save(_now with { On = on });

    public static void SetMeters(string room, double meters)
    {
        var all = new Dictionary<string, Share>(_now.Rooms) { [room] = new(Math.Clamp(Math.Round(meters, 1), 0, 50), 100) };
        double far = all.Values.Max(s => s.Meters);
        foreach (var (id, s) in all.ToList()) if (s.Meters > 0) all[id] = s with { Percent = PercentAt(s.Meters, far) };
        Save(new(true, all));
    }

    public static void SetPercent(string room, int percent) =>
        Save(new(true, new Dictionary<string, Share>(_now.Rooms) { [room] = Of(room) with { Percent = Math.Clamp(percent, 5, 100) } }));

    /// <summary>The volumes as they are now, set by ear, are the balance.</summary>
    public static bool Learn(IEnumerable<(string Room, int Volume)> now)
    {
        var list = now.Where(r => r.Volume > 0).ToList();
        if (list.Count < 2) return false;
        double most = list.Max(r => r.Volume);
        var all = new Dictionary<string, Share>(_now.Rooms);
        foreach (var (room, v) in list) all[room] = Of(room) with { Percent = Math.Clamp((int)Math.Round(100 * v / most), 5, 100) };
        Save(new(true, all));
        return true;
    }

    /// <summary>The volume of each room when the loudest one, at 100%, gets this.</summary>
    public static Dictionary<string, int> At(IEnumerable<string> rooms, int volume) => rooms.ToDictionary(r => r, r => volume <= 0 ? 0 : Math.Clamp((int)Math.Round(volume * Part(r)), 1, 100));

    /// <summary>The same, for a group whose average should be this.</summary>
    public static Dictionary<string, int> Average(IReadOnlyCollection<string> rooms, double average) => At(rooms, (int)Math.Round(Math.Min(100, average * rooms.Count / rooms.Sum(Part))));

    private static void Save(Saved s)
    {
        _now = s;
        try { Directory.CreateDirectory(Log.Dir); File.WriteAllText(File_, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("balance.json: " + e.Message); }
    }
}
