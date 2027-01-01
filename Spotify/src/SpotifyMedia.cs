using GameVolume;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using NAudio.CoreAudioApi;
using Windows.Media;
using Windows.Media.Control;

namespace StanSpotify;

internal sealed record MediaState(
    bool HasSession, bool Playing, string Title, string Artist, string? Artwork,
    TimeSpan Position, TimeSpan Duration, bool? Shuffle, MediaPlaybackAutoRepeatMode? Repeat, bool CanSeek,
    string? Backdrop = null, string? BackdropDim = null, string? KeyCover = null, DateTime At = default, CoverArt? Cover = null)
{
    /// <summary>Where the song is this moment (the state itself is read twice a second).</summary>
    public TimeSpan Now => NowAt(DateTime.UtcNow);

    public TimeSpan NowAt(DateTime moment)
    {
        var p = Playing && At != default ? Position + (moment - At) : Position;
        return Duration > TimeSpan.Zero && p > Duration ? Duration : p;
    }

    public static readonly MediaState Empty = new(false, false, "", "", null, TimeSpan.Zero, TimeSpan.Zero, null, null, false);
}

/// <summary>Spotify's now-playing info and transport controls through the Windows media controls.</summary>
internal sealed partial class SpotifyMedia
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string _trackKey = "";
    private string? _artwork, _backdrop, _backdropDim, _keyCover;
    private string _title = "", _artist = "";
    private CoverArt? _cover;
    private int _coverTries;
    private DateTime _coverAt;

    public MediaState State { get; private set; } = MediaState.Empty;

    // What a press just asked for. Shown at once; Spotify needs a moment before Windows reports it.
    private static readonly TimeSpan Believe = TimeSpan.FromSeconds(1.5);
    private DateTime _wantedUntil;
    private bool? _wantPlaying, _wantShuffle;
    private MediaPlaybackAutoRepeatMode? _wantRepeat;

    private void Want(bool? playing = null, bool? shuffle = null, MediaPlaybackAutoRepeatMode? repeat = null)
    {
        (_wantPlaying, _wantShuffle, _wantRepeat, _wantedUntil) = (playing ?? _wantPlaying, shuffle ?? _wantShuffle, repeat ?? _wantRepeat, DateTime.UtcNow + Believe);
        State = Wanted(State with { Position = State.Now, At = DateTime.UtcNow });
    }

    private MediaState Wanted(MediaState s)
    {
        if (DateTime.UtcNow > _wantedUntil) (_wantPlaying, _wantShuffle, _wantRepeat) = (null, null, null);
        if (_wantPlaying == s.Playing) _wantPlaying = null;
        if (_wantShuffle == s.Shuffle) _wantShuffle = null;
        if (_wantRepeat == s.Repeat) _wantRepeat = null;
        return s with { Playing = _wantPlaying ?? s.Playing, Shuffle = _wantShuffle ?? s.Shuffle, Repeat = _wantRepeat ?? s.Repeat };
    }

    /// <summary>A sharper cover than the one Windows gives, for the song that plays. False when another song plays by now.</summary>
    public bool Sharpen(string title, string artist, byte[] picture)
    {
        if (title != _title || artist != _artist) return false;
        try
        {
            using var ms = new MemoryStream(picture);
            using var src = new Bitmap(ms);
            if (_cover != null && Math.Min(src.Width, src.Height) <= _cover.Picture.Width) return false;
            _cover = new CoverArt(_trackKey, Whole(src, Middle(src)));
            State = State with { Cover = _cover };
            return true;
        }
        catch (Exception e) { Log.Write("sharper cover: " + e.Message); return false; }
    }

    private static Rectangle Middle(Bitmap src)
    {
        int side = Math.Min(src.Width, src.Height);
        return new Rectangle((src.Width - side) / 2, (src.Height - side) / 2, side, side);
    }

    private static Bitmap Whole(Bitmap src, Rectangle crop)
    {
        var bmp = new Bitmap(crop.Width, crop.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.DrawImage(src, new Rectangle(0, 0, crop.Width, crop.Height), crop, GraphicsUnit.Pixel);
        return bmp;
    }

    /// <summary>Windows media calls can hang (e.g. while Spotify restarts); never let one block the plugin.</summary>
    private static Task<T> Wait<T>(Windows.Foundation.IAsyncOperation<T> op) =>
        op.AsTask().WaitAsync(TimeSpan.FromSeconds(3));

#if !TEST // tests/FakeSpotify.cs plays instead
    public static bool IsRunning => Process.GetProcessesByName("Spotify").Length > 0;
#endif

    public static void Launch(WindowPlacement.Spot? spot = null)
    {
        if (!IsRunning) BoldDial.Opens("Spotify");
#if TEST
        Log.Write($"launch on '{spot?.MonitorName}'");
        return;
#pragma warning disable CS0162
#endif
        try { Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true }); }
        catch (Exception e) { Log.Write("launch: " + e.Message); return; }
        if (spot != null) WindowPlacement.AfterLaunch(SpotifyWindow.Find, spot);
    }

    private static bool IsSpotify(GlobalSystemMediaTransportControlsSession s) =>
        s.SourceAppUserModelId.Contains("spotify", StringComparison.OrdinalIgnoreCase);

#if !TEST
    public async Task RefreshAsync()
    {
        try
        {
            _manager ??= await Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            _session = _manager.GetSessions().FirstOrDefault(IsSpotify);
            if (_session == null || !IsRunning) { State = MediaState.Empty; return; }

            var playback = _session.GetPlaybackInfo();
            var timeline = _session.GetTimelineProperties();
            var props = await Wait(_session.TryGetMediaPropertiesAsync());
            var key = $"{props.Title}\u0001{props.Artist}";
            if (key != _trackKey)
            {
                _trackKey = key;
                _title = props.Title ?? "";
                _artist = props.Artist ?? "";
                (_artwork, _backdrop, _backdropDim, _keyCover, _cover) = await LoadArtwork(props.Thumbnail, key);
                (_coverTries, _coverAt) = (0, DateTime.UtcNow);
            }
            else if (_keyCover == null && _cover == null && _coverTries < 5 && DateTime.UtcNow - _coverAt > TimeSpan.FromSeconds(1))
            {
                // Windows can name a new song before it has its cover.
                (_coverTries, _coverAt) = (_coverTries + 1, DateTime.UtcNow);
                (_artwork, _backdrop, _backdropDim, _keyCover, _cover) = await LoadArtwork(props.Thumbnail, key);
            }

            bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var duration = timeline.EndTime - timeline.StartTime;
            var position = timeline.Position;
            if (playing && timeline.LastUpdatedTime.Year > 2000)
                position += DateTimeOffset.Now - timeline.LastUpdatedTime;
            if (duration > TimeSpan.Zero) position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, duration.Ticks));

            State = Wanted(new MediaState(true, playing, _title, _artist, _artwork, position, duration,
                playback.IsShuffleActive, playback.AutoRepeatMode, playback.Controls.IsPlaybackPositionEnabled,
                _backdrop, _backdropDim, _keyCover, DateTime.UtcNow, _cover));
        }
        catch (Exception e)
        {
            Log.Write("media: " + e.Message);
            if (e is TimeoutException) _manager = null; // start over with a fresh connection
            _session = null;
            State = MediaState.Empty;
        }
    }

#endif

    private static async Task<(string?, string?, string?, string?, CoverArt?)> LoadArtwork(Windows.Storage.Streams.IRandomAccessStreamReference? thumb, string song)
    {
        if (thumb == null) return (null, null, null, null, null);
        try
        {
            using var stream = await Wait(thumb.OpenReadAsync());
            using var net = stream.AsStreamForRead();
            using var src = new Bitmap(net);
            // Spotify's Windows thumbnail carries a branded strip; crop to the square cover in the middle.
            var crop = Middle(src);
            using var bmp = new Bitmap(80, 80, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                using var path = Rounded(new Rectangle(0, 0, 80, 80), 8);
                g.SetClip(path);
                g.DrawImage(src, new Rectangle(0, 0, 80, 80), crop, GraphicsUnit.Pixel);
            }
            // The Picture style: the cover over the whole screen, darkened so white text stays readable,
            // and an even darker version while the volume shows.
            return (DataUrl(bmp), Backdrop(src, crop, 150), Backdrop(src, crop, 215), Square(src, crop), new CoverArt(song, Whole(src, crop)));
        }
        catch (Exception e) { Log.Write("artwork: " + e.Message); return (null, null, null, null, null); }
    }

    /// <summary>A picture (playlist cover) as a square with rounded corners, size × size, as a data URL.</summary>
    public static string? Cover(Stream stream, int size)
    {
        try
        {
            using var src = new Bitmap(stream);
            int side = Math.Min(src.Width, src.Height);
            var crop = new Rectangle((src.Width - side) / 2, (src.Height - side) / 2, side, side);
            using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                using var path = Rounded(new Rectangle(0, 0, size, size), Math.Max(4, size / 10));
                g.SetClip(path);
                g.DrawImage(src, new Rectangle(0, 0, size, size), crop, GraphicsUnit.Pixel);
            }
            return DataUrl(bmp);
        }
        catch (Exception e) { Log.Write("cover: " + e.Message); return null; }
    }

    internal static string DataUrl(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>The whole cover for a key.</summary>
    private static string Square(Bitmap src, Rectangle crop)
    {
        using var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, 144, 144), crop, GraphicsUnit.Pixel);
        }
        return DataUrl(bmp);
    }

    private static string Backdrop(Bitmap src, Rectangle square, int shadeAlpha)
    {
        // A square cover on a wide screen: use its middle band, scaled to fill 200x100.
        var band = new Rectangle(square.X, square.Y + square.Height / 4, square.Width, square.Height / 2);
        using var bmp = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, 200, 100), band, GraphicsUnit.Pixel);
            using var shade = new SolidBrush(Color.FromArgb(shadeAlpha, 0, 0, 0));
            g.FillRectangle(shade, 0, 0, 200, 100);
        }
        return DataUrl(bmp);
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

    public async Task<bool> WaitForSessionAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            await RefreshAsync();
            if (State.HasSession) return true;
            await Task.Delay(500);
        }
        return false;
    }

#if !TEST
    public async Task PlayPause() { if (_session != null && await Wait(_session.TryTogglePlayPauseAsync())) Want(playing: !State.Playing); }
    public async Task Play() { if (_session != null && await Wait(_session.TryPlayAsync())) Want(playing: true); }
    public async Task Pause() { if (_session != null && await Wait(_session.TryPauseAsync())) Want(playing: false); }
    public async Task Next() { if (_session != null) await Wait(_session.TrySkipNextAsync()); }
    public async Task Previous() { if (_session != null) await Wait(_session.TrySkipPreviousAsync()); }

    /// <summary>Jumps to a position in the current track (the timeline starts at zero).</summary>
    public async Task Seek(TimeSpan position)
    {
        if (_session == null) return;
        var start = _session.GetTimelineProperties().StartTime;
        await Wait(_session.TryChangePlaybackPositionAsync((start + position).Ticks));
    }

    public async Task ToggleShuffle()
    {
        if (_session == null) return;
        var on = _session.GetPlaybackInfo().IsShuffleActive ?? false;
        if (await Wait(_session.TryChangeShuffleActiveAsync(!on))) Want(shuffle: !on);
    }

    public async Task CycleRepeat()
    {
        if (_session == null) return;
        var next = _session.GetPlaybackInfo().AutoRepeatMode switch
        {
            MediaPlaybackAutoRepeatMode.None => MediaPlaybackAutoRepeatMode.List,
            MediaPlaybackAutoRepeatMode.List => MediaPlaybackAutoRepeatMode.Track,
            _ => MediaPlaybackAutoRepeatMode.None,
        };
        if (await Wait(_session.TryChangeAutoRepeatModeAsync(next))) Want(repeat: next);
    }
#endif
}

/// <summary>Spotify's own volume in the Windows mixer, on every active output device.</summary>
internal static class SpotifyAudio
{
    private static readonly MMDeviceEnumerator Enumerator = new();
    private static List<(MMDevice Device, AudioSessionControl Control)> _sessions = new();
    private static readonly List<MMDevice> Devices = new();
    private static DateTime _loaded = DateTime.MinValue;

    private static List<(MMDevice Device, AudioSessionControl Control)> Sessions()
    {
        if (DateTime.UtcNow - _loaded < TimeSpan.FromSeconds(3) && _sessions.Count > 0) return _sessions;
        foreach (var (_, c) in _sessions) try { c.Dispose(); } catch { }
        foreach (var d in Devices) try { d.Dispose(); } catch { }
        Devices.Clear();
        var list = new List<(MMDevice, AudioSessionControl)>();
        var pids = Process.GetProcessesByName("Spotify").Select(p => { using (p) return (uint)p.Id; }).ToHashSet();
        if (pids.Count > 0)
        {
            foreach (var device in Enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                Devices.Add(device); // every enumerated device is disposed on the next refresh
                try
                {
                    var mgr = device.AudioSessionManager;
                    mgr.RefreshSessions();
                    for (int i = 0; i < mgr.Sessions.Count; i++)
                    {
                        var c = mgr.Sessions[i];
                        if (pids.Contains(c.GetProcessID)) list.Add((device, c));
                        else c.Dispose();
                    }
                }
                catch (Exception e) { Log.Write("audio: " + e.Message); }
            }
        }
        _sessions = list;
        _loaded = DateTime.UtcNow;
        return list;
    }

    /// <summary>0–100, or null when Spotify has no audio session yet.</summary>
    public static int? Volume()
    {
        float? max = null;
        foreach (var (_, c) in Sessions())
            try { var v = c.SimpleAudioVolume.Volume; if (max == null || v > max) max = v; } catch { }
        return max == null ? null : (int)Math.Round(max.Value * 100);
    }

    public static bool Muted()
    {
        var list = Sessions();
        if (list.Count == 0) return false;
        foreach (var (_, c) in list) try { if (!c.SimpleAudioVolume.Mute) return false; } catch { }
        return true;
    }

    public static int? Change(int delta)
    {
        var current = Volume();
        if (current == null) return null;
        var value = Math.Clamp(current.Value + delta, 0, 100);
        foreach (var (_, c) in Sessions())
            try { c.SimpleAudioVolume.Volume = value / 100f; if (delta > 0) c.SimpleAudioVolume.Mute = false; } catch { }
        return value;
    }

    /// <summary>Sets every Spotify audio session to this volume (0–100) without touching mute.</summary>
    public static void Set(int percent)
    {
        var value = Math.Clamp(percent, 0, 100) / 100f;
        foreach (var (_, c) in Sessions()) try { c.SimpleAudioVolume.Volume = value; } catch { }
    }

    public static void ToggleMute()
    {
        var mute = !Muted();
        foreach (var (_, c) in Sessions()) try { c.SimpleAudioVolume.Mute = mute; } catch { }
    }
}

/// <summary>Shows or hides the Spotify window, like clicking it in the taskbar.</summary>
internal static class SpotifyWindow
{
    private static IntPtr _lastForeground;
    private static bool _lastWasSpotify;

    /// <summary>Whether a Spotify window is in front (where a heart can be set by hand). Looked up only when the window in front changed.</summary>
    public static bool IsForeground()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == _lastForeground) return _lastWasSpotify;
        _lastForeground = hwnd;
        _lastWasSpotify = false;
        if (hwnd == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        try { using var p = Process.GetProcessById((int)pid); _lastWasSpotify = p.ProcessName.Equals("Spotify", StringComparison.OrdinalIgnoreCase); }
        catch { }
        return _lastWasSpotify;
    }

    public static IntPtr Find()
    {
        IntPtr best = IntPtr.Zero;
        long bestArea = -1;
        var pids = Process.GetProcessesByName("Spotify").Select(p => { using (p) return (uint)p.Id; }).ToHashSet();
        if (pids.Count == 0) return IntPtr.Zero;
        Native.EnumWindows((hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pids.Contains(pid) && Native.IsWindowVisible(hwnd) && Native.GetWindow(hwnd, 4) == IntPtr.Zero
                && !Native.IsCloaked(hwnd) && Native.WindowTitle(hwnd).Length > 0)
            {
                var area = Native.IsIconic(hwnd) ? 0 : Native.WindowArea(hwnd);
                if (area > bestArea) { bestArea = area; best = hwnd; }
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>
    /// Sends one of Spotify's keyboard shortcuts: brings Spotify to the front for a moment, presses the keys and
    /// gives the focus back to the window that had it (Spotify goes back to the taskbar if it was minimized).
    /// </summary>
    public static bool SendShortcut(byte key, bool alt = false, bool shift = false, bool ctrl = false)
    {
        var hwnd = Find();
        if (hwnd == IntPtr.Zero) return false;
        var previous = Native.GetForegroundWindow();
        bool wasMinimized = Native.IsIconic(hwnd);
        if (previous != hwnd || wasMinimized)
        {
            if (wasMinimized) Native.ShowWindowAsync(hwnd, 9);
            Focus(hwnd);
            for (int i = 0; i < 20 && Native.GetForegroundWindow() != hwnd; i++) Thread.Sleep(15);
            if (Native.GetForegroundWindow() != hwnd) { if (wasMinimized) Native.ShowWindowAsync(hwnd, 7); return false; }
            Thread.Sleep(120); // Spotify needs a moment after getting the focus before it takes keys
        }
        var mods = new List<byte>();
        if (ctrl) mods.Add(0x11);
        if (alt) mods.Add(0x12);
        if (shift) mods.Add(0x10);
        foreach (var m in mods) Native.keybd_event(m, 0, 0, UIntPtr.Zero);
        Native.keybd_event(key, 0, 0, UIntPtr.Zero);
        Native.keybd_event(key, 0, 2, UIntPtr.Zero);
        for (int i = mods.Count - 1; i >= 0; i--) Native.keybd_event(mods[i], 0, 2, UIntPtr.Zero);
        if (previous != hwnd || wasMinimized)
        {
            Thread.Sleep(80);
            if (wasMinimized) Native.ShowWindowAsync(hwnd, 7);  // back to the taskbar, without taking the focus
            if (previous != IntPtr.Zero && previous != hwnd) Focus(previous);
        }
        return true;
    }

    private static void Focus(IntPtr hwnd)
    {
        var fg = Native.GetForegroundWindow();
        uint fgThread = Native.GetWindowThreadProcessId(fg, out _);
        uint me = Native.GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != me && Native.AttachThreadInput(me, fgThread, true);
        Native.BringWindowToTop(hwnd);
        Native.SetForegroundWindow(hwnd);
        if (attached) Native.AttachThreadInput(me, fgThread, false);
        if (Native.GetForegroundWindow() != hwnd)
        {
            Native.keybd_event(0x12, 0, 0, UIntPtr.Zero);
            Native.keybd_event(0x12, 0, 2, UIntPtr.Zero);
            Native.SetForegroundWindow(hwnd);
        }
    }

    public static void Toggle(WindowPlacement.Spot spot)
    {
        var hwnd = Find();
        if (hwnd == IntPtr.Zero) { SpotifyMedia.Launch(spot); return; } // closed to the tray: Spotify reopens its window
        if (Native.GetForegroundWindow() == hwnd && !Native.IsIconic(hwnd)) { Native.ShowWindowAsync(hwnd, 6); return; }
        if (Native.IsIconic(hwnd)) Native.ShowWindowAsync(hwnd, 9);
        var fg = Native.GetForegroundWindow();
        uint fgThread = Native.GetWindowThreadProcessId(fg, out _);
        uint me = Native.GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != me && Native.AttachThreadInput(me, fgThread, true);
        Native.BringWindowToTop(hwnd);
        Native.SetForegroundWindow(hwnd);
        if (attached) Native.AttachThreadInput(me, fgThread, false);
        if (Native.GetForegroundWindow() != hwnd)
        {
            Native.keybd_event(0x12, 0, 0, UIntPtr.Zero);
            Native.keybd_event(0x12, 0, 2, UIntPtr.Zero);
            Native.SetForegroundWindow(hwnd);
        }
        WindowPlacement.AfterShow(hwnd, spot);
    }

    /// <summary>A share link like https://open.spotify.com/playlist/&lt;id&gt;?si=... or a spotify: URI, as a spotify: URI.</summary>
    public static string? ToUri(string link)
    {
        link = link.Trim();
        if (link.StartsWith("spotify:", StringComparison.OrdinalIgnoreCase)) return link;
        var m = System.Text.RegularExpressions.Regex.Match(link, @"open\.spotify\.com/(?:intl-[a-z-]+/)?([a-z]+)/([A-Za-z0-9]+)");
        return m.Success ? $"spotify:{m.Groups[1].Value}:{m.Groups[2].Value}" : null;
    }

    public static void Open(string link)
    {
        if (ToUri(link) is not { } uri) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write("open: " + e.Message); }
    }
}
