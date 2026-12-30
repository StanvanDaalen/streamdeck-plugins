using System.Text.Json;
using System.Text.Json.Nodes;
using StanRemote;

namespace SonosControl;

/// <summary>Spotify could not bring the music over.</summary>
internal sealed class SpotifyException(string message) : Exception(message);

/// <summary>
/// Music that plays in Spotify somewhere else (your headphones, your phone) goes to the speakers, at the same place in the same
/// song. The Better Spotify plugin does that: it has the account. Without that plugin nothing happens here.
/// </summary>
internal static class Follow
{
    // Tests with made up speakers never talk to the real plugin.
    private static readonly string? Plugin = Environment.GetEnvironmentVariable("STAN_SONOS_SPOTIFY") ?? (Finder.Testing ? null : "spotify");

    /// <summary>
    /// Spotify is playing on something else than these speakers. What you play there goes before whatever the speakers were doing:
    /// an old queue of Sonos that still runs is not the song you are listening to.
    /// </summary>
    /// <param name="music">The speakers play something already. Then Spotify may be that itself.</param>
    public static async Task<bool> Elsewhere(bool music) =>
        Plugin != null && await Remote.Ask(Plugin, new JsonObject { ["cmd"] = "playing" }, 5) is { } r && (bool?)r["playing"] == true
        && (!music || (bool?)r["speaker"] == false);

    /// <summary>
    /// Brings it to the group of this speaker. The speaker fetches it itself: pressing play on a speaker that was last used by
    /// Spotify makes it continue there what your account plays anywhere, and Spotify stays in control. When that does not work the
    /// speakers take over the same song at the same place, from a queue of their own. A message when nothing worked.
    /// </summary>
    public static async Task<string?> Bring(Room lead)
    {
        if (Plugin == null) return "no Spotify";
        for (int i = 0; i < 2; i++)
        {
            try { await Home.Fetch(lead); } catch (Exception e) when (Soap.Expected(e)) { Log.Write("spotify: " + e.Message); }
            for (int k = 0; k < 10; k++)
            {
                if (await Home.OnConnect(lead)) return null;
                await Task.Delay(300);
            }
        }
        Log.Write("spotify: did not come by itself, the speakers take over");

        var song = await Remote.Ask(Plugin, new JsonObject { ["cmd"] = "song" }, 10);
        var songs = (song?["songs"] as JsonArray)?.Select(x => (string?)x).OfType<string>().ToList() ?? [];
        if (songs.Count == 0) return (string?)song?["error"] ?? "Better Spotify did not answer";
        if (!Music.IsSpotify(songs[0])) return "this is a file of your own, not a Spotify song";
        await Music.Take(lead, songs, (int?)song!["ms"] ?? 0, (string?)song["from"], () => Remote.Ask(Plugin, new JsonObject { ["cmd"] = "pause" }, 6));
        return null;
    }

    /// <summary>Back to this PC, from these speakers or from anything else. A message when it did not work.</summary>
    public static async Task<string?> ToPc()
    {
        if (Plugin == null) return "no Spotify";
        var r = await Remote.Ask(Plugin, new JsonObject { ["cmd"] = "here" }, 19);
        return r == null ? "Better Spotify did not answer" : (string?)r["error"];
    }
}
