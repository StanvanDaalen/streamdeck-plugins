using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PluginInstaller;

namespace PluginStore
{
    /// <summary>The window: every plugin with what it does, and one button to install or update it.</summary>
    internal sealed class Store : Form
    {
        private const int Side = 24, Wide = 860, High = 660, RowHigh = 92;

        private sealed class Row { public Entry Entry; public Panel Box; public Label State, Done; public Button Get; public string Said; public bool Waits; }
        private sealed class Head { public string Group; public Label Label; }

        /// <summary>A list that stays still while it is filled, with a dark scroll bar.</summary>
        private sealed class List : Panel
        {
            [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr window, string app, string id);
            public List() { DoubleBuffered = true; AutoScroll = true; }
            protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SetWindowTheme(Handle, "DarkMode_Explorer", null); }
            protected override Point ScrollToControl(Control c) => DisplayRectangle.Location; // a click on a button does not move the list
        }

        private readonly List _list = new List { Bounds = new Rectangle(0, 106, Side * 2 + Wide, High - 106 - 66) };
        private readonly Label _foot = new Label { Bounds = new Rectangle(Side, High - 46, Wide - 180, 22), ForeColor = Style.Soft, AutoEllipsis = true, UseMnemonic = false };
        private readonly Label _empty = new Label { Bounds = new Rectangle(Side, 60, Wide - 20, 90), ForeColor = Style.Soft, TextAlign = ContentAlignment.TopCenter, UseMnemonic = false };
        private readonly Button _all, _again;
        private readonly Button[] _tabs;
        private readonly TextBox _find = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = Style.Line, ForeColor = Color.White, Bounds = new Rectangle(Side + Wide - 200, 66, 200, 26), AccessibleName = "Search" };
        private readonly List<Row> _rows = new List<Row>();
        private readonly List<Head> _heads = new List<Head>();
        private readonly ToolTip _tip = new ToolTip { AutoPopDelay = 30000 };
        private readonly Queue<Row> _queue = new Queue<Row>();
        private readonly Tool _deck = new Tool { Name = "Elgato Stream Deck", Uninstall = "^Elgato Stream Deck", Newest = "6.5" };
        private readonly bool _still;
        private Catalog _catalog;
        private string _tab, _problem;
        private bool _busy, _loading;

        public Store(string tab, bool still)
        {
            _still = still;
            _tab = tab ?? "all";
            Style.Dress(this, "Stream Deck Plugins");
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
            Controls.Add(new Label { Text = "Stream Deck Plugins", Font = new Font("Segoe UI Semibold", 16f), Location = new Point(Side - 3, 16), AutoSize = true });
            _tabs = new[] { Tab("all", "All", 0), Tab("have", "Installed", 1), Tab("updates", "Updates", 2) };
            Controls.AddRange(_tabs);
            _find.TextChanged += (s, e) => Arrange(true);
            Controls.Add(_find);
            _find.HandleCreated += (s, e) => SendMessage(_find.Handle, 0x1501, (IntPtr)1, "Search");
            _all = Style.Button("Update all", Style.Blue, Side + Wide - 150, High - 50, 150, () => { foreach (var r in _rows.Where(r => r.Entry.HasUpdate)) Ask(r); });
            _again = Style.Button("Check again", Style.Grey, Side + Wide - 150, High - 50, 150, () => Load2());
            Controls.AddRange(new Control[] { _list, _foot, _all, _again });
            _list.Controls.Add(_empty);
            Style.Fit(this);
            Style.Fit(_list);
            ClientSize = new Size(Style.At(Side * 2 + Wide), Style.At(High));
            // Back from Stream Deck or Chrome: look again.
            Activated += (s, e) => { if (!_busy && !_loading && !_still && _catalog != null) { _catalog.Look(); Refill(); } };
            FormClosing += (s, e) =>
            {
                if (_busy && MessageBox.Show(this, "Something is still being installed. Close anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.No) { e.Cancel = true; return; }
                try { Directory.Delete(Places.Temp(), true); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { } // what was downloaded
            };
            if (still) { _catalog = Catalog.Load(); Fill(); }
            else Shown += (s, e) => Load2();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr w, int m, IntPtr a, string b);

        private Button Tab(string id, string text, int at)
        {
            var b = Style.Button(text, Style.Grey, Side + at * 128, 62, 120, () => { _tab = id; Arrange(true); });
            b.Tag = id;
            return b;
        }

        private void Load2()
        {
            if (_loading || _busy) return;
            _loading = true;
            _problem = null;
            Refill();
            new Thread(() =>
            {
                Catalog found = null;
                string problem = null;
                try { found = Catalog.Load(); }
                catch (Exception e) { problem = e is System.Net.WebException ? "GitHub cannot be reached. Check your internet connection and click Check again." : e.Message; }
                Tell(() =>
                {
                    _loading = false;
                    _problem = problem;
                    if (found != null) { _catalog = found; Fill(); } else Arrange(false);
                });
            }) { IsBackground = true }.Start();
        }

        private void Fill()
        {
            Inside.Fetch = _catalog.Fetch;
            _deck.Look();
            _list.SuspendLayout();
            foreach (var r in _rows) { _list.Controls.Remove(r.Box); r.Box.Dispose(); }
            foreach (var h in _heads) { _list.Controls.Remove(h.Label); h.Label.Dispose(); }
            _rows.Clear();
            _heads.Clear();
            foreach (var g in _catalog.Groups)
            {
                var label = new Label { Text = g, UseMnemonic = false, Font = new Font("Segoe UI Semibold", 12f), AutoSize = true };
                _heads.Add(new Head { Group = g, Label = label });
                _list.Controls.Add(label);
                foreach (var e in _catalog.Entries.Where(e => e.Group == g)) Add(e);
            }
            _list.ResumeLayout();
            Arrange(true);
        }

        private void Add(Entry e)
        {
            var r = new Row { Entry = e, Box = new Panel { Size = new Size(Wide - 10, RowHigh) } };
            var icon = new PictureBox { Image = e.Icon, SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(0, 6, 52, 52) };
            var name = new LinkLabel { Text = e.Name, UseMnemonic = false, Font = new Font("Segoe UI Semibold", 11f), LinkColor = Color.White, ActiveLinkColor = Style.Link, LinkBehavior = LinkBehavior.HoverUnderline, Location = new Point(66, 2), AutoSize = true };
            name.LinkClicked += (s, x) => { try { Process.Start(new ProcessStartInfo(e.Guide) { UseShellExecute = true })?.Dispose(); } catch (Exception) { } };
            _tip.SetToolTip(name, "Everything it can do, on GitHub");
            var kind = new Label { Text = e.For, ForeColor = Style.Soft, AutoSize = true, Location = new Point(0, 5) };
            var about = new Label { Text = e.About, UseMnemonic = false, Bounds = new Rectangle(68, 25, 600, 38) };
            var needs = new Label { Text = "Needs: " + e.Needs, UseMnemonic = false, ForeColor = Style.Soft, AutoEllipsis = true, Bounds = new Rectangle(68, 62, 600, 20) };
            _tip.SetToolTip(needs, e.Needs);
            r.Get = Style.Button("Install", Style.Blue, Wide - 10 - 130, 8, 130, () => Ask(r));
            r.Get.AccessibleName = "Install " + e.Name;
            r.State = new Label { TextAlign = ContentAlignment.TopRight, Bounds = new Rectangle(Wide - 10 - 170, 48, 170, 34), UseMnemonic = false, AutoEllipsis = true };
            r.Done = new Label { Text = "\u2714  Installed", ForeColor = Style.Green, TextAlign = ContentAlignment.MiddleRight, Bounds = new Rectangle(Wide - 10 - 130, 8, 130, 34), Visible = false };
            r.Box.Controls.AddRange(new Control[] { icon, name, kind, about, needs, r.Get, r.Done, r.State, new Label { BackColor = Style.Line, Bounds = new Rectangle(0, RowHigh - 4, Wide - 10, 1) } });
            Style.Fit(r.Box);
            r.Box.Size = new Size(Style.At(r.Box.Width), Style.At(r.Box.Height));
            _list.Controls.Add(r.Box);
            kind.Left = name.Left + name.PreferredWidth + Style.At(8);
            _rows.Add(r);
        }

        private bool Shows(Row r)
        {
            var e = r.Entry;
            if (_tab == "have" && !e.Installed) return false;
            if (_tab == "updates" && !e.HasUpdate && !r.Waits && r.Said == null) return false;
            var words = _find.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return words.All(w => $"{e.Name} {e.About} {e.Needs} {e.Group}".IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Puts the rows of this tab below each other.</summary>
        private void Arrange(bool top)
        {
            _list.SuspendLayout();
            if (top) _list.AutoScrollPosition = Point.Empty;
            int from = _list.AutoScrollPosition.Y, y = Style.At(4), x = Style.At(Side);
            foreach (var h in _heads)
            {
                var rows = _rows.Where(r => r.Entry.Group == h.Group).ToList();
                var shown = rows.Where(Shows).ToList();
                h.Label.Visible = shown.Count > 0;
                foreach (var r in rows.Except(shown)) r.Box.Visible = false;
                if (shown.Count == 0) continue;
                h.Label.Location = new Point(x - 3, y + from);
                y += Style.At(32);
                foreach (var r in shown) { r.Box.Location = new Point(x, y + from); r.Box.Visible = true; y += Style.At(RowHigh); }
                y += Style.At(12);
            }
            bool none = !_rows.Any(r => r.Box.Location.Y >= 0 && Shows(r));
            _empty.Visible = none && !_rows.Any(Shows);
            _list.ResumeLayout();
            Refill();
        }

        private void Refill()
        {
            bool deck = _deck.State == State.Ok;
            foreach (var r in _rows)
            {
                var e = r.Entry;
                bool alone = !deck && e.Plugin != null && e.Extension != null && e.Extension.File == e.File; // works without a Stream Deck
                bool have = alone ? e.Extension.State == State.Ok : e.Installed;
                bool todo = alone ? !have : !have || e.HasUpdate || e.Unfinished;
                r.Get.Text = r.Waits ? "Waiting…" : !have ? "Install" : e.HasUpdate ? "Update" : "Finish";
                // Not r.Get.Visible: that is false for everything in a tab that is not shown.
                bool button = r.Waits || todo;
                r.Get.Visible = button;
                r.Done.Visible = !button;
                r.Get.Enabled = !r.Waits && todo && (deck || alone || e.Plugin == null);
                r.Get.BackColor = !r.Get.Enabled ? Style.Line : have && !e.HasUpdate ? Style.Grey : Style.Blue;
                var size = e.Size > 0 ? $"{Math.Max(1, e.Size / 1000000)} MB" : "";
                var old = e.Main.State == State.Old && Versions.IsOld(e.Main.Version, e.Main.Newest) ? $"{Versions.Short(e.Main.Version)} → {Versions.Short(e.Main.Newest)}" : "New Chrome extension";
                r.State.Text = r.Said ?? (!have ? size : e.HasUpdate ? old : e.Unfinished ? "One step left" : Versions.Short(e.Main.Version));
                r.State.ForeColor = r.Said != null ? Color.White : e.HasUpdate || e.Unfinished ? Style.Orange : Style.Soft;
                _tip.SetToolTip(r.State, r.State.Text);
            }
            int updates = _catalog?.Updates ?? 0;
            foreach (var t in _tabs)
            {
                var id = (string)t.Tag;
                t.BackColor = id == _tab ? Style.Blue : Style.Line;
                t.Text = id == "all" ? "All" : id == "have" ? $"Installed{(_catalog == null ? "" : $" ({_catalog.Have})")}" : updates > 0 ? $"Updates ({updates})" : "Updates";
            }
            bool some = updates > 0 && !_loading;
            _all.Visible = some;
            _all.Enabled = deck && _rows.Any(r => r.Entry.HasUpdate && !r.Waits);
            _again.Visible = !some;
            _again.Enabled = !_loading && !_busy;
            _empty.Text = _loading ? "Getting the list from GitHub…" : _problem ?? (_find.Text.Length > 0 ? "Nothing found." : _tab == "updates" ? "Everything is up to date." : _tab == "have" ? "None of these plugins is installed yet." : "");
            _foot.Text = _busy ? "Confirm each plugin when Stream Deck asks. Your keys, dials and settings stay."
                : _loading ? "Checking for updates…"
                : _problem != null ? _problem
                : _catalog == null ? ""
                : !deck ? "The Stream Deck app (6.5 or newer) was not found. Get it from elgato.com/downloads first."
                : updates > 0 ? $"{updates} {(updates == 1 ? "plugin has" : "plugins have")} an update." : "Everything you have is up to date.";
        }


        private void Ask(Row r)
        {
            if (r.Waits) return;
            r.Waits = true;
            r.Said = null;
            lock (_queue) _queue.Enqueue(r);
            if (!_busy)
            {
                _busy = true;
                var work = new Thread(Go) { IsBackground = true };
                work.SetApartmentState(ApartmentState.STA); // the clipboard, for the steps in Chrome
                work.Start();
            }
            Refill();
        }

        /// <summary>Gets what was asked for, one after the other: Stream Deck asks about one plugin at a time.</summary>
        private void Go()
        {
            while (true)
            {
                Row r;
                lock (_queue) r = _queue.Count > 0 ? _queue.Dequeue() : null;
                if (r == null)
                {
                    bool more = false;
                    Tell(() => { lock (_queue) more = _queue.Count > 0; if (!more) { _busy = false; _catalog.Look(); Refill(); } });
                    if (more) continue;
                    return;
                }
                string wrong = null;
                foreach (var p in r.Entry.Todo(_deck.State == State.Ok).ToList())
                {
                    p.Get(text => Tell(() => { r.Said = text; Refill(); }), Steps);
                    if (p.State == State.Ok) continue;
                    wrong = p.Note ?? p.Name + " was not installed.";
                    if (p != r.Entry.Extension) break; // without the programs there is no point in the rest
                }
                Tell(() => { r.Waits = false; r.Said = wrong; r.Entry.Look(); Refill(); });
            }
        }

        private void Steps(string name, string folder, string oldFolder, Func<bool> loaded) =>
            Tell(() => { using (var steps = new ChromeSteps(name, folder, oldFolder, loaded)) steps.ShowDialog(this); });

        private void Tell(Action what)
        {
            try { if (IsHandleCreated && !IsDisposed) Invoke(what); } catch (Exception e) when (e is ObjectDisposedException || e is InvalidOperationException) { }
        }

        public void Picture(string file) => Window.Picture(this, file);
    }
}
