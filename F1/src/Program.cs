namespace F1;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder. Anything we launch (Steam, a game, Spotify, Chrome)
        // inherits that working folder and keeps it locked for as long as it runs, so Stream Deck can then
        // neither remove nor update the plugin. Work from the user folder instead (all our files use full paths).
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        // Build step: write the static SVG images into the plugin folder.
        if (Arg("--assets") is { } dir)
        {
            Art.WriteAssets(dir);
            return 0;
        }

        // Install step: put the user's own logo (settings folder) on the installed plugin's icons.
        if (Arg("--brand") is { } brandDir)
        {
            try
            {
                int n = Art.WriteBrandAssets(brandDir);
                Console.WriteLine(n > 0 ? $"Own logo used for {n} icons." : "No own logo found, standard icons kept.");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine("Own logo failed: " + e.Message); return 1; }
        }

        // Build check: the dial icons as the touch strip gets them (PNG).
        if (Arg("--png-test") is { } pngDir)
        {
            if (args.Contains("--no-labels")) Store.Current.KeyLabels = false;
            KeySheet.Write(pngDir);
            if (Art.KeyWithLogo("F1 Mode") is { } logo)
                File.WriteAllBytes(Path.Combine(pngDir, "key-mode-logo.png"), Convert.FromBase64String(logo[(logo.IndexOf(',') + 1)..]));
            return 0;
        }

        Apps.MakeDpiAware();
        // Only the plugin itself (started by Stream Deck with -port) starts a new log; tools keep it readable.
        Store.Load(freshLog: Arg("-port") != null);

        // Test: give desktop N (1-based) a name, then read the name back from the registry.
        if (Arg("--name-desktop") is { } nd && int.TryParse(nd, out var deskNo) && Arg("--name") is { } deskName)
        {
            var ids = Desktops.Info().Ids;
            string result;
            try
            {
                if (deskNo >= 1 && deskNo <= ids.Count) { Desktops.SetName(ids[deskNo - 1], deskName); result = "SetName called"; }
                else result = $"no desktop {deskNo} (there are {ids.Count})";
            }
            catch (Exception e) { result = "error: " + e; }
            File.WriteAllText(Path.Combine(Store.Dir, "name-test.txt"), $"{result}\nfound as '{deskName}': {Desktops.FindByName(deskName)}");
            return 0;
        }

        // Test: stack MultiViewer's windows by height.
        if (args.Contains("--stack"))
        {
            File.WriteAllText(Path.Combine(Store.Dir, "stack-test.txt"), $"gestapeld: {await MvSetups.StackAsync()}");
            return 0;
        }

        // Diagnostics without Stream Deck: what the plugin sees right now.
        // (WinExe has no console, so the report goes to a file.)
        if (Arg("--check") is { } report)
        {
            var mv = await MultiViewer.StateAsync();
            var zone = Store.Current.ZoneList.FirstOrDefault(z => z.Name == Store.Current.Group)
                       ?? new ZoneDef { Name = Store.Current.Group, Group = Store.Current.Group };
            var lights = await Hue.LightsAsync(zone);
            var perZone = new List<string>();
            foreach (var z in Store.Current.ZoneList) perZone.Add($"{z.Name}={(await Hue.LightsAsync(z)).Count}");
            var (ids, cur) = Desktops.Info();
            var empty = ids.Select((id, i) => $"{i + 1}:{(Desktops.IsEmpty(id, ignoreF1Apps: true) ? "leeg" : "bezet")}");
            var (live, type) = await Uf1.LiveSessionAsync();
            // what the weekend keys would open: every session of the last weekend that is over
            await Schedule.RefreshAsync();
            var weekend = new List<string>();
            foreach (var x in Schedule.LastWeekends(3).SelectMany(w => w.Sessions))
                weekend.Add($"{x.Location} {x.Name}={(await Replays.FindOnF1TvAsync(x.Meeting, x.Key, x.Name))?.ToString() ?? "-"}");
            File.WriteAllLines(report, new[]
            {
                $"hue: paired={Hue.Paired} group='{Store.Current.Group}' lights={lights.Count} zones: {string.Join(", ", perZone)}",
                $"multiviewer: online={mv.Online} session={mv.Session ?? "-"} track={mv.TrackStatus} players={mv.Players.Count} main={mv.Main?.Title ?? "-"}",
                $"desktops: {ids.Count}, current={cur + 1}, {string.Join(' ', empty)}",
                $"uf1: ready={await Uf1.ReadyAsync()} live={live} type={type ?? "-"} race={Uf1.FindLayout("race") ?? "-"} quali={Uf1.FindLayout("quali") ?? "-"}",
                $"mv setups: {string.Join(", ", MvSetups.List().Select(s => $"{s.Name} ({s.Players} players)"))} · race={MvSetups.Find("race") ?? "-"} quali={MvSetups.Find("quali") ?? "-"} · connection={await MvSetups.ReadyAsync()}",
                $"best of the rest: {string.Join(", ", await MvSetups.BestOfRestAsync())}",
                $"laatste race: {await Replays.LatestAsync("race")} · laatste quali: {await Replays.LatestAsync("quali")}",
                $"weekendknoppen: {string.Join(" | ", weekend)}",
                $"vooraf (weekend {Replays.LastMeetingKey}): race {string.Join(",", await Replays.ExpectedRestAsync("race", Replays.LastMeetingKey ?? 0))} · quali {string.Join(",", await Replays.ExpectedRestAsync("quali", Replays.LastMeetingKey ?? 0))}",
            });
            return 0;
        }

        var port = Arg("-port");
        var uuid = Arg("-pluginUUID");
        var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;

        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Store.Log("fatal: " + e); return 1; }
        return 0;
    }
}
