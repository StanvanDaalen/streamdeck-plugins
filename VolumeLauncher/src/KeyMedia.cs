using System.Drawing;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// The App Key while its app plays something, built like the dial's Picture style: the picture across the key,
/// the title with the series or artist below it in grey, the time left beside it, a timeline, and the small logo of the service.
/// Drawn as SVG, so the small logos (SVG files) and the text stay sharp.
/// </summary>
public static class KeyMedia
{
    private static readonly string Images = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "images", "media"));
    private static readonly Dictionary<string, string> Badges = new();

    /// <param name="picture">Key-size picture of what plays, or null.</param>
    /// <param name="icon">The app's own icon (data URL), used when there is no picture.</param>
    public static string Render(MediaInfo m, string? picture, string icon, string? color, string? badge, bool muted)
    {
        bool timeline = m.HasTimeline;
        int titleY = timeline ? 99 : 111, artistY = titleY + 18;
        var left = TimeLeft(m);
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"144\" height=\"144\" viewBox=\"0 0 144 144\">");
        sb.Append("<rect width=\"144\" height=\"144\" fill=\"#000\"/>");
        if (picture != null)
        {
            sb.Append($"<image x=\"0\" y=\"0\" width=\"144\" height=\"144\" preserveAspectRatio=\"xMidYMid slice\" xlink:href=\"{picture}\"/>");
            // Dark toward the bottom, so the text stays readable over any picture.
            sb.Append("<defs><linearGradient id=\"shade\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\">")
              .Append("<stop offset=\"0.3\" stop-color=\"#000\" stop-opacity=\"0\"/><stop offset=\"0.62\" stop-color=\"#000\" stop-opacity=\"0.8\"/>")
              .Append("<stop offset=\"1\" stop-color=\"#000\" stop-opacity=\"0.95\"/></linearGradient></defs>")
              .Append("<rect width=\"144\" height=\"144\" fill=\"url(#shade)\"/>");
        }
        else sb.Append($"<image x=\"40\" y=\"14\" width=\"64\" height=\"64\" xlink:href=\"{icon}\"/>");

        // The service's real logo (a picture, as on the dial) or the plugin's own drawing (an SVG file).
        if (badge != null && badge.StartsWith("data:", StringComparison.Ordinal))
            sb.Append($"<image x=\"7\" y=\"7\" width=\"22.5\" height=\"22.5\" xlink:href=\"{badge}\"/>");
        else if (badge != null && BadgeInner(badge) is { } inner)
            sb.Append($"<g transform=\"translate(7,7) scale(1.25)\">{inner}</g>");
        if (muted || !m.Playing)
        {
            // Top right: the muted speaker, or the word "Paused" while paused.
            if (muted)
                sb.Append("<circle cx=\"125\" cy=\"18\" r=\"12\" fill=\"#000\" fill-opacity=\"0.65\"/>")
                  .Append("<path d=\"M117 15h3.5l4.5-4v14l-4.5-4H117z\" fill=\"#fff\"/><path d=\"M128 15l5 6m0-6l-5 6\" stroke=\"#fff\" stroke-width=\"1.8\" stroke-linecap=\"round\"/>");
            else
            {
                int w = (int)Math.Ceiling(Width("Paused", 13, true)) + 12;
                sb.Append($"<rect x=\"{137 - w}\" y=\"7\" width=\"{w}\" height=\"22\" rx=\"6\" fill=\"#000\" fill-opacity=\"0.7\"/>")
                  .Append(Text("Paused", 137 - w + 6, 23, 13, "#FFFFFF", 600));
            }
        }

        // Series: season and episode in a small label at the top right, below Paused or the muted speaker.
        if (EpisodeCode(m) is { } code)
        {
            int w = (int)Math.Ceiling(Width(code, 13, true)) + 12, y = muted || !m.Playing ? 33 : 7;
            sb.Append($"<rect x=\"{137 - w}\" y=\"{y}\" width=\"{w}\" height=\"22\" rx=\"6\" fill=\"#000\" fill-opacity=\"0.7\"/>")
              .Append(Text(code, 137 - w + 6, y + 16, 13, "#FFFFFF", 700));
        }

        sb.Append(Text(Fit(m.Title, 17, true), 8, titleY, 17, "#FFFFFF", 600));
        // The time left at the right of the series line; the series gets what room is left.
        int room = 126;
        if (left != null)
        {
            bool live = left == "LIVE";
            sb.Append($"<text x=\"136\" y=\"{artistY}\" text-anchor=\"end\" font-family=\"Segoe UI\" font-size=\"14\" font-weight=\"600\" fill=\"{(live ? "#FF4D4D" : "#FFFFFF")}\">{left}</text>");
            room -= (int)Math.Ceiling(Width(left, 14, true)) + 8;
        }
        if (m.Artist.Length > 0) sb.Append(Text(Fit(m.Artist, 14, false, room), 8, artistY, 14, "#B3B3B3", 400));

        if (timeline)
        {
            double part = Math.Clamp(m.Position.TotalSeconds / m.Duration.TotalSeconds, 0, 1);
            sb.Append("<rect x=\"8\" y=\"128\" width=\"128\" height=\"7\" rx=\"3.5\" fill=\"#4D4D4D\"/>");
            // Invariant: a Dutch Windows would write "46,5", which SVG does not read.
            var width = Math.Max(7, 128 * part).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            if (part > 0) sb.Append($"<rect x=\"8\" y=\"128\" width=\"{width}\" height=\"7\" rx=\"3.5\" fill=\"{color ?? "#FFFFFF"}\"/>");
        }
        sb.Append("</svg>");
        return "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    /// <summary>"S2·E5" (or "E5" without a season) for a series episode, when Season and episode is on.</summary>
    internal static string? EpisodeCode(MediaInfo m) =>
        !SettingsStore.Current.EpisodeNumber || m.Service == null || m.Episode is not { } e ? null
        : m.Season is { } s ? $"S{s}\u00B7E{e}" : $"E{e}";

    /// <summary>The Picture dial's title line (176x22): the episode code in the service's colour, then the title.</summary>
    internal static string EpisodeTitle(string code, string title, string? color)
    {
        const int size = 16;
        int codeWidth = (int)Math.Ceiling(Width(code, size, true));
        var sb = new StringBuilder("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"176\" height=\"22\" viewBox=\"0 0 176 22\">");
        sb.Append(Text(code, 0, 17, size, color ?? "#FFFFFF", 700));
        sb.Append(Text(Fit(title, size, true, 176 - codeWidth - 7), codeWidth + 6, 17, size, "#FFFFFF", 600));
        sb.Append("</svg>");
        return "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    /// <summary>The Player dial's label over the top of the 40x40 cover: dark strip with rounded top corners, code in white.</summary>
    internal static string EpisodeTag(string code)
    {
        int size = Width(code, 10, true) <= 36 ? 10 : 9;
        var sb = new StringBuilder("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"13\" viewBox=\"0 0 40 13\">");
        sb.Append("<path d=\"M0 4a4 4 0 0 1 4-4h32a4 4 0 0 1 4 4v9H0z\" fill=\"#000\" fill-opacity=\"0.72\"/>");
        sb.Append($"<text x=\"20\" y=\"10\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{size}\" font-weight=\"700\" fill=\"#FFFFFF\">{WebUtility.HtmlEncode(code)}</text>");
        sb.Append("</svg>");
        return "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static string Text(string value, int x, int y, int size, string fill, int weight) =>
        $"<text x=\"{x}\" y=\"{y}\" font-family=\"Segoe UI\" font-size=\"{size}\" font-weight=\"{weight}\" fill=\"{fill}\">{WebUtility.HtmlEncode(value)}</text>";

    /// <summary>"-3:28" (or "-1:02:15") for what is left, "LIVE" for a live stream, null without a timeline.</summary>
    internal static string? TimeLeft(MediaInfo m)
    {
        if (m.Live) return "LIVE";
        if (!m.HasTimeline) return null;
        var t = m.Duration - m.Position;
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"-{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"-{t.Minutes}:{t.Seconds:00}";
    }

    private static float Width(string text, int size, bool bold)
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        using var font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        return g.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic).Width;
    }

    /// <summary>Shortens text with "…" so it fits the key (128 px wide, or <paramref name="room"/>), measured with the same font.</summary>
    internal static string Fit(string text, int size, bool bold, int room = 126)
    {
        text = text.Trim();
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        using var font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var fmt = StringFormat.GenericTypographic;
        bool Fits(string s) => g.MeasureString(s, font, int.MaxValue, fmt).Width <= room;
        if (Fits(text)) return text;
        for (int n = text.Length - 1; n > 0; n--)
            if (Fits(text[..n].TrimEnd() + "…")) return text[..n].TrimEnd() + "…";
        return "…";
    }

    // The inside of a small logo's SVG file, to place in the key's SVG.
    private static string? BadgeInner(string badge)
    {
        lock (Badges)
        {
            if (Badges.TryGetValue(badge, out var cached)) return cached;
            string? inner = null;
            try
            {
                var file = Path.Combine(Images, Path.GetFileName(badge));
                var svg = File.ReadAllText(file);
                var match = Regex.Match(svg, @"<svg[^>]*>(?<inner>.*)</svg>", RegexOptions.Singleline);
                if (match.Success) inner = match.Groups["inner"].Value;
            }
            catch (Exception e) { SettingsStore.Log("badge: " + e.Message); }
            Badges[badge] = inner!;
            return inner;
        }
    }
}
