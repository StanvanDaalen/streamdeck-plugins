using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static SideVideo.Win;

namespace SideVideo;

/// <summary>
/// The choice of a window for the free space, like the one Windows shows after snapping a window: every open window
/// with a live preview, and the browser's other tabs with a video. Windows' own one cannot be opened for a part of this
/// size, so this is a look-alike. The one you choose grows until it fills the space, over the real window that is put
/// there meanwhile; then this dissolves.
/// It never takes the focus, so the keyboard keeps working for the video; opened with Win + an arrow, the arrows and
/// Enter choose, until it is gone. Esc or a click elsewhere on this monitor closes it. Windows that open or close
/// meanwhile come and go. What will not fit comes last and says so.
/// </summary>
internal sealed class Picker : Form
{
    /// <summary>A tab with a video; image: what it shows, a jpeg in base64, or nothing.</summary>
    public sealed record Tab(int Id, string Title, string Image);

    private sealed class Card
    {
        public IntPtr Window, Thumb;
        public string Title = "";
        public string? Why;             // it will not fit, or cannot be moved
        public string? Note;            // it can, but the video gets smaller
        public Bitmap? Icon, Image;
        public bool Minimized;
        public int Tab;
        public Rectangle Box;           // its place, without scrolling
        public PointF At;               // where it is now, on the way to that
        public bool Placed;
        public double Born, Shake = -1000; // moments
        public float Glow;              // 0 to 1: the mouse is on it
    }

    private static readonly object Gate = new();
    private static Picker? _open;
    private static int _turn;

    public static bool IsOpen => _open != null;

    public static bool Is(IntPtr h) { lock (Gate) return _open is { IsHandleCreated: true } f && f._handle == h; }
    private IntPtr _handle;

    /// <summary>Shows the choice on this part. tabs: those known within that time; chosen runs on another thread, false: it did not fit.</summary>
    public static void Open(RECT part, IntPtr video, IntPtr[] first, bool keys, Func<int, List<Tab>> tabs, Func<IntPtr, int, bool> chosen)
    {
        CloseOpen();
        int turn;
        lock (Gate) turn = ++_turn;
        var thread = new Thread(() =>
        {
            Picker? mine = null;
            bool fine = timeBeginPeriod(1) == 0;
            try
            {
                var windows = Windows(video).AsParallel().AsOrdered().WithDegreeOfParallelism(8).Select(h => Make(h, part, video)).ToList();
                var films = tabs(windows.Count == 0 ? 900 : 250).Where(Mine).Select(Make).ToList();
                // Beside a wide part a second video is likely; in a narrow one an app.
                bool wide = part.Right - part.Left >= (part.Bottom - part.Top) * 1.5;
                // What was beside the video already goes first, what does not fit last.
                var cards = (wide ? films.Concat(windows) : windows.Concat(films))
                    .OrderBy(c => c.Window != IntPtr.Zero && Array.IndexOf(first, c.Window) is var i and >= 0 ? i : c.Why == null ? first.Length : first.Length + 1).ToList();
                if (cards.Count == 0) return;
                for (int i = 0; i < 50 && Curtain.IsMoving; i++) Thread.Sleep(10); // first the video glides to its side
                using var form = new Picker(part, video, cards, keys, tabs, chosen);
                lock (Gate)
                {
                    if (turn != _turn) return; // closed, or a newer one, before this one was there
                    _open = mine = form;
                }
                Application.Idle += form.Idle;
                Application.Run(form);
                Application.Idle -= form.Idle;
            }
            catch (Exception e) { Program.Log("picker: " + e.Message); }
            finally { lock (Gate) if (mine != null && _open == mine) _open = null; if (fine) timeEndPeriod(1); }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>It fades away; or when something was chosen: after that filled the space.</summary>
    public static void CloseOpen()
    {
        lock (Gate)
        {
            _turn++;
            if (_open is not { } f) return;
            _open = null;
            f._closing = true;
            f.Later(f.Leave);
        }
    }

    /// <summary>The tabs that are there now.</summary>
    public static void TabsCame() { lock (Gate) _open?.Later(_open.Refresh2); }

    /// <summary>The arrows and Enter are for the choice.</summary>
    public static bool TakesKeys { get { lock (Gate) return _open is { _keys: true, _pick: null }; } }

    public static void Press(int vk) { lock (Gate) if (_open is { } f) f.Later(() => f.OnKey(vk)); }

    private void Later(Action what) { if (IsHandleCreated) try { BeginInvoke(what); } catch (InvalidOperationException) { } }

    // ---------- the windows to choose from: the same ones Alt+Tab shows, the last used first ----------

    private static List<IntPtr> Windows(IntPtr video)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { if (h != video && Choosable(h)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    private static Card Make(IntPtr h, RECT part, IntPtr video)
    {
        var title = Title(h);
        const string chrome = " - Google Chrome"; // its icon says so
        if (title.EndsWith(chrome)) title = title[..^chrome.Length];
        var why = Obstacle(h, part, video, out int least);
        return new Card { Window = h, Title = title, Icon = IconOf(h), Minimized = IsIconic(h), Why = why, Note = why == null && VideoWindow.Smaller(least) ? "Video wordt kleiner" : null };
    }

    private static Card Make(Tab t) => new() { Title = t.Title, Tab = t.Id, Image = Decode(t.Image) };

    private static bool Mine(Tab t) => Only is not { Length: > 0 } || t.Title.StartsWith(Only);

    public static bool Choosable(IntPtr h)
    {
        if (!IsWindowVisible(h) || IsShell(h) || VideoWindow.Marked(h)) return false;
        int ex = GetWindowLong(h, -20);
        bool app = (ex & 0x40000) != 0; // WS_EX_APPWINDOW
        if (!app && ((ex & 0x80) != 0 || GetWindow(h, 4) != IntPtr.Zero)) return false; // a tool window, or owned by another
        if ((ex & 0x08000000) != 0) return false; // cannot be activated
        if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return false; // another desktop, a sleeping app
        var title = Title(h);
        if (title.Length == 0) return false;
        if (Only is { Length: > 0 } && !title.StartsWith(Only)) return false;
        return IsIconic(h) || (GetWindowRect(h, out var r) && r.Right - r.Left >= 120 && r.Bottom - r.Top >= 80);
    }

    /// <summary>Why this window cannot fill that part, as far as it tells; nothing when it can. there: a window on that monitor. least: how wide it has to be there, or 0.</summary>
    public static string? Obstacle(IntPtr h, RECT part, IntPtr there, out int least)
    {
        least = 0;
        if (IsHungAppWindow(h)) return "Reageert niet";
        if (!SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, NoMove | NoSize | NoZOrder | NoActivate | 0x4000)) return "Draait als beheerder"; // Windows does not let us move it
        var m = new MINMAXINFO();
        if (AskSize(h, 0x0024, 0, ref m, 2, 80, out _) == 0) return null; // WM_GETMINMAXINFO
        // In the dots of the monitor it is on now; on one with another scale it grows or shrinks along.
        uint dots = GetDpiForWindow(there);
        double scale = dots == 0 ? 1 : dots / (double)Math.Max(1, GetDpiForWindow(h));
        least = (int)Math.Ceiling(m.MinTrack.X * scale);
        if (least > part.Right - part.Left + 24 && !VideoWindow.MakesRoom(least)) return "Te breed voor deze plek";
        if (m.MinTrack.Y * scale > part.Bottom - part.Top + 24) return "Te hoog voor deze plek";
        return null;
    }

    private static readonly string? Only = Environment.GetEnvironmentVariable("SIDE_VIDEO_ONLY"); // for a test

    private static Bitmap? Decode(string image)
    {
        if (image.Length == 0) return null;
        try { using var all = new Bitmap(new MemoryStream(Convert.FromBase64String(image))); return new Bitmap(all); } catch { return null; }
    }

    private static Bitmap? IconOf(IntPtr h)
    {
        foreach (var which in new[] { 1, 2, 0 }) // large, small as Windows made it, small
            if (SendMessageTimeout(h, 0x007F, which, 0, 2, 60, out var icon) != 0 && icon != 0)
                try { return Icon.FromHandle(icon).ToBitmap(); } catch { }
        foreach (var index in new[] { -14, -34 })
            if (GetClassLongPtr(h, index) is var icon && icon != 0)
                try { return Icon.FromHandle(icon).ToBitmap(); } catch { }
        try
        {
            GetWindowThreadProcessId(h, out uint pid);
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            if (p.MainModule?.FileName is { } exe) { using var icon = Icon.ExtractAssociatedIcon(exe); return icon?.ToBitmap(); }
        }
        catch { }
        return null;
    }

    // ---------- the form ----------

    private static readonly Color Back = Color.FromArgb(32, 32, 32), Plain = Color.FromArgb(45, 45, 45), Lit = Color.FromArgb(66, 66, 66);

    private readonly List<Card> _cards;
    private readonly Func<IntPtr, int, bool> _chosen;
    private readonly Func<int, List<Tab>> _tabs;
    private readonly RECT _part;
    private readonly IntPtr _video;
    private readonly bool _keys;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private float _scale = 1;
    private int _columns = 1, _head = 40;
    private Card? _hot;
    private Point _mouse;
    private bool _mouseWasDown = true; // the click that opened it does not close it
    private volatile bool _closing;

    private float _alpha;               // of all of it
    private bool _leaving;
    private float _scroll, _scrollTo, _scrollMax;
    private volatile Card? _pick;       // chosen: it grows
    private float _grow;                // 0 to 1
    private bool? _went;                // the window took its place
    private double _picked;
    private double _last;
    private bool _all = true;           // all of it has to be painted
    private int _frames;
    private double _slowest;

    private Picker(RECT part, IntPtr video, List<Card> cards, bool keys, Func<int, List<Tab>> tabs, Func<IntPtr, int, bool> chosen)
    {
        _part = part; _video = video; _cards = cards; _keys = keys; _tabs = tabs; _chosen = chosen;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        Text = "Side Video picker";
        BackColor = Back;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Bounds = new Rectangle(part.Left, part.Top, part.Right - part.Left, part.Bottom - part.Top);
        Cursor = Cursors.Default;
        _mouse = Cursor.Position;
        if (keys) _hot = cards[0];
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80000 | 0x8 | 0x80; // not activated, layered, always on top, not in Alt+Tab
            return p;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = 3; return; } // WM_MOUSEACTIVATE: the click counts, the focus stays with the video
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _handle = Handle;
        _scale = Math.Max(1, GetDpiForWindow(Handle) / 96f);
        _head = S(40);
        SetLayeredWindowAttributes(Handle, 0, 0, 2); // it fades in
        int no = 1;
        DwmSetWindowAttribute(Handle, 3, ref no, 4); // no animation of Windows' own
        SetWindowPos(Handle, AlwaysOnTop, _part.Left, _part.Top, _part.Right - _part.Left, _part.Bottom - _part.Top, NoActivate);
        Arrange();
        for (int i = 0; i < _cards.Count; i++) _cards[i].Born = Math.Min(i, 12) * 16; // one after the other
        foreach (var c in _cards) Preview(c);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Program.Log($"picker: {_cards.Count(c => c.Tab == 0)} windows, {_cards.Count(c => c.Tab != 0)} tabs{(_cards.Count(c => c.Why != null) is > 0 and var no ? $", {no} will not fit" : "")}");
        _clock.Restart();
        _last = 0;
        if (_closing) { Leave(); return; }
        Merge(_tabs(0)); // came in between
        var look = new System.Windows.Forms.Timer { Interval = 40 };
        int turn = 0;
        look.Tick += (_, _) =>
        {
            // A click somewhere else on this monitor: you want to go on watching, or chose a window yourself.
            bool down = (GetAsyncKeyState(1) & 0x8000) != 0;
            var at = Cursor.Position;
            if (down && !_mouseWasDown && _pick == null && !Bounds.Contains(at) && Screen.FromPoint(at).Bounds.IntersectsWith(Bounds)) Dismiss();
            _mouseWasDown = down;
            if (++turn % 12 == 0 && !_leaving && _pick == null) Renew();
        };
        look.Start();
        FormClosed += (_, _) => look.Dispose();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Program.Log($"picker: closed, {_frames} frames");
        foreach (var c in _cards) Forget(c);
        base.OnFormClosed(e);
    }

    private static void Forget(Card c)
    {
        if (c.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(c.Thumb);
        c.Thumb = IntPtr.Zero;
        c.Icon?.Dispose();
        c.Image?.Dispose();
    }

    private void Preview(Card c)
    {
        if (c.Tab == 0 && !c.Minimized && c.Thumb == IntPtr.Zero && DwmRegisterThumbnail(Handle, c.Window, out c.Thumb) != 0) c.Thumb = IntPtr.Zero;
    }

    private int S(float v) => (int)Math.Round(v * _scale);

    /// <summary>The fewest columns with which every window fits; centered, like Windows does. With too many you scroll.</summary>
    private void Arrange()
    {
        int gap = S(16), margin = S(28);
        int width = ClientSize.Width - 2 * margin, height = ClientSize.Height - 2 * margin;
        int columns = 1, w, h, rows;
        void Measure() { w = Math.Min((width - (columns - 1) * gap) / columns, S(420)); h = _head + w * 9 / 16 + S(8); rows = (_cards.Count + columns - 1) / columns; }
        Measure();
        while (rows * h + (rows - 1) * gap > height && (width - columns * gap) / (columns + 1) >= S(200)) { columns++; Measure(); }
        if (_cards.Count > 1 && columns == 1 && width >= 2 * S(300) + gap) { columns = 2; Measure(); } // two beside each other reads better than a tall list
        int total = rows * h + (rows - 1) * gap;
        _columns = columns;
        _scrollMax = Math.Max(0, total - height);
        _scrollTo = Math.Min(_scrollTo, _scrollMax);
        int top = _scrollMax > 0 ? margin : (ClientSize.Height - total) / 2;
        for (int i = 0; i < _cards.Count; i++)
        {
            int row = i / columns, inRow = _scrollMax > 0 ? columns : Math.Min(columns, _cards.Count - row * columns);
            int left = (ClientSize.Width - inRow * w - (inRow - 1) * gap) / 2;
            var c = _cards[i];
            c.Box = new Rectangle(left + i % columns * (w + gap), top + row * (h + gap), w, h);
            if (!c.Placed) { c.At = c.Box.Location; c.Placed = true; }
        }
        _all = true;
    }

    // ---------- windows and tabs that come and go ----------

    private void Refresh2() { if (!_leaving && _pick == null) Merge(_tabs(0)); }

    private void Merge(List<Tab> tabs)
    {
        bool changed = false;
        foreach (var t in tabs.Where(Mine))
        {
            if (_cards.Find(c => c.Tab == t.Id) is not { } c) { _cards.Add(new Card { Title = t.Title, Tab = t.Id, Image = Decode(t.Image), Born = Now }); changed = true; }
            else if (c.Image == null && t.Image.Length > 0) { c.Image = Decode(t.Image); _all = true; }
        }
        if (_cards.Count > 1 && _cards.RemoveAll(c => c.Tab != 0 && !tabs.Any(t => t.Id == c.Tab)) > 0) changed = true;
        if (changed) Arrange();
    }

    private void Renew()
    {
        var now = Windows(_video);
        bool changed = false;
        foreach (var c in _cards.Where(c => c.Tab == 0 && !now.Contains(c.Window)).ToArray()) { _cards.Remove(c); Forget(c); if (_hot == c) _hot = null; changed = true; }
        foreach (var h in now)
        {
            if (_cards.Find(c => c.Window == h) is { } c)
            {
                if (!c.Minimized || IsIconic(h)) continue;
                c.Minimized = false; Preview(c); _all = true;
                continue;
            }
            var made = Make(h, _part, _video);
            made.Born = Now;
            _cards.Add(made); Preview(made); changed = true;
        }
        if (_cards.Count == 0) { Dismiss(); return; }
        if (changed) Arrange();
    }

    // ---------- moving: as long as something is on its way, a frame for every one of the screen ----------

    private double Now => _clock.Elapsed.TotalMilliseconds;

    private void Idle(object? sender, EventArgs e)
    {
        while (!IsDisposed && IsHandleCreated && !PeekMessage(out _, IntPtr.Zero, 0, 0, 0) && Step())
        {
            double before = Now;
            if (DwmFlush() != 0 || Now - before < 1) Thread.Sleep(3); // with the monitors off it does not wait for them
        }
    }

    private static float Toward(float from, float to, double dt, double speed) => Math.Abs(to - from) < .004f ? to : to + (from - to) * (float)Math.Exp(-dt / speed);
    private static float EaseOut(double t) => t <= 0 ? 0 : t >= 1 ? 1 : 1 - (float)Math.Pow(1 - t, 3);
    private static float Ease(double t) => (float)(t <= 0 ? 0 : t >= 1 ? 1 : t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2);

    /// <summary>One frame. False: nothing moves any more.</summary>
    private bool Step()
    {
        double now = Now, dt = Math.Min(50, now - _last);
        _last = now;
        bool busy = false, all = _all;
        _all = false;

        if (_leaving)
        {
            _alpha -= (float)(dt / 130);
            if (_alpha <= 0) { Close(); return false; }
            SetLayeredWindowAttributes(Handle, 0, (byte)(255 * _alpha), 2);
            return true;
        }
        if (_alpha < 1) { _alpha = Math.Min(1, _alpha + (float)(dt / 130)); SetLayeredWindowAttributes(Handle, 0, (byte)(255 * _alpha), 2); busy = true; }

        if (_pick is { } pick)
        {
            float to = _went == false ? 0 : 1;
            if (_grow != to) { _grow = Math.Clamp(_grow + (float)(dt / 240) * (to > _grow ? 1 : -1), 0, 1); busy = all = true; }
            else if (_went == false) { _pick = null; _went = null; pick.Shake = now; busy = all = true; } // it did not fit: back, and no
            else if (pick.Tab == 0 ? _went == true : _closing || now - _picked > 3000) { Leave(); return true; } // a tab: its window comes
            else if (now - _picked > 3000) { Leave(); return true; }
            else busy = true;
        }

        if (_scroll != _scrollTo) { _scroll = Toward(_scroll, _scrollTo, dt, 45); if (Math.Abs(_scroll - _scrollTo) < .5f) _scroll = _scrollTo; busy = all = true; }
        foreach (var c in _cards)
        {
            float glow = Toward(c.Glow, c == _hot ? 1 : 0, dt, 40);
            if (glow != c.Glow) { c.Glow = glow; busy = true; if (!all) Invalidate(Rectangle.Inflate(Shown(c), S(4), S(4))); }
            if (c.At.X != c.Box.X || c.At.Y != c.Box.Y)
            {
                c.At = new PointF(Near(c.At.X, c.Box.X), Near(c.At.Y, c.Box.Y));
                busy = all = true;
                float Near(float a, float b) => Math.Abs(a - b) < .5f ? b : Toward(a, b, dt, 55);
            }
            if (now - c.Born < 260 || now - c.Shake < 420) busy = all = true;
        }
        foreach (var c in _cards) Lay(c, now);
        if (all) Invalidate();
        Update();
        _frames++;
        _slowest = Math.Max(_slowest, Now - now); // of drawing one
        return busy || _all;
    }

    private float Came(Card c, double now) => EaseOut((now - c.Born) / 220);

    private Rectangle Shown(Card c)
    {
        double now = Now, shake = (now - c.Shake) / 420;
        float x = c.At.X, y = c.At.Y - _scroll + (1 - Came(c, now)) * S(26);
        if (shake is >= 0 and < 1) x += (float)(Math.Sin(shake * Math.PI * 7) * (1 - shake)) * S(9);
        return new Rectangle((int)Math.Round(x), (int)Math.Round(y), c.Box.Width, c.Box.Height);
    }

    private Rectangle Place(Rectangle box) => new(box.X + S(8), box.Y + _head, box.Width - S(16), box.Height - _head - S(8));

    private static RectangleF Between(RectangleF a, RectangleF b, float k) =>
        new(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k, a.Width + (b.Width - a.Width) * k, a.Height + (b.Height - a.Height) * k);

    private static Rectangle Fit(RectangleF r, float w, float h)
    {
        float f = Math.Min(r.Width / w, r.Height / h);
        return Rectangle.Round(new RectangleF(r.X + (r.Width - w * f) / 2, r.Y + (r.Height - h * f) / 2, w * f, h * f));
    }

    /// <summary>Puts the live preview where its card is, in the window's own shape.</summary>
    private void Lay(Card c, double now)
    {
        if (c.Thumb == IntPtr.Zero) return;
        if (DwmQueryThumbnailSourceSize(c.Thumb, out var size) != 0 || size.Width <= 0 || size.Height <= 0) return;
        float k = c == _pick ? Ease(_grow) : 0, seen = Came(c, now) * (c == _pick ? 1 : 1 - Math.Min(1, _grow * 2.5f)) * (c.Why == null || c == _pick ? 1 : .35f);
        var at = Fit(Between(Place(Shown(c)), ClientRectangle, k), size.Width, size.Height);
        var p = new THUMBNAIL
        {
            Flags = 1 | 4 | 8, Opacity = (byte)(255 * seen), Visible = 1,
            Target = new RECT { Left = at.Left, Top = at.Top, Right = at.Right, Bottom = at.Bottom },
        };
        DwmUpdateThumbnailProperties(c.Thumb, ref p);
    }

    private static Color Mix(Color a, Color b, float k) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.Bilinear;
        double now = Now;
        using var font = new Font("Segoe UI", S(13), GraphicsUnit.Pixel);
        foreach (var c in _cards) if (c != _pick) Draw(g, c, font, Came(c, now) * (1 - Math.Min(1, _grow * 2.5f)), 0);
        if (_pick is { } pick) Draw(g, pick, font, 1, Ease(_grow));
        if (_scrollMax > 0 && _pick == null)
        {
            // How far you are in the list.
            float height = ClientSize.Height - S(24), part = height * height / (height + _scrollMax);
            using var b = new SolidBrush(Color.FromArgb(110, 110, 110));
            using var bar = Round(new RectangleF(ClientSize.Width - S(10), S(12) + (height - part) * _scroll / _scrollMax, S(4), part), S(2));
            g.FillPath(b, bar);
        }
    }

    /// <summary>seen: how much it stands out from the background; k: how far it grew to all of the space.</summary>
    private void Draw(Graphics g, Card c, Font font, float seen, float k)
    {
        if (seen <= 0) return;
        var box = Shown(c);
        if (k == 0 && (box.Bottom < 0 || box.Top > ClientSize.Height)) return;
        var place = Place(box);
        var back = Mix(Back, Mix(Plain, Lit, c.Glow), seen);
        float text = seen * Math.Max(0, 1 - k * 4) * (c.Why == null ? 1 : .55f);
        using (var path = Round(Between(box, ClientRectangle, k), Math.Max(1, S(8) * (1 - k))))
        {
            using var b = new SolidBrush(back);
            g.FillPath(b, path);
            if (c.Glow > .02f && k == 0) { using var pen = new Pen(Color.FromArgb((int)(255 * c.Glow * seen), Color.White), S(2)); g.DrawPath(pen, path); }
        }
        int icon = S(18), x = box.X + S(12);
        if (c.Tab != 0)
        {
            // A play mark instead of a program's icon; the picture below it.
            if (text > .02f)
            {
                using (var red = new SolidBrush(Color.FromArgb((int)(255 * text), 230, 50, 50))) using (var mark = Round(new Rectangle(x, box.Y + S(13), S(20), S(14)), S(4))) g.FillPath(red, mark);
                using var white = new SolidBrush(Color.FromArgb((int)(255 * text), Color.White));
                g.FillPolygon(white, new PointF[] { new(x + S(8), box.Y + S(16)), new(x + S(8), box.Y + S(24)), new(x + S(14), box.Y + S(20)) });
            }
            x += S(28);
            if (c.Image != null) Picture(g, c.Image, Fit(Between(place, ClientRectangle, k), c.Image.Width, c.Image.Height), seen);
            else { using var b = new SolidBrush(Mix(Back, Color.Black, seen)); g.FillRectangle(b, Between(place, ClientRectangle, k)); }
        }
        if (c.Icon != null) { Picture(g, c.Icon, new Rectangle(x, box.Y + S(11), icon, icon), text); x += icon + S(8); }
        if (text > .02f)
        {
            int right = box.Right - S(10);
            if ((c.Why ?? c.Note) is { } note)
            {
                var size = TextRenderer.MeasureText(g, note, font);
                int from = Math.Max(x + S(40), right - size.Width);
                Words(note, new Rectangle(from, box.Y, right - from, _head), c.Why != null ? Color.FromArgb(255, 180, 90) : Color.FromArgb(170, 170, 170));
                right = from - S(8);
            }
            Words(c.Title, new Rectangle(x, box.Y, right - x, _head), Color.White);
        }
        if (c.Thumb == IntPtr.Zero && c.Tab == 0 && c.Icon != null) // minimized: there is no picture of it
        {
            int big = S(56);
            var middle = Between(place, ClientRectangle, k);
            Picture(g, c.Icon, Rectangle.Round(new RectangleF(middle.X + (middle.Width - big) / 2, middle.Y + (middle.Height - big) / 2, big, big)), seen * (c.Why == null ? 1 : .4f));
        }

        void Words(string s, Rectangle r, Color color) => TextRenderer.DrawText(g, s, font, r, Mix(back, color, text),
            TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    private static void Picture(Graphics g, Bitmap b, Rectangle r, float seen)
    {
        if (seen <= .02f) return;
        if (seen >= 1) { g.DrawImage(b, r); return; }
        using var a = new ImageAttributes();
        a.SetColorMatrix(new ColorMatrix { Matrix33 = seen });
        g.DrawImage(b, r, 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, a);
    }

    private static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---------- mouse and keys ----------

    private Card? Under(Point p) => _cards.Find(c => new Rectangle(c.Box.X, (int)(c.Box.Y - _scrollTo), c.Box.Width, c.Box.Height).Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_keys && Cursor.Position == _mouse) return; // it did not move: the window came under it
        _mouse = Cursor.Position;
        if (_pick == null) _hot = Under(e.Location);
    }

    protected override void OnMouseLeave(EventArgs e) { if (_pick == null && !_keys) _hot = null; }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_pick != null || _scrollMax == 0) return;
        _scrollTo = Math.Clamp(_scrollTo - e.Delta * _scale * .9f, 0, _scrollMax);
        _hot = Under(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _pick != null || _leaving) return;
        if (Under(e.Location) is { } card) Pick(card); else Dismiss(); // beside the windows: no choice
    }

    private void OnKey(int vk)
    {
        if (_pick != null || _leaving) return;
        int i = _hot == null ? -1 : _cards.IndexOf(_hot);
        if (vk == 0x0D) { if (i >= 0) Pick(_cards[i]); return; }
        int to = i < 0 ? 0 : i + vk switch { 0x25 => -1, 0x27 => 1, 0x26 => -_columns, _ => _columns };
        if (vk == 0x28 && to >= _cards.Count && i / _columns < (_cards.Count - 1) / _columns) to = _cards.Count - 1; // a shorter last row
        if (to < 0 || to >= _cards.Count) return;
        _hot = _cards[to];
        int edge = S(28);
        if (_hot.Box.Top - _scrollTo < edge) _scrollTo = Math.Max(0, _hot.Box.Top - edge);
        else if (_hot.Box.Bottom - _scrollTo > ClientSize.Height - edge) _scrollTo = Math.Min(_scrollMax, _hot.Box.Bottom - ClientSize.Height + edge);
    }

    private void Pick(Card c)
    {
        _pick = c; _went = null; _grow = 0; _picked = Now; _hot = c;
        // Its preview over the others.
        if (c.Thumb != IntPtr.Zero) { DwmUnregisterThumbnail(c.Thumb); c.Thumb = IntPtr.Zero; Preview(c); Lay(c, Now); }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            bool went = _chosen(c.Window, c.Tab);
            Later(() =>
            {
                _went = went;
                if (!went) c.Why ??= "Past hier niet";
            });
        });
    }

    private void Dismiss()
    {
        lock (Gate) if (_open == this) _open = null;
        Leave();
    }

    private void Leave()
    {
        if (_leaving || _pick != null && _grow < 1) return; // first it fills the space; then Step comes here again
        lock (Gate) if (_open == this) _open = null;
        _leaving = true;
        SetWindowLong(Handle, -20, GetWindowLong(Handle, -20) | 0x20); // what is behind it counts now, also for the mouse
    }

    [StructLayout(LayoutKind.Sequential)] private struct MINMAXINFO { public POINT Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] private static extern nint AskSize(IntPtr h, uint m, nint w, ref MINMAXINFO l, uint flags, uint ms, out nint result);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    /// <summary>For looking at it frame by frame: --picker x y width height folder, with windows of its own.</summary>
    public static void Test(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        int x = int.Parse(args[1]), y = int.Parse(args[2]), w = int.Parse(args[3]), h = int.Parse(args[4]);
        var part = new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
        Color[] colors = [Color.SteelBlue, Color.SeaGreen, Color.IndianRed, Color.Goldenrod, Color.MediumPurple, Color.Teal, Color.SlateGray];
        var forms = colors.Select((c, i) =>
        {
            var f = new Form { Text = "demo-" + c.Name, BackColor = c, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(x + 20 + i * 12, y + 20 + i * 12, 420 + i * 20, 300) };
            f.Controls.Add(new Label { Text = "App " + (i + 1), Font = new Font("Segoe UI", 28), ForeColor = Color.White, AutoSize = true, Location = new Point(30, 30) });
            if (i == 2) f.MinimumSize = new Size(w + 200, 200);
            f.Show();
            if (i == 4) f.WindowState = FormWindowState.Minimized;
            return f;
        }).ToArray();
        for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Open(part, IntPtr.Zero, [], true, _ => [new Tab(7, "demo-tab", "")], (window, _) =>
        {
            var f = forms.First(f => f.Invoke(() => f.Handle) == window);
            if (f.MinimumSize.Width > 0) { Thread.Sleep(60); return false; }
            f.Invoke(() => { f.WindowState = FormWindowState.Normal; f.Bounds = new Rectangle(x, y, w, h); f.Activate(); });
            return true;
        });
        var shots = new List<(string Name, Bitmap Picture)>();
        void Shoot(string name, int ms)
        {
            int before = _open?._frames ?? 0; var mine = _open;
            for (long end = clock.ElapsedMilliseconds + ms; clock.ElapsedMilliseconds < end; Application.DoEvents())
            {
                if (args[5] == "-") { Thread.Sleep(5); continue; } // only the number of frames
                var b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(b))
                {
                    IntPtr to = g.GetHdc(), screen = Curtain.GetDC(IntPtr.Zero);
                    Curtain.BitBlt(to, 0, 0, w, h, screen, x, y, 0x40CC0020); // layered windows too
                    Curtain.ReleaseDC(IntPtr.Zero, screen);
                    g.ReleaseHdc(to);
                }
                shots.Add(($"{name}-{shots.Count:000}-{clock.ElapsedMilliseconds:0000}.png", b));
                Thread.Sleep(12);
            }
            Program.Log($"picker: {name}: {(mine?._frames ?? 0) - before} frames, the slowest {mine?._slowest:0} ms");
            if (mine != null) mine._slowest = 0;
        }
        Shoot("open", 800);
        if (_open is not { } p) { Program.Log("picker: did not open"); return; }
        p.Invoke(() => p.OnKey(0x27)); Shoot("next", 250);
        p.Invoke(() => p.Pick(p._cards.Find(c => c.Title == "demo-IndianRed")!)); Shoot("refused", 900);
        p.Invoke(() => p.Pick(p._cards.Find(c => c.Title == "demo-SeaGreen")!)); Shoot("chosen", 700);
        foreach (var f in forms) f.Close();
        foreach (var (name, picture) in shots) picture.Save(Path.Combine(args[5], name), ImageFormat.Png);
    }
}
