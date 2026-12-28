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

    /// <summary>Brings it to the group of this speaker. A message when that did not work.</summary>
    public static async Task<string?> Bring(Room lead)
    {
        if (Plugin == null) return "no Spotify";
        for (int i = 0; ; i++)
        {
            // The number Spotify knows the group by; only the speaker that leads it answers.
            string? id = null, name = null;
            try { if (await Soap.Picture($"http://{lead.Host}/spotifyzc?action=getInfo") is { } json) { var info = JsonNode.Parse(json); id = (string?)info?["deviceID"]; name = (string?)info?["remoteName"]; } }
            catch (Exception e) when (Soap.Expected(e) || e is JsonException or InvalidOperationException) { }
            string? wrong = "the speaker has no number for Spotify";
            if (id is { Length: > 0 })
            {
                var reply = await Remote.Ask(Plugin, new JsonObject { ["cmd"] = "moveTo", ["device"] = id, ["name"] = name }, 15);
                if ((bool?)reply?["ok"] == true) return null;
                wrong = (string?)reply?["error"] ?? "Better Spotify did not answer";
            }
            if (i == 2) return wrong;
            await Task.Delay(400 + 400 * i); // just grouped: Spotify's servers hear of it a moment later
        }
    }
}
