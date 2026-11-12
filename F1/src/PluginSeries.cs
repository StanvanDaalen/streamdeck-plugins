using System.Text.Json.Nodes;

namespace F1;

/// <summary>
/// Keys and dials set to "follow the series" (settings.series = "follow") work for the series chosen with
/// a double click on their Mode key: F1, F2, F3, MotoGP, Moto2 or IndyCar. With F1 chosen they are the
/// normal F1 keys (same code, same look). Keys without that setting are always F1.
/// </summary>
internal sealed partial class Plugin
{
    private RaceData _race = RaceData.Offline;

    private static SeriesId SeriesOf(Ctx c) => c.Follow ? Series.Current : SeriesId.F1;

    // ------------------------------------------------------------ events

    /// <summary>Handles a key/dial event of a follow key; false = not handled here, run the F1 code.</summary>
    private async Task<bool> SeriesEventAsync(Ctx c, string? ev, JsonObject? payload)
    {
        // The Mode key of a follow page always gets the series gestures (also with F1 chosen).
        if (c.Action == Mode && ev is "keyDown" or "keyUp")
        {
            if (ev == "keyDown") ModeDown(c); else await ModeUp(c);
            return true;
        }
        var s = SeriesOf(c);
        if (s == SeriesId.F1) return false;
        if (Series.UsesMultiViewer(s))
        {
            // F2/F3 play in MultiViewer: its player controls are the F1 ones. Only these differ.
            switch (c.Action)
            {
                case Race or Quali:
                    if (ev == "keyDown") HoldToClose(c, s);
                    else if (ev == "keyUp" && ReleaseHold(c)) Background(c, $"{Series.Name(s)} layout", () => OpenMvSetupAsync(s, LayoutKind(c)));
                    return true;
                case Session:
                    return true; // no public F2/F3 timing: nothing to switch
                case Flags when ev is "keyDown" or "dialDown" or "touchTap":
                    await Alert(c); // no flag source for F2/F3
                    return true;
            }
            return false;
        }

        // MotoGP, Moto2, IndyCar: the video in Chrome, through the extension.
        var v = Browser.VideoFor(s);
        switch (ev)
        {
            case "keyDown":
                switch (c.Action)
                {
                    case Race or Quali: HoldToClose(c, s); break;
                    case Flags: await ToggleFlags(); break;
                    case Live: if (v == null || !await Browser.GoLiveAsync(v)) await Alert(c); break;
                    case Pause: if (v == null || !await Browser.SetPausedAsync(v, !v.Paused)) await Alert(c); break;
                    case Fullscreen: if (v == null || !await Browser.SetFullscreenAsync(v, !v.Fullscreen)) await Alert(c); break;
                    case Sync: await Alert(c); break; // one stream: nothing to sync
                }
                break;
            case "keyUp":
                if (c.Action is Race or Quali && ReleaseHold(c))
                    Background(c, $"{Series.Name(s)} openen", () => OpenBrowserSeriesAsync(s));
                break;
            case "dialRotate":
                int ticks = (int?)payload?["ticks"] ?? 0;
                switch (c.Action)
                {
                    case Volume when v != null:
                        if (v.Muted && ticks > 0) await Browser.SetMutedAsync(v, false);
                        await Browser.SetVolumeAsync(v, v.Volume + ticks * S.VolumeStep / 100.0);
                        break;
                    case Latency when v != null:
                        await Browser.SeekAsync(v, ticks * S.LatencyStep);
                        break;
                    default: return false; // brightness and zone are the same for every series
                }
                break;
            case "dialDown" or "touchTap":
                switch (c.Action)
                {
                    case Volume: if (v != null) await Browser.SetMutedAsync(v, !v.Muted); break;
                    case Latency when v != null:
                        bool live = (ev == "dialDown") == (S.LatencyPush != "pause");
                        if (live) await Browser.GoLiveAsync(v); else await Browser.SetPausedAsync(v, !v.Paused);
                        break;
                    default: return false;
                }
                break;
            default:
                return false;
        }
        return true;
    }

    /// <summary>Race/Quali/Mode on a follow page: holding 1 s closes the series (like Close F1).</summary>
    private void HoldToClose(Ctx c, SeriesId s)
    {
        c.HoldFired = false;
        c.Hold?.Cancel();
        var cts = c.Hold = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(1000, cts.Token); }
            catch (OperationCanceledException) { return; }
            await WithGate(async () =>
            {
                if (cts.IsCancellationRequested) return;
                c.HoldFired = true;
                c.Click?.Cancel();
                Background(c, $"{Series.Name(s)} sluiten", () => CloseSeriesAsync(s));
                await Task.CompletedTask;
            });
        });
    }

    /// <summary>Key released: true when it was a short press (the hold did not fire).</summary>
    private static bool ReleaseHold(Ctx c)
    {
        c.Hold?.Cancel();
        c.Hold = null;
        return !c.HoldFired;
    }

    private void ModeDown(Ctx c) => HoldToClose(c, SeriesOf(c));

    /// <summary>Mode key on a follow page: click = start, double click = next series, hold = close.</summary>
    private async Task ModeUp(Ctx c)
    {
        if (!ReleaseHold(c)) return;
        if (c.Click != null)
        {
            c.Click.Cancel();
            c.Click = null;
            await SwitchSeriesAsync(Series.Next(Series.Current));
            return;
        }
        var click = c.Click = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(350, click.Token); }
            catch (OperationCanceledException) { return; }
            await WithGate(async () =>
            {
                if (click.IsCancellationRequested) return;
                c.Click = null;
                var s = Series.Current;
                if (_hidden) await ToggleHiddenAsync(c); // hidden with the F1 page's Mode key: bring it back
                else if (s == SeriesId.F1)
                {
                    if (_f1ModeOn && _f1Running) await Ok(c); else Background(c, "F1 Mode", StartF1Async);
                }
                else Background(c, $"{Series.Name(s)} Mode", () => StartSeriesAsync(s));
            });
        });
    }

    private async Task SwitchSeriesAsync(SeriesId s)
    {
        if (_flags.Active) await _flags.BackToNormalAsync();
        _flags.ResetFeed();
        S.Series = s.ToString();
        Store.Save();
        _race = RaceData.Offline;
        Store.Log($"serie: {Series.Name(s)}");
        foreach (var x in _contexts.Values) x.Hash = null; // everything redrawn in the new colours
    }

    // ------------------------------------------------------------ start / open / close

    /// <summary>A series' Mode: its desktop, then MultiViewer (F2/F3) or its page in Chrome.</summary>
    private async Task<bool> StartSeriesAsync(SeriesId s)
    {
        if (S.ModeDesktop != "current") await Desktops.GoToNamedAsync(S.DesktopName);
        if (S.ModeFlagsOn && !S.FlagsEnabled) { S.FlagsEnabled = true; Store.Save(); }
        if (Series.UsesMultiViewer(s))
        {
            if (!Apps.MultiViewerInstalled)
            {
                Apps.OfferDownload("MultiViewer", $"{Series.Name(s)} kijk je via F1 TV in MultiViewer.", Apps.MultiViewerDownload, oncePerRun: false);
                return false;
            }
            return await Apps.LaunchAsync(MultiViewer.Process, Apps.MultiViewerExe, $"--remote-debugging-port={S.MvPort}",
                S.PlaceMultiViewer, t => t == "MultiViewer");
        }
        return await OpenBrowserSeriesAsync(s);
    }

    /// <summary>The series' page in Chrome: through the extension when it is connected, else in the default browser.</summary>
    private static async Task<bool> OpenBrowserSeriesAsync(SeriesId s)
    {
        var url = Series.WatchUrl(s);
        if (url.Length == 0) return false;
        if (Browser.Connected) return await Browser.OpenAsync(url);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) { Store.Log("pagina openen: " + e.Message); return false; }
    }

    /// <summary>F2/F3 Race/Quali: your own MultiViewer setup "F2 Race", "F3 Quali" … for the session open in MultiViewer.</summary>
    private async Task<bool> OpenMvSetupAsync(SeriesId s, string kind)
    {
        var name = MvSetupName(s, kind);
        if (name == null) { Store.Log($"{Series.Name(s)} {kind}: geen MultiViewer-setup gevonden"); return false; }
        if (!await MvSetups.EnsureAsync()) return false;
        var r = await MvSetups.RestoreAsync(name, new List<int>());
        Store.Log($"{Series.Name(s)} setup {name}: {r}");
        if (r == "ok") await Task.Delay(1500);
        return r == "ok";
    }

    private static string? MvSetupName(SeriesId s, string kind)
    {
        var tag = Series.Name(s);
        var names = MvSetups.List().Select(x => x.Name).Where(n => n.Contains(tag, StringComparison.OrdinalIgnoreCase)).ToList();
        return kind == "quali"
            ? names.FirstOrDefault(n => n.Contains("qual", StringComparison.OrdinalIgnoreCase))
            : names.FirstOrDefault(n => n.Contains("race", StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault(n => !n.Contains("qual", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<bool> CloseSeriesAsync(SeriesId s)
    {
        if (s == SeriesId.F1) return await CloseF1Async();
        await WithGate(async () => { _closing = true; await _flags.BackToNormalAsync(); });
        try
        {
            if (Series.UsesMultiViewer(s)) { if (S.CloseMultiViewer) await Desktops.CloseAppAsync(MultiViewer.Process); }
            else if (Browser.VideoFor(s) is { } v) await Browser.CloseTabAsync(v);
            if (S.ModeDesktop != "current") await Desktops.GoToAsync(0);
            return true;
        }
        finally { await WithGate(async () => { await _flags.BackToNormalAsync(); _closing = false; }); }
    }

    // ------------------------------------------------------------ polling

    /// <summary>The chosen series' public feed, polled with MultiViewer (not for F1, which uses MultiViewer's timing).</summary>
    private static async Task<(SeriesId, RaceData)> PollSeriesAsync()
    {
        var s = Series.Current;
        return (s, s == SeriesId.F1 ? RaceData.Offline : await RaceFeeds.GetAsync(s));
    }

    // ------------------------------------------------------------ drawing

    /// <summary>Draws a follow key/dial for another series; false = F1, drawn by the F1 code.</summary>
    private async Task<bool> SeriesRenderAsync(Ctx c)
    {
        var s = SeriesOf(c);
        if (s == SeriesId.F1) return false;
        if (c.Encoder) { await SeriesDialAsync(c, s); return true; }

        string? image = SeriesKey(c, s);
        if (image == null || image == c.Hash) return true;
        c.Hash = image;
        await SendAsync(new JsonObject
        {
            ["event"] = "setImage", ["context"] = c.Id,
            ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 },
        });
        return true;
    }

    private static string Short(SeriesId s) => s switch
    {
        SeriesId.MotoGP => "MGP", SeriesId.Moto2 => "M2", SeriesId.IndyCar => "INDY", _ => Series.Name(s),
    };

    private static string LogoName(SeriesId s) => s.ToString().ToLowerInvariant();

    /// <summary>The F1 drawing in the series' colour, or greyed out when the series cannot do it.</summary>
    private static string Styled(string svg, SeriesId s, bool works) =>
        Art.DataUrl(works ? Art.Recolor(svg, Series.Color(s)) : Art.Disabled(svg));

    private string? SeriesKey(Ctx c, SeriesId s)
    {
        var accent = Series.Color(s);
        bool mv = Series.UsesMultiViewer(s);
        var v = mv ? null : Browser.VideoFor(s);
        switch (c.Action)
        {
            case Mode:
            {
                string? pill = IsWorkingFollow(Mode) ? "…" : null;
                var label = $"{Short(s)} Mode";
                return Art.KeyWithLogoFile(Art.LogoFileFor(LogoName(s)), label, pill, Art.Amber, accent)
                       ?? Art.DataUrl(Art.Recolor(Art.Key(Art.SeriesMark(Short(s), Art.Red), label, pill, Art.Amber), accent));
            }
            case Race:
                return Styled(Art.Key(Art.Chequered(), "Race", IsWorkingFollow(Race) ? "…" : null, Art.Amber), s, !mv || MvSetupName(s, "race") != null);
            case Quali:
                return Styled(Art.Key(Art.Stopwatch(), "Quali", IsWorkingFollow(Quali) ? "…" : null, Art.Amber), s, !mv || MvSetupName(s, "quali") != null);
            case Session:
                return mv ? Styled(Art.InfoKey("Session", "–", "No data", Art.Grey), s, false) : Styled(RaceSessionKey(), s, true);
            case Flags:
                if (mv) return Styled(Art.Key(Art.Flag(Art.Grey), "Flags", "OFF", Art.Grey), s, false);
                // A red flag keeps its red (recolouring would turn it into the series colour).
                if (_flags.Current == Flag.Red && S.FlagsEnabled && Hue.Paired) return Art.DataUrl(FlagsKey());
                return Styled(FlagsKey(), s, _race.Flag != null || !_race.HasSession);
            case Sync:
                return mv ? Styled(Art.Key(Art.Sync(), "Sync"), s, true) : Styled(Art.Key(Art.Sync(), "Sync"), s, false);
            case Pause when mv:
            case Live when mv:
            case Fullscreen when mv:
                return Styled(c.Action switch
                {
                    Pause => _mv.Main?.Paused == true ? Art.Key(Art.Play(), "Play") : Art.Key(Art.Pause(), "Pause"),
                    Live => LiveKey(),
                    _ => FullscreenKey(),
                }, s, true);
            case Pause:
                return Styled(v?.Paused == true ? Art.Key(Art.Play(), "Play") : Art.Key(Art.Pause(), "Pause"), s, v != null);
            case Fullscreen:
                return Styled(v?.Fullscreen == true ? Art.Key(Art.Collapse(), "Exit full", "ON") : Art.Key(Art.Expand(), "Fullscreen"), s, v != null);
            case Live:
            {
                if (v == null) return Styled(Art.Key(Art.Live(Art.Grey), "No stream", labelColor: Art.Grey), s, Browser.Connected);
                if (!v.Live) return Styled(Art.Key(Art.Live(Art.Grey), "Replay", labelColor: Art.Grey), s, true);
                double behind = v.Behind ?? 0;
                return Styled(behind < 3
                    ? Art.Key(Art.Live(), "You're live")
                    : Art.Key(Art.Live(Art.Grey), Offset(behind), labelColor: Art.Amber, upper: false), s, true);
            }
        }
        return null;
    }

    private string RaceSessionKey()
    {
        var r = _race;
        var name = r.SessionShort ?? "Session";
        if (!r.HasSession) return Art.InfoKey("Session", "–", r.Online ? (r.Status is { Length: > 0 } st && st.Contains("on track") ? st : "No session") : "Offline", Art.Grey);
        return r.IsRace && r.Lap != null
            ? Art.InfoKey(name, r.LapShort ?? "–", r.Leader ?? "Laps", Art.White)
            : Art.InfoKey(name, r.Remaining ?? "–", r.Leader ?? "Remaining", Art.White);
    }

    private async Task SeriesDialAsync(Ctx c, SeriesId s)
    {
        var accent = Series.Color(s);
        bool mv = Series.UsesMultiViewer(s);
        string icon, title, value, detail, valueColor = Art.White, bar_c = accent;
        int bar;
        bool works = true;

        switch (c.Action)
        {
            case Flags:
            {
                var f = _flags.Current;
                bool canFlag = !mv;
                bool on = S.FlagsEnabled && Hue.Paired && canFlag;
                string color = on ? (f == Flag.Green ? Art.Green : FlagEngine.Color(f)) : Art.Grey;
                icon = f == Flag.Chequered && on ? Art.Chequered() : Art.Flag(color);
                title = !canFlag ? $"{Series.Name(s)} · no flags" : !Hue.Paired ? "Flags · pair Hue" : S.FlagsEnabled ? "Track status" : "Flags off";
                value = !canFlag ? "Not available" : !_race.Online ? "Offline" : !_race.HasSession ? "No session" : FlagEngine.Label(f);
                if (on && _race.HasSession) valueColor = color;
                detail = !canFlag ? "No public timing feed" : !_race.HasSession ? (_race.Status ?? "Waiting for a session")
                    : $"{_race.LapShort ?? _race.SessionShort ?? "–"} · lights {Math.Round(S.Brightness / 254.0 * 100)}%";
                bar_c = canFlag ? color : Art.Dim;
                bar = (int)Math.Round(S.Brightness / 254.0 * 100);
                works = canFlag;
                break;
            }
            case Volume when mv:
            case Latency when mv:
                // F2/F3 in MultiViewer: the F1 dial, recoloured.
                await RenderDialRecolored(c, accent);
                return;
            case Volume:
            {
                var v = Browser.VideoFor(s);
                int pct = v == null ? 0 : (int)Math.Round(v.Volume * 100);
                icon = Art.Speaker(Art.White, v?.Muted == true);
                title = "Volume";
                value = v == null ? (Browser.Connected ? "No stream" : "No Chrome") : v.Muted ? "Muted" : $"{pct}%";
                detail = v == null ? (Browser.Connected ? "No video playing in Chrome" : "Chrome extension not connected") : v.Title;
                bar = v?.Muted == true ? 0 : pct;
                works = v != null;
                break;
            }
            case Latency:
            {
                var v = Browser.VideoFor(s);
                double behind = v?.Behind ?? 0;
                icon = Art.Clock(v != null && v.Live && behind < 3 && !v.Paused ? Art.Red : Art.White);
                title = v?.Live == false ? "Replay" : "Live delay";
                value = v == null ? (Browser.Connected ? "No stream" : "No Chrome")
                    : (v.Paused ? "Paused " : "") + (!v.Live ? "Replay" : behind < 3 ? "LIVE" : Offset(behind));
                if (value == "LIVE") valueColor = Art.Red;
                else if (v != null && behind >= 3) valueColor = Art.Amber;
                detail = v == null ? "Open the stream in Chrome" : $"{S.LatencyStep}s per click · push = live";
                bar = (int)Math.Min(100, behind / 60 * 100);
                works = v != null;
                break;
            }
            default:
                // Zone: the same for every series (it picks the lights).
                await RenderDialRecolored(c, accent);
                return;
        }

        var svgIcon = Art.Icon(icon);
        bool keepRed = c.Action == Flags && _flags.Current == Flag.Red && works;
        var payload = new JsonObject
        {
            ["accent"] = new JsonObject { ["value"] = 100, ["bar_fill_c"] = works ? accent : Art.Dim },
            ["icon"] = Art.Png(keepRed ? svgIcon : works ? Art.Recolor(svgIcon, accent) : Art.Disabled(svgIcon), 72),
            ["title"] = title,
            ["value"] = new JsonObject { ["value"] = value, ["color"] = works ? (valueColor == Art.Red && !keepRed ? accent : valueColor) : Art.Grey },
            ["detail"] = detail,
            ["indicator"] = new JsonObject { ["value"] = bar, ["bar_fill_c"] = works ? bar_c : Art.Dim },
        };
        var json = payload.ToJsonString();
        if (json == c.Hash) return;
        c.Hash = json;
        await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    /// <summary>The F1 dial as it is, with F1 red swapped for the series colour.</summary>
    private Task RenderDialRecolored(Ctx c, string accent) => RenderDial(c, accent);
}
