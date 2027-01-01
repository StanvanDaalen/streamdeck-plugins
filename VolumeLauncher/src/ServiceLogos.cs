using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace GameVolume;

/// <summary>
/// The small white logos on the dial, made from each service's real logo on this PC: the logo is fetched once (from
/// the service's own site, its icon as Google lists it, or Wikimedia Commons), turned into a white shape on a black
/// circle and kept in %APPDATA%\StanGameVolume\logos\services. No brand logo ships with the plugin; until a logo is
/// ready, and when "Look up pictures online" is off, the plugin's own simple drawing is used.
/// </summary>
public static class ServiceLogos
{
    private enum Pick { Alpha, Light, Red, Pink, Blue, Green, Orange }

    /// <summary><c>Kept</c>: in the name of its files, another one when the logo was replaced, so the old one is not used any longer.</summary>
    private sealed record Source(string Url, Pick Pick, RectangleF? Crop = null, string Kept = "");

    private static string LogoFile(string id) => Path.Combine(Dir, id + Sources.GetValueOrDefault(id)?.Kept + ".png");

    private static string Favicon(string domain, int size = 128) => $"https://www.google.com/s2/favicons?domain={domain}&sz={size}";

    // Per service: where its logo is, which part of the picture is the logo, and (for wide pictures) which part to keep.
    private static readonly Dictionary<string, Source> Sources = new()
    {
        ["youtube"] = new(Favicon("youtube.com"), Pick.Red),
        ["tiktok"] = new(Favicon("www.tiktok.com", 256), Pick.Light),
        ["netflix"] = new(Favicon("netflix.com"), Pick.Red),
        ["hbomax"] = new(Favicon("hbomax.com"), Pick.Light),
        // The mountain with its ring of stars, without the word mark below.
        ["paramount"] = new("https://commons.wikimedia.org/wiki/Special:FilePath/Paramount_Plus.svg?width=330", Pick.Alpha, new(0.22f, 0f, 0.56f, 0.62f)),
        ["viaplay"] = new(Favicon("viaplay.com"), Pick.Pink),
        ["videoland"] = new("https://v2.videoland.com/assets/images/icons/touch/apple-touch-icon-ipad-retina.png", Pick.Light),
        ["skyshowtime"] = new("https://commons.wikimedia.org/wiki/Special:FilePath/Showtime.svg?width=960", Pick.Alpha, new(0f, 0f, 0.3583f, 1f), "-sho"), // the circle alone: "sky" beside it makes it tiny,
        ["f1tv"] = new(Favicon("f1tv.formula1.com"), Pick.Light),
        // F2 and F3 (on F1 TV): the big "F2"/"F3", without the FIA badge and "Championship" below.
        ["f2"] = new(Favicon("fiaformula2.com"), Pick.Blue, new(0f, 0f, 1f, 0.58f)),
        ["f3"] = new(Favicon("fiaformula3.com"), Pick.Orange, new(0f, 0f, 1f, 0.58f)),
        ["motogp"] = new("https://static.dorna.com/assets/logos/mgp/brand/mgp-favicon-on-dark-180x180.png", Pick.Light),
        ["wec"] = new(Favicon("fiawec.com"), Pick.Blue, new(0f, 0.25f, 1f, 0.22f)), // the letters, not "World Endurance Championship"
        ["disney"] = new("https://www.disneyplus.com/apple-touch-icon.png", Pick.Blue),
        ["appletv"] = new("https://commons.wikimedia.org/wiki/Special:FilePath/Apple_TV_logo.svg?width=500", Pick.Alpha, null, "-tv"),
        ["prime"] = new(Favicon("primevideo.com"), Pick.Light),
        ["spotify"] = new(Favicon("open.spotify.com", 256), Pick.Green),
        ["ziggo"] = new(Favicon("www.ziggogo.tv"), Pick.Light),
        ["espn"] = new(Favicon("www.espn.nl"), Pick.Light),
        ["kpn"] = new(Favicon("www.kpn.com"), Pick.Light),
        ["odido"] = new(Favicon("www.odido.nl"), Pick.Light),
    };

    private static readonly string Dir = Path.Combine(SettingsStore.Dir, "logos", "services");
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(60);
    private static readonly ConcurrentDictionary<string, Task<string?>> Loading = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) StreamDeck-VolumeLauncher/3.5");
        return http;
    }

    /// <summary>Starts making every logo, so they are ready before a dial needs one.</summary>
    public static void Prepare(bool online)
    {
        foreach (var id in Sources.Keys) TryGet(id, online);
    }

    /// <summary>Diagnostic: makes every logo now and copies them to a folder.</summary>
    public static async Task WriteAll(string folder)
    {
        Prepare(true);
        await Task.WhenAll(Loading.Values);
        Directory.CreateDirectory(folder);
        foreach (var id in Sources.Keys)
        {
            var file = LogoFile(id);
            if (File.Exists(file)) File.Copy(file, Path.Combine(folder, id + ".png"), true);
        }
    }

    /// <summary>The real logo as a picture for the dial when it is ready; otherwise starts making it and returns null.</summary>
    public static string? TryGet(string id, bool online)
    {
        if (!Sources.ContainsKey(id) && MoreServices.Start(id) == null) return null;
        // Asked once per run (also when it failed), so a site that is down is not asked again on every refresh.
        var task = Loading.GetOrAdd(id, key => Task.Run(() => Load(key, online)));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    private static async Task<string?> Load(string id, bool online)
    {
        var file = LogoFile(id);
        try
        {
            bool fresh = File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < MaxAge;
            if ((fresh || !online) && File.Exists(file)) return DataUrl(await File.ReadAllBytesAsync(file));
            if (!online) return null;

            var source = Sources.GetValueOrDefault(id);
            var bytes = await Http.GetByteArrayAsync(source?.Url ?? Favicon(MoreServices.Start(id)!.Split('/')[0]));
            if (source != null) SaveTile(id, bytes, source);
            using var input = new Bitmap(new MemoryStream(bytes));
            using var badge = source != null ? Make(input, source) : Round(input);
            using var ms = new MemoryStream();
            badge.Save(ms, ImageFormat.Png);
            Directory.CreateDirectory(Dir);
            await File.WriteAllBytesAsync(file, ms.ToArray());
            return DataUrl(ms.ToArray());
        }
        catch (Exception e)
        {
            SettingsStore.Log($"logo {id}: {e.Message}");
            return File.Exists(file) ? DataUrl(await File.ReadAllBytesAsync(file)) : null; // an old one beats none
        }
    }

    // ---------- larger, for the tiles of the app row (PluginApps.cs) ----------

    private const int TileSize = 108;
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Tiles = new(StringComparer.OrdinalIgnoreCase);

    private static string TileFile(string id) => Path.Combine(Dir, id + Sources.GetValueOrDefault(id)?.Kept + "-tile.png");

    /// <summary>The logo as a white shape without a circle, once it is ready; null until then, or when there is none.</summary>
    public static Bitmap? Tile(string id, bool online)
    {
        if (!Sources.ContainsKey(id)) return null;
        var task = Tiles.GetOrAdd(id + online, _ => Task.Run(async () =>
        {
            try
            {
                if (!File.Exists(TileFile(id)) || DateTime.UtcNow - File.GetLastWriteTimeUtc(TileFile(id)) > MaxAge)
                    if (online) SaveTile(id, await Http.GetByteArrayAsync(Sources[id].Url), Sources[id]);
            }
            catch (Exception e) { SettingsStore.Log($"tile {id}: {e.Message}"); }
            return Read(TileFile(id));
        }));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    /// <summary>The icon of a website of your own, in its own colors; null until it is there. Only the site's name is asked for.</summary>
    public static Bitmap? Site(string host, bool online)
    {
        var file = Path.Combine(Dir, "site-" + string.Concat(host.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' ? ch : '_')) + ".png");
        var task = Tiles.GetOrAdd("site:" + host + online, _ => Task.Run(async () =>
        {
            try
            {
                if (online && (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > MaxAge))
                {
                    var bytes = await Http.GetByteArrayAsync(Favicon(Uri.EscapeDataString(host)));
                    using (new Bitmap(new MemoryStream(bytes))) { } // only a real picture is kept
                    Directory.CreateDirectory(Dir);
                    await File.WriteAllBytesAsync(file, bytes);
                }
            }
            catch (Exception e) { SettingsStore.Log($"site icon {host}: {e.Message}"); }
            return Read(file);
        }));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    private static Bitmap? Read(string file)
    {
        if (!File.Exists(file)) return null;
        try { using var b = new Bitmap(new MemoryStream(File.ReadAllBytes(file))); return new Bitmap(b); }
        catch (Exception e) { SettingsStore.Log("tile: " + e.Message); return null; }
    }

    private static void SaveTile(string id, byte[] bytes, Source source)
    {
        try
        {
            using var input = new Bitmap(new MemoryStream(bytes));
            using var shape = Shape(input, source);
            var box = Bounds(shape);
            box.Inflate(1, 1); // with its soft edge, or a round logo gets flat sides
            box.Intersect(new Rectangle(0, 0, shape.Width, shape.Height));
            float scale = Math.Min(TileSize * 0.74f / box.Width, TileSize * 0.6f / box.Height), w = box.Width * scale, h = box.Height * scale;
            using var tile = new Bitmap(TileSize, TileSize, PixelFormat.Format32bppArgb);
            using (var g = ArtworkService.HighQuality(tile))
                g.DrawImage(shape, new RectangleF((TileSize - w) / 2, (TileSize - h) / 2, w, h), box, GraphicsUnit.Pixel);
            Directory.CreateDirectory(Dir);
            using var ms = new MemoryStream();
            tile.Save(ms, ImageFormat.Png);
            File.WriteAllBytes(TileFile(id), ms.ToArray());
        }
        catch (Exception e) { SettingsStore.Log($"tile {id}: {e.Message}"); }
    }

    private static string DataUrl(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);

    /// <summary>Whether the logo is a white shape made here; otherwise it is the site's own icon, in color.</summary>
    public static bool White(string id) => Sources.ContainsKey(id);

    /// <summary>A site's own icon in a circle, as small as the other logos.</summary>
    private static Bitmap Round(Bitmap icon)
    {
        const int size = 36;
        var result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = ArtworkService.HighQuality(result);
        using var circle = new GraphicsPath();
        circle.AddEllipse(0, 0, size - 1, size - 1);
        g.FillPath(Brushes.Black, circle);
        bool full = Full(icon);
        if (full) g.SetClip(circle);
        float side = full ? size : size * 0.62f, at = (size - side) / 2;
        g.DrawImage(icon, new RectangleF(at, at, side, side));
        return result;
    }

    /// <summary>An icon with a background of its own up to its edges, which may fill a tile.</summary>
    internal static bool Full(Bitmap b)
    {
        int w = b.Width - 1, h = b.Height - 1;
        return new[] { (w / 2, 0), (w / 2, h), (0, h / 2), (w, h / 2) }.All(p => b.GetPixel(p.Item1, p.Item2).A > 200);
    }

    /// <summary>The logo's shape in white on a black circle, 36 pixels (shown at 18 on the dial, sharp on any screen).</summary>
    private static Bitmap Make(Bitmap input, Source source)
    {
        using var shape = Shape(input, source);
        var box = Bounds(shape);
        const int big = 288, size = 36;
        float ar = box.Width / (float)Math.Max(1, box.Height);
        // A circle holds a wide logo best across its middle, so wide logos may use more of the width.
        float maxW = big * (ar > 1.8f ? 0.84f : ar > 1.2f ? 0.76f : 0.66f), maxH = big * 0.66f;
        float scale = Math.Min(maxW / box.Width, maxH / box.Height);
        var w = box.Width * scale; var h = box.Height * scale;

        using var large = new Bitmap(big, big, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(large))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.FillEllipse(Brushes.Black, 0, 0, big - 1, big - 1);
            g.DrawImage(shape, new RectangleF((big - w) / 2, (big - h) / 2, w, h), box, GraphicsUnit.Pixel);
        }
        var result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(large, 0, 0, size, size);
        }
        return result;
    }

    /// <summary>White where the logo is, transparent elsewhere (soft edges kept), from the chosen part of the picture.</summary>
    private static Bitmap Shape(Bitmap input, Source source)
    {
        var crop = source.Crop is { } c
            ? Rectangle.Round(new RectangleF(c.X * input.Width, c.Y * input.Height, c.Width * input.Width, c.Height * input.Height))
            : new Rectangle(0, 0, input.Width, input.Height);
        crop.Intersect(new Rectangle(0, 0, input.Width, input.Height));
        var shape = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppArgb);
        using var src = input.Clone(crop, PixelFormat.Format32bppArgb);
        var sd = src.LockBits(new Rectangle(0, 0, crop.Width, crop.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var dd = shape.LockBits(new Rectangle(0, 0, crop.Width, crop.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var px = new byte[sd.Stride * crop.Height];
            System.Runtime.InteropServices.Marshal.Copy(sd.Scan0, px, 0, px.Length);
            var outPx = new byte[dd.Stride * crop.Height];
            for (int y = 0; y < crop.Height; y++)
                for (int x = 0; x < crop.Width; x++)
                {
                    int i = y * sd.Stride + x * 4;
                    float b = px[i] / 255f, g = px[i + 1] / 255f, r = px[i + 2] / 255f, a = px[i + 3] / 255f;
                    float lum = 0.299f * r + 0.587f * g + 0.114f * b;
                    float v = source.Pick switch
                    {
                        Pick.Alpha => a,
                        Pick.Light => a * Math.Clamp((lum - 0.45f) / 0.3f, 0, 1),
                        Pick.Red => r > 0.45f && g < 0.35f && b < 0.35f ? a : 0,
                        Pick.Pink => r > 0.6f && g < 0.45f ? a : 0,
                        Pick.Blue => b > 0.45f && r < 0.5f && b - r > 0.2f ? a : 0,
                        Pick.Green => g > 0.5f && r < 0.5f && g - b > 0.2f ? a : 0,
                        Pick.Orange => r > 0.6f && b < 0.35f && r - g > 0.25f ? a : 0,
                        _ => 0,
                    };
                    int o = y * dd.Stride + x * 4;
                    outPx[o] = outPx[o + 1] = outPx[o + 2] = 255;
                    outPx[o + 3] = (byte)(v * 255);
                }
            System.Runtime.InteropServices.Marshal.Copy(outPx, 0, dd.Scan0, outPx.Length);
        }
        finally { src.UnlockBits(sd); shape.UnlockBits(dd); }
        return shape;
    }

    /// <summary>The smallest rectangle around the visible part of the shape.</summary>
    private static Rectangle Bounds(Bitmap shape)
    {
        var d = shape.LockBits(new Rectangle(0, 0, shape.Width, shape.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var px = new byte[d.Stride * shape.Height];
            System.Runtime.InteropServices.Marshal.Copy(d.Scan0, px, 0, px.Length);
            int minX = shape.Width, minY = shape.Height, maxX = -1, maxY = -1;
            for (int y = 0; y < shape.Height; y++)
                for (int x = 0; x < shape.Width; x++)
                    if (px[y * d.Stride + x * 4 + 3] > 40)
                    {
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
            return maxX < 0 ? new Rectangle(0, 0, shape.Width, shape.Height) : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
        }
        finally { shape.UnlockBits(d); }
    }
}
