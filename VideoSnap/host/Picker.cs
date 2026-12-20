using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static SideVideo.Win;

namespace SideVideo;

/// <summary>
/// The choice of a window for the free space, like the one Windows shows after snapping a window: every open window
/// with a live preview. Windows' own one cannot be opened for a part of this size, so this is a look-alike.
/// Before them come the browser's other tabs with a video, where there is room for a second one.
/// It never takes the focus, so the keyboard keeps working for the video. Esc or a click elsewhere closes it.
/// </summary>
internal sealed class Picker : Form
{
    /// <summary>A tab with a video; image: what it shows, a jpeg in base64, or nothing.</summary>
    public sealed record Tab(int Id, string Title, string Image);

    private sealed record Card(IntPtr Window, string Title, Bitmap? Icon, bool Minimized, int Tab = 0, Bitmap? Image = null)
    {
        public Rectangle Box, Preview;
        public IntPtr Thumb;
    }

    private static readonly object Gate = new();
    private static Picker? _open;
    private static int _turn;

    public static bool IsOpen => _open != null;

    public static bool Is(IntPtr h) { lock (Gate) return _open is { IsHandleCreated: true } f && f._handle == h; }
    private IntPtr _handle;

    /// <summary>Shows the choice on this part; chosen runs on another thread.</summary>
    public static void Open(RECT part, IntPtr video, IntPtr[] first, Func<List<Tab>> tabs, Action<IntPtr, int> chosen)
    {
        CloseOpen();
        int turn;
        lock (Gate) turn = ++_turn;
        var thread = new Thread(() =>
        {
            Picker? mine = null;
            try
            {
                var cards = tabs().Where(t => Only is not { Length: > 0 } || t.Title.StartsWith(Only))
                    .Select(t => new Card(IntPtr.Zero, t.Title, null, true, t.Id, Decode(t.Image))).Concat(Windows(video)).ToList();
                // What was beside the video already goes first.
                cards = cards.OrderBy(c => Array.IndexOf(first, c.Window) is var i && i >= 0 && c.Window != IntPtr.Zero ? i : first.Length).ToList();
                if (cards.Count == 0) return;
                using var form = new Picker(part, cards, chosen);
                lock (Gate)
                {
                    if (turn != _turn) return; // closed, or a newer one, before this one was there
                    _open = mine = form;
                }
                Application.Run(form);
            }
            catch (Exception e) { Program.Log("picker: " + e.Message); }
            finally { lock (Gate) if (mine != null && _open == mine) _open = null; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public static void CloseOpen()
    {
        lock (Gate)
        {
            _turn++;
            if (_open is not { } f) return;
            _open = null;
            f._closing = true;
            if (f.IsHandleCreated) try { f.BeginInvoke(f.Close); } catch (InvalidOperationException) { }
        }
    }

    // ---------- the windows to choose from: the same ones Alt+Tab shows, the last used first ----------

    private static List<Card> Windows(IntPtr video)
    {
        var list = new List<Card>();
        EnumWindows((h, _) =>
        {
            if (h != video && Choosable(h)) list.Add(new Card(h, Title(h), IconOf(h), IsIconic(h)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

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

    private readonly List<Card> _cards;
    private readonly Action<IntPtr, int> _chosen;
    private readonly RECT _part;
    private float _scale = 1;
    private int _hover = -1;
    private bool _mouseWasDown = true; // the click that opened it does not close it
    private volatile bool _closing;

    private Picker(RECT part, List<Card> cards, Action<IntPtr, int> chosen)
    {
        _part = part; _cards = cards; _chosen = chosen;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        Text = "Side Video picker";
        BackColor = Color.FromArgb(32, 32, 32);
        DoubleBuffered = true;
        Bounds = new Rectangle(part.Left, part.Top, part.Right - part.Left, part.Bottom - part.Top);
        Cursor = Cursors.Default;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x8 | 0x80; // not activated, always on top, not in Alt+Tab
            return p;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = 3; return; } // WM_MOUSEACTIVATE: the click counts, the focus stays with the video
        base.WndProc(ref m);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_closing) { Close(); return; }
        Program.Log($"picker: {_cards.Count(c => c.Tab == 0)} windows, {_cards.Count(c => c.Tab != 0)} tabs");
        var timer = new System.Windows.Forms.Timer { Interval = 40 };
        timer.Tick += (_, _) =>
        {
            // A click somewhere else: you want to go on watching, or chose a window yourself.
            bool down = (GetAsyncKeyState(1) & 0x8000) != 0;
            if (down && !_mouseWasDown && !Bounds.Contains(Cursor.Position)) Close();
            _mouseWasDown = down;
        };
        timer.Start();
        FormClosed += (_, _) => timer.Dispose();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _handle = Handle;
        _scale = Math.Max(1, GetDpiForWindow(Handle) / 96f);
        SetWindowPos(Handle, AlwaysOnTop, _part.Left, _part.Top, _part.Right - _part.Left, _part.Bottom - _part.Top, NoActivate);
        Arrange();
        foreach (var c in _cards)
        {
            if (c.Tab != 0 || c.Minimized || DwmRegisterThumbnail(Handle, c.Window, out c.Thumb) != 0) continue;
            // The preview fits inside its place, in the window's own shape.
            DwmQueryThumbnailSourceSize(c.Thumb, out var size);
            if (size.Width <= 0 || size.Height <= 0) continue;
            float f = Math.Min(c.Preview.Width / (float)size.Width, c.Preview.Height / (float)size.Height);
            int w = (int)(size.Width * f), h = (int)(size.Height * f);
            int x = c.Preview.X + (c.Preview.Width - w) / 2, y = c.Preview.Y + (c.Preview.Height - h) / 2;
            var p = new THUMBNAIL
            {
                Flags = 1 | 8, Visible = 1, // where, and that it shows
                Target = new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h },
            };
            DwmUpdateThumbnailProperties(c.Thumb, ref p);
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Program.Log("picker: closed");
        foreach (var c in _cards)
        {
            if (c.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(c.Thumb);
            c.Icon?.Dispose();
            c.Image?.Dispose();
        }
        base.OnFormClosed(e);
    }

    private int S(float v) => (int)Math.Round(v * _scale);

    /// <summary>The fewest columns with which every window fits; centered, like Windows does.</summary>
    private void Arrange()
    {
        int gap = S(16), margin = S(28), head = S(40);
        int width = ClientSize.Width - 2 * margin, height = ClientSize.Height - 2 * margin;
        int columns = 1, w, h, rows;
        while (true)
        {
            w = Math.Min((width - (columns - 1) * gap) / columns, S(420));
            h = head + w * 9 / 16 + S(8);
            rows = (_cards.Count + columns - 1) / columns;
            if (rows * h + (rows - 1) * gap <= height || w < S(170)) break;
            columns++;
        }
        int fit = Math.Max(1, (height + gap) / (h + gap));
        if (rows > fit) { _cards.RemoveRange(fit * columns, _cards.Count - fit * columns); rows = fit; }
        if (_cards.Count > 1 && columns == 1 && width >= 2 * S(300) + gap) // two beside each other reads better than a tall list
        {
            columns = 2; w = Math.Min((width - gap) / 2, S(420)); h = head + w * 9 / 16 + S(8); rows = (_cards.Count + 1) / 2;
        }
        int top = (ClientSize.Height - rows * h - (rows - 1) * gap) / 2;
        for (int i = 0; i < _cards.Count; i++)
        {
            int row = i / columns, inRow = Math.Min(columns, _cards.Count - row * columns);
            int left = (ClientSize.Width - inRow * w - (inRow - 1) * gap) / 2;
            var box = new Rectangle(left + i % columns * (w + gap), top + row * (h + gap), w, h);
            _cards[i].Box = box;
            _cards[i].Preview = new Rectangle(box.X + S(8), box.Y + head, box.Width - S(16), box.Height - head - S(8));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using var font = new Font("Segoe UI", S(13), GraphicsUnit.Pixel);
        for (int i = 0; i < _cards.Count; i++)
        {
            var c = _cards[i];
            using (var path = Round(c.Box, S(8)))
            {
                using var back = new SolidBrush(i == _hover ? Color.FromArgb(70, 70, 70) : Color.FromArgb(45, 45, 45));
                g.FillPath(back, path);
                if (i == _hover) { using var pen = new Pen(Color.White, S(2)); g.DrawPath(pen, path); }
            }
            int icon = S(18), x = c.Box.X + S(12);
            if (c.Tab != 0)
            {
                // A play mark instead of a program's icon; the picture below it.
                using (var red = new SolidBrush(Color.FromArgb(230, 50, 50))) using (var mark = Round(new Rectangle(x, c.Box.Y + S(13), S(20), S(14)), S(4))) g.FillPath(red, mark);
                g.FillPolygon(Brushes.White, new PointF[] { new(x + S(8), c.Box.Y + S(16)), new(x + S(8), c.Box.Y + S(24)), new(x + S(14), c.Box.Y + S(20)) });
                x += S(28);
                if (c.Image != null)
                {
                    float f = Math.Min(c.Preview.Width / (float)c.Image.Width, c.Preview.Height / (float)c.Image.Height);
                    float w = c.Image.Width * f, h = c.Image.Height * f;
                    g.DrawImage(c.Image, c.Preview.X + (c.Preview.Width - w) / 2, c.Preview.Y + (c.Preview.Height - h) / 2, w, h);
                }
                else g.FillRectangle(Brushes.Black, c.Preview);
            }
            if (c.Icon != null) { g.DrawImage(c.Icon, x, c.Box.Y + S(11), icon, icon); x += icon + S(8); }
            TextRenderer.DrawText(g, c.Title, font, new Rectangle(x, c.Box.Y, c.Box.Right - S(10) - x, S(40)), Color.White,
                TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (c.Thumb == IntPtr.Zero && c.Icon != null) // minimized: there is no picture of it
            {
                int big = S(56);
                g.DrawImage(c.Icon, c.Preview.X + (c.Preview.Width - big) / 2, c.Preview.Y + (c.Preview.Height - big) / 2, big, big);
            }
        }
    }

    private static GraphicsPath Round(Rectangle r, int radius)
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

    protected override void OnMouseMove(MouseEventArgs e) => Hover(_cards.FindIndex(c => c.Box.Contains(e.Location)));
    protected override void OnMouseLeave(EventArgs e) => Hover(-1);

    private void Hover(int i)
    {
        if (i == _hover) return;
        _hover = i;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var card = _cards.Find(c => c.Box.Contains(e.Location));
        Close(); // beside the windows: no choice
        if (card != null) ThreadPool.QueueUserWorkItem(_ => _chosen(card.Window, card.Tab));
    }
}
