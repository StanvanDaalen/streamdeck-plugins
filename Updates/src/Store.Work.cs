using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using PluginInstaller;

namespace PluginStore
{
    /// <summary>What the window does: get the list, and install or update what you ask for.</summary>
    internal sealed partial class Store
    {
        private sealed class Row { public Entry Entry; public string Said; public bool Waits, Bad, Fresh; public readonly HashSet<string> Also = new HashSet<string>(); }

        /// <summary>How a plugin looks in the list. Main: the blue button, for an update.</summary>
        private struct Looks { public string Button, Side, Said; public bool On, Main, Bad; public Color Color; }

        /// <summary>What the bar at the bottom says.</summary>
        private struct Foot1 { public string Head, Text, Button, Number; public Action Click; public Sign Sign; public Color Color; public Color? Rim; public float? Part; public bool Turns; }

        private readonly List<Row> _rows = new List<Row>();
        private readonly Queue<Row> _queue = new Queue<Row>();
        private readonly Tool _deck = new Tool { Name = "Elgato Stream Deck", Uninstall = "^Elgato Stream Deck", Newest = "6.5" };
        private readonly bool _still;
        private Catalog _catalog;
        private string _tab, _problem;
        private DateTime _looked;
        private Row _now;
        private int _asked, _done, _wrong;
        private bool _busy, _loading;
        /// <summary>The key this app came from was updated, so this window is the old one.</summary>
        private bool _old;

        /// <param name="still">For a picture: everything at once, nothing moves.</param>
        /// <param name="open">Also for a picture: what is folded open.</param>
        public Store(string tab, bool still, string open = null)
        {
            _still = still;
            _tab = tab ?? "all";
            Dress();
            // Back from Stream Deck or Chrome: look again.
            Activated += (s, e) => { if (!_busy && !_loading && !_still && _catalog != null) { _catalog.Look(); Invalidate(); } };
            FormClosing += (s, e) =>
            {
                if (_busy && MessageBox.Show(this, "Something is still being installed. Close anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.No) { e.Cancel = true; return; }
                try { Directory.Delete(Places.Temp(), true); } catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { } // what was downloaded
            };
            if (still)
            {
                Take(Catalog.Load());
                foreach (var id in (open ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) { _open.Add("p:" + id); _open.Add("n:" + id); }
            }
            else Shown += (s, e) => Load2();
        }

        /// <summary>A window of a test never takes the keyboard from what you are doing.</summary>
        protected override bool ShowWithoutActivation => _still || Places.Test != null;

        private IEnumerable<string> Groups() => _catalog?.Groups ?? Enumerable.Empty<string>();

        private void Load2()
        {
            if (_loading || _busy) return;
            _loading = true;
            _problem = null;
            _done = _wrong = 0;
            Go1();
            new Thread(() =>
            {
                Catalog found = null;
                string problem = null;
                var started = Stopwatch.StartNew();
                try { found = Catalog.Load(); }
                catch (Exception e) { problem = e is System.Net.WebException ? "GitHub cannot be reached. Check your internet connection and try again." : e.Message; }
                if (found == null && _catalog == null) found = Catalog.Last(); // better than an empty window
                if (started.ElapsedMilliseconds < 500) Thread.Sleep(500 - (int)started.ElapsedMilliseconds); // otherwise a click seems to do nothing
                Tell(() =>
                {
                    _loading = false;
                    _problem = problem;
                    if (found != null) Take(found);
                    Invalidate();
                });
            }) { IsBackground = true }.Start();
        }

        private void Take(Catalog list)
        {
            bool first = _catalog == null;
            _catalog = list;
            _looked = list.Asked;
            Inside.Fetch = list.Fetch;
            _deck.Look();
            _rows.Clear();
            _rows.AddRange(list.Entries.Select(e => new Row { Entry = e }));
            if (first) foreach (var g in list.Groups) _open.Add("g:" + g);
            if (first && list.Entries.Count(e => e.Installed) < 2) _open.Add("g:start"); // new here
        }

        private bool Shows(Row r)
        {
            var e = r.Entry;
            if (_tab == "have" && !e.Installed) return false;
            if (_tab == "updates" && !e.HasUpdate && !r.Waits && r.Said == null) return false;
            var words = _find.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var all = $"{e.Name} {e.About} {e.Short} {string.Join(" ", e.More)} {e.Use} {e.Needs} {e.Group}";
            return words.All(w => all.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private Looks Look1(Row r)
        {
            var e = r.Entry;
            bool deck = _deck.State == State.Ok;
            bool alone = !deck && e.Plugin != null && e.Extension != null && e.Extension.File == e.File; // works without a Stream Deck
            bool have = alone ? e.Extension.State == State.Ok : e.Installed;
            bool todo = alone ? !have : !have || e.HasUpdate || e.Unfinished;
            var k = new Looks { Said = r.Said, Bad = r.Bad, Color = Text3, Side = "" };
            if (r.Waits || todo) k.Button = r.Waits ? r == _now ? "Busy" : "Waiting" : !have ? "Install" : e.HasUpdate ? "Update" : "Finish";
            k.On = !r.Waits && todo && (deck || alone || e.Plugin == null);
            k.Main = have && e.HasUpdate;
            if (!have || r.Waits) return k;
            if (e.HasUpdate) { k.Color = Orange; k.Side = e.Main.State == State.Old && Versions.IsOld(e.Main.Version, e.Main.Newest) ? $"{Versions.Short(e.Main.Version)} → {Versions.Short(e.Main.Newest)}" : "New Chrome extension"; }
            else if (e.Unfinished) { k.Color = Orange; k.Side = "One step left"; }
            else k.Side = Versions.Short(e.Main.Version);
            return k;
        }

        private Foot1 Status()
        {
            int updates = _catalog?.Updates ?? 0;
            var f = new Foot1 { Color = Text2, Sign = Sign.Around };
            if (_busy)
            {
                f.Head = _asked == 1 ? "Installing " + _now?.Entry.Name : $"Installing {Math.Min(_done + 1, _asked)} of {_asked}" + (_now == null ? "" : ": " + _now.Entry.Name);
                f.Text = "Confirm it when Stream Deck asks. Your keys, dials and settings stay.";
                f.Turns = true; f.Color = BlueOver; f.Part = (float)_done / Math.Max(1, _asked);
            }
            else if (_old) { f.Head = "This app has a new version"; f.Text = "Open it again to use it."; f.Color = BlueOver; f.Button = "Open again"; f.Click = () => { if (Start.Renew()) Close(); }; }
            else if (_loading) { f.Head = "Checking for updates"; f.Text = "Reading the list on GitHub"; f.Turns = true; }
            else if (_problem != null) { f.Head = "No connection with the list"; f.Text = _problem; f.Sign = Sign.Alert; f.Color = Orange; f.Button = "Try again"; f.Click = Load2; }
            else if (_catalog == null) { f.Head = ""; f.Text = ""; }
            else if (_deck.State != State.Ok) { f.Head = "The Stream Deck app was not found"; f.Text = "These plugins need version 6.5 or newer."; f.Sign = Sign.Alert; f.Color = Orange; f.Button = "Get the app"; f.Click = () => Web("https://www.elgato.com/downloads"); }
            else if (updates > 0)
            {
                f.Number = updates.ToString(); f.Rim = Color.FromArgb(120, Orange);
                f.Head = updates == 1 ? "1 update is ready" : updates + " updates are ready";
                f.Text = _wrong > 0 ? (_wrong == 1 ? "One did not work. Its plugin says why." : _wrong + " did not work. The plugins say why.") : "Stream Deck asks you to confirm each one. Your keys and settings stay.";
                f.Button = updates == 1 ? "Update" : "Update all";
                f.Click = () => { foreach (var r in _rows.Where(r => r.Entry.HasUpdate).ToList()) Ask(r); };
            }
            else { f.Head = "Everything is up to date"; f.Text = (DateTime.Now - _looked).TotalSeconds < 60 ? "Checked just now" : $"Last checked at {_looked:HH:mm}"; f.Sign = Sign.Check; f.Color = Green; f.Button = "Check again"; f.Click = Load2; }
            return f;
        }

        private static void Web(string page) { try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose(); } catch (Exception) { } }

        /// <summary>A click on the button of a plugin. Something new folds open, with what else to install at the top.</summary>
        private void Want(Row r)
        {
            bool isNew = !r.Entry.Installed;
            Ask(r);
            if (!isNew) return;
            r.Fresh = true;
            Fold("p:" + r.Entry.Id);
            _open.Add("p:" + r.Entry.Id);
        }

        /// <summary>The plugins of these that can be installed now and are not there yet.</summary>
        private List<Row> Missing(IEnumerable<Entry> which) => which.Select(e => _rows.FirstOrDefault(r => r.Entry == e)).Where(r => r != null && !r.Entry.Installed && Look1(r).On).ToList();

        private void Ask(Row r)
        {
            if (r.Waits) return;
            r.Waits = true;
            r.Said = null;
            r.Bad = false;
            lock (_queue) _queue.Enqueue(r);
            if (!_busy)
            {
                _busy = true;
                _asked = _done = _wrong = 0;
                var work = new Thread(Go) { IsBackground = true };
                work.SetApartmentState(ApartmentState.STA); // the clipboard, for the steps in Chrome
                work.Start();
            }
            _asked++;
            Go1();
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
                    Tell(() => { lock (_queue) more = _queue.Count > 0; if (!more) { _busy = false; _now = null; _catalog.Look(); Invalidate(); } });
                    if (more) continue;
                    return;
                }
                Tell(() => { _now = r; Invalidate(); });
                string wrong = null, was = r.Entry.Main.Version;
                foreach (var p in r.Entry.Todo(_deck.State == State.Ok).ToList())
                {
                    p.Get(text => Tell(() => { r.Said = text; Invalidate(); }), Steps);
                    if (p.State == State.Ok) continue;
                    wrong = p.Note ?? p.Name + " was not installed.";
                    if (p != r.Entry.Extension) break; // without the programs there is no point in the rest
                }
                Tell(() => { r.Waits = false; r.Said = wrong; r.Bad = wrong != null; _done++; if (wrong != null) _wrong++; r.Entry.Look(); _old |= wrong == null && was != null && was != r.Entry.Main.Version && r.Entry.Id == Start.Id; Invalidate(); });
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
