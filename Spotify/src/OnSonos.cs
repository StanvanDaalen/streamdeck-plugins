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
    /// <summary>Where the music was heard last: the speakers, or this PC (false). Null: nothing played yet.</summary>
    private bool? _heardThere;
    private bool _playedHere;
    private readonly SemaphoreSlim _sonosAsk = new(1, 1);

    private static bool Direct(Ctx c) => Str(c, "sonosVolume") != "spotify";
    /// <summary>Speakers in a room need smaller steps than a headset: a step of their own.</summary>
    private static int SonosStep(Ctx c)
    {
        var n = c.Settings["sonosStep"] as JsonValue;
        int step = n == null ? 2 : n.TryGetValue(out double d) ? (int)Math.Clamp(d, 1, 25) : n.TryGetValue(out string? s) && int.TryParse(s, out var i) ? i : 2;
        return Math.Clamp(step, 1, 25);
    }
    private int? VolumeNow(Ctx c) => Direct(c) && _sonos is { } s ? s.Level : UsesAppVolume(c) ? _appVolume ?? _volumeKept : SpotifyAudio.Volume();
    private bool MutedNow(Ctx c) => Direct(c) && _sonos is { } s ? s.Muted : UsesAppVolume(c) ? (_appVolume ?? _volumeKept) == 0 : SpotifyAudio.Muted();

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
            bool here = _media.State.Playing, known = r["playing"] != null, plays = (bool?)r["playing"] != false;
            // From a queue of the speakers: only while Spotify itself is quiet, or the dial means the one you hear here.
            bool there = (int?)r["volume"] != null && ((bool?)r["connect"] != false || !here);
            // Paused, the speakers stay linked to Spotify. The dial is then for where you heard the music last, so it never turns
            // speakers that you do not hear.
            if (there && !plays) there = !here && (_heardThere ?? _api.Restricted);
            else if (there && known) _heardThere = true;
            if (here && !there) _heardThere = false;
            bool was = _sonos != null;
            _sonos = there ? new((int)r["volume"]!, (bool?)r["muted"] == true) : null;
            if (was != there) Log.Write("volume dial: for " + (there ? "Sonos" : "this PC"));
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

    /// <summary>Music that starts or stops here can be music that moved: the next turn asks again.</summary>
    private void CheckMoved()
    {
        if (_media.State.Playing == _playedHere) return;
        _playedHere = _media.State.Playing;
        _sonosAt = DateTime.MinValue;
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
