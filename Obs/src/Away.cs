using System.Text.Json.Nodes;

namespace ObsControl;

/// <summary>
/// For the Be Right Back key of the Setup plugin. "list" says what there is to choose from. "away" goes to the chosen break
/// scene and switches the chosen microphone and camera off, only while you are live; "back" puts back what "away" changed.
/// Setup keeps what to put back.
/// </summary>
internal sealed partial class Plugin
{
    /// <summary>Another name for tests, so they never reach the installed plugin.</summary>
    private static string RemoteName => Environment.GetEnvironmentVariable("STAN_OBS_REMOTE") is { Length: > 0 } s ? s : "obs";

    private async Task<JsonObject> OnRemote(JsonObject ask)
    {
        JsonObject? reply = null;
        await WithGate(async () => { reply = await Answer(ask); await RenderAllAsync(); });
        return reply ?? Error("OBS did not answer");
    }

    private async Task<JsonObject> Answer(JsonObject ask)
    {
        static JsonArray List(IEnumerable<string> items) => new(items.Select(i => (JsonNode?)i).ToArray());
        string Str(string key) => (string?)ask[key] ?? "";
        var say = new List<string>();
        var reply = new JsonObject { ["ok"] = true };
        switch (Str("cmd"))
        {
            case "list":
                if (!_state.Ready) return reply;
                reply["scenes"] = List(_state.Scenes);
                reply["sounds"] = List(_state.Muted.Keys.Order());
                reply["pictures"] = List(_state.Items.Where(i => i.Picture).Select(i => i.Source).Distinct().Order());
                return reply;
            case "away":
                reply["undo"] = new JsonObject();
                if (!Obs.Running) return reply;
                if (!_state.Ready) return Error(_obs.LastError.Length > 0 ? _obs.LastError : "OBS is still starting");
                if (!_state.Stream.Active) return reply;
                reply["undo"] = await _state.Leave(Str("scene"), Str("mic"), new[] { Str("camera"), Str("with") }.Where(s => s.Length > 0).ToArray(), say);
                break;
            case "back":
                if (ask["undo"] is not JsonObject { Count: > 0 } undo) return reply;
                if (!_state.Ready) return Error("OBS is not running");
                await _state.Return(undo, say);
                break;
            default: return Error("Unknown question");
        }
        if (say.Count > 0) reply["say"] = string.Join(". ", say);
        return reply;
    }

    private static JsonObject Error(string text) => new() { ["error"] = text };
}
