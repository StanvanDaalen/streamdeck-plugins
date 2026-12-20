using System.Drawing;
using System.Windows.Forms;
using static SideVideo.Win;

namespace SideVideo;

/// <summary>
/// With three videos above each other there is a strip left above each one: its title, its sound and a way out. A click
/// on the title: you hear only this one; once more: all of them again. It never takes the focus from the video, and lies
/// right above the video's window, so under any other window you put there.
/// </summary>
internal sealed class Bar : Form
{
    private static readonly object Gate = new();
    private static Bar? _open;
    private static bool _muted;

    /// <summary>sound, only or leave: what was clicked.</summary>
    public static event Action<string>? Clicked;

    public static bool IsOpen => _open != null;

    /// <summary>Called all the time: shows it there, keeps it right, or takes it away.</summary>
    public static void Set(RECT? at, IntPtr video, string side)
    {
        lock (Gate)
        {
            if (at is not { } r)
            {
                if (_open is not { } old) return;
                _open = null;
                if (old.IsHandleCreated) try { old.BeginInvoke(old.Close); } catch (InvalidOperationException) { }
                return;
            }
            var title = Title(video);
            foreach (var end in new[] { " - Google Chrome", " - YouTube" }) if (title.EndsWith(end)) title = title[..^end.Length];
            if (title.StartsWith('(') && title.IndexOf(") ") is > 0 and < 6 and var i) title = title[(i + 2)..]; // the number of notifications
            if (_open is { } f) { if (f.IsHandleCreated) try { f.BeginInvoke(() => f.Follow(r, video, title, side)); } catch (InvalidOperationException) { } return; }
            var bar = _open = new Bar();
            var thread = new Thread(() =>
            {
                try { bar.Follow(r, video, title, side); Application.Run(bar); }
                catch (Exception e) { Program.Log("bar: " + e.Message); lock (Gate) if (_open == bar) _open = null; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    public static void SetMuted(bool muted)
    {
        _muted = muted;
        lock (Gate) if (_open is { IsHandleCreated: true } f) try { f.BeginInvoke(f.Invalidate); } catch (InvalidOperationException) { }
    }

    private readonly ToolTip _tip = new() { ShowAlways = true };
    private string _title = "";
    private RECT _at;
    private int _hover = -1; // 0 the sound, 1 the title, 2 the cross

    private Bar()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80; p.Style |= unchecked((int)0x80000000); return p; } // not activated, not in Alt+Tab; a popup: others are at least 39 high
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = 3; return; } // WM_MOUSEACTIVATE
        base.WndProc(ref m);
    }

    private void Follow(RECT at, IntPtr video, string title, string side)
    {
        if (!at.Equals(_at)) { _at = at; Bounds = new Rectangle(at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top); Text = "Video Snap bar " + side; Invalidate(); }
        if (title != _title) { _title = title; Invalidate(); }
        if (!IsHandleCreated) return;
        var above = GetWindow(video, 3); // GW_HWNDPREV
        if (above == Handle) return;
        bool top = above == IntPtr.Zero || (GetWindowLong(above, -20) & 8) != 0;
        SetWindowPos(Handle, top ? IntPtr.Zero : above, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
    }

    private Rectangle Part(int i) => i switch
    {
        0 => new(0, 0, Height + Height / 2, Height),
        2 => new(Width - Height - Height / 2, 0, Height + Height / 2, Height),
        _ => new(Height + Height / 2, 0, Width - 3 * Height, Height),
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Color.FromArgb(24, 24, 24));
        if (_hover >= 0)
        {
            using var lit = new SolidBrush(_hover == 2 ? Color.FromArgb(196, 43, 28) : Color.FromArgb(52, 52, 52));
            g.FillRectangle(lit, Part(_hover));
        }
        using var icons = new Font("Segoe MDL2 Assets", Height * .44f, GraphicsUnit.Pixel);
        using var font = new Font("Segoe UI", Height * .44f, GraphicsUnit.Pixel);
        var color = _muted ? Color.FromArgb(130, 130, 130) : Color.White;
        const TextFormatFlags middle = TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, _muted ? "\uE74F" : "\uE767", icons, Part(0), color, middle);
        TextRenderer.DrawText(g, _title, font, Part(1), color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        TextRenderer.DrawText(g, "\uE711", icons, Part(2), Color.White, middle);
    }

    private int At(Point p) => Enumerable.Range(0, 3).First(i => i == 2 || Part(i).Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int at = At(e.Location);
        if (at == _hover) return;
        _hover = at;
        _tip.SetToolTip(this, at switch { 0 => _muted ? "Geluid aan" : "Geluid uit", 1 => "Alleen deze video horen", _ => "Uit Video Snap" });
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !ClientRectangle.Contains(e.Location)) return;
        var what = At(e.Location) switch { 0 => "sound", 1 => "only", _ => "leave" };
        ThreadPool.QueueUserWorkItem(_ => Clicked?.Invoke(what));
    }

    protected override void Dispose(bool disposing) { if (disposing) _tip.Dispose(); base.Dispose(disposing); }
}
