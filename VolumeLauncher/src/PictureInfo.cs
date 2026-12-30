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

    /// <summary>What is on a key; without words of its own it still takes part in the shadow at the top or the bottom of its row. Null: only the picture.</summary>
    public static Spot? On(Dictionary<(int Column, int Row), Spot>? spots, int column, int row)
    {
        if (spots == null) return null;
        if (spots.GetValueOrDefault((column, row)) is { } own) return own;
        var places = spots.Where(s => s.Key.Row == row && s.Value.Place != "middle").Select(s => s.Value.Place).ToList();
        return places.Count == 0 ? null : new Spot("none", "none", places.Contains("bottom") ? "bottom" : "top");
    }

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
    /// <summary>The text of one key on a soft shadow that is darkest where the text is. At the top and the bottom that
    /// shadow is there without text too. <paramref name="logo"/>: the service, on the first key when it has no text.</summary>
    public static Bitmap Info(PictureInfo.Text t, PictureInfo.Edges edges, string? logo = null)
    {
        // In the middle of the key it keeps the same distance on both sides.
        float room = edges.Side == "center" ? Side - 2 * Math.Max(edges.Left, edges.Right) : Side - edges.Left - edges.Right;
        // Where something this wide starts.
        float X(float wide) => edges.Side switch { "left" => edges.Left, "right" => Side - edges.Right - wide, _ => (Side - wide) / 2 };
        var b = new Bitmap(Side, Side, PixelFormat.Format32bppArgb);
        using var g = Start(b);
        static bool IsCut(string[] rows) => string.Concat(rows).EndsWith('\u2026');
        // A small line that is too long for one row takes two.
        var small = Fit(g, t.Small, false, 18, 14, 1, room);
        if (IsCut(small.Rows)) small = Fit(g, t.Small, false, 15, 12, 2, room);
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
        float first = above - extra - big.Size * .78f, last = t.Small.Length > 0 ? below + 4 : above + 5;
        // At the top and the bottom the same shadow on every key of the row.
        if (t.At != "middle")
            using (var dusk = new LinearGradientBrush(new RectangleF(0, -1, Side, Side + 2), Color.Transparent, Color.Black, 90f))
            {
                static Color Dark(int alpha) => Color.FromArgb(alpha, Color.Black);
                dusk.InterpolationColors = t.At == "top" ? new ColorBlend { Colors = [Dark(205), Dark(160), Dark(0), Dark(0)], Positions = [0, .42f, .8f, 1] }
                    : new ColorBlend { Colors = [Dark(0), Dark(0), Dark(160), Dark(215)], Positions = [0, .2f, .58f, 1] };
                g.FillRectangle(dusk, 0, 0, Side, Side);
            }
        // In the middle, and for text that goes further than that shadow: only right behind the words.
        if (t.Channel == null && words && (t.At == "middle" || t.At == "top" && last > 76 || t.At == "bottom" && first < 58))
        {
            float wide = 0;
            foreach (var (lines, high, bold) in new[] { (big.Rows, big.Size, true), (small.Rows, small.Size, false) })
                if (lines.Length > 0) using (var font = FontOf(bold, high)) wide = Math.Max(wide, lines.Max(r => Width(g, r, font)));
            float y0 = t.Big.Length > 0 ? first : below - 16;
            Behind(g, X(wide) + wide / 2, (y0 + last) / 2, wide, last - y0, t.At == "middle" ? 185 : 120);
        }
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
        Lines(small, false, Soft, t.At == "bottom" ? below - lower : below, small.Size * 1.18f);

        if (logo != null) Logo(g, logo, 24, 24, 60);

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

    /// <summary>A soft oval behind words, gone before the edge of the key.</summary>
    private static void Behind(Graphics g, float x, float y, float width, float height, int alpha)
    {
        float w = Math.Min(Math.Min(x, Side - x) - 1, width / 2 + 34), h = Math.Min(Math.Min(y, Side - y) - 1, height / 2 + 32);
        using var oval = new GraphicsPath();
        oval.AddEllipse(x - w, y - h, w * 2, h * 2);
        using var soft = new PathGradientBrush(oval) { CenterPoint = new PointF(x, y) };
        // From the edge to the middle.
        soft.InterpolationColors = new ColorBlend { Colors = [Color.FromArgb(0, Color.Black), Color.FromArgb(alpha / 10, Color.Black), Color.FromArgb(alpha / 2, Color.Black), Color.FromArgb(alpha * 9 / 10, Color.Black), Color.FromArgb(alpha, Color.Black)], Positions = [0, .15f, .4f, .65f, 1] };
        g.FillPath(soft, oval);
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
