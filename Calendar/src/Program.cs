using System.Globalization;
using GameVolume;

namespace StanCalendar;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        PanelArt.Log = Log.Write;
        DialSize.Logger = Log.Write;
        if (Arg("--assets") is { } dir) { Art.WriteAssets(dir); return 0; }
        if (Arg("--test") is { } test) return Test.Run(test, Arg("--ics")!, Arg("--at")!, Arg("--orange"), Arg("--red"));

        // Stream Deck starts us inside the plugin folder; anything we launch would keep it locked. Work from the user folder.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }
}

/// <summary>Diagnostic without Stream Deck: what is in a calendar file, and how every style looks at the given moments.
/// StanCalendar.exe --test folder --ics file.ics --at "2027-01-04 09:10,2027-01-04 15:03"</summary>
internal static class Test
{
    public static int Run(string dir, string file, string at, string? orange, string? red)
    {
        int o = int.Parse(orange ?? "15"), r = int.Parse(red ?? "5");
        Directory.CreateDirectory(dir);
        var moments = at.Split(',').Select(t => DateTime.SpecifyKind(DateTime.Parse(t, CultureInfo.InvariantCulture), DateTimeKind.Local).ToUniversalTime()).ToList();
        var text = File.ReadAllText(file);
        Console.WriteLine("name: " + Feed.Name(text));
        var items = Feed.Read("a", text, moments[0], Console.WriteLine).OrderBy(i => i.Start).ToList();
        foreach (var i in items) Console.WriteLine($"{i.Start.ToLocalTime():ddd yyyy-MM-dd HH:mm}-{i.End.ToLocalTime():HH:mm} {(i.AllDay ? "allday " : "")}{(i.Free ? "free " : "")}{i.Title}{(i.Call != null ? " -> " + i.Call : "")}");
        void Save(string name, string url) => File.WriteAllBytes(Path.Combine(dir, name + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        for (int n = 0; n < moments.Count; n++)
        {
            var now = moments[n];
            var queue = Agenda.Queue(items.Where(i => !i.AllDay), now, o, r);
            Console.WriteLine($"\n{now.ToLocalTime():ddd HH:mm}: " + string.Join(" > ", queue.Take(4).Select(i => i.Title)));
            if (queue.Count > 0)
            {
                var v = Agenda.Look(queue[0], queue, now, o, r, "#5B8DEF");
                Console.WriteLine($"  {v.Phase} | {v.Sub} | {v.Big} | {v.Color} | +{v.More}");
                foreach (var style in new[] { "countdown", "ring", "card" }) Save($"{n:00}-{style}", Art.Key(style, v, n % 2 == 0 ? null : "#B07BE8", false));
                Save($"{n:00}-dial", Art.Dial(v, n % 2 == 0 ? null : "#B07BE8", false, false));
            }
            var (day, rest) = Agenda.Rest(items, now);
            Console.WriteLine($"  rest: {day} " + string.Join(", ", rest.Select(i => Agenda.Clock(i.Start) + " " + i.Title)));
            int size = day == null ? 4 : 3, per = rest.Count > size ? size - 1 : size;
            var rows = rest.Take(per).Select(i => new Row(i.AllDay ? "" : Agenda.Clock(i.Start), i.Title, "#5B8DEF")).ToList();
            Save($"{n:00}-list", Art.KeyList(day, rows, rest.Count - rows.Count));
            Save($"{n:00}-diallist", Art.DialList(day, rows, rest.Count - rows.Count, false));
        }
        Save("message", Art.KeyMessage("Add calendar", "in the settings"));
        Save("dialmessage", Art.DialMessage("Add calendar", "in the settings", false));
        return 0;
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
