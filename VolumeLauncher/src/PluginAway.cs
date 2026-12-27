using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// The Setup key "Away": pauses the series and videos that play in the browser, and lets the same ones play on when you
/// are back. Only what the Chrome extension tells about, so never Spotify or another app.
/// </summary>
internal sealed partial class Plugin
{
    private async Task<JsonObject> OnRemote(JsonObject m) => (string?)m["cmd"] switch
    {
        "list" => new JsonObject { ["ok"] = true },
        "away" => await Away(m["parts"] as JsonArray),
        "back" => await Back(m["undo"] as JsonObject),
        _ => new JsonObject { ["error"] = "unknown command" },
    };

    private async Task<JsonObject> Away(JsonArray? parts)
    {
        var undo = new JsonObject();
        if (parts?.Any(p => (string?)p == "series") == true)
        {
            // Playing() leaves live streams out; a muted video is a preview or something in the background.
            var playing = _videos.Playing().Where(v => !v.Muted).ToList();
            foreach (var v in playing) _videos.Play(v, false);
            await Until(() => playing.All(v => !v.Playing));
            var paused = playing.Where(v => !v.Playing).ToList();
            if (playing.Count > 0) SettingsStore.Log($"away: paused {paused.Count} of {playing.Count} ({string.Join(", ", playing.Select(v => v.Host))})");
            if (paused.Count == 0 && playing.Count > 0) return new JsonObject { ["error"] = "the video did not pause" };
            if (paused.Count > 0)
                undo["videos"] = new JsonArray(paused.Select(v => (JsonNode)new JsonObject { ["app"] = v.App, ["key"] = v.Key, ["page"] = AwayPage(v.Url) }).ToArray());
        }
        return new JsonObject { ["ok"] = true, ["undo"] = undo };
    }

    private async Task<JsonObject> Back(JsonObject? undo)
    {
        var wanted = (undo?["videos"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        BrowserVideo? Find(JsonObject w) => _videos.Get((string?)w["app"] ?? "", (string?)w["key"] ?? "") is { } v && AwayPage(v.Url) == (string?)w["page"] ? v : null;
        // This plugin may have just started: the extension connects again within a few seconds.
        await Until(() => wanted.All(w => Find(w) != null));
        // A closed tab, or one that shows something else by now, is left alone.
        var found = wanted.Select(Find).OfType<BrowserVideo>().Where(v => !v.Playing).ToList();
        foreach (var v in found) _videos.Play(v, true);
        await Until(() => found.All(v => v.Playing));
        if (found.Count > 0) SettingsStore.Log($"back: {found.Count(v => v.Playing)} of {found.Count} play on");
        return found.Any(v => !v.Playing) ? new JsonObject { ["error"] = "the video did not start" } : new JsonObject { ["ok"] = true };
    }

    private static async Task Until(Func<bool> done, int ms = 2000)
    {
        for (var end = DateTime.UtcNow.AddMilliseconds(ms); !done() && DateTime.UtcNow < end;) await Task.Delay(50);
    }

    /// <summary>What an address shows: without the time and tracking behind it, but with YouTube's video.</summary>
    private static string AwayPage(string url) => !Uri.TryCreate(url, UriKind.Absolute, out var u) ? url
        : u.Host + u.AbsolutePath + (u.Query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith("v=", StringComparison.Ordinal)) is { } v ? "?" + v : "");
}
