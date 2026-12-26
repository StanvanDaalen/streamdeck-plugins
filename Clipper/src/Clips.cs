using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ClipperControl;

/// <summary>One video in Clipper's folder.</summary>
internal sealed record Clip(string Path, DateTime Time, long Size)
{
    /// <summary>"Raft 2026-12-16 22-20-11" is called Raft; a clip you gave a name keeps it.</summary>
    public string Name { get; } = Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(Path), @"\s*\d{4}-\d\d-\d\d \d\d-\d\d-\d\d.*$", "") is { Length: > 0 } n ? n : "Clip";
    public string Key { get; } = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Path}|{Size}|{Time.Ticks}")))[..20];

    public string Age(DateTime now)
    {
        var d = now - Time;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min" : d.TotalDays < 1 ? $"{(int)d.TotalHours} h" : d.TotalDays < 60 ? $"{(int)d.TotalDays} d" : Time.ToString("MMM yyyy", CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// The newest clips and their pictures. The picture is of the end of the clip, because that is where the moment is:
/// Clipper's own is of the first second, which is often black. Made with the ffmpeg that comes with Clipper.
/// </summary>
internal sealed class ClipList
{
    private const int Keep = 20;
    private static readonly string Thumbs = System.IO.Path.Combine(Log.Dir, "thumbs");
    public IReadOnlyList<Clip> All { get; private set; } = Array.Empty<Clip>();
    /// <summary>A picture is ready.</summary>
    public event Action? Changed;

    private DateTime _scanned;
    private int _scanning;

    /// <summary>Looks for clips every few seconds, or now. Not on the caller's thread: the folder can be large or in OneDrive.</summary>
    public void Refresh(string? dir, bool now = false)
    {
        if (dir == null || !now && DateTime.UtcNow - _scanned < TimeSpan.FromSeconds(8)) return;
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        _scanned = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            try
            {
                var found = Scan(dir);
                if (!found.SequenceEqual(All)) { All = found; Changed?.Invoke(); }
            }
            catch (Exception e) { Log.Write("clips: " + e.Message); }
            finally { _scanning = 0; }
        });
    }

    internal static List<Clip> Scan(string dir)
    {
        if (!Directory.Exists(dir)) return new();
        var skip = System.IO.Path.Combine(dir, ".incoming") + "\\";
        return new DirectoryInfo(dir).EnumerateFiles("*.mp4", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
            .Where(f => !f.FullName.StartsWith(skip, StringComparison.OrdinalIgnoreCase) && !f.Name.EndsWith(".part.mp4", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTime).Take(Keep).Select(f => new Clip(f.FullName, f.LastWriteTime, f.Length)).ToList();
    }

    public void Forget(Clip c) => All = All.Where(x => x != c).ToList();

    // ---------- pictures ----------

    private readonly ConcurrentDictionary<string, Bitmap?> _images = new();
    private readonly ConcurrentDictionary<string, double> _lengths = new();
    private readonly ConcurrentDictionary<string, byte> _busy = new();
    private readonly SemaphoreSlim _slots = new(2, 2);

    /// <summary>Kept only in the cloud: making a picture would download the whole clip.</summary>
    private static bool InCloud(string path) => ((int)File.GetAttributes(path) & (0x1000 | 0x40000 | 0x400000)) != 0;

    /// <summary>The end of the clip. Null while it is being made, or when it cannot be.</summary>
    public Bitmap? End(Clip c) => Picture(c, c.Key, "-sseof -3");

    public double? Length(Clip c) => _lengths.TryGetValue(c.Key, out var s) ? s : null;

    /// <summary>Four moments spread over the clip.</summary>
    public Bitmap? Moment(Clip c, int i) => Length(c) is { } s ? Picture(c, $"{c.Key}-{i}", string.Create(CultureInfo.InvariantCulture, $"-ss {s * (i + .5) / 4:0.0}")) : null;

    private Bitmap? Picture(Clip c, string key, string at)
    {
        if (_images.TryGetValue(key, out var image)) return image;
        if (_busy.TryAdd(key, 0)) _ = Make(c, key, at);
        return null;
    }

    private async Task Make(Clip c, string key, string at)
    {
        await _slots.WaitAsync();
        try
        {
            var file = System.IO.Path.Combine(Thumbs, key + ".jpg");
            var note = System.IO.Path.Combine(Thumbs, c.Key + ".txt");
            if (!File.Exists(file) && !InCloud(c.Path))
            {
                Directory.CreateDirectory(Thumbs);
                // It prints the length of the clip as well.
                var text = await Run($"-hide_banner -nostdin -y {at} -i \"{c.Path}\" -map 0:v:0 -frames:v 1 -vf scale=480:-2 -q:v 4 \"{file}.tmp.jpg\"", 20);
                if (Regex.Match(text, @"Duration: (\d+):(\d\d):(\d\d\.\d+)") is { Success: true } m)
                    File.WriteAllText(note, (int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)).ToString("0.00", CultureInfo.InvariantCulture));
                // A clip shorter than three seconds has no picture there.
                if (!File.Exists(file + ".tmp.jpg")) await Run($"-hide_banner -nostdin -y -i \"{c.Path}\" -map 0:v:0 -frames:v 1 -vf scale=480:-2 -q:v 4 \"{file}.tmp.jpg\"", 20);
                if (File.Exists(file + ".tmp.jpg")) File.Move(file + ".tmp.jpg", file, true);
                Prune();
            }
            if (File.Exists(note) && double.TryParse(File.ReadAllText(note), CultureInfo.InvariantCulture, out var s)) _lengths[c.Key] = s;
            Bitmap? image = null;
            if (File.Exists(file)) { using var ms = new MemoryStream(File.ReadAllBytes(file)); using var b = new Bitmap(ms); image = new Bitmap(b); }
            _images[key] = image;
            Changed?.Invoke();
        }
        catch (Exception e) { Log.Write($"picture of {System.IO.Path.GetFileName(c.Path)}: {e.Message}"); _images[key] = null; }
        finally { _slots.Release(); _busy.TryRemove(key, out _); }
    }

    private static void Prune()
    {
        foreach (var f in new DirectoryInfo(Thumbs).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).Skip(400)) try { f.Delete(); } catch { }
    }

    private static async Task<string> Run(string args, int seconds)
    {
        using var p = Process.Start(new ProcessStartInfo(ClipperApp.Ffmpeg, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!;
        // A game goes first.
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try { var text = await p.StandardError.ReadToEndAsync(stop.Token); await p.WaitForExitAsync(stop.Token); return text; }
        catch (OperationCanceledException) { try { p.Kill(); } catch { } return ""; }
    }

    // ---------- only the end ----------

    /// <summary>A copy with only the last seconds, beside the clip. Nothing is encoded again, so it is quick and just as sharp; it can start a little earlier than asked.</summary>
    public static async Task<string?> Cut(Clip c, int seconds)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(c.Path);
        var date = stem[(stem.StartsWith(c.Name, StringComparison.Ordinal) ? c.Name.Length : 0)..].Trim();
        var name = $"{c.Name} (last {seconds} s) {date}".Trim();
        var dir = System.IO.Path.GetDirectoryName(c.Path)!;
        var to = System.IO.Path.Combine(dir, name + ".mp4");
        for (int i = 2; File.Exists(to); i++) to = System.IO.Path.Combine(dir, $"{name} ({i}).mp4");
        var part = System.IO.Path.ChangeExtension(to, ".part.mp4");
        try
        {
            var text = await Run($"-hide_banner -nostdin -y -sseof -{seconds} -i \"{c.Path}\" -map 0:v -map 0:a? -c copy -movflags +faststart \"{part}\"", 120);
            if (!File.Exists(part) || new FileInfo(part).Length < 10_000) { Log.Write("cut: " + text[^Math.Min(400, text.Length)..]); File.Delete(part); return null; }
            File.Move(part, to);
            return to;
        }
        catch (Exception e) { Log.Write("cut: " + e.Message); try { File.Delete(part); } catch { } return null; }
    }
}
