using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json.Nodes;
using GameVolume;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DiscordControl;

/// <summary>
/// The soundboard. "Soundboard Sound" keys fill themselves with the sounds of your servers, "Sound File" keys with the files in
/// Documents\Soundboard: the first key of the page gets the first one, and so on. With more sounds than keys the last key goes to
/// the next ones. With "soundpad" on, Soundboard Sound keys have both, and Soundpad plays them through your own microphone.
/// </summary>
internal static partial class Program
{
    private const string SoundKey = "com.stan.discord.sound", FileKey = "com.stan.discord.file";

    private static bool IsSound(Ctx c) => c.Action is SoundKey or FileKey;

    private static readonly Color SoundColor = Color.FromArgb(0x58, 0x65, 0xF2);

    /// <summary>Which part of a list a Stream Deck shows, when it has more than there are keys.</summary>
    private static readonly Dictionary<(string Device, string Action), int> SoundPart = new();
    private static readonly Dictionary<string, DateTime> Pressed = new();

    private static List<Ctx> SoundKeys(Ctx c) => Contexts.Values.Where(k => k.Action == c.Action && k.Device == c.Device && k.Row >= 0)
        .OrderBy(k => k.Row).ThenBy(k => k.Column).ToList();

    /// <summary>What of a list is on this key: its number, or the key that goes on (with the part and how many there are); null = nothing.</summary>
    internal static (int Index, bool Next, int Part, int Parts)? SoundAt(int slot, int keys, int count, int part)
    {
        if (slot < 0 || keys <= 0) return null;
        if (count <= keys || keys == 1) return slot < count ? (slot, false, 0, 1) : null;
        int per = keys - 1, parts = (count + per - 1) / per;
        part = (part % parts + parts) % parts;
        if (slot == per) return (0, true, part, parts);
        int at = part * per + slot;
        return at < count ? (at, false, part, parts) : null;
    }

    private static (int Index, bool Next, int Part, int Parts)? SoundOf(Ctx c)
    {
        var keys = SoundKeys(c);
        if (c.Action == SoundKey)
        {
            int all = AllSounds(c) ? SoundOrder.All.Count : ServerSounds.All.Count, part = SoundPart.GetValueOrDefault((c.Device, c.Action));
            return SoundAt(keys.IndexOf(c), keys.Count, all, part);
        }
        // "start" 8: this page goes on after the seven files of the page before it. "more" off: another page has the rest.
        int skip = int.TryParse(c.Settings["start"]?.ToString(), out int first) && first > 1 ? first - 1 : 0, count = Math.Max(0, SoundFiles.All.Count - skip);
        if (c.Settings["more"]?.ToString() == "off") count = Math.Min(count, keys.Count);
        return SoundAt(keys.IndexOf(c), keys.Count, count, SoundPart.GetValueOrDefault((c.Device, c.Action))) is { } at ? at.Next ? at : at with { Index = at.Index + skip } : null;
    }

    /// <summary>This key goes through Soundpad, and after the sounds of the servers come your own files.</summary>
    private static bool AllSounds(Ctx c) => c.Settings["soundpad"]?.ToString() == "on";

    /// <summary>The file on this key, or else the sound of a server.</summary>
    private static SoundFiles.Item? FileOn(Ctx c, int index) => c.Action == FileKey ? SoundFiles.All.ElementAtOrDefault(index) : AllSounds(c) ? SoundOrder.All.ElementAtOrDefault(index).File : null;

    private static ServerSounds.Sound? ServerOn(Ctx c, int index) => c.Action == FileKey ? null : AllSounds(c) ? SoundOrder.All.ElementAtOrDefault(index).Server : ServerSounds.All.ElementAtOrDefault(index);

    /// <summary>A key came or went: the others may have another sound now. Once, when all keys of a page are there.</summary>
    private static void SoundsChanged(Ctx c)
    {
        if (c.Action is not (SoundKey or FileKey)) return;
        if (!Contexts.Values.Any(k => k.Action == c.Action && k.Device == c.Device)) SoundPart.Remove((c.Device, c.Action)); // the page starts at the first ones again
        else if (c.Action == SoundKey) ServerSounds.Refresh();
        _soundsAt = Environment.TickCount64;
        int seq = ++_blockSeq;
        _ = Task.Delay(60).ContinueWith(_ => Locked(async () => { if (seq == _blockSeq) await RenderAll(); }));
    }

    private static async Task PressSound(Ctx c)
    {
        if (SoundOf(c) is not { } at) return;
        if (at.Next)
        {
            // A short press goes on when you let go, holding goes back.
            object press = _turning = new();
            _ = Task.Delay(600).ContinueWith(_ => Locked(() => _turning == press ? TurnPage(c, -1) : Task.CompletedTask));
            return;
        }
        var file = FileOn(c, at.Index);
        if (file != null && !Soundpad.Installed) { SoundFiles.Press(file); await RenderKey(c); return; }
        var sound = file == null ? ServerOn(c, at.Index) : null;
        if (file != null || AllSounds(c))
        {
            // Starting Soundpad or fetching a sound can take a moment.
            _ = Task.Run(async () =>
            {
                bool ok = file != null ? await Soundpad.Press(file) : sound != null && await ServerFiles.Of(sound) is { } path && await Soundpad.Press(path);
                if (!ok) await Locked(() => Alert(c));
            });
            return;
        }
        if (sound == null) return;
        // Not inside the lock of the keys: Discord may take a moment.
        _ = Task.Run(async () =>
        {
            bool ok = DiscordRpc.ChannelId != null && await DiscordRpc.Run(() => DiscordRpc.Request("PLAY_SOUNDBOARD_SOUND", new JsonObject { ["guild_id"] = sound.Guild, ["sound_id"] = sound.Id }));
            if (!ok) { await Locked(() => Alert(c)); return; }
            var since = DateTime.UtcNow;
            await Locked(() => { Pressed[c.Id] = since; return RenderKey(c); });
            if (await SoundLength.Of(sound.Id) is { } seconds)
            {
                _served = (sound.Id, since, seconds);
                await Progress(SoundKey, () => Served(sound.Id) != null);
            }
            else await Task.Delay(750);
            await Locked(() => Contexts.ContainsKey(c.Id) ? RenderKey(c) : Task.CompletedTask);
        });
    }

    private static object? _turning;

    private static async Task TurnPage(Ctx c, int way)
    {
        _turning = null;
        if (SoundOf(c) is not { Next: true } at) return;
        SoundPart[(c.Device, c.Action)] = (at.Part + way + at.Parts) % at.Parts;
        var place = PlaceOf(c);
        int from = at.Part, to = SoundPart[(c.Device, c.Action)];
        // The key itself stays; its arrow flies off and comes back on the other side, and the number rolls.
        GameVolume.Moment.Play(c.Id, 520, t => { using (GameVolume.Block.Use(place)) return SoundArt.Next(to, at.Parts, SoundColor, from, way, t); }, Send);
        var others = SoundKeys(c).Where(k => k != c).ToList();
        await RenderKey(c);
        foreach (var k in others) await RenderKey(k);
    }

    private static Task ReleaseSound(Ctx c) => _turning != null ? TurnPage(c, 1) : Task.CompletedTask;

    /// <summary>The sound of a server that plays now, as far as this computer knows: Discord does not tell when it ends.</summary>
    private static (string Id, DateTime Since, double Seconds)? _served;

    private static double? Served(string id) => _served is { } s && s.Id == id && (DateTime.UtcNow - s.Since).TotalSeconds / s.Seconds is var part and < 1 ? part : null;

    /// <summary>Back to how it was: Discord hears your own microphone again, and what plays stops. Null when that worked.</summary>
    private static async Task<string?> SoundsOff()
    {
        SoundFiles.Stop();
        await Soundpad.Stop();
        if (!DiscordRunning()) return null;
        return await SoundMic.Own() ? null : "Discord did not change the microphone";
    }

    private static long _soundsAt;

    private static async Task RenderSound(Ctx c)
    {
        if (Environment.TickCount64 - _soundsAt < 50) return; // not all keys are there, so it is not known yet which sound is where; then they are all drawn
        string looks; Func<string> draw;
        bool lit = DateTime.UtcNow - Pressed.GetValueOrDefault(c.Id) < TimeSpan.FromMilliseconds(700);
        var place = PlaceOf(c);
        if (SoundOf(c) is not { } at)
        {
            // The first key says what to do when there is nothing at all.
            var text = SoundKeys(c).IndexOf(c) != 0 ? "" : c.Action == FileKey ? "Put sounds in Documents\\ Soundboard" : ServerSounds.Known ? "No sounds" : "Discord";
            (looks, draw) = ("empty|" + text, () => SoundArt.Empty(text));
        }
        else if (at.Next) (looks, draw) = ($"next|{at.Part}|{at.Parts}", () => SoundArt.Next(at.Part, at.Parts, SoundColor));
        else if (FileOn(c, at.Index) is { } file)
        {
            double? played = Soundpad.Played(Soundpad.FileOf(file)) ?? SoundFiles.Played(file);
            var picture = file.Picture != null ? SoundPictures.File(file.Picture) : SoundPictures.Emoji(null, file.Emoji);
            (looks, draw) = ($"{file.Path}|{(played is { } p ? (int)(p * 100) : -1)}|{picture?.Key}", () => SoundArt.Sound(file.Name, picture?.Image, SoundColor, false, false, played, file.Picture != null));
        }
        else if (ServerOn(c, at.Index) is { } s)
        {
            bool pad = AllSounds(c), dim = !pad && (!s.Available || DiscordRpc.ChannelId == null);
            var own = ServerFiles.Picture(s.Id);
            var picture = (own != null ? SoundPictures.File(own) : null) ?? SoundPictures.Emoji(s.EmojiId, s.Emoji);
            double? played = pad ? Soundpad.Played(ServerFiles.Known(s.Id)) : Served(s.Id);
            lit &= played == null;
            (looks, draw) = ($"{s.Id}|{s.Name}|{dim}|{lit}|{(played is { } p ? (int)(p * 100) : -1)}|{picture?.Key}", () => SoundArt.Sound(s.Name, picture?.Image, SoundColor, dim, lit, played, own != null));
        }
        else return;
        looks += "|" + place;
        if (c.KeyHash == looks) return;
        c.KeyHash = looks;
        string image;
        using (Block.Use(place)) image = draw();
        await Send(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    /// <summary>The rim that turns on the keys of one kind, only while something plays.</summary>
    private static async Task Progress(string? action, Func<bool> playing)
    {
        for (bool on = true; on; await Task.Delay(70))
        {
            on = playing();
            await Locked(async () => { foreach (var k in Contexts.Values.Where(k => action == null ? IsSound(k) : k.Action == action).ToList()) await RenderKey(k); });
        }
    }

    private static void StartSounds()
    {
        ServerSounds.Load();
        ServerSounds.Changed += () => Redraw.Release();
        SoundFiles.Changed += () => Redraw.Release();
        SoundFiles.Started += () => _ = Task.Run(() => Progress(FileKey, () => SoundFiles.Playing));
        Soundpad.Changed += () => Redraw.Release();
        Soundpad.Started += () => _ = Task.Run(() => Progress(null, () => Soundpad.Playing));
        SoundPictures.Arrived += () => Redraw.Release();
        SoundFiles.Watch();
    }
}

/// <summary>The sounds of the servers you are in. Kept on disk, so the keys show them right away.</summary>
internal static class ServerSounds
{
    public sealed record Sound(string Id, string Guild, string Name, string? EmojiId, string? Emoji, bool Available);

    private static readonly string FilePath = Path.Combine(Store.Dir, "sounds.json");
    public static List<Sound> All { get; private set; } = new();
    /// <summary>Discord has answered once.</summary>
    public static bool Known { get; private set; }
    public static event Action? Changed;
    private static long _asked = -60_000;

    public static void Load()
    {
        try { if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonArray saved) (All, Known) = (Read(saved), true); }
        catch (Exception e) { Store.Log("sounds: " + e.Message); }
    }

    /// <summary>Most sounds first, the ones that every server has last.</summary>
    internal static List<Sound> Read(JsonArray data)
    {
        string? Text(JsonNode s, string key) => s[key]?.ToString() is { Length: > 0 } t ? t : null;
        return data.OfType<JsonObject>().Where(s => Text(s, "sound_id") != null)
            .Select(s => new Sound(Text(s, "sound_id")!, Text(s, "guild_id") ?? "0", Text(s, "name") ?? "Sound", Text(s, "emoji_id"), Text(s, "emoji_name"), (bool?)s["available"] ?? true))
            .GroupBy(s => s.Guild).OrderBy(g => g.Key == "0").ThenByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).SelectMany(g => g).ToList();
    }

    /// <summary>Asks Discord again, at most once in ten seconds.</summary>
    public static void Refresh()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _asked) < 10_000) return;
        Interlocked.Exchange(ref _asked, now);
        _ = Task.Run(() => DiscordRpc.Run(async () =>
        {
            if ((await DiscordRpc.Request("GET_SOUNDBOARD_SOUNDS"))["data"] is not JsonArray data) return;
            var now = Read(data);
            if (Known && now.SequenceEqual(All)) return;
            (All, Known) = (now, true);
            try { File.WriteAllText(FilePath, data.ToJsonString()); } catch (Exception e) { Store.Log("sounds: " + e.Message); }
            Changed?.Invoke();
        }));
    }
}

/// <summary>How long a sound of a server takes. Discord does not say, so it is measured once from the sound itself and kept.</summary>
internal static class SoundLength
{
    private static readonly string FilePath = Path.Combine(Store.Dir, "sound-lengths.json");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static readonly Lock Gate = new();
    private static JsonObject? _known;

    public static async Task<double?> Of(string id)
    {
        lock (Gate)
        {
            if (_known == null) try { _known = File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject : null; } catch (Exception e) { Store.Log("sound lengths: " + e.Message); }
            _known ??= new();
            if ((double?)_known[id] is { } seconds) return seconds;
        }
        if (!id.All(char.IsAsciiDigit)) return null;
        try
        {
            if (Measure(await Http.GetByteArrayAsync("https://cdn.discordapp.com/soundboard-sounds/" + id)) is not { } found || found is < .05 or > 60) return null;
            lock (Gate) { _known![id] = Math.Round(found, 2); File.WriteAllText(FilePath, _known.ToJsonString()); }
            return found;
        }
        catch (Exception e) { Store.Log("sound length: " + e.Message); return null; }
    }

    internal static double? Measure(byte[] data)
    {
        if (data.AsSpan().StartsWith("OggS"u8))
        {
            // The last page says how many samples there are; Opus always counts 48000 in a second.
            int last = data.AsSpan().LastIndexOf("OggS"u8), vorbis = data.AsSpan().IndexOf("\u0001vorbis"u8);
            if (last + 14 > data.Length) return null;
            return BitConverter.ToInt64(data, last + 6) / (double)(vorbis >= 0 ? BitConverter.ToInt32(data, vorbis + 12) : 48000);
        }
        var file = Path.GetTempFileName();
        try { File.WriteAllBytes(file, data); using var r = new MediaFoundationReader(file); return r.TotalTime.TotalSeconds; }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }
}

/// <summary>Discord's microphone: your own, or the one that Voicemod makes. Your own is the last one you had that is not Voicemod's.</summary>
internal static class SoundMic
{
    private static readonly string FilePath = Path.Combine(Store.Dir, "own-mic.txt");

    private static string? Now => DiscordRpc.Voice?["input"]?["device_id"]?.ToString();
    private static IEnumerable<(string Id, string Name)> Devices => (DiscordRpc.Voice?["input"]?["available_devices"] as JsonArray ?? [])
        .OfType<JsonObject>().Select(d => (d["id"]?.ToString() ?? "", d["name"]?.ToString() ?? ""));
    private static bool IsVoicemod(string name) => name.Contains("Voicemod", StringComparison.OrdinalIgnoreCase);

    /// <summary>Discord hears Voicemod now, also when that is the standard microphone of Windows.</summary>
    public static bool On => Now is { } now && Devices.FirstOrDefault(d => d.Id == now) is { Name: not null } device && IsVoicemod(device.Name);

    /// <summary>Keeps which microphone is yours; called when Discord tells about the sound.</summary>
    public static void Remember()
    {
        if (Now is not { } now || now == "default" || On || !Devices.Any(d => d.Id == now)) return;
        try { if (!File.Exists(FilePath) || File.ReadAllText(FilePath) != now) File.WriteAllText(FilePath, now); }
        catch (Exception e) { Store.Log("microphone: " + e.Message); }
    }

    private static async Task<bool> Set(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        return await DiscordRpc.Run(() => DiscordRpc.SetVoice(new JsonObject { ["input"] = new JsonObject { ["device_id"] = id } })) && Now == id;
    }

    /// <summary>Your own microphone again; true when it already was.</summary>
    public static async Task<bool> Own()
    {
        if (!await DiscordRpc.EnsureAsync()) return false;
        if (!On) return true;
        string? mine = null;
        try { if (File.Exists(FilePath)) mine = File.ReadAllText(FilePath).Trim(); } catch (IOException) { }
        return Devices.Any(d => d.Id == mine) && await Set(mine);
    }
}

/// <summary>Your own sounds: every file in Documents\Soundboard is a key. An emoji at the start of the name, or a picture with the same name, is what the key shows.</summary>
internal static class SoundFiles
{
    public sealed record Item(string Path, string Name, string? Emoji, string? Picture);

    public static readonly string Folder = Environment.GetEnvironmentVariable("STAN_SOUNDBOARD") is { Length: > 0 } test ? test
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Soundboard");
    private static readonly string[] Kinds = { ".mp3", ".wav", ".m4a", ".aac", ".wma", ".flac", ".ogg", ".opus" }, Pictures = { ".png", ".jpg", ".jpeg" };
    private static FileSystemWatcher? _watch;
    private static readonly Lock Gate = new();

    public static List<Item> All { get; private set; } = new();
    public static event Action? Changed, Started;

    public static void Watch()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Read();
            _watch = new FileSystemWatcher(Folder) { IncludeSubdirectories = true, EnableRaisingEvents = true };
            int seq = 0;
            void Again(object? _, EventArgs e) { int mine = Interlocked.Increment(ref seq); _ = Task.Delay(400).ContinueWith(_ => { if (mine == seq) { Read(); Changed?.Invoke(); } }); }
            _watch.Created += Again; _watch.Deleted += Again; _watch.Renamed += Again; _watch.Changed += Again;
        }
        catch (Exception e) { Store.Log("sound files: " + e.Message); }
    }

    private static void Read()
    {
        try
        {
            var files = Directory.GetFiles(Folder);
            All = files.Where(f => Kinds.Contains(Path.GetExtension(f).ToLowerInvariant())).Order(StringComparer.CurrentCultureIgnoreCase).Select(f =>
            {
                var (emoji, name) = Split(Path.GetFileNameWithoutExtension(f));
                return new Item(f, name, emoji, Pictures.Select(p => Path.ChangeExtension(f, p)).FirstOrDefault(p => files.Contains(p, StringComparer.OrdinalIgnoreCase)));
            }).ToList();
        }
        catch (Exception e) { Store.Log("sound files: " + e.Message); }
    }

    /// <summary>"01 🏁 Box box": a number in front only gives the order, and the emoji becomes the picture.</summary>
    internal static (string? Emoji, string Name) Split(string file)
    {
        var name = System.Text.RegularExpressions.Regex.Replace(file, @"^\d{1,3}[ ._-]+(?=\S)", "").Trim();
        var first = System.Globalization.StringInfo.GetNextTextElement(name);
        if (first.Length == 0 || first.EnumerateRunes().First().Value is not (>= 0x1F000 or >= 0x2190 and <= 0x2BFF)) return (null, name);
        return (first, name[first.Length..].Trim() is { Length: > 0 } rest ? rest : file);
    }

    // ---------- playing ----------

    private sealed class Play(Item item) { public readonly Item Item = item; public readonly List<(WasapiOut Out, MediaFoundationReader Reader)> Parts = new(); }
    private static Play? _play;

    public static bool Playing { get { lock (Gate) return _play != null; } }

    /// <summary>How far along this file is, 0 to 1; null when it does not play.</summary>
    public static double? Played(Item item)
    {
        lock (Gate)
        {
            if (_play is not { } p || p.Item.Path != item.Path || p.Parts.Count == 0) return null;
            try { var r = p.Parts[0].Reader; return r.TotalTime.TotalSeconds > 0 ? Math.Clamp(r.CurrentTime / r.TotalTime, 0, 1) : 0; }
            catch (Exception) { return 0; }
        }
    }

    /// <summary>Without Soundpad: plays it for you, and for the others when Discord listens to Voicemod; a second press stops it.</summary>
    public static void Press(Item item)
    {
        bool same;
        lock (Gate) same = _play?.Item.Path == item.Path;
        Stop();
        if (same) return;
        var play = new Play(item);
        lock (Gate)
        {
            using var devices = new MMDeviceEnumerator();
            var outs = new List<MMDevice>();
            try { outs.Add(devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)); } catch (System.Runtime.InteropServices.COMException) { }
            // What plays on this device comes out of the microphone that Voicemod makes.
            outs.AddRange(devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Where(d => d.FriendlyName.Contains("Voicemod", StringComparison.OrdinalIgnoreCase) && outs.All(o => o.ID != d.ID)));
            foreach (var device in outs)
                try
                {
                    var reader = new MediaFoundationReader(item.Path);
                    var to = new WasapiOut(device, AudioClientShareMode.Shared, true, 100);
                    to.Init(reader);
                    play.Parts.Add((to, reader));
                }
                catch (Exception e) { Store.Log($"sound file on {device.FriendlyName}: {e.Message}"); }
            if (play.Parts.Count == 0) return;
            _play = play;
            play.Parts[0].Out.PlaybackStopped += (_, _) => _ = Task.Run(() => End(play));
            foreach (var part in play.Parts) part.Out.Play();
        }
        Started?.Invoke();
    }

    public static void Stop() { Play? p; lock (Gate) p = _play; if (p != null) End(p); }

    private static void End(Play play)
    {
        lock (Gate) { if (_play != play) return; _play = null; }
        foreach (var (to, reader) in play.Parts) try { to.Dispose(); reader.Dispose(); } catch (Exception e) { Store.Log("sound file: " + e.Message); }
        Changed?.Invoke();
    }
}

/// <summary>
/// The sounds of your servers and your own files in one list. Documents\Soundboard\order.txt can say what comes first: a name on each
/// line, as on the key, or "#123" for all sounds of the server with that number. The rest follows, the servers first.
/// </summary>
internal static class SoundOrder
{
    private static readonly string FilePath = Path.Combine(SoundFiles.Folder, "order.txt");
    private static (object? Servers, object? Files, DateTime Time) _of;
    private static List<(SoundFiles.Item? File, ServerSounds.Sound? Server)> _all = new();

    public static List<(SoundFiles.Item? File, ServerSounds.Sound? Server)> All
    {
        get
        {
            var now = ((object?)ServerSounds.All, (object?)SoundFiles.All, File.GetLastWriteTimeUtc(FilePath));
            if (_of == now) return _all;
            string[] lines = [];
            try { if (File.Exists(FilePath)) lines = File.ReadAllLines(FilePath); } catch (IOException) { return _all; }
            _all = Sort(SoundFiles.All, ServerSounds.All, lines);
            _of = now;
            return _all;
        }
    }

    internal static List<(SoundFiles.Item? File, ServerSounds.Sound? Server)> Sort(List<SoundFiles.Item> files, List<ServerSounds.Sound> servers, IEnumerable<string> lines)
    {
        var rest = servers.Select(s => ((SoundFiles.Item?)null, (ServerSounds.Sound?)s)).Concat(files.Select(f => ((SoundFiles.Item?)f, (ServerSounds.Sound?)null))).ToList();
        var sorted = new List<(SoundFiles.Item?, ServerSounds.Sound?)>();
        foreach (var line in lines.Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            // "-Name" leaves a sound out.
            if (line[0] == '-' && rest.RemoveAll(x => (x.Item1?.Name ?? x.Item2!.Name.Trim()) == line[1..].Trim()) > 0) continue;
            var found = rest.Where(x => line[0] == '#' ? x.Item2?.Guild == line[1..].Trim() : string.Equals(x.Item1?.Name ?? x.Item2!.Name.Trim(), line, StringComparison.Ordinal)).ToList();
            sorted.AddRange(found);
            rest.RemoveAll(found.Contains);
        }
        return [.. sorted, .. rest];
    }
}

/// <summary>The pictures on the keys of sounds. Emoji are fetched once and kept on disk; only the emoji itself is asked for.</summary>
internal static class SoundPictures
{
    public sealed record Picture(string Key, Image Image);

    private static readonly string Dir = Path.Combine(Store.Dir, "emoji");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly Dictionary<string, Picture?> Cache = new();
    private static readonly HashSet<string> Loading = new();
    public static event Action? Arrived;

    /// <summary>The file name of a normal emoji at Twemoji: its code points, without the variation mark unless it is a joined one.</summary>
    internal static string Code(string emoji)
    {
        var runes = emoji.EnumerateRunes().Select(r => r.Value).ToList();
        if (!runes.Contains(0x200D)) runes.RemoveAll(r => r == 0xFE0F);
        return string.Join("-", runes.Select(r => r.ToString("x")));
    }

    public static Picture? Emoji(string? id, string? emoji)
    {
        bool own = id is { Length: > 0 } && id.All(char.IsAsciiDigit);
        if (!own && string.IsNullOrEmpty(emoji)) return null;
        var key = own ? id! : Code(emoji!);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var known)) return known;
            var file = Path.Combine(Dir, key + ".png");
            if (System.IO.File.Exists(file)) try { return Cache[key] = new(key, new Bitmap(new MemoryStream(System.IO.File.ReadAllBytes(file)))); } catch (ArgumentException) { }
            if (!Loading.Add(key)) return null;
        }
        _ = Task.Run(async () =>
        {
            Picture? picture = null;
            try
            {
                var bytes = await Http.GetByteArrayAsync(own ? $"https://cdn.discordapp.com/emojis/{key}.png?size=96" : $"https://cdn.jsdelivr.net/gh/jdecked/twemoji@15.1.0/assets/72x72/{key}.png");
                picture = new(key, new Bitmap(new MemoryStream(bytes)));
                Directory.CreateDirectory(Dir);
                await System.IO.File.WriteAllBytesAsync(Path.Combine(Dir, key + ".png"), bytes);
            }
            catch (Exception e) { Store.Log($"emoji {key}: {e.Message}"); }
            lock (Cache) { Cache[key] = picture; Loading.Remove(key); }
            if (picture != null) Arrived?.Invoke();
        });
        return null;
    }

    public static Picture? File(string path)
    {
        try
        {
            var key = path + System.IO.File.GetLastWriteTimeUtc(path).Ticks;
            lock (Cache) return Cache.TryGetValue(key, out var known) ? known : Cache[key] = new(key, new Bitmap(new MemoryStream(System.IO.File.ReadAllBytes(path))));
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }
}
