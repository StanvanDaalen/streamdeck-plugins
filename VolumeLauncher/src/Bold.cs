using System.Drawing;
using System.Globalization;

namespace GameVolume;

/// <summary>The dials in the Bold look.</summary>
internal sealed partial class Plugin
{
    private static readonly Color SystemPurple = BoldArt.Hex("#7C6CF2"), MicGreen = BoldArt.Hex("#43C463");

    /// <summary>A very dark color of an app says nothing on black, so it gets brighter. A streaming service keeps exactly its own, as on the keys.</summary>
    internal static Color Seen(string? html, Color or) => html is not { Length: 7 } || html.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase) ? or
        : StreamingServices.All.Any(s => html.Equals(s.Color, StringComparison.OrdinalIgnoreCase)) ? BoldArt.Hex(html) : BoldArt.Bright(BoldArt.Hex(html));

    private string? OwnTitle(Ctx c) => Str(c, "titleMode", "app") == "custom" && Str(c, "customTitle", "").Trim() is { Length: > 0 } custom ? custom : null;

    private static Action<BoldDial, double, double, double, double> IconTile(Bitmap? icon, Color k, Glyph or, double part = .8) => (d, x, y, s, r) =>
    {
        d.A.Rect(x, y, s, s, r, d.Deep(k));
        if (icon != null) d.A.Logo(icon, x + s / 2, y + s / 2, s * part, s * part); else d.A.Icon(or, x + s * .22, y + s * .22, s * .56);
        d.Edge(x, y, s, r, k);
    };

    private BoldModel BoldOf(Ctx c)
    {
        if (c.Overlay != null && DateTime.UtcNow >= c.OverlayUntil) c.Overlay = null;
        if (IsSystem(c)) return BoldSystem(c);
        if (AppsMode(c)) return BoldApps(c);
        if (AppClosed(c)) return BoldClosedApp(c);
        if (MediaFor(c) is { } media) return BoldMedia(c, media);
        if (c.Action == AppAction) return BoldIdle(c);
        if (ShelfMode(c)) return BoldShelf(c);
        c.ShelfShown = false;
        return BoldGame(c);
    }

    private (string App, string? Exe, Art Art) AppOf(string app)
    {
        var exe = _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app);
        return (app, exe, _art.ForExe("app:" + app.ToLowerInvariant(), exe) ?? _art.NoGame);
    }

    private BoldModel BoldClosedApp(Ctx c)
    {
        var (app, exe, art) = AppOf(Str(c, "app", ""));
        return BoldDial.Closed(AppName(app, exe), BoldArt.AppIcon(exe) ?? BoldArt.Copy(art.KeyIcon));
    }

    private BoldModel BoldIdle(Ctx c)
    {
        var app = Str(c, "app", "");
        if (app.Length == 0) return new() { Kind = BoldModel.Kinds.Media, Color = BoldDial.Grey, Off = true, Title = "Choose an app", Below = "in the settings", PictureKey = "none", Picture = BoldDial.Tile(Glyph.Volume, BoldDial.Grey) };
        var (_, exe, art) = AppOf(app); var sessions = SessionsFor(c); bool audio = sessions.Count > 0, muted = audio && AudioSessions.Muted(sessions);
        float? level = audio ? AudioSessions.Volume(sessions) : G.AppVolumes.TryGetValue(app, out var preset) ? preset : null;
        var name = OwnTitle(c) ?? AppName(app, exe); var k = Seen(RingFor(c).Color ?? art.Accent, BoldDial.Grey); int volume = (int)Math.Round((level ?? 1) * 100);
        if (DateTime.UtcNow < c.VolumeUntil) return BoldModel.Volume(k, name, volume, muted);
        return new()
        {
            Kind = BoldModel.Kinds.Game, Color = k, Title = name, Below = c.Overlay ?? (audio ? "Nothing playing" : "No audio"), Value = volume, Word = muted ? "Mute" : "", Fill = muted ? 0 : volume / 100.0,
            PictureKey = app, Picture = IconTile(BoldArt.AppIcon(exe) ?? BoldArt.Copy(art.KeyIcon), k, Glyph.Volume),
        };
    }

    /// <summary>The logo of a service on the corner of a picture: white with nothing behind it, as on the Spotify dial. Until that one is ready, the badge.</summary>
    internal static Action<BoldArt, double, double, double>? SmallLogo(string? id, Bitmap? badge, out bool white)
    {
        white = false;
        if (badge == null) return null;
        if (id == "spotify") { white = true; return BoldDial.SpotifyMark; }
        if (id == null || !ServiceLogos.White(id) || BoldArt.Copy(ServiceLogos.Tile(id, SettingsStore.Current.EpisodeArt)) is not { } logo) return BoldDial.Mark(badge);
        white = true;
        return BoldDial.WhiteMark(logo, id == "paramount" ? 9 / 108.0 : 0); // its ring of stars is open at the bottom
    }

    private BoldModel BoldMedia(Ctx c, MediaInfo m)
    {
        var (color, badge) = AppIdentity(DialApp(c), m); var (_, exe, art) = AppOf(DialApp(c)); var show = Indicators(c); var (volume, muted) = DialVolume(c);
        var k = Seen(RingFor(c).Color is { } own && Str(c, PanelArt.RingKey, "app") is { Length: 7 } ? own : color ?? (m.Service != null ? null : art.Accent), BoldArt.Hex("#8B93A3"));
        bool seeking = DateTime.UtcNow < c.SeekUntil;
        var code = m.Scoreboard == null ? KeyMedia.EpisodeCode(m) : null;
        string title = m.Scoreboard is { } b ? $"{b.Home} {b.HomeGoals}–{b.AwayGoals} {b.Away}" : m.Title;
        if (!seeking && (muted || DateTime.UtcNow < c.VolumeUntil)) return BoldModel.Volume(k, title, volume, muted);
        var at = seeking ? c.SeekTarget : m.Position;
        var behind = seeking && m.Live ? (m.Duration > at ? m.Duration - at : TimeSpan.Zero) : m.BehindLive;
        string below = c.Overlay ?? (m.Scoreboard != null ? m.Service?.Name ?? "" : code != null ? code + (m.Artist.Length > 0 ? " · " + m.Artist : "") : m.Artist);
        var cover = BoldArt.Load(MediaControl.KeyArtFor(m.Cover) ?? m.Cover, PluginDir); var logo = show.Logo && badge != null && !m.MatchArt ? BoldArt.Load(badge, PluginDir) : null;
        var small = SmallLogo(m.Service is { } s ? StreamingServices.Series(s, m) ?? s.Id : DialApp(c).ToLowerInvariant(), logo, out var white);
        return new()
        {
            Kind = BoldModel.Kinds.Media, Color = k, Title = title, Below = below, Playing = m.Playing,
            Left = m.Live ? behind >= TimeSpan.FromSeconds(30) ? "−" + Clock(behind) : m.Playing ? "LIVE" : "" : m.HasTimeline ? Clock(at) : "",
            Fill = m.Live ? 1 : m.HasTimeline ? at / m.Duration : null, PictureKey = (m.Cover?.GetHashCode() ?? 0) + title + (logo != null) + white,
            Picture = cover != null ? BoldDial.Photo(cover, k, mark: small) : IconTile(BoldArt.AppIcon(exe) ?? BoldArt.Copy(art.KeyIcon), k, Glyph.Play),
        };
    }

    private BoldModel BoldGame(Ctx c)
    {
        var game = DialGame(c);
        if (game == null && c.Preview == null && FixedEntry(c) is { } entry)
        {
            var closed = new RunningGame { Entry = entry, Window = IntPtr.Zero, ExePath = entry.ExactExe ?? GameLibrary.GuessExe(entry), Pids = new(), Started = DateTime.Now };
            return BoldDial.Closed(OwnTitle(c) ?? DisplayName(entry), BoldArt.Copy(_art.LargeIcon(closed)), "Press to play");
        }
        if (game == null) return new() { Kind = BoldModel.Kinds.Media, Color = BoldDial.Grey, Off = true, Title = "No game", Below = c.Overlay ?? "Start a game", PictureKey = "none", Picture = IconTile(BoldArt.Copy(_art.ControllerWhite), BoldDial.Grey, Glyph.Play, .7) };
        var art = _art.ForGame(game); var k = Seen(RingFor(c).Color ?? art.Accent, BoldArt.Hex("#8B93A3")); var name = OwnTitle(c) ?? DisplayName(game);
        var sessions = SessionsFor(c); bool audio = sessions.Count > 0, muted = audio && AudioSessions.Muted(sessions); int volume = audio ? (int)Math.Round((AudioSessions.Volume(sessions) ?? 0f) * 100f) : 0;
        if (audio && DateTime.UtcNow < c.VolumeUntil) return BoldModel.Volume(k, name, volume, muted);
        return new()
        {
            Kind = BoldModel.Kinds.Game, Color = k, Title = name, Below = c.Overlay ?? PlayingStatus(game), Value = volume, Word = !audio ? "–" : muted ? "Mute" : "", Fill = audio && !muted ? volume / 100.0 : 0,
            PictureKey = art.Id, Picture = IconTile(BoldArt.Copy(art.KeyIcon), k, Glyph.Play),
        };
    }

    /// <summary>The icon of a game over its whole tile; one with a shape of its own stands on the color of the game.</summary>
    internal static void GameTile(BoldDial d, Bitmap? icon, Color k, double x, double y, double s, double r)
    {
        if (icon != null && FillsSquare(icon)) { d.A.Image(icon, x, y, s, s, r); return; }
        d.A.Rect(x, y, s, s, r, BoldArt.Mix(k, BoldDial.Night, .45));
        d.A.Logo(icon, x + s / 2, y + s / 2, s * .78, s * .78);
    }

    /// <summary>Whether a picture is solid up to its sides; its corners may be round.</summary>
    internal static bool FillsSquare(Bitmap b)
    {
        lock (b)
            return new[] { .15, .5, .85 }.All(p => new[] { .02, .98 }.All(side =>
                b.GetPixel((int)(p * b.Width), (int)(side * b.Height)).A > 200 && b.GetPixel((int)(side * b.Width), (int)(p * b.Height)).A > 200));
    }

    private BoldModel BoldShelf(Ctx c)
    {
        var games = ShelfGames(c); int at = ShelfAt(c, games);
        if (c.ShelfStarting != null && DateTime.UtcNow > c.ShelfStartUntil) c.ShelfStarting = null;
        (c.ShelfBandTop, c.ShelfBandBottom) = (0, 100); // next to each other now: a tap starts the chosen one
        // Only those near the chosen one are in view.
        var icons = games.Select((g, i) => Math.Abs(i - at) <= 6 ? BoldArt.Copy(ShelfArt(g).KeyIcon) : null).ToList();
        var colors = games.Select((g, i) => icons[i] != null ? Seen(ShelfArt(g).Accent, BoldDial.Grey) : BoldDial.Grey).ToList();
        bool starting = c.ShelfStarting == games[at].Id;
        return new()
        {
            Kind = BoldModel.Kinds.Row, Color = Seen(ShelfArt(games[at]).Accent, BoldArt.Hex("#8B93A3")), Count = games.Count, At = at, Title = DisplayName(games[at]), Hint = c.Overlay ?? (starting ? "Opening…" : $"{at + 1} / {games.Count}"), Key = "shelf",
            Tile = (d, n, x, y, s, r) => GameTile(d, icons.ElementAtOrDefault(n), n < colors.Count ? colors[n] : BoldDial.Grey, x, y, s, r),
        };
    }

    private BoldModel BoldApps(Ctx c)
    {
        var tiles = TilesOf(c); int at = Math.Max(0, tiles.IndexOf(TileOf(c))); var logos = tiles.Select(t => BoldArt.Copy(LogoOf(t))).ToList();
        var k = Seen(Str(c, PanelArt.RingKey, "app") is { Length: 7 } own ? own : tiles[at].Color, BoldArt.Hex("#8B93A3"));
        var sessions = SessionsFor(c);
        if (c.Preview == null && DateTime.UtcNow < c.VolumeUntil)
            return BoldModel.Volume(k, "Volume", Math.Round((AudioSessions.Volume(sessions) ?? G.AppVolumes.GetValueOrDefault(Str(c, "app", ""), 1f)) * 100), sessions.Count > 0 && AudioSessions.Muted(sessions));
        string hint = c.Overlay ?? (tiles[at].Id == SeriesTile ? WatchHistory.ListWithTrackers("", false).Count is > 0 and var n ? $"{n} to continue" : "" : "");
        return new()
        {
            Kind = BoldModel.Kinds.Row, Color = k, Count = tiles.Count, At = at, Title = tiles[at].Name, Hint = hint, Key = "apps",
            Tile = (d, i, x, y, s, r) =>
            {
                bool own = OwnIcon(tiles[i]);
                d.A.Rect(x, y, s, s, r, own ? BoldArt.Hex("#3A3A3A") : BoldArt.Hex(tiles[i].Color ?? "#4A4A4A"));
                if (logos[i] != null) d.A.Logo(logos[i], x + s / 2, y + s / 2, s * (own ? .66 : .74), s * (own ? .66 : .74));
                else if (tiles[i].Id == SeriesTile) d.A.Icon(Glyph.Play, x + s * .2, y + s * .3, s * .6);
                else d.A.Text(x + s / 2, y + s * .68, s * .5, tiles[i].Name[..1], 600, 1);
            },
        };
    }

    private BoldModel BoldSystem(Ctx c)
    {
        if (DateTime.UtcNow < c.MicUntil && SystemAudio.Microphone() is { } mic)
        {
            var m = BoldModel.Volume(mic.Muted ? BoldDial.Red : MicGreen, "Microphone", Math.Round(mic.Volume * 100), mic.Muted);
            (m.Icon, m.IconKey) = (Glyph.Microphone, "mic" + mic.Muted);
            if (mic.Muted) m.Word = "Muted";
            return m;
        }
        if (MediaFor(c) is { } media) return BoldMedia(c, media);
        var device = SystemAudio.Device(DeviceId(c)); var level = SystemAudio.Level(DeviceId(c)); var k = Str(c, PanelArt.RingKey, "app") is { Length: 7 } own ? BoldArt.Hex(own) : SystemPurple;
        var (title, second) = DeviceTitle(device);
        if (level == null) return new() { Kind = BoldModel.Kinds.Value, Color = BoldDial.Grey, Off = true, Label = title, Icon = Glyph.Volume, Word = "–" };
        var v = BoldModel.Volume(k, title, Math.Round(level.Value.Volume * 100), level.Value.Muted);
        v.Icon = level.Value.Muted ? Glyph.Muted : device?.Headphones == true ? Glyph.Headphones : Glyph.Volume; v.IconKey = level.Value.Muted ? "x" : device?.Headphones == true ? "hp" : "";
        v.Sub = c.Overlay ?? (Feature(c, "showAdapter") ? second : "");
        return v;
    }

    /// <summary>What a press on the Seek dial did. Slide: the icon goes aside once; Stuck: it shakes, for there is nowhere to go.</summary>
    internal sealed record SeekAct(Color Color, Glyph Icon, string Big, string Small = "", bool Slide = false, bool Stuck = false) { public long? Since; }
    internal sealed class SeekPress { public long? Since; }

    /// <summary>For a moment over the whole dial: a large icon, and what it did.</summary>
    internal static BoldModel BoldAct(SeekAct act, double? fill) => new()
    {
        Kind = BoldModel.Kinds.Free, Key = "act" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(act), Color = act.Color, Fill = fill, Until = Environment.TickCount64 + 500,
        Draw = d =>
        {
            double age = d.Time - (act.Since ??= d.Time), p = Math.Min(1, age / 320), q = 1 - Math.Pow(1 - p, 3), m = Math.Min(1, age / 420);
            double aside = act.Slide ? Math.Sin(m * Math.PI) * 5 : act.Stuck ? Math.Sin(m * Math.PI * 4) * 2.5 * (1 - m) : 0;
            d.A.Faded(Math.Min(1, q * 1.6), () => d.A.At(37, 50, .55 + .45 * q + Math.Sin(p * Math.PI) * .16, () => d.A.Icon(act.Icon, -18 + aside, -18, 36)));
            const double x = 66, room = 118;
            bool two = BoldArt.Shrink(act.Big, 21, 600, room) < 16 && act.Big.Contains(' ');
            if (act.Small != "") d.A.Text(x, two ? 33 : 41, 14, act.Small, opacity: .9);
            if (!two) { d.A.Fitted(x, act.Small != "" ? 64 : 58, act.Small != "" ? 21 : 24, act.Big, room); return; }
            var words = act.Big.Split(' '); int n = 1;
            while (n < words.Length - 1 && BoldArt.Width(string.Join(' ', words[..(n + 1)]), 16, 600) <= room) n++;
            d.A.Fitted(x, act.Small != "" ? 54 : 46, 16, string.Join(' ', words[..n]), room); d.A.Fitted(x, act.Small != "" ? 73 : 65, 16, string.Join(' ', words[n..]), room);
        },
    };

    /// <summary>While you hold the dial: a ring around the icon that is round when the hold counts.</summary>
    internal static Action<BoldDial> HoldRing(SeekPress press) => d =>
    {
        double p = Math.Min(1, (d.Time - (press.Since ??= d.Time) - 150) / 430.0);
        if (p <= 0) return;
        using var ring = new System.Drawing.Drawing2D.GraphicsPath(); ring.AddArc(27.5f - 13.2f, 28.5f - 13.2f, 26.4f, 26.4f, -90, (float)(360 * p)); d.A.Line(ring, Color.White, 2.2);
    };

    private BoldModel BoldSeek(SeekDial d)
    {
        bool say = DateTime.UtcNow < d.SayUntil;
        Color Of(string? color) => d.Str(PanelArt.RingKey, "app") is { Length: 7 } own ? BoldArt.Hex(own) : Seen(color, BoldArt.Hex(SeriesArt.Gold));
        if (d.Act is { } act && DateTime.UtcNow < d.ActUntil) return BoldAct(act, Seekable() is var (x, y) && TimeOf(x, y) is { } t ? (d.JumpIn == y && DateTime.UtcNow < d.JumpUntil ? d.JumpTo : t.At) / t.Length : null);
        if (Seekable() is var (w, v))
        {
            var k = Of(WatchKeys.ServiceOf(w)?.Color); var (name, title) = WatchKeys.Names(w); var code = EpisodeCode(w);
            if (TimeOf(w, v) is not { } time) return new() { Kind = BoldModel.Kinds.Media, Color = k, Title = name, Below = code.Length > 0 ? code : title, PictureKey = name, Picture = BoldDial.Tile(Glyph.Clock, k) };
            double at = d.JumpIn == v && DateTime.UtcNow < d.JumpUntil ? d.JumpTo : time.At, rest = Math.Max(0, time.Length - at);
            return new()
            {
                Color = k, Key = "seek", Icon = v.Playing ? Glyph.Clock : Glyph.Paused, IconKey = v.Playing ? "" : "paused", Label = v.Playing ? "Ends at " + BlockArt.TimeOfDay(DateTime.Now.AddSeconds(rest / time.Rate)) : "Paused",
                Behind = d.Down && !d.Turned && SeekGesture(d, "hold") != "none" ? HoldRing(d.Press) : null, Until = d.Down && !d.Turned ? Environment.TickCount64 + 650 : 0,
                Word = "−" + BlockArt.Clock(TimeSpan.FromSeconds(rest)), Fill = at / time.Length,
            };
        }
        if (ComingFor(d) is ({ } c, var index, var count))
        {
            var k = Of(null); var airs = c.Airs.ToLocalTime(); int days = (airs.Date - DateTime.Today).Days;
            return new()
            {
                Kind = BoldModel.Kinds.Media, Color = k, Title = c.Series, Below = say ? d.Say : $"S{c.Season} E{c.Episode}" + (Reminders.Has(c.Key) ? " · reminder" : ""), Number = index, PictureKey = c.Series + c.Key, Fill = (index + 1.0) / count,
                Left = (days <= 0 ? "Today" : days == 1 ? "Tomorrow" : airs.ToString("ddd d MMM", CultureInfo.InvariantCulture)) + " " + BlockArt.TimeOfDay(airs), Picture = BoldDial.Photo(BoldArt.Copy(EpisodeArt.Poster(c.Series, "")), k, Glyph.Calendar),
            };
        }
        return new() { Kind = BoldModel.Kinds.Media, Color = BoldDial.Grey, Off = true, Title = "Nothing playing", Below = Trackers.TraktOn ? "No episodes soon" : "Connect Trakt", PictureKey = "none", Picture = BoldDial.Tile(Glyph.Calendar, BoldDial.Grey) };
    }
}

internal sealed partial class WatchKeys
{
    /// <summary>One series at a time, with its poster; the box fills with how far you are.</summary>
    private static BoldModel BoldOf(Ctx c, Watched? w, int index, int count)
    {
        if (w == null) return new() { Kind = BoldModel.Kinds.Media, Color = BoldDial.Grey, Off = true, Title = "Nothing watched yet", PictureKey = "none", Picture = BoldDial.Tile(Glyph.Television, BoldDial.Grey) };
        var (top, below) = Names(w); var service = ServiceOf(w); var color = Str(c, PanelArt.RingKey) is { Length: 7 } own ? own : service?.Color;
        var k = Plugin.Seen(color, BoldArt.Hex("#8B93A3"));
        if (w is { Series.Length: > 0, Episode: { } e } && SettingsStore.Current.EpisodeNumber) below = (w.Season is { } s ? $"S{s} E{e}" : $"E{e}") + " · " + below;
        bool timeline = w.Duration > 1;
        var left = timeline ? KeyMedia.TimeLeft(new MediaInfo("", "", true, TimeSpan.FromSeconds(w.Position), TimeSpan.FromSeconds(w.Duration), null, null, null, false, false, false)) ?? "" : "";
        var picture = BoldArt.Copy(EpisodeArt.Poster(w.Series, w.Art)) ?? BoldArt.Load(Picture(w).Cover); var small = Plugin.SmallLogo(service?.Id, BoldArt.Load(Badge(service), PluginDir), out var white);
        return new()
        {
            Kind = BoldModel.Kinds.Media, Color = k, Title = top, Below = below, Left = left.Length > 0 ? left : count > 1 ? $"{index + 1} / {count}" : "", Number = index, Fill = timeline ? Math.Clamp(w.Position / w.Duration, 0, 1) : 0,
            PictureKey = w.Key + (picture != null) + (small != null) + white, Marked = small != null, Picture = BoldDial.Photo(picture, k, Glyph.Television, small),
        };
    }
}
