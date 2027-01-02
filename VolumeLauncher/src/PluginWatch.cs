using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Continue Watching while you watch: the dial then shows what plays and controls it, exactly as an App Volume dial for
/// that browser does. For that it is a guest among the App Volume dials, with settings made from its own. Tapping the
/// screen or holding it goes to your series; holding goes back.
/// </summary>
internal sealed partial class Plugin
{
    /// <summary>The browsers to ask what plays for these dials; also one that just stopped, so that is noticed.</summary>
    private IEnumerable<string> WatchApps() => _watch.Any
        ? _videos.Apps().Concat(_media.Where(x => x.Value != null && StreamingServices.IsBrowser(x.Key)).Select(x => x.Key)).ToList() : [];

    /// <summary>What plays (or is paused) that belongs on a Continue Watching dial; what plays goes first.</summary>
    private (string App, MediaInfo Info)? Watching(string service, bool youtube)
    {
        foreach (var (app, m) in _media.OrderByDescending(x => x.Value?.Playing == true))
            if (m is { Service: { } s, Live: false } && StreamingServices.IsBrowser(app) && WatchHistory.Counted(s)
                && (service.Length > 0 ? s.Id == service : youtube || !s.VideoSite)
                && (m.Video == null || WatchHistory.PlayPage(s, m.Video.Url) != null)) return (app, m); // not a trailer on the home page
        return null;
    }

    // Keep the defaults in step with DEFAULTS in watch.html.
    private static JsonObject GuestSettings(JsonObject own, string app)
    {
        string Own(string key, string fallback) => own[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : fallback;
        var settings = new JsonObject
        {
            ["v"] = SettingsVersion, ["app"] = app, ["mediaStyle"] = Own("nowStyle", "player"),
            ["step"] = Own("nowStep", "5"), ["seekStep"] = Own("nowSeek", "10"),
            ["singleAction"] = Own("nowClick", "playpause"), ["doubleAction"] = Own("nowDouble", "next"), ["tripleAction"] = Own("nowTriple", "previous"),
            ["holdAction"] = Own("nowHold", "series"), ["tapAction"] = Own("nowTap", "series"),
            ["doubleTapAction"] = Own("nowDoubleTap", "none"), ["touchHoldAction"] = Own("nowTouchHold", "series"),
        };
        foreach (var key in new[] { PanelArt.RingKey, DialSize.Key, DialSize.AtKey, DialSize.IdKey, BoldDial.LookKey, BoldDial.ColorKey, "rim", "rimColor", "accentPlay", "accentTimeline", "accentLogo" })
            if (own[key] is { } v) settings[key] = v.DeepClone();
        return settings;
    }

    private async Task FollowWatch()
    {
        _videos.KeepPaused = _watch.Any;
        foreach (var (id, own, app) in _watch.Dials(Watching).ToList())
        {
            var guest = _contexts.GetValueOrDefault(id);
            if (app == null)
            {
                if (guest == null) continue;
                guest.HoldTimer?.Cancel();
                guest.ClickTimer?.Cancel();
                guest.TapTimer?.Cancel();
                _contexts.Remove(id);
                await _watch.Back(id);
                continue;
            }
            var settings = GuestSettings(own, app);
            if (guest == null)
            {
                // HoldFired: letting go of the press that brought it here is no click.
                guest = _contexts[id] = new Ctx { Id = id, Action = AppAction, Encoder = true, Guest = true, HoldFired = true, Settings = settings };
                _watch.Hand(id);
            }
            else if (!JsonNode.DeepEquals(guest.Settings, settings)) guest.Settings = settings;
            else continue;
            await RenderDial(guest);
        }
    }

    private async Task BrowseWatch(Ctx c)
    {
        if (!c.Guest) return;
        _watch.Browse(c.Id);
        await FollowWatch();
    }
}
