using System.Globalization;
using System.Text;

namespace GameVolume;

/// <summary>
/// A series you can watch now and an episode that is still to come, in one design: the picture, the logo at the top left, the name
/// and a line below it are always in the same place. What is still to come has a band with the day, or hardly any color.
/// </summary>
internal static partial class SeriesArt
{
    private const double PairLeft = 19, PairRoom = 107, BandHigh = 32;

    /// <param name="under">Below the band: then the picture (BlockArt.Under) begins at its lower edge and is as wide as what is seen of it.</param>
    private static StringBuilder PairStart(string own, string? picture, bool under = false)
    {
        var id = Guid.NewGuid().ToString("N")[..6];
        var sb = new StringBuilder($"<defs><clipPath id=\"c{id}\"><rect width=\"144\" height=\"144\" rx=\"20\"/></clipPath><linearGradient id=\"g{id}\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0\" stop-opacity=\".5\"/><stop offset=\".3\" stop-opacity=\".1\"/><stop offset=\".56\" stop-opacity=\".55\"/><stop offset=\"1\" stop-opacity=\".94\"/></linearGradient></defs><g clip-path=\"url(#c{id})\">");
        sb.Append(picture == null ? GameVolume.Block.GlowSvg(own, always: true) : $"<image {(!under ? "width=\"144\" height=\"144\"" : GameVolume.Block.Now.Bare ? $"y=\"{N(BandHigh)}\" width=\"144\" height=\"120\"" : $"x=\"9\" y=\"{N(BandHigh)}\" width=\"126\" height=\"105\"")} xlink:href=\"{picture}\"/>");
        if (picture != null) sb.Append($"<rect width=\"144\" height=\"144\" fill=\"url(#g{id})\"/>");
        return sb.Append("</g>");
    }

    private static string PairWords(string name, string line, bool strong) =>
        WholeName(name, PairLeft, 97, (int)PairRoom) + Text(KeyMedia.Fit(line, 15, true, (int)PairRoom), PairLeft, 114, 15, strong ? "#fff" : "#e3e6ec", strong ? 700 : 600);

    private static string OwnColor(string? service) => service == null ? "#6b7280" : ServiceColor(service);

    /// <summary>A series on your keys: below the name how far you are, and how long the episode is while you have not begun.</summary>
    private static string Watchable(string name, string? service, string line, double? done, bool playing, bool fresh, string? corner, string? picture, int? minutes)
    {
        var own = OwnColor(service);
        var sb = PairStart(own, picture);
        if (service != null) sb.Append(Logo(service, PairLeft, 32, 26));
        if (corner == "pause") sb.Append("<path d=\"M109 23v18M120 23v18\" stroke=\"#fff\" stroke-width=\"6\" stroke-linecap=\"round\"/>");
        else if (corner == "play") sb.Append("<path d=\"M107 22v20l17-10z\" fill=\"#fff\" stroke=\"#fff\" stroke-width=\"3\" stroke-linejoin=\"round\"/>");
        else if (fresh) sb.Append($"<circle cx=\"119\" cy=\"32\" r=\"6\" fill=\"{Gold}\"/>");
        if (done is null or <= 0 && minutes is { } all)
        {
            var with = $"{line} \u00b7 {(all >= 60 ? $"{all / 60}h {all % 60:00}" : $"{all} min")}";
            if (KeyMedia.Fit(with, 15, true, (int)PairRoom) == with) line = with;
        }
        sb.Append(PairWords(name, line, playing));
        sb.Append($"<rect x=\"{N(PairLeft)}\" y=\"120\" width=\"106\" height=\"5\" rx=\"2.5\" fill=\"#fff\" fill-opacity=\".28\"/>");
        if (done is > 0 and var part) sb.Append($"<rect x=\"{N(PairLeft)}\" y=\"120\" width=\"{N(Math.Max(5, Math.Round(106 * part)))}\" height=\"5\" rx=\"2.5\" fill=\"#fff\"/>");
        return Key(sb + Border(own, 5, 1));
    }

    /// <summary>An episode that is still to come. <paramref name="grey"/>: the picture nearly without color and the day large, instead of a band with the day.</summary>
    private static string Coming(string name, DateTime airs, string episode, bool remind, string? service, string? picture, bool grey)
    {
        var own = OwnColor(service);
        var local = airs.ToLocalTime();
        int days = (local.Date - DateTime.Today).Days;
        string Of(string format) => local.ToString(format, CultureInfo.InvariantCulture);
        var line = $"{episode} \u00b7 {Of("HH:mm")}";
        StringBuilder sb;
        if (grey)
        {
            sb = PairStart(own, picture == null ? null : Greyed(picture));
            if (service != null) sb.Append(Logo(service, PairLeft, 32, 26));
            bool near = days is > 0 and < 7;
            sb.Append(Text(days <= 0 ? Of("HH:mm") : near ? Of("ddd") : Of("d MMM"), 125, near ? 42 : 39, near ? 27 : 21, "#fff", 700, "end"));
            if (days <= 0) line = episode + " \u00b7 Today";
        }
        else
        {
            sb = PairStart(own, picture, under: true);
            // The rim is part of the band: the logo and the day stand in the middle of both together.
            sb.Append($"<path d=\"M0 {N(BandHigh)}V20A20 20 0 0 1 20 0H124A20 20 0 0 1 144 20V{N(BandHigh)}z\" fill=\"{own}\"/>");
            var day = days <= 0 ? "Today" : days == 1 ? "Tomorrow" : days < 7 ? Of("dddd") : Of("ddd d MMM");
            int size = 18, room = service == null ? 114 : 88;
            while (size > 14 && KeyMedia.Fit(day, size, true, room) != day) size--;
            if (service != null) sb.Append(Logo(service, 14, 17, 20));
            sb.Append(Text(day, 130, 17 + size * .36, size, "#fff", 700, "end"));
        }
        sb.Append(PairWords(name, line, false));
        if (remind) sb.Append(grey ? Bell(own, 115, 57, 10.5) : Bell(own, 118, 48.5, 12.5));
        return Key(sb + Border(own, 5, 1));
    }

    /// <summary>You get a reminder: a white disc below the day, with a bell in the color of the service.</summary>
    private static string Bell(string own, double x, double y, double round)
    {
        double s = round / 16;
        return $"<circle cx=\"{N(x)}\" cy=\"{N(y)}\" r=\"{N(round)}\" fill=\"#fff\"/><g transform=\"translate({N(x - 12 * s)} {N(y - .3 - 12 * s)}) scale({s.ToString("0.###", CultureInfo.InvariantCulture)})\" fill=\"{own}\" stroke=\"{own}\" stroke-linecap=\"round\" stroke-linejoin=\"round\">"
            + "<path d=\"M6 16.2c1.300-1.500 1.700-3 1.700-6.200a4.300 4.300 0 0 1 8.600 0c0 3.200.4 4.700 1.700 6.200z\" stroke-width=\"1.600\"/><path d=\"M12 5.700V4.600\" stroke-width=\"2.200\"/><path d=\"M10 19.200a2.100 2.100 0 0 0 4 0z\" stroke-width=\"1\"/></g>";
    }

    /// <summary>On one line, else on two that are as large as they can be with nothing left out.</summary>
    private static string WholeName(string name, double x, double bottom, int room)
    {
        name = name.Trim();
        bool Fits(string s, int size) => KeyMedia.Fit(s, size, true, room) == s;
        for (int size = 21; size >= 17; size--) if (Fits(name, size)) return Text(name, x, bottom, size, "#fff", 700);
        var words = name.Split(' ');
        for (int size = 17; size >= 12; size--)
            for (int n = words.Length - 1; n > 0; n--)
                if (string.Join(' ', words[..n]) is var a && string.Join(' ', words[n..]) is var b && Fits(a, size) && Fits(b, size))
                    return Text(a, x, bottom - size - 1, size, "#fff", 700) + Text(b, x, bottom, size, "#fff", 700);
        return UnderPicture(name, x, bottom, room);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Greys = new();

    /// <summary>The picture nearly without color and darker.</summary>
    private static string Greyed(string picture)
    {
        if (Greys.Count > 60) Greys.Clear();
        return Greys.GetOrAdd(picture, p =>
        {
            using var from = new System.Drawing.Bitmap(new MemoryStream(Convert.FromBase64String(p[(p.IndexOf(',') + 1)..])));
            using var to = new System.Drawing.Bitmap(144, 144);
            using (var g = ArtworkService.HighQuality(to))
            using (var look = new System.Drawing.Imaging.ImageAttributes())
            {
                const float r = .3f * .62f, gr = .59f * .62f, b = .11f * .62f, k = .08f;
                look.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(new float[][] { [r + k, r, r, 0, 0], [gr, gr + k, gr, 0, 0], [b, b, b + k, 0, 0], [0, 0, 0, 1, 0], [0, 0, 0, 0, 1] }));
                g.DrawImage(from, new System.Drawing.Rectangle(0, 0, 144, 144), 0, 0, from.Width, from.Height, System.Drawing.GraphicsUnit.Pixel, look);
            }
            return ArtworkService.DataUrl(to);
        });
    }

    public static async Task PairTest(string dir, string[] names)
    {
        Directory.CreateDirectory(dir);
        int[] away = [0, 1, 2, 3, 5, 6, 8, 9, 12, 15, 20, 22];
        double[] seen = [.45, 0, .7, .2, 0, .9, .3, 0, .55, .1, 0, .35];
        for (int i = 0; i < 80 && names.Any(n => BigArt.Scene(n) == null || BigArt.Scene(n, under: true) == null || LogoPicture(WhereToWatch.Of(n)?.Id ?? "paramount") == null); i++) await Task.Delay(250);
        for (int i = 0; i < names.Length; i++)
        {
            var scene = BigArt.Scene(names[i]);
            var service = i == 10 ? null : WhereToWatch.Of(names[i])?.Id;
            var episode = $"S{2 + i % 4} E{3 + i * 2 % 17}";
            var airs = DateTime.Today.AddDays(away[i % 12]).AddHours(20 + i % 3).ToUniversalTime();
            void Save(string file, string url) => File.WriteAllBytes(Path.Combine(dir, $"{file}-{i:00}.svg"), Convert.FromBase64String(url.Split(',')[1]));
            Save("all", Series(Look.Border, names[i], service, default, i == 3 ? "Playing" : episode, seen[i % 12], i == 3, i == 1, i == 3 ? "pause" : i == 0 ? "play" : null, i == 11 ? null : scene, 43 + i * 4));
            Save("band", Upcoming(Look.Border, names[i], default, airs, episode, i % 4 == 1, service, i == 10 ? null : BigArt.Scene(names[i], under: true)));
            Save("grey", Upcoming(Look.Border, names[i], default, airs, episode, i % 4 == 1, service, scene, grey: true));
        }
    }
}
