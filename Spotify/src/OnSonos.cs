using System.Text.Json.Nodes;
using StanRemote;

namespace StanSpotify;

/// <summary>
/// While Spotify plays on Sonos, the Sonos Control plugin changes the volume of the speakers over the home network, in steps as
/// small as you like; the slider in Spotify goes along. Without that plugin, or when you choose so, Spotify's own slider is moved,
/// which only goes per 10%.
/// </summary>
internal sealed partial class Plugin
{
#if TEST
    private static readonly string SonosPlugin = Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_SONOS") ?? "none";
#else
    private const string SonosPlugin = "sonos";
#endif
    private sealed record SonosVolume(int Level, bool Muted);
    /// <summary>Null: Spotify does not play on Sonos.</summary>
    private volatile SonosVolume? _sonos;
    private DateTime _sonosAt = DateTime.MinValue;
    private readonly SemaphoreSlim _sonosAsk = new(1, 1);

    private static bool Direct(Ctx c) => Str(c, "sonosVolume") != "spotify";
    /// <summary>Speakers in a room need smaller steps than a headset: a step of their own.</summary>
    private static int SonosStep(Ctx c)
    {
        var n = c.Settings["sonosStep"] as JsonValue;
        int step = n == null ? 2 : n.TryGetValue(out double d) ? (int)Math.Clamp(d, 1, 25) : n.TryGetValue(out string? s) && int.TryParse(s, out var i) ? i : 2;
        return Math.Clamp(step, 1, 25);
    }
    private int? VolumeNow(Ctx c) => Direct(c) && _sonos is { } s ? s.Level : UsesAppVolume(c) ? _appVolume : SpotifyAudio.Volume();
    private bool MutedNow(Ctx c) => Direct(c) && _sonos is { } s ? s.Muted : UsesAppVolume(c) ? _appVolume == 0 : SpotifyAudio.Muted();

    /// <summary>
    /// Looks in the list of pipes: File.Exists would open it, and take the turn of a real question. Between two questions it is
    /// gone for a moment.
    /// </summary>
    private static async Task<bool> SonosThere()
    {
        for (int i = 0; i < 4; i++)
        {
            try { if (Directory.EnumerateFiles(@"\\.\pipe\").Any(p => p.EndsWith("StanRemote." + SonosPlugin, StringComparison.OrdinalIgnoreCase))) return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; } // the question itself will tell
            await Task.Delay(60);
        }
        return false;
    }

    /// <summary>Asks Sonos Control, which may not be installed: then its pipe is not there and this costs nothing.</summary>
    private async Task<bool> AskSonos(JsonObject question)
    {
        if (!await SonosThere()) { _sonos = null; return false; }
        await _sonosAsk.WaitAsync();
        try
        {
            var r = await Remote.Ask(SonosPlugin, question, 4);
            _sonosAt = DateTime.UtcNow;
            if (r == null) return false; // busy: as it was
            // From the queue of the speakers, or paused there (they stay linked to Spotify): only while Spotify itself is quiet,
            // or the dial means the one you hear here.
            _sonos = (int?)r["volume"] is { } level && ((bool?)r["connect"] != false && (bool?)r["playing"] != false || !_media.State.Playing) ? new(level, (bool?)r["muted"] == true) : null;
            return _sonos != null;
        }
        finally { _sonosAsk.Release(); }
    }

    /// <summary>Whether it plays there now; known for a moment, so turning does not ask with every step.</summary>
    private async Task<bool> OnSonos()
    {
        if (DateTime.UtcNow - _sonosAt > TimeSpan.FromSeconds(3)) await AskSonos(new JsonObject { ["cmd"] = "volume" });
        return _sonos != null;
    }

    /// <summary>Keeps up with a volume that is changed on the speaker or in the Sonos app.</summary>
    private async Task SonosLoop()
    {
        while (_ws.State == System.Net.WebSockets.WebSocketState.Open)
        {
            await Task.Delay(TimeSpan.FromSeconds(_sonos != null ? 3 : 8));
            try
            {
                var was = _sonos;
                if (!_contexts.Values.Any(Direct) || !SpotifyRuns()) { _sonos = null; continue; }
                await OnSonos();
                if (_sonos != was) await WithGate(RenderAll);
            }
            catch (Exception e) { Log.Write("sonos: " + e.Message); }
        }
    }
}
