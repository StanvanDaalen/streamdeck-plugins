using System.Text.Json.Nodes;
using StanRemote;

namespace SetupKey;

/// <summary>Saves what is open into a setup, and brings a setup back.</summary>
internal static class Runner
{
    /// <summary>
    /// Everything that is open now, in this setup. Windows you had unticked stay unticked. Returns the Chrome profiles
    /// whose tabs could not be read; those windows keep the tabs saved before.
    /// </summary>
    public static async Task<List<string>> Save(SavedSetup setup)
    {
        var open = Desk.Windows();
        var made = open.Select(w => (Saved: Desk.Save(w), Open: w)).ToList();
        var missing = await Chrome.SaveTabs(made.Where(m => m.Saved.Kind == "chrome").ToList());
        var old = setup.Windows;
        foreach (var (s, _) in made)
        {
            var before = old.FirstOrDefault(o => o.Kind == s.Kind && Desk.StartKey(o) == Desk.StartKey(s) && o.Profile == s.Profile && (o.Title == s.Title || made.Count(m => Desk.StartKey(m.Saved) == Desk.StartKey(s)) == 1));
            if (before == null) continue;
            s.On = before.On;
            if (s.Kind == "chrome" && s.Tabs.Count == 0 && before.Title == s.Title) s.Tabs = before.Tabs;
        }
        setup.Windows = made.Select(m => m.Saved).ToList();
        setup.SavedAt = DateTime.Now;
        Store.Save();
        Log.Write($"saved {setup.Id}: {made.Count} windows, {made.Sum(m => m.Saved.Tabs.Count)} tabs, {missing.Count} Chrome profiles without tabs");
        return missing;
    }

    /// <param name="only">Only put the windows that are open back in place: no devices, no starting, no tabs.</param>
    public static async Task<List<string>> Apply(SavedSetup setup, bool only)
    {
        var problems = new List<string>();
        // The monitor before the windows: it may only join or leave Windows with its input.
        if (!only) problems.AddRange(await SetMonitor(setup.Devices));
        var devices = only ? Task.FromResult(new List<string>()) : SetDevices(setup.Devices);
        bool start = !only && setup.Start;
        var wanted = setup.Windows.Where(w => w.On).ToList();
        var placed = new Dictionary<SavedWindow, IntPtr>();

        async Task Place(SavedWindow s, IntPtr h)
        {
            placed[s] = h;
            if (!await Desk.Put(h, s.Place)) problems.Add($"{s.Name} could not be moved");
        }

        // What is there first: that is quick. Then the apps that have to start, while Chrome opens its tabs.
        var apps = wanted.Where(w => w.Kind != "chrome").ToList();
        var match = Desk.Match(apps, Desk.Windows());
        foreach (var (s, w) in match) await Place(s, w.H);
        var missing = apps.Where(s => !match.ContainsKey(s)).ToList();
        if (start)
            foreach (var g in missing.GroupBy(Desk.StartKey).ToList())
                if (Desk.Start(g.First()) is { } wrong) { problems.Add(wrong); missing.RemoveAll(g.Contains); }

        foreach (var g in wanted.Where(w => w.Kind == "chrome").GroupBy(w => w.Profile))
        {
            try
            {
                foreach (var (s, h) in await Chrome.Restore(g.Key, g.ToList(), start, problems)) await Place(s, h);
            }
            catch (Exception e) { Log.Write("chrome: " + e); problems.Add("Chrome did not answer"); }
        }

        if (start && missing.Count > 0) await WaitFor(missing, placed, problems);
        if (!only && setup.Others == "minimize")
            foreach (var w in Desk.Windows().Where(w => !placed.ContainsValue(w.H) && !setup.Windows.Any(s => !s.On && Desk.StartKey(s) == Desk.StartKey(Desk.Save(w)))))
                Desk.Minimize(w.H);
        Desk.Stack(setup.Windows.Where(placed.ContainsKey).Select(s => placed[s]).ToList());
        problems.AddRange(await devices);
        Log.Write($"applied {setup.Id}{(only ? " (windows only)" : "")}: {placed.Count} of {wanted.Count} windows" + string.Concat(problems.Select(p => "; " + p)));
        return problems;
    }

    /// <summary>Apps that were just started: each window goes to its place as it shows.</summary>
    private static async Task WaitFor(List<SavedWindow> missing, Dictionary<SavedWindow, IntPtr> placed, List<string> problems)
    {
        var until = DateTime.UtcNow.AddSeconds(40);
        var again = new List<(DateTime At, SavedWindow S, IntPtr H)>();
        while (DateTime.UtcNow < until && (missing.Count > 0 || again.Count > 0))
        {
            await Task.Delay(300);
            // Many apps go back to their own last place just after showing.
            foreach (var a in again.Where(a => a.At <= DateTime.UtcNow).ToList())
            {
                again.Remove(a);
                if (Win.IsWindow(a.H)) await Desk.Put(a.H, a.S.Place);
                else { placed.Remove(a.S); missing.Add(a.S); } // that was its loading window
            }
            if (missing.Count == 0) continue;
            foreach (var (s, w) in Desk.Match(missing, Desk.Windows().Where(w => !placed.ContainsValue(w.H))))
            {
                missing.Remove(s);
                placed[s] = w.H;
                await Desk.Put(w.H, s.Place);
                again.Add((DateTime.UtcNow.AddSeconds(1.5), s, w.H));
            }
            // A second window of an app that opens only one: do not wait for that the whole time.
            if (missing.All(m => placed.Keys.Any(p => Desk.StartKey(p) == Desk.StartKey(m))) && until > DateTime.UtcNow.AddSeconds(5)) until = DateTime.UtcNow.AddSeconds(5);
        }
        foreach (var s in missing) problems.Add($"{s.Name} did not open its window");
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
        if ((bool?)reply?["switched"] == true) await Task.Delay(2000); // Windows, and the Monitor plugin, move windows now
        return problem == null ? new() : new() { problem };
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
