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
    public const double PanMax = 145, TiltMin = -60, TiltMax = 100;
    /// <summary>Looking away: as far down as it goes without falling asleep. Turning by hand stops a little before it.</summary>
    public const double Down = -65;
    public const int ZoomMin = 100, ZoomMax = 400;

    private readonly object _lock = new();
    private readonly AutoResetEvent _wake = new(false);
    private Wish? _wish;
    private Pose _pose;
    private Pose? _before; // where it was before it looked away
    private string? _last; // the setup we went to, until something else moves the camera
    private bool _away;
    private string? _left; // the setup it looked away from
    private TaskCompletionSource? _look; // someone waits for a fresh look at the camera
    private bool _follow; // tracking was asked for by itself, not as part of a setup
    private DateTime _aimed; // the camera tells its old direction for a moment after a new one
    private DateTime _switched; // when the mode last changed

    /// <summary>Where you are: with AI tracking the camera looks at you all the time, and after that it is where it saw you last. Null: not seen yet.</summary>
    public (double Pan, double Tilt)? You { get; private set; }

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

    /// <summary>What was chosen: a setup, or tracking by itself. While the camera looks away: what it goes back to.</summary>
    public (Setup? Setup, bool Tracking, bool Away) Chosen(List<Setup> setups)
    {
        lock (_lock)
        {
            if (!Connected) return default;
            if (_away) return (_left == null ? null : setups.FirstOrDefault(s => s.Id == _left), _before?.Mode == Device.Tracking, true);
            bool tracking = Coming().Mode == Device.Tracking;
            return (tracking && _follow ? null : Active(setups), tracking, false);
        }
    }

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
        lock (_lock) { Forget(); _last = s.Id; Want(new(s.Pose.Mode, s.Pose.Pan, s.Pose.Tilt, s.Pose.Zoom)); }
    }

    /// <summary>Something new is chosen, so there is nothing to go back to.</summary>
    private void Forget() => (_last, _follow, _away, _before, _left) = (null, false, false, null, null);

    /// <summary>Turns the camera a little; AI tracking would turn it back, so that goes off.</summary>
    public void Nudge(double pan, double tilt)
    {
        lock (_lock)
        {
            if (!Connected) return;
            var p = Coming();
            Forget();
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

    /// <summary>Zooms and stops following, as the picture must stay where you put it.</summary>
    public void Zoom(int by)
    {
        lock (_lock)
        {
            if (!Connected) return;
            if (Coming().Mode == Device.Tracking) ToggleTracking();
            NudgeZoom(by);
        }
    }

    /// <summary>To a direction and zoom of your own.</summary>
    public void Go(Pose p)
    {
        lock (_lock) { Forget(); Want(new(p.Mode, p.Pan, p.Tilt, p.Zoom)); }
    }

    /// <summary>Whether it stands in this direction, and not because it follows someone.</summary>
    public bool At(Pose to)
    {
        lock (_lock) { var p = Coming(); return Connected && !_away && p.Mode == to.Mode && Near(p, to) && Math.Abs(p.Zoom - to.Zoom) <= 5; }
    }

    public void Center()
    {
        lock (_lock) { Forget(); Want(new(Device.Normal, 0, 0, ZoomMin)); }
    }

    public void ToggleTracking()
    {
        lock (_lock)
        {
            if (!Connected) return;
            var p = Coming();
            var before = _away ? _before : null;
            Forget();
            // Off: keep looking where it looks now. On after looking away: up again first, or it sees nobody.
            if (p.Mode == Device.Tracking) Want(new(Device.Normal, p.Pan, p.Tilt, p.Zoom));
            else
            {
                _follow = true;
                Want(before is { } b ? new(Device.Tracking, b.Pan, b.Tilt, b.Zoom) : new(Device.Tracking));
            }
        }
    }

    /// <summary>
    /// Follows you, stands still, looks away, and follows you again. It goes on from what the camera really does. From
    /// another setup, such as the desk, it first follows you: standing still there was not a step of this round.
    /// </summary>
    public void Cycle(List<Setup> setups)
    {
        lock (_lock)
        {
            var (setup, tracking, away) = Chosen(setups);
            if (away || !tracking && setup != null) Track();
            else if (tracking) ToggleTracking();
            else ToggleAway(setups);
        }
    }

    /// <summary>It stops following and keeps looking where it looks. False when it was not following.</summary>
    public bool StopTracking()
    {
        lock (_lock)
        {
            if (!Connected || _away || Coming().Mode != Device.Tracking) return false;
            ToggleTracking();
            return true;
        }
    }

    /// <summary>Tracking by itself. When a setup already tracks, only the choice changes.</summary>
    public void Track()
    {
        lock (_lock)
        {
            if (Coming().Mode != Device.Tracking) ToggleTracking();
            else if (Connected) (_last, _follow) = (null, true);
        }
    }

    /// <summary>Looks all the way down, as in its own privacy mode, or back to what it did before.</summary>
    public void ToggleAway(List<Setup> setups)
    {
        lock (_lock)
        {
            if (!Connected) return;
            var p = Coming();
            if (!_away)
            {
                _left = Chosen(setups).Setup?.Id;
                (_before, _away) = (p, true);
                Want(new(Device.Normal, p.Pan, Down, p.Zoom));
                return;
            }
            Return(_before ?? setups.FirstOrDefault(s => s.Default)?.Pose ?? new Pose(0, 0, ZoomMin, Device.Normal), _left, setups);
        }
    }

    private void Return(Pose back, string? setup, List<Setup> setups)
    {
        var left = setup == null ? null : setups.FirstOrDefault(s => s.Id == setup);
        // A setup goes back to exactly its own direction; tracking to where it last saw you.
        if (left != null && back.Mode != Device.Tracking) back = left.Pose;
        Forget();
        (_last, _follow) = (left?.Id, left == null && back.Mode == Device.Tracking);
        Want(new(back.Mode, back.Pan, back.Tilt, back.Zoom));
    }

    /// <summary>Reads the camera anew, also when no key is in sight and it was left alone.</summary>
    public async Task Look(int patience = 3000)
    {
        TaskCompletionSource look;
        lock (_lock) look = _look ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        _wake.Set();
        // While it is on its way somewhere this can take longer; what was asked last holds then.
        await Task.WhenAny(look.Task, Task.Delay(patience));
    }

    /// <summary>Looks away, never back. Null when there is nothing to undo: no camera, asleep, or it looked away already.</summary>
    public (Pose Before, string? Setup)? GoAway(List<Setup> setups)
    {
        lock (_lock)
        {
            if (!Connected || Asleep || _away) return null;
            ToggleAway(setups);
            return (_before!.Value, _left);
        }
    }

    /// <summary>Back to what GoAway told, unless someone turned the camera back already.</summary>
    public void ComeBack(Pose before, string? setup, List<Setup> setups)
    {
        lock (_lock) if (Connected && !Asleep && _away) Return(before, setup, setups);
    }

    private void Want(Wish w) { _wish = w; _wake.Set(); }

    private void Work()
    {
        Device? device = null;
        string? error = null;
        while (true)
        {
            _wake.WaitOne(Watched ? Connected && _pose.Mode == Device.Tracking ? 400 : 1500 : 5000); // while it follows you its direction changes all the time
            Wish? wish;
            TaskCompletionSource? look;
            lock (_lock) (wish, look) = (_wish, _look);
            if (wish == null && look == null && !Watched) { device?.Dispose(); device = null; continue; }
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
                        // It can say "changing" for a long time after tracking was switched on. What was asked still holds then.
                        bool settled = p.Mode != Device.Changing;
                        if (settled) _pose = p;
                        if (settled && p.Mode == Device.Tracking) You = (p.Pan, p.Tilt);
                        else if (wish?.Mode is { } asked) _pose = p with { Mode = asked };
                        if (ReferenceEquals(_wish, wish)) _wish = null;
                        // Moved by something else, such as Link Controller.
                        // Right after a new direction it is still on its way, and what it tells says nothing yet.
                        if (_wish == null && settled && DateTime.UtcNow - _aimed > TimeSpan.FromSeconds(4))
                        {
                            _away = p.Mode == Device.Normal && p.Tilt < Down + 2.5;
                            if (!_away) (_before, _left) = (null, null);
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
            if (look != null) { lock (_lock) _look = null; look.SetResult(); }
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
