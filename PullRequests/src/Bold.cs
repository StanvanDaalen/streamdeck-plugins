using System.Drawing;
using GameVolume;

namespace StanPullRequests;

/// <summary>The dial in the Bold look: the names stay on top, the band moves along, and each team has its own column.</summary>
internal static class Bold
{
    private static readonly Glyph Request = new((Glyph.Ring(6, 5, 2.9f), 2.1f, null), (Glyph.Ring(6, 19, 2.9f), 2.1f, null), ("M6 8V16M18 15V9a3.5 3.5 0 0 0-3.5-3.5H12M15 2.300 11.800 5.500 15 8.700", 2.1f, null), (Glyph.Ring(18, 18.5f, 3.4f), 0, null));

    private static void Mark(BoldArt a, Review r, double x, double y)
    {
        a.Circle(x, y, 5.8, BoldArt.Hex(r switch { Review.Approved => "#2EA043", Review.Rejected => "#DA3633", _ => "#646B75" }));
        a.At(x, y, 5.8 / 6, () =>
        {
            if (r == Review.Approved) a.Path("M-2.9 .2L-.8 2.4L3 -2.2", Color.White, 1.7f);
            else if (r == Review.Rejected) a.Path("M-2.3 -2.3L2.3 2.3M2.3 -2.3L-2.3 2.3", Color.White, 1.7f);
            else foreach (int i in new[] { -3, 0, 3 }) a.Circle(i, 0, 1, Color.White);
        });
    }

    public static BoldModel Message(string first, string second, bool wrong) => new()
    {
        Kind = BoldModel.Kinds.Media, Color = wrong ? BoldArt.Hex(Art.Amber) : BoldDial.Grey, Off = !wrong, Title = first, Below = second, PictureKey = first, Picture = BoldDial.Tile(Request, wrong ? BoldArt.Hex(Art.Amber) : BoldDial.Grey),
    };

    public static BoldModel List(IReadOnlyList<Group> groups, string chosen, bool stale, Art.Show show) => new()
    {
        Kind = BoldModel.Kinds.Free, Color = BoldArt.Hex(Art.Green), Dark = true, Key = "list",
        Draw = d =>
        {
            var a = d.A; var all = groups.SelectMany(x => x.Pulls).ToList(); int at = Math.Max(0, all.FindIndex(p => p.Key == chosen)); var mine = all[at];
            var lines = new List<(Pull? Pull, Group Group)>();
            foreach (var x in groups.Where(x => x.Pulls.Count > 0)) { if (lines.Count > 0) lines.Add((null, x)); lines.AddRange(x.Pulls.Select(p => ((Pull?)p, x))); }
            int line = lines.FindIndex(l => l.Pull == mine); var group = lines[line].Group; bool teams = show.Reviews && mine.Teams;
            const double high = 14.6, top = 30.4; const int rows = 4;
            double z = d.To("at", line), f = d.To("from", Math.Clamp(line - 1, 0, Math.Max(0, lines.Count - rows)));
            d.Swap("group", group.Label, () =>
            {
                a.Text(16, 22.5, 12.5, BoldArt.Fit(group.Label, 12.5, 700, 70), 700);
                double x = 23 + BoldArt.Width(BoldArt.Fit(group.Label, 12.5, 700, 70), 12.5, 700), room = (teams ? 134 : 146) - x; var repo = group.Pulls[0].Repo; var own = repo[(repo.IndexOf('/') + 1)..];
                if (!show.Repository || own.Equals(group.Label, StringComparison.OrdinalIgnoreCase)) repo = show.Owner ? repo.Split('/')[0] : ""; else if (!show.Owner || BoldArt.Width(repo, 12) > room) repo = own;
                if (repo != "" && room > 20) a.Text(x, 22.5, 12, BoldArt.Fit(repo, 12, 400, room), opacity: .7);
            }, up: true, w: 8);
            if (stale) a.Text(184, 22.5, 11, "Offline", 600, 2, 1, BoldArt.Hex("#FFC23C"));
            else if (teams) { a.Text(150, 22.5, 11, "Test", side: 1, opacity: .7); a.Text(176, 22.5, 11, "Dev", side: 1, opacity: .7); }
            else if (show.Count) a.Text(184, 22.5, 11, $"{at + 1} / {all.Count}", side: 2, opacity: .7);
            // A thin line keeps the head apart from the list.
            a.Rect(16, 26.6, 168, 1.3, .65, Color.White, .45);
            a.Inside(9, 30, 182, 59, () =>
            {
                a.Rect(11, top + (z - f) * high + .4, 178, high - .8, 5, Color.White, .17);
                for (int i = (int)f; i < Math.Min(lines.Count, (int)Math.Ceiling(f) + rows); i++)
                {
                    var (p, g) = lines[i]; double y = top + (i - f) * high, m = y + high / 2, b = m + 4.3; bool on = i == line;
                    if (p == null) { a.Text(16, b, 11.5, BoldArt.Fit(g.Label, 11.5, 700, 70), 700, opacity: .75); var at2 = 22 + BoldArt.Width(BoldArt.Fit(g.Label, 11.5, 700, 70), 11.5, 700); if (show.Repository || show.Owner) a.Text(at2, b, 11.5, BoldArt.Fit(g.Pulls[0].Repo, 11.5, 400, 184 - at2), opacity: .6); continue; }
                    double right = 184;
                    if (show.Reviews)
                    {
                        if (!p.Teams) { Mark(a, p.Overall, 176, m); right = 166; }
                        else { if (p.Test is { } test) { Mark(a, test, 150, m); right = 140; } else right = 166; if (p.Dev is { } dev) Mark(a, dev, 176, m); }
                    }
                    double x = 16; bool titles = show.Title || show.Ticket && g.Pulls.All(o => o.Ticket == null);
                    if (show.Number || !titles && !(show.Ticket && p.Ticket != null)) { a.Text(x, b, 12.5, "#" + p.Number, 700); x += Math.Max(32, BoldArt.Width("#" + p.Number, 12.5, 700) + 6); }
                    var rest = string.Join("  ", new[] { show.Ticket ? p.Ticket : null, titles ? p.Rest : null }.Where(t => !string.IsNullOrEmpty(t)));
                    if (rest != "" && right - x > 18) a.Text(x, b, 12.5, BoldArt.Fit(rest, 12.5, on ? 600 : 400, right - x), on ? 600 : 400, 0, on ? 1 : .8);
                }
            });
        },
    };
}
