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
        if (Arg("--bold") is { } bold) { Test.BoldDials(bold); return 0; }
        if (Arg("--looks") is { } looks) { Test.Looks(looks); return 0; }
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
    /// <summary>The dial in the Bold look, with made-up appointments. StanCalendar.exe --bold folder</summary>
    public static void BoldDials(string dir)
    {
        var now = DateTime.UtcNow;
        Item At(string title, int start, int length, bool call = false) => new("a", title, now.AddMinutes(start), now.AddMinutes(start + length), false, false, call ? "x" : null);
        var moments = new[] { At("Dinner with Robin", 300, 90), At("Team meeting", 12, 60, true), At("Project review with everyone", -8, 60, true), At("Dentist", 1900, 30) };
        void Save(string name, GameVolume.BoldModel m) { using var b = GameVolume.BoldDial.Still(null, m); b.Save(Path.Combine(dir, name + ".png")); }
        for (int i = 0; i < moments.Length; i++) Save("next" + i, Bold.Next(Agenda.Look(moments[i], moments.ToList(), now, 15, 5, "#5B8DEF"), i, i == 0 ? "#B07BE8" : null, i == 3));
        Save("list", Bold.List("Today", [new("14:00", "Project review", "#B07BE8"), new("16:00", "Dentist", "#5B8DEF"), new("19:30", "Dinner", "#5B8DEF")], 2, 0));
        Save("empty", Bold.Message("Nothing planned", "", DateTime.Now));
    }

    /// <summary>Every look, style and state of the key on one picture, with made-up appointments. StanCalendar.exe --looks file.png</summary>
    public static void Looks(string file)
    {
        // The next ones, one to four, beside the sheet.
        var next = new List<(string, string, string, string)> { ("", "19:30", "Training", "#7fe0a3"), ("Thu", "08:15", "Dentist appointment in town", "#5B8DEF"), ("Thu", "11:00", "Lunch with Kim", "#ffb84d"), ("Fri", "09:00", "Stand-up", "#5B8DEF") };
        void Save(int n, string u) => File.WriteAllBytes(Path.ChangeExtension(file, $"agenda{n}.png"), Convert.FromBase64String(u[(u.IndexOf(',') + 1)..]));
        for (int n = 1; n <= 4; n++) Save(n, Art.KeyAgenda(next.Take(n).ToList(), "Today", "#7fe0a3", false, false, Look.Of("border", null)));
        Save(5, Art.KeyAgenda(next.Skip(1).Take(1).ToList(), "12 min", Agenda.Orange, true, false, Look.Of("border", null)));
        var now = DateTime.SpecifyKind(new DateTime(2027, 1, 4, 13, 35, 0), DateTimeKind.Local).ToUniversalTime();
        Item At(string title, int start, int length, bool call = false) => new("a", title, now.AddMinutes(start), now.AddMinutes(start + length), false, false, call ? "x" : null);
        var moments = new[] { At("Dentist", 145, 30), At("Project review", 25, 60, true), At("Project review", 12, 60, true), At("Haircut", 3, 30), At("Team call", 0, 30, true), At("Team call", -15, 60, true), At("Dinner", 60 * 24, 90) };
        var looks = new (string Name, Look Look)[] { ("no look (1.0.0)", Look.Plain), ("border", Look.Of("border", null)), ("icon", Look.Of("icon", null)), ("color #2b4a7a", Look.Of("color", null)), ("color #f2d15c", Look.Of("color", "#f2d15c")), ("color #ff4545", Look.Of("color", "#ff4545")) };
        var rows = new[] { new Row("14:00", "Project review", "#B07BE8"), new Row("16:00", "Dentist", "#5B8DEF"), new Row("19:30", "Dinner", "#5B8DEF") };
        looks = looks.Skip(1).Append(("plain", Look.Plain)).Select(l => ("calendar, " + l.Item1, l.Item2)).Concat(looks).ToArray();
        int own = looks.Length - 6;
        const int cell = 152, left = 170, head = 26;
        int columns = moments.Length + 5;
        using var sheet = new System.Drawing.Bitmap(left + columns * cell, looks.Length * (cell + head));
        using var g = System.Drawing.Graphics.FromImage(sheet);
        g.Clear(System.Drawing.Color.Black);
        using var font = new System.Drawing.Font("Segoe UI", 13, System.Drawing.GraphicsUnit.Pixel);
        for (int y = 0; y < looks.Length; y++)
        {
            var look = looks[y].Look;
            g.DrawString(looks[y].Name, font, System.Drawing.Brushes.White, 6, y * (cell + head) + 80);
            View V(Item i) => Agenda.Look(i, new[] { i }, now, 15, 5, "#5B8DEF");
            var pictures = moments.Select((m, x) => Art.Key("countdown", V(m), x % 2 == 0 ? null : "#B07BE8", false, look))
                .Append(Art.Key("ring", V(moments[3]), null, false, look)).Append(Art.Key("card", V(moments[2]), "#B07BE8", true, look))
                .Append(Art.KeyList(null, rows, 5, look)).Append(Art.KeyMessage("Add calendar", "in the settings", look)).ToList();
            if (y < own)
                pictures = moments.Select(m => Art.KeyCalendar(V(m), false, look))
                    .Append(Art.KeyCalendar(V(At("Workshop", -30, 200)), false, look)).Append(Art.KeyCalendar(V(moments[1]), true, look))
                    .Append(Art.KeyList(null, rows, 5, look, true)).Append(Art.KeyCalendarMessage("Free", look)).Append(Art.KeyCalendarMessage("No connection", look)).ToList();
            for (int x = 0; x < pictures.Count; x++)
            {
                using var ms = new MemoryStream(Convert.FromBase64String(pictures[x][(pictures[x].IndexOf(',') + 1)..]));
                using var picture = System.Drawing.Image.FromStream(ms);
                g.DrawImage(picture, left + x * cell, y * (cell + head) + head, 144, 144);
            }
        }
        sheet.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }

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
                foreach (var style in new[] { "countdown", "ring", "card" }) Save($"{n:00}-{style}", Art.Key(style, v, n % 2 == 0 ? null : "#B07BE8", false, Look.Plain));
                Save($"{n:00}-dial", Art.Dial(v, n % 2 == 0 ? null : "#B07BE8", false, false));
            }
            var (day, rest) = Agenda.Rest(items, now);
            Console.WriteLine($"  rest: {day} " + string.Join(", ", rest.Select(i => Agenda.Clock(i.Start) + " " + i.Title)));
            int size = day == null ? 4 : 3, per = rest.Count > size ? size - 1 : size;
            var rows = rest.Take(per).Select(i => new Row(i.AllDay ? "" : Agenda.Clock(i.Start), i.Title, "#5B8DEF")).ToList();
            Save($"{n:00}-list", Art.KeyList(day, rows, rest.Count - rows.Count, Look.Plain));
            Save($"{n:00}-diallist", Art.DialList(day, rows, rest.Count - rows.Count, false));
        }
        Save("message", Art.KeyMessage("Add calendar", "in the settings", Look.Plain));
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
