using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Windows.Media.Control;

namespace GameVolume;

/// <summary>What an app is playing right now, as the Windows media controls report it.</summary>
public sealed record MediaInfo(
    string Title, string Artist, bool Playing, TimeSpan Position, TimeSpan Duration,
    string? Cover, string? Backdrop, string? BackdropDim, bool CanPrevious, bool CanNext, bool CanSeek)
{
    public bool HasTimeline => Duration > TimeSpan.FromSeconds(1);

    /// <summary>A live stream: its timeline grows with the clock (the part you can rewind into).</summary>
    public bool Live { get; init; }

    /// <summary>
    /// A race stream that plays muted: Chrome does not report it to Windows, so it is read from the browser window
    /// (its title and address). Window is that browser window.
    /// </summary>
    public bool Muted { get; init; }
    public IntPtr Window { get; init; }

    /// <summary>Live: how far behind the live edge you watch.</summary>
    public TimeSpan BehindLive => Live && Duration > Position ? Duration - Position : TimeSpan.Zero;

    /// <summary>The video service this is from (YouTube, Netflix, …), when known.</summary>
    public StreamingService? Service { get; init; }

    /// <summary>The title exactly as the app reported it, before tidying (to find the browser tab that plays it).</summary>
    public string? RawTitle { get; init; }

    /// <summary>The video in the browser this is, when the Chrome extension knows it, and the title of its page.</summary>
    internal BrowserVideo? Video { get; init; }
    public string? PageTitle { get; init; }

    /// <summary>The text its browser tab or window has in its title.</summary>
    public string WindowText => (PageTitle is { Length: > 1 } page ? StreamingServices.WithoutCount(page) : RawTitle ?? Title ?? "").Trim();

    /// <summary>Motorsport: the race weekend's country (ISO code, e.g. "es"), for its flag.</summary>
    public string? Country { get; init; }

    /// <summary>Football: the cover is both clubs' badges (no room for the service's small logo on it).</summary>
    public bool MatchArt { get; init; }

    /// <summary>Football: both clubs with their goals, shown as a small scoreboard (home on top).</summary>
    public (string HomeGoals, string Home, string AwayGoals, string Away)? Scoreboard { get; init; }

    /// <summary>Season and episode number, when the service's title names them (for looking up the episode picture).</summary>
    public int? Season { get; init; }
    public int? Episode { get; init; }

    /// <summary>
    /// A TV guide's programme on now, from the Chrome extension: "channel|HH:MM" (its channel and start). Lets a match
    /// that runs over its slot be found after the guide moved on.
    /// </summary>
    public string? Guide { get; init; }

    /// <summary>The media session's app id ("Chrome.UserData.Profile10"): which browser profile plays it.</summary>
    public string? Source { get; init; }

    /// <summary>The album as reported; the Chrome extension puts the service's name here for TikTok.</summary>
    public string? Album { get; init; }
}

/// <summary>
/// Play/pause and track skipping for one specific app, through the Windows media sessions
/// (the same ones the volume flyout shows). Unlike a media key, this never hits another player.
/// </summary>
public static class MediaControl
{
    private static GlobalSystemMediaTransportControlsSessionManager? _manager;
    private static readonly Dictionary<string, (string Key, string? Cover, string? Backdrop, string? BackdropDim)> Art = new(StringComparer.OrdinalIgnoreCase);

    // Windows media calls can hang (for instance while an app restarts); never let one block the plugin.
    private static Task<T> Wait<T>(Windows.Foundation.IAsyncOperation<T> op) => op.AsTask().WaitAsync(TimeSpan.FromSeconds(3));

    private static async Task<GlobalSystemMediaTransportControlsSession?> FindAsync(string process)
    {
        try { _manager ??= await Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()); }
        catch { _manager = null; throw; }
        var name = process.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
        // Chrome reports "Chrome", Spotify "Spotify.exe", Edge "MSEdge": the process name is part of the id.
        var sessions = _manager.GetSessions();
        var matches = sessions.Where(s => s.SourceAppUserModelId.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0 && sessions.Count > 0)
        {
            // Some installs report an id without the app's name (Chrome: an install hash): match the app's own windows' ids.
            var ids = WindowAppIds(name);
            matches = sessions.Where(s => ids.Contains(s.SourceAppUserModelId)).ToList();
            var seen = string.Join(", ", sessions.Select(s => s.SourceAppUserModelId));
            if (_lastUnmatched.GetValueOrDefault(name) != seen + matches.Count)
            {
                _lastUnmatched[name] = seen + matches.Count;
                SettingsStore.Log($"media: {name} -> sessions [{seen}], window ids [{string.Join(", ", ids)}], matched {matches.Count}");
            }
        }
        if (matches.Count <= 1) return matches.FirstOrDefault();
        // Several (for instance two Chrome profiles): the one that plays, else the one Windows shows, else the first.
        var current = _manager.GetCurrentSession();
        return matches.FirstOrDefault(s => s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            ?? matches.FirstOrDefault(s => current != null && s.SourceAppUserModelId == current.SourceAppUserModelId)
            ?? matches[0];
    }

    private static readonly Dictionary<string, string> _lastUnmatched = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The AppUserModelIDs of the process's visible windows.</summary>
    public static HashSet<string> WindowAppIds(string process)
    {
        var pids = System.Diagnostics.Process.GetProcessesByName(process).Select(p => { using (p) return (uint)p.Id; }).ToHashSet();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (pids.Count == 0) return ids;
        Native.EnumWindows((hwnd, _) =>
        {
            if (Native.IsWindowVisible(hwnd) && Native.GetWindowThreadProcessId(hwnd, out var pid) != 0 && pids.Contains(pid)
                && Native.WindowAppId(hwnd) is { Length: > 0 } id)
                ids.Add(id);
            return true;
        }, IntPtr.Zero);
        return ids;
    }

    private static readonly Dictionary<string, string> AppOfId = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The app whose media Windows shows now (the volume flyout's media card): the one that plays, else the one Windows
    /// shows. Returned as a process name from the given apps (those with audio), or null.
    /// </summary>
    public static async Task<string?> CurrentAppAsync(IReadOnlyCollection<string> apps)
    {
        try
        {
            _manager ??= await Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            var sessions = _manager.GetSessions();
            var current = _manager.GetCurrentSession();
            var ordered = sessions
                .OrderByDescending(s => s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                .ThenByDescending(s => current != null && s.SourceAppUserModelId == current.SourceAppUserModelId);
            foreach (var s in ordered)
                if (AppFor(s.SourceAppUserModelId, apps) is { } app) return app;
        }
        catch (Exception e) { SettingsStore.Log("current media: " + e.Message); _manager = null; }
        return null;
    }

    private static string? AppFor(string id, IReadOnlyCollection<string> apps)
    {
        if (AppOfId.TryGetValue(id, out var known) && apps.Contains(known, StringComparer.OrdinalIgnoreCase)) return known;
        // "Spotify.exe", "Chrome.UserData.Profile10", "MSEdge": the process name is part of the id; the longest match wins.
        var app = apps.Where(a => a.Length >= 3 && id.Contains(a, StringComparison.OrdinalIgnoreCase)).OrderByDescending(a => a.Length).FirstOrDefault()
            ?? apps.FirstOrDefault(a => WindowAppIds(a).Contains(id));
        if (app != null) AppOfId[id] = app;
        return app;
    }

    /// <summary>The title of what Windows controls for this app now.</summary>
    public static async Task<string?> TitleAsync(string process)
    {
        try { return await FindAsync(process) is { } session ? (await Wait(session.TryGetMediaPropertiesAsync())).Title : null; }
        catch (Exception e) { SettingsStore.Log("media title: " + e.Message); return null; }
    }

    /// <summary>Runs the action and returns a short status for the dial, or null when the app plays no media.</summary>
    public static async Task<string?> RunAsync(string process, string action)
    {
        try
        {
            var session = await FindAsync(process);
            if (session == null) return null;
            switch (action)
            {
                case "playpause":
                    bool playing = session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    await Wait(session.TryTogglePlayPauseAsync());
                    return playing ? "Paused" : "Playing";
                case "next":
                    await Wait(session.TrySkipNextAsync());
                    return "Next";
                case "previous":
                    await Wait(session.TrySkipPreviousAsync());
                    return "Previous";
            }
        }
        catch (Exception e) { SettingsStore.Log("media: " + e.Message); }
        return null;
    }

    /// <summary>The app's current media, or null when it has no media session or nothing to show.</summary>
    public static async Task<MediaInfo?> GetAsync(string process)
    {
        try
        {
            var session = await FindAsync(process);
            if (session == null) return null;
            var props = await Wait(session.TryGetMediaPropertiesAsync());
            var title = props.Title?.Trim() ?? "";
            if (title.Length == 0) return null;
            var artist = props.Artist?.Trim() ?? "";
            var album = props.AlbumTitle?.Trim() ?? "";
            string? guide = album.StartsWith("guide:", StringComparison.Ordinal) ? album[6..] : null;
            if (artist.Length == 0 && guide == null) artist = album;

            var key = title + "\u0001" + artist;
            if (!Art.TryGetValue(process, out var art) || art.Key != key)
            {
                var (cover, backdrop, dim) = await LoadArt(props.Thumbnail);
                art = Art[process] = (key, cover, backdrop, dim);
            }

            var playback = session.GetPlaybackInfo();
            bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var t = session.GetTimelineProperties();
            var duration = t.EndTime - t.StartTime;
            var position = t.Position - t.StartTime;
            // A live stream with an endless video (Ziggo GO) reports an end of 49710 days and a position counted from
            // 1970: no timeline at all, so it counts as live (like Prime Video's negative length).
            if (duration > TimeSpan.FromDays(2)) { duration = TimeSpan.FromTicks(-1); position = TimeSpan.Zero; }
            if (playing && t.LastUpdatedTime.Year > 2000) position += DateTimeOffset.Now - t.LastUpdatedTime;
            if (duration > TimeSpan.Zero) position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, duration.Ticks));
            else position = TimeSpan.Zero;

            return new MediaInfo(title, artist, playing, position, duration, art.Cover, art.Backdrop, art.BackdropDim,
                playback.Controls.IsPreviousEnabled, playback.Controls.IsNextEnabled, playback.Controls.IsPlaybackPositionEnabled) { Guide = guide, Source = session.SourceAppUserModelId, Album = album };
        }
        catch (Exception e) { SettingsStore.Log("media info: " + e.Message); return null; }
    }

    /// <summary>Jumps to a position in what the app is playing (the timeline starts at zero).</summary>
    public static async Task SeekAsync(string process, TimeSpan position)
    {
        try
        {
            var session = await FindAsync(process);
            if (session == null) return;
            var start = session.GetTimelineProperties().StartTime;
            await Wait(session.TryChangePlaybackPositionAsync((start + position).Ticks));
        }
        catch (Exception e) { SettingsStore.Log("seek: " + e.Message); }
    }

    private static async Task<(string?, string?, string?)> LoadArt(Windows.Storage.Streams.IRandomAccessStreamReference? thumb)
    {
        if (thumb == null) return (null, null, null);
        try
        {
            using var stream = await Wait(thumb.OpenReadAsync());
            using var net = stream.AsStreamForRead();
            using var src = new Bitmap(net);
            // A site without artwork gets the browser's own icon (transparent corners): that is no picture of the video.
            if (src.GetPixel(0, 0).A < 20 && src.GetPixel(src.Width - 1, src.Height - 1).A < 20) return (null, null, null);
            return RenderArt(src);
        }
        catch (Exception e) { SettingsStore.Log("media art: " + e.Message); return (null, null, null); }
    }

    /// <summary>A picture as the dial's rounded cover, full-screen backdrop and darker backdrop (under the volume).</summary>
    public static (string?, string?, string?) RenderArt(Bitmap src)
    {
        try
        {

            // Cover: a square crop with rounded corners, like the Spotify dial's album art.
            using var square = ArtworkService.Cover(src, 80, 80);
            using var cover = new Bitmap(80, 80, PixelFormat.Format32bppArgb);
            using (var g = ArtworkService.HighQuality(cover))
            {
                using var path = Rounded(new Rectangle(0, 0, 80, 80), 8);
                g.SetClip(path);
                g.DrawImage(square, 0, 0, 80, 80);
            }

            // Backdrop: the full picture over the whole screen, darkened so white text stays readable.
            // While turning the volume, an even darker version keeps the volume bar calm over any picture.
            var coverUrl = ArtworkService.DataUrl(cover);
            using (var key = ArtworkService.Cover(src, 144, 144)) RememberKeyArt(coverUrl, ArtworkService.DataUrl(key));
            return (coverUrl, Backdrop(src, 150), Backdrop(src, 215));
        }
        catch (Exception e) { SettingsStore.Log("media art: " + e.Message); return (null, null, null); }
    }

    /// <summary>A flag: whole on a dark tile as the cover (never cropped), across the screen for the Picture style.</summary>
    public static (string?, string?, string?) RenderFlag(Bitmap src)
    {
        try
        {
            using var cover = new Bitmap(80, 80, PixelFormat.Format32bppArgb);
            using (var g = ArtworkService.HighQuality(cover))
            {
                using var tile = Rounded(new Rectangle(0, 0, 80, 80), 8);
                using var dark = new SolidBrush(Color.FromArgb(26, 26, 26));
                g.FillPath(dark, tile);
                double scale = Math.Min(68.0 / src.Width, 68.0 / src.Height);
                int w = (int)Math.Round(src.Width * scale), h = (int)Math.Round(src.Height * scale);
                var box = new Rectangle((80 - w) / 2, (80 - h) / 2, w, h);
                using var flag = Rounded(box, 4);
                g.SetClip(flag);
                g.DrawImage(src, box);
            }
            var coverUrl = ArtworkService.DataUrl(cover);
            // On a key: the whole flag across the top part, on black.
            using (var key = new Bitmap(144, 144, PixelFormat.Format32bppArgb))
            {
                using (var g = ArtworkService.HighQuality(key))
                {
                    g.Clear(Color.Black);
                    double scale = Math.Min(144.0 / src.Width, 96.0 / src.Height);
                    int w = (int)Math.Round(src.Width * scale), h = (int)Math.Round(src.Height * scale);
                    g.DrawImage(src, (144 - w) / 2, 0, w, h);
                }
                RememberKeyArt(coverUrl, ArtworkService.DataUrl(key));
            }
            return (coverUrl, Backdrop(src, 150), Backdrop(src, 215));
        }
        catch (Exception e) { SettingsStore.Log("flag: " + e.Message); return (null, null, null); }
    }

    /// <summary>
    /// A football match: both clubs' badges side by side, home left. As the cover on a dark tile, on a key across its
    /// top part (where a flag goes), and as the backdrop large on either side of the screen.
    /// </summary>
    public static (string?, string?, string?) RenderMatch(Bitmap home, Bitmap away)
    {
        try
        {
            using var cover = new Bitmap(80, 80, PixelFormat.Format32bppArgb);
            using (var g = ArtworkService.HighQuality(cover))
            {
                // Only the two badges, no tile: home top left, away bottom right (as in the scoreboard beside it).
                Fit(g, home, new Rectangle(0, 0, 44, 44));
                Fit(g, away, new Rectangle(36, 36, 44, 44));
            }
            var coverUrl = ArtworkService.DataUrl(cover);
            using (var key = new Bitmap(144, 144, PixelFormat.Format32bppArgb))
            {
                using (var g = ArtworkService.HighQuality(key))
                {
                    g.Clear(Color.Black);
                    Fit(g, home, new Rectangle(4, 10, 62, 76));
                    Fit(g, away, new Rectangle(78, 10, 62, 76));
                }
                RememberKeyArt(coverUrl, ArtworkService.DataUrl(key));
            }
            using var wide = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
            using (var g = ArtworkService.HighQuality(wide))
            {
                g.Clear(Color.FromArgb(20, 20, 20));
                Fit(g, home, new Rectangle(30, 20, 140, 160));
                Fit(g, away, new Rectangle(230, 20, 140, 160));
            }
            return (coverUrl, Backdrop(wide, 150), Backdrop(wide, 215));
        }
        catch (Exception e) { SettingsStore.Log("match art: " + e.Message); return (null, null, null); }
    }

    // The whole picture, as large as fits in the box, centred.
    private static void Fit(Graphics g, Bitmap src, Rectangle box)
    {
        double scale = Math.Min((double)box.Width / src.Width, (double)box.Height / src.Height);
        int w = (int)Math.Round(src.Width * scale), h = (int)Math.Round(src.Height * scale);
        g.DrawImage(src, box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
    }

    // The same picture at key size (144 x 144), found by its dial cover, for the App Key.
    private static readonly Dictionary<string, string> KeyArt = new();

    private static void RememberKeyArt(string cover, string key)
    {
        lock (KeyArt)
        {
            if (KeyArt.Count > 60) KeyArt.Clear();
            KeyArt[cover] = key;
        }
    }

    /// <summary>The key-size picture for a dial cover, or null.</summary>
    public static string? KeyArtFor(string? cover)
    {
        if (cover == null) return null;
        lock (KeyArt) return KeyArt.GetValueOrDefault(cover);
    }

    private static string Backdrop(Bitmap src, int shadeAlpha)
    {
        using var wide = ArtworkService.Cover(src, 200, 100);
        using (var g = ArtworkService.HighQuality(wide))
        {
            using var shade = new SolidBrush(Color.FromArgb(shadeAlpha, 0, 0, 0));
            g.FillRectangle(shade, 0, 0, 200, 100);
        }
        return ArtworkService.DataUrl(wide);
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
