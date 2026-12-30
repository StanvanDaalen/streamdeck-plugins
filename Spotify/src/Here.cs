using GameVolume;
using System.Text.Json.Nodes;

namespace StanSpotify;

/// <summary>Brings the music back to this PC, from the speakers or wherever it plays.</summary>
internal sealed partial class Plugin
{
    private readonly SemaphoreSlim _coming = new(1, 1);

    /// <summary>A Play on Device key without a device of its own is for this PC.</summary>
    private static bool ForThisPc(Ctx c) => c.IsKey && c.Action == DeviceAction && Str(c, "deviceId") is "" or "here";

    private static bool IsThisPc(string name) => name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The music goes on here, at the same place in the same song; what was paused stays paused. Spotify is started when it is
    /// closed. Outside the gate: Spotify's servers may need seconds to see this PC. A message when it did not work.
    /// </summary>
    private async Task<string?> PlayHere(WindowPlacement.Spot spot)
    {
        if (!ApiOn) return "Connect Spotify in the settings of Better Spotify first";
        if (!await _coming.WaitAsync(0)) return null; // on its way already
        try
        {
            if (!SpotifyMedia.IsRunning) SpotifyMedia.Launch(spot);
            Device? pc = null;
            // Sonos Control waits for the answer, and that has a limit of 20 seconds.
            for (var until = DateTime.UtcNow.AddSeconds(11); ;)
            {
                var all = await _api.Devices();
                pc = all?.FirstOrDefault(d => IsThisPc(d.Name)) ?? (all?.Where(d => d.Type.Equals("Computer", StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null);
                if (pc != null || _api.RateLimited || _api.LastStatus is 401 or 403 || DateTime.UtcNow > until) break;
                await Task.Delay(1200);
            }
            if (pc == null) { Log.Write($"here: Spotify does not name this PC (status {_api.LastStatus})"); return "Spotify does not see this PC"; }
            // Speakers that play the songs from a queue of their own: Spotify itself does not know about that music.
            var own = await SonosThere() ? await StanRemote.Remote.Ask(SonosPlugin, new JsonObject { ["cmd"] = "song" }, 5) : null;
            var songs = (own?["songs"] as JsonArray)?.Select(s => (string?)s).OfType<string>().ToList() ?? [];
            bool ok;
            if (songs.Count > 0)
            {
                ok = await _api.PlayOn(pc.Id, songs, (int?)own!["ms"] ?? 0);
                if (ok) await StanRemote.Remote.Ask(SonosPlugin, new JsonObject { ["cmd"] = "quiet" }, 5);
            }
            else ok = await _api.Transfer(pc.Id);
            Log.Write($"here: {(songs.Count > 0 ? $"{songs.Count} songs of the speakers" : "moved")}, {(ok ? "ok" : $"failed ({_api.LastStatus})")}");
            if (!ok) return "Spotify did not come to this PC";
            _sonos = null;
            _heardThere = false;
            _sonosAt = DateTime.MinValue;
            await WithGate(async () => { await PlaysOn(pc.Id); await RenderAll(); });
            return null;
        }
        finally { _coming.Release(); }
    }

    private void BringHere(Ctx c)
    {
        var spot = SpotOf(c);
        _ = Task.Run(async () =>
        {
            string? wrong;
            try { wrong = await PlayHere(spot); }
            catch (Exception e) { wrong = "failed"; Log.Write("here: " + e); }
            if (wrong != null) await WithGate(() => AlertAsync(c));
        });
    }
}
