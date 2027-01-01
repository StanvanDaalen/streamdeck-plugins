using System.Text.Json.Nodes;
using GameVolume;

namespace StanPullRequests;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        PanelArt.Log = Log.Write;
        DialSize.Logger = Log.Write;
        if (Arg("--assets") is { } dir) { Art.WriteAssets(dir); return 0; }
        if (Arg("--bold") is { } bold)
        {
            Pull P(string repo, string label, int n, string? ticket, string rest, bool teams, Review? test, Review? dev, Review all) => new(repo, label, n, rest, "", ticket, rest, teams, test, dev, all);
            var groups = new[] { new Group("APP", [P("studio/app", "APP", 412, "ABC-231", "Login", true, Review.Approved, Review.Approved, Review.Approved), P("studio/app", "APP", 409, "ABC-228", "Faster", true, Review.Approved, Review.Waiting, Review.Waiting), P("studio/app", "APP", 405, "ABC-219", "Dark", true, Review.Rejected, Review.Approved, Review.Rejected)]),
                new Group("WEB", [P("studio/website", "WEB", 88, null, "New homepage", false, null, null, Review.Waiting), P("studio/website", "WEB", 85, null, "Fix the menu on phones", false, null, null, Review.Approved)]) };
            var show = new Art.Show(true, true, false, true, true, true, true);
            void Save(string name, GameVolume.BoldModel m) { using var b = GameVolume.BoldDial.Still(null, m); b.Save(Path.Combine(bold, name + ".png")); }
            Save("first", Bold.List(groups, groups[0].Pulls[1].Key, false, show)); Save("second", Bold.List(groups, groups[1].Pulls[0].Key, false, show)); Save("clear", Bold.Message("All clear", "Nothing open", false)); Save("wrong", Bold.Message("Add a token", "in the settings", true));
            return 0;
        }
        if (Arg("--check") is { } repos) return await Check(repos, Arg("--ticket") ?? "");

        // Stream Deck starts us inside the plugin folder; anything we launch would keep it locked. Work from the user folder.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }

    /// <summary>Diagnostic without Stream Deck and without a token, for public repositories. StanPullRequests.exe --check "owner/repo | LABEL"</summary>
    private static async Task<int> Check(string repos, string ticket)
    {
        try
        {
            var config = Config.Of(new JsonObject { ["repos"] = repos.Replace(';', '\n'), ["ticket"] = ticket });
            using var github = new GitHub(null);
            foreach (var g in await github.ReadAsync(config))
                foreach (var p in g.Pulls) Console.WriteLine($"{g.Label} #{p.Number} {p.Overall} {p.Ticket} {p.Title}");
            Console.WriteLine(config.List);
            return 0;
        }
        catch (Exception e) when (e is ConfigException or GitHubException) { Console.WriteLine(e.Message); return 1; }
    }
}

internal static class Log
{
    private static readonly object Lock = new();

    public static void Write(string msg)
    {
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(Store.Dir);
                var path = Path.Combine(Store.Dir, "plugin.log");
                if (new FileInfo(path) is { Exists: true, Length: > 1_000_000 }) File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
            }
            catch { }
        }
    }
}
