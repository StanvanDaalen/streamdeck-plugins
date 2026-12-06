using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace GameVolume;

/// <summary>
/// "Size: Panel | Full" in a dial's Look settings. Panel keeps the dial inside the dark rounded panel each dial
/// has on the touch-strip background (x 6–194, y 8–92 of the 200x100 screen, corners of 6 px): a picture that
/// would fill the whole screen (album cover, app background, "not running" cover) is cut to that rounded panel,
/// so the background's frame stays visible around it. Full uses the whole screen, as before.
/// Shared by Volume &amp; Launcher, Better Spotify Dial and Console for OBS (linked into their projects).
/// </summary>
internal static class PanelArt
{
    public const string SettingKey = "size";
    public const float X = 6, Y = 8, W = 188, H = 84, Radius = 6;

    /// <summary>Panel unless the dial was set to Full.</summary>
    public static bool IsPanel(string? size) => size != "full";

    private static readonly Dictionary<string, string> Cache = new();

    /// <summary>
    /// The picture for a layout item at <paramref name="item"/> (in screen pixels), cut to the panel.
    /// <paramref name="fill"/> paints under the picture first (black for a cover whose layout used a black
    /// background). Accepts a data URL (PNG, JPEG, SVG) or a file path relative to <paramref name="baseDir"/>.
    /// Returns the original value when it cannot be read.
    /// </summary>
    public static string? Cut(string? image, Rectangle item, string baseDir, Color? fill = null)
    {
        if (image == null && fill == null) return null;
        var key = $"{item}|{fill?.ToArgb()}|{image}";
        lock (Cache)
            if (Cache.TryGetValue(key, out var hit)) return hit;
        string? result;
        try { result = Render(image, item, baseDir, fill); }
        catch (Exception e) { Log($"panel art: {e.Message}"); result = image; }
        lock (Cache)
        {
            if (Cache.Count > 48) Cache.Clear(); // covers change with every song: keep only recent ones
            Cache[key] = result ?? "";
        }
        return result;
    }

    /// <summary>The same picture on the whole item, with <paramref name="fill"/> under it (Full size).</summary>
    public static string? Flatten(string? image, Rectangle item, string baseDir, Color fill)
    {
        var key = $"flat|{item}|{fill.ToArgb()}|{image}";
        lock (Cache)
            if (Cache.TryGetValue(key, out var hit)) return hit;
        string? result;
        try { result = Render(image, item, baseDir, fill, cut: false); }
        catch (Exception e) { Log($"panel art: {e.Message}"); result = image; }
        lock (Cache) Cache[key] = result ?? "";
        return result;
    }

    private static string? Render(string? image, Rectangle item, string baseDir, Color? fill, bool cut = true)
    {
        using var src = image == null ? null : Load(image, item, baseDir);
        if (image != null && src == null) return image;
        const int scale = 2; // a little sharper corners; Stream Deck scales it to the item
        int w = item.Width * scale, h = item.Height * scale;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (fill is { } f) g.Clear(f);
            if (src != null) g.DrawImage(src, new Rectangle(0, 0, w, h));
        }
        if (cut) Mask(bmp, item, scale);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>Makes everything outside the rounded panel transparent (smooth edge).</summary>
    private static void Mask(Bitmap bmp, Rectangle item, int scale)
    {
        int w = bmp.Width, h = bmp.Height;
        using var mask = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(mask))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            using var path = Rounded(new RectangleF((X - item.X) * scale, (Y - item.Y) * scale, W * scale, H * scale), Radius * scale);
            g.FillPath(Brushes.White, path);
        }
        var rect = new Rectangle(0, 0, w, h);
        var pd = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var md = mask.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var px = new int[w * h];
            var mk = new int[w * h];
            Marshal.Copy(pd.Scan0, px, 0, px.Length);
            Marshal.Copy(md.Scan0, mk, 0, mk.Length);
            for (int i = 0; i < px.Length; i++)
            {
                uint m = (uint)mk[i] >> 24;
                if (m == 255) continue;
                uint p = (uint)px[i];
                uint a = (p >> 24) * m / 255;
                px[i] = (int)((a << 24) | (p & 0xFFFFFF));
            }
            Marshal.Copy(px, 0, pd.Scan0, px.Length);
        }
        finally { bmp.UnlockBits(pd); mask.UnlockBits(md); }
    }

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static Bitmap? Load(string image, Rectangle item, string baseDir)
    {
        int w = item.Width * 2, h = item.Height * 2;
        if (image.StartsWith("data:", StringComparison.Ordinal))
        {
            int comma = image.IndexOf(',');
            if (comma < 0) return null;
            var head = image[..comma];
            var body = image[(comma + 1)..];
            if (head.Contains("svg", StringComparison.OrdinalIgnoreCase))
            {
                var text = head.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                    ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(body))
                    : Uri.UnescapeDataString(body);
                return Svg.SvgDocument.FromSvg<Svg.SvgDocument>(text).Draw(w, h);
            }
            using var ms = new MemoryStream(Convert.FromBase64String(body));
            using var b = new Bitmap(ms);
            return new Bitmap(b);
        }
        var path = Path.IsPathRooted(image) ? image : Path.Combine(baseDir, image);
        if (!File.Exists(path)) return null;
        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return Svg.SvgDocument.Open<Svg.SvgDocument>(path).Draw(w, h);
        using (var b = new Bitmap(path)) return new Bitmap(b);
    }

    // ---------- Color ring (Look → Color ring), the same in every plugin and in Discord Control ----------

    /// <summary>The setting: "app" (the app's own color, the default), "off" or "#RRGGBB".</summary>
    public const string RingKey = "ring";

    /// <summary>The ring's color for a dial: null when off; your own color; else <paramref name="appColor"/> (null: no ring).</summary>
    public static string? RingColor(string? setting, string? appColor)
    {
        if (setting == "off") return null;
        if (setting is { Length: 7 } own && own[0] == '#') return own;
        return appColor;
    }

    /// <summary>
    /// A ring on the very edge of <paramref name="r"/> (dial pixels) with its rounded shape: a 2 px line in the color,
    /// no glow, its outer side a hair past the edge so nothing of the picture shows outside it. A tile not chosen gets it at 40%.
    /// </summary>
    public static void DrawRing(Graphics g, RectangleF r, float radius, Color color, float opacity = 1f)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var line = new RectangleF(r.X + 0.8f, r.Y + 0.8f, r.Width - 1.6f, r.Height - 1.6f);
        using var path = Rounded(line, Math.Max(1, radius - 0.8f));
        using var pen = new Pen(Color.FromArgb((int)(255 * opacity), color), 2f) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
        g.SmoothingMode = smoothing;
    }

    private static readonly Dictionary<string, string> Rings = new();

    /// <summary>A 1x1 transparent PNG.</summary>
    private const string NoRing = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGBgAAAABQABpfZFQAAAAABJRU5ErkJggg==";

    /// <summary>The ring as a picture for a full-screen layout item (400x200, twice the screen): around the panel (Size
    /// Panel, radius 6) or the whole screen (Full, radius 8). A transparent picture when <paramref name="color"/> is null:
    /// an empty value would leave the last ring standing on the dial.</summary>
    public static string Ring(string? color, bool panel, float opacity = 1f)
    {
        if (color == null) return NoRing;
        var key = $"{color}|{panel}|{opacity:0.00}";
        lock (Rings) if (Rings.TryGetValue(key, out var hit)) return hit;
        string url;
        try
        {
            var c = ColorTranslator.FromHtml(color);
            using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.ScaleTransform(2, 2);
                if (panel) DrawRing(g, new RectangleF(X, Y, W, H), Radius, c, opacity);
                else DrawRing(g, new RectangleF(0, 0, 200, 100), 8, c, opacity);
            }
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception e) { Log("ring: " + e.Message); url = ""; }
        lock (Rings) { if (Rings.Count > 32) Rings.Clear(); Rings[key] = url; }
        return url;
    }

    private static readonly Dictionary<string, (DateTime At, Bitmap? Seam)> Seams = new();

    /// <summary>
    /// The piece of your touch strip background between the first two dials (x 188-212 of 800): the right edge of one
    /// panel, the rim between the dials and the left edge of the next, 24x100. Drawn between two tiles on one dial, it
    /// makes one panel look like two, as Discord Control does. Taken from the profile that holds an action whose UUID
    /// starts with <paramref name="actionPrefix"/>; looked up again every minute; null without a background.
    /// </summary>
    public static Bitmap? Seam(string actionPrefix)
    {
        lock (Seams)
        {
            if (Seams.TryGetValue(actionPrefix, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(1)) return known.Seam;
            Bitmap? seam = known.Seam;
            try
            {
                var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "ProfilesV3");
                foreach (var profile in Directory.Exists(root) ? Directory.GetDirectories(root, "*.sdProfile") : Array.Empty<string>())
                {
                    var manifest = Path.Combine(profile, "manifest.json");
                    if (!File.Exists(manifest)) continue;
                    if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifest))?["Backgrounds"]?["Encoder"]?.GetValue<string>() is not { Length: > 0 } rel) continue;
                    var pages = Path.Combine(profile, "Profiles");
                    if (!Directory.Exists(pages) || !Directory.GetFiles(pages, "manifest.json", SearchOption.AllDirectories)
                        .Any(f => File.ReadAllText(f).Contains(actionPrefix))) continue;
                    var file = Path.Combine(profile, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(file)) continue;
                    using var original = new Bitmap(new MemoryStream(File.ReadAllBytes(file)));
                    var piece = new Bitmap(24, 100, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(piece))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        float sx = original.Width / 800f, sy = original.Height / 100f;
                        g.DrawImage(original, new Rectangle(0, 0, 24, 100), new RectangleF(188 * sx, 0, 24 * sx, 100 * sy), GraphicsUnit.Pixel);
                    }
                    seam = piece;
                    break;
                }
            }
            catch (Exception e) { Log("seam: " + e.Message); }
            Seams[actionPrefix] = (DateTime.UtcNow, seam);
            return seam;
        }
    }

    /// <summary>Set by the plugin that links this file, so problems end up in its own log.</summary>
    public static Action<string> Log { get; set; } = _ => { };

    /// <summary>For checking without a Stream Deck: the dial on a copy of the touch-strip background.</summary>
    public static Bitmap OnStrip(Bitmap dial, Bitmap? strip)
    {
        var sheet = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(sheet);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Color.FromArgb(20, 20, 20));
        if (strip != null) g.DrawImage(strip, new Rectangle(0, 0, 200, 100), new Rectangle(0, 0, 200, 100), GraphicsUnit.Pixel);
        g.DrawImage(dial, new Rectangle(0, 0, 200, 100));
        return sheet;
    }
}
