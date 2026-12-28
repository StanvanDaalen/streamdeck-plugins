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

    /// <summary>Spotify said yes; the speakers have it a moment later.</summary>
    private static async Task<bool> Arrived(Room lead)
    {
        for (int i = 0; i < 16; i++)
        {
            var at = await Home.Source(lead);
            if (at is { Connect: true, Now: true }) return true;
            if (i == 9 && at.Connect) try { await Home.Play(lead); } catch (Exception e) when (Soap.Expected(e)) { }
            await Task.Delay(300);
        }
        return false;
    }

    /// <summary>What the speaker is called on the network: RINCON_38420B16DF9C01400 is Sonos-38420B16DF9C.</summary>
    private static string? Host(string id) => id.StartsWith("RINCON_", StringComparison.Ordinal) && id.Length >= 19 ? "Sonos-" + id.Substring(7, 12) : null;

    /// <summary>
    /// Brings it to the group of this speaker. When Spotify can choose the speakers it moves there; when it cannot (its
    /// window is closed, or it does not see them) the speakers take over the same song at the same place. A message when that did not work.
    /// </summary>
    public static async Task<string?> Bring(Room lead)
    {
        if (Plugin == null) return "no Spotify";
        // The number and name Spotify knows the group by; only the speaker that leads it answers.
        string? id = null, name = null;
        try { if (await Soap.Picture($"http://{lead.Host}/spotifyzc?action=getInfo") is { } json) { var info = JsonNode.Parse(json); id = (string?)info?["deviceID"]; name = (string?)info?["remoteName"]; } }
        catch (Exception e) when (Soap.Expected(e) || e is JsonException or InvalidOperationException) { }
        // Their own music first quiet: Spotify comes late, or not at all, to speakers that still play something else.
        if (await Home.Source(lead) is { Queue: true, Now: true }) try { await Home.Pause(lead); } catch (Exception e) when (Soap.Expected(e)) { }
        for (int i = 0; i < 2 && id is { Length: > 0 }; i++)
        {
            if ((bool?)(await Remote.Ask(Plugin, new JsonObject { ["cmd"] = "moveTo", ["device"] = id, ["name"] = name, ["host"] = Host(lead.Id) }, 15))?["ok"] != true) break;
            if (await Arrived(lead)) return null;
            Log.Write("spotify: said yes, but is not on the speakers" + (i == 0 ? "; once more" : ""));
        }

        var song = await Remote.Ask(Plugin, new JsonObject { ["cmd"] = "song" }, 10);
        var songs = (song?["songs"] as JsonArray)?.Select(x => (string?)x).OfType<string>().ToList() ?? [];
        if (songs.Count == 0) return (string?)song?["error"] ?? "Better Spotify did not answer";
        if (!Music.IsSpotify(songs[0])) return "this is a file of your own, not a Spotify song";
        await Music.Take(lead, songs, (int?)song!["ms"] ?? 0, (string?)song["from"], () => Remote.Ask(Plugin, new JsonObject { ["cmd"] = "pause" }, 6));
        return null;
    }
}
