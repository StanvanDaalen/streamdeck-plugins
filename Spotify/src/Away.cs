using GameVolume;
using System.Text.Json.Nodes;

namespace StanSpotify;

/// <summary>The Setup key "be right back": pauses the music, and lets it go on when you are back. Always one way, never a toggle.</summary>
internal sealed partial class Plugin
{
#if TEST
    private const string RemoteName = "spotify-test"; // the plugin that is installed keeps its own
#else
    private const string RemoteName = "spotify";
#endif

    private async Task<JsonObject> OnRemote(JsonObject m)
    {
        var reply = new JsonObject();
        // For Sonos Control: only questions to Spotify's servers, so the dials do not have to wait for it.
        if ((string?)m["cmd"] is "playing" or "song" or "pause")
        {
            if (!_api.LoggedIn) return new JsonObject { ["error"] = "Connect Spotify in the settings of Better Spotify first" };
            if ((string?)m["cmd"] == "playing") { var (playing, speaker) = await _api.PlaysNow(); return new JsonObject { ["playing"] = playing, ["speaker"] = speaker }; }
            if ((string?)m["cmd"] == "song") return await _api.PlayingSong() ?? new JsonObject { ["error"] = $"Spotify did not tell what plays ({_api.LastStatus})" };
            _sonosAt = DateTime.MinValue;
            return new JsonObject { ["ok"] = await _api.PausePlaying() };
        }
        if ((string?)m["cmd"] == "here")
        {
            var spot = _contexts.Values.Select(c => WindowPlacement.From(c.Settings)).FirstOrDefault(s => s.On) ?? _spot;
            return await PlayHere(spot ?? WindowPlacement.From(new JsonObject())) is { } wrong ? new JsonObject { ["error"] = wrong } : new JsonObject { ["ok"] = true };
        }
        await WithGate(async () =>
        {
            switch ((string?)m["cmd"])
            {
                case "away":
                    // undo is kept by Setup, so it still works when this plugin was restarted in between.
                    var undo = new JsonObject();
                    if (m["parts"] is JsonArray parts && parts.Any(p => (string?)p == "music"))
                    {
                        await _media.RefreshAsync();
                        if (_media.State is { HasSession: true, Playing: true })
                        {
                            await _media.Pause();
                            if (_media.State.Playing) { reply["error"] = "Spotify did not pause"; return; }
                            undo["music"] = true;
                        }
                    }
                    reply["ok"] = true;
                    reply["undo"] = undo;
                    break;
                case "back":
                    if ((m["undo"] as JsonObject)?["music"] is JsonValue v && v.TryGetValue(out bool paused) && paused)
                    {
                        await _media.RefreshAsync();
                        if (!_media.State.HasSession) { reply["error"] = "Spotify is closed"; return; }
                        if (!_media.State.Playing) // you may have started it yourself
                        {
                            await _media.Play();
                            if (!_media.State.Playing) { reply["error"] = "Spotify did not play"; return; }
                        }
                    }
                    reply["ok"] = true;
                    break;
                default:
                    reply["error"] = "unknown command";
                    return;
            }
            await RenderAll();
        });
        if (reply.Count == 0) reply["error"] = "failed, see the log";
        return reply;
    }
}
