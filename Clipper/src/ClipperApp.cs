using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClipperControl;

/// <summary>
/// What Clipper is doing, read from its own files: settings.json (shortcuts, length, accent color) and clipper.log
/// (clipping, game, recording, saved clips). Clipper has no other way in on Windows. Nothing is ever written there.
/// The log is always in English, whatever Clipper's language. When an update changes a line, that part of the state
/// stays unknown and pressing keeps working, because it only sends Clipper's own shortcuts.
/// </summary>
internal sealed partial class ClipperApp
{
    /// <summary>Another folder for tests.</summary>
    public static readonly string Dir = Environment.GetEnvironmentVariable("STAN_CLIPPER_DATA") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Clipper");
    private static readonly bool Test = Environment.GetEnvironmentVariable("STAN_CLIPPER_DATA") is { Length: > 0 };

    public static string Ffmpeg => Path.Combine(Dir, "ffmpeg", "bin", "ffmpeg.exe");

    public bool Installed { get; private set; }
    public bool Running { get; private set; }
    /// <summary>The main switch in Clipper; the buffer can still wait for a game.</summary>
    public bool Enabled { get; private set; }
    /// <summary>Editor mode: Clipper only edits then, it neither clips nor listens to its shortcuts.</summary>
    public bool Editing { get; private set; }
    public DateTime? BufferSince { get; private set; }
    public DateTime? RecordingSince { get; private set; }
    public string? Game { get; private set; }
    public int GamePid { get; private set; }
    public DateTime GameSince { get; private set; }
    public int Seconds { get; private set; } = 60;
    public Color Accent { get; private set; } = ColorTranslator.FromHtml("#60CDFF");
    public string? ClipsDir { get; private set; }

    private bool _micMissing;
    private DateTime _silentUntil;
    /// <summary>Clips of this moment may miss the sound of the game, Discord or the microphone.</summary>
    public bool SoundProblem => Running && (_micMissing || DateTime.Now < _silentUntil);

    /// <summary>Goes up when a clip, recording or screenshot was saved.</summary>
    public int SavedCount { get; private set; }
    public string? SavedPath { get; private set; }
    public int RequestCount { get; private set; }

    /// <summary>The length of a clip: "clip" (which can differ per game), "short" or "long", as set in Clipper.</summary>
    public int Length(string size) => size == "clip" ? Seconds : Number(size + "_secs") ?? (size == "short" ? 15 : 300);

    /// <summary>The longest clip Clipper keeps ready: a short or long one only counts when it has a shortcut.</summary>
    private int Longest => new[] { "short", "long" }.Where(s => HasKey(s + "_hotkey")).Select(Length).Append(Seconds).Max();

    /// <summary>Clipping runs: how much of a clip of this length is there already, 0 to 1. Null when it does not run.</summary>
    public double? Filled(string size) => BufferSince is { } t ? Math.Clamp((DateTime.Now - t).TotalSeconds / Length(size), 0, 1) : null;

    // ---------- settings.json ----------

    private JsonObject _settings = new();
    private DateTime _settingsTime;

    private void ReadSettings()
    {
        var file = Path.Combine(Dir, "settings.json");
        var time = File.GetLastWriteTimeUtc(file);
        if (time == _settingsTime) return;
        try
        {
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (JsonNode.Parse(f) is not JsonObject o) return;
            _settings = o;
            _settingsTime = time;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return; } // being written: next time
        Enabled = Flag("clipping_enabled", true);
        Editing = Flag("editor_mode", false);
        Accent = AccentColor.Of(Str("theme"), Str("accent"), Str("accent_color"));
        if (Str("clips_dir") is { Length: > 0 } dir) ClipsDir = dir;
    }

    private string? Str(string key) => _settings[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private bool Flag(string key, bool fallback) => _settings[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    private int? Number(string key) => _settings[key] is JsonValue v && v.TryGetValue<int>(out var n) && n > 0 ? n : null;

    /// <summary>The length of a normal clip, which can differ per game.</summary>
    private void UpdateSeconds()
    {
        var own = Game != null && _settings["per_game"] is JsonObject games ? games.FirstOrDefault(g => g.Key.Equals(Game, StringComparison.OrdinalIgnoreCase)).Value?["buffer_secs"] : null;
        if (((own as JsonValue)?.TryGetValue<int>(out var n) == true && n > 0 ? n : Number("buffer_secs")) is { } secs) Seconds = secs;
    }

    // ---------- clipper.log ----------

    private long _read = -1;

    [GeneratedRegex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}) (.*)$")] private static partial Regex Line();
    /// <summary>What newer versions of Clipper write after a path: "(864 GB free)", "(60.0 s, 75.8 MB, 864 GB free)".</summary>
    [GeneratedRegex(@" \([^()\\]* free\)$")] private static partial Regex Note();
    [GeneratedRegex(@"^game detected: (.+) \(pid (\d+), window ")] private static partial Regex Detected();
    [GeneratedRegex(@"^.+: now pid (\d+) \(window ")] private static partial Regex NowPid();

    private void ReadLog()
    {
        var file = Path.Combine(Dir, "logs", "clipper.log");
        long length = new FileInfo(file) is { Exists: true } i ? i.Length : -1;
        if (length < 0 || length == _read) return;
        bool first = _read < 0;
        // At 2 MB Clipper starts a new file: what happened just before is at the end of the old one.
        if (first) Feed(Path.ChangeExtension(file, ".old.log"), 0);
        else if (length < _read) { Feed(Path.ChangeExtension(file, ".old.log"), _read); _read = 0; }
        _read = Feed(file, Math.Max(0, _read));
        if (first) { SavedCount = RequestCount = 0; SavedPath = null; } // old news
    }

    private long Feed(string file, long from)
    {
        try
        {
            if (!File.Exists(file)) return from;
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            f.Seek(Math.Min(from, f.Length), SeekOrigin.Begin);
            var bytes = new byte[f.Length - f.Position];
            f.ReadExactly(bytes);
            // Only whole lines: a letter of more than one byte is never cut in two.
            int end = Array.LastIndexOf(bytes, (byte)'\n') + 1;
            foreach (var line in Encoding.UTF8.GetString(bytes, 0, end).Split('\n')) Parse(line.TrimEnd('\r'));
            return from + end;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return from; }
    }

    private void Stopped() { BufferSince = null; RecordingSince = null; }

    internal void Parse(string line)
    {
        if (Line().Match(line) is not { Success: true } m || !DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return;
        var t = m.Groups[2].Value;
        bool Is(string start) => t.StartsWith(start, StringComparison.Ordinal);
        if (Is("---- Clipper ")) { Stopped(); Game = null; _micMissing = false; _silentUntil = default; }
        else if (t == "buffer started") BufferSince = at;
        else if (t == "buffer stopped") BufferSince = null;
        else if (Is("OBS websocket disconnected") || Is("OBS: error: OBS exited") || t == "OBS: stopped") Stopped();
        else if (t == "recording started") RecordingSince = at;
        else if (t == "recording stopped") RecordingSince = null;
        else if (Detected().Match(t) is { Success: true } g) { Game = g.Groups[1].Value; GamePid = int.Parse(g.Groups[2].Value); GameSince = at; }
        else if (Game != null && Is(Game + ": now pid ") && NowPid().Match(t) is { Success: true } p) GamePid = int.Parse(p.Groups[1].Value);
        else if (Game != null && t == "game closed: " + Game) Game = null;
        else if (Is("save requested") || Is("save ignored")) RequestCount++;
        else if (Is("clip saved: ") || Is("recording saved: ") || Is("screenshot saved: ")) { SavedPath = Note().Replace(t[(t.IndexOf(": ", StringComparison.Ordinal) + 2)..], ""); SavedCount++; }
        // Clipper turned its sound back on: what is in the buffer from before stays silent.
        else if (Is("mixer: Clipper's OBS was ")) _silentUntil = at.AddSeconds(Longest);
        else if (Is("app sound check: ") && t.Contains("hears nothing")) _silentUntil = at.AddSeconds(15 + Longest);
        else if (Is("microphone not found")) _micMissing = true;
        else if (Is("microphone back")) _micMissing = false;
        else if (Is("data ") && t.IndexOf(" | clips ", StringComparison.Ordinal) is > 0 and var c && Str("clips_dir") is not { Length: > 0 }) ClipsDir = Note().Replace(t[(c + 9)..], "");
    }

    // ---------- the program ----------

    private DateTime _checked;

    public static string? Exe => new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Clipper", "clipper.exe"),
    }.FirstOrDefault(File.Exists);

    /// <summary>Call a few times a second.</summary>
    public void Update()
    {
        if (DateTime.UtcNow - _checked > TimeSpan.FromSeconds(1.5))
        {
            _checked = DateTime.UtcNow;
            Installed = Test || Exe != null;
            var all = Process.GetProcessesByName("clipper");
            Running = Test || all.Length > 0;
            foreach (var p in all) p.Dispose();
        }
        ReadSettings();
        ReadLog();
        UpdateSeconds();
        if (!Running) { Stopped(); Game = null; }
    }

    /// <summary>Opens Clipper's window, or starts it in the background.</summary>
    public static bool Start(bool hidden)
    {
        if (Exe is not { } exe) return false;
        GameVolume.BoldDial.Opens("Clipper");
        Process.Start(new ProcessStartInfo(exe, hidden ? "--hidden" : "") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
        return true;
    }

    // ---------- shortcuts ----------

    /// <summary>Sends one of Clipper's own shortcuts: "hotkey", "record_hotkey", "screenshot_hotkey", "master_hotkey", "short_hotkey" or "long_hotkey". False when none is set.</summary>
    public bool Press(string name)
    {
        if (_settings[name] is not JsonObject h || (string?)h["code"] is not { Length: > 0 } code || Keyboard.Vk(code) is not { } vk) return false;
        if (Test) { File.AppendAllText(Path.Combine(Dir, "pressed.txt"), name + "\n"); return true; }
        bool Mod(string k) => h[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        Keyboard.Send(vk, Mod("shift"), Mod("ctrl"), Mod("alt"));
        return true;
    }

    /// <summary>
    /// No shortcut yet: with Clipper in front, waiting for the keys of a shortcut, the press types one that is on no
    /// keyboard. Clipper then keeps it as the shortcut. Only in Clipper itself, so no other program gets a loose key.
    /// </summary>
    public bool Suggest(string name)
    {
        if (Test) { File.AppendAllText(Path.Combine(Dir, "pressed.txt"), "suggest:" + name + "\n"); return true; }
        if (HasKey(name) || !Keyboard.InFront("clipper")) return false;
        var code = name switch { "hotkey" => "F14", "short_hotkey" => "F15", "record_hotkey" => "F20", "master_hotkey" => "F21", "long_hotkey" => "F24", _ => null };
        if (code == null) return false;
        Keyboard.Send(Keyboard.Vk(code)!.Value, false, false, false);
        return true;
    }

    public bool HasKey(string name) => _settings[name] is JsonObject h && (string?)h["code"] is { Length: > 0 } code && Keyboard.Vk(code) != null;
}

/// <summary>
/// Clipper's accent color as Clipper shows it: a color of your own is made lighter until it reads on the theme's
/// background (its accent.js, in OKLCH). The keys are always dark, so a light theme counts as dark here.
/// </summary>
internal static class AccentColor
{
    public static Color Of(string? theme, string? accent, string? own) => accent switch
    {
        "neutral" => Color.FromArgb(242, 243, 245),
        "custom" when Hex(own) is { } c => Fit(c, theme == "clipper" ? Color.FromArgb(50, 55, 71) : theme == "oled" ? Color.FromArgb(32, 32, 36) : Color.FromArgb(53, 55, 61), theme == "clipper" ? 3.5 : 4.5),
        _ => theme == "clipper" ? Color.FromArgb(92, 200, 255) : Color.FromArgb(96, 205, 255),
    };

    public static Color? Hex(string? s)
    {
        if (s is not { Length: 7 } || s[0] != '#' || !int.TryParse(s.AsSpan(1), NumberStyles.HexNumber, null, out var n)) return null;
        return Color.FromArgb(255, n >> 16 & 255, n >> 8 & 255, n & 255);
    }

    private static double Lin(double x) => (x /= 255) <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
    private static double Lum(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    public static double Ratio(Color a, Color b) { double x = Lum(a), y = Lum(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }

    private static Color Fit(Color c, Color ground, double need)
    {
        double r = Lin(c.R), g = Lin(c.G), b = Lin(c.B);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b), m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b), s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        double L = 0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s, A = 1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s, B = 0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s;
        double chroma = Math.Sqrt(A * A + B * B), hue = Math.Atan2(B, A);
        for (; L < 1 && Ratio(c, ground) < need; L = Math.Min(1, L + 0.005)) c = From(L, chroma, hue);
        return c;
    }

    private static Color From(double L, double chroma, double hue)
    {
        for (; ; chroma = Math.Max(0, chroma - 0.004))
        {
            double A = chroma * Math.Cos(hue), B = chroma * Math.Sin(hue);
            double l = Math.Pow(L + 0.3963377774 * A + 0.2158037573 * B, 3), m = Math.Pow(L - 0.1055613458 * A - 0.0638541728 * B, 3), s = Math.Pow(L - 0.0894841775 * A - 1.291485548 * B, 3);
            double[] c = { 4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s, -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s, -0.0041960863 * l - 0.7034186147 * m + 1.707614701 * s };
            if (chroma > 0 && c.Any(x => x < -0.001 || x > 1.001)) continue;
            int To(double x) { x = Math.Clamp(x, 0, 1); return (int)Math.Round(255 * (x <= 0.0031308 ? 12.92 * x : 1.055 * Math.Pow(x, 1 / 2.4) - 0.055)); }
            return Color.FromArgb(To(c[0]), To(c[1]), To(c[2]));
        }
    }
}
