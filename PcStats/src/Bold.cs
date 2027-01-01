using System.Drawing;
using System.Text.Json.Nodes;
using GameVolume;

namespace PcStats;

/// <summary>The dials in the Bold look.</summary>
internal static class Bold
{
    private static readonly Color Yellow = BoldArt.Hex("#FFD24A"), Warning = BoldArt.Hex("#FF4545"), Blue = BoldArt.Hex("#4C8DFF");

    /// <summary>A graph of the last minute, the number large.</summary>
    public static BoldModel One(Shown s, int index, int count) => new()
    {
        Kind = BoldModel.Kinds.Graph, Color = s.Color, Label = s.Stat.Name.Replace("temperature", "temp"), Unit = s.Unit == "Mb/s" ? " Mb" : s.Unit is "°" or "%" or "" ? s.Unit : " " + s.Unit,
        Word = s.Value == "–" || s.Value.Contains('.') ? s.Value : "", Value = double.TryParse(s.Value, out var v) ? v : 0, PictureKey = s.Stat.Id, Dots = (count, index),
        Points = Spread(s.History.Select(x => Math.Clamp(x / s.Stat.Top(s.History), 0, 1)).ToArray(), PcStats.History.Seconds),
    };
    /// <summary>A short history stands at the right, where now is.</summary>
    private static double[] Spread(double[] v, int n) => v.Length >= n ? v : [.. Enumerable.Repeat(-1.0, n - v.Length), .. v];

    /// <summary>Two by two: a name, a large number and a bar in the color of the stat.</summary>
    public static BoldModel Overview(IReadOnlyList<Shown> stats) => new()
    {
        Kind = BoldModel.Kinds.Free, Color = Blue, Dark = true, Key = "overview" + stats.Count,
        Draw = d =>
        {
            int n = Math.Min(4, stats.Count); bool wide = n <= 2; double b = wide ? 166 : 78;
            for (int i = 0; i < n; i++)
            {
                var s = stats[i]; bool power = s.Stat.Id == "gpuPower";
                double x = wide || i % 2 == 0 ? 17 : 105, y = (wide ? i : i / 2) == 1 ? 53 : n == 1 ? 33 : 14;
                // 320 W is what a graphics card takes at most, more or less
                double.TryParse(s.Value, out var value); double part = d.To("part" + i, power ? Math.Clamp(value / 320, 0, 1) : s.Part, 500, .004), v = Math.Round(d.To("value" + i, value, 500));
                d.A.Text(x, y + 20, 13, power ? "WATT" : s.Stat.Short, 600, 0, .75);
                d.A.Number(x + b, y + 21.5, 21, s.Value == "–" || s.Value.Contains('.') ? s.Value : $"{v}", s.Unit is "°" or "%" ? s.Unit : "", 2);
                d.A.Rect(x, y + 27, b, 5, 2.5, Color.White, .14);
                d.A.Rect(x, y + 27, Math.Max(5, b * part), 5, 2.5, d.Tone == BoldDial.Tones.None ? Color.White : power ? Yellow : s.Color);
            }
            if (!wide) d.A.Rect(99.5, 18, 1, 64, 0, Color.White, .1);
        },
    };

    /// <summary>The numbers behind a stat, for a few seconds after a click.</summary>
    public static BoldModel Details(Color color, IReadOnlyList<(string Left, string Right)> rows) => new()
    {
        Kind = BoldModel.Kinds.Free, Color = color, Dark = true, Key = "details",
        Draw = d =>
        {
            int n = Math.Min(4, rows.Count); double step = n == 4 ? 18 : 22, y = 50 - (n - 1) * step / 2 + 5;
            for (int i = 0; i < n; i++)
            {
                double w = BoldArt.Width(rows[i].Right, 14, 600);
                d.A.Text(17, y + i * step, 14, BoldArt.Fit(rows[i].Left, 14, 400, 160 - w), opacity: .8);
                d.A.Text(183, y + i * step, 14, rows[i].Right, 600, 2);
            }
        },
    };

    public static BoldModel History(string show, int minutes, Sensors s, double now)
    {
        string main = show == "net" ? "netDown" : show == "gpu" ? "gpuLoad" : "cpuLoad";
        const int n = 110; var points = Enumerable.Repeat(-1.0, n).ToArray(); var lines = s[main].Lines(minutes * 60, now, n);
        double top = show == "net" ? Math.Max(10, lines.SelectMany(l => l).Select(p => p.Value).DefaultIfEmpty().Max()) : 100;
        foreach (var l in lines)
        {
            int before = -1;
            foreach (var (x, v) in l)
            {
                int at = Math.Clamp((int)Math.Round(x * (n - 1)), 0, n - 1); double to = v / top;
                if (before >= 0) for (int i = before + 1; i < at; i++) points[i] = points[before] + (to - points[before]) * (i - before) / (at - before);
                points[at] = to; before = at;
            }
        }
        string Number(string id) => Stat.Find(id)!.Text(s[id].Now);
        var m = new BoldModel { Kind = BoldModel.Kinds.Graph, Color = BoldArt.Hex(Stat.Find(main)!.Color), Points = points, PictureKey = $"{show}{minutes}" };
        if (show == "net") { m.Two = (Number("netDown"), Number("netUp")); m.Unit = " Mb"; return m; }
        m.Label = show == "gpu" ? "GPU" : "CPU"; m.Unit = "%"; m.Value = s[main].Now; if (s[main].Now == null) m.Word = "–";
        m.Sub = s[show == "gpu" ? "gpuTemp" : "cpuTemp"].Now is { } t ? $"{t:0}°" : "";
        return m;
    }

    public static BoldModel Programs(IReadOnlyList<(string Name, string Value, double Size)> list, int at, string? note)
    {
        double most = list.Count == 0 ? 1 : Math.Max(.001, list.Max(x => x.Size));
        if (list.Count == 0) return new() { Color = Art.ProgramColor, Label = "Programs", Word = "None" };
        return new() { Kind = BoldModel.Kinds.List, Color = Art.ProgramColor, At = at, Lines = list.Select((x, i) => new BoldLine(x.Name, i == at && note != null ? note : x.Value, Part: x.Size / most)).ToList() };
    }
    public static BoldModel Ask(string name, bool background) => new()
    {
        Kind = BoldModel.Kinds.Free, Color = Warning, Key = "ask",
        Draw = d =>
        {
            d.A.Fitted(100, 31, 17, $"Close {name}?", 168, 1, 1);
            d.A.Text(100, 46, 11.5, background ? "It has no window open" : "Press to close, turn to keep", side: 1, opacity: .8);
            d.A.Rect(15, 53, 82, 29, 7, Color.White, .16); d.A.Text(56, 73, 15, "Keep", 600, 1);
            d.A.Rect(103, 53, 82, 29, 7, Color.White); d.A.Text(144, 73, 15, "Close", 600, 1, 1, BoldDial.Night);
        },
    };
}
