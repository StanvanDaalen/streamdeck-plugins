using System.Diagnostics;
using System.Text.Json.Nodes;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace DiscordControl;

/// <summary>
/// "Mute me while Claude listens" (off until you turn it on): while Claude has a microphone open, you are muted in Discord.
/// Always sets a fixed state and never toggles. When you were muted already, or unmute yourself meanwhile, it leaves that
/// alone. That it muted you is saved first, so after a crash the next start turns your microphone on again.
/// </summary>
internal static class AutoMute
{
    private static readonly string FilePath = Path.Combine(Store.Dir, "automute.json");
    /// <summary>For tests: this file being there stands for Claude listening.</summary>
    private static readonly string? TestFile = Environment.GetEnvironmentVariable("STAN_DISCORD_LISTEN") is { Length: > 0 } s ? s : null;
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200), Request = TimeSpan.FromSeconds(2);
    private static readonly SemaphoreSlim Step = new(1, 1);
    private static readonly object StateLock = new();

    private static bool _on, _mine, _handled, _stopping;

    public static bool On => _on;
    /// <summary>Claude listens now (only looked at while this is on).</summary>
    public static bool Heard { get; private set; }
    /// <summary>Claude started or stopped listening.</summary>
    public static event Action? Changed;

    private static bool Hear(bool listens)
    {
        if (Heard != listens) { Heard = listens; Changed?.Invoke(); }
        return listens;
    }

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath) || JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject o) return;
            _on = (bool?)o["on"] ?? false;
            _mine = (bool?)o["mutedByUs"] ?? false;
        }
        catch (Exception e) { Store.Log("auto mute settings: " + e.Message); }
    }

    private static void Save()
    {
        Directory.CreateDirectory(Store.Dir);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, new JsonObject { ["on"] = _on, ["mutedByUs"] = _mine }.ToJsonString());
        File.Move(temp, FilePath, true);
    }

    private static void SetMine(bool mine)
    {
        lock (StateLock) { if (_mine == mine) return; _mine = mine; Save(); }
    }

    /// <summary>Turning it off while Claude listens turns your microphone on again at the next step.</summary>
    public static void Set(bool on)
    {
        lock (StateLock) { _on = on; Save(); }
    }

    /// <summary>The Away key takes over a mute that is ours: true when there was one. It puts it back itself.</summary>
    public static bool HandOver()
    {
        lock (StateLock) { if (!_mine) return false; _mine = false; Save(); return true; }
    }

    public static async Task Loop()
    {
        string? lastError = null;
        while (!_stopping)
        {
            try
            {
                bool listens = Hear(_on && Listening());
                if (_on || _mine) await Apply(listens);
                else _handled = false;
                lastError = null;
            }
            catch (Exception e)
            {
                if (e.Message != lastError) Store.Log("auto mute: " + e.Message);
                lastError = e.Message;
                Hear(false);
                await Task.Delay(1000);
            }
            await Task.Delay(Poll);
        }
    }

    /// <summary>Stream Deck closes the plugin: do not leave you muted.</summary>
    public static async Task Stop()
    {
        _stopping = true;
        if (!_mine || !DiscordRpc.Connected) return;
        try { await Apply(false).WaitAsync(TimeSpan.FromSeconds(1.5)); } catch (Exception e) { Store.Log("auto mute: " + e.Message); }
    }

    private static async Task Apply(bool listening)
    {
        await Step.WaitAsync();
        try
        {
            if (_stopping) listening = false;
            if (!listening && !_mine) { _handled = false; return; }
            // After a restart of Discord its mute is looked at afresh.
            if (!DiscordRpc.Connected) { _handled = false; if (!await DiscordRpc.EnsureAsync()) return; }

            if (listening)
            {
                if (_handled)
                {
                    // You turned your microphone on yourself: from here on it is yours.
                    if (_mine && DiscordRpc.Voice != null && !DiscordRpc.SelfMute && !DiscordRpc.SelfDeaf) SetMine(false);
                    return;
                }
                await DiscordRpc.ReadVoice(Request);
                if (!DiscordRpc.SelfMute && !DiscordRpc.SelfDeaf)
                {
                    SetMine(true);
                    await DiscordRpc.SetVoice(new JsonObject { ["mute"] = true }, Request);
                    Store.Log("auto mute: Claude listens, muted");
                }
                _handled = true;
                return;
            }

            _handled = false;
            // Deafened by yourself meanwhile: undeafening would leave you muted, so wait for that.
            if (DiscordRpc.SelfDeaf) return;
            await DiscordRpc.ReadVoice(Request);
            if (DiscordRpc.SelfDeaf) return;
            if (DiscordRpc.SelfMute)
            {
                await DiscordRpc.SetVoice(new JsonObject { ["mute"] = false }, Request);
                Store.Log("auto mute: microphone on again");
            }
            SetMine(false);
        }
        finally { Step.Release(); }
    }

    // ---------- does Claude listen? ----------

    private static List<MMDevice> _microphones = new();
    private static DateTime _microphonesAt;
    private static readonly Dictionary<uint, (string Name, DateTime At)> Names = new();

    /// <summary>Windows keeps, per microphone, which program has it open. (The registry's list of microphone use is not
    /// reliable: it can stop being updated.) Claude is the app and Claude Code in a terminal, both claude.exe.</summary>
    private static bool Listening()
    {
        if (TestFile != null) return File.Exists(TestFile);
        try
        {
            if (DateTime.UtcNow - _microphonesAt > TimeSpan.FromSeconds(3))
            {
                Forget();
                using var all = new MMDeviceEnumerator();
                _microphones = all.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
                _microphonesAt = DateTime.UtcNow;
            }
            foreach (var microphone in _microphones)
            {
                var manager = microphone.AudioSessionManager;
                manager.RefreshSessions();
                var sessions = manager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    using var session = sessions[i];
                    if (session.State == AudioSessionState.AudioSessionStateActive && IsClaude(session.GetProcessID)) return true;
                }
            }
            return false;
        }
        catch { Forget(); throw; }
    }

    /// <summary>"DiscordControl.exe --listening 10": says for so many seconds when Claude listens, and what looking costs.</summary>
    public static int Watch(double seconds)
    {
        bool? before = null;
        int looks = 0;
        var clock = Stopwatch.StartNew();
        var used = Process.GetCurrentProcess().TotalProcessorTime;
        for (; clock.Elapsed.TotalSeconds < seconds; Thread.Sleep(Poll), looks++)
            if (Listening() is var now && now != before) Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {((before = now) == true ? "listens" : "does not listen")}");
        using var me = Process.GetCurrentProcess();
        Console.WriteLine($"{looks} looks, {(me.TotalProcessorTime - used).TotalMilliseconds / clock.Elapsed.TotalSeconds:0.0} ms of processor time per second, {me.HandleCount} handles");
        return 0;
    }

    private static void Forget()
    {
        foreach (var m in _microphones) try { m.Dispose(); } catch { }
        _microphones = new();
        _microphonesAt = default;
    }

    private static bool IsClaude(uint pid)
    {
        if (pid == 0) return false;
        if (!Names.TryGetValue(pid, out var known) || DateTime.UtcNow - known.At > TimeSpan.FromSeconds(10))
        {
            string name = "";
            try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { }
            if (Names.Count > 200) Names.Clear();
            Names[pid] = known = (name, DateTime.UtcNow);
        }
        return known.Name.Equals("claude", StringComparison.OrdinalIgnoreCase);
    }
}
