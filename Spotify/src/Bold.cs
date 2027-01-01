using System.Drawing;
using GameVolume;
using Windows.Media;

namespace StanSpotify;

/// <summary>The dials in the Bold look.</summary>
internal sealed partial class Plugin
{
    private static Color BoldColor(Ctx c) => BoldArt.Hex(RingColor(c) ?? SpotifyRing);

    /// <summary>Spotify is not open: every dial shows the same, and a press opens it. While you turn through a list you can still choose from it.</summary>
    private bool SaysClosed(Ctx c) => BoldDial.On(c.Id, c.Settings) && !SpotifyRuns() && !(c.Browse && (c.BrowseKind == "devices" || DateTime.UtcNow < c.BrowseUntil));

    private static BoldModel BoldClosed => BoldDial.Closed("Spotify", null, draw: (d, x, y, s) => BoldDial.SpotifyMark(d.A, x, y, s * .45, d.Tone == BoldDial.Tones.None ? null : BoldArt.Hex("#1ED760")));

    private static void LikedMark(BoldArt a, double x, double y, double r)
    {
        a.Circle(x, y, r, BoldArt.Hex(LikedGreen));
        a.At(x - r, y - r, r / 12, () => a.Path("M6.5 12.5l3.700 3.700L17.500 8.500", Color.White, 2.8f));
    }

    private BoldModel BoldSong(Ctx c)
    {
        var s = _media.State; var k = BoldColor(c); var now = DateTime.UtcNow;
        bool seeking = now < c.SeekUntil;
        if (!seeking && now < c.VolumeUntil)
        {
            if (UsesAppVolume(c) && !(Direct(c) && _sonos != null) && now - _appVolumeAt > AppVolumeFresh) RefreshAppVolume();
            bool muted = MutedNow(c);
            if (VolumeNow(c) is { } volume) return BoldModel.Volume(k, "Spotify", volume, muted);
        }
        bool track = s.HasSession && s.Title.Length > 0;
        if (!track) return new() { Kind = BoldModel.Kinds.Media, Color = k, Title = "Nothing playing", Below = "Spotify", Playing = false, PictureKey = "none", Picture = BoldDial.Tile(Glyph.Note, k) };
        var at = seeking ? c.SeekTarget : s.Position;
        // The same choice as in the Classic look. "logo" turns the small white logo green; without that logo it is the check.
        string logo = Str(c, "boldLogo") is "green" or "off" ? Str(c, "boldLogo") : "white", mark = Str(c, "likedMark");
        if (mark is not ("badge" or "dot" or "check" or "artist" or "logo" or "off")) mark = "ring";
        if (mark == "logo" && logo != "white") mark = "badge";
        bool liked = ApiOn && _liked == true && mark != "off"; var green = BoldArt.Hex(LikedGreen);
        // The edge only says "liked" when it is not green for every song.
        (Color, double)? edge = mark != "ring" ? null : liked ? (green, 3.2) : (green, 0);
        var small = logo == "off" ? (Color?)null : logo == "green" || liked && mark == "logo" ? green : Color.White;
        Action<BoldArt, double, double, double>? sign = small is { } color ? (a, mx, my, q) => BoldDial.SpotifyMark(a, mx, my, q, color) : null;
        bool corner = liked && mark is ("badge" or "dot"); // then the logo goes to the other corner
        return new()
        {
            Kind = BoldModel.Kinds.Media, Color = k, Title = BlockArt.Short(s.Title), Below = Below(c, s), Left = Clock(at), Playing = s.Playing, PictureKey = SongKey(s) + (s.Cover != null) + liked + mark + logo,
            PlayColor = Str(c, "boldPlay") == "green" ? green : null, BelowMark = liked && mark == "check" ? LikedMark : null, BelowColor = liked && mark == "artist" ? green : null,
            Second = s.Shuffle == true ? Glyph.ShuffleOn : Glyph.Shuffle,
            Third = s.Repeat switch { MediaPlaybackAutoRepeatMode.Track => Glyph.RepeatOne, MediaPlaybackAutoRepeatMode.List => Glyph.RepeatOn, _ => Glyph.Repeat },
            Fill = s.Duration > TimeSpan.Zero ? at / s.Duration : 0,
            Picture = (d, x, y, size, r) => d.Framed(BoldArt.Copy(s.Cover?.Picture) ?? BoldArt.Load(s.Artwork, PluginDir), x, y, size, r, k,
                !corner ? sign : mark == "badge" ? LikedMark : (a, mx, my, q) => a.Circle(mx, my, q, green), a => a.Icon(Glyph.Note, x + size * .25, y + size * .25, size * .5),
                size: corner && mark == "dot" ? .6 : 1, top: corner ? sign : null, line: edge),
        };
    }

    private Bitmap? CoverOf(Ctx c, ListItem x) => x.Uri == "liked" ? null : BoldArt.Load(PlaylistCovers.Get(x, () => WithGate(() => RenderAsync(c)), 128), PluginDir);

    private BoldModel BoldLibrary(Ctx c)
    {
        var (list, empty) = ListOf(c); int i = IndexOf(c, list);
        if (list.Count == 0) return new() { Kind = BoldModel.Kinds.Media, Color = BoldColor(c), Title = empty, PictureKey = "none", Picture = BoldDial.Tile(Glyph.Note, BoldColor(c)) };
        var x = list[i]; bool liked = x.Uri == "liked", plays = SpotifyRuns() && _media.State.HasSession && x.Uri == _api.PlayingFrom;
        var k = liked ? BoldArt.Hex("#6A55F0") : BoldColor(c); var cover = CoverOf(c, x);
        return new()
        {
            Kind = BoldModel.Kinds.Media, Color = k, Title = x.Name, Below = plays ? _media.State.Playing ? "Playing" : "Paused" : "Playlist", Left = $"{i + 1} / {list.Count}", Number = i, Fill = (i + 1.0) / list.Count,
            PictureKey = x.Uri + (cover != null), Picture = liked ? BoldDial.Tile(Glyph.Heart, k) : BoldDial.Photo(cover, k),
        };
    }

    private static Glyph DeviceIcon(ListItem d)
    {
        bool Has(params string[] words) => words.Any(w => (d.Name + " " + d.Sub).Contains(w, StringComparison.OrdinalIgnoreCase));
        return d.Sub == Here || Has("computer", "desktop", "laptop", " pc") ? Glyph.Computer : Has("tv", "chromecast", "shield") ? Glyph.Television : Has("phone", "pixel", "galaxy") ? Glyph.Phone : Glyph.Box;
    }

    private BoldModel BoldList(Ctx c)
    {
        var (list, empty) = ListOf(c); int i = IndexOf(c, list); var k = BoldColor(c); bool devices = c.BrowseKind == "devices", queue = c.BrowseKind == "queue";
        if (queue && !c.Picking && list.Count > 1) { list = list.Skip(1).ToList(); i = Math.Max(0, i - 1); } // what plays is on the other dials already
        if (list.Count == 0) return new() { Kind = BoldModel.Kinds.Media, Color = k, Title = empty.Length > 0 ? empty : "Nothing here", PictureKey = "none", Picture = BoldDial.Tile(devices ? Glyph.Box : Glyph.Note, k) };
        // Only what can be seen gets its cover.
        int from = Math.Clamp(i - 2, 0, list.Count), to = Math.Min(list.Count, i + 4);
        var lines = list.Select((x, n) =>
        {
            string below = devices ? DeviceSub(x) : queue && n == 0 && c.Picking ? "Keep playing" : x.Sub;
            if (devices) { var icon = DeviceIcon(x); return new BoldLine(x.Name, "", below, (d, px, py, s) => d.A.Icon(icon, px, py, s)); }
            var cover = n >= from && n < to ? CoverOf(c, x) : null;
            return new BoldLine(NameOf(c, x), "", below, (d, px, py, s) => { if (cover != null) d.A.Image(cover, px, py, s, s, s * .14); else { d.A.Rect(px, py, s, s, s * .14, Color.White, .15); d.A.Icon(x.Uri == "liked" ? Glyph.Heart : Glyph.Note, px + s * .22, py + s * .22, s * .56); } });
        }).ToList();
        return new() { Kind = BoldModel.Kinds.List, Color = k, Dark = true, Lines = lines, At = i, PictureKey = c.BrowseKind + c.BrowseUri };
    }

    /// <summary>The lyrics, drawn by <see cref="LyricsArt"/>, in the box; dials side by side share one.</summary>
    private static BoldModel BoldWords(Ctx c, int at, int dials, string canvas)
    {
        Bitmap? words = null;
        try { words = new Bitmap(new MemoryStream(Convert.FromBase64String(canvas[(canvas.IndexOf(',') + 1)..]))); } catch (Exception e) when (e is FormatException or ArgumentException) { }
        return new() { Kind = BoldModel.Kinds.Free, Color = BoldColor(c), Dark = true, Place = at, Dials = dials, Key = "lyrics", Draw = d => d.A.Image(words, 0, 0, 200, 100) };
    }
}
