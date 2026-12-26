namespace CameraControl;

/// <summary>
/// Moves the camera on a thread of its own. Only the newest wish counts, so turning a dial never queues up.
/// Changing the mode takes the camera up to two seconds and points it straight ahead, so a direction is
/// checked afterwards and given again until it is really there.
/// </summary>
internal sealed class Camera
{
    /// <summary>What to change; null leaves it as it is.</summary>
    private sealed record Wish(int? Mode = null, double? Pan = null, double? Tilt = null, int? Zoom = null);

    // Lower than this and the camera falls asleep (Device.Asleep), with no way to wake it from here.
    public const double PanMax = 145, TiltMin = -65, TiltMax = 100;
    public const int ZoomMin = 100, ZoomMax = 400;

    private readonly object _lock = new();
    private readonly AutoResetEvent _wake = new(false);
    private Wish? _wish;
    private Pose _pose;
    private Pose? _before; // where it was before it looked away
    private string? _last; // the setup we went to, until something else moves the camera
    private bool _away;
    private DateTime _aimed; // the camera tells its old direction for a moment after a new one
    private DateTime _switched; // when the mode last changed

    public bool Connected { get; private set; }
    /// <summary>The lens is down in the camera's own privacy mode: only a hand can lift it.</summary>
    public bool Asleep { get; private set; }
    public string? Serial { get; private set; }
    /// <summary>False while no key or dial is in sight: the camera is left alone then.</summary>
    public bool Watched { get => _watched; set { if (_watched == value) return; _watched = value; _wake.Set(); } }
    private volatile bool _watched;
    public event Action? Changed;

    public Camera() => new Thread(Work) { IsBackground = true, Name = "camera" }.Start();

    /// <summary>Where the camera is, or will be in a moment.</summary>
    public Pose Pose { get { lock (_lock) return Coming(); } }
    public bool Tracking => Pose.Mode == Device.Tracking;
    public bool Away { get { lock (_lock) return _away; } }

    private Pose Coming() => _wish is { } w ? new(w.Pan ?? _pose.Pan, w.Tilt ?? _pose.Tilt, w.Zoom ?? _pose.Zoom, w.Mode ?? _pose.Mode) : _pose;

    public Setup? Active(List<Setup> setups)
    {
        lock (_lock)
        {
            if (_away || !Connected) return null;
            var p = Coming();
            if (_last != null && setups.FirstOrDefault(s => s.Id == _last) is { } last && last.Pose.Mode == p.Mode) return last;
            // Chosen in Link Controller, or before the plugin started. While tracking the direction says nothing.
            if (p.Mode == Device.Tracking) return setups.Where(s => s.Pose.Mode == Device.Tracking).ToList() is [var only] ? only : null;
            return setups.FirstOrDefault(s => s.Pose.Mode == p.Mode && Near(s.Pose, p) && Math.Abs(s.Pose.Zoom - p.Zoom) <= 5);
        }
    }

    private static bool Near(Pose a, Pose b) => Math.Abs(a.Pan - b.Pan) < 1 && Math.Abs(a.Tilt - b.Tilt) < 1;

    public void Go(Setup s)
    {
        lock (_lock) { (_last, _away) = (s.Id, false); Want(new(s.Pose.Mode, s.Pose.Pan, s.Pose.Tilt, s.Pose.Zoom)); }
    }

    /// <summary>Turns the camera a little; AI tracking would turn it back, so that goes off.</summary>
    public void Nudge(double pan, double tilt)
    {
        lock (_lock)
        {
            if (!Connected) return;
            var p = Coming();
            (_last, _away) = (null, false);
            Want(new(p.Mode == Device.Tracking ? Device.Normal : _wish?.Mode, Math.Clamp(p.Pan + pan, -PanMax, PanMax), Math.Clamp(p.Tilt + tilt, TiltMin, TiltMax), _wish?.Zoom));
        }
    }

    public void NudgeZoom(int by)
    {
        lock (_lock)
        {
            if (!Connected) return;
            _last = null;
            Want((_wish ?? new()) with { Zoom = Math.Clamp(Coming().Zoom + by, ZoomMin, ZoomMax) });
        }
    }

    public void Center()
    {
        lock (_lock) { (_last, _away) = (null, false); Want(new(Device.Normal, 0, 0, ZoomMin)); }
    }

    public void ToggleTracking()
    {
        lock (_lock)
        {
            if (!Connected) return;
            var p = Coming();
            _last = null;
            // Off: keep looking where it looks now. On after looking away: up again first, or it sees nobody.
            if (p.Mode == Device.Tracking) Want(new(Device.Normal, p.Pan, p.Tilt, p.Zoom));
            else if (_away && _before is { } b) Want(new(Device.Tracking, b.Pan, b.Tilt, b.Zoom));
            else Want(new(Device.Tracking));
            _away = false;
        }
    }

    /// <summary>Turned all the way to the side, or back to what it did before.</summary>
    public void ToggleAway(List<Setup> setups)
    {
        lock (_lock)
        {
            if (!Connected) return;
            var p = Coming();
            if (!_away)
            {
                (_before, _away) = (p, true);
                Want(new(Device.Normal, PanMax, 0, p.Zoom));
                return;
            }
            var back = _before ?? setups.FirstOrDefault(s => s.Default)?.Pose ?? new Pose(0, 0, ZoomMin, Device.Normal);
            (_before, _away) = (null, false);
            Want(new(back.Mode, back.Pan, back.Tilt, back.Zoom));
        }
    }

    private void Want(Wish w) { _wish = w; _wake.Set(); }

    private void Work()
    {
        Device? device = null;
        string? error = null;
        while (true)
        {
            _wake.WaitOne(Watched ? 1500 : 5000);
            Wish? wish;
            lock (_lock) wish = _wish;
            if (wish == null && !Watched) { device?.Dispose(); device = null; continue; }
            Pose old; bool was = Connected;
            lock (_lock) old = _pose;
            try
            {
                if (device == null)
                {
                    device = Device.Open();
                    if (device != null) Serial = device.Serial();
                }
                if (device == null) { Connected = false; lock (_lock) _wish = null; }
                else
                {
                    bool slept = Asleep;
                    Asleep = device.Asleep();
                    if (Asleep != slept) { was = !Connected; Log.Write(Asleep ? "asleep, lens down" : "awake"); }
                    if (wish != null && !Asleep) Do(device, wish);
                    var p = device.Read();
                    if (wish != null && !Asleep && p.Mode != Device.Tracking && DateTime.UtcNow - _aimed < TimeSpan.FromSeconds(1))
                        p = p with { Pan = wish.Pan ?? old.Pan, Tilt = wish.Tilt ?? old.Tilt };
                    lock (_lock)
                    {
                        if (p.Mode != Device.Changing) _pose = p;
                        if (ReferenceEquals(_wish, wish)) _wish = null;
                        // Moved by something else, such as Link Controller.
                        if (_wish == null)
                        {
                            _away = p.Mode == Device.Normal && p.Pan > PanMax - 5;
                            if (_last != null && wish == null && p.Mode != Device.Tracking && !Near(p, old)) _last = null;
                        }
                    }
                    Connected = true;
                }
                error = null;
            }
            catch (Exception e)
            {
                if (error != e.Message) Log.Write(error = e.Message);
                device?.Dispose(); device = null;
                Connected = false;
                lock (_lock) if (ReferenceEquals(_wish, wish)) _wish = null;
            }
            bool changed; lock (_lock) changed = was != Connected || old != _pose || wish != null;
            if (changed) Changed?.Invoke();
        }
    }

    private bool Newer(Wish w) { lock (_lock) return !ReferenceEquals(_wish, w); }

    private void Do(Device d, Wish w)
    {
        var now = d.Read();
        bool aim = w.Pan != null || w.Tilt != null;
        int mode = w.Mode ?? (now.Mode == Device.Changing ? Device.Normal : now.Mode);
        // Tracking decides itself where to look: point it at the right spot first, then switch it on.
        if (mode == Device.Tracking && now.Mode != Device.Tracking)
        {
            if (aim)
            {
                if (now.Mode != Device.Normal && !Switch(d, w, Device.Normal)) return;
                if (!Point(d, w)) return;
            }
            if (!Switch(d, w, Device.Tracking)) return;
        }
        else
        {
            if (now.Mode != mode && !Switch(d, w, mode)) return;
            if (aim && mode != Device.Tracking && !Point(d, w)) return;
            if (now.Mode != mode && mode is not (Device.Normal or Device.Tracking) && !Keep(d, w, mode)) return;
        }
        if (w.Zoom is { } zoom && d.Read().Zoom != zoom) d.Zoom(zoom);
    }

    /// <summary>False when a newer wish came in.</summary>
    private bool Switch(Device d, Wish w, int mode)
    {
        d.SetMode(mode);
        _switched = DateTime.UtcNow;
        for (int i = 0; i < 40; i++)
        {
            Thread.Sleep(100);
            if (Newer(w)) return false;
            if (d.Read().Mode != mode) continue;
            return true;
        }
        Log.Write($"mode {mode} did not take");
        return true;
    }

    /// <summary>
    /// While Link Controller runs it sometimes answers DeskView by pressing its own DeskView button a second later,
    /// which switches it off again. So watch it for a while, and switch it on again when that happens.
    /// </summary>
    private bool Keep(Device d, Wish w, int mode)
    {
        int again = 0;
        for (var until = _switched.AddSeconds(4); DateTime.UtcNow < until;)
        {
            Thread.Sleep(150);
            if (Newer(w)) return false;
            if (d.Read().Mode == mode || again == 4) continue;
            again++;
            if (!Switch(d, w, mode) || !Point(d, w)) return false;
            until = _switched.AddSeconds(4);
        }
        if (again > 0) Log.Write($"mode {mode}: switched on again {again}x");
        return true;
    }

    private bool Point(Device d, Wish w)
    {
        var start = d.Read();
        var to = start with { Pan = w.Pan ?? start.Pan, Tilt = w.Tilt ?? start.Tilt };
        d.Aim(to.Pan, to.Tilt);
        _aimed = DateTime.UtcNow;
        if (DateTime.UtcNow - _switched > TimeSpan.FromSeconds(4)) return true;
        // After a change of mode the camera first turns straight ahead, sometimes a second later.
        int again = start.Mode == Device.Normal ? 3 : 8;
        for (int i = 0, there = 0; i < 25 && there < 8; i++)
        {
            Thread.Sleep(150);
            if (Newer(w)) return false;
            if (Near(d.Read(), to)) there++;
            else if (start.Mode != Device.Normal && d.Read().Mode != start.Mode) return true; // Keep takes it from here
            else { there = 0; if (i % again == again - 1) d.Aim(to.Pan, to.Tilt); }
        }
        return true;
    }
}
