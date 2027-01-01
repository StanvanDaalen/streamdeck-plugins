using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Win32;

namespace DiscordControl;

/// <summary>
/// Plays sounds with Soundpad (Leppsoft), which mixes them into your own microphone: Discord keeps the microphone you always use.
/// Goes through Soundpad's own remote control, a pipe on this computer. Soundpad is started when it does not run.
/// </summary>
internal static class Soundpad
{
    private static readonly string Pipe = Environment.GetEnvironmentVariable("STAN_SOUNDPAD_PIPE") is { Length: > 0 } test ? test : "sp_remote_control";
    private static readonly SemaphoreSlim One = new(1, 1);
    private static (string Path, DateTime Since, double Seconds)? _now;

    public static event Action? Started, Changed;
    public static bool Playing => _now != null;

    /// <summary>How far along this file is, 0 to 1; null when it does not play.</summary>
    public static double? Played(string? path) => path != null && _now is { } n && Same(n.Path, path) ? n.Seconds > 0 ? Math.Clamp((DateTime.UtcNow - n.Since).TotalSeconds / n.Seconds, 0, 1) : 0 : null;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static readonly Lazy<string?> Exe = new(() =>
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 629520");
            if (key?.GetValue("InstallLocation") is string dir && Path.Combine(dir, "Soundpad.exe") is var steam && File.Exists(steam)) return steam;
        }
        var own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Soundpad", "Soundpad.exe");
        return File.Exists(own) ? own : null;
    });

    public static bool Installed => Exe.Value != null;

    /// <summary>One question to Soundpad; null when it does not answer.</summary>
    private static async Task<string?> Ask(string question, int wait = 400)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var stop = new CancellationTokenSource(wait + 4000);
            await pipe.ConnectAsync(wait, stop.Token);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(question), stop.Token);
            using var all = new MemoryStream();
            var buffer = new byte[1 << 16];
            while (true)
            {
                int n = await pipe.ReadAsync(buffer, stop.Token);
                all.Write(buffer, 0, n);
                var text = Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
                // A long list can come in parts.
                if (n == 0 || !text.StartsWith("<?xml") || text.TrimEnd('\0', '\r', '\n', ' ').EndsWith("</Soundlist>") || text.Contains("<Soundlist/>")) return text.TrimEnd('\0', '\r', '\n');
            }
        }
        catch (Exception e) when (e is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException) { return null; }
    }

    private static bool Plain(string path) => path.All(c => c < 0x7F);

    /// <summary>What Soundpad gets for a file of yours. It cannot take an emoji in a name, so that one goes as a copy with only the name.</summary>
    public static string FileOf(SoundFiles.Item item) => Plain(item.Path) ? item.Path
        : Path.Combine(SoundFiles.Folder, "Soundpad", (Plain(item.Name) ? item.Name : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(item.Name)))[..12]) + Path.GetExtension(item.Path));

    public static async Task<bool> Press(SoundFiles.Item item)
    {
        var path = FileOf(item);
        try
        {
            if (path != item.Path && (!File.Exists(path) || new FileInfo(path).Length != new FileInfo(item.Path).Length))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(item.Path, path, true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Store.Log("Soundpad: " + e.Message); return false; }
        return await Press(path);
    }

    private static async Task<bool> Ready()
    {
        if (await Ask("GetVersion()") != null) return true;
        if (Exe.Value is not { } exe) return false;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Minimized })?.Dispose(); }
        catch (Exception e) { Store.Log("Soundpad: " + e.Message); return false; }
        for (int i = 0; i < 40; i++) { await Task.Delay(500); if (await Ask("GetVersion()", 200) != null) { await Task.Delay(700); return true; } }
        return false;
    }

    private static async Task<int?> Find(string path)
    {
        if (await Ask("GetSoundlist()") is not { } list || !list.StartsWith("<?xml")) return null;
        return XDocument.Parse(list).Descendants("Sound").FirstOrDefault(s => Same((string?)s.Attribute("url") ?? "", path)) is { } found ? (int?)found.Attribute("index") : null;
    }

    /// <summary>Plays it for you and through your microphone; pressing the one that plays stops it. False when it did not work.</summary>
    public static async Task<bool> Press(string path)
    {
        await One.WaitAsync();
        try
        {
            bool same = _now is { } n && Same(n.Path, path);
            if (_now != null) { await Ask("DoStopSound()"); _now = null; Changed?.Invoke(); }
            if (same) return true;
            if (!await Ready()) { Store.Log("Soundpad does not answer"); return false; }
            if (await Find(path) is not { } index)
            {
                // Soundpad reads a new file in its own time, and shows a message for each one that comes too soon.
                var added = await Ask($"DoAddSound(\"{path}\")");
                int? now = null;
                if (added?.StartsWith("R-200") == true) for (int i = 0; i < 50 && now == null; i++) { await Task.Delay(100); now = await Find(path); }
                if (now == null) { Store.Log($"Soundpad did not add {Path.GetFileName(path)}: {added}"); return false; }
                index = now.Value;
            }
            if (await Ask($"DoPlaySound({index}, true, true)") is var reply && reply?.StartsWith("R-200") != true) { Store.Log("Soundpad did not play: " + reply); return false; }
            var since = DateTime.UtcNow;
            // From the file itself: right after the start Soundpad can still give the length of the sound before it.
            double seconds = 0;
            try { seconds = SoundLength.Measure(await File.ReadAllBytesAsync(path)) ?? 0; } catch (Exception e) { Store.Log($"length of {Path.GetFileName(path)}: {e.Message}"); }
            if (seconds is not (> 0.05 and < 3600)) seconds = long.TryParse(await Ask("GetPlaybackDurationInMs()"), out long ms) ? ms / 1000.0 : 0;
            var mine = (path, since, seconds);
            _now = mine;
            _ = Task.Run(() => Follow(mine));
        }
        catch (Exception e) { Store.Log("Soundpad: " + e.Message); return false; }
        finally { One.Release(); }
        Started?.Invoke();
        return true;
    }

    /// <summary>Until Soundpad says it stopped, also when you stopped it in Soundpad itself.</summary>
    private static async Task Follow((string Path, DateTime Since, double Seconds) mine)
    {
        // It takes a moment to start, and an answer can be missed when something else asks at the same time.
        bool began = false;
        int missed = 0;
        while (_now == mine)
        {
            await Task.Delay(200);
            var status = await Ask("GetPlayStatus()");
            if (status is null or "") { if (++missed > 10) break; continue; }
            missed = 0;
            if (status != "STOPPED") began = true;
            else if (began || DateTime.UtcNow - mine.Since > TimeSpan.FromSeconds(Math.Max(1.2, mine.Seconds))) break;
        }
        Store.Log($"played {Path.GetFileName(mine.Path)}: {mine.Seconds:0.0} s, followed {(DateTime.UtcNow - mine.Since).TotalSeconds:0.0} s{(began ? "" : ", never seen playing")}");
        if (_now != mine) return;
        _now = null;
        Changed?.Invoke();
    }

    public static async Task Stop()
    {
        if (!Installed) return;
        _now = null;
        await Ask("DoStopSound()");
        Changed?.Invoke();
    }
}

/// <summary>The sounds of your servers as files in Documents\Soundboard\Discord, so Soundpad can play them. Each is fetched once.</summary>
internal static class ServerFiles
{
    private static readonly string Folder = Path.Combine(SoundFiles.Folder, "Discord"), MapPath = Path.Combine(Store.Dir, "sound-files.json");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly SemaphoreSlim One = new(1, 1);
    private static readonly Lazy<Dictionary<string, string>> Map = new(() =>
    {
        try { if (File.Exists(MapPath) && JsonNode.Parse(File.ReadAllText(MapPath)) is JsonObject o) return o.ToDictionary(p => p.Key, p => (string)p.Value!); }
        catch (Exception e) { Store.Log("sound files: " + e.Message); }
        return new();
    });

    /// <summary>Its file, when it is there already.</summary>
    public static string? Known(string id) { lock (Map.Value) return Map.Value.TryGetValue(id, out var name) ? Path.Combine(Folder, name) : null; }

    /// <summary>A png or jpg with the same name as its file, that you put there.</summary>
    public static string? Picture(string id) => Known(id) is { } file ? new[] { ".png", ".jpg" }.Select(p => Path.ChangeExtension(file, p)).FirstOrDefault(File.Exists) : null;

    public static async Task<string?> Of(ServerSounds.Sound sound)
    {
        if (Known(sound.Id) is { } there && File.Exists(there)) return there;
        await One.WaitAsync();
        try
        {
            if (!sound.Id.All(char.IsAsciiDigit)) return null;
            var data = await Http.GetByteArrayAsync("https://cdn.discordapp.com/soundboard-sounds/" + sound.Id);
            var kind = data.AsSpan().StartsWith("OggS"u8) ? ".ogg" : ".mp3";
            var name = string.Concat(sound.Name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
            if (name.Length == 0) name = sound.Id;
            Directory.CreateDirectory(Folder);
            string file = name + kind;
            lock (Map.Value) for (int i = 2; Map.Value.Any(p => p.Key != sound.Id && string.Equals(p.Value, file, StringComparison.OrdinalIgnoreCase)); i++) file = $"{name} ({i}){kind}";
            var path = Path.Combine(Folder, file);
            await File.WriteAllBytesAsync(path, data);
            lock (Map.Value)
            {
                Map.Value[sound.Id] = file;
                File.WriteAllText(MapPath, new JsonObject(Map.Value.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))).ToJsonString());
            }
            return path;
        }
        catch (Exception e) { Store.Log($"sound {sound.Name}: {e.Message}"); return null; }
        finally { One.Release(); }
    }
}
