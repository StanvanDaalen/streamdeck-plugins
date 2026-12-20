using System.Drawing;
using System.Windows.Forms;
using static SideVideo.Win;

namespace SideVideo;

/// <summary>The strip between two of three videos above each other: plain black, so you do not see what is behind it. With the mouse there, Bar comes.</summary>
internal sealed class Strip : Form
{
    private static readonly object Gate = new();
    private static Strip? _open;

    /// <summary>Called all the time. at: the strip, or nothing; video: ours, it lies right above that.</summary>
    public static void Set(RECT? at, IntPtr video)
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
            if (_open is { } f) { f.Later(() => f.Follow(r, video)); return; }
            var strip = _open = new Strip();
            var thread = new Thread(() =>
            {
                try { strip.Follow(r, video); Application.Run(strip); }
                catch (Exception e) { Program.Log("strip: " + e.Message); lock (Gate) if (_open == strip) _open = null; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    private void Later(Action what) { if (IsHandleCreated) try { BeginInvoke(what); } catch (InvalidOperationException) { } }

    private RECT _at;

    private Strip()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Text = "Video Snap strip";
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

    private void Follow(RECT at, IntPtr video)
    {
        if (!at.Equals(_at)) { _at = at; Bounds = new Rectangle(at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top); }
        if (!IsHandleCreated) return;
        var above = GetWindow(video, 3); // GW_HWNDPREV
        if (above == Handle) return;
        bool top = above == IntPtr.Zero || (GetWindowLong(above, -20) & 8) != 0;
        SetWindowPos(Handle, top ? IntPtr.Zero : above, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
    }

    /// <summary>A half of the strip: the left one is for the video above it, the right one for the video below it.</summary>
    public static RECT Half(RECT strip, bool right)
    {
        int middle = (strip.Left + strip.Right) / 2;
        if (right) strip.Left = middle; else strip.Right = middle;
        return strip;
    }
}
