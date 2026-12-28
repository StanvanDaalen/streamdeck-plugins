using System.Runtime.InteropServices;
using static SideVideo.Win;

namespace SideVideo;

/// <summary>
/// A fullscreen video that only takes the 16:9 part of an ultrawide monitor, or of one on its side, so the rest is
/// free for another window instead of black bars. Chrome stays in its own fullscreen, so every site works with its own
/// controls. The page puts its video on one side (content.js) and the other window lies over the empty part: Chrome's
/// window never changes, it only has to stay below that other window when it gets the focus.
/// On a site where the page cannot do that, the window itself is made smaller. Chrome takes the whole monitor again when
/// the focus changes, so then it is watched and corrected, which shows as a short flicker.
///
/// Win + arrows work like on a normal window: left and right move the video, up is the whole monitor, down goes back
/// (from the whole monitor to the side, from there out of fullscreen). On a monitor on its side the video goes to the top
/// or bottom: up and down move it, up again is the whole monitor and down again ends it. On another window on that monitor, the arrow
/// towards the free space puts that window there.
///
/// Two videos on one monitor that has the room (32:9), or three on one on its side, each have a helper, and find each other by a mark on
/// their windows. Both windows fill the monitor, so each is cut to the part with its video (Shape).
///
/// An app that was in sight beside Chrome's window before goes to the free space by itself. Without one, or with several,
/// a choice of windows opens there (Picker). The window beside the video moves along
/// when the video goes to the other side.
/// </summary>
internal static class VideoWindow
{
    private enum Mode { Off, Side, Whole }

    private static readonly object Lock = new();
    private static Mode _mode;
    private static IntPtr _window, _monitor;
    private static RECT _whole;
    private static bool _tall;    // a monitor on its side: the video goes to the top or bottom instead of left or right
    private static int _slot;     // where the video is: 0 left or at the top, 1 right or at the bottom, 2 in the middle (the third one above each other)
    private static bool _far => _slot == 1;
    private static bool _fits;    // the page has the video on its side: the window stays over the whole monitor
    private static IntPtr[] _over = []; // the windows that lie over the video's window, the lowest first
    private static uint _thread;
    private static int _corrections;
    private static DateTime _since;
    private static int _swallowed; // the arrow whose key-up also has to stay away from other programs
    private static bool _mask;     // the Win key was used for an arrow of ours: its key-up may not open Start
    private static IntPtr _beside; // the window we put in the free space, and where it ended up
    private static RECT _besideAt;
    private static readonly WinEventProc OnMove = (_, _, h, obj, _, _, _) => { if (obj == 0 && h == _window) Check(); };
    private static readonly WinEventProc OnFront = (_, _, h, _, _, _, _) => { if (h == _window) StayBelow(); };
    private static readonly WinEventProc OnDragged = (_, _, h, _, _, _, _) => Dragged(h);
    private static readonly MouseProc OnClick = Click;
    private static IntPtr _step; // see Step
    private const uint GiveFocus = 0x8001;
    private static readonly KeyboardProc OnKey = Key;

    public static event Action<string, string>? Changed;

    private static string _told = "";
    private static void Tell(string state) { _told = Side; Changed?.Invoke(state, _told); }
    private static string Side => Three ? (_slot == 0 ? "top" : _slot == 1 ? "bottom" : "middle") + (AsUsual ? "" : "-at" + (Video().Top - _whole.Top)) + (_bars == "controls" ? "-c" + Gap : "")
        : _tall ? (_slot == 2 ? OtherSlot() switch { 0 => "middle-top", 1 => "middle-bottom", _ => "middle" } : _far ? "bottom" : "top") : (_far ? "right" : "left") + (_need > 0 && Alone ? "-w" + (Video().Right - Video().Left) : "");

    // ---------- an app that needs more than the free space ----------

    private static bool _shrink; // the choice in the menu of the extension: then the video gets smaller for such an app
    private static int _need;    // how wide the app beside the video has to be; 0: it fits beside a video of the full height

    /// <summary>On counts from the next app on. Off at once: the video gets its full height back, over the app that does not fit, and you choose again.</summary>
    public static void SetShrink(bool? on)
    {
        lock (Lock)
        {
            _shrink = on ?? _shrink;
            if (_shrink || _need == 0) return;
            _need = 0;
            if (_mode != Mode.Side) return;
            _beside = IntPtr.Zero;
            Put();
            Uncover();
        }
        ThreadPool.QueueUserWorkItem(_ => ChooseAgain());
    }

    private static int Usual => _whole.Right - _whole.Left - (int)Math.Round((_whole.Bottom - _whole.Top) * 16 / 9.0);

    /// <summary>Whether the video makes room for an app this wide: only a single one, on a wide monitor, and it keeps almost half of that.</summary>
    public static bool MakesRoom(int width) => _shrink && _mode == Mode.Side && !_tall && Alone && width <= (_whole.Right - _whole.Left) * .55;

    /// <summary>Whether the video is not at its full height with an app this wide beside it.</summary>
    public static bool Smaller(int width) => MakesRoom(width) && width > Usual + 24;

    private static RECT Video() => VideoAt(_slot, OtherSlot());

    /// <summary>With three videos above each other: the strip between two of them; see Strip and Bar.</summary>
    private static int Gap => (Rest - Foot) / (_bars == "controls" ? 3 : 2);
    private static int Rest => _whole.Bottom - _whole.Top - 3 * (int)Math.Round((_whole.Right - _whole.Left) * 9 / 16.0);
    /// <summary>The room for the taskbar below them. Always, so no video moves when the taskbar goes with the third one, or comes back.</summary>
    private static int Foot => Rest >= _taskbar ? _taskbar : 0;
    private static int _taskbar; // how high it is on this monitor; 0: none
    private static bool AsUsual => _slot == 0 || _bars != "controls" && Foot == 0; // the places the page knows by name

    /// <summary>What comes between three videos above each other. black; melt: they flow over into each other; controls: the page
    /// shows those below each video. taskbar: that stays below them, so there is less in between.</summary>
    private static string _bars = "black";
    private static bool _keep = true;
    public static void SetBars(string? bars, bool? taskbar)
    {
        lock (Lock) // Check sees to the rest
        {
            if (bars is "black" or "melt" or "controls") _bars = bars;
            _keep = taskbar ?? _keep;
        }
    }

    /// <summary>A monitor on its side with room for three: three fixed places, whether there are one, two or three videos. So nothing has to move when one comes or goes.</summary>
    private static bool Three => _tall && Rest >= 40;

    /// <summary>The place of a video with the black below it, up to the next place. Its window shows that, and stands there afterwards.</summary>
    private static RECT CellAt(int slot)
    {
        var r = VideoAt(slot, OtherSlot());
        if (Three) r.Bottom = slot == 1 ? Room().Bottom : r.Bottom + (_bars == "controls" || slot != 1 ? Gap : 0);
        return r;
    }

    private static RECT Cell() => CellAt(_slot);

    /// <summary>The monitor without the taskbar that stays in sight.</summary>
    private static RECT Room() { var r = _whole; if (KeepTaskbar) r.Bottom -= Foot; return r; }

    private static IntPtr PartnerAt(int slot) => _partners.FirstOrDefault(p => GetProp(p, "SideVideoSide") == Place(slot));
    private static IntPtr Above => _slot == 2 ? PartnerAt(0) : _slot == 1 ? PartnerAt(2) : IntPtr.Zero;
    private static IntPtr Below => _slot == 2 ? PartnerAt(1) : _slot == 0 ? PartnerAt(2) : IntPtr.Zero;

    /// <summary>The part for a video. other: with two above each other, the place of the other one; the middle one lies against that.</summary>
    private static RECT VideoAt(int slot, int other)
    {
        var r = _whole;
        if (_tall)
        {
            int h = (int)Math.Round((r.Right - r.Left) * 9 / 16.0), all = r.Bottom - r.Top;
            r.Top += slot == 0 ? 0 : Three ? (slot == 2 ? 1 : 2) * (h + Gap) : slot == 1 ? all - h : other == 0 ? h : other == 1 ? all - 2 * h : (all - h) / 2;
            r.Bottom = r.Top + h;
            return r;
        }
        int w = (int)Math.Round((r.Bottom - r.Top) * 16 / 9.0);
        if (_need > 0 && Alone) w = Math.Min(w, r.Right - r.Left - _need);
        if (slot == 1) r.Left = r.Right - w; else r.Right = r.Left + w;
        return r;
    }

    /// <summary>With one other video here: its place; otherwise, or when that has the whole monitor, -1.</summary>
    private static int OtherSlot() => _partners.Length != 1 || _still ? -1 : GetProp(_partner, "SideVideoSide") switch { 1 => 0, 2 => 1, 4 => 2, _ => -1 };

    private static RECT Free()
    {
        RECT r = Room(), v = Cell();
        if (_tall) { if (_far) r.Bottom = v.Top; else r.Top = v.Bottom; }
        else if (_far) r.Right = v.Left; else r.Left = v.Right;
        return r;
    }

    // ---------- more videos on one monitor ----------

    private static IntPtr[] _partners = []; // the windows with the other videos: one, or two above each other
    private static IntPtr _partner => _partners.FirstOrDefault();
    private static bool _still; // another video here stopped: this one stays exactly as it is, so it does not cover that window, until you move it
    private static bool Alone => _partners.Length == 0 && !_still;
    private static bool _cut;       // our window only shows the part with the video
    private static RECT _cutTo;
    private static int _backdrop;

    /// <summary>A window with a video of one of our helpers.</summary>
    public static bool Marked(IntPtr h) => GetProp(h, "SideVideoHelper") != 0;

    /// <summary>For the other helper: whose window this is, where its video is (1 near, 2 far, 3 whole, 4 middle) and since when.</summary>
    private static void Mark(bool moved, int from = -1)
    {
        SetProp(_window, "SideVideoHelper", Environment.ProcessId);
        SetProp(_window, "SideVideoSide", _mode == Mode.Whole ? 3 : Place(_slot));
        if (moved) { SetProp(_window, "SideVideoMoved", (nint)Environment.TickCount64); SetProp(_window, "SideVideoFrom", from + 1); }
    }

    public static void Unmark(IntPtr h)
    {
        foreach (var name in new[] { "SideVideoHelper", "SideVideoSide", "SideVideoMoved", "SideVideoFrom" }) RemoveProp(h, name);
    }

    private static int Place(int slot) => slot == 2 ? 4 : slot + 1;

    /// <summary>The place for this video: the one it has when that is free, or else another. The middle for a third one, or when Chrome's window was there.</summary>
    private static int FreeSlot(int wish)
    {
        var taken = _partners.Select(p => (int)GetProp(p, "SideVideoSide")).ToArray();
        var free = (_tall && (_partners.Length != 1 || wish == 2 && RoomFor(3)) ? new[] { 0, 1, 2 } : [0, 1]).Where(x => !taken.Contains(Place(x))).ToArray();
        return free.Length == 0 || free.Contains(wish) ? wish : free[0];
    }

    private static IntPtr[] FindPartners()
    {
        var found = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (h == _window || GetProp(h, "SideVideoHelper") is var id && (id == 0 || id == Environment.ProcessId)) return true;
            if (MonitorFromWindow(h, 2) != _monitor || !IsWindowVisible(h) || IsIconic(h) || !Alive(id)) return true;
            found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found.Order().ToArray();
    }

    public static bool Alive(long helper)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById((int)helper); return p.ProcessName == "SideVideoHost"; } catch { return false; }
    }

    /// <summary>Whether this many videos fit: two beside each other, or three above each other.</summary>
    private static bool RoomFor(int videos)
    {
        RECT v = Video();
        return _tall ? videos <= 3 && _whole.Bottom - _whole.Top >= (v.Bottom - v.Top) * videos * .99
            : videos <= 2 && _whole.Right - _whole.Left >= (v.Right - v.Left) * videos * .99;
    }

    /// <summary>Keeps up with the other video: there or gone, and when it came to our side we go to the other one.</summary>
    private static void FollowPartner()
    {
        var partners = FindPartners();
        if (!partners.SequenceEqual(_partners))
        {
            Program.Log(partners.Length == 0 ? "the other video is gone" : partners.Length < _partners.Length ? "one of the other videos is gone" : $"{partners.Length} other video(s) here");
            bool fewer = partners.Length < _partners.Length;
            int before = _partners.Length;
            _partners = partners;
            _need = 0;
            if (fewer && _mode == Mode.Side && !Three) _still = true;
            _filled = fewer && (before == 2 || _filled); // what was empty already, stays that way without asking again
            _empty = 0; _calm = fewer ? Environment.TickCount64 + 2000 : 0; // its window comes there
            _over = []; _beside = IntPtr.Zero;
            Picker.CloseOpen();
            Taskbar.Mark(_window);
            if (_mode == Mode.Side) Put();
        }
        if (_mode != Mode.Side) return;
        // Another one came to our place after us: we go where that one was, or else to a place that is left.
        long mine = GetProp(_window, "SideVideoMoved");
        var newer = _partners.FirstOrDefault(p => GetProp(p, "SideVideoSide") == Place(_slot)
            && GetProp(p, "SideVideoMoved") is var other && (other > mine || other == mine && p > _window));
        if (newer != IntPtr.Zero)
        {
            _still = false;
            int from = (int)GetProp(newer, "SideVideoFrom") - 1;
            _slot = from >= 0 && from != _slot && !_partners.Any(p => GetProp(p, "SideVideoSide") == Place(from)) ? from : FreeSlot(-1) is var left and >= 0 ? left : _slot;
            Mark(false);
        }
        if (Side == _told) return; // also when the other one moved and the middle goes along with it
        Put();
        Program.Log("now " + Side);
        Tell("side");
    }

    /// <summary>
    /// Only the part of our window with the video shows: the rest of the monitor is not ours. One pixel in
    /// the corner is left out: Chrome takes a plain rectangle for a window that covers the other one completely, and stops
    /// drawing that. The backdrop Windows draws behind the window would show in the part that was cut off.
    /// </summary>
    private static void Shape()
    {
        bool cut = _mode == Mode.Side && _fits;
        var v = Cell();
        if (cut == _cut && (!cut || v.Equals(_cutTo))) return;
        if (!cut) { Uncut(_window); DwmSetWindowAttribute(_window, 38, ref _backdrop, 4); _cut = false; return; }
        if (!_cut)
        {
            if (DwmGetWindowAttribute(_window, 38, out _backdrop, 4) != 0) _backdrop = 0; // DWMWA_SYSTEMBACKDROP_TYPE; 0: as Windows likes
            int none = 1;
            DwmSetWindowAttribute(_window, 38, ref none, 4);
        }
        int l = v.Left - _whole.Left, t = v.Top - _whole.Top, r = v.Right - _whole.Left, b = v.Bottom - _whole.Top;
        IntPtr part = CreateRectRgn(l, t, r, b), corner = CreateRectRgn(r - 1, b - 1, r, b);
        CombineRgn(part, part, corner, 4); // RGN_DIFF
        DeleteObject(corner);
        if (SetWindowRgn(_window, part, true) == 0) DeleteObject(part); // otherwise it is Windows' now
        _cut = true; _cutTo = v;
    }

    public static void Uncut(IntPtr h) => SetWindowRgn(h, IntPtr.Zero, true);

    /// <summary>What other windows get on this monitor: the free space, or with two videos all of it.</summary>
    private static RECT Area()
    {
        return Alone ? Free() : Room();
    }

    /// <summary>With one or two videos you see the taskbar; with three only when you want that.</summary>
    private static bool KeepTaskbar => Three && Foot > 0 && (_keep || _partners.Length < 2);

    /// <summary>Takes the browser window that just went fullscreen; only on a monitor that is clearly wider or taller than 16:9.</summary>
    public static void TakeOver(string? side, string? tall, bool fits, double[]? was)
    {
        // The page reports fullscreen a moment before or after the window is there.
        var h = IntPtr.Zero;
        for (int i = 0; i < 60 && (h = FullscreenBrowser()) == IntPtr.Zero; i++) Thread.Sleep(25);
        if (h == IntPtr.Zero) { Curtain.Drop(); Program.Log("no fullscreen browser window"); Tell("none"); return; }
        lock (Lock)
        {
            if (_mode != Mode.Off) return;
            _monitor = MonitorFromWindow(h, 2);
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(_monitor, ref info);
            _whole = info.Monitor;
            double shape = (_whole.Right - _whole.Left) / (double)(_whole.Bottom - _whole.Top);
            if (shape is > 1.37 and < 1.9) { Curtain.Drop(); Program.Log("monitor is about 16:9"); Tell("none"); return; } // the same limits as in content.js
            _tall = shape < 1.5;
            _window = h; _slot = _tall ? tall == "bottom" ? 1 : tall == "middle" ? 2 : 0 : side == "right" ? 1 : 0; _fits = fits; _over = []; _still = _filled = false; _gone = IntPtr.Zero; _group = []; _tiled = ""; _mode = Mode.Side;
            _cut = false; _need = 0;
            _taskbar = Taskbar.Height(_monitor);
            _partners = FindPartners();
            if (_partners.Length > 0 && !RoomFor(_partners.Length + 1)) { Program.Log("no room for another video"); _mode = Mode.Off; _window = IntPtr.Zero; _partners = []; Curtain.Drop(); Tell("none"); return; }
            _slot = FreeSlot(_slot);
            Know();
            Mark(true);
            _corrections = 0; _since = DateTime.UtcNow;
            Taskbar.Hide(_monitor, Area(), _window, KeepTaskbar);
            Put();
            using var ready = new ManualResetEventSlim();
            new Thread(() => Watch(ready)) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
            ready.Wait();
            new Thread(Hurry) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
        }
        Program.Log("on " + Side + (fits ? "" : ", smaller window"));
        Tell("side");
        IntPtr[] first; IntPtr with;
        lock (Lock)
        {
            first = _seen.Where(Usable).ToArray();
            _seen = [];
            if (first.Length == 0 && was != null) first = BesideBefore(h, was).Where(Usable).ToArray();
            var part = Space() is { } p ? p : default;
            with = first.FirstOrDefault(x => Near(Seen(x), part));
            if (with == IntPtr.Zero && first.Length == 1 && _partners.Length == 0) with = first[0];
        }
        FillFree(with, first);
    }

    public static void SetFits(bool fits)
    {
        lock (Lock)
        {
            if (_mode == Mode.Off || _fits == fits) return;
            _fits = fits;
            Program.Log(fits ? "the page has the video on its side" : "smaller window");
            if (_mode == Mode.Side) Put();
            if (_mode != Mode.Side || Picker.IsOpen || Space() is not { } part || !IsEmpty(part, out bool other) || other) return;
        }
        FillFree(IntPtr.Zero, []);
    }

    /// <summary>
    /// The apps that were in sight beside the browser's window before it went fullscreen, the most visible first. Looks
    /// at a grid of points on each window: how many were not under the browser or another window.
    /// </summary>
    private static IntPtr[] BesideBefore(IntPtr browser, double[] was)
    {
        double width = _whole.Right - _whole.Left, height = _whole.Bottom - _whole.Top;
        var first = new RECT { Left = _whole.Left + (int)(was[0] * width), Top = _whole.Top + (int)(was[1] * height) };
        first.Right = first.Left + (int)(was[2] * width); first.Bottom = first.Top + (int)(was[3] * height);
        var above = new List<RECT> { first };
        var found = new List<(IntPtr Window, double Points)>();
        EnumWindows((h, _) => // from the top down
        {
            if (h == browser || MonitorFromWindow(h, 2) != _monitor || IsIconic(h) || !Picker.Choosable(h)) return true;
            var r = Seen(h);
            double w = r.Right - r.Left, t = r.Bottom - r.Top;
            const int n = 20;
            int free = 0;
            for (int i = 0; i < n * n; i++)
            {
                double x = r.Left + w * (i % n + .5) / n, y = r.Top + t * (i / n + .5) / n;
                if (x > _whole.Left && x < _whole.Right && y > _whole.Top && y < _whole.Bottom
                    && !above.Any(a => x > a.Left && x < a.Right && y > a.Top && y < a.Bottom)) free++;
            }
            if (!Topmost(h) && w >= 200 && t >= 200 && free >= n * n * .6) found.Add((h, free * w * t));
            above.Add(r);
            return true;
        }, IntPtr.Zero);
        return found.OrderByDescending(f => f.Points).Select(f => f.Window).ToArray();
    }

    public static void TestBeside()
    {
        EnumWindows((h, _) =>
        {
            if (IsIconic(h) || !Picker.Choosable(h) || !Title(h).EndsWith("Google Chrome")) return true;
            _monitor = MonitorFromWindow(h, 2);
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(_monitor, ref info);
            _whole = info.Monitor;
            var r = Seen(h);
            double w = _whole.Right - _whole.Left, t = _whole.Bottom - _whole.Top;
            var found = BesideBefore(h, [(r.Left - _whole.Left) / w, (r.Top - _whole.Top) / t, (r.Right - r.Left) / w, (r.Bottom - r.Top) / t]);
            Console.WriteLine($"{Title(h)} on {w}x{t}: {(found.Length == 0 ? "nothing beside it" : string.Join(" | ", found.Select(Title)))}");
            return true;
        }, IntPtr.Zero);
    }

    private static List<Picker.Tab> _tabs = [];
    private static readonly ManualResetEventSlim TabsCame = new();

    /// <summary>The other tabs with a video. The extension needs a moment to find them; the choice waits a little, and adds what comes later.</summary>
    public static void SetTabs(List<Picker.Tab> tabs) { _tabs = tabs; TabsCame.Set(); Picker.TabsCame(); }

    private static List<Picker.Tab> Tabs(int wait) { if (_tabs.Count == 0) TabsCame.Wait(wait); return _tabs; }

    // ---------- the way in and out: see Curtain ----------

    /// <summary>A place in the page of that window, on the screen.</summary>
    private static RECT? OnScreen(IntPtr window, System.Text.Json.Nodes.JsonNode? video, bool exact)
    {
        if (video == null) return null;
        double N(string name) => (double?)video[name] ?? 0;
        double width = N("iw") * N("dpr"), height = N("ih") * N("dpr");
        for (var page = IntPtr.Zero; (page = FindWindowEx(window, page, "Chrome_RenderWidgetHostHWND", null)) != IntPtr.Zero;)
        {
            if (!IsWindowVisible(page) || !GetWindowRect(page, out var r) || exact && (Math.Abs(r.Right - r.Left - width) > 3 || Math.Abs(r.Bottom - r.Top - height) > 3)) continue;
            double x = r.Left + N("x") * N("dpr"), y = r.Top + N("y") * N("dpr");
            return new RECT { Left = (int)Math.Round(Math.Max(x, r.Left)), Top = (int)Math.Round(Math.Max(y, r.Top)),
                Right = (int)Math.Round(Math.Min(x + N("w") * N("dpr"), r.Right)), Bottom = (int)Math.Round(Math.Min(y + N("h") * N("dpr"), r.Bottom)) };
        }
        return null;
    }

    private static RECT Centre()
    {
        var r = _whole;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (_tall) { int part = w * 9 / 16; r.Top += (h - part) / 2; r.Bottom = r.Top + part; }
        else { int part = h * 16 / 9; r.Left += (w - part) / 2; r.Right = r.Left + part; }
        return r;
    }

    /// <summary>Just before the page goes in or out of fullscreen.</summary>
    public static void Cover(System.Text.Json.Nodes.JsonNode? video, string? side, string? tall, bool chosen)
    {
        lock (Lock)
        {
            _place = "";
            if (_mode != Mode.Off) { CoverOut(); return; }
            IntPtr window = IntPtr.Zero;
            RECT from = default;
            EnumWindows((h, _) => // the highest with a page of that size
            {
                if (!IsWindowVisible(h) || IsIconic(h) || Marked(h) || ClassName(h) != "Chrome_WidgetWin_1" || Cloaked(h) || OnScreen(h, video, true) is not { } at) return true;
                window = h; from = at;
                return false;
            }, IntPtr.Zero);
            if (window == IntPtr.Zero) { Program.Log("no window to start from"); return; }
            _monitor = MonitorFromWindow(window, 2);
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(_monitor, ref info);
            _whole = info.Monitor;
            double width = _whole.Right - _whole.Left, height = _whole.Bottom - _whole.Top;
            if (width / height is > 1.37 and < 1.9) return;
            _tall = width / height < 1.5;
            bool full = Borderless(window);
            // The same choice as the extension's.
            var now = Seen(window);
            double middle = _tall ? ((now.Top + now.Bottom) / 2.0 - _whole.Top) / height : ((now.Left + now.Right) / 2.0 - _whole.Left) / width;
            _slot = (_tall ? tall : side) switch { "right" or "bottom" => 1, "middle" => 2, _ => 0 };
            if (!chosen && !full)
            {
                if (_tall && Math.Abs(middle - .5) < .125 && now.Bottom - now.Top < height * .7) _slot = 2;
                else if (Math.Abs(middle - .5) >= .05) _slot = middle < .5 ? 0 : 1;
            }
            _window = window; _still = false; _need = 0;
            _taskbar = Taskbar.Height(_monitor);
            _partners = FindPartners();
            _slot = FreeSlot(_slot);
            var to = Video();
            _place = Side;
            var live = Others();
            _partners = []; _window = IntPtr.Zero;
            _page = full ? null : (now, from);
            if (full) from = Centre();
            _seen = full ? [] : SeenBeside(window);
            Curtain.Show(_whole, from, to, full, () => _mode != Mode.Off || Borderless(window), live);
        }
    }

    /// <summary>The video leaves in a moment: what you see stays until Chrome's window is in its place.</summary>
    private static void CoverOut()
    {
        if (_mode == Mode.Off || !_fits || IsIconic(_window)) return;
        var window = _window;
        Curtain.Show(_whole, _mode == Mode.Side ? Video() : Centre(), null, false, () => !IsWindow(window) || !Borderless(window), Others(), _mode == Mode.Side ? Guess() : null);
    }

    private static string _place = ""; // where Cover lets it go, as the page knows it
    public static void Covered() => Changed?.Invoke("covered", _place);

    private static (RECT Window, RECT Video)? _page; // how it was before fullscreen

    /// <summary>Where the video comes in the page, when that gets about the window it had: so it can be on its way before that is there.</summary>
    private static RECT? Guess()
    {
        if (_page is not { } p) return null;
        var c = Cell();
        if (Math.Abs(p.Window.Right - p.Window.Left - (c.Right - c.Left)) > 40 || Math.Abs(p.Window.Bottom - p.Window.Top - (c.Bottom - c.Top)) > 80) return null;
        int x = c.Left - p.Window.Left, y = c.Top - p.Window.Top;
        var r = new RECT { Left = p.Video.Left + x, Top = p.Video.Top + y, Right = p.Video.Right + x, Bottom = Math.Min(p.Video.Bottom + y, c.Bottom) };
        return r.Bottom - r.Top < 40 ? null : r;
    }

    /// <summary>The other videos here, with the part of their window that shows: they go on during the animation.</summary>
    private static (IntPtr, RECT)[] Others() => _partners.Where(p => GetWindowRgnBox(p, out _) != 0).Select(p =>
    {
        GetWindowRgnBox(p, out var box);
        return (p, new RECT { Left = _whole.Left + box.Left, Top = _whole.Top + box.Top, Right = _whole.Left + box.Right, Bottom = _whole.Top + box.Bottom });
    }).ToArray();

    public static void Drawn() => ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(40); if (_mode != Mode.Off && Curtain.IsIn) Curtain.Reveal(); }); // the browser still has to draw it

    private static IntPtr _last; // the window that went out

    public static void Land(System.Text.Json.Nodes.JsonNode? video)
    {
        if (!Curtain.IsUp) return;
        if (OnScreen(_last, video, false) is { } at && at.Right - at.Left > 40 && at.Bottom - at.Top > 40) Curtain.Land(at); else Curtain.Reveal();
    }

    public static void Answer(string state) => Changed?.Invoke(state, "");

    /// <summary>The button in the player, while the video is fullscreen already.</summary>
    public static void Toggle() => Act(_mode == Mode.Side ? Do.Whole : Here());

    // ---------- the free space ----------

    /// <summary>
    /// Fills the space beside the video. with: the app that goes there, one you saw beside it just before; without one you
    /// choose. Never a window that was hidden behind others. first: what comes first in the choice.
    /// </summary>
    private static void FillFree(IntPtr with, IntPtr[] first, bool keys = false)
    {
        if (_partner != IntPtr.Zero) { FillLeft(with, first, keys); return; }
        RECT free;
        bool half = false;
        lock (Lock)
        {
            if (_mode != Mode.Side || !Alone || _slot == 2) return; // in the middle: what is above and below it stays as it is
            _beside = IntPtr.Zero;
            free = Free();
            if (Three && Apps(free) is [var one] && Hole(free) is { } rest && !rest.Equals(free))
            {
                RECT place = free;
                if (rest.Top == free.Top) place.Top = rest.Bottom; else place.Bottom = rest.Top;
                Put([one], [place]);
                free = rest; half = true;
            }
            else if (Usable(with) && Take(with, free) || Sit(first, free)) return;
        }
        Choose(free, first, keys, half);
    }

    // ---------- more than one app in the free space ----------

    private const int Close = 80; // edges this near to each other belong together; more than a taskbar

    /// <summary>The apps you see in this part, that also lie in it.</summary>
    private static IntPtr[] Apps(RECT part, IntPtr not = default) => Points(part).Select(p => GetAncestor(WindowFromPoint(p), 2)).GroupBy(h => h)
        .Where(g => g.Count() >= 4 && g.Key != not && g.Key != _window && !IsShell(g.Key) && !Picker.Is(g.Key) && Usable(g.Key) && !Topmost(g.Key) && Picker.Choosable(g.Key) && Inside(g.Key, part))
        .Select(g => g.Key).ToArray();

    private static bool Inside(IntPtr h, RECT part) => Points(Seen(h)).Count(p => In(p, part)) >= 25; // of 36

    private static bool In(POINT p, RECT r) => p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    /// <summary>Two or more apps that fill this part together.</summary>
    private static bool Filled(IntPtr[] apps, RECT part)
    {
        var at = apps.Select(Seen).ToArray();
        return at.Length >= 2 && Points(part).Count(p => at.Any(r => In(p, r))) >= 25;
    }

    /// <summary>
    /// What is still to fill in this part: all of it, or, above each other with an app in the one half, the other half.
    /// Nothing when there are apps in all of it.
    /// </summary>
    private static RECT? Hole(RECT part, IntPtr not = default)
    {
        var apps = Apps(part, not);
        if (Filled(apps, part)) return null;
        int video = Video().Bottom - Video().Top;
        if (!_tall || apps.Length == 0 || part.Bottom - part.Top < video * 1.7) return part;
        RECT upper = part, lower = part;
        upper.Bottom = lower.Top = Border(part);
        bool one = apps.Any(h => Fits(Seen(h), upper)), two = apps.Any(h => Fits(Seen(h), lower));
        return one && two ? null : one ? lower : two ? upper : part;

        static bool Fits(RECT r, RECT half) => r.Top >= half.Top - Close && r.Bottom <= half.Bottom + Close && r.Right - r.Left >= (half.Right - half.Left) * .8 && r.Bottom - r.Top >= (half.Bottom - half.Top) * .5;
    }

    /// <summary>Where the two places in this part meet.</summary>
    private static int Border(RECT part) => !Three ? (part.Top + part.Bottom) / 2 : part.Top - _whole.Top < 40 ? CellAt(0).Bottom : CellAt(1).Top;

    /// <summary>Apps that were beside the video already: one fills the part, more stay as they are. False: you choose.</summary>
    private static bool Sit(IntPtr[] apps, RECT part)
    {
        var inside = apps.Where(h => Usable(h) && Inside(h, part)).ToArray();
        if (Filled(inside, part)) { Program.Log($"{inside.Length} apps beside it already"); Tile(inside, part); return true; }
        if (inside.Length != 1) return false;
        var r = Seen(inside[0]);
        return Points(part).Count(p => In(p, r)) >= 15 && Take(inside[0], part);
    }

    /// <summary>Lets them connect to each other and to the edges of the part, so nothing shows in between.</summary>
    private static void Tile(IntPtr[] apps, RECT part) => Tile(apps, apps.Select(Seen).ToArray(), part);

    private static void Tile(IntPtr[] apps, RECT[] at, RECT part)
    {
        int border = _tall && part.Bottom - part.Top >= (Video().Bottom - Video().Top) * 1.7 ? Border(part) : int.MinValue / 2;
        for (int i = 0; i < at.Length; i++)
        {
            ref var r = ref at[i];
            if (Math.Abs(r.Left - part.Left) <= Close) r.Left = part.Left;
            if (Math.Abs(r.Right - part.Right) <= Close) r.Right = part.Right;
            if (Math.Abs(r.Top - part.Top) <= Close) r.Top = part.Top;
            if (Math.Abs(r.Bottom - part.Bottom) <= Close) r.Bottom = part.Bottom;
        }
        for (int i = 0; i < at.Length; i++)
            for (int j = 0; j < at.Length; j++)
            {
                if (i == j) continue;
                if (Math.Min(at[i].Right, at[j].Right) - Math.Max(at[i].Left, at[j].Left) > Close && Math.Abs(at[j].Top - at[i].Bottom) <= Close) at[i].Bottom = at[j].Top;
                if (Math.Min(at[i].Bottom, at[j].Bottom) - Math.Max(at[i].Top, at[j].Top) > Close && Math.Abs(at[j].Left - at[i].Right) <= Close) at[i].Right = at[j].Left;
            }
        for (int i = 0; i < at.Length; i++) // and that is where the two places meet
        {
            ref var r = ref at[i];
            if (Math.Abs(r.Top - border) <= Close) r.Top = border;
            if (Math.Abs(r.Bottom - border) <= Close) r.Bottom = border;
        }
        Put(apps, at);
    }

    private static void Put(IntPtr[] apps, RECT[] at)
    {
        for (int i = 0; i < apps.Length; i++)
            if (!IsZoomed(apps[i]) && !Near(Seen(apps[i]), at[i], 0)) Beside(apps[i], at[i]);
        foreach (var h in apps) { Square(h); Raise(h); }
        _beside = IntPtr.Zero; // it is not about one of them
        _filled = true; _empty = 0;
    }

    private static (IntPtr App, RECT At)[] _group = []; // the apps beside the video when it got the whole monitor
    private static RECT _groupPart;

    /// <summary>The video went to another place: the apps go along, as they were.</summary>
    private static void Along((IntPtr App, RECT At)[] group, RECT from, RECT to)
    {
        double k = (to.Bottom - to.Top) / (double)(from.Bottom - from.Top), m = (to.Right - to.Left) / (double)(from.Right - from.Left);
        Tile(group.Select(g => g.App).ToArray(), group.Select(g => new RECT
        {
            Left = to.Left + (int)Math.Round((g.At.Left - from.Left) * m), Right = to.Left + (int)Math.Round((g.At.Right - from.Left) * m),
            Top = to.Top + (int)Math.Round((g.At.Top - from.Top) * k), Bottom = to.Top + (int)Math.Round((g.At.Bottom - from.Top) * k),
        }).ToArray(), to);
    }

    /// <summary>False: it does not fit there, so it stays where it was.</summary>
    private static bool Take(IntPtr h, RECT part)
    {
        if (Near(Seen(h), part)) { _beside = h; GetWindowRect(h, out _besideAt); Square(h); }
        else if (Picker.Obstacle(h, part, _window, out _) is { } why) { Program.Log("not beside it: " + why.ToLower()); return false; }
        else if (!Fill(h, part)) return false;
        Raise(h);
        Picker.CloseOpen();
        return true;
    }

    /// <summary>An app has a smallest size that it does not always tell. One that would stick out goes back to where it was.</summary>
    private static bool Fill(IntPtr h, RECT part)
    {
        bool small = IsIconic(h), large = IsZoomed(h);
        GetWindowRect(h, out var old);
        var before = _beside; var beforeAt = _besideAt;
        int need = _need;
        bool all = _mode == Mode.Side && !_tall && Alone && part.Equals(Free()); // not the half of it
        if (all)
        {
            int least = 0;
            if (_shrink) Picker.Obstacle(h, part, _window, out least);
            _need = Smaller(least) ? least : 0;
            part = Free();
        }
        bool fits = Beside(h, part);
        // It did not tell how wide it has to be, but it is wider now.
        if (!fits && all && _besideAt.Right - _besideAt.Left is var wide && wide > part.Right - part.Left && Smaller(wide)) { _need = wide; fits = Beside(h, Free()); }
        if (_need != need) Program.Log(_need == 0 ? "the video at its full height" : $"the video makes room: {_need} beside it");
        if (fits) { Square(h); return true; } // at once, not only when Neat comes by
        Program.Log("it does not fit there");
        _need = need;
        (_beside, _besideAt) = (before, beforeAt);
        if (small) ShowWindow(h, 7); // minimized, without the focus
        else if (large) ShowWindow(h, 3);
        else SetWindowPos(h, IntPtr.Zero, old.Left, old.Top, old.Right - old.Left, old.Bottom - old.Top, NoZOrder | NoActivate);
        return false;
    }

    /// <summary>Shakes a window: no, that does not fit.</summary>
    private static void Nudge(IntPtr h) => ThreadPool.QueueUserWorkItem(_ =>
    {
        if (IsZoomed(h) || !GetWindowRect(h, out var r)) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (double t; (t = clock.Elapsed.TotalMilliseconds / 380) < 1; Thread.Sleep(8))
            SetWindowPos(h, IntPtr.Zero, r.Left + (int)(Math.Sin(t * Math.PI * 7) * (1 - t) * 14), r.Top, 0, 0, NoSize | NoZOrder | NoActivate);
        SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, 0, 0, NoSize | NoZOrder | NoActivate);
    });

    /// <summary>The app you see in this part now: not one behind it, and not a small one on a corner of it.</summary>
    private static IntPtr Shown(RECT part)
    {
        var there = Points(part).Select(p => GetAncestor(WindowFromPoint(p), 2)).GroupBy(h => h).MaxBy(g => g.Count())!;
        return there.Count() >= 22 && there.Key != _window && !IsShell(there.Key) && !Picker.Is(there.Key) && Usable(there.Key) && Picker.Choosable(there.Key) ? there.Key : IntPtr.Zero; // 22 of 36
    }

    private static IEnumerable<POINT> Points(RECT r)
    {
        const int n = 6;
        for (int i = 0; i < n * n; i++)
            yield return new POINT { X = r.Left + (r.Right - r.Left) * (2 * (i % n) + 1) / (2 * n), Y = r.Top + (r.Bottom - r.Top) * (2 * (i / n) + 1) / (2 * n) };
    }

    private static IntPtr[] _seen = []; // the apps you saw beside the browser just before it went fullscreen

    private static IntPtr[] SeenBeside(IntPtr browser)
    {
        var found = new List<IntPtr>();
        var page = Seen(browser);
        EnumWindows((h, _) =>
        {
            if (h == browser || !Usable(h) || !Picker.Choosable(h) || Topmost(h)) return true;
            var r = Seen(h);
            int x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2;
            if (r.Right - r.Left >= 200 && r.Bottom - r.Top >= 200 && !(x > page.Left && x < page.Right && y > page.Top && y < page.Bottom)
                && Points(r).Count(p => GetAncestor(WindowFromPoint(p), 2) == h) >= 22) found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found.ToArray();
    }

    /// <summary>What two videos above each other leave: between them, or below or above both.</summary>
    private static RECT Left(int a, int b) => Three ? CellAt(3 - a - b) : Left(VideoAt(a, b), VideoAt(b, a));

    private static RECT Left(RECT x, RECT y)
    {
        var r = Room();
        if (x.Top > y.Top) (x, y) = (y, x);
        int above = x.Top - r.Top, between = y.Top - x.Bottom, below = r.Bottom - y.Bottom;
        if (above >= between && above >= below) r.Bottom = x.Top;
        else if (between >= below) { r.Top = x.Bottom; r.Bottom = y.Top; }
        else r.Top = y.Bottom;
        return r;
    }

    /// <summary>The same with two videos above each other, for the part they leave.</summary>
    private static void FillLeft(IntPtr with, IntPtr[] first, bool keys)
    {
        RECT left;
        for (int i = 0; i < 40 && _partners.Length == 1 && (OtherSlot() == _slot || OtherSlot() < 0); i++) Thread.Sleep(25); // the other one still makes way
        lock (Lock)
        {
            if (_mode != Mode.Side || !_tall || _partners.Length != 1 || !RoomFor(3) || OtherSlot() < 0 || OtherSlot() == _slot) return;
            _beside = IntPtr.Zero;
            left = Left(_slot, OtherSlot());
            if (Usable(with) && Take(with, left) || Sit(first, left)) return;
        }
        Choose(left, first, keys);
    }

    private static RECT _asked; // the part the choice is for
    private static bool _askedHalf;

    private static void Choose(RECT part, IntPtr[] first, bool keys = false, bool half = false) { _asked = part; _askedHalf = half; Picker.Open(part, _window, first, keys, Tabs, (h, tab) =>
    {
        if (tab != 0)
        {
            Program.Log("a tab chosen");
            _expected = Environment.TickCount64 + 5000; // its window comes: see NewWindows
            Changed?.Invoke("tab", tab.ToString());
            return true;
        }
        lock (Lock)
        {
            if (_mode != Mode.Side) return true;
            if (!IsWindow(h) || !Fill(h, half ? part : Space() ?? part)) return false;
            _gone = IntPtr.Zero;
        }
        ToFront(h);
        return true;
    }); }

    // ---------- a new window ----------

    private static readonly HashSet<IntPtr> _known = []; // the windows that were in sight already; one that comes back from the taskbar counts as new
    private static readonly List<(IntPtr Window, long Since, bool Dragged)> _fresh = [];
    private static long _expected; // until then, a window with the tab you chose comes

    /// <summary>An app you open on this monitor fills the space beside the video, instead of lying half over the video.</summary>
    private static void NewWindows()
    {
        bool down = (GetAsyncKeyState(1) & 0x8000) != 0;
        long now = Environment.TickCount64;
        var there = new HashSet<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            there.Add(h);
            if (_known.Add(h) && h != _beside && h != _gone && !Marked(h) && (GetWindowLong(h, -16) & 0x40000) != 0) _fresh.Add((h, now, down)); // one that can have another size
            return true;
        }, IntPtr.Zero);
        _known.IntersectWith(there);
        if (_fresh.Count == 0 || down) return;
        foreach (var f in _fresh.Where(f => now - f.Since >= 250).ToArray())
        {
            bool expected = now < _expected || Quiet; // a desktop that is not shown has no window in front
            if ((!Picker.Choosable(f.Window) || !expected && GetForegroundWindow() != f.Window) && now - f.Since < 3000) continue; // still opening: no title yet, or not in front
            _fresh.Remove(f);
            if (f.Window == _beside) continue;
            if (Space() is not { } all || !Usable(f.Window) || !Picker.Choosable(f.Window) || Borderless(f.Window) && ClassName(f.Window) == "Chrome_WidgetWin_1") continue;
            if (!expected && (GetForegroundWindow() != f.Window || _partner != IntPtr.Zero && _window > _partner)) continue;
            // With apps in all of it, it stays where it opened.
            if ((expected && _askedHalf ? _asked : Hole(all, f.Window) ?? (expected ? all : null)) is not { } part) continue;
            var r = Seen(f.Window);
            int x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2;
            if (f.Dragged && !(x >= part.Left && x < part.Right && y >= part.Top && y < part.Bottom)) continue; // a tab pulled off to somewhere else
            if (!expected && (r.Right - r.Left < (part.Right - part.Left) * .5 || r.Bottom - r.Top < (part.Bottom - part.Top) * .5)) continue; // a small one: a question, a sign-in
            _expected = 0;
            Program.Log("a new window beside it");
            Take(f.Window, part);
        }
    }

    private static void Know()
    {
        _known.Clear(); _fresh.Clear(); _expected = 0;
        EnumWindows((h, _) => { if (IsWindowVisible(h) && !IsIconic(h)) _known.Add(h); return true; }, IntPtr.Zero);
    }

    // ---------- the free space is empty again ----------

    private static bool _filled;    // something is, or was until now, in the free space
    private static int _empty;      // how many times in a row nothing was there
    private static long _calm;      // not before this moment: windows are still finding their place
    private static IntPtr _gone;    // the app that was minimized
    private static bool _goneHalf;  // and it did not have all of it
    private static IntPtr _front;   // the window in front before the choice opened

    /// <summary>The part beside the video, or with two above each other the part they leave; nothing when there is none.</summary>
    private static RECT? Space()
    {
        if (_mode != Mode.Side) return null;
        if (_partners.Length == 0) return _slot == 2 ? null : Free();
        if (!_tall || _partners.Length != 1 || !RoomFor(3) || GetWindowRgnBox(_partner, out var box) == 0) return null;
        return Left(Cell(), new RECT { Left = _whole.Left + box.Left, Top = _whole.Top + box.Top, Right = _whole.Left + box.Right, Bottom = _whole.Top + box.Bottom });
    }

    private static bool Nothing(IntPtr root) => root == _window || IsShell(root) || root == GetDesktopWindow();

    /// <summary>Whether you see little more than black or the desktop there. other: the choice of another video's helper is there.</summary>
    private static bool IsEmpty(RECT part, out bool other)
    {
        int none = 0;
        other = false;
        foreach (var at in Points(part))
        {
            var root = GetAncestor(WindowFromPoint(at), 2);
            if (Nothing(root)) none++;
            else if (Title(root) == "Side Video picker") other = true;
        }
        return none >= 25; // of 36
    }

    /// <summary>The app beside the video was closed, minimized or moved away: the choice comes back, once.</summary>
    private static void Emptied()
    {
        if (Space() is not { } part) { _filled = false; _empty = 0; return; }
        if (Picker.IsOpen)
        {
            _filled = false; _empty = 0;
            // Another window came to the front there, from the taskbar, Alt+Tab or Start: that is the choice.
            if (_gone != IntPtr.Zero && Usable(_gone)) { Picker.CloseOpen(); return; }
            var front = GetForegroundWindow();
            if (front == _front || front == _window || IsShell(front) || Picker.Is(front) || !Usable(front)) return;
            _front = front;
            var r = Seen(front);
            int x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2;
            if (_askedHalf) part = _asked;
            if (x >= part.Left && x < part.Right && y >= part.Top && y < part.Bottom && !Take(front, part)) Picker.CloseOpen(); // it does not fit, but you want to see it
            return;
        }
        _front = GetForegroundWindow();
        if (Cloaked(_window) || Environment.TickCount64 < _calm || (GetAsyncKeyState(1) & 0x8000) != 0) return; // another desktop; dragging
        if (_gone != IntPtr.Zero && Usable(_gone))
        {
            // Back from the taskbar: exactly in its place again, and over the video's window. Some apps come back a little larger.
            var back = _gone;
            _gone = IntPtr.Zero; _filled = true; _empty = 0;
            if (_goneHalf && Hole(part, back) is { } half) Beside(back, half);
            else if (!_shrink || !Fill(back, part)) Beside(back, part);
            Raise(back);
            return;
        }
        bool went = _beside != IntPtr.Zero && !Usable(_beside); // whatever shows there now, the app you chose does not
        var hole = Hole(part);
        bool other = false, empty = hole is { } rest && (IsEmpty(rest, out other) || went);
        if (went) { if (empty) _filled = true; else _beside = IntPtr.Zero; }
        if (other) { _filled = false; _empty = 0; return; }
        if (!empty) { _filled = true; _empty = 0; return; }
        if (!_filled || ++_empty < 3) return; // an app that starts again is back by then
        _filled = false; _empty = 0;
        _gone = _beside != IntPtr.Zero && IsWindow(_beside) && (IsIconic(_beside) || !IsWindowVisible(_beside)) ? _beside : IntPtr.Zero;
        _goneHalf = !hole!.Value.Equals(part);
        _beside = IntPtr.Zero; _need = 0;
        if (_partner != IntPtr.Zero && _window > _partner) return; // the other video's helper does it
        Program.Log("nothing beside it any more");
        ThreadPool.QueueUserWorkItem(_ => ChooseAgain());
    }

    /// <summary>now: the app that is there; it stays there when you choose nothing.</summary>
    private static void ChooseAgain(IntPtr with = default, bool keys = false)
    {
        RECT part;
        bool half;
        lock (Lock)
        {
            if (Picker.IsOpen || Space() is not { } now) return;
            part = with == IntPtr.Zero ? Hole(now) ?? now : now;
            half = !part.Equals(now);
            if (with == IntPtr.Zero) _beside = IntPtr.Zero;
            if (_still && _partners.Length == 0) { _still = false; Put(); } // nothing left to stay still for
        }
        TabsCame.Reset();
        Changed?.Invoke("tabs", "");
        Choose(part, with == IntPtr.Zero ? [] : [with], keys, half);
    }

    /// <summary>A click on the empty part opens the choice. True: the click is not for the window there.</summary>
    public static bool ClickEmpty(int x, int y)
    {
        if (Picker.IsOpen || Space() is not { } all || !In(new POINT { X = x, Y = y }, all) || Hole(all) is not { } part || x < part.Left || x >= part.Right || y < part.Top || y >= part.Bottom) return false;
        var under = GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), 2);
        if (!Nothing(under) || !IsEmpty(part, out _)) return false;
        if (_partner == IntPtr.Zero || _window < _partner) ThreadPool.QueueUserWorkItem(_ => ChooseAgain());
        return under == _window;
    }

    /// <summary>A window dragged to the outer edge of the free space fills it (Windows itself would take half of it).</summary>
    private static void Dragged(IntPtr h)
    {
        if (h == _window || !Alone || _slot == 2 || Marked(h) || !GetCursorPos(out var p) || MonitorFromWindow(h, 2) != _monitor) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(250); // Windows snaps it first
            lock (Lock)
            {
                if (_mode != Mode.Side || !IsWindow(h) || IsZoomed(h)) return;
                var free = Free();
                bool edge = _tall ? !_far && p.Y >= free.Bottom - 15 : p.Y >= free.Top && p.Y < free.Bottom && (_far ? p.X >= free.Left - 5 && p.X <= free.Left + 15 : p.X >= free.Right - 15 && p.X <= free.Right + 5);
                if (edge && Hole(free, h) is { } part) Fill(h, part);
            }
        });
    }

    // ---------- the other window stays over the video's window ----------

    private static readonly HashSet<IntPtr> _square = [];
    private static (IntPtr, RECT) _tried;

    /// <summary>
    /// The app you see beside the video fills that part exactly, without round corners and without the thin
    /// line Windows draws around it: so nothing of the background shows, as with a maximized window.
    /// </summary>
    private static void Neat()
    {
        if (Space() is not { } part || Picker.IsOpen || (GetAsyncKeyState(1) & 0x8000) != 0 || Environment.TickCount64 - _placed < 600) return;
        var apps = Apps(part);
        bool more = Filled(apps, part);
        var h = more ? IntPtr.Zero : Shown(part);
        foreach (var old in _square.Where(x => x != h && !(more && apps.Contains(x)) && !(Usable(x) && Near(Seen(x), part, 60))).ToArray()) Round(old);
        if (more)
        {
            foreach (var app in apps) Square(app);
            var now = string.Join(" ", apps.Order().Select(x => (x, Seen(x).Left, Seen(x).Top, Seen(x).Right, Seen(x).Bottom)));
            if (now == _tiled) return;
            Tile(apps, part);
            _tiled = string.Join(" ", apps.Order().Select(x => (x, Seen(x).Left, Seen(x).Top, Seen(x).Right, Seen(x).Bottom)));
            return;
        }
        if (h == IntPtr.Zero) return;
        var seen = Seen(h);
        if (!Near(seen, part, 60)) return;
        Square(h);
        if (Near(seen, part, 0)) { Maximize(h, part); return; }
        if (IsZoomed(h) || _tried.Equals((h, seen))) return;
        _tried = (h, seen); // an app with a smallest size of its own: once
        Beside(h, part);
    }

    private static string _tiled = "";
    private static readonly HashSet<IntPtr> _maxed = [];

    /// <summary>
    /// Really maximized, when the work area is exactly that part: so without the line around it, as you know it. Once:
    /// one you make smaller yourself stays so. The focus stays where it was.
    /// </summary>
    private static void Maximize(IntPtr h, RECT part)
    {
        if (IsZoomed(h) || _maxed.Contains(h) || IsHungAppWindow(h)) return;
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(_monitor, ref info) || !Near(info.Work, part, 0)) return; // Windows would give it more than this part
        _maxed.Add(h);
        var front = GetForegroundWindow();
        ShowWindow(h, 3); // SW_MAXIMIZE; there is none without the focus
        if (front != h && front != IntPtr.Zero && GetForegroundWindow() != front) Focus(front);
        Program.Log(IsZoomed(h) ? "maximized beside it" : "not maximized");
    }

    private static void Square(IntPtr h)
    {
        int none = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
        DwmSetWindowAttribute(h, 34, ref none, 4); // DWMWA_BORDER_COLOR; every time, an app can set its own again
        if (!_square.Add(h)) return;
        int no = 1, result = DwmSetWindowAttribute(h, 33, ref no, 4); // DWMWA_WINDOW_CORNER_PREFERENCE
        Program.Log(result == 0 ? "square corners" : $"round corners stay: {result:x}");
    }

    private static void Round() { foreach (var h in _square.ToArray()) Round(h); }
    private static void Round(IntPtr h)
    {
        _square.Remove(h); _maxed.Remove(h);
        if (!IsWindow(h)) return;
        int usual = 0, line = -1; // DWMWA_COLOR_DEFAULT
        DwmSetWindowAttribute(h, 33, ref usual, 4);
        DwmSetWindowAttribute(h, 34, ref line, 4);
    }

    private static bool Cloaked(IntPtr h) => DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0;

    public static bool IsOver(IntPtr h, IntPtr under)
    {
        for (var x = GetWindow(under, 3); x != IntPtr.Zero; x = GetWindow(x, 3)) if (x == h) return true; // GW_HWNDPREV: upwards
        return false;
    }

    /// <summary>Over the video's window, without the focus. Always on top for a moment is the only way Windows always allows.</summary>
    private static void Raise(IntPtr h)
    {
        if (!_fits || !Usable(h) || IsOver(h, _window)) return;
        SetWindowPos(h, AlwaysOnTop, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
        NotOnTop(h);
    }

    private static bool Usable(IntPtr h) => h != IntPtr.Zero && IsWindow(h) && !Marked(h) && IsWindowVisible(h) && !IsIconic(h) && MonitorFromWindow(h, 2) == _monitor;

    /// <summary>Remembers what lies over the video, the lowest first, while something else has the focus.</summary>
    private static void Remember()
    {
        if (!_fits || _cut || _mode != Mode.Side || GetForegroundWindow() == _window) return;
        var over = new List<IntPtr>();
        for (var h = GetWindow(_window, 3); h != IntPtr.Zero; h = GetWindow(h, 3))
            if (Usable(h) && (!Topmost(h) || _lifted.Contains(h)) && !IsShell(h) && !Cloaked(h) && !OnVideo(h)) over.Add(h);
        _over = over.ToArray();
    }

    /// <summary>A window on the video itself: a click on the video puts that away, like everywhere in Windows.</summary>
    private static bool OnVideo(IntPtr h)
    {
        RECT a = Seen(h), v = Video();
        return Math.Min(a.Right, v.Right) - Math.Max(a.Left, v.Left) > 40 && Math.Min(a.Bottom, v.Bottom) - Math.Max(a.Top, v.Top) > 40;
    }

    /// <summary>The video went to the other side: windows that were in the free space there no longer lie over it.</summary>
    private static void Uncover()
    {
        _over = [];
        if (!_fits) return;
        for (var h = GetWindow(_window, 3); h != IntPtr.Zero; h = GetWindow(h, 3))
            if (h != _beside && Usable(h) && !Topmost(h) && !IsShell(h) && !Cloaked(h) && OnVideo(h))
            {
                SetWindowPos(_window, IntPtr.Zero, 0, 0, 0, 0, NoMove | NoSize | NoActivate | NoSendChanging); // above the normal windows
                return;
            }
    }

    private static volatile IntPtr[] _lifted = [];

    /// <summary>
    /// Just before the video gets the focus: the windows over it are always on top for a moment, so the video's window
    /// does not cover them for even one frame. Hurry ends it.
    /// </summary>
    private static void Lift()
    {
        if (_cut) return; // it covers nothing
        Remember();
        var lift = _over.Append(_beside).Distinct().Where(h => Usable(h) && !IsHungAppWindow(h) && (!Topmost(h) || _lifted.Contains(h))).ToArray();
        _lifted = _lifted.Union(lift).ToArray();
        foreach (var h in lift) SetWindowPos(h, AlwaysOnTop, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
    }

    private static void Drop()
    {
        foreach (var h in _lifted) if (IsWindow(h)) NotOnTop(h);
        _lifted = [];
    }

    /// <summary>Windows puts the video's window above all others when it gets the focus: those go over it again.</summary>
    private static void StayBelow()
    {
        if (!_fits || _cut || _mode != Mode.Side) return;
        foreach (var h in _over) Raise(h);
        Raise(_beside);
    }

    // ---------- no flicker ----------

    /// <summary>
    /// When Chrome loses the focus to a window on the same monitor, it makes its fullscreen window a pixel smaller than
    /// the monitor: visible as a jump before Check can correct it. It does not when the focus goes to another monitor. So
    /// the focus makes a step in between, over an invisible window of ours on another monitor, before the click reaches
    /// the window beside the video. When Chrome gets the focus it always takes the whole monitor: see Hurry.
    /// </summary>
    private static void Step()
    {
        if (_step == IntPtr.Zero || IsHungAppWindow(_window) || IsHungAppWindow(GetForegroundWindow())) return;
        // Together with Chrome's input: then Chrome handles losing the focus before this returns.
        Focus(_step);
    }

    /// <summary>Windows only lets the program in front pass on the focus: ask it together with that one.</summary>
    private static void Focus(IntPtr h)
    {
        uint me = GetCurrentThreadId(), front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool attached = front != 0 && front != me && AttachThreadInput(me, front, true);
        SetForegroundWindow(h);
        if (attached) AttachThreadInput(me, front, false);
    }

    private static readonly AutoResetEvent Gains = new(false);

    /// <summary>
    /// After a click on the video: ends Lift when Chrome is done with getting the focus. With the smaller window, Chrome
    /// takes the whole monitor then; looking all the time puts it back as soon as possible.
    /// </summary>
    private static void Hurry()
    {
        while (_mode != Mode.Off)
        {
            if (!Gains.WaitOne(1000)) continue;
            var until = System.Diagnostics.Stopwatch.StartNew();
            while (until.ElapsedMilliseconds < 200 && _mode == Mode.Side)
            {
                if (_fits) { do Thread.Sleep(350); while (Gains.WaitOne(0)); break; }
                else if (GetWindowRect(_window, out var r) && !r.Equals(Video())) Check();
                else Thread.SpinWait(200);
            }
            Drop();
        }
    }

    private static bool _swallow; // the button that went down on the empty part comes up

    private static IntPtr Click(int code, IntPtr message, ref MSLLHOOKSTRUCT m)
    {
        if (code == 0 && message == 0x0201 && _mode == Mode.Side && ClickEmpty(m.At.X, m.At.Y)) { _swallow = true; return 1; }
        if (code == 0 && message == 0x0202 && _swallow) { _swallow = false; return 1; }
        if (code == 0 && (message is 0x0201 or 0x0204 or 0x0207) && _mode == Mode.Side) // a button goes down
        {
            var under = GetAncestor(WindowFromPoint(m.At), 2);
            var front = GetForegroundWindow();
            if (under == _window && (_fits || front != _window)) { if (_fits) Lift(); Gains.Set(); }
            else if (under != IntPtr.Zero && under != front && front == _window && Alone && MonitorFromWindow(under, 2) == _monitor
                && (GetWindowLong(under, -20) & 0x08000000) == 0) Step(); // not for our choice of windows, which takes no focus
        }
        return CallNextHookEx(IntPtr.Zero, code, message, ref m);
    }

    /// <summary>The focus to a window beside the video; on the thread that owns the window in between.</summary>
    private static void ToFront(IntPtr h) => PostThreadMessage(_thread, GiveFocus, h, IntPtr.Zero);

    private static IntPtr MakeStep()
    {
        var other = System.Windows.Forms.Screen.AllScreens.Select(s => s.Bounds)
            .Where(b => b.Left != _whole.Left || b.Top != _whole.Top).Select(b => (System.Drawing.Rectangle?)b).FirstOrDefault();
        if (other is not { } at) return IntPtr.Zero; // one monitor: there is no way around it
        var h = CreateWindowEx(0x80000 | 0x80, "Static", "Side Video focus", 0x80000000, at.Left + at.Width / 2, at.Top + at.Height / 2, 1, 1, // layered, tool window; popup
            IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        SetLayeredWindowAttributes(h, 0, 0, 2);
        ShowWindow(h, 8); // not visible from the start: that would take the focus from the video
        return h;
    }

    private static RECT Seen(IntPtr h) => DwmGetWindowAttribute(h, 9, out RECT r, Marshal.SizeOf<RECT>()) == 0 ? r : default;

    private static bool Near(RECT a, RECT b, int by = 12) =>
        Math.Abs(a.Left - b.Left) <= by && Math.Abs(a.Top - b.Top) <= by && Math.Abs(a.Right - b.Right) <= by && Math.Abs(a.Bottom - b.Bottom) <= by;

    /// <summary>Lets go: the taskbar comes back, and a window that is still fullscreen covers the monitor again.</summary>
    public static void Release()
    {
        IntPtr window, beside;
        RECT at, free;
        bool side, two;
        Drop();
        lock (Lock)
        {
            if (_mode == Mode.Off) return;
            side = _mode == Mode.Side; at = Cell(); free = Free();
            if (Three) at.Bottom = Math.Min(at.Bottom, _whole.Bottom - Foot); // the taskbar is there again then
            beside = Alone && _beside != IntPtr.Zero && Usable(_beside) && Near(Seen(_beside), free) ? _beside : IntPtr.Zero;
            Round();
            _partners = FindPartners(); // one can have come or gone just now
            _mode = Mode.Off;
            Unmark(_window);
            two = FindPartners().Length > 0; // asked after taking away our own mark: of two that stop together, one puts all back
            if (_cut) { Shape(); }
            _partners = []; _still = false;
            Bar.Set(null, default, "", "", false);
            Strip.Set(null, IntPtr.Zero); Melt.Set(null, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero);
            _barUp = false;
            Picker.CloseOpen();
            if (IsWindow(_window))
            {
                NotOnTop(_window);
                if (Borderless(_window) && !IsIconic(_window)) Place(_window, _whole, NotTopmost);
            }
            window = _last = _window;
            _window = IntPtr.Zero;
            Taskbar.Show(two);
            PostThreadMessage(_thread, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
        }
        // Chrome is still leaving fullscreen: make sure it does not stay above everything.
        for (int i = 0, clear = 0; i < 40 && clear < (Curtain.IsUp ? 1 : 6) && IsWindow(window); i++)
        {
            if (Topmost(window)) { NotOnTop(window); clear = 0; } else clear++;
            Thread.Sleep(25);
        }
        if (Topmost(window)) Program.Log("still always on top");
        Taskbar.Finish(); // the extension puts Chrome's window back where it was, which needs the whole work area
        bool placed = side && StandAt(window, beside, at, free, !two);
        Program.Log(placed ? "off, the window where the video was" : "off");
        Changed?.Invoke("off", placed ? "placed" : "");
    }

    /// <summary>
    /// Out of fullscreen, Chrome's window goes exactly where the video was, so nothing else has to move. The taskbar is back
    /// then, unless another video is there: both windows end above it.
    /// </summary>
    private static bool StandAt(IntPtr window, IntPtr beside, RECT at, RECT free, bool taskbar)
    {
        for (int i = 0; i < 60 && IsWindow(window) && Borderless(window); i++) Thread.Sleep(25);
        if (!IsWindow(window) || Borderless(window) || IsIconic(window)) return false;
        Thread.Sleep(80); // Chrome still gives it the size of before
        if (taskbar)
        {
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(_monitor, ref info);
            at = Within(at, info.Work); free = Within(free, info.Work);
        }
        if (taskbar)
        {
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(_monitor, ref info);
            var low = new List<IntPtr>();
            EnumWindows((h, _) =>
            {
                if (h == window || h == beside || !Usable(h) || IsShell(h) || Cloaked(h) || IsZoomed(h) || Borderless(h) || !Picker.Choosable(h)) return true;
                var r = Seen(h);
                if (info.Work.Bottom < _whole.Bottom && Math.Abs(r.Bottom - _whole.Bottom) <= 12 && r.Top < info.Work.Bottom - 200) low.Add(h);
                return true;
            }, IntPtr.Zero);
            foreach (var h in low) { var r = Seen(h); r.Bottom = info.Work.Bottom; Beside(h, r); }
        }
        lock (Lock)
        {
            Beside(window, at);
            if (beside != IntPtr.Zero && IsWindow(beside)) Beside(beside, free);
            _beside = IntPtr.Zero;
        }
        return true;

        static RECT Within(RECT r, RECT work)
        {
            var part = new RECT { Left = Math.Max(r.Left, work.Left), Top = Math.Max(r.Top, work.Top), Right = Math.Min(r.Right, work.Right), Bottom = Math.Min(r.Bottom, work.Bottom) };
            // A taskbar takes little. More than that is a work area that was not put back yet.
            return part.Right - part.Left < (r.Right - r.Left) * .7 || part.Bottom - part.Top < (r.Bottom - r.Top) * .7 ? r : part;
        }
    }

    // ---------- Win + arrows ----------

    private static IntPtr Key(int code, IntPtr message, ref KBDLLHOOKSTRUCT k)
    {
        int vk = (int)k.Vk;
        if (code == 0 && vk is 0x0D or >= 0x25 and <= 0x28 && Picker.TakesKeys && message is 0x0100 && GetForegroundWindow() == _window
            && !new[] { 0x5B, 0x5C, 0x10, 0x11, 0x12 }.Any(Held))
        {
            _swallowed = vk;
            Picker.Press(vk);
            return 1;
        }
        if (code == 0 && vk == 0x0D && _swallowed == vk) { if (message is 0x0101 or 0x0105) _swallowed = 0; return 1; }
        if (code == 0 && vk == 0x1B && (message is 0x0100 or 0x0104) && Picker.IsOpen && MonitorFromWindow(GetForegroundWindow(), 2) == _monitor) // Esc closes the choice, not the video; on another monitor it is for the app there
        {
            _swallowed = vk;
            ThreadPool.QueueUserWorkItem(_ => Picker.CloseOpen());
            return 1;
        }
        if (code == 0 && vk == 0x1B && _swallowed == vk) { if (message is 0x0101 or 0x0105) _swallowed = 0; return 1; }
        if (code == 0 && vk == 0x1B && message is 0x0100 && _fits && _mode != Mode.Off && !Curtain.IsUp && GetForegroundWindow() == _window) CoverOut(); // it leaves fullscreen
        if (code == 0 && (vk is 0x5B or 0x5C) && _mask && (message is 0x0101 or 0x0105))
        {
            _mask = false; // the key-up that follows is let through
            Tap(0xE8);
            LetGo((byte)vk);
            return 1;
        }
        if (code == 0 && vk is >= 0x25 and <= 0x28) // left, up, right, down
        {
            bool down = message is 0x0100 or 0x0104;
            if (!down && _swallowed == vk) { _swallowed = 0; return 1; }
            bool win = Held(0x5B) || Held(0x5C), other = Held(0x10) || Held(0x11) || Held(0x12);
            if (down && win && !other && Wants(vk))
            {
                if (_swallowed != vk) ThreadPool.QueueUserWorkItem(_ => Arrow(vk)); // once, not while it repeats
                _swallowed = vk;
                // Windows saw only the Win key now, and would open Start when it is let go: an unused key prevents that.
                // When the Win key was let go before this, that comes too late: then Key does it at the key-up.
                _mask = true;
                Tap(0xE8);
                return 1;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, ref k);

        static bool Held(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    }

    /// <summary>Whether the arrow is for us: the video is in front, or another window there goes to the free space.</summary>
    private static bool Wants(int vk)
    {
        var front = GetForegroundWindow();
        if (front == _window) return _mode != Mode.Off;
        return _mode == Mode.Side && Alone && _slot != 2 && MonitorFromWindow(front, 2) == _monitor && !IsShell(front) && !Marked(front)
            && (vk == Away || vk == Toward && Shown(Free()) == front);
    }

    private static int Away => _tall ? (_far ? 0x26 : 0x28) : _far ? 0x25 : 0x27;   // the arrow from the video to the free space
    private static int Toward => _tall ? (_far ? 0x28 : 0x26) : _far ? 0x27 : 0x25;

    /// <summary>app: as if the app beside the video is in front, for tests.</summary>
    public static void Arrow(int vk, bool app = false)
    {
        lock (Lock)
        {
            if (_mode == Mode.Off) return;
            var front = GetForegroundWindow();
            if (front != _window && !Quiet || app)
            {
                if (vk == Away) { if (!app && !Take(front, Free())) Nudge(front); return; }
                app = true;
            }
        }
        // The app goes to where the video is: they change places.
        if (app) { Act(_far ? Do.Near : Do.Far); return; }
        var what = (_tall, vk) switch
        {
            (false, 0x25) => Do.Near,
            (false, 0x27) => Do.Far,
            (false, 0x26) => Do.Whole,
            (false, _) => _mode == Mode.Whole ? Here() : Do.Leave,
            // On a tall monitor up and down move the video; the same arrow again is the whole monitor, or the end.
            // With another video there, the middle comes in between.
            (true, 0x26) => _mode == Mode.Side && _slot == 0 ? Do.Whole : _mode == Mode.Side && _far && Middle() ? Do.Middle : Do.Near,
            (true, 0x28) => _mode == Mode.Side && _far ? Do.Leave : _mode == Mode.Side && _slot == 0 && Middle() ? Do.Middle : Do.Far,
            _ => Do.Nothing,
        };
        Act(what, true);
    }

    private static bool Middle() => _partners.Length > 0 && RoomFor(3);

    private static Do Here() => _slot == 2 ? Do.Middle : _far ? Do.Far : Do.Near;

    private enum Do { Nothing, Near, Far, Middle, Whole, Leave }

    private static void Act(Do what, bool keys = false)
    {
        string? tell = null;
        var leave = IntPtr.Zero;
        int from = -1;
        IntPtr with;
        bool along = false;
        lock (Lock)
        {
            if (_mode == Mode.Off) return;
            if (_mode == Mode.Side && what == Here() && what != Do.Nothing)
            {
                // It is there already: you want something else beside it.
                var there = Space() is { } part ? Shown(part) : IntPtr.Zero;
                ThreadPool.QueueUserWorkItem(_ => ChooseAgain(there, keys));
                return;
            }
            // Only an app you see beside it goes along; from the whole monitor, the one you saw before that.
            with = _mode != Mode.Side ? GetWindowRect(_beside, out var now) && Near(now, _besideAt) ? _beside : IntPtr.Zero : Space() is { } space ? Shown(space) : IntPtr.Zero;
            (IntPtr App, RECT At)[] group = [];
            RECT groupPart = _groupPart;
            if (_mode != Mode.Side) group = _group.Where(g => Usable(g.App) && Near(Seen(g.App), g.At)).ToArray();
            else if (with == IntPtr.Zero && Alone && Space() is { } here && Apps(here) is var apps && Filled(apps, here)) { group = apps.Select(h => (h, Seen(h))).ToArray(); groupPart = here; }
            if (group.Length < 2) group = [];
            if (_fits && (_partners.Length == 0 || !_tall || Three) && what is not (Do.Nothing or Do.Leave) && (what == Do.Whole ? _mode != Mode.Whole : _mode == Mode.Whole || what != Here()))
            {
                RECT old = _mode == Mode.Side ? Video() : Centre();
                int goes = what == Do.Middle ? 2 : what == Do.Far ? 1 : 0;
                // Another video there comes to our place.
                var swap = what != Do.Whole && _mode == Mode.Side ? PartnerAt(goes) : IntPtr.Zero;
                Curtain.Show(_whole, old, what == Do.Whole ? Centre() : VideoAt(goes, -1), _mode == Mode.Whole, () => true, Others().Where(o => o.Item1 != swap).ToArray(), null,
                    swap == IntPtr.Zero ? null : (VideoAt(goes, -1), old));
            }
            if (what == Do.Leave) CoverOut();
            switch (what)
            {
                case Do.Near or Do.Far or Do.Middle: from = _mode == Mode.Side ? _slot : -1; _still = false; _slot = what == Do.Middle ? 2 : what == Do.Far ? 1 : 0; _mode = Mode.Side; tell = "side"; Uncover(); break;
                case Do.Whole: if (_mode == Mode.Side) { _group = group; _groupPart = groupPart; _beside = with; GetWindowRect(with, out _besideAt); } _mode = Mode.Whole; _over = []; tell = "whole"; break;
                case Do.Leave: leave = _window; break;
            }
            if (tell != null) Mark(true, from);
            if (tell == "side")
            {
                Taskbar.Hide(_monitor, Area(), _window, KeepTaskbar); Put();
                if (group.Length > 0 && Alone && Space() is { } to) { Along(group, groupPart, to); _placed = Environment.TickCount64; along = true; }
            }
            else if (tell == "whole") { Picker.CloseOpen(); Shape(); Place(_window, _whole, NotTopmost); NotOnTop(_window); Taskbar.Show(_partner != IntPtr.Zero); }
        }
        if (tell != null) { Program.Log($"{tell} {Side}"); Tell(tell); }
        if (tell == "side" && !along) FillFree(with, with == IntPtr.Zero ? [] : [with], keys);
        if (leave != IntPtr.Zero)
        {
            // Esc straight to the browser's window; Check sees it leave fullscreen.
            PostMessage(leave, 0x0100, 0x1B, 0x00010001);
            PostMessage(leave, 0x0101, 0x1B, unchecked((nint)0xC0010001));
        }
    }

    /// <summary>Puts a normal window on a part of the monitor. False: it is larger than that, or did not move.</summary>
    private static bool Beside(IntPtr h, RECT part)
    {
        if (IsIconic(h)) ShowWindow(h, 9); // restore, so it can move
        else if (IsZoomed(h)) { ShowWindow(h, 4); _maxed.Remove(h); } // SW_SHOWNOACTIVATE: restored, without the focus
        // Windows have invisible borders: the visible edge has to land on the part. Windows gives the visible edge of a
        // window that just moved a moment late, so wait for a border that can be right.
        var border = new RECT();
        for (int i = 0; i < 10; i++)
        {
            if (!GetWindowRect(h, out var outer) || DwmGetWindowAttribute(h, 9, out RECT seen, Marshal.SizeOf<RECT>()) != 0) break;
            var b = new RECT { Left = seen.Left - outer.Left, Top = seen.Top - outer.Top, Right = outer.Right - seen.Right, Bottom = outer.Bottom - seen.Bottom };
            if (new[] { b.Left, b.Top, b.Right, b.Bottom }.All(x => x is >= 0 and <= 30)) { border = b; break; }
            Thread.Sleep(20);
        }
        int x = part.Left - border.Left, y = part.Top - border.Top;
        int w = part.Right + border.Right - x, height = part.Bottom + border.Bottom - y;
        for (int i = 0; i < 2; i++) // twice: a monitor with another scale can change the size
            SetWindowPos(h, IntPtr.Zero, x, y, w, height, NoZOrder | NoActivate);
        GetWindowRect(h, out var now);
        _beside = h; _besideAt = now;
        _placed = Environment.TickCount64;
        ThreadPool.QueueUserWorkItem(_ => Straighten(h, part, now));
        Program.Log($"beside: asked {x},{y} {w}x{height}, is {now.Left},{now.Top} {now.Right - now.Left}x{now.Bottom - now.Top}");
        return now.Right - now.Left <= w + 12 && now.Bottom - now.Top <= height + 12 && Math.Abs(now.Left - x) <= 40 && Math.Abs(now.Top - y) <= 40;
    }

    private static long _placed;

    /// <summary>Before this program stops: Straighten is done.</summary>
    public static void Settle() { if (Environment.TickCount64 - _placed is >= 0 and < 450 and var since) Thread.Sleep((int)(450 - since)); }

    /// <summary>
    /// A window that was maximized, or was still opening, had other borders while it was placed: then a strip of the
    /// background stays in sight. So once more, when Windows is done.
    /// </summary>
    private static void Straighten(IntPtr h, RECT part, RECT put)
    {
        Thread.Sleep(350);
        lock (Lock)
        {
            if (!IsWindow(h) || IsZoomed(h) || IsIconic(h) || !GetWindowRect(h, out var outer) || !outer.Equals(put)) return; // moved since: by you, or by the helper of another video
            var seen = Seen(h);
            if (!Near(seen, part, 60) || Near(seen, part, 0)) return; // moved away, or it has a smallest size; or it is right
            int l = seen.Left - outer.Left, t = seen.Top - outer.Top, r = outer.Right - seen.Right, b = outer.Bottom - seen.Bottom;
            SetWindowPos(h, IntPtr.Zero, part.Left - l, part.Top - t, part.Right - part.Left + l + r, part.Bottom - part.Top + t + b, NoZOrder | NoActivate);
            GetWindowRect(h, out var now);
            if (_beside == h) _besideAt = now;
            Program.Log($"straightened: {seen.Left},{seen.Top} {seen.Right - seen.Left}x{seen.Bottom - seen.Top} to {part.Left},{part.Top} {part.Right - part.Left}x{part.Bottom - part.Top}");
        }
    }

    // ---------- watching ----------

    private static void Watch(ManualResetEventSlim ready)
    {
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // makes the message queue, so Release can reach it
        _thread = GetCurrentThreadId();
        uint thread = GetWindowThreadProcessId(_window, out uint pid);
        var moves = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, OnMove, pid, thread, 0); // EVENT_OBJECT_LOCATIONCHANGE
        var fronts = SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, OnFront, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
        var drags = SetWinEventHook(0x000B, 0x000B, IntPtr.Zero, OnDragged, 0, 0, 2); // EVENT_SYSTEM_MOVESIZEEND, not of our own windows
        _step = MakeStep();
        var clicks = SetWindowsHookEx(14, OnClick, GetModuleHandle(null), 0); // WH_MOUSE_LL
        var keys = SetWindowsHookEx(13, OnKey, GetModuleHandle(null), 0); // WH_KEYBOARD_LL
        if (keys == IntPtr.Zero) Program.Log("no keyboard hook: " + Marshal.GetLastWin32Error());
        var timer = SetTimer(IntPtr.Zero, IntPtr.Zero, 150, IntPtr.Zero); // what gives no move event: closing, the taskbar coming back
        ready.Set();
        while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
        {
            if (m.Message == 0x0113 && m.Hwnd == IntPtr.Zero) Check();
            if (m.Message == GiveFocus && m.Hwnd == IntPtr.Zero) { Step(); Focus(m.W); continue; }
            DispatchMessage(ref m);
        }
        KillTimer(IntPtr.Zero, timer);
        UnhookWindowsHookEx(keys);
        UnhookWindowsHookEx(clicks);
        if (_step != IntPtr.Zero) DestroyWindow(_step);
        _step = IntPtr.Zero;
        UnhookWinEvent(moves);
        UnhookWinEvent(drags);
        UnhookWinEvent(fronts);
    }

    private static void Check()
    {
        bool stop = false;
        lock (Lock)
        {
            if (_mode == Mode.Off) return;
            if (!IsWindow(_window)) stop = true;
            else if (IsIconic(_window)) Taskbar.Show(_partner != IntPtr.Zero);
            else if (!Borderless(_window)) stop = true; // left fullscreen
            else FollowPartner();
            ShowBar(!stop && !IsIconic(_window));
            if (Picker.IsOpen && (IsIconic(_window) || Cloaked(_window))) Picker.CloseOpen(); // the video is minimized, or on another desktop
            if (stop || IsIconic(_window)) { }
            else if (_mode == Mode.Side)
            {
                Taskbar.Hide(_monitor, Area(), _window, KeepTaskbar);
                if (_fits) Shape();
                NewWindows();
                Emptied();
                Neat();
                if (_fits) { if (_lifted.Length == 0) { Remember(); StayBelow(); } return; }
                if (GetWindowRect(_window, out var seen) && !seen.Equals(Video())) Program.Log($"corrected from {seen.Left},{seen.Top} {seen.Right - seen.Left}x{seen.Bottom - seen.Top}");
                if ((GetWindowRect(_window, out var r) && !r.Equals(Video())) || !Topmost(_window))
                {
                    if (DateTime.UtcNow - _since > TimeSpan.FromSeconds(2)) { _corrections = 0; _since = DateTime.UtcNow; }
                    if (++_corrections > 60) { Program.Log("the window keeps moving back"); stop = true; }
                    else Put();
                }
            }
        }
        if (stop) Release();
    }

    private static bool _barUp;

    /// <summary>Between two of three videos it is black (the lower one sees to that); with the mouse there, what you can do with them.</summary>
    private static void ShowBar(bool may)
    {
        RECT? bar = null;
        if (may && _mode == Mode.Side && _fits && Three && _bars == "controls") // the page shows them
        {
            Strip.Set(null, IntPtr.Zero); Melt.Set(null, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero); Bar.Set(null, default, "", "", false);
            _barUp = true;
            return;
        }
        if (may && _mode == Mode.Side && _fits && Three)
        {
            RECT video = Video(), over = video, under = video;
            over.Bottom = video.Top; over.Top = video.Top - Gap;
            under.Top = video.Bottom; under.Bottom = video.Bottom + Gap;
            IntPtr above = Above, below = Below;
            bool melt = _bars == "melt" && above != IntPtr.Zero;
            Strip.Set(above != IntPtr.Zero && !melt ? over : null, _window);
            Melt.Set(melt ? over : null, above, over.Top - _whole.Top, _window, video.Top - _whole.Top, _window);
            // The left half of a strip is for the video above it, the right half for the one below; the middle one only needs one.
            var strip = above != IntPtr.Zero ? over : under;
            if (!melt && _bars != "melt") { } // only black
            else if (above != IntPtr.Zero) bar = _slot == 1 && PartnerAt(0) != IntPtr.Zero ? over : Strip.Half(over, true);
            else if (below != IntPtr.Zero) bar = Strip.Half(under, false);
            if (bar != null) { _barUp = true; Bar.Set(bar, strip, Title(_window), Side.Split('-')[0], Quiet); return; }
        }
        else { Strip.Set(null, IntPtr.Zero); Melt.Set(null, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero); }
        if (!_barUp) return;
        _barUp = false;
        Bar.Set(null, default, "", "", false);
        if (may) Changed?.Invoke("nobar", ""); // the video goes on without it: so with its sound
    }

    /// <summary>For tests on a desktop of their own: the monitor's work area and taskbar stay as they are.</summary>
    public static readonly bool Quiet = Environment.GetEnvironmentVariable("SIDE_VIDEO_QUIET") == "1";

    private static void Put()
    {
        if (_fits)
        {
            if (Topmost(_window)) NotOnTop(_window);
            if (GetWindowRect(_window, out var now) && !now.Equals(_whole) && now.Bottom - now.Top < _whole.Bottom - _whole.Top - 1 | now.Right - now.Left < _whole.Right - _whole.Left)
                Place(_window, _whole, NotTopmost);
            Shape();
            return;
        }
        Shape();
        Place(_window, Video(), AlwaysOnTop);
        if (Topmost(_window)) return;
        // Windows can refuse "always on top" to a program in the background: ask it together with the window in front.
        uint me = GetCurrentThreadId(), front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool attached = front != 0 && front != me && AttachThreadInput(me, front, true);
        Place(_window, Video(), AlwaysOnTop);
        if (attached) AttachThreadInput(me, front, false);
    }

    // Without the "about to move" message: in it Chrome changes the size of its fullscreen window back.
    private static void Place(IntPtr h, RECT r, IntPtr after) =>
        SetWindowPos(h, after, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, NoActivate | NoSendChanging);

    /// <summary>No longer above the other windows. Windows can refuse that to a program in the background, like the opposite.</summary>
    public static void NotOnTop(IntPtr h)
    {
        const uint flags = NoMove | NoSize | NoActivate | NoSendChanging;
        SetWindowPos(h, NotTopmost, 0, 0, 0, 0, flags);
        if (!Topmost(h)) return;
        uint me = GetCurrentThreadId(), front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool attached = front != 0 && front != me && AttachThreadInput(me, front, true);
        SetWindowPos(h, NotTopmost, 0, 0, 0, 0, flags);
        if (attached) AttachThreadInput(me, front, false);
    }

    private static bool Topmost(IntPtr h) => (GetWindowLong(h, -20) & 8) != 0;

    /// <summary>A window in real fullscreen has no title bar; Chrome gives it back when it leaves fullscreen.</summary>
    private static bool Borderless(IntPtr h) => (GetWindowLong(h, -16) & 0x00C00000) != 0x00C00000;

    private static IntPtr FullscreenBrowser()
    {
        var found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h) || Marked(h) || !Borderless(h) || ClassName(h) != "Chrome_WidgetWin_1" || !GetWindowRect(h, out var r)) return true;
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            GetWindowThreadProcessId(h, out uint pid);
            string name;
            try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); name = p.ProcessName.ToLowerInvariant(); } catch { return true; }
            if (name is not ("chrome" or "msedge" or "brave" or "vivaldi" or "opera")) return true;
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromWindow(h, 2), ref info) || !r.Equals(info.Monitor)) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}

/// <summary>
/// The taskbar of one monitor: Windows draws it over anything that does not fill the monitor, also a window that is
/// always on top. While it is hidden, the free space beside the video is all Windows gives to other windows there (the
/// work area), so a maximized window fills exactly that, without a gap where the taskbar was.
/// </summary>
internal static class Taskbar
{
    private static IntPtr _bar, _monitor;
    private static RECT _before; // the work area as it was
    private static bool _changed;
    private static Task _last = Task.CompletedTask;
    // One per monitor: what it was, the video's window and the helper. The second helper there takes it over from the first.
    private static string MarkerOf(IntPtr monitor)
    {
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref info);
        return Path.Combine(Program.Dir, $"taskbar-hidden {info.Monitor.Left} {info.Monitor.Top}");
    }

    private static long[] Read(string file) => File.ReadAllText(file).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToArray();

    public static void Mark(IntPtr video)
    {
        if (_changed) try { File.WriteAllText(MarkerOf(_monitor), $"{_before.Left} {_before.Top} {_before.Right} {_before.Bottom} {video} {Environment.ProcessId}"); } catch { }
    }

    private static List<IntPtr> All()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { if (ClassName(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    private static RECT WorkArea(IntPtr monitor)
    {
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref info);
        return info.Work;
    }

    // Without telling every program: the taskbar would put its own area back, and Chrome would change the size its window
    // returns to. Not on the thread that also handles the keys, since Windows moves the maximized windows along.
    private static void SetWorkArea(RECT r) => _last = _last.ContinueWith(_ =>
    {
        if (!SystemParametersInfo(0x002F, 0, ref r, 0)) Program.Log("work area refused"); // SPI_SETWORKAREA
        Program.Log($"work area {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}");
    }, TaskScheduler.Default);

    /// <summary>How high it is at the bottom of this monitor, also while it is hidden; 0 without one, or when it hides itself.</summary>
    public static int Height(IntPtr monitor)
    {
        if (VideoWindow.Quiet) return 48; // tests: as if there is one
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref info);
        foreach (var h in All())
            if (GetWindowRect(h, out var r) && MonitorFromWindow(h, 2) == monitor && r.Right - r.Left >= (info.Monitor.Right - info.Monitor.Left) * .9 && Math.Abs(r.Bottom - info.Monitor.Bottom) <= 2)
                return info.Monitor.Bottom - r.Top is >= 20 and <= 200 and var high ? high : 0;
        return 0;
    }

    /// <summary>keep: the taskbar itself stays in sight, below the videos.</summary>
    public static void Hide(IntPtr monitor, RECT free, IntPtr video, bool keep)
    {
        if (VideoWindow.Quiet) return;
        if (!_changed)
        {
            _monitor = monitor; _before = WorkArea(monitor);
            try
            {
                if (File.Exists(MarkerOf(monitor)) && Read(MarkerOf(monitor)) is { Length: 6 } n)
                    _before = new RECT { Left = (int)n[0], Top = (int)n[1], Right = (int)n[2], Bottom = (int)n[3] };
            }
            catch { }
            _changed = true;
            Mark(video);
        }
        if (keep)
        {
            if (_bar == IntPtr.Zero || !IsWindow(_bar)) _bar = All().FirstOrDefault(h => MonitorFromWindow(h, 2) == monitor);
            if (_bar != IntPtr.Zero && !IsWindowVisible(_bar)) ShowWindow(_bar, 8);
        }
        else if (_bar == IntPtr.Zero || !IsWindow(_bar) || IsWindowVisible(_bar))
        {
            _bar = All().FirstOrDefault(h => MonitorFromWindow(h, 2) == monitor);
            if (_bar != IntPtr.Zero && IsWindowVisible(_bar)) ShowWindow(_bar, 0);
        }
        // Again when Windows put it back (the taskbar does that now and then).
        if (_last.IsCompleted && !WorkArea(monitor).Equals(free)) SetWorkArea(free);
    }

    /// <summary>Puts all back, unless another video on this monitor still needs it: then its helper does that later.</summary>
    public static void Show(bool needed)
    {
        if (!_changed) return;
        _changed = false;
        var bar = _bar;
        _bar = IntPtr.Zero;
        if (needed) return;
        if (bar != IntPtr.Zero) ShowWindow(bar, 8); // SW_SHOWNA
        SetWorkArea(_before);
        var marker = MarkerOf(_monitor);
        _last = _last.ContinueWith(_ => { try { File.Delete(marker); } catch { } }, TaskScheduler.Default);
    }

    /// <summary>Before the helper ends: everything has to be back.</summary>
    public static void Finish() => _last.Wait(3000);

    /// <summary>Brings back what was still changed when the helper was stopped the hard way.</summary>
    public static void Recover()
    {
        foreach (var file in Directory.GetFiles(Program.Dir, "taskbar-hidden*"))
            try
            {
                var n = Read(file);
                if (n.Length == 6 && VideoWindow.Alive(n[5])) continue; // in use
                foreach (var bar in All()) ShowWindow(bar, 8); // another helper hides its own again
                if (n.Length >= 5)
                {
                    var window = (nint)n[4];
                    if (ClassName(window) == "Chrome_WidgetWin_1") { VideoWindow.NotOnTop(window); VideoWindow.Uncut(window); VideoWindow.Unmark(window); }
                    var r = new RECT { Left = (int)n[0], Top = (int)n[1], Right = (int)n[2], Bottom = (int)n[3] };
                    SystemParametersInfo(0x002F, 0, ref r, 0);
                }
                File.Delete(file);
            }
            catch (Exception e) { Program.Log("recover: " + e.Message); }
    }
}
