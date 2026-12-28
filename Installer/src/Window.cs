using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PluginInstaller
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var parts = Inside.Parts();
            // For the tests: --check writes what was found; --picture and --guide draw a window without showing it;
            // --install installs what is ticked without a window, only inside the folder of STAN_INSTALL_TEST.
            if (args.Length == 2)
                switch (args[0])
                {
                    case "--install" when Places.Test != null: Work.All(parts, () => { }, null); goto case "--check";
                    case "--check": File.WriteAllLines(args[1], parts.Select(p => $"{p.Name}\t{p.State}\t{p.Version}\t{(p.Wanted && p.State != State.Ok ? "ticked" : "")}\t{p.Note}")); return 0;
                    case "--picture": Window.Picture(new Window(parts, true), args[1]); return 0;
                    case "--guide": Window.Picture(new ChromeSteps("Video Snap", @"C:\Users\you\AppData\Local\VideoSnap\extension", @"C:\Users\you\Downloads\Video Snap", () => false), args[1]); return 0;
                }
            Application.Run(new Window(parts, false));
            return 0;
        }
    }

    internal static class Work
    {
        /// <summary>Installs what is ticked, one after the other.</summary>
        public static void All(List<Part> parts, Action changed, Guide guide)
        {
            foreach (var p in parts.Where(p => p.Wanted && p.State != State.Ok).ToList())
            {
                // The first program is always Stream Deck.
                if (p is Plugin && parts.OfType<Tool>().First().State != State.Ok) p.Now(State.Failed, "Install Stream Deck first, then click Install again.");
                else p.Get(text => { p.Now(State.Busy, text); changed(); }, guide);
                changed();
            }
        }
    }

    internal static class Style
    {
        public static readonly Color Back = Color.FromArgb(28, 28, 30), Soft = Color.FromArgb(160, 160, 165), Line = Color.FromArgb(44, 44, 47), Grey = Color.FromArgb(58, 58, 62),
            Blue = Color.FromArgb(10, 102, 214), Link = Color.FromArgb(110, 170, 255), Green = Color.FromArgb(76, 194, 108), Orange = Color.FromArgb(240, 160, 60), Red = Color.FromArgb(240, 96, 88);

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);

        public static void Dress(Form f, string title)
        {
            f.AutoScaleMode = AutoScaleMode.None; // see Fit
            f.Text = title;
            f.Font = new Font("Segoe UI", 9.75f);
            f.BackColor = Back;
            f.ForeColor = Color.White;
            f.FormBorderStyle = FormBorderStyle.FixedSingle;
            f.MaximizeBox = false;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.HandleCreated += (s, e) => { int on = 1; DwmSetWindowAttribute(f.Handle, 20, ref on, 4); };
        }

        public static Button Button(string text, Color color, int x, int y, int wide, Action click)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = color, ForeColor = Color.White, Bounds = new Rectangle(x, y, wide, 34) };
            b.FlatAppearance.BorderSize = 0;
            b.Click += (s, e) => click();
            return b;
        }

        /// <summary>Everything is placed for a screen at 100%; text already has the size of this screen.</summary>
        public static readonly float Scale = Measure();
        private static float Measure() { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
        public static int At(int n) => (int)Math.Round(n * Scale);
        public static void Fit(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                c.Location = new Point(At(c.Left), At(c.Top));
                if (!(c is Label) || !c.AutoSize) c.Size = new Size(At(c.Width), Math.Max(1, At(c.Height)));
            }
        }
    }

    internal sealed class Window : Form
    {
        private sealed class Row { public Part Part; public Label Mark, Detail, State; public CheckBox Tick; public LinkLabel Page; }

        private const int Side = 24, Wide = 640, High = 50;
        private readonly List<Part> _parts;
        private readonly List<Row> _rows = new List<Row>();
        private readonly Label _head = new Label { ForeColor = Style.Soft };
        private readonly Button _install;
        private readonly ToolTip _tip = new ToolTip { AutoPopDelay = 30000 };
        private bool _busy;

        public Window(List<Part> parts, bool still)
        {
            _parts = parts;
            Style.Dress(this, Inside.Title + " installer");
            Controls.Add(new Label { Text = Inside.Title, UseMnemonic = false, Font = new Font("Segoe UI Semibold", 16f), Location = new Point(Side - 3, 18), AutoSize = true });
            _head.SetBounds(Side, 56, Wide, 22);
            Controls.Add(_head);
            int y = 90;
            foreach (var p in parts) { Add(p, y); y += High; }
            if (Inside.After.Length > 0)
            {
                Controls.Add(new Label { Text = "After that", Font = new Font("Segoe UI Semibold", 10.5f), Location = new Point(Side, y + 8), AutoSize = true });
                y += 34;
                for (int i = 0; i < Inside.After.Length; i++)
                {
                    var text = $"{i + 1}.  {Inside.After[i]}";
                    int high = (int)(TextRenderer.MeasureText(text, Font, new Size(Style.At(Wide), 0), TextFormatFlags.WordBreak).Height / Style.Scale) + 6;
                    Controls.Add(new Label { Text = text, UseMnemonic = false, Bounds = new Rectangle(Side, y, Wide, high) });
                    y += high;
                }
            }
            y += 14;
            _install = Style.Button("Install", Style.Blue, Side + Wide - 130, y, 130, Go);
            Controls.Add(_install);
            Controls.Add(Style.Button("Close", Style.Grey, Side + Wide - 130 - 10 - 90, y, 90, Close));
            AcceptButton = _install;
            Style.Fit(this);
            ClientSize = new Size(Style.At(Side * 2 + Wide), Style.At(y + 34 + 20));
            Refill();
            // Back from Stream Deck, Chrome or a download page: look again.
            Activated += (s, e) => { if (!_busy && !still) Again(); };
            FormClosing += (s, e) =>
            {
                if (_busy && MessageBox.Show(this, "Something is still being installed. Close anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.No) e.Cancel = true;
            };
        }

        private void Add(Part p, int y)
        {
            var r = new Row
            {
                Part = p,
                Tick = new CheckBox { Bounds = new Rectangle(Side, y + 3, 20, 20), Checked = p.Wanted, AccessibleName = p.Name },
                Mark = new Label { Bounds = new Rectangle(Side - 2, y, 24, 24), Font = new Font("Segoe UI Symbol", 11f), TextAlign = ContentAlignment.MiddleCenter },
                State = new Label { Bounds = new Rectangle(Side + 382, y + 2, Wide - 382, 20), TextAlign = ContentAlignment.TopRight },
                Detail = new Label { Bounds = new Rectangle(Side + 28, y + 22, Wide - 28 - (p is Tool ? 108 : 0), 20), ForeColor = Style.Soft, AutoEllipsis = true, UseMnemonic = false },
                Page = new LinkLabel { Text = "Download page", LinkColor = Style.Link, Bounds = new Rectangle(Side + Wide - 104, y + 22, 104, 20), TextAlign = ContentAlignment.TopRight },
            };
            var kind = p is Extension ? " (Chrome extension)" : p is Plugin ? " (Stream Deck plugin)" : "";
            var name = new Label { Text = p.Name + kind, UseMnemonic = false, Font = new Font("Segoe UI Semibold", 9.75f), Bounds = new Rectangle(Side + 28, y + 2, 350, 20) };
            name.Click += (s, e) => { if (r.Tick.Visible && r.Tick.Enabled) r.Tick.Checked = !r.Tick.Checked; };
            r.Tick.CheckedChanged += (s, e) => { p.Wanted = r.Tick.Checked; Buttons(); };
            r.Page.LinkClicked += (s, e) => { try { Process.Start(((Tool)p).Page)?.Dispose(); } catch (Exception x) { p.Note = x.Message; Refill(); } };
            Controls.AddRange(new Control[] { r.Tick, r.Mark, name, r.State, r.Page, r.Detail, new Label { BackColor = Style.Line, Bounds = new Rectangle(Side, y + High - 5, Wide, 1) } });
            _rows.Add(r);
        }

        private static string Say(Part p)
        {
            switch (p.State)
            {
                case State.Ok: return p.Version == null ? "Found" : (p is Tool ? "Installed, " : "Up to date, ") + Versions.Short(p.Version);
                case State.Old: return Versions.IsOld(p.Version, p.Newest) ? $"{Versions.Short(p.Version)} → {Versions.Short(p.Newest)}" : "Needs repair";
                case State.Load: return "Not in Chrome yet";
                case State.Busy: return "Working…";
                case State.Waiting: return "Waiting for you";
                case State.Failed: return "Did not work";
                default: return p.Optional ? "Not installed (optional)" : "Not installed";
            }
        }

        private void Refill()
        {
            foreach (var r in _rows)
            {
                var p = r.Part;
                bool ok = p.State == State.Ok, busy = p.State == State.Busy;
                r.Tick.Visible = !ok && !busy;
                r.Tick.Enabled = !_busy;
                r.Mark.Visible = ok || busy;
                r.Mark.Text = ok ? "\u2714" : "\u2026";
                r.Mark.ForeColor = ok ? Style.Green : Color.White;
                r.State.Text = Say(p);
                r.State.ForeColor = ok ? Style.Green : busy ? Color.White : p.State == State.Failed ? Style.Red : Style.Orange;
                r.Page.Visible = p is Tool && !ok && !busy;
                r.Detail.Text = p.Note ?? p.About;
                _tip.SetToolTip(r.Detail, r.Detail.Text);
            }
            Buttons();
        }

        private void Buttons()
        {
            var todo = _parts.Where(p => p.Wanted && p.State != State.Ok).ToList();
            _install.Text = _busy ? "Installing…" : todo.Count > 0 && todo.All(p => p.State == State.Old) ? "Update" : "Install";
            _install.Enabled = !_busy && todo.Count > 0;
            _install.BackColor = _install.Enabled ? Style.Blue : Style.Grey;
            _head.Text = _busy ? "Leave this window open. Windows and Stream Deck may ask you something."
                : _parts.All(p => p.State == State.Ok) ? "You have everything, and it is up to date."
                : "What is ticked gets installed. What you have already is left alone.";
        }

        private void Again()
        {
            foreach (var p in _parts) p.Again();
            Refill();
        }

        private void Go()
        {
            if (_busy) return;
            _busy = true;
            Refill();
            var work = new Thread(() =>
            {
                Work.All(_parts, () => Tell(Refill), Steps);
                Tell(() => { _busy = false; Again(); });
            }) { IsBackground = true };
            work.SetApartmentState(ApartmentState.STA);
            work.Start();
        }

        private void Steps(string name, string folder, string oldFolder, Func<bool> loaded) =>
            Tell(() => { using (var steps = new ChromeSteps(name, folder, oldFolder, loaded)) steps.ShowDialog(this); });

        private void Tell(Action what)
        {
            try { if (IsHandleCreated && !IsDisposed) Invoke(what); } catch (Exception e) when (e is ObjectDisposedException || e is InvalidOperationException) { }
        }

        public static void Picture(Form form, string file)
        {
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-20000, -20000);
            form.Show();
            Application.DoEvents();
            using (var b = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(b, new Rectangle(0, 0, form.Width, form.Height)); b.Save(file); }
        }
    }

    /// <summary>Chrome lets no program open chrome://extensions, turn on Developer mode or load an extension from a folder: that is for the user, so no program can sneak one in.</summary>
    internal sealed class ChromeSteps : Form
    {
        private const int Side = 24, Wide = 520;

        public ChromeSteps(string name, string folder, string oldFolder, Func<bool> loaded)
        {
            Style.Dress(this, "Last step in Chrome");
            Controls.Add(new Label { Text = "Load " + name + " in Chrome", UseMnemonic = false, Font = new Font("Segoe UI Semibold", 14f), Location = new Point(Side - 2, 18), AutoSize = true });
            int y = 54;
            void Text(string text, int high, Color? color = null) { Controls.Add(new Label { Text = text, UseMnemonic = false, ForeColor = color ?? Color.White, Bounds = new Rectangle(Side, y, Wide, high) }); y += high; }
            var said = new Label { ForeColor = Style.Green, TextAlign = ContentAlignment.MiddleLeft };
            void Copy(string text, string done) { try { Clipboard.SetText(text); said.Text = done; } catch (ExternalException) { said.Text = "Copying did not work. Try again."; } }

            Text("Chrome lets nobody else do this for you. You only do it once.", 32, Style.Soft);
            Text("1.  Open Chrome, paste chrome://extensions in the address bar and press Enter.", 26);
            Controls.Add(Style.Button("Open Chrome and copy that address", Style.Grey, Side + 22, y, 270, () =>
            {
                Copy("chrome://extensions", "Copied. Paste it in the address bar.");
                try { if (Chrome.Exe is string exe) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) })?.Dispose(); }
                catch (Exception e) { said.Text = e.Message; }
            }));
            y += 48;
            Text("2.  Turn on Developer mode, at the top right.", 30);
            if (oldFolder != null && !string.Equals(oldFolder, folder, StringComparison.OrdinalIgnoreCase)) Text("     Remove the old " + name + " there. It comes from " + oldFolder, 44, Style.Orange);
            Text("3.  Click Load unpacked, paste this folder and press Enter, then click Select Folder:", 26);
            Controls.Add(new TextBox { Text = folder, ReadOnly = true, BorderStyle = BorderStyle.FixedSingle, BackColor = Style.Line, ForeColor = Color.White, Bounds = new Rectangle(Side + 22, y + 4, Wide - 22 - 130, 26) });
            Controls.Add(Style.Button("Copy folder", Style.Blue, Side + Wide - 120, y, 120, () => Copy(folder, "Copied. Paste it as the folder.")));
            y += 52;
            Text("This window closes by itself when Chrome has it. That can take some ten seconds.", 30, Style.Soft);
            said.SetBounds(Side, y, Wide - 110, 34);
            Controls.Add(said);
            Controls.Add(Style.Button("Later", Style.Grey, Side + Wide - 90, y, 90, Close));
            Style.Fit(this);
            ClientSize = new Size(Style.At(Side * 2 + Wide), Style.At(y + 34 + 20));
            TopMost = true; // beside Chrome, which would cover it
            var look = new System.Windows.Forms.Timer { Interval = 1500 };
            look.Tick += (s, e) => { if (!loaded()) return; look.Stop(); Close(); };
            Shown += (s, e) => look.Start();
            FormClosed += (s, e) => look.Dispose();
        }
    }
}
