using System.Drawing;
using GameVolume;

namespace StanCalendar;

/// <summary>The dial in the Bold look: a leaf of a calendar, the next appointment, and the box fills up towards its start.</summary>
internal static class Bold
{
    private static readonly System.Globalization.CultureInfo En = System.Globalization.CultureInfo.InvariantCulture;

    private static Action<BoldDial, double, double, double, double> Leaf(DateTime day, Color k) => (d, x, y, s, r) =>
    {
        d.A.Rect(x, y, s, s, r, BoldArt.Hex("#F4F5F8"));
        d.A.Inside(x, y, s, 18, () => d.A.Rect(x, y, s, 30, r, d.To("leaf", d.Tone == BoldDial.Tones.None ? BoldArt.Hex("#8B8F99") : k)));
        d.A.Text(x + s / 2, y + 13.5, 11.5, day.ToString("MMM", En).ToUpperInvariant(), 600, 1);
        d.Swap("day", day.ToString("yyyyMMdd"), () => d.A.Text(x + s / 2, y + 50, 33, day.Day.ToString(), 600, 1, 1, BoldArt.Hex("#1A1C22")), up: true, w: 8);
        d.Edge(x, y, s, r, k);
    };

    public static BoldModel Next(View v, int place, string? calendar, bool stale)
    {
        var k = BoldArt.Hex(v.Color); var item = v.Item;
        string big = v.Phase switch { Phase.Soon => $"in {v.Minutes} min", Phase.Running => v.Minutes > 99 ? "until " + Agenda.Clock(item.End) : v.Minutes + " min left", _ => v.Big };
        string time = stale ? "Offline" : item.AllDay ? "All day" : $"{Agenda.Clock(item.Start)}–{Agenda.Clock(item.End)}";
        string line = v.Phase == Phase.Later && v.Sub != "" && v.Sub != big ? v.Sub : time;
        if (v.More > 0) line += "  +" + v.More;
        return new()
        {
            Kind = BoldModel.Kinds.Free, Color = k, Key = "next", Fill = v.Phase == Phase.Now ? 1 : v.Phase is Phase.Soon or Phase.Running ? 1 - v.Part : null,
            Draw = d =>
            {
                Leaf(item.Start.ToLocalTime(), k)(d, 16, 18, 64, 8);
                d.Swap("item", item.Title + item.Start, () =>
                {
                    double x = 90; if (calendar != null) { d.A.Circle(94, 27, 3.5, BoldArt.Hex(calendar)); x = 101; }
                    d.A.Fitted(x, 32, 15, item.Title, 184 - x);
                    d.Swap("when", big, () => d.A.Fitted(90, 58, 24, big, 94), up: true, w: 8);
                    d.A.Text(90, 81, 12.5, BoldArt.Fit(line, 12.5, 400, item.Call != null ? 74 : 94), opacity: .85, color: stale ? BoldArt.Hex("#FFC23C") : null);
                    if (item.Call != null) d.A.Icon(Glyph.Camera, 168, 68, 16);
                }, number: place, w: 22);
            },
        };
    }

    public static BoldModel List(string? day, IReadOnlyList<Row> rows, int more, int page) => rows.Count == 0 ? Message("Nothing planned", "", DateTime.Now) : new()
    {
        Kind = BoldModel.Kinds.Free, Color = BoldArt.Hex("#5B8DEF"), Dark = true, Key = "list",
        Draw = d => d.Swap("page", page + (day ?? ""), () =>
        {
            double y = 29; if (day != null) { d.A.Text(16, y, 13, day, 600, opacity: .75); y += 18.5; }
            foreach (var r in rows)
            {
                d.A.Circle(20, y - 4.5, 3.5, BoldArt.Hex(r.Color)); double x = 29;
                if (r.Time != "") { d.A.Text(x, y, 13, r.Time, 600); x += 40; }
                d.A.Text(x, y, 13, BoldArt.Fit(r.Title, 13, 400, (more > 0 && r == rows[^1] ? 160 : 184) - x), opacity: .85); y += 18.5;
            }
            if (more > 0) d.A.Text(184, y - 18.5, 13, "+" + more, 600, 2);
        }, up: true, w: 20, number: page),
    };

    public static BoldModel Message(string first, string second, DateTime today) => new()
    {
        Kind = BoldModel.Kinds.Media, Color = BoldArt.Hex("#5B8DEF"), Title = first, Below = second, PictureKey = first, OwnPicture = true, Picture = Leaf(today, BoldArt.Hex("#5B8DEF")),
    };
}
