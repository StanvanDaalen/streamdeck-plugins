using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.Http;
using System.Text.Json;

namespace GameVolume;

/// <summary>
/// A whole Game Key made of the game's own art: its picture with its logo below ("art"), or its logo on its color ("color").
/// Steam keeps that art on this PC for every game in your library, and Epic's launcher the addresses of its own, so a game you
/// just installed has it too. Made once, then kept (Kept.cs); it is made again when Steam gets new art. No art ships with the plugin.
/// </summary>
internal static class GameArt
{
    private const int K = 144;

    /// <summary>The key without its rim, and the game's color.</summary>
    public sealed record Made(Bitmap Picture, string Color);

    /// <summary>For games whose art is known to need it. X, Y: the middle of the part to show; Zoom: more is closer; Logo: the upper part of the logo to use.</summary>
    private sealed record Hint(string Color, float X, float Y = .42f, float Zoom = 1.05f, bool Poster = false, bool Flat = false, float Logo = 1);

    private static readonly Dictionary<string, Hint> Hints = new()
    {
        ["3097560"] = new("#c2202b", .44f, .45f, 1.25f), ["3949040"] = new("#2e8b57", .24f), ["1091500"] = new("#e8d800", .60f, .42f, 1.15f), ["648800"] = new("#1f8fa8", .80f, .5f, 1f),
        ["683900"] = new("#d99a12", .62f, .35f, 1.1f), ["990080"] = new("#3b6b8f", .50f, .36f, 1.35f), ["21000"] = new("#e2b714", .46f, .42f, 1.1f), ["1127500"] = new("#f2a541", .75f, .45f, 1.2f, Logo: .62f),
        ["1144200"] = new("#b3202a", .62f, .4f), ["213330"] = new("#d98a10", .52f, .42f, 1.2f), ["620"] = new("#1fa3d8", .5f, .62f, 1.22f, Poster: true), ["1222700"] = new("#c58b2a", .735f, .45f),
        ["313690"] = new("#6a4bd0", .52f, .42f, 1.1f), ["1222140"] = new("#2f7fd0", .735f, .42f, 1f), ["3167920"] = new("#c0392b", .625f), ["2215200"] = new("#1f55c9", .5f, .45f),
        ["703080"] = new("#0c8a5c", .2f, Flat: true), ["4704690"] = new("#a8674f", .895f, .35f, 1.15f), // Planet Zoo: its logo on green
    };

    private static readonly ConcurrentDictionary<string, Task<Made?>> Ready = new();
    private static readonly SemaphoreSlim One = new(1);
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 StreamDeck-VolumeLauncher");
        return http;
    }

    /// <summary>For a test: how a game comes out that is not in the list.</summary>
    internal static bool WithoutHints;

    public static bool Is(string style) => style is "art" or "color";

    /// <summary>Null while it is being made, and for a game without art. <paramref name="at"/>: the place in the picture (0-100) chosen by you; -1 for automatic.</summary>
    public static Made? TryGet(GameEntry e, string? steamRoot, string style, int at)
    {
        var task = Ready.GetOrAdd($"{style}|{e.Id}|{at}", key => Task.Run(() => Load(key, e, steamRoot, style, at)));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    private static async Task<Made?> Load(string key, GameEntry e, string? steamRoot, string style, int at)
    {
        try
        {
            if (style == "art" && Own(e) is { } own)
                using (own)
                {
                    var key144 = new Bitmap(K, K, PixelFormat.Format32bppArgb);
                    using (var g = ArtworkService.HighQuality(key144)) g.DrawImage(own, 0, 0, K, K);
                    return new Made(key144, OwnColor(e) ?? Strong(own));
                }
            var from = e.SteamAppId is { } app ? Steam(steamRoot, app) : Epic(e);
            var stamp = $"v2{(WithoutHints ? "auto" : "")}|{key}|{from.Stamp}";
            if (Kept.Read("game", stamp) is { } kept && kept.Text.Split('|') is [var color, var png]) return new Made(Open(Convert.FromBase64String(png)), color);
            await One.WaitAsync();
            try
            {
                var made = await Make(e, from, style, at);
                if (made == null) { Later(key); return null; }
                using var file = new MemoryStream();
                made.Picture.Save(file, ImageFormat.Png);
                Kept.Write("game", stamp, made.Color + "|" + Convert.ToBase64String(file.ToArray()));
                return made;
            }
            finally { One.Release(); }
        }
        catch (Exception x) { SettingsStore.Log($"game art {e.Name}: {x.Message}"); Later(key); return null; }
    }

    // Steam may still be getting the art of a game that is new.
    private static void Later(string key) => _ = Task.Delay(TimeSpan.FromMinutes(3)).ContinueWith(_ => Ready.TryRemove(key, out var _));

    /// <summary>The picture of a game over several keys, its logo when the picture does not have its name, and its color.</summary>
    public sealed record Big(Bitmap Picture, Bitmap? Logo, string Color, bool Named, string Stamp);

    private static readonly ConcurrentDictionary<string, Task<Big?>> Larges = new();

    public static Big? Large(GameEntry e, string? steamRoot, int size, out bool loading)
    {
        var id = $"{size}|{e.Id}";
        // Only a few are in use; the others are made again from the art on this PC.
        if (!Larges.ContainsKey(id) && Larges.Count > 5) Larges.Clear();
        var task = Larges.GetOrAdd(id, key => Task.Run(async () =>
        {
            Big? made = null;
            try { made = await MakeLarge(e, steamRoot, BlockArt.Wide(size)); }
            catch (Exception x) { SettingsStore.Log($"large game art {e.Name}: {x.Message}"); }
            if (made == null) _ = Task.Delay(TimeSpan.FromMinutes(3)).ContinueWith(_ => Larges.TryRemove(key, out var _));
            return made;
        }));
        loading = !task.IsCompleted;
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    private static async Task<Big?> MakeLarge(GameEntry e, string? steamRoot, int whole)
    {
        var from = e.SteamAppId is { } app ? Steam(steamRoot, app) : Epic(e);
        var hint = e.SteamAppId != null && !WithoutHints ? Hints.GetValueOrDefault(e.SteamAppId) : null;
        using var own = Own(e);
        using var wide = own != null || from.Titled ? null : await Get(from.Wide);
        using var poster = own != null ? null : await Get(from.Poster);
        var logo = own != null || from.Titled ? null : Trim(await Get(from.Logo), hint?.Logo ?? 1);
        RectangleF part;
        var art = own ?? (hint?.Poster == true && poster != null ? poster : wide ?? poster);
        if (art == null) return null;
        if (art == wide) part = Part(wide, hint is { Poster: false, Flat: false } ? hint.X : poster != null && Match(poster, wide) is { } x ? x : .5f, .5f, 1);
        else if (art == own || from.Titled) part = new RectangleF(0, 0, Math.Min(art.Width, art.Height), Math.Min(art.Width, art.Height));
        else if (hint?.Poster == true) part = Part(art, hint.X, hint.Y, 1);
        else { await Framing.Look(art); part = Framing.Choose(art.Size, Framing.Of(art), 1, 1).Part; }
        var picture = new Bitmap(whole, whole, PixelFormat.Format24bppRgb);
        using (var g = ArtworkService.HighQuality(picture))
        using (var edge = new ImageAttributes())
        {
            edge.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(art, new Rectangle(0, 0, whole, whole), part.X, part.Y, part.Width, part.Height, GraphicsUnit.Pixel, edge);
        }
        return new Big(picture, logo, hint?.Color ?? OwnColor(e) ?? Strong(poster ?? art), own != null || from.Titled, $"{from.Stamp}{own != null}");
    }

    /// <summary>A picture of your own for a game without art, such as Minecraft: art\<id>.png beside the settings, with _ for what is no letter or digit.</summary>
    private static Bitmap? Own(GameEntry e)
    {
        var id = GameFacts.IsMinecraft(e.Id) ? GameLibrary.Minecraft.Id : e.Id;
        var file = Path.Combine(SettingsStore.Dir, "art", string.Concat(id.Select(c => char.IsLetterOrDigit(c) ? c : '_')) + ".png");
        return File.Exists(file) ? Open(File.ReadAllBytes(file)) : null;
    }

    private static string? OwnColor(GameEntry e) => GameFacts.IsMinecraft(e.Id) ? "#7cc552" : null;

    // ---------- where the art is ----------

    /// <summary>Files or addresses. Titled: the poster has the game's name on it already.</summary>
    private sealed record Source(string? Wide, string? Poster, string? Logo, string Stamp, bool Titled = false);

    private static Source Steam(string? root, string app)
    {
        var dir = Path.Combine(root ?? "", "appcache", "librarycache", app);
        string? Find(params string[] names) => !Directory.Exists(dir) ? null
            : names.Select(n => Directory.EnumerateFiles(dir, n, SearchOption.AllDirectories).FirstOrDefault()).FirstOrDefault(f => f != null);
        var (wide, poster, logo) = (Find("library_hero.jpg"), Find("library_600x900.jpg", "library_capsule.jpg"), Find("logo.png"));
        var stamp = string.Join(',', new[] { wide, poster, logo }.Select(f => f == null ? 0 : File.GetLastWriteTimeUtc(f).Ticks));
        var site = SettingsStore.Current.EpisodeArt ? $"https://cdn.cloudflare.steamstatic.com/steam/apps/{app}/" : null;
        return new(wide ?? (site == null ? null : site + "library_hero.jpg"), poster ?? (site == null ? null : site + "library_600x900.jpg"), logo ?? (site == null ? null : site + "logo.png"), stamp);
    }

    private static Source Epic(GameEntry e)
    {
        var none = new Source(null, null, null, "");
        if (e.EpicLaunchId?.Split(':') is not [_, var item, _]) return none;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2", "cache", "prod");
        string? wide = null, poster = null, logo = null;
        var catalog = Path.Combine(dir, "catalog-cache.json");
        if (File.Exists(catalog))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(catalog));
            if (doc.RootElement.TryGetProperty("items", out var items) && items.TryGetProperty(item, out var one) && one.TryGetProperty("item", out var about) && about.TryGetProperty("keyImages", out var images))
                foreach (var i in images.EnumerateArray())
                {
                    if (!i.TryGetProperty("type", out var type) || !i.TryGetProperty("url", out var url)) continue;
                    if (type.GetString() == "DieselGameBox") wide = url.GetString();
                    if (type.GetString() == "DieselGameBoxTall") poster = url.GetString();
                }
        }
        var art = Path.Combine(dir, "product-art-cache.json");
        if (File.Exists(art))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(art));
            var slug = string.Join('-', e.Name.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (doc.RootElement.TryGetProperty("entries", out var entries))
                foreach (var x in entries.EnumerateObject())
                    if (x.Name.EndsWith(":" + slug, StringComparison.Ordinal) && x.Value.TryGetProperty("art", out var a) && a.TryGetProperty("logoUrl", out var l) && l.ValueKind == JsonValueKind.String) logo = l.GetString();
        }
        return new(wide, poster, logo, $"{poster ?? wide}|{logo}", Titled: true);
    }

    private static async Task<Bitmap?> Get(string? from)
    {
        if (from == null) return null;
        try
        {
            if (!from.StartsWith("https://", StringComparison.Ordinal)) return Open(await File.ReadAllBytesAsync(from));
            return SettingsStore.Current.EpisodeArt ? Open(await Http.GetByteArrayAsync(from)) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or ArgumentException) { return null; }
    }

    private static Bitmap Open(byte[] bytes) { using var b = new Bitmap(new MemoryStream(bytes)); return new Bitmap(b); }

    // ---------- making the key ----------

    private static async Task<Made?> Make(GameEntry e, Source from, string style, int at)
    {
        var hint = e.SteamAppId != null && !WithoutHints ? Hints.GetValueOrDefault(e.SteamAppId) : null;
        using var logo = Trim(await Get(from.Logo), hint?.Logo ?? 1);
        using var poster = await Get(from.Poster);
        bool plain = style == "color" || hint?.Flat == true;
        if (plain)
        {
            if (logo == null && poster == null) return null;
            var own = hint?.Color ?? Strong(poster ?? logo!);
            if (logo == null) return null; // its icon on that color: the key does that itself
            var b = Field(ColorTranslator.FromHtml(own));
            using (var g = ArtworkService.HighQuality(b))
                if (hint?.Flat == true && style == "color") { using var sign = Sign(logo); Place(g, sign, 100, 76, 72, false); }
                else Place(g, logo, hint?.Flat == true ? 110 : 122, hint?.Flat == true ? 105 : 100, 72, true);
            return new Made(b, own);
        }

        using var wide = from.Titled ? null : await Get(from.Wide);
        if (wide == null && poster == null) return null;
        RectangleF part;
        Bitmap art;
        bool named = false;
        if (hint != null && (hint.Poster ? poster : wide) is { } known) (art, part) = (known, Part(known, at >= 0 && !hint.Poster ? at / 100f : hint.X, hint.Y, hint.Zoom));
        else if (wide != null && at >= 0) (art, part) = (wide, Part(wide, at / 100f, .42f, 1.05f));
        else if (wide != null && poster != null && Match(poster, wide) is { } x) (art, part) = (wide, Part(wide, x, .42f, 1.05f));
        else if (poster != null)
        {
            // Epic's has the name at the top; of Steam's the part without words cut through, with a face when there is one.
            art = poster;
            if (from.Titled) (part, named) = (new RectangleF(0, 0, poster.Width, poster.Width), true);
            else if (logo != null && Find(logo, poster) is { } name)
            {
                // Its name is on it already: a part with the whole name, and no second one.
                float room = poster.Width * .05f, y = name.Top + name.Height / 2 < poster.Height / 2f ? name.Top - room : name.Bottom + room - poster.Width;
                (part, named) = (new RectangleF(0, Math.Clamp(y, 0, poster.Height - poster.Width), poster.Width, poster.Width), true);
            }
            else { await Framing.Look(poster); part = Framing.Choose(poster.Size, Framing.Of(poster), 1, 1).Part; }
        }
        else (art, part) = (wide!, Part(wide!, .5f, .42f, 1.05f));

        var color = hint?.Color ?? Strong(poster ?? wide!);
        var key = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(key))
        {
            using var edge = new ImageAttributes();
            edge.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(art, new Rectangle(0, 0, K, K), part.X, part.Y, part.Width, part.Height, GraphicsUnit.Pixel, edge);
            if (!named && logo != null)
            {
                using var fade = new LinearGradientBrush(new RectangleF(0, 58, K, K - 57), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(215, 0, 0, 0), 90f);
                g.FillRectangle(fade, 0, 59, K, K - 59);
                Place(g, logo, 118, 46, 113, true);
            }
        }
        return new Made(key, color);
    }

    private static RectangleF Part(Bitmap b, float x, float y, float zoom)
    {
        float side = Math.Min(b.Width, b.Height) / Math.Max(1, zoom);
        return new RectangleF(Math.Clamp(x * b.Width - side / 2, 0, b.Width - side), Math.Clamp(y * b.Height - side / 2, 0, b.Height - side), side, side);
    }

    /// <summary>
    /// Where the poster of the game fits in its wide picture, from 0 to 1: makers have what matters in the middle of it. Null when they are different pictures.
    /// </summary>
    private static float? Match(Bitmap poster, Bitmap wide)
    {
        const int H = 40;
        int W = wide.Width * H / wide.Height;
        var all = Small(wide, new RectangleF(0, 0, wide.Width, wide.Height), W, H);
        (double How, float X) best = (0, 0);
        foreach (var (top, bottom) in new[] { (0f, .55f), (.2f, .75f), (.35f, .9f) })
            foreach (var h in new[] { 22, 28, 34, 40 })
            {
                var cut = new RectangleF(0, poster.Height * top, poster.Width, poster.Height * (bottom - top));
                int w = (int)Math.Round(cut.Width / cut.Height * h);
                if (w >= W) continue;
                var one = Small(poster, cut, w, h);
                for (int y = 0; y + h <= H; y += 3)
                    for (int x = 0; x + w <= W; x += 2)
                    {
                        double a = 0, b = 0, aa = 0, bb = 0, ab = 0;
                        int n = 0;
                        for (int j = 0; j < h; j++)
                            for (int i = 0; i < w * 3; i++, n++)
                            {
                                double p = one[j * w * 3 + i], q = all[(y + j) * W * 3 + x * 3 + i];
                                a += p; b += q; aa += p * p; bb += q * q; ab += p * q;
                            }
                        double how = (ab - a * b / n) / Math.Sqrt(Math.Max(1, (aa - a * a / n) * (bb - b * b / n)));
                        if (how > best.How) best = (how, (x + w / 2f) / W);
                    }
            }
        return best.How > .55 ? best.X : null;
    }

    /// <summary>Where the logo is on the poster; null when it is not there, or drawn in another way.</summary>
    private static RectangleF? Find(Bitmap logo, Bitmap poster)
    {
        const int W = 72;
        int H = poster.Height * W / poster.Width;
        var all = Small(poster, new RectangleF(0, 0, poster.Width, poster.Height), W, H);
        (double How, RectangleF At) best = (0, default);
        for (int w = 36; w <= W; w += 2)
        {
            int h = Math.Max(4, (int)Math.Round(w * (double)logo.Height / logo.Width));
            if (h > H) continue;
            using var s = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = ArtworkService.HighQuality(s)) g.DrawImage(logo, new Rectangle(0, 0, w, h));
            var p = Pixels(s);
            // The logo is light on dark or the other way around: its shape against what is around it.
            var shape = new double[w * h];
            for (int i = 0; i < shape.Length; i++) shape[i] = p[i * 4 + 3] / 255.0 * (.114 * p[i * 4] + .587 * p[i * 4 + 1] + .299 * p[i * 4 + 2]);
            double a = shape.Sum(), aa = shape.Sum(x => x * x);
            int n = shape.Length;
            for (int y = 0; y + h <= H; y++)
                for (int x = 0; x + w <= W; x++)
                {
                    double b = 0, bb = 0, ab = 0;
                    for (int j = 0; j < h; j++)
                        for (int i = 0; i < w; i++)
                        {
                            int at = ((y + j) * W + x + i) * 3;
                            double q = .114 * all[at] + .587 * all[at + 1] + .299 * all[at + 2];
                            b += q; bb += q * q; ab += q * shape[j * w + i];
                        }
                    double how = (ab - a * b / n) / Math.Sqrt(Math.Max(1, (aa - a * a / n) * (bb - b * b / n)));
                    if (how > best.How) best = (how, new RectangleF(x, y, w, h));
                }
        }
        if (best.How < .5) return null;
        float to = poster.Width / (float)W;
        return new RectangleF(best.At.X * to, best.At.Y * to, best.At.Width * to, best.At.Height * to);
    }

    private static byte[] Small(Bitmap b, RectangleF part, int w, int h)
    {
        using var s = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(s)) g.DrawImage(b, new RectangleF(0, 0, w, h), part, GraphicsUnit.Pixel);
        var bytes = Pixels(s);
        var o = new byte[w * h * 3];
        for (int i = 0; i < w * h; i++) (o[i * 3], o[i * 3 + 1], o[i * 3 + 2]) = (bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2]);
        return o;
    }

    private static byte[] Pixels(Bitmap b)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { var o = new byte[d.Stride * b.Height]; System.Runtime.InteropServices.Marshal.Copy(d.Scan0, o, 0, o.Length); return o; }
        finally { b.UnlockBits(d); }
    }

    /// <summary>The logo without the empty space around it; white when it is too dark to see.</summary>
    private static Bitmap? Trim(Bitmap? b, float upper)
    {
        if (b == null) return null;
        using (b)
        {
            int height = (int)(b.Height * 1f);
            var box = Box(b, height);
            if (box.IsEmpty) return null;
            if (upper < 1) box = Box(b, box.Top + (int)(box.Height * upper));
            var logo = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppArgb);
            var p = Pixels(b);
            long dark = 0, all = 0;
            for (int y = box.Top; y < box.Bottom; y++)
                for (int x = box.Left; x < box.Right; x++)
                {
                    int i = (y * b.Width + x) * 4;
                    if (p[i + 3] < 128) continue;
                    all++;
                    if (.114 * p[i] + .587 * p[i + 1] + .299 * p[i + 2] < 75) dark++;
                }
            using var g = Graphics.FromImage(logo);
            using var white = new ImageAttributes();
            if (all > 0 && dark > all * .6) white.SetColorMatrix(new ColorMatrix(new[] { new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 1, 0 }, new float[] { 1, 1, 1, 0, 1 } }));
            g.DrawImage(b, new Rectangle(0, 0, box.Width, box.Height), box.X, box.Y, box.Width, box.Height, GraphicsUnit.Pixel, white);
            return logo;
        }
    }

    private static Rectangle Box(Bitmap b, int bottom)
    {
        var p = Pixels(b);
        int x0 = b.Width, x1 = -1, y0 = b.Height, y1 = -1;
        for (int y = 0; y < Math.Min(bottom, b.Height); y++)
            for (int x = 0; x < b.Width; x++)
                if (p[(y * b.Width + x) * 4 + 3] > 40) (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y));
        return x1 < 0 ? Rectangle.Empty : new Rectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    /// <summary>Only the drawing above the name.</summary>
    private static Bitmap Sign(Bitmap logo)
    {
        var p = Pixels(logo);
        int at = Enumerable.Range((int)(logo.Height * .3), (int)(logo.Height * .3)).MinBy(y => Enumerable.Range(0, logo.Width).Sum(x => (int)p[(y * logo.Width + x) * 4 + 3]));
        var box = Box(logo, at);
        return logo.Clone(box, PixelFormat.Format32bppArgb);
    }

    /// <summary>As large as fits, with a soft shadow.</summary>
    private static void Place(Graphics g, Bitmap logo, float width, float height, float middle, bool shadow)
    {
        float scale = Math.Min(width / logo.Width, height / logo.Height), w = logo.Width * scale, h = logo.Height * scale;
        var to = new RectangleF((K - w) / 2, middle - h / 2, w, h);
        if (shadow)
        {
            // Small and stretched again: soft edges.
            using var few = new Bitmap(K / 4, K / 4, PixelFormat.Format32bppArgb);
            using (var f = ArtworkService.HighQuality(few))
            {
                using var black = new ImageAttributes();
                black.SetColorMatrix(new ColorMatrix(new[] { new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, .9f, 0 }, new float[] { 0, 0, 0, 0, 1 } }));
                f.DrawImage(logo, Rectangle.Round(new RectangleF(to.X / 4, to.Y / 4 + .5f, to.Width / 4, Math.Max(1, to.Height / 4))), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, black);
            }
            g.DrawImage(few, 0, 0, K, K);
        }
        g.DrawImage(logo, to);
    }

    internal static Bitmap Field(Color c)
    {
        static Color Mix(Color a, Color b, float t) => Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(b);
        using var fill = new LinearGradientBrush(new Rectangle(-1, -1, K + 2, K + 2), Mix(c, Color.White, .08f), Mix(c, Color.Black, .62f), 45f);
        g.FillRectangle(fill, 0, 0, K, K);
        return b;
    }

    /// <summary>The color there is most of among the clear ones.</summary>
    private static string Strong(Bitmap b)
    {
        var p = Small(b, new RectangleF(0, 0, b.Width, b.Height), 40, 40);
        var bins = new (double Weight, double R, double G, double B)[24];
        for (int i = 0; i < p.Length; i += 3)
        {
            var c = Color.FromArgb(p[i + 2], p[i + 1], p[i]);
            float light = c.GetBrightness(), s = c.GetSaturation() * (1 - Math.Abs(2 * light - 1));
            if (s < .15f) continue;
            ref var bin = ref bins[(int)(c.GetHue() / 15) % 24];
            bin = (bin.Weight + s, bin.R + c.R * s, bin.G + c.G * s, bin.B + c.B * s);
        }
        var best = bins.MaxBy(x => x.Weight);
        if (best.Weight < 8) return "#5b6472";
        double r = best.R / best.Weight, gr = best.G / best.Weight, bl = best.B / best.Weight, top = Math.Max(r, Math.Max(gr, bl)), up = Math.Clamp(190 / top, 1, 2.5);
        return ColorTranslator.ToHtml(Color.FromArgb((int)Math.Min(255, r * up), (int)Math.Min(255, gr * up), (int)Math.Min(255, bl * up)));
    }

    // ---------- the key as it is shown ----------

    /// <summary>With the rim that every key has, and the time played while the game runs.</summary>
    public static string Key(Bitmap picture, string? ring, string time)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(b))
        {
            bool rim = ring != null && !Block.Now.Bare;
            using (var inside = new Bitmap(K, K, PixelFormat.Format32bppArgb))
            {
                using (var i = ArtworkService.HighQuality(inside))
                {
                    // Within the rim, so nothing of the logo goes under it.
                    float at = rim ? Block.Edge + 2 : 0;
                    lock (picture) i.DrawImage(picture, at, at, K - 2 * at, K - 2 * at);
                }
                if (time.Length > 0)
                {
                    using var words = new Bitmap(K, K, PixelFormat.Format32bppArgb);
                    using (var i = ArtworkService.HighQuality(words))
                    {
                        i.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        using var font = new Font("Segoe UI Semibold", 25, GraphicsUnit.Pixel);
                        using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        i.DrawString(time, font, Brushes.White, new RectangleF(0, rim ? 11 : 5, K, 34), middle);
                    }
                    WordShadow.Lay(inside, words);
                }
                using var brush = new TextureBrush(inside);
                using var shape = Block.Shape(new RectangleF(0, 0, K, K), Block.Round);
                g.FillPath(brush, shape);
            }
            if (rim) Block.Rim(g, ColorTranslator.FromHtml(ring!));
        }
        return ArtworkService.DataUrl(b);
    }

    /// <summary>A game without art of its own: its icon on its color.</summary>
    public static Bitmap OnColor(Bitmap icon, string color)
    {
        var b = Field(ColorTranslator.FromHtml(color));
        using var g = ArtworkService.HighQuality(b);
        g.DrawImage(icon, 26, 26, 92, 92);
        return b;
    }
}
