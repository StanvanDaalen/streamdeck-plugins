using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static SideVideo.Win;

namespace SideVideo;

/// <summary>
/// The strip between two of three videos above each other: there the one flows over into the other. The videos themselves
/// stay as they are. The strip goes on with what is at the edge of each video, mirrored, so it connects without a seam; from
/// the top down the upper one makes way for the lower one. Windows draws it, live, from the windows of the videos: a row of
/// thin slices, each a live preview (DWM thumbnail) with its own transparency. So it costs no work here and is never late.
/// </summary>
internal sealed class Melt : Form
{
    private const int Slice = 2;
    private const int Edge = 3; // this much of both videos goes under it: their outer lines are often dark
    private static readonly object Gate = new();
    private static Melt? _open;

    /// <summary>Called all the time. at: the strip; upper and lower: the windows, and where in them the strip starts and ends; video: ours, it lies right above that.</summary>
    public static void Set(RECT? at, IntPtr upper, int end, IntPtr lower, int start, IntPtr video)
    {
        lock (Gate)
        {
            if (at is not { } r)
            {
                if (_open is not { } old) return;
                _open = null;
                old.Later(old.Close);
                return;
            }
            if (_open is { } f) { f.Later(() => f.Follow(r, upper, end, lower, start, video)); return; }
            var melt = _open = new Melt();
            var thread = new Thread(() =>
            {
                try { melt.Follow(r, upper, end, lower, start, video); Application.Run(melt); }
                catch (Exception e) { Program.Log("melt: " + e.Message); lock (Gate) if (_open == melt) _open = null; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    private void Later(Action what) { if (IsHandleCreated) try { BeginInvoke(what); } catch (InvalidOperationException) { } }

    private readonly List<IntPtr> _slices = [];
    private (RECT, IntPtr, int, IntPtr, int) _is;

    private Melt()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Text = "Video Snap melt";
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80000 | 0x80; p.Style |= unchecked((int)0x80000000); return p; } // not activated, layered, not in Alt+Tab; a popup
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = 3; return; } // WM_MOUSEACTIVATE
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetLayeredWindowAttributes(Handle, 0, 0, 2);
        Fill();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new System.Windows.Forms.Timer { Interval = 10 };
        timer.Tick += (_, _) =>
        {
            double k = Math.Min(1, clock.ElapsedMilliseconds / 250.0);
            SetLayeredWindowAttributes(Handle, 0, (byte)(255 * k), 2);
            if (k >= 1) timer.Dispose();
        };
        timer.Start();
        FormClosed += (_, _) => timer.Dispose();
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { Empty(); base.OnFormClosed(e); }

    private void Empty() { foreach (var t in _slices) DwmUnregisterThumbnail(t); _slices.Clear(); }

    private void Follow(RECT at, IntPtr upper, int end, IntPtr lower, int start, IntPtr video)
    {
        at.Top -= Edge; at.Bottom += Edge;
        if (!_is.Equals((at, upper, end, lower, start)))
        {
            _is = (at, upper, end, lower, start);
            Bounds = new Rectangle(at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top);
            if (IsHandleCreated) Fill();
        }
        if (!IsHandleCreated) return;
        if (VideoWindow.IsOver(upper, video)) video = upper; // over both
        var above = GetWindow(video, 3); // GW_HWNDPREV
        if (above == Handle) return;
        bool top = above == IntPtr.Zero || (GetWindowLong(above, -20) & 8) != 0;
        SetWindowPos(Handle, !top ? above : (GetWindowLong(video, -20) & 8) != 0 ? AlwaysOnTop : IntPtr.Zero, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
    }

    private void Fill()
    {
        Empty();
        var (at, upper, end, lower, start) = _is;
        int width = at.Right - at.Left, height = at.Bottom - at.Top;
        bool fine = true; // from one dot inside the edge: that can be a mix with what lies beside it
        for (int y = 0; y < height; y += Slice) fine &= Put(upper, y, end - 2 * Edge - y - Slice, 255); // the upper one, upside down
        for (int y = 0; y < height; y += Slice)
        {
            double k = (y + Slice / 2.0) / height;
            fine &= Put(lower, y, start + 2 * Edge + height - y - Slice, (byte)Math.Round(255 * k * k * (3 - 2 * k))); // over it, more and more
        }
        if (!fine) Program.Log("melt: not all of it could be drawn");

        bool Put(IntPtr window, int y, int from, byte seen)
        {
            if (DwmRegisterThumbnail(Handle, window, out var t) != 0) return false;
            _slices.Add(t);
            var p = new THUMBNAIL
            {
                Flags = 1 | 2 | 4 | 8, Visible = 1, Opacity = seen,
                Target = new RECT { Left = 0, Top = y, Right = width, Bottom = y + Slice },
                Source = new RECT { Left = 0, Top = from, Right = width, Bottom = from + Slice },
            };
            return DwmUpdateThumbnailProperties(t, ref p) == 0;
        }
    }

    /// <summary>For looking at it: --melt x y folder, between two made-up videos.</summary>
    public static void Test(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        int x = int.Parse(args[1]), y = int.Parse(args[2]);
        const int w = 1080, h = 300, gap = 48;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Form Scene(int top, bool night)
        {
            var f = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, ShowInTaskbar = false, TopMost = true, AutoScaleMode = AutoScaleMode.None, Bounds = new Rectangle(x, top, w, h) };
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(f, true);
            f.Paint += (_, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float t = clock.ElapsedMilliseconds / 1000f;
                using var sky = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, w, h), night ? Color.FromArgb(43, 27, 82) : Color.FromArgb(90, 165, 220), night ? Color.FromArgb(240, 163, 92) : Color.FromArgb(207, 230, 242), 90f);
                g.FillRectangle(sky, 0, 0, w, h);
                if (night) { g.FillEllipse(Brushes.Moccasin, 700 + 40 * t, -30, 110, 110); g.FillRectangle(Brushes.MidnightBlue, 0, 230, w, 70); return; }
                g.FillRectangle(Brushes.SeaGreen, 0, 150, w, 150);
                g.FillPolygon(Brushes.DimGray, new Point[] { new(480, 150), new(600, 150), new(900, 300), new(180, 300) });
                g.FillRectangle(Brushes.Firebrick, 420 + 60 * t, 215, 150, 85);
                g.FillRectangle(Brushes.White, 520, 250, 24, 50);
            };
            return f;
        }
        using var one = Scene(y, false);
        using var two = Scene(y + h + gap, true);
        one.Show(); two.Show();
        foreach (var f in new[] { one, two }) { int none = unchecked((int)0xFFFFFFFE); DwmSetWindowAttribute(f.Handle, 34, ref none, 4); } // without Windows' own thin border
        for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
        var strip = new RECT { Left = x, Top = y + h, Right = x + w, Bottom = y + h + gap };
        if (args[3] == "-") // how heavy it is: without and with two strips in turns, see load.ps1
        {
            using var second = new Melt();
            for (int round = 0; round < 6; round++)
            {
                bool on = round % 2 == 1;
                Set(on ? strip : null, one.Handle, h, two.Handle, 0, two.Handle);
                if (on) { var low = strip; low.Top += h + gap; low.Bottom += h + gap; second.Follow(low, two.Handle, h, one.Handle, 0, two.Handle); second.Show(); } else second.Hide();
                for (long end = clock.ElapsedMilliseconds + 1500; clock.ElapsedMilliseconds < end; Thread.Sleep(14)) { one.Invalidate(); two.Invalidate(); Application.DoEvents(); }
                Program.Log(on ? "with" : "without");
                for (long end = clock.ElapsedMilliseconds + 5000; clock.ElapsedMilliseconds < end; Thread.Sleep(14)) { one.Invalidate(); two.Invalidate(); Application.DoEvents(); }
                Program.Log("end");
            }
            return;
        }
        Set(strip, one.Handle, h, two.Handle, 0, two.Handle);
        for (int shot = 0; shot < 3; shot++)
        {
            for (int i = 0; i < 60; i++)
            {
                one.Invalidate(); two.Invalidate(); Application.DoEvents(); Thread.Sleep(10);
                if (i % 10 == 0) Set(strip, one.Handle, h, two.Handle, 0, two.Handle);
                if (shot == 2 && i == 5) { Bar.SetMuted(false); Bar.Set(Strip.Half(strip, false), strip, "Formule 1: de race van vandaag", "top", true); }
            }
            using var b = new Bitmap(w, 2 * h + gap, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(b))
            {
                IntPtr to = g.GetHdc(), screen = Curtain.GetDC(IntPtr.Zero);
                Curtain.BitBlt(to, 0, 0, b.Width, b.Height, screen, x, y, 0x40CC0020);
                Curtain.ReleaseDC(IntPtr.Zero, screen);
                g.ReleaseHdc(to);
            }
            b.Save(Path.Combine(args[3], $"melt-{shot}.png"), ImageFormat.Png);
        }
    }
}
