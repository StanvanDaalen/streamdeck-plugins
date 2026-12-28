namespace F1;

/// <summary>What the keys show in the two styles from before 1.34: word for word as it was then.</summary>
internal sealed partial class Plugin
{
    private string? ClassicKey(Ctx c) => c.Action switch
    {
        Flags => ClassicFlagsKey(),
        Pause => _mv.Main?.Paused == true ? Classic.Key(Classic.Play(), "Play") : Classic.Key(Classic.Pause(), "Pause"),
        Live => ClassicLiveKey(),
        Fullscreen => ClassicFullscreenKey(),
        Sync => ClassicSyncKey(),
        Race => Classic.Key(Classic.Chequered(), "Race", IsWorking(Race) ? "…" : null, Art.Amber, caption: Opens("race", out var rc), captionColor: rc),
        Quali => Classic.Key(Classic.Stopwatch(), "Quali", IsWorking(Quali) ? "…" : null, Art.Amber, caption: Opens("quali", out var qc), captionColor: qc),
        Close => ClassicStartEndKey(),
        Start => ClassicStartKey(),
        Replay => Classic.Key(Classic.Rewind(10), "Replay", labelColor: _mv.Main == null ? Art.Grey : Art.White),
        Hide => ClassicRefreshStateKey(c, (F1Desktop() is { } fd ? !fd.OnIt : _hidden)
            ? Classic.Key(Classic.ScreenRefresh(hidden: true), "Show", labelColor: Art.Grey)
            : Classic.Key(Classic.ScreenRefresh(hidden: false), "Hide")),
        RefreshKey => ClassicRefreshStateKey(c, Classic.Key(Classic.Refresh(), "Refresh", labelColor: _mv.Online ? Art.White : Art.Grey)),
        Invite => Classic.Key(Classic.Plane(), "Invite"),
        Back => Classic.Key(Classic.Back(), "Back"),
        Profile => Classic.Key(Classic.F1Mark(), "F1"),
        Mode when !Art.HasLogo => Classic.Key(Classic.F1Mark(), "F1 Mode", ModePill, ModePillColor),
        _ => null,
    };

    private string ClassicLiveKey()
    {
        var main = _mv.Main;
        double shown = ShownLatency;
        if (main == null) return Classic.Key(Classic.Live(Art.Grey), "No stream", labelColor: Art.Grey);
        if (!main.Live)
            return Math.Abs(shown) < 1
                ? Classic.Key(Classic.Live(Art.Grey), "Replay", labelColor: Art.Grey)
                : Classic.Key(Classic.Live(Art.Grey), "Replay " + Offset(shown), labelColor: Art.Amber, upper: false);
        return shown < 1
            ? Classic.Key(Classic.Live(), "You're live")
            : Classic.Key(Classic.Live(Art.Grey), Offset(shown), labelColor: Art.Amber, upper: false);
    }

    private string ClassicFlagsKey()
    {
        if (!Hue.Paired) return Classic.Key(Classic.Flag(Art.Grey), "Pair Hue", "OFF", Art.Grey);
        if (!S.FlagsEnabled) return Classic.Key(Classic.Flag(Art.Grey), "Flags", "OFF", Art.Grey);
        var f = _flags.Current;
        return f == Flag.Green
            ? Classic.Key(Classic.Flag(), "Flags", "ON")
            : Classic.Key(f == Flag.Chequered ? Classic.Chequered() : Classic.Flag(FlagEngine.Color(f)), FlagEngine.Label(f), "ON", labelColor: FlagEngine.Color(f));
    }

    private string ClassicSyncKey()
    {
        if (!F1Party.Installed) return Classic.Key(Classic.Sync(), "Sync");
        if (_party is not { Mode: "host" or "guest" } p) return Classic.Key(Classic.Party(on: false), "Party", labelColor: Art.Grey);
        var color = p.Sync switch { "ok" => Art.Green, "warn" => Art.Amber, _ => Art.Red };
        // you are in it yourself: never 0, also while F1 Party is still connecting and has no member list yet
        return Classic.Key(Classic.Party(count: Math.Max(1, p.Members).ToString(), countColor: color), "Party",
            caption: p.Mode == "host" ? p.Code + " · HOST" : p.Code, captionColor: Art.Grey);
    }

    private string ClassicStartEndKey()
    {
        if (IsWorking(Close)) return Classic.Key(Classic.Power(), "End session", "…", Art.Amber);
        if (F1Party.Installed && !_f1ModeOn && NoSession) return Classic.Key(Classic.Calendar(), "Start", caption: "pick a session");
        return Classic.Key(Classic.Power(), "End session");
    }

    private string ClassicStartKey()
    {
        int left = _party?.Countdown ?? 0;
        if (left > 0) return Classic.Key(Classic.Lights(Math.Clamp(6 - left, 1, 5)), "Start", caption: "lights out soon", captionColor: Art.Red);
        return Classic.Key(Classic.Lights(0), "Start", caption: _party is { Mode: "guest" } ? "host starts" : "together",
            labelColor: _party is { Mode: "guest" } ? Art.Grey : Art.White);
    }

    private string ClassicFullscreenKey()
    {
        var main = _mv.Main;
        if (main == null) return Classic.Key(Classic.Expand(Art.Grey), "Fullscreen", labelColor: Art.Grey);
        return main.Fullscreen
            ? Classic.Key(Classic.Collapse(), "Exit full")
            : Classic.Key(Classic.Expand(), "Fullscreen");
    }

    private string ClassicRefreshStateKey(Ctx c, string idle)
    {
        if (_refreshing) return Classic.Key(Classic.Refresh(_spin * 30), "Refresh", labelColor: Art.Amber);
        if (DateTime.UtcNow < _refreshNoteUntil)
            return Classic.Key(Classic.Refresh(), _refreshNote, labelColor: _refreshNote == "Failed" ? Art.Red : Art.Green);
        if (c.HoldStart is { } held && DateTime.UtcNow - held > TimeSpan.FromMilliseconds(150))
            return Classic.WithEdgeProgress(idle, (DateTime.UtcNow - held).TotalSeconds / 1.0);
        return idle;
    }
}
