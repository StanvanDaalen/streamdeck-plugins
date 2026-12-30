namespace F1;

/// <summary>
/// Build check (--png-test): every key in every state as a picture, drawn from test data, to look at. Nothing of
/// this runs in the plugin itself.
/// </summary>
internal static class KeySheet
{
    public static void Write(string dir)
    {
        Directory.CreateDirectory(dir);
        var rest = Motion.Rest;
        void Save(string name, string svg)
        {
            var url = Art.Png(svg, 144, keep: false);
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        }
        foreach (var (name, svg) in Art.KeyImages()) Save(name, svg);
        foreach (var state in Enum.GetValues<TrackState>()) Save("track-" + state, Art.TrackKey(state, 99, rest));
        Save("track-lights-off", Art.TrackKey(TrackState.Clear, 99, rest, lightsOff: true));
        Save("track-lights-off-long", Art.TrackKey(TrackState.DoubleYellow, 99, rest, lightsOff: true));
        Save("track-note", Art.TrackKey(TrackState.Clear, 99, rest, note: "LIGHTS ON"));
        foreach (var n in new[] { 1, 2, 3, 4, 12 }) Save("party-" + n, Art.PartyKey(n, "#1fe06a", rest));
        Save("party-amber", Art.PartyKey(4, "#ffc21a", rest));
        Save("party-red", Art.PartyKey(4, Art.Bar, rest));
        Save("party-off", Art.PartyKey(null, Art.Grey, rest));
        Save("race-caption", Art.Key(Art.Chequered(rest), "Race", caption: "Yas Marina"));
        Save("race-busy", Art.Key(Art.Chequered(rest), "Race", "…", caption: "LIVE · Spa-Francorchamps", captionColor: Art.Rim));
        Save("hide-on", Art.Key(Art.Eye(true, rest), "Show", on: true));
        Save("full-on", Art.Key(Art.Fullscreen(true, rest), "Exit full"));
        Save("full-dim", Art.Key(Art.Fullscreen(false, rest), "Fullscreen", dim: true));
        Save("start-3", Art.Key(Art.Lights(3), "Start"));
        Save("live-behind", Art.Key(Art.Live(rest), "-40s", labelColor: Art.Amber, upper: false, dim: true));
        Save("calendar", Art.Key(Art.Calendar(rest), "Pick session"));
        Save("play", Art.Key(Art.Play(rest), "Play"));
        Save("next", Art.NextKey("Bahrain", "FP1", "12 Mar 12:30", "75d 3h", false));
        Save("weather-rain", Art.WeatherKey(Art.Sky.Rain, "17°", "TRACK 21°", "RAIN", true, rest));
        Save("weather-forecast", Art.WeatherKey(Art.Sky.Cloud, "24°", "SPRINT Q SAT 16:30", "RAIN 40%", true, rest));
        Save("weather-later", Art.WeatherKey(Art.Sky.Sun, "–", "FORECAST", "FROM 25 FEB", false, rest));
        Save("top3-quali", Art.TowerKey("Top 3", new Art.TowerRow[] { new("VER", "#4781d7", ""), new("NOR", "#ff8000", "+0.012"), new("HUL", "#f50537", "+10.301") }, rest));
        Save("top3-none", Art.TowerKey("Top 3", Array.Empty<Art.TowerRow>(), rest, "NO SESSION"));
        Save("teams", Art.TowerKey("Teams", new Art.TowerRow[] { new("MER", "#27f4d2", "736"), new("FER", "#e8002d", "545"), new("RBR", "#4781d7", "485.5") }, rest));
        // the block of the weekend: Grand Prix and five sessions side by side
        Save("w0", Art.GrandPrixKey("bh", "Bahrain", 1, false, true, rest));
        Save("w1", Art.WeekendKey("Practice 1", "12:30", "Replay", Art.SessionLook.Done, false, true, true, rest));
        Save("w2", Art.WeekendKey("Sprint quali", "16:30", "Live now", Art.SessionLook.Live, false, true, true, rest));
        Save("w3", Art.WeekendKey("Sprint", "13:00", "in 21 hours", Art.SessionLook.Next, false, true, true, rest));
        Save("w4", Art.WeekendKey("Qualifying", "17:00", "Sat 13 Mar", Art.SessionLook.Coming, false, true, true, rest));
        Save("w5", Art.WeekendKey("Race", "16:00", "Sun 14 Mar", Art.SessionLook.Coming, true, true, false, rest));
        Save("gp-long", Art.GrandPrixKey("sa", "Saudi Arabia", 2, false, false, rest));
        Save("gp-us", Art.GrandPrixKey("us", "Las Vegas", 22, false, false, rest));
        // the movements, five moments of each
        foreach (var t in new[] { .05, .15, .3, .45, .7 })
        {
            var m = new Motion(t);
            string n = $"-t{(int)(t * 100):00}";
            Save("m-race" + n, Art.Key(Art.Chequered(m), "Race")); Save("m-quali" + n, Art.Key(Art.Stopwatch(m), "Quali"));
            Save("m-live" + n, Art.Key(Art.Live(m), "Live")); Save("m-replay" + n, Art.Key(Art.Rewind(10, m), "Replay"));
            Save("m-refresh" + n, Art.Key(Art.Refresh(m), "Refresh")); Save("m-full" + n, Art.Key(Art.Fullscreen(false, m), "Fullscreen"));
            Save("m-join" + n, Art.PartyKey(3, "#1fe06a", m, Art.PartyMove.Joined)); Save("m-go" + n, Art.PartyKey(3, "#1fe06a", m, Art.PartyMove.Started)); Save("m-pick" + n, Art.Key(Art.Calendar(m), "Pick")); Save("m-show" + n, Art.Key(Art.Eye(true, m), "Show"));
            Save("m-hide" + n, Art.Key(Art.Eye(false, m), "Hide")); Save("m-invite" + n, Art.Key(Art.Plane(m), "Invite"));
            Save("m-close" + n, Art.Key(Art.Power(m), "End session")); Save("m-pause" + n, Art.Key(Art.Pause(m), "Pause"));
            Save("m-party" + n, Art.PartyKey(4, "#1fe06a", m)); Save("m-gp" + n, Art.GrandPrixKey("bh", "Bahrain", 1, false, false, m));
            Save("m-top3" + n, Art.TowerKey("Top 3", new Art.TowerRow[] { new("VER", "#4781d7", ""), new("NOR", "#ff8000", "+2.4"), new("LEC", "#e8002d", "+5.1") }, m));
            Save("m-weather" + n, Art.WeatherKey(Art.Sky.Sun, "24°", "TRACK 38°", "RAIN 0%", true, m));
            Save("m-track" + n, Art.TrackKey(TrackState.DoubleYellow, t, m));
        }
    }
}
