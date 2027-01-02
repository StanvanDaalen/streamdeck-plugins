using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using GameVolume;
using StanRemote;

namespace SetupKey;

/// <summary>What a press had to say. Problems show a warning on the key; notes are only in the panel.</summary>
internal sealed class Report
{
    /// <summary>Lines that come from several apps at the same time.</summary>
    public sealed class Lines : IEnumerable<string>
    {
        private readonly List<string> _all = new();
        public int Count { get { lock (_all) return _all.Count; } }
        public void Add(string s) { lock (_all) if (!_all.Contains(s)) _all.Add(s); }
        public void AddRange(IEnumerable<string> s) { foreach (var x in s) Add(x); }
        public IEnumerator<string> GetEnumerator() { lock (_all) return _all.ToList().GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public readonly Lines Problems = new(), Notes = new();
    public IEnumerable<string> All => Problems.Concat(Notes).Distinct();
}

/// <summary>Saves what is open into a setup, and brings a setup back.</summary>
internal static class Runner
{
    /// <summary>
    /// Everything that is open now, in this setup. Windows you had unticked stay unticked. Returns the Chrome profiles
    /// whose tabs could not be read; those windows keep the tabs saved before.
    /// </summary>
    public static async Task<List<string>> Save(SavedSetup setup)
    {
        if (setup.Pick) return await Renew(setup);
        var open = Desk.Windows();
        var made = open.Select(w => (Saved: Desk.Save(w), Open: w)).ToList();
        var missing = await Chrome.SaveTabs(made.Where(m => m.Saved.Kind == "chrome").ToList());
        var old = setup.Windows;
        // Files you chose stay, with where their window is now.
        var files = old.Where(o => o.Kind is "file" or "code").ToList();
        foreach (var (s, w) in Desk.Match(files, open))
        {
            (s.Place, s.Spot) = (Desk.PlaceOf(w.H), null);
            made.RemoveAll(m => m.Open.H == w.H);
        }
        foreach (var (s, _) in made)
        {
            var before = old.FirstOrDefault(o => o.Kind == s.Kind && Desk.StartKey(o) == Desk.StartKey(s) && (o.Title == s.Title || made.Count(m => Desk.StartKey(m.Saved) == Desk.StartKey(s)) == 1));
            if (before == null) continue;
            (s.On, s.Order) = (before.On, before.Order);
            if (s.Kind == "chrome" && s.Tabs.Count == 0 && before.Title == s.Title) s.Tabs = before.Tabs;
        }
        setup.Windows = made.Select(m => m.Saved).Concat(files).ToList();
        Prefs.Apply(setup);
        setup.SavedAt = DateTime.Now;
        Before.Remove(setup.Id);
        Store.Save();
        Log.Write($"saved {setup.Id}: {made.Count} windows, {made.Sum(m => m.Saved.Tabs.Count)} tabs, {missing.Count} Chrome profiles without tabs");
        return missing;
    }

    /// <summary>A setup of chosen windows: the places, and the tabs, of the ones that are open. No windows are added.</summary>
    private static async Task<List<string>> Renew(SavedSetup setup)
    {
        var open = Desk.Windows();
        var found = Desk.Match(setup.Windows.Where(w => w.Kind != "chrome"), open).ToDictionary(m => m.Key, m => m.Value);
        foreach (var g in setup.Windows.Where(w => w.Kind == "chrome").GroupBy(w => w.Profile))
            foreach (var (s, h) in await Chrome.Restore(g.Key, g.ToList(), false, new Report()))
                if (open.FirstOrDefault(w => w.H == h) is { } w) found[s] = w;
        foreach (var (s, w) in found)
        {
            var now = Desk.Save(w);
            if (s.Kind is "file" or "code") { (s.Place, s.Spot) = (now.Place, null); continue; }
            (s.Title, s.Exe, s.Class, s.Folder, s.Place, s.Spot) = (now.Title, now.Exe, now.Class, now.Folder, now.Place, null);
        }
        var missing = await Chrome.SaveTabs(found.Where(f => f.Key.Kind == "chrome").Select(f => (f.Key, f.Value)).ToList());
        Prefs.Apply(setup);
        setup.SavedAt = DateTime.Now;
        Before.Remove(setup.Id);
        Store.Save();
        Log.Write($"renewed {setup.Id}: {found.Count} of {setup.Windows.Count} windows");
        return missing;
    }

    /// <summary>Adds one open window to a setup.</summary>
    public static async Task<List<string>> Add(SavedSetup setup, OpenWindow w)
    {
        var s = Desk.Save(w);
        var missing = s.Kind == "chrome" ? await Chrome.SaveTabs(new() { (s, w) }) : new();
        setup.Windows.Insert(0, s);
        Prefs.Apply(setup);
        Before.Remove(setup.Id);
        Store.Save();
        return missing;
    }

    // ---------- how it was before ----------

    private sealed record Moved(IntPtr H, Place? Was, Rect Now, bool Max, bool Min, bool Mine);
    private sealed record Past(List<Moved> Windows, List<IntPtr> Order);

    /// <summary>Per setup that is on: how the windows were before the press.</summary>
    private static readonly Dictionary<string, Past> Before = new();

    public static void Forget(SavedSetup setup) => Before.Remove(setup.Id);

    // ---------- which one is open ----------

    /// <summary>The setups you opened, the last one at the end, with their windows as they were put.</summary>
    private static readonly List<(string Id, List<Moved> Windows)> Opened = new();

    /// <summary>The setup that is open: the last one you opened, for as long as its windows are where it put them. One in fullscreen
    /// counts too, as an episode you watch. Closed, moved or minimized one of them: nothing is open.</summary>
    public static string? Open
    {
        get { lock (Opened) return Opened.Count > 0 && Opened[^1].Windows.All(m => Still(m) || Win.IsWindow(m.H) && !Win.IsIconic(m.H) && Desk.Full(m.H)) ? Opened[^1].Id : null; }
    }

    private static void Opens(SavedSetup setup, IEnumerable<IntPtr> mine)
    {
        var list = mine.Distinct().Where(Win.IsWindow).Select(h => Win.Pixels(() => { Win.GetWindowRect(h, out var r); return new Moved(h, null, r, Win.IsZoomed(h), Win.IsIconic(h), true); })).ToList();
        lock (Opened) { Opened.RemoveAll(o => o.Id == setup.Id); Opened.Add((setup.Id, list)); }
    }

    private static bool Still(Moved m) => Win.Pixels(() => Win.IsWindow(m.H) && Win.IsIconic(m.H) == m.Min && (m.Min || Win.IsZoomed(m.H) == m.Max && Win.GetWindowRect(m.H, out var r) && r.Equals(m.Now)));

    /// <summary>The setup is on and in sight, and you moved none of its windows since: the next press puts everything back.</summary>
    public static bool IsOn(SavedSetup setup) => setup.Back && Before.TryGetValue(setup.Id, out var past) && past.Windows.Where(m => m.Mine).All(Still)
        && !Desk.Hidden(past.Windows.Where(m => m.Mine).Select(m => m.H).ToHashSet());

    /// <summary>Everything as it was before the press. Apps that were started for it are minimized, not closed.</summary>
    public static async Task Undo(SavedSetup setup, Progress? progress = null)
    {
        Interlocked.Increment(ref _press);
        Round(setup);
        if (!Before.Remove(setup.Id, out var past)) return;
        lock (Opened) Opened.RemoveAll(o => o.Id == setup.Id); // the one before it is open again, when its windows are back
        var back = past.Windows.Where(Still).ToList();
        progress?.Start(back.Select(m => ((object)m.H, (System.Drawing.RectangleF?)Desk.Of(m.Now))), true);
        await Task.WhenAll(back.Select(async m =>
        {
            if (m.Was != null) await Desk.Put(m.H, m.Was); else Desk.Minimize(m.H);
            progress?.Ready(m.H);
        }));
        Desk.Stack(past.Order);
        Log.Write($"put back {setup.Id}: {past.Windows.Count} windows");
    }

    private static void Remember(SavedSetup setup, List<(OpenWindow W, Place P)> before, Dictionary<IntPtr, Place?> earlier, HashSet<IntPtr> mine, IEnumerable<IntPtr> aside)
    {
        var list = mine.Concat(aside).Concat(earlier.Keys).Distinct().Where(Win.IsWindow).Select(h => Win.Pixels(() =>
        {
            Win.GetWindowRect(h, out var r);
            return new Moved(h, earlier.TryGetValue(h, out var was) ? was : before.FirstOrDefault(b => b.W.H == h).P, r, Win.IsZoomed(h), Win.IsIconic(h), mine.Contains(h));
        })).ToList();
        if (list.Any(m => m.Mine)) Before[setup.Id] = new(list, before.Select(b => b.W.H).ToList()); else Before.Remove(setup.Id);
    }

    // ---------- making room ----------

    /// <summary>Moves the windows aside that are in the way of the placed ones. Returns those windows.</summary>
    private static async Task<List<IntPtr>> MakeRoom(HashSet<IntPtr> placed, Func<OpenWindow, bool> leave)
    {
        var todo = Win.Pixels(() =>
        {
            var busy = Desk.Busy();
            var plan = new List<(IntPtr H, Place P)>();
            var all = Desk.Windows().Where(w => !Win.IsIconic(w.H)).Select(w => (W: w, R: Win.FrameOf(w.H) ?? default, M: Win.MonitorFromWindow(w.H, 2))).ToList();
            Room.Box Box(OpenWindow w, Rect r)
            {
                var key = Limits.Key(Desk.Save(w));
                Limits.Read(w.H, key);
                var l = Limits.Of(key, Win.DpiOf(w.H), w.H);
                return new(r, l.MinW, l.MinH);
            }
            foreach (var mon in WindowPlacement.Monitors().Where(m => !busy.Contains(m.Handle)))
            {
                var here = all.Where(x => x.M == mon.Handle).ToList();
                var mine = here.Where(x => placed.Contains(x.W.H)).Select(x => x.R).ToList();
                if (mine.Count == 0) continue;
                // Front to back: a window behind another one was not in sight, so it can stay.
                var seen = here.Where(x => !placed.Contains(x.W.H)).ToList();
                seen = seen.Where((x, i) => !seen.Take(i).Any(y => Room.Covers(y.R, x.R))).ToList();
                var inWay = seen.Where(x => !leave(x.W) && mine.Any(m => Room.Overlap(m, x.R))).ToList();
                if (inWay.Count == 0) continue;
                var others = seen.Except(inWay).Where(x => !leave(x.W)).ToList();
                var to = Room.Plan(Desk.Work(mon), mine, inWay.Select(x => Box(x.W, x.R)).ToList(), others.Select(x => Box(x.W, x.R)).ToList());
                var move = inWay.Concat(others).ToList();
                for (int i = 0; i < to.Length; i++) if (to[i] is { } r && !r.Equals(move[i].R)) plan.Add((move[i].W.H, Desk.FrameAt(mon, r)));
            }
            return plan;
        });
        await Task.WhenAll(todo.Select(t => Desk.Put(t.H, t.P)));
        return todo.Select(t => t.H).ToList();
    }

    /// <param name="only">Only put the windows that are open back in place: no devices, no starting, no tabs.</param>
    /// <param name="progress">Hears which windows are in place.</param>
    public static async Task<Report> Apply(SavedSetup setup, bool only, Progress? progress = null)
    {
        int press = Interlocked.Increment(ref _press), round = only ? 0 : Round(setup);
        Desk.NewPress();
        Win.Listen();
        progress?.Start(setup.Windows.Where(w => w.On).Select(w => ((object)w, Desk.Spot(w.At))));
        var report = new Report();
        var problems = report.Problems;
        var before = setup.Back && !only ? Desk.Windows(true).Select(w => (W: w, P: Desk.Save(w).Place)).ToList() : new();
        // Pressed again to see it: what this setup placed itself still goes back to where it was before that.
        var earlier = !only && Before.TryGetValue(setup.Id, out var past) ? past.Windows.Where(Still).ToDictionary(m => m.H, m => m.Was) : new();
        // The monitor before the windows: it may only join or leave Windows with its input.
        if (!only) problems.AddRange(await SetMonitor(setup.Devices));
        var devices = only ? Task.FromResult(new List<string>()) : SetDevices(setup.Devices);
        bool start = !only && setup.Start;
        var wanted = setup.Windows.Where(w => w.On).ToList();
        var placed = new ConcurrentDictionary<SavedWindow, IntPtr>();
        var settle = new Settler(wanted, placed, report, progress);

        // Everything at the same time: windows that are there go to their places, closed apps start and Chrome opens its tabs.
        var apps = wanted.Where(w => w.Kind != "chrome").ToList();
        var match = Desk.Match(apps, Desk.Windows());
        foreach (var (s, w) in match) { placed[s] = w.H; Files.Remember(s, w.H); }
        var there = Desk.Windows(true).Select(w => w.H).ToHashSet();
        Limits.Retry(match.Values.Select(w => w.H));
        var missing = apps.Where(s => !match.ContainsKey(s)).ToList();
        // A game in fullscreen is left alone, but it is open.
        foreach (var s in missing.Where(Files.Opens).ToList())
            if (Desk.Windows(true).Any(w => Files.Score(s, w) > 0)) { missing.Remove(s); progress?.Ready(s); }
        var started = missing.ToHashSet();
        var first = settle.Go();
        if (start)
            foreach (var g in missing.GroupBy(s => (Desk.StartKey(s), s.File)).ToList())
                if (Desk.Start(g.First()) is { } wrong) { problems.Add(wrong); missing.RemoveAll(g.Contains); }
        // A game can take minutes: the key does not wait for that.
        var late = new List<SavedWindow>();
        void FollowLate(List<SavedWindow> which) => _ = Task.Run(async () =>
        {
            try { await Late(setup, round, which, wanted, placed); }
            catch (Exception e) { Log.Write("late: " + e); }
        });
        if (start && missing.Where(s => Files.Home(s) != null).ToList() is { Count: > 0 } games)
        {
            missing.RemoveAll(games.Contains);
            foreach (var s in games) progress?.Ready(s);
            FollowLate(games);
        }

        var unsure = new ConcurrentDictionary<string, bool>(); // profiles in which a saved window was not recognized
        async Task Tabs(string profile, List<SavedWindow> windows)
        {
            Task Found(Dictionary<SavedWindow, IntPtr> found)
            {
                foreach (var (s, h) in found) placed[s] = h;
                return settle.Go();
            }
            try { await Found(await Chrome.Restore(profile, windows, start, report, Found)); }
            catch (Exception e) { Log.Write("chrome: " + e); problems.Add("Chrome did not answer"); }
            if (!windows.All(placed.ContainsKey)) unsure[profile] = true;
        }
        var busy = wanted.Where(w => w.Kind == "chrome").GroupBy(w => w.Profile).Select(g => Tabs(g.Key, g.ToList())).Append(first).ToList();
        if (start && missing.Count > 0) busy.Add(WaitFor(missing, wanted, there, placed, late, settle, report, progress));
        await Task.WhenAll(busy);
        if (late.Count > 0) FollowLate(late);
        // Some change their size once more after going to a monitor with another scale.
        await Task.Delay(500);
        await settle.Go();
        settle.Report();

        if (!only && setup.Others == "minimize")
            foreach (var w in Desk.Windows().Where(w => !placed.Values.Contains(w.H) && !(w.Kind == "chrome" && unsure.ContainsKey(w.Profile)) && !setup.Windows.Any(s => !s.On && Desk.Belongs(s, w))))
                Desk.Minimize(w.H);
        var aside = new List<IntPtr>();
        if (!only && setup.Others == "room")
            aside = await MakeRoom(placed.Values.ToHashSet(), w => w.Kind == "chrome" && unsure.ContainsKey(w.Profile) || setup.Windows.Any(s => !s.On && Desk.Belongs(s, w)));
        Desk.Stack(setup.Windows.Where(placed.ContainsKey).Select(s => placed[s]).ToList());
        Taskbar.Arrange(setup, placed);
        // Nothing of it came: then it is not open.
        if (!only && (placed.Count > 0 || problems.Count == 0)) Opens(setup, placed.Values);
        if (setup.Back && !only) Remember(setup, before, earlier, placed.Values.ToHashSet(), aside);
        problems.AddRange(await devices);
        _ = Task.Run(async () =>
        {
            try { await Watch(press, setup, wanted, placed, start ? started : new(), settle); }
            catch (Exception e) { Log.Write("watch: " + e); }
        });
        Log.Write($"applied {setup.Id}{(only ? " (windows only)" : "")}: {placed.Count} of {wanted.Count} windows" + string.Concat(report.All.Select(p => "; " + p)));
        return report;
    }

    /// <summary>The newest press of any setup; an older one stops looking after its windows.</summary>
    private static int _press;

    /// <summary>
    /// Looks a while longer whether every window is still where it belongs, and puts back what an app moved by itself: many go to
    /// their own last place, or open their real window after an update window, only seconds after they started. What you move,
    /// minimize or make fullscreen yourself is yours from then on.
    /// </summary>
    private static async Task Watch(int press, SavedSetup setup, List<SavedWindow> wanted, ConcurrentDictionary<SavedWindow, IntPtr> placed, HashSet<SavedWindow> started, Settler settle)
    {
        var from = DateTime.UtcNow;
        var yours = new HashSet<SavedWindow>();
        var off = new Dictionary<SavedWindow, int>();
        var again = new Dictionary<SavedWindow, int>();
        var looked = DateTime.MinValue;
        var origin = Win.Origin();
        // An app that comes in front by itself just after the press: the setup goes over it again. Not when you did that.
        int raised = 0;
        bool mayRaise = true;
        while (_press == press && placed.Keys.Any(s => !yours.Contains(s) && Left(s)))
        {
            await Task.Delay(250);
            if (Win.Origin() != origin) return; // another main display, such as with a console on: Monitor looks after the windows then
            if (mayRaise &= Win.LastClick < from && raised < 3 && DateTime.UtcNow - from < TimeSpan.FromSeconds(3))
            {
                var mine = setup.Windows.Where(s => placed.ContainsKey(s) && !yours.Contains(s)).Select(s => placed[s]).ToList();
                if (Desk.Behind(mine).Count > 0)
                {
                    Desk.Stack(mine);
                    raised++;
                    Log.Write("watch: another app came in front, the setup is over it again");
                }
            }
            var to = Desk.Places(wanted, placed);
            foreach (var (s, h) in placed.ToList())
            {
                if (_press != press) return;
                if (yours.Contains(s) || !Left(s)) continue;
                if (!Win.IsWindow(h))
                {
                    if (!started.Contains(s)) { yours.Add(s); continue; } // you closed it
                    if (DateTime.UtcNow - looked < TimeSpan.FromSeconds(1)) continue;
                    looked = DateTime.UtcNow;
                    if (!Desk.Match(new[] { s }, Desk.Windows().Where(w => !placed.Values.Contains(w.H))).TryGetValue(s, out var next)) continue;
                    placed[s] = next.H;
                    Log.Write($"watch: {s.Name} opened its real window");
                    Taskbar.Arrange(setup, placed);
                    await settle.Go();
                    Again(h, next.H);
                    continue;
                }
                if (Win.InYourHands(h) || Win.IsIconic(h) && to[s]?.State != "min" || Desk.Full(h) || to[s] is { } low && Desk.Opened(h, low)) { yours.Add(s); continue; }
                if (to[s] is not { } place || !Desk.HasMonitor(place) || Desk.Settled(h, place)) { off[s] = 0; continue; }
                if ((off[s] = off.GetValueOrDefault(s) + 1) < 3) continue; // moving right now, perhaps
                off[s] = 0;
                if ((again[s] = again.GetValueOrDefault(s) + 1) > 4) { yours.Add(s); Log.Write($"watch: {s.Name} keeps going somewhere else"); continue; }
                bool ok = await Desk.Put(h, place);
                Log.Write($"watch: {s.Name} had moved, {(ok ? "put back" : "could not be put back")}");
                Again(h, h);
            }
        }

        bool Left(SavedWindow s) => DateTime.UtcNow - from < TimeSpan.FromSeconds(started.Contains(s) ? 30 : 8);
        // The key knows this place too, or it would think that you moved the window.
        void Again(IntPtr was, IntPtr now)
        {
            void In(List<Moved> windows)
            {
                if (windows.FindIndex(m => m.H == was) is not (>= 0 and var i)) return;
                Win.Pixels(() => { Win.GetWindowRect(now, out var r); windows[i] = windows[i] with { H = now, Now = r, Max = Win.IsZoomed(now) }; return true; });
            }
            lock (Opened) foreach (var o in Opened.Where(o => o.Id == setup.Id)) In(o.Windows);
            if (Before.TryGetValue(setup.Id, out var past)) In(past.Windows);
        }
    }

    /// <summary>Puts the windows found so far in their places, together, with the sizes their apps allow.</summary>
    private sealed class Settler(List<SavedWindow> wanted, ConcurrentDictionary<SavedWindow, IntPtr> placed, Report report, Progress? progress)
    {
        private readonly SemaphoreSlim _one = new(1, 1);
        private readonly Dictionary<IntPtr, Place> _was = new();
        private readonly HashSet<SavedWindow> _failed = new();

        public async Task Go()
        {
            await _one.WaitAsync();
            try
            {
                // A second round when an app turned out to have other limits than was known, such as on another scale.
                for (int i = 0; i < 3; i++)
                {
                    var now = placed.Where(p => Win.IsWindow(p.Value)).ToList();
                    if (i == 0) Parallel.ForEach(now, p => Limits.Read(p.Value, Limits.Key(p.Key)));
                    var to = Desk.Places(wanted, placed);
                    var ok = await Task.WhenAll(now.Select(async p => (p.Key, Ok: await One(p.Key, p.Value, to[p.Key]))));
                    foreach (var (s, good) in ok) if (good) { _failed.Remove(s); progress?.Ready(s); } else _failed.Add(s);
                    bool again = false;
                    foreach (var (s, h) in now) again |= Limits.Read(h, Limits.Key(s));
                    var refused = await Task.WhenAll(now.Select(p => to[p.Key] is { } place ? Desk.Refused(p.Value, place, Limits.Key(p.Key)) : Task.FromResult(false)));
                    again |= refused.Any(r => r);
                    if (!again) break;
                }
            }
            finally { _one.Release(); }
        }

        private async Task<bool> One(SavedWindow s, IntPtr h, Place? to)
        {
            if (to != null && Desk.HasMonitor(to))
            {
                if (Desk.Opened(h, to)) return true;
                lock (_was) if (!_was.ContainsKey(h)) _was[h] = Desk.PlaceOf(h);
                return await Desk.Put(h, to);
            }
            // It does not fit, or its monitor is off: it stays, or goes back when that showed only there.
            Place? was;
            lock (_was) was = _was.GetValueOrDefault(h);
            if (was != null) await Desk.Put(h, was);
            return true;
        }

        /// <summary>What did not work out, in words; once, when everything is done.</summary>
        public void Report()
        {
            var to = Desk.Places(wanted, placed);
            foreach (var s in placed.Keys)
                if (Desk.Away(s.At)) report.Notes.Add($"{s.Name} is minimized: its monitor{(s.At.MonitorName.Length > 0 ? $" ({s.At.MonitorName})" : "")} is off");
                else if (to[s] == null) report.Notes.Add($"{s.Name} stays where it is: it is too large for {s.At.MonitorName}. Choose another screen for it.");
                else if (_failed.Contains(s)) report.Problems.Add($"{s.Name} could not be moved");
        }
    }

    /// <summary>Apps that were just started: each window goes to its place as it shows.</summary>
    private static async Task WaitFor(List<SavedWindow> missing, List<SavedWindow> wanted, HashSet<IntPtr> there, ConcurrentDictionary<SavedWindow, IntPtr> placed, List<SavedWindow> late, Settler settle, Report report, Progress? progress)
    {
        var from = DateTime.UtcNow;
        var until = from.AddSeconds(40);
        var seen = new Dictionary<IntPtr, DateTime>();
        var again = new List<(DateTime At, SavedWindow S, IntPtr H)>();
        while (DateTime.UtcNow < until && (missing.Count > 0 || again.Count > 0))
        {
            await Task.Delay(100);
            // Many apps go back to their own last place just after showing.
            var due = again.Where(a => a.At <= DateTime.UtcNow).ToList();
            foreach (var a in due)
            {
                again.Remove(a);
                if (Win.IsWindow(a.H) || !placed.TryRemove(a.S, out _)) continue;
                missing.Add(a.S); // that was its loading window
                progress?.Lost(a.S);
                again.RemoveAll(x => x.S == a.S);
            }
            if (missing.Count > 0)
            {
                var open = Desk.Windows().Where(w => !placed.Values.Contains(w.H)).ToList();
                var found = Desk.Match(missing, open).Select(m => (S: m.Key, W: m.Value)).ToList();
                if (missing.Any(Files.Opens))
                {
                    foreach (var w in open.Where(w => !there.Contains(w.H))) seen.TryAdd(w.H, DateTime.UtcNow);
                    var free = open.Where(w => seen.ContainsKey(w.H) && !found.Any(f => f.W.H == w.H) && !wanted.Any(s => s.Kind != "file" && Desk.Belongs(s, w) || Files.Score(s, w) > 0));
                    found.AddRange(Files.Guess(missing.Where(s => !found.Any(f => f.S == s)).ToList(), free.Select(w => (w, seen[w.H])).ToList()));
                }
                foreach (var (s, w) in found)
                {
                    missing.Remove(s);
                    placed[s] = w.H;
                    Files.Remember(s, w.H);
                    foreach (int ms in new[] { 0, 500, 1500 }) again.Add((DateTime.UtcNow.AddMilliseconds(ms), s, w.H));
                    due.Add(default);
                }
                // It is opened; not everything has a window, or a new one.
                foreach (var s in missing.Where(s => s.Kind is "file" or "code" && DateTime.UtcNow - from > Files.Patience(s)).ToList())
                {
                    missing.Remove(s);
                    progress?.Ready(s);
                    if (!Files.IsScript(s)) late.Add(s);
                    Log.Write($"{s.Name}: opened, no window of its own found");
                }
            }
            if (due.Count > 0) await settle.Go();
            // A second window of an app that opens only one: do not wait for that the whole time.
            if (missing.All(m => placed.Keys.Any(p => Desk.StartKey(p) == Desk.StartKey(m))) && until > DateTime.UtcNow.AddSeconds(5)) until = DateTime.UtcNow.AddSeconds(5);
        }
        foreach (var s in missing)
            // Such as a call in its own window: the app is there, only you can open that one.
            if (placed.Keys.Any(p => Desk.StartKey(p) == Desk.StartKey(s))) report.Notes.Add($"{s.Name}: open this window yourself: {s.Title}");
            else { report.Problems.Add($"{s.Name} did not open its window"); late.Add(s); }
    }

    // ---------- games and others that take long ----------

    private static readonly ConcurrentDictionary<string, int> Rounds = new();
    /// <summary>A new press of this setup, or putting it back, ends the waiting of the one before.</summary>
    private static int Round(SavedSetup setup) => Rounds.AddOrUpdate(setup.Id, 1, (_, n) => n + 1);

    private sealed class Coming { public IntPtr H; public DateTime Since; public int Moves; public readonly HashSet<IntPtr> Had = new(); }

    /// <summary>
    /// Keeps looking for the windows of what starts slowly, and puts only those in their place, whenever they come. A game often
    /// shows a small window or a launcher first: each new window of it gets the place. What you move yourself, or what is in
    /// fullscreen, is left alone.
    /// </summary>
    private static async Task Late(SavedSetup setup, int round, List<SavedWindow> late, List<SavedWindow> wanted, ConcurrentDictionary<SavedWindow, IntPtr> placed)
    {
        var from = DateTime.UtcNow;
        var origin = Win.Origin();
        var coming = late.ToDictionary(s => s, _ => new Coming());
        while (coming.Count > 0 && DateTime.UtcNow - from < TimeSpan.FromMinutes(10))
        {
            await Task.Delay(500);
            if (Rounds.GetValueOrDefault(setup.Id) != round || Store.Find(setup.Id) != setup || Win.Origin() != origin) return;
            var open = Desk.Windows(true).Where(w => !placed.Values.Contains(w.H) && !coming.Values.Any(c => c.Had.Contains(w.H))).ToList();
            foreach (var (s, w) in Desk.Match(coming.Keys, open))
            {
                var c = coming[s];
                (c.H, c.Since, c.Moves) = (w.H, DateTime.UtcNow, 0);
                c.Had.Add(w.H);
                Files.Remember(s, w.H);
                Log.Write($"late: {s.Name} came after {(DateTime.UtcNow - from).TotalSeconds:0} s");
                Taskbar.Arrange(setup, placed.Where(x => !coming.ContainsKey(x.Key)).Concat(coming.Where(x => x.Value.H != 0).Select(x => KeyValuePair.Create(x.Key, x.Value.H))));
            }
            foreach (var (s, c) in coming.ToList())
            {
                // Its next window, if there is one, is new again; this one is yours after a while.
                if (c.H == 0 || !Win.IsWindow(c.H) || DateTime.UtcNow - c.Since > TimeSpan.FromSeconds(20)) continue;
                if (Desk.Full(c.H) || Win.IsHungAppWindow(c.H)) continue;
                if (Win.InYourHands(c.H)) { coming.Remove(s); continue; }
                var all = new Dictionary<SavedWindow, IntPtr>(placed) { [s] = c.H };
                if (Desk.Places(wanted, all).GetValueOrDefault(s) is not { } place || !Desk.HasMonitor(place) || Desk.Settled(c.H, place)) continue;
                if (Desk.Opened(c.H, place)) { coming.Remove(s); continue; }
                if (Win.IsIconic(c.H) && c.Moves > 0) { coming.Remove(s); continue; } // you minimized it
                if (++c.Moves > 4) { Log.Write($"late: {s.Name} keeps going somewhere else"); c.Since = DateTime.MinValue; continue; }
                Log.Write($"late: {s.Name} {(await Desk.Put(c.H, place) ? "is in its place" : "could not be moved")}");
            }
        }
    }

    private static async Task<(JsonObject? Reply, string? Problem)> Ask(string plugin, string name, JsonObject question)
    {
        var reply = await Remote.Ask(plugin, question);
        return (reply, reply == null ? $"{name} did not answer (is the plugin installed and up to date?)" : (string?)reply["error"] is { } e ? $"{name}: {e}" : null);
    }

    private static async Task<List<string>> SetMonitor(Devices d)
    {
        if (d.Monitor.Length == 0 || d.Input <= 0) return new();
        var (reply, problem) = await Ask("monitor", "Monitor", new JsonObject { ["cmd"] = "set", ["monitor"] = d.Monitor, ["input"] = d.Input });
        if ((bool?)reply?["switched"] == true) await Quiet(); // Windows, and the Monitor plugin, move windows now
        return problem == null ? new() : new() { problem };
    }

    /// <summary>Until the monitors stay as they are: one that changed its input can leave Windows and come back seconds later.</summary>
    private static async Task Quiet()
    {
        static string Now() => string.Join("|", WindowPlacement.Monitors().Select(m => $"{m.Id} {m.Bounds.Left},{m.Bounds.Top},{m.Bounds.Right},{m.Bounds.Bottom}").Order());
        await Task.Delay(1000);
        var (was, since, until) = (Now(), DateTime.UtcNow, DateTime.UtcNow.AddSeconds(8));
        while (DateTime.UtcNow < until && DateTime.UtcNow - since < TimeSpan.FromSeconds(1.5))
        {
            await Task.Delay(200);
            if (Now() is var now && now != was) (was, since) = (now, DateTime.UtcNow);
        }
    }

    private static async Task<List<string>> SetDevices(Devices d)
    {
        var all = new List<Task<(JsonObject? Reply, string? Problem)>>();
        if (d.Lights == "off") all.Add(Ask("hue", "Hue Control", new JsonObject { ["cmd"] = "off", ["room"] = d.Room }));
        else if (d.Lights.Length > 0) all.Add(Ask("hue", "Hue Control", new JsonObject { ["cmd"] = "scene", ["scene"] = d.Lights }));
        if (d.Sound.Length > 0) all.Add(Ask("scarlett", "Scarlett Switch", new JsonObject { ["cmd"] = "set", ["output"] = d.Sound }));
        return (await Task.WhenAll(all)).Select(x => x.Problem).OfType<string>().ToList();
    }
}
