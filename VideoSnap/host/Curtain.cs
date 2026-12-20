using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static SideVideo.Win;

namespace SideVideo;

/// <summary>
/// The way in and out. Chrome goes fullscreen and back in visible steps, so a still of the monitor lies over them, and on
/// that the video glides from its old place to the new one. Then it dissolves into the real thing. Mouse and keyboard go
/// through it. Everything outside the video's way looks like it did, so the rest of the monitor seems untouched.
/// </summary>
internal static class Curtain
{
    private const int Glide = 280, Dissolve = 160;

    private sealed class Still(IntPtr picture, Rectangle at, Rectangle part, Rectangle hole, int ex) : Form
    {
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.Style = unchecked((int)0x80000000); // a plain popup
                p.ExStyle = ex;
                (p.X, p.Y, p.Width, p.Height) = (at.X, at.Y, at.Width, at.Height);
                return p;
            }
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            var dc = e.Graphics.GetHdc();
            if (at.Size == part.Size) BitBlt(dc, 0, 0, at.Width, at.Height, picture, part.X, part.Y, 0x00CC0020); // SRCCOPY
            else
            {
                SetStretchBltMode(dc, 4); // HALFTONE: smooth
                StretchBlt(dc, 0, 0, at.Width, at.Height, picture, part.X, part.Y, part.Width, part.Height, 0x00CC0020);
            }
            if (!hole.IsEmpty) PatBlt(dc, hole.X, hole.Y, hole.Width, hole.Height, 0x42); // BLACKNESS
            e.Graphics.ReleaseHdc(dc);
        }
    }

    private static readonly object Gate = new();
    private static Thread? _thread;
    private static volatile bool _ready, _drop;
    private static RECT? _land;
    private static Func<bool>? _wanted;

    /// <summary>On the way in, or to another place: where the video goes is known.</summary>
    public static bool IsIn { get; private set; }

    /// <summary>The video is still gliding.</summary>
    public static bool IsMoving => IsUp && _gliding;
    private static volatile bool _gliding;

    public static bool IsUp => _thread is { IsAlive: true };

    /// <summary>
    /// Returns when it is there. from and to: the video's place now and where it goes, on the screen; to is nothing while
    /// that is not known yet (see Land). black: from is a part of a black screen. wanted: after a moment, whether what it
    /// was for did happen.
    /// </summary>
    /// <remarks>live: other videos on this monitor; they go on playing. guess: on the way out, where it probably goes. swap: another
    /// video that goes from the one place to the other meanwhile.</remarks>
    public static bool Show(RECT monitor, RECT from, RECT? to, bool black, Func<bool> wanted, (IntPtr Window, RECT At)[]? live = null, RECT? guess = null, (RECT From, RECT To)? swap = null)
    {
        lock (Gate)
        {
            if (IsUp || from.Right - from.Left < 40 || from.Bottom - from.Top < 40) return false;
            _ready = _drop = false; _land = null; _wanted = wanted; IsIn = to != null; _gliding = true;
            var shown = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                try { Run(monitor, from, to, black, shown, live ?? [], guess, swap); }
                catch (Exception e) { Program.Log("curtain: " + e.Message); }
                finally { _gliding = false; shown.Set(); }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            shown.Wait(400);
            return true;
        }
    }

    /// <summary>What is behind it is right now.</summary>
    public static void Reveal() => _ready = true;

    /// <summary>The video glides there while it dissolves.</summary>
    public static void Land(RECT to) { _land = to; _ready = true; }

    public static void Drop() => _drop = true;

    public static void Wait(int ms) { if (_thread is { } t && t != Thread.CurrentThread) t.Join(ms); }

    private static void Run(RECT m, RECT from, RECT? to, bool black, ManualResetEventSlim shown, (IntPtr Window, RECT At)[] live, RECT? guess, (RECT From, RECT To)? swap)
    {
        int width = m.Right - m.Left, height = m.Bottom - m.Top;
        var screen = GetDC(IntPtr.Zero);
        var picture = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(picture, bitmap);
        BitBlt(picture, 0, 0, width, height, screen, m.Left, m.Top, 0x00CC0020);
        ReleaseDC(IntPtr.Zero, screen);
        IntPtr thumb = IntPtr.Zero;
        var thumbs = new List<IntPtr>();
        bool fine = timeBeginPeriod(1) == 0;
        try
        {
            Rectangle start = Rectangle.FromLTRB(from.Left - m.Left, from.Top - m.Top, from.Right - m.Left, from.Bottom - m.Top), all = new(0, 0, width, height);
            start.Intersect(all);
            if (start.Width < 40 || start.Height < 40) return;
            const int ex = 0x80000 | 0x20 | 0x08000000 | 0x80; // layered, clicks go through, not activated, tool window
            // Windows scales the still of the video itself, from a window that is hidden from view: that keeps up with the screen.
            // In the largest size it gets: Windows cuts a part off when it has to make it larger.
            var most = to is { } end ? Size.Round(Fit(end, m, start).Size) : start.Size;
            if (most.Width < start.Width) most = start.Size;
            using var video = new Still(picture, new Rectangle(m.Left, m.Top, most.Width, most.Height), start, default, ex);
            using var cover = new Still(picture, new Rectangle(m.Left, m.Top, width, height), all, to == null && guess == null ? default : black ? all : start, ex | 8);
            Rectangle Local(RECT r) => Rectangle.FromLTRB(r.Left - m.Left, r.Top - m.Top, r.Right - m.Left, r.Bottom - m.Top);
            var otherFrom = swap is { } s ? Local(s.From) : default;
            using var other = swap == null ? null : new Still(picture, new Rectangle(m.Left, m.Top, otherFrom.Width, otherFrom.Height), otherFrom, default, ex);
            // On the way out the video stays solid on top, while the still around it dissolves into the page.
            using var ghost = new Still(picture, new Rectangle(m.Left, m.Top, width, height), all, default, ex | 8);
            var on = to == null ? ghost : cover;
            var windows = to == null ? new Form[] { video, cover, ghost } : other != null ? [video, other, cover] : [video, cover];
            foreach (var f in windows)
            {
                f.AutoScaleMode = AutoScaleMode.None;
                SetLayeredWindowAttributes(f.Handle, 0, 255, 2);
            }
            int hide = 1;
            DwmSetWindowAttribute(video.Handle, 13, ref hide, 4); // DWMWA_CLOAK
            foreach (var (window, at) in live)
            {
                if (DwmRegisterThumbnail(cover.Handle, window, out var playing) != 0) continue;
                thumbs.Add(playing);
                RECT part = new() { Left = at.Left - m.Left, Top = at.Top - m.Top, Right = at.Right - m.Left, Bottom = at.Bottom - m.Top };
                var p = new THUMBNAIL { Flags = 1 | 2 | 4 | 8, Opacity = 255, Visible = 1, Target = part, Source = part };
                DwmUpdateThumbnailProperties(playing, ref p);
            }
            IntPtr second = IntPtr.Zero;
            if (other != null)
            {
                DwmSetWindowAttribute(other.Handle, 13, ref hide, 4);
                if (DwmRegisterThumbnail(cover.Handle, other.Handle, out second) == 0) thumbs.Add(second);
                Put(second, otherFrom);
            }
            DwmRegisterThumbnail(on.Handle, video.Handle, out thumb);
            Move(start);
            foreach (var f in windows)
            {
                int no = 1;
                DwmSetWindowAttribute(f.Handle, 3, ref no, 4); // no animation of Windows' own
                SetWindowPos(f.Handle, f != video && f != other ? AlwaysOnTop : IntPtr.Zero, 0, 0, 0, 0, NoSize | NoMove | NoActivate | 0x40);
                f.Update();
            }
            DwmFlush();
            shown.Set();

            RectangleF a = start, b = (to ?? guess) is { } goal ? Fit(goal, m, start) : start, at0 = start;
            var clock = Stopwatch.StartNew();
            double moved = 0, gone = -1;
            int frames = 0;
            string why = "";
            for (bool landed = false; ; )
            {
                Application.DoEvents();
                frames++;
                double now = clock.Elapsed.TotalMilliseconds;
                if (_drop && gone < 0) { gone = now; why = ", dropped"; }
                if (_land is { } land && !landed)
                {
                    landed = true; gone = now;
                    var there = Fit(land, m, start);
                    // About where it was going already: it goes on. Otherwise it turns from where it is now.
                    if (guess == null || Math.Abs(there.X - b.X) + Math.Abs(there.Y - b.Y) + Math.Abs(there.Width - b.Width) > 12) { a = at0; moved = now; }
                    b = there;
                }
                float k = (float)Ease(Math.Min(1, (now - moved) / Glide));
                at0 = Between(a, b, k);
                Move(Rectangle.Round(at0));
                if (swap is { } w) Put(second, Rectangle.Round(Between(otherFrom, Fit(w.To, m, otherFrom), k)));
                if (gone < 0 && (_ready && (to == null || now - moved >= Glide) || now > 1500 || now > 1000 && _wanted?.Invoke() == false)) { gone = now; if (!_ready) why = ", nothing came"; }
                if (gone >= 0)
                {
                    _gliding = false;
                    double left = 1 - (now - gone) / Dissolve, last = landed ? 1 - (now - Math.Max(gone, moved + Glide)) / 90 : left;
                    if (last <= 0) break;
                    SetLayeredWindowAttributes(cover.Handle, 0, (byte)(255 * Math.Max(0, left)), 2);
                    if (on != cover) SetLayeredWindowAttributes(on.Handle, 0, (byte)(255 * Math.Min(1, last)), 2);
                }
                // With the monitors off it does not wait for them.
                if (DwmFlush() != 0 || clock.Elapsed.TotalMilliseconds - now < 1) Thread.Sleep(4);
            }
            Program.Log($"glided {(to == null ? "out" : "in")}: ready after {gone:0} ms, {clock.ElapsedMilliseconds} ms in all, {frames} frames{why}");

            void Move(Rectangle at)
            {
                Put(thumb, at);
                if (on != cover) SetWindowRgn(on.Handle, CreateRectRgn(at.Left, at.Top, at.Right, at.Bottom), false);
            }
        }
        finally
        {
            foreach (var t in thumbs) DwmUnregisterThumbnail(t);
            if (thumb != IntPtr.Zero) DwmUnregisterThumbnail(thumb);
            SelectObject(picture, old);
            DeleteObject(bitmap);
            DeleteDC(picture);
            if (fine) timeEndPeriod(1);
        }
    }

    private static RectangleF Between(RectangleF a, RectangleF b, float k) => new(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k, a.Width + (b.Width - a.Width) * k, a.Height + (b.Height - a.Height) * k);

    private static double Ease(double t) => t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;

    /// <summary>In that place, in the shape the video has now.</summary>
    private static RectangleF Fit(RECT r, RECT m, Rectangle shape)
    {
        float w = r.Right - r.Left, h = r.Bottom - r.Top, f = Math.Min(w / shape.Width, h / shape.Height);
        float x = r.Left - m.Left + (w - shape.Width * f) / 2, y = r.Top - m.Top + (h - shape.Height * f) / 2;
        return new RectangleF(x, y, shape.Width * f, shape.Height * f);
    }

    private static void Put(IntPtr thumb, Rectangle at)
    {
        if (thumb == IntPtr.Zero) return;
        var p = new THUMBNAIL { Flags = 1 | 4 | 8, Opacity = 255, Visible = 1, Target = new RECT { Left = at.Left, Top = at.Top, Right = at.Right, Bottom = at.Bottom } };
        DwmUpdateThumbnailProperties(thumb, ref p);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);
    [DllImport("user32.dll")] internal static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] internal static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] internal static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int sx, int sy, uint how);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int sx, int sy, int sw, int sh, uint how);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool PatBlt(IntPtr dc, int x, int y, int w, int h, uint how);

    /// <summary>For looking at it frame by frame: --curtain x y folder, on a small part of the screen.</summary>
    public static void Test(string[] args)
    {
        int x = int.Parse(args[1]), y = int.Parse(args[2]);
        RECT R(Rectangle r) => new() { Left = x + r.Left, Top = y + r.Top, Right = x + r.Right, Bottom = y + r.Bottom };
        Form Scene(Color back, Rectangle movie)
        {
            var f = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, ShowInTaskbar = false, TopMost = true, AutoScaleMode = AutoScaleMode.None, Bounds = new Rectangle(x, y, 688, 288) };
            f.Paint += (_, e) =>
            {
                e.Graphics.Clear(Color.SteelBlue);
                using var b = new SolidBrush(back);
                e.Graphics.FillRectangle(b, 176, 0, 512, 288);
                e.Graphics.FillRectangle(Brushes.OrangeRed, movie);
                e.Graphics.DrawEllipse(Pens.White, movie);
                e.Graphics.DrawString("the app beside it", SystemFonts.DefaultFont, Brushes.White, 10, 10);
            };
            return f;
        }
        Rectangle monitor = new(0, 0, 688, 288), small = new(260, 60, 240, 135), large = new(176, 0, 512, 288);
        using var page = Scene(Color.White, small);
        using var full = Scene(Color.Black, large);
        page.Show(); page.Update(); Thread.Sleep(80);
        var clock = Stopwatch.StartNew();
        Show(R(monitor), R(small), R(large), false, () => true);
        Program.Log($"curtain: there after {clock.ElapsedMilliseconds} ms");
        var frames = new List<(long At, Bitmap Picture)>();
        void Shoot(int ms)
        {
            for (long end = clock.ElapsedMilliseconds + ms; clock.ElapsedMilliseconds < end; Application.DoEvents())
            {
                var b = new Bitmap(688, 288);
                using var g = Graphics.FromImage(b);
                IntPtr to = g.GetHdc(), screen = GetDC(IntPtr.Zero);
                BitBlt(to, 0, 0, 688, 288, screen, x, y, 0x40CC0020); // layered windows too
                ReleaseDC(IntPtr.Zero, screen);
                g.ReleaseHdc(to);
                frames.Add((clock.ElapsedMilliseconds, b));
            }
        }
        full.TopMost = false; full.Show(); full.Update();
        SetWindowPos(full.Handle, page.Handle, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
        page.Hide();
        Shoot(330); Reveal(); Shoot(250);
        Wait(500);
        Show(R(monitor), R(large), null, false, () => true);
        page.Show(); SetWindowPos(page.Handle, full.Handle, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
        full.Hide(); Shoot(60);
        Land(R(small)); Shoot(330);
        for (int i = 0; i < frames.Count; i++) frames[i].Picture.Save(Path.Combine(args[3], $"{i:00}-{frames[i].At:0000}.png"));
    }
}
