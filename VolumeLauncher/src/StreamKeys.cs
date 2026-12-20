using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace GameVolume;

/// <summary>The keys of the Streams profile: dark with a white icon and a coloured edge; what is off is dim.</summary>
internal static class StreamKeys
{
    private const string Off = "#4A4D56", Grey = "#8C8C8C", Blue = "#5865F2", Red = "#E62828";
    // 24x24 line drawings.
    private const string Speaker = "<path d=\"M11 5 6.5 9H3v6h3.5L11 19z\"/>", Waves = "<path d=\"M15 9.2a4 4 0 0 1 0 5.6M18 6.5a8 8 0 0 1 0 11\"/>";
    private const string Pause = "<path d=\"M8.5 5.5v13M15.5 5.5v13\" stroke-width=\"3.6\"/>", Play = "<path d=\"M7 4.5v15L19 12z\"/>";
    private const string ToLive = "<path d=\"M4 6v12l7-6zM12 6v12l7-6zM21 6v12\"/>";

    public static string Mute(bool any, bool muted) => muted && any
        ? Key(Off, false, Icon(Speaker + Waves, Grey) + "<path d=\"M40 38 104 106\" stroke=\"#EF4444\" stroke-width=\"7\" stroke-linecap=\"round\"/>")
        : Key(any ? Blue : Off, any, Icon(Speaker + Waves, any ? "#FFFFFF" : Grey));

    public static string PauseAll(bool any, bool paused) => Key(any ? Blue : Off, any, Icon(paused && any ? Play : Pause, any ? "#FFFFFF" : Grey));

    public static string Live(bool any) => Key(any ? Red : Off, any, Icon(ToLive, any ? "#FFFFFF" : Grey));

    /// <summary>One stream: its picture, in colour with an edge while you hear it, grey otherwise.</summary>
    public static string Stream(StreamItem? s)
    {
        if (s == null) return Key("#26282E", false, "");
        bool heard = s is { Muted: false, Playing: true, Volume: > 0 };
        var picture = Picture(MediaControl.KeyArtFor(s.Cover), !s.Muted);
        var body = new StringBuilder();
        if (picture != null) body.Append($"<image x=\"0\" y=\"0\" width=\"144\" height=\"144\" xlink:href=\"{picture}\"/>");
        else if (s.Badge is { } badge && badge.StartsWith("data:", StringComparison.Ordinal))
            body.Append($"<image x=\"46\" y=\"32\" width=\"52\" height=\"52\" opacity=\"{(s.Muted ? "0.45" : "1")}\" xlink:href=\"{badge}\"/>");
        // Below in the middle: paused, or with or without sound.
        var color = s.Muted ? "#B4B4B4" : "#FFFFFF";
        var icon = !s.Playing ? Pause : s.Muted ? Speaker + "<path d=\"M15.5 9.5l5 5m0-5l-5 5\"/>" : Speaker + Waves;
        body.Append($"<g transform=\"translate(55,98) scale(1.4)\" fill=\"none\" stroke=\"{color}\" stroke-width=\"2.2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{icon}</g>");
        return Key(heard ? s.Color ?? "#FFFFFF" : Off, false, body.ToString());
    }

    private static string Icon(string paths, string color) =>
        $"<g transform=\"translate(33,33) scale(3.25)\" fill=\"none\" stroke=\"{color}\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{paths}</g>";

    private static string Key(string edge, bool glow, string body)
    {
        var sb = new StringBuilder("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"144\" height=\"144\" viewBox=\"0 0 144 144\">");
        sb.Append("<rect x=\"2\" y=\"2\" width=\"140\" height=\"140\" rx=\"22\" fill=\"#141419\"/>");
        if (glow)
            sb.Append($"<defs><radialGradient id=\"g\" cx=\"0.5\" cy=\"0.5\" r=\"0.5\"><stop offset=\"0\" stop-color=\"{edge}\" stop-opacity=\"0.38\"/><stop offset=\"1\" stop-color=\"{edge}\" stop-opacity=\"0.06\"/></radialGradient></defs>")
              .Append("<rect x=\"2\" y=\"2\" width=\"140\" height=\"140\" rx=\"22\" fill=\"url(#g)\"/>");
        sb.Append(body).Append($"<rect x=\"2\" y=\"2\" width=\"140\" height=\"140\" rx=\"22\" fill=\"none\" stroke=\"{edge}\" stroke-width=\"4\"/></svg>");
        return "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static readonly Dictionary<string, string?> Pictures = new();

    /// <summary>The picture within the key's round corners, darker toward the icon; grey and dim without sound.</summary>
    private static string? Picture(string? art, bool sound)
    {
        if (art == null) return null;
        var key = sound + art;
        lock (Pictures)
        {
            if (Pictures.TryGetValue(key, out var hit)) return hit;
            if (Pictures.Count > 60) Pictures.Clear();
            string? url = null;
            try
            {
                using var src = new Bitmap(new MemoryStream(Convert.FromBase64String(art[(art.IndexOf(',') + 1)..])));
                using var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
                using (var g = ArtworkService.HighQuality(bmp))
                {
                    using var look = new ImageAttributes();
                    if (!sound) look.SetColorMatrix(new ColorMatrix(new[]
                    {
                        new[] { 0.14f, 0.14f, 0.14f, 0, 0 }, new[] { 0.26f, 0.26f, 0.26f, 0, 0 }, new[] { 0.05f, 0.05f, 0.05f, 0, 0 },
                        new[] { 0f, 0, 0, 1, 0 }, new[] { 0.02f, 0.02f, 0.03f, 0, 1 },
                    }));
                    using var full = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
                    using (var f = ArtworkService.HighQuality(full))
                    {
                        f.DrawImage(src, new Rectangle(0, 0, 144, 144), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, look);
                        using var shade = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 50, 144, 95), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(215, 0, 0, 0), 90f);
                        f.FillRectangle(shade, 0, 51, 144, 93);
                    }
                    using var fill = new TextureBrush(full);
                    using var path = new System.Drawing.Drawing2D.GraphicsPath();
                    const float x = 2, e = 142, r = 44;
                    path.AddArc(x, x, r, r, 180, 90); path.AddArc(e - r, x, r, r, 270, 90); path.AddArc(e - r, e - r, r, r, 0, 90); path.AddArc(x, e - r, r, r, 90, 90);
                    path.CloseFigure();
                    g.FillPath(fill, path);
                }
                url = ArtworkService.DataUrl(bmp);
            }
            catch (Exception e) { SettingsStore.Log("stream key: " + e.Message); }
            return Pictures[key] = url;
        }
    }
}
