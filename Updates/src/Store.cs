using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PluginInstaller;

namespace PluginStore
{
    /// <summary>
    /// The window, in the look of the Stream Deck app: groups and plugins that fold open, and a bar of its own at the bottom for the updates.
    /// It is drawn in one go by Draw, which also notes where you can click (Spot). What it does is in Store.Work.cs.
    /// </summary>
    internal sealed partial class Store : Form
    {
        // The colors of the Stream Deck app.
        private static readonly Color Back = Hex(0x2d2d2d), Panel = Hex(0x292929), Deep = Hex(0x222222), Edge = Hex(0x242424), Field = Hex(0x3b3b3b), Pill = Hex(0x3a3a3a), Over = Hex(0x484848), Bar = Hex(0x3a3a3c), Rim = Hex(0x505054),
            Text1 = Hex(0xf2f2f2), Text2 = Hex(0xb4b4b6), Text3 = Hex(0x8e8e92), Blue = Hex(0x2f6fe4), BlueOver = Hex(0x4681ee), Orange = Hex(0xff9f1c), Green = Hex(0x4cc26c), Red = Hex(0xf06058);
        private static Color Hex(int c) => Color.FromArgb(255, c >> 16, c >> 8 & 255, c & 255);

        private static readonly Font Strong = new Font("Segoe UI", 10.5f, FontStyle.Bold), Semi = new Font("Segoe UI Semibold", 9.75f), Plain = new Font("Segoe UI", 9.75f), Small = new Font("Segoe UI", 9f), Tiny = new Font("Segoe UI Semibold", 8.25f);

        private const int Side = 28, HeadHigh = 72, Foot = 104, GroupHigh = 52, RowHigh = 62;

        /// <summary>Something you can click, at its place in the window.</summary>
        private sealed class Spot { public string Id, Name; public Rectangle Box; public Action Click; public bool Listed, Off; public bool? Open; }

        /// <summary>Windows draws the hint in an empty box too dark to read here.</summary>
        private sealed class Search : TextBox
        {
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg != 0xF || TextLength > 0) return;
                using (var g = CreateGraphics()) TextRenderer.DrawText(g, "Search plugins", Font, ClientRectangle, Hex(0xa0a0a4), BackColor, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            }
            protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        }

        private readonly Search _find = new Search { AutoSize = false, BorderStyle = BorderStyle.None, BackColor = Field, ForeColor = Text1, Font = Plain, AccessibleName = "Search" };
        private readonly ToolTip _tip = new ToolTip { AutoPopDelay = 20000 };
        private readonly System.Windows.Forms.Timer _clock = new System.Windows.Forms.Timer { Interval = 15 };
        private readonly HashSet<string> _open = new HashSet<string>();
        private readonly Dictionary<string, float> _fold = new Dictionary<string, float>();
        private List<Spot> _spots = new List<Spot>();
        private string _over, _down, _focus;
        private bool _keys;
        private float _scroll, _goal, _spin;
        private int _high, _grab = -1;
        private Graphics _g;

        private static int At(float n) => (int)Math.Round(n * Style.Scale);
        private Rectangle ListBox => new Rectangle(0, At(HeadHigh), ClientSize.Width, Math.Max(1, ClientSize.Height - At(HeadHigh + Foot)));

        private void Dress()
        {
            Style.Dress(this, "Stream Deck Plugins");
            BackColor = Back;
            ForeColor = Text1;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            DoubleBuffered = ResizeRedraw = true;
            ClientSize = new Size(At(880), At(760));
            var room = Screen.PrimaryScreen.WorkingArea;
            if (Height > room.Height) Height = room.Height;
            MinimumSize = new Size(At(640), At(480));
            Controls.Add(_find);
            _find.TextChanged += (s, e) => { _goal = _scroll = 0; Invalidate(); };
            _find.GotFocus += (s, e) => { _focus = null; Invalidate(); };
            _find.LostFocus += (s, e) => Invalidate();
            HandleCreated += (s, e) => DeckIcon();
            Shown += (s, e) => ActiveControl = null; // not in the search box right away
            _clock.Tick += (s, e) => Move1();
            FormClosed += (s, e) => _clock.Dispose();
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendIcon(IntPtr w, int m, IntPtr size, IntPtr icon);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIconsW(string file, int index, int wide, int high, IntPtr[] icons, uint[] ids, uint count, uint flags);

        /// <summary>The icon of the Stream Deck app on this PC; it is Elgato's, so it does not come along with this program.</summary>
        private void DeckIcon()
        {
            try
            {
                string file = null;
                using (var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"streamdeck\shell\open\command")) file = (k?.GetValue(null) as string)?.Split('"').FirstOrDefault(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                if (file == null || !File.Exists(file)) file = Environment.ExpandEnvironmentVariables(@"%ProgramW6432%\Elgato\StreamDeck\StreamDeck.exe");
                bool deck = File.Exists(file);
                Icon = Icon.ExtractAssociatedIcon(deck ? file : Application.ExecutablePath);
                if (!deck) return;
                foreach (var (kind, size) in new[] { (0, SystemInformation.SmallIconSize.Width), (1, SystemInformation.IconSize.Width) }) // sharp at both sizes
                {
                    var one = new IntPtr[1];
                    if (PrivateExtractIconsW(file, 0, size, size, one, new uint[1], 1, 0) == 1 && one[0] != IntPtr.Zero) SendIcon(Handle, 0x80, (IntPtr)kind, one[0]);
                }
            }
            catch (Exception) { } // then it has the standard icon
        }

        // ---------- Moving ----------

        private void Move1()
        {
            bool busy = false;
            foreach (var id in _fold.Keys.ToList())
            {
                float to = _open.Contains(id) ? 1 : 0, now = _fold[id];
                if (now == to) continue;
                now += (to - now) * .3f;
                if (Math.Abs(to - now) < .01f) now = to;
                _fold[id] = now;
                busy = true;
            }
            if (_scroll != _goal) { _scroll += (_goal - _scroll) * .35f; if (Math.Abs(_goal - _scroll) < .7f) _scroll = _goal; busy = true; }
            if (_loading || _busy) { _spin = (_spin + 6) % 360; busy = true; }
            if (busy) Invalidate(); else _clock.Stop();
        }

        private void Go1() { if (!_still) _clock.Start(); Invalidate(); }

        private float Fold(string id)
        {
            if (!_fold.TryGetValue(id, out var f) || _still) _fold[id] = f = _open.Contains(id) ? 1 : 0;
            return f;
        }

        private void Flip(string id)
        {
            Fold(id);
            if (!_open.Remove(id)) _open.Add(id);
            Go1();
        }

        private void ScrollTo(float y, bool slow = true)
        {
            _goal = Math.Max(0, Math.Min(y, _high - ListBox.Height));
            if (!slow || _still) _scroll = _goal;
            Go1();
        }

        // ---------- Drawing ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            _g = e.Graphics;
            _g.SmoothingMode = SmoothingMode.AntiAlias;
            _g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            _g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var spots = _spots;
            _spots = new List<Spot>();
            try
            {
                int was = _high;
                DrawList();
                if (_goal > Math.Max(0, _high - ListBox.Height)) { _goal = _scroll = Math.Max(0, _high - ListBox.Height); _spots.Clear(); Fill(ClientRectangle, Back); DrawList(); }
                DrawHead();
                DrawFoot();
                Focus1();
            }
            catch (Exception) { _spots = spots; throw; }
            finally { _g = null; }
        }

        private void Fill(Rectangle r, Color c) { using (var b = new SolidBrush(c)) _g.FillRectangle(b, r); }

        private static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private void Box(Rectangle r, float radius, Color c, Color? rim = null)
        {
            using (var p = Round(r, At(radius)))
            {
                using (var b = new SolidBrush(c)) _g.FillPath(b, p);
                if (rim is Color line) using (var pen = new Pen(line, Math.Max(1, Style.Scale))) _g.DrawPath(pen, p);
            }
        }

        private const TextFormatFlags Line = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter,
            Wrap = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.WordBreak;

        private void Say(string text, Font f, Color c, Rectangle r, TextFormatFlags how = Line) => TextRenderer.DrawText(_g, text, f, r, c, how);
        private int Wide(string text, Font f) => TextRenderer.MeasureText(_g, text, f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;

        /// <summary>Text over as many lines as it needs. Returns how high it is; only measures when draw is false.</summary>
        private int Lines(string text, Font f, Color c, int x, int y, int wide, bool draw)
        {
            int high = TextRenderer.MeasureText(_g, text, f, new Size(wide, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.WordBreak).Height;
            if (draw) Say(text, f, c, new Rectangle(x, y, wide, high), Wrap);
            return high;
        }

        private bool Spot1(string id, string name, Rectangle box, Action click, bool listed = false, bool off = false, bool? open = null)
        {
            _spots.Add(new Spot { Id = id, Name = name, Box = box, Click = click, Listed = listed, Off = off, Open = open });
            return !off && _over == id;
        }

        private enum Sign { Grid, Check, Down, Around, Find, Unfold, FoldIn, Right, Alert, Link }

        /// <summary>A line icon on a grid of 24.</summary>
        private void Icon1(Sign s, float x, float y, float size, Color c, float turn = 0, float thick = 1.8f)
        {
            var before = _g.Save();
            _g.TranslateTransform(x + size / 2, y + size / 2);
            _g.RotateTransform(turn);
            _g.ScaleTransform(size / 24, size / 24);
            _g.TranslateTransform(-12, -12);
            using (var pen = new Pen(c, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var p = new GraphicsPath())
            {
                void L(params float[] n) { p.StartFigure(); p.AddLines(Enumerable.Range(0, n.Length / 2).Select(i => new PointF(n[i * 2], n[i * 2 + 1])).ToArray()); }
                switch (s)
                {
                    case Sign.Grid: foreach (var a in new[] { 4f, 13.5f }) foreach (var b in new[] { 4f, 13.5f }) using (var q = Round(new RectangleF(a, b, 6.5f, 6.5f), 1.6f)) p.AddPath(q, false); break;
                    case Sign.Check: p.AddEllipse(3, 3, 18, 18); L(8, 12.3f, 11, 15.3f, 16, 9.3f); break;
                    case Sign.Down: L(12, 4, 12, 15); L(7.5f, 10.8f, 12, 15.3f, 16.5f, 10.8f); L(4, 16, 4, 20, 20, 20, 20, 16); break;
                    case Sign.Around: p.AddArc(3, 3, 18, 18, 180, 135); p.AddLine(18.36f, 5.64f, 21, 8); L(21, 3, 21, 8, 16, 8); p.StartFigure(); p.AddArc(3, 3, 18, 18, 0, 135); p.AddLine(5.64f, 18.36f, 3, 16); L(3, 21, 3, 16, 8, 16); break;
                    case Sign.Find: p.AddEllipse(4, 4, 12.5f, 12.5f); L(15, 15, 20, 20); break;
                    case Sign.Unfold: L(7, 9, 12, 4, 17, 9); L(7, 15, 12, 20, 17, 15); break;
                    case Sign.FoldIn: L(7, 4, 12, 9, 17, 4); L(7, 20, 12, 15, 17, 20); break;
                    case Sign.Right: L(9, 5.5f, 15.5f, 12, 9, 18.5f); break;
                    case Sign.Alert: L(12, 4, 21, 20, 3, 20, 12, 4); L(12, 10.5f, 12, 14.5f); L(12, 17.2f, 12, 17.3f); break;
                    case Sign.Link: L(13, 4.5f, 19.5f, 4.5f, 19.5f, 11); L(19, 5, 11, 13); L(17, 14, 17, 19.5f, 4.5f, 19.5f, 4.5f, 7, 10, 7); break;
                }
                _g.DrawPath(pen, p);
            }
            _g.Restore(before);
        }

        /// <summary>One line: what you see, a search box, and everything open or closed.</summary>
        private void DrawHead()
        {
            int w = ClientSize.Width, x = At(Side), y = At(16), high = At(40), one = Math.Max(1, At(1));
            Fill(new Rectangle(0, 0, w, At(HeadHigh)), Back);

            // The three lists in one frame; the one you see is blue.
            int updates = _catalog?.Updates ?? 0, pad = At(4);
            var tabs = new List<(string Id, string Text, Sign Sign, string Count, int Wide, int Number)>();
            foreach (var (id, text, sign, n) in new[] { ("all", "All", Sign.Grid, _catalog?.Entries.Count), ("have", "Installed", Sign.Check, _catalog?.Have), ("updates", "Updates", Sign.Down, updates > 0 ? updates : (int?)null) })
            {
                var count = n?.ToString();
                int number = count == null ? 0 : id == "updates" ? Math.Max(At(20), Wide(count, Tiny) + At(12)) : Wide(count, Small);
                tabs.Add((id, text, sign, count, At(12 + 18 + 7 + 14) + Wide(text, Semi) + (count == null ? 0 : number + At(7)), number));
            }
            var frame = new Rectangle(x, y, tabs.Sum(t => t.Wide) + pad * 2 + At(2) * 2, high);
            Box(frame, 9, Field, Rim);
            x += pad;
            foreach (var t in tabs)
            {
                var r = new Rectangle(x, y + pad, t.Wide, high - pad * 2);
                bool mine = _tab == t.Id, over = Spot1("tab:" + t.Id, t.Text + (t.Count == null ? "" : ", " + t.Count), r, () => { _tab = t.Id; _goal = _scroll = 0; Invalidate(); });
                if (mine || over) Box(r, 6, mine ? Blue : Over);
                Icon1(t.Sign, x + At(12), y + At(11), At(18), Text1);
                Say(t.Text, Semi, Text1, new Rectangle(x + At(37), r.Y, t.Wide, r.Height));
                if (t.Count != null)
                {
                    var n = new Rectangle(r.Right - At(13) - t.Number, r.Y, t.Number + 2, r.Height);
                    if (t.Id == "updates") { n = new Rectangle(n.X, y + At(10), t.Number, At(20)); Box(n, 10, Orange); Say(t.Count, Tiny, Color.Black, n, Line | TextFormatFlags.HorizontalCenter); }
                    else Say(t.Count, Small, mine ? Hex(0xd6e4ff) : Text3, n);
                }
                x += t.Wide + At(2);
            }

            bool any = _open.Any(o => o.StartsWith("p:")) || Groups().Any(g => _open.Contains("g:" + g));
            var word = any ? "Collapse all" : "Expand all";
            bool words = w > At(760); // in a small window only the icon
            int aw = words ? At(12 + 16 + 8 + 14) + Math.Max(Wide("Collapse all", Semi), Wide("Expand all", Semi)) : high;
            var all = new Rectangle(w - At(Side) - aw, y, aw, high);
            bool on = Spot1("fold", word, all, () => { foreach (var id in _spots.Select(s => s.Id).Where(i => i.StartsWith("p:") || i.StartsWith("g:")).ToList()) Fold(id); if (any) _open.Clear(); else foreach (var g in Groups()) _open.Add("g:" + g); Go1(); });
            Box(all, 9, on ? Over : Field, Rim);
            Icon1(any ? Sign.FoldIn : Sign.Unfold, all.X + At(12), y + At(12), At(16), Text1);
            if (words) Say(word, Semi, Text1, new Rectangle(all.X + At(36), y, aw, high));

            int from = frame.Right + At(12), fw = Math.Min(At(260), all.X - At(8) - from);
            var find = new Rectangle(all.X - At(8) - fw, y, fw, high);
            Box(find, 9, Field, _find.Focused ? Blue : Rim);
            Icon1(Sign.Find, find.X + At(12), y + At(12), At(16), Text2);
            var inside = new Rectangle(find.X + At(36), y + (high - Plain.Height) / 2, fw - At(46), Plain.Height + At(4));
            if (_find.Bounds != inside) _find.Bounds = inside;
            Fill(new Rectangle(0, At(HeadHigh) - one, w, one), Deep);
        }

        private void DrawList()
        {
            var box = ListBox;
            _g.SetClip(box);
            Fill(box, Panel);
            int top = box.Y - (int)Math.Round(_scroll), y = top;
            bool none = true, looking = _find.Text.Trim().Length > 0;
            if (_catalog != null && _tab == "all" && !looking && _catalog.Sets.Count > 0) y += DrawStart(y, box);
            if (_catalog != null)
                foreach (var g in Groups())
                {
                    var shown = _rows.Where(r => r.Entry.Group == g && Shows(r)).ToList();
                    if (shown.Count == 0) continue;
                    none = false;
                    // What you look for, and the updates, are never hidden in a closed group.
                    bool whole = looking || _tab == "updates";
                    float f = whole ? 1 : Fold("g:" + g);
                    DrawGroup(g, shown, y, f, whole);
                    y += At(GroupHigh);
                    int start = y, full = 0;
                    if (f > 0)
                    {
                        int end = f < 1 ? start + (int)(shown.Sum(HighOf) * f) : int.MaxValue;
                        if (f < 1) _g.SetClip(Rectangle.Intersect(box, new Rectangle(0, start, box.Width, Math.Max(0, end - start))));
                        foreach (var r in shown) full += DrawRow(r, start + full);
                        if (f < 1) _g.SetClip(box);
                    }
                    y = start + (int)(full * f);
                }
            _high = y - top + At(12);
            if (none)
            {
                _high = 0;
                bool good = !_loading && _problem == null && !looking && _tab == "updates";
                var c = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
                var sign = _loading ? Sign.Around : _problem != null ? Sign.Alert : looking ? Sign.Find : good ? Sign.Check : Sign.Grid;
                Icon1(sign, c.X - At(24), c.Y - At(62), At(48), good ? Green : Text3, _loading ? _spin : 0, 1.3f);
                Say(_loading ? "Getting the list from GitHub" : _problem != null ? "The list could not be loaded" : looking ? "Nothing found" : good ? "Everything is up to date" : "No plugins installed yet", Strong, Text1, new Rectangle(0, c.Y + At(2), box.Width, At(26)), Line | TextFormatFlags.HorizontalCenter);
                Say(_loading ? "" : _problem ?? (looking ? "Try another word, or look under All." : good ? "New versions show up here by themselves." : "Choose one under All."), Small, Text3, new Rectangle(At(40), c.Y + At(30), box.Width - At(80), At(44)), (Wrap | TextFormatFlags.HorizontalCenter));
            }
            _g.ResetClip();
            if (Thumb() is Rectangle t) Box(t, 5, _grab >= 0 || _over == "scroll" ? Hex(0x8a8a8a) : Hex(0x666666));
        }

        private Rectangle? Thumb()
        {
            var box = ListBox;
            if (_high <= box.Height) return null;
            int high = Math.Max(At(36), (int)((long)box.Height * box.Height / _high)), room = box.Height - high - At(8);
            return new Rectangle(box.Right - At(12), box.Y + At(4) + (int)(room * (_scroll / (_high - box.Height))), At(8), high);
        }

        private void DrawGroup(string g, List<Row> shown, int y, float f, bool whole)
        {
            int w = ClientSize.Width, high = At(GroupHigh), x = At(Side);
            var r = new Rectangle(0, y, w, high);
            bool over = whole ? false : Spot1("g:" + g, g, r, () => Flip("g:" + g), true, open: _open.Contains("g:" + g));
            if (!r.IntersectsWith(ListBox)) return;
            Fill(r, over ? Hex(0x343434) : Back);
            if (!whole) Icon1(Sign.Right, x - At(4), y + At(17), At(18), Text2, f * 90, 2);
            x += whole ? 0 : At(22);
            Say(g, Strong, Text1, new Rectangle(x, y, At(400), high));
            x += Wide(g, Strong) + At(10);
            Say(shown.Count.ToString(), Small, Text3, new Rectangle(x, y + At(1), At(60), high));
            int n = shown.Count(s => s.Entry.HasUpdate);
            if (n > 0 && _tab != "updates")
            {
                var text = n == 1 ? "1 update" : n + " updates";
                int wide = Wide(text, Tiny) + At(18);
                var p = new Rectangle(w - At(Side) - wide, y + At(15), wide, At(22));
                Box(p, 11, Color.FromArgb(46, Orange));
                Say(text, Tiny, Orange, p, Line | TextFormatFlags.HorizontalCenter);
            }
            Fill(new Rectangle(0, r.Bottom - Math.Max(1, At(1)), w, Math.Max(1, At(1))), Edge);
        }

        private int HighOf(Row r) { float f = Fold("p:" + r.Entry.Id); return At(RowHigh) + (f > 0 ? (int)(Details(r, 0, false) * f) : 0); }

        private int DrawRow(Row r, int y)
        {
            var e = r.Entry;
            var id = "p:" + e.Id;
            float f = Fold(id);
            int w = ClientSize.Width, high = At(RowHigh), more = f > 0 ? (int)(Details(r, y + high, false) * f) : 0;
            var all = new Rectangle(0, y, w, high + more);
            var row = new Rectangle(0, y, w, high);
            bool over = Spot1(id, $"{e.Name}. {e.Short}", row, () => Flip(id), true, open: _open.Contains(id));
            var k = Look1(r);
            bool seen = all.IntersectsWith(ListBox);
            if (seen && f > 0) Fill(all, Hex(0x262626));
            if (seen && over) Fill(row, Hex(0x313131));

            int x = At(Side), right = w - At(Side);
            if (seen) Icon1(Sign.Right, x - At(4), y + At(22), At(18), Text2, f * 90, 2);
            if (seen && e.Icon != null) _g.DrawImage(e.Icon, new Rectangle(x + At(22), y + At(11), At(40), At(40)));

            // At the right: a button, or the check mark with the version.
            int room;
            if (k.Button != null)
            {
                int bw = Math.Max(At(92), Wide(k.Button, Semi) + At(32));
                var b = new Rectangle(right - bw, y + At(14), bw, At(34));
                bool on = Spot1("get:" + e.Id, k.Button + " " + e.Name, b, () => Want(r), true, !k.On);
                if (seen)
                {
                    Box(b, 17, !k.On ? Pill : k.Main ? on ? BlueOver : Blue : on ? Hex(0x5a5a5a) : Over);
                    Say(k.Button, Semi, k.On ? Color.White : Text3, b, Line | TextFormatFlags.HorizontalCenter);
                }
                room = b.X - At(14);
            }
            else
            {
                int tw = Wide("Installed", Small);
                if (seen)
                {
                    Icon1(Sign.Check, right - tw - At(24), y + At(14), At(16), Green, 0, 2.2f);
                    Say("Installed", Small, Green, new Rectangle(right - tw, y + At(11), tw + 2, At(22)));
                }
                room = right - tw - At(38);
            }
            int sw = Math.Min(Wide(k.Side, Small), At(170));
            if (seen && k.Side.Length > 0) Say(k.Side, Small, k.Color, k.Button != null ? new Rectangle(room - sw, y, sw + 2, high) : new Rectangle(right - sw, y + At(30), sw + 2, At(20)), Line);
            if (k.Button != null && k.Side.Length > 0) room -= sw + At(14);

            if (seen)
            {
                x += At(76);
                Say(e.Name, Strong, Text1, new Rectangle(x, y + At(10), room - x, At(22)));
                Say(k.Said ?? e.Short, Small, k.Said != null ? k.Bad ? Red : Text1 : Text2, new Rectangle(x, y + At(32), room - x, At(20)));
                if (more > 0)
                {
                    var clip = _g.Clip;
                    _g.SetClip(new Rectangle(0, y + high, w, more), CombineMode.Intersect);
                    Details(r, y + high, true);
                    _g.Clip = clip;
                }
                Fill(new Rectangle(0, all.Bottom - Math.Max(1, At(1)), w, Math.Max(1, At(1))), Edge);
            }
            else if (more > 0) Details(r, y + high, true);
            return high + more;
        }

        /// <summary>What is under a plugin that is folded open. Returns how high it is.</summary>
        private int Details(Row r, int y0, bool draw)
        {
            var e = r.Entry;
            int x = At(Side + 76), right = ClientSize.Width - At(Side), y = y0 + At(2), gap = At(28), facts = At(230);
            bool beside = right - x > At(520);
            int left = beside ? right - x - facts - gap : right - x;

            var k = Look1(r);
            if (k.Bad) y += Lines(k.Said, Small, Red, x, y, right - x, draw) + At(10); // the whole message, when the line above is too short for it
            // Only what you need to know. The rest is behind a line of its own, to click open.
            bool next = r.Fresh && (!k.Bad || e.Installed);
            if (next) Next(r, x, right, ref y, draw);
            y += Lines(e.Use ?? e.About, Plain, Text1, x, y, right - x, draw) + At(12);
            if (!next && Needs(e) is string needs) y += Lines("You need: " + needs, Plain, e.Installed ? Text2 : Orange, x, y, right - x, draw) + At(12);

            int inside = x + At(18);
            int does = Part(draw, "d:" + e.Id, "What it does", "", e.Name, x, right, y, (top, d) =>
            {
                int p = top + Lines(e.About, Plain, Text2, inside, top, right - inside, d) + At(10), a = p, c = p;
                int facts = At(230), gap = At(28), fx = right - facts;
                bool beside = right - inside > At(520);
                int left = beside ? fx - gap - inside : right - inside;
                foreach (var m in e.More)
                {
                    if (d) using (var dot = new SolidBrush(BlueOver)) _g.FillEllipse(dot, inside + At(2), a + At(7), At(5), At(5));
                    a += Lines(m, Plain, Text2, inside + At(18), a, left - At(18), d) + At(5);
                }
                if (!beside) { fx = inside; c = a + At(8); facts = right - inside; }
                void Fact(string name, string text)
                {
                    if (string.IsNullOrEmpty(text)) return;
                    if (d) Say(name, Small, Text3, new Rectangle(fx, c, At(78), At(18)));
                    c += Math.Max(At(18), Lines(text, Small, Text1, fx + At(80), c, facts - At(80), d)) + At(6);
                }
                Fact("You need", e.Needs);
                Fact("Works on", e.For);
                if (e.Plugin != null && e.Extension != null) Fact("With it", "A Chrome extension" + (e.Optional ? ", if you want" : ""));
                Fact("Version", e.Installed && Versions.IsOld(e.Main.Version, e.Main.Newest) ? $"{Versions.Short(e.Main.Version)}, new is {Versions.Short(e.Main.Newest)}" : Versions.Short(e.Main.Version ?? e.Main.Newest));
                if (e.Size > 0) Fact("Download", $"{Math.Max(1, e.Size / 1000000)} MB");
                return Math.Max(a, c) - top;
            });
            y += does;
            if (!next && e.First != null) y += Part(draw, "f:" + e.Id, "How to start", "", e.Name, x, right, y, (top, d) => Lines(e.First, Plain, Text2, inside, top, right - inside, d));
            if (e.Skip != null) y += Part(draw, "k:" + e.Id, "When you do not need it", "", e.Name, x, right, y, (top, d) => Lines(e.Skip, Plain, Text2, inside, top, right - inside, d));
            if (!next) y += Together(r, x, right, y, draw);
            if (e.News.Count > 0) y += Part(draw, "n:" + e.Id, "Last changes", "", e.Name, x, right, y, (top, d) =>
            {
                int n = top;
                string last = null;
                foreach (var one in e.News)
                {
                    if (d && one.Key != last && DateTime.TryParseExact(one.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) Say(day.ToString("d MMM", CultureInfo.InvariantCulture), Small, Text3, new Rectangle(inside, n, At(60), At(18)));
                    last = one.Key;
                    n += Lines(one.Value, Small, Text2, x + At(80), n, right - x - At(80), d) + At(6);
                }
                return n - top;
            });

            if (draw)
            {
                int wide = Wide("Full guide", Semi) + At(50);
                var b = new Rectangle(x, y + At(6), wide, At(32));
                Box(b, 16, Spot1("guide:" + e.Id, "Full guide of " + e.Name + " on GitHub", b, () => Web(e.Guide), true) ? Over : Pill);
                Icon1(Sign.Link, b.X + At(14), b.Y + At(8), At(16), Text2);
                Say("Full guide", Semi, Text1, new Rectangle(b.X + At(36), b.Y, wide, b.Height));
            }
            return y + At(6 + 32 + 18) - y0;
        }

        /// <summary>Right after Install: what you need for it, the first step and what to install with it.</summary>
        private void Next(Row r, int x, int right, ref int y, bool draw)
        {
            var e = r.Entry;
            int top = y, pad = At(16);
            // First how high it is, then the frame, then what is in it.
            for (int turn = draw ? 0 : 1; turn < 2; turn++)
            {
                bool now = draw && turn == 1;
                y = top + pad;
                int left = x + pad, end = right - pad;
                if (now) Say(e.Installed ? e.Name + " is installed" : "While " + e.Name + " is being installed", Strong, Text1, new Rectangle(left, y, end - left, At(22)));
                y += At(30);
                if (Needs(e) is string needs)
                {
                    if (now) Icon1(Sign.Alert, left, y, At(18), Orange);
                    y += Lines("You need: " + needs, Plain, Orange, left + At(26), y, end - left - At(26), now) + At(12);
                }
                if (!string.IsNullOrEmpty(e.First))
                {
                    Head("Your first step", left, ref y, now);
                    y += Lines(e.First, Plain, Text2, left, y - At(2), end - left, now) + At(10);
                }
                y += Together(r, left, end, y, now) + At(6);
                if (draw && turn == 0) Box(new Rectangle(x, top, right - x, y - top), 10, Hex(0x2d2d2d), Blue);
            }
            y += At(18);
        }

        /// <summary>A line that folds open, with what is under it. Inside: draws from that height, or only measures; gives how high it is. Returns how high it all is.</summary>
        private int Part(bool draw, string id, string title, string side, string of, int x, int right, int y, Func<int, bool, int> inside)
        {
            float f = Fold(id);
            var line = new Rectangle(x - At(6), y, right - x + At(6), At(30));
            if (draw)
            {
                if (Spot1(id, $"{title}, {of}" + (side.Length > 0 ? ", " + side : ""), line, () => Flip(id), true, open: _open.Contains(id))) Box(line, 8, Hex(0x383838));
                Icon1(Sign.Right, x - At(3), y + At(7), At(16), Text2, f * 90, 2);
                Say(title, Semi, Text1, new Rectangle(x + At(18), y, right - x - At(18), line.Height));
                int after = x + At(28) + Wide(title, Semi);
                if (side.Length > 0) Say(side, Small, Text3, new Rectangle(after, y + At(1), right - after, line.Height));
            }
            if (f <= 0) return line.Height;
            int top = line.Bottom + At(4), high = (int)((inside(top, false) + At(12)) * f);
            if (draw)
            {
                var clip = _g.Clip;
                _g.SetClip(new Rectangle(0, line.Bottom, ClientSize.Width, high + At(4)), CombineMode.Intersect);
                inside(top, true);
                _g.Clip = clip;
            }
            return line.Height + high + (int)(At(4) * f);
        }

        /// <summary>The line with the plugins that go with this one: closed, it only tells how many there are.</summary>
        private int Together(Row r, int x, int right, int y, bool draw)
        {
            var e = r.Entry;
            var all = _catalog.Extras(e).Select(g => g.Other).Concat(e.Adds.Concat(e.Goes).Select(g => _catalog.Of(g.Project)).Where(o => o != null)).Distinct().ToList();
            if (all.Count == 0) return 0;
            int have = all.Count(o => o.Installed), more = all.Count - have;
            var side = more == 0 ? "you have them all" : have == 0 ? $"{more} to choose from" : $"{have} installed, {more} to choose from";
            return Part(draw, "t:" + e.Id, "Works together with", side, e.Name, x, right, y, (top, d) => { int to = top; With(r, x + At(18), right, ref to, d); return to - top; });
        }

        /// <summary>What a plugin needs, when that is something you must have.</summary>
        private static string Needs(Entry e) => string.IsNullOrEmpty(e.Needs) || e.Needs.StartsWith("Nothing") ? null : e.Needs;

        /// <summary>The plugins that go with it: tick the ones you want, and one button installs them together.</summary>
        private void With(Row r, int x, int right, ref int y, bool draw)
        {
            var e = r.Entry;
            IEnumerable<(Entry Other, string Why)> Known(List<(string Project, string Why)> list) => list.Select(g => (_catalog.Of(g.Project), g.Why)).Where(g => g.Item1 != null);
            var parts = new[]
            {
                (Head: "Do you also use one of these?", Text: $"{e.Name} works without them, but together it can do more.", List: _catalog.Extras(e).ToList()),
                (Head: "What it adds to your other plugins", Text: null, List: Known(e.Adds).ToList()),
                (Head: "Goes well with", Text: (string)null, List: Known(e.Goes).ToList()),
            };
            var all = parts.SelectMany(p => p.List).ToList();
            if (all.Count == 0) return;
            var can = Missing(all.Select(g => g.Other).Distinct());
            int names = all.Max(g => Chip(null, g.Other, 0, 0, false)) + At(12);
            foreach (var part in parts)
            {
                var with = part.List;
                if (with.Count == 0) continue;
                Head(part.Head, x, ref y, draw);
                if (part.Text != null) y += Lines(part.Text, Small, Text2, x, y - At(2), right - x, draw) + At(8);
                foreach (var g in with)
                {
                    var other = g.Other;
                    bool may = can.Any(c => c.Entry == other), on = may && r.Also.Contains(other.Id);
                    if (draw && may)
                    {
                        var box = new Rectangle(x, y + At(4), At(18), At(18));
                        bool over = Spot1($"also:{e.Id}:{other.Id}", (on ? "Chosen: " : "Choose ") + other.Name, box, () => { if (!r.Also.Remove(other.Id)) r.Also.Add(other.Id); Invalidate(); }, true);
                        Box(box, 4, on ? Blue : over ? Over : Field, on ? Blue : Rim);
                        if (on) using (var pen = new Pen(Color.White, At(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round }) _g.DrawLines(pen, new[] { new Point(box.X + At(4), box.Y + At(9)), new Point(box.X + At(8), box.Y + At(13)), new Point(box.X + At(14), box.Y + At(5)) });
                    }
                    int cx = x + At(28), tx = cx + names;
                    Chip(e.Id, other, cx, y, draw);
                    int high = Lines(g.Why, Small, Text2, tx, y + At(4), right - tx, draw);
                    if (!other.Installed && Needs(other) is string needs) high += Lines("You need: " + needs, Small, Text3, tx, y + At(4) + high, right - tx, draw);
                    y += Math.Max(At(28), high + At(8)) + At(4);
                }
                y += At(8);
            }
            if (can.Count == 0) return;
            var chosen = can.Where(c => r.Also.Contains(c.Entry.Id)).ToList();
            bool some = chosen.Count > 0;
            var what = some ? chosen : can;
            var text = what.Count == 1 ? "Install " + what[0].Entry.Name : some ? $"Install these {what.Count}" : $"Choose all {what.Count}";
            if (draw)
            {
                var b = new Rectangle(x, y, Wide(text, Semi) + At(36), At(34));
                bool over = Spot1("with:" + e.Id, text, b, () => { if (!some && what.Count > 1) { foreach (var c in what) r.Also.Add(c.Entry.Id); Invalidate(); return; } foreach (var c in what) Ask(c); r.Also.Clear(); }, true);
                Box(b, 17, some ? over ? BlueOver : Blue : over ? Over : Pill);
                Say(text, Semi, Text1, b, Line | TextFormatFlags.HorizontalCenter);
                if (can.Count > 1) Say(some ? "One after the other. Stream Deck asks you to confirm each one." : "Or tick only the ones you have a use for.", Small, Text3, new Rectangle(b.Right + At(14), b.Y, right - b.Right - At(14), b.Height));
            }
            y += At(34 + 14);
        }

        /// <summary>The name of another plugin to click, with a check mark when you have it. Returns how wide it is.</summary>
        private int Chip(string from, Entry to, int x, int y, bool draw)
        {
            int wide = Wide(to.Name, Small) + At(to.Installed ? 42 : 24);
            if (!draw) return wide;
            var b = new Rectangle(x, y, wide, At(26));
            Box(b, 13, Spot1($"to:{from}:{to.Id}", to.Name + (to.Installed ? ", installed" : ""), b, () => Go(to), true) ? Over : Pill);
            Say(to.Name, Small, Text1, new Rectangle(b.X + At(12), b.Y, wide, b.Height));
            if (to.Installed) Icon1(Sign.Check, b.Right - At(24), b.Y + At(6), At(14), Green, 0, 2.2f);
            return wide;
        }

        /// <summary>To a plugin in the list, folded open.</summary>
        private void Go(Entry to)
        {
            _tab = "all"; _find.Clear();
            _open.Add("g:" + to.Group); _open.Add("p:" + to.Id);
            int y = _catalog.Sets.Count > 0 ? StartHigh() : 0;
            using (_g = CreateGraphics())
                foreach (var g in Groups())
                {
                    var rows = _rows.Where(r => r.Entry.Group == g).ToList();
                    if (rows.Count == 0) continue;
                    y += At(GroupHigh);
                    foreach (var r in _open.Contains("g:" + g) ? rows : new List<Row>())
                    {
                        if (r.Entry == to) { _g = null; _high = Math.Max(_high, y + ListBox.Height); ScrollTo(y); return; }
                        y += At(RowHigh) + (_open.Contains("p:" + r.Entry.Id) ? Details(r, 0, false) : 0);
                    }
                }
            _g = null;
        }

        private int StartHigh() => At(GroupHigh) + (_open.Contains("g:start") ? _starts : 0);
        private int _starts;

        /// <summary>Where to start, for who does not know these plugins yet: for what you do, what to install. Returns how high it is.</summary>
        private int DrawStart(int y0, Rectangle box)
        {
            int w = ClientSize.Width, x = At(Side), right = w - At(Side), line = Math.Max(1, At(1));
            var head = new Rectangle(0, y0, w, At(GroupHigh));
            bool over = Spot1("g:start", "Where to start", head, () => Flip("g:start"), true, open: _open.Contains("g:start"));
            float f = Fold("g:start");
            Fill(head, over ? Hex(0x343434) : Back);
            Icon1(Sign.Right, x - At(4), y0 + At(17), At(18), Text2, f * 90, 2);
            Say("Where to start", Strong, Text1, new Rectangle(x + At(22), y0, At(400), head.Height));
            int after = x + At(32) + Wide("Where to start", Strong);
            Say("What do you want to do?", Small, Text3, new Rectangle(after, y0 + At(1), right - after, head.Height));
            Fill(new Rectangle(0, head.Bottom - line, w, line), Edge);
            if (f <= 0) return head.Height;

            int y = head.Bottom + At(12), text = x + At(22);
            if (f < 1) _g.SetClip(Rectangle.Intersect(box, new Rectangle(0, head.Bottom, w, (int)(_starts * f))));
            foreach (var s in _catalog.Sets)
            {
                Say(s.Name, Semi, Text1, new Rectangle(text, y, right - text, At(20)));
                y += At(22);
                y += Lines(s.About, Small, Text2, text, y, right - text, true) + At(8);
                foreach (var (word, which) in new[] { ("Start with", s.Start), ("Add later", s.Add) })
                {
                    Say(word, Small, Text3, new Rectangle(text, y, At(76), At(26)));
                    int cx = text + At(80);
                    foreach (var to in which.Select(_catalog.Of).Where(e => e != null))
                    {
                        int wide = Chip(null, to, cx, y, false);
                        if (cx + wide > right && cx > text + At(80)) { cx = text + At(80); y += At(32); }
                        Chip(s.Name, to, cx, y, true);
                        cx += wide + At(8);
                    }
                    var get = Missing(which.Select(_catalog.Of));
                    if (get.Count > 0)
                    {
                        var say = get.Count == 1 ? "Install" : $"Install {get.Count}";
                        int wide = Wide(say, Semi) + At(28);
                        if (cx + wide > right) { cx = text + At(80); y += At(32); }
                        var b = new Rectangle(right - wide, y, wide, At(26));
                        bool main = which == s.Start, hot = Spot1($"set:{s.Name}:{word}", $"Install for {s.Name}: " + string.Join(", ", get.Select(g => g.Entry.Name)), b, () => { foreach (var g in get) Ask(g); }, true);
                        Box(b, 13, main ? hot ? BlueOver : Blue : hot ? Over : Pill);
                        Say(say, Semi, Text1, b, Line | TextFormatFlags.HorizontalCenter);
                    }
                    y += At(32);
                }
                y += At(12);
            }
            _starts = y - head.Bottom;
            if (f < 1) _g.SetClip(box);
            int high = head.Height + (int)(_starts * f);
            Fill(new Rectangle(0, y0 + high - line, w, line), Edge);
            return high;
        }

        private void Head(string text, int x, ref int y, bool draw)
        {
            if (draw) Say(text, Semi, Text1, new Rectangle(x, y, At(260), At(20)));
            y += At(26);
        }

        /// <summary>The bar of its own at the bottom: how it stands, and the one button that goes with it.</summary>
        private void DrawFoot()
        {
            int w = ClientSize.Width, top = ClientSize.Height - At(Foot);
            Fill(new Rectangle(0, top, w, At(Foot)), Deep);
            var r = new Rectangle(At(16), top + At(16), w - At(32), At(Foot - 32));
            for (int i = 4; i > 0; i--) Box(Rectangle.Inflate(new Rectangle(r.X, r.Y + At(2), r.Width, r.Height), At(i), At(i)), 14 + i, Color.FromArgb(16, Color.Black));

            var b = Status();
            Box(r, 14, Bar, b.Rim);
            int d = At(40), x = r.X + At(16), y = r.Y + (r.Height - d) / 2;
            using (var disc = new SolidBrush(b.Number != null ? Orange : Color.FromArgb(40, b.Color))) _g.FillEllipse(disc, x, y, d, d);
            if (b.Number != null) Say(b.Number, Strong, Color.Black, new Rectangle(x, y, d, d), Line | TextFormatFlags.HorizontalCenter);
            else Icon1(b.Sign, x + At(9), y + At(9), At(22), b.Color, b.Turns ? _spin : 0, 2);
            x += d + At(14);

            int room = r.Right - At(16);
            if (b.Button != null)
            {
                int wide = Math.Max(At(130), Wide(b.Button, Semi) + At(44));
                var g = new Rectangle(room - wide, r.Y + (r.Height - At(40)) / 2, wide, At(40));
                bool on = Spot1("foot", b.Button, g, b.Click);
                Box(g, 20, b.Number != null ? on ? BlueOver : Blue : on ? Hex(0x5e5e60) : Hex(0x505052));
                Say(b.Button, Semi, Color.White, g, Line | TextFormatFlags.HorizontalCenter);
                room = g.X - At(16);
            }
            Say(b.Head, Strong, Text1, new Rectangle(x, r.Y + At(14), room - x, At(22)));
            Say(b.Text, Small, Text2, new Rectangle(x, r.Y + At(37), room - x, At(20)));
            if (b.Part is float part)
            {
                var line = new Rectangle(r.X + At(14), r.Bottom - At(5), r.Width - At(28), At(3));
                Box(line, 1.5f, Hex(0x505052));
                Box(new Rectangle(line.X, line.Y, Math.Max(At(6), (int)(line.Width * part)), line.Height), 1.5f, Blue);
            }
        }

        private void Focus1()
        {
            if (!_keys || _focus == null || !(_spots.FirstOrDefault(s => s.Id == _focus) is Spot s1)) return;
            if (s1.Listed) _g.SetClip(ListBox);
            var r = Rectangle.Inflate(s1.Box, -At(2), -At(2));
            using (var p = Round(r, At(8))) using (var pen = new Pen(Color.White, At(2))) _g.DrawPath(pen, p);
            _g.ResetClip();
        }

        // ---------- Mouse and keyboard ----------

        private Spot Under(Point p) => _spots.LastOrDefault(s => s.Box.Contains(p) && (!s.Listed || ListBox.Contains(p)));

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_grab >= 0 && Thumb() is Rectangle t)
            {
                var box = ListBox;
                ScrollTo((e.Y - _grab - box.Y - At(4)) * (float)(_high - box.Height) / Math.Max(1, box.Height - t.Height - At(8)), false);
                return;
            }
            var s = Under(e.Location);
            var id = Thumb() is Rectangle q && e.X >= q.X - At(4) && ListBox.Contains(e.Location) ? "scroll" : s == null || s.Off ? null : s.Id;
            if (id == _over) return;
            _over = id;
            Cursor = id == null || id == "scroll" ? Cursors.Default : Cursors.Hand;
            _tip.SetToolTip(this, id == "fold" ? s.Name : null);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _over = null; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _keys = false;
            ActiveControl = null;
            if (_over == "scroll" && Thumb() is Rectangle t)
            {
                if (e.Y >= t.Y && e.Y < t.Bottom) _grab = e.Y - t.Y;
                else ScrollTo(_goal + (e.Y < t.Y ? -1 : 1) * ListBox.Height * .9f);
                return;
            }
            _down = Under(e.Location)?.Id;
            _focus = _down;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_grab >= 0) { _grab = -1; Invalidate(); return; }
            var s = Under(e.Location);
            if (e.Button == MouseButtons.Left && s != null && s.Id == _down && !s.Off) s.Click();
            _down = null;
        }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); ScrollTo(_goal - e.Delta / 120f * At(90)); }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            bool typing = _find.Focused;
            switch (k)
            {
                case Keys.Tab: case Keys.Tab | Keys.Shift:
                    Next(k == Keys.Tab ? 1 : -1);
                    return true;
                case Keys.Control | Keys.F: _find.Focus(); _find.SelectAll(); return true;
                case Keys.F5: Load2(); return true;
                case Keys.Escape when _find.Text.Length > 0: _find.Clear(); return true;
                case Keys.PageDown: ScrollTo(_goal + ListBox.Height * .9f); return true;
                case Keys.PageUp: ScrollTo(_goal - ListBox.Height * .9f); return true;
                case Keys.Down when !typing: ScrollTo(_goal + At(60)); return true;
                case Keys.Up when !typing: ScrollTo(_goal - At(60)); return true;
                case Keys.Enter when !typing: case Keys.Space when !typing:
                    if (_spots.FirstOrDefault(s => s.Id == _focus) is Spot on && !on.Off) on.Click();
                    return true;
            }
            return base.ProcessCmdKey(ref m, k);
        }

        /// <summary>The order of Tab: the top, the search box, the list and the bar at the bottom.</summary>
        private void Next(int step)
        {
            var ids = _spots.Where(s => !s.Listed && s.Id != "foot" && !s.Off).Select(s => s.Id).Concat(new[] { "find" }).Concat(_spots.Where(s => s.Listed && !s.Off).Select(s => s.Id)).Concat(_spots.Where(s => s.Id == "foot").Select(s => s.Id)).ToList();
            int at = ids.IndexOf(_find.Focused ? "find" : _focus ?? "");
            var to = ids[at < 0 ? step > 0 ? 0 : ids.Count - 1 : (at + step + ids.Count) % ids.Count];
            _keys = true;
            if (to == "find") { _find.Focus(); _find.SelectAll(); return; }
            ActiveControl = null;
            _focus = to;
            var spot = _spots.First(s => s.Id == to);
            if (spot.Listed)
            {
                int above = spot.Box.Y - ListBox.Y - At(GroupHigh), below = spot.Box.Bottom - ListBox.Bottom + At(20);
                if (above < 0) ScrollTo(_scroll + above); else if (below > 0) ScrollTo(_scroll + below);
            }
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.Focus, _spots.IndexOf(spot) + 1);
        }

        // ---------- For a screen reader: everything that can be clicked, with its name ----------

        protected override AccessibleObject CreateAccessibilityInstance() => new Spoken(this);

        private sealed class Spoken : ControlAccessibleObject
        {
            private readonly Store _form;
            public Spoken(Store form) : base(form) { _form = form; }
            public override AccessibleRole Role => AccessibleRole.Window;
            public override int GetChildCount() => _form._spots.Count + 1;
            public override AccessibleObject GetChild(int i) => i == 0 ? _form._find.AccessibilityObject : i <= _form._spots.Count ? new One(_form, _form._spots[i - 1], this) : null;
            public override AccessibleObject GetFocused() => _form._spots.FirstOrDefault(s => s.Id == _form._focus) is Spot s1 ? new One(_form, s1, this) : base.GetFocused();
            public override AccessibleObject HitTest(int x, int y) => _form.Under(_form.PointToClient(new Point(x, y))) is Spot s ? new One(_form, s, this) : base.HitTest(x, y);
        }

        private sealed class One : AccessibleObject
        {
            private readonly Store _form; private readonly Spot _spot; private readonly AccessibleObject _parent;
            public One(Store form, Spot spot, AccessibleObject parent) { _form = form; _spot = spot; _parent = parent; }
            public override string Name { get => _spot.Name; set { } }
            public override AccessibleObject Parent => _parent;
            public override AccessibleRole Role => _spot.Open == null ? AccessibleRole.PushButton : AccessibleRole.OutlineItem;
            public override Rectangle Bounds => _form.RectangleToScreen(_spot.Box);
            public override string DefaultAction => _spot.Open == true ? "Collapse" : _spot.Open == false ? "Expand" : "Press";
            public override void DoDefaultAction() { if (!_spot.Off) _form.BeginInvoke(_spot.Click); }
            public override AccessibleStates State => AccessibleStates.Focusable | (_spot.Off ? AccessibleStates.Unavailable : 0) | (_form._focus == _spot.Id ? AccessibleStates.Focused : 0) | (_spot.Open == true ? AccessibleStates.Expanded : _spot.Open == false ? AccessibleStates.Collapsed : 0);
        }
    }
}
