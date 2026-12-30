using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// What you chose to read on the keys of a Series Picture: "info" for series and films, "infoVideo" for YouTube. Each is a list of
/// places in the block ("column,row") with a large line, a small line and where on the key they stand. The fields are those of
/// FIELDS in series.html.
/// </summary>
internal static class PictureInfo
{
    public sealed record Spot(string Big, string Small, string At, string Side = "auto")
    {
        /// <summary>The picture of the channel takes most of the key, so its line is always below it.</summary>
        public bool Channel => Big == "channelpicture";
        public string Place => Channel ? "bottom" : At;
    }

    /// <summary>Along which edge the lines of a key stand, and how far from its left and right side text stays.</summary>
    public readonly record struct Edges(string Side, float Left, float Right);

    /// <summary>By itself the words stand along the outside of the picture, and in the middle on the keys between. A rim takes room there.</summary>
    public static Edges EdgesOf(string side, int column, int size, bool rim)
    {
        bool first = column == 0, last = column == size - 1;
        if (side is not ("left" or "center" or "right")) side = first == last ? "center" : first ? "left" : "right";
        float outside = rim ? 21 : 12;
        return new(side, first ? outside : 10, last ? outside : 10);
    }

    /// <summary>What the lines of one key say. <paramref name="Under"/>: a key in its row has a small line, so all large ones stand above that.</summary>
    public sealed record Text(string Big, string Small, string At, bool Under, byte[]? Channel, bool Paused);

    /// <summary>Null: never chosen, so what it shows by itself.</summary>
    public static Dictionary<(int Column, int Row), Spot>? Of(JsonObject settings, bool video)
    {
        if (settings[video ? "infoVideo" : "info"] is not JsonObject map) return null;
        var spots = new Dictionary<(int, int), Spot>();
        foreach (var (key, value) in map)
        {
            if (value is not JsonObject o || key.Split(',') is not [var c, var r] || !int.TryParse(c, out var column) || !int.TryParse(r, out var row)) continue;
            string Str(string name, string none) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : none;
            var spot = new Spot(Str("big", "none"), Str("small", "none"), Str("at", "bottom") is "top" or "middle" ? Str("at", "bottom") : "bottom", Str("side", "auto"));
            if (spot.Big != "none" || spot.Small != "none") spots[(column, row)] = spot;
        }
        return spots;
    }

    /// <summary>What is on a key. Null: only the picture.</summary>
    public static Spot? On(Dictionary<(int Column, int Row), Spot>? spots, int column, int row) => spots?.GetValueOrDefault((column, row));

    public static bool SmallInRow(Dictionary<(int Column, int Row), Spot> spots, int row, string place) =>
        spots.Any(s => s.Key.Row == row && s.Value.Place == place && s.Value.Small != "none");

    /// <summary>What a field says now; empty when that is not known.</summary>
    public static string Say(string field, BlockArt.Scene s, StreamingService? service, double length, VideoFacts.Facts? f)
    {
        int at = s.Episode.IndexOf("  ", StringComparison.Ordinal);
        bool coded = System.Text.RegularExpressions.Regex.IsMatch(s.Episode, @"^(S\d+ )?E\d+($|  )");
        return field switch
        {
            "series" => s.Name,
            "title" => Clean(s.Name),
            "episode" => !coded ? s.Episode : at > 0 ? s.Episode[(at + 2)..].Trim() : "",
            "code" => !coded ? "" : at > 0 ? s.Episode[..at] : s.Episode,
            "channel" => s.Episode,
            "service" => service?.Name ?? "",
            "left" => s.Left,
            "ends" => s.Ends,
            "progress" => s.Done is { } d ? $"{(int)Math.Clamp(Math.Floor(d * 100), 0, 100)}%" : "",
            "length" => length > 1 ? Length(length) : "",
            "followers" => f is { Followers.Length: > 0 } ? f.Followers + " subs" : "",
            "views" => f is { Views.Length: > 0 } ? f.Views + (f.Live ? " watching" : " views") : "",
            "likes" => f is { Likes.Length: > 0 } ? f.Likes + " likes" : "",
            "age" => f == null ? "" : f.Live ? "Live" : f.Age() is { Length: > 0 } age ? age == "Today" ? age : age + " ago" : "",
            "date" => f?.Out is { } day ? day.ToLocalTime().ToString("MMM\u00a0d, yyyy", CultureInfo.InvariantCulture) : "",
            _ => "",
        };
    }

    /// <summary>A video's title without what is only about the video: "(Official 4K Video)", "[HD]".</summary>
    private static string Clean(string title)
    {
        var bare = System.Text.RegularExpressions.Regex.Replace(title, @"\s*[\(\[][^\)\]]*\b(official|4k|8k|hd|uhd|hq|lyrics?|visuali[sz]er|music video|video ?clip)\b[^\)\]]*[\)\]]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        return bare.Length > 0 ? bare : title;
    }

    private static string Length(double seconds)
    {
        int minutes = Math.Max(1, (int)Math.Round(seconds / 60));
        return minutes < 60 ? $"{minutes}\u00a0min" : minutes % 60 == 0 ? $"{minutes / 60}\u00a0h" : $"{minutes / 60}\u00a0h {minutes % 60}\u00a0min";
    }
}

internal static partial class BlockArt
{
    /// <summary>The text of one key; Piece gives it its shadow. <paramref name="done"/>: achievements, a trophy before the large line and a bar below it, from 0 to 1.</summary>
    public static Bitmap Info(PictureInfo.Text t, PictureInfo.Edges edges, double? done = null)
    {
        // In the middle of the key it keeps the same distance on both sides.
        float room = edges.Side == "center" ? Side - 2 * Math.Max(edges.Left, edges.Right) : Side - edges.Left - edges.Right;
        // Where something this wide starts.
        float X(float wide) => edges.Side switch { "left" => edges.Left, "right" => Side - edges.Right - wide, _ => (Side - wide) / 2 };
        var b = new Bitmap(Side, Side, PixelFormat.Format32bppArgb);
        using var g = Start(b);
        static bool IsCut(string[] rows) => string.Concat(rows).EndsWith('\u2026');
        if (done is { } part)
        {
            const float cup = 25, space = 7;
            var count = Fit(g, t.Big, true, 31, 15, 1, room - cup - space);
            using var font = FontOf(true, count.Size);
            float wide = cup + space + Width(g, count.Rows[0], font), left = X(wide), line0 = t.At switch { "top" => 46, "middle" => 76, _ => 95 };
            Trophy(g, left, line0 - count.Size * .36f - cup / 2, cup);
            Write(g, count.Rows[0], font, Color.White, left + cup + space, line0);
            Bar(g, left, line0 + 14, wide, 7, part, Color.FromArgb(110, Color.White), Color.White);
            return b;
        }
        if (t.Big.Contains('\t'))
        {
            // Numbers below each other, the first one large, each with its unit behind it.
            var pairs = t.Big.Split('\n').Select(r => r.Split('\t')).ToList();
            float at = t.At switch { "top" => 46, "middle" => 70, _ => 119 - 28 * (pairs.Count - 1) };
            for (int i = 0; i < pairs.Count; i++)
            {
                using Font number = FontOf(true, i == 0 ? 34 : 22), unit = FontOf(true, i == 0 ? 17 : 15);
                float gap = 5, tail = Width(g, pairs[i][1], unit), start = X(Width(g, pairs[i][0], number) + gap + tail), line0 = at + i * 28;
                Write(g, pairs[i][0], number, Color.White, start, line0);
                Write(g, pairs[i][1], unit, Color.White, start + Width(g, pairs[i][0], number) + gap, line0);
            }
            return b;
        }
        // A small line that is too long for one row takes two.
        var small = Fit(g, t.Small, true, 18, 14, 1, room);
        if (IsCut(small.Rows)) small = Fit(g, t.Small, true, 15, 12, 2, room);
        float lower = Math.Max(0, small.Rows.Length - 1) * small.Size * 1.18f;
        // Two rows as soon as that makes a longer text clearly larger.
        var big = Fit(g, t.Big, true, 36, 15, 1, room);
        for (int rows = 2; rows <= (lower > 0 ? 2 : t.Small.Length > 0 ? 3 : 4); rows++)
            if (Fit(g, t.Big, true, rows == 2 ? 28 : 22, 13, rows, room) is var more && (more.Size > big.Size + 2 || IsCut(big.Rows))) big = more;
        float line = big.Size * 1.14f, extra = Math.Max(0, big.Rows.Length - 1) * line;
        // The same baselines on every key of a row; only more rows push the other line away.
        float below, above;
        switch (t.At)
        {
            case "top": above = 46 + extra; below = above + 24; break;
            case "middle": above = (t.Under ? 76 : 84) + extra / 2; below = above + 24; break;
            default: below = 119; above = t.Under ? 95 - lower : 114; break;
        }
        bool words = t.Big.Length > 0 || t.Small.Length > 0 || t.Channel != null;
        void Lines((string[] Rows, float Size) text, bool bold, Color color, float baseline, float step)
        {
            if (text.Rows.Length == 0) return;
            using var font = FontOf(bold, text.Size);
            for (int i = 0; i < text.Rows.Length; i++) Write(g, text.Rows[i], font, color, X(Width(g, text.Rows[i], font)), baseline + i * step);
        }
        if (t.Channel != null)
        {
            float round = t.Under ? 72 : 88;
            Circle(g, t.Channel, X(round), t.Under ? 22 : 28, round);
        }
        else Lines(big, true, Color.White, above - extra, line);
        Lines(small, true, Color.White, t.At == "bottom" ? below - lower : below, small.Size * 1.18f);


        // Paused: a small sign in what is left of the key, as the large one would stand on the text.
        if (!t.Paused || t.Channel != null) return b;
        float head = above - extra - big.Size * .75f - 4;
        var (from, to) = t.At == "top" ? ((t.Small.Length > 0 ? below + lower : above) + 10, Side - 14f) : (14f, head);
        if (!words) (from, to) = (22, Side - 22);
        float size = Math.Min(words ? 44 : 100, to - from), y = (from + to) / 2, middle = words ? X(size) + size / 2 : Side / 2f;
        if (size < 26) return b;
        using (var disc = new SolidBrush(Color.FromArgb(130, Color.Black))) g.FillEllipse(disc, middle - size / 2, y - size / 2, size, size);
        Triangle(g, Color.White, middle - size * .14f, y, size * .4f, size * .48f);
        return b;
    }

    /// <summary>A white cup with two ears on a foot, drawn in a box of 24.</summary>
    private static void Trophy(Graphics g, float x, float y, float size)
    {
        var before = g.Transform;
        g.TranslateTransform(x, y);
        g.ScaleTransform(size / 24, size / 24);
        using var pen = new Pen(Color.White, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, 2.5f, 3.5f, 9, 8, 90, 180);
        g.DrawArc(pen, 12.5f, 3.5f, 9, 8, 270, 180);
        using var cup = new GraphicsPath();
        cup.AddLine(6, 1.5f, 18, 1.5f);
        cup.AddBezier(18, 1.5f, 18.5f, 9, 17, 14.5f, 12, 14.5f);
        cup.AddBezier(12, 14.5f, 7, 14.5f, 5.5f, 9, 6, 1.5f);
        g.FillPath(Brushes.White, cup);
        g.FillRectangle(Brushes.White, 10.8f, 13.5f, 2.4f, 6);
        using var foot = PanelArt.Rounded(new RectangleF(6.5f, 19, 11, 3), 1.4f);
        g.FillPath(Brushes.White, foot);
        g.Transform = before;
    }

    /// <summary>A picture in a circle.</summary>
    private static void Circle(Graphics g, byte[] bytes, float x, float y, float round)
    {
        using var picture = new Bitmap(new MemoryStream(bytes));
        using var circle = new Bitmap((int)round * 2, (int)round * 2, PixelFormat.Format32bppArgb);
        using (var c = Start(circle)) Draw(c, picture, new Rectangle(0, 0, circle.Width, circle.Height), new RectangleF(0, 0, picture.Width, picture.Height));
        using var fill = new TextureBrush(circle) { WrapMode = WrapMode.Clamp };
        fill.TranslateTransform(x, y);
        fill.ScaleTransform(.5f, .5f);
        g.FillEllipse(fill, x, y, round, round);
    }
}
