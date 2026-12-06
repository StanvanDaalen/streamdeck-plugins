using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace GameVolume;

/// <summary>
/// "Size: Panel | Full" in a dial's Look settings, the same as in Discord Control (Discord/src/Panel.cs: keep the
/// look in step). Panel: the dial draws its own dark, recessed, rounded panel (x 6–194, y 8–92 of the 200x100 screen,
/// corners of 10 px) inside a near-black rim, over the whole screen, so it looks the same on any touch-strip
/// background; a picture that would fill the screen (album cover, app background, "not running" cover) is cut to
/// that panel. Full uses the whole screen, as before.
/// Shared by Volume &amp; Launcher, Better Spotify Dial, PlayStation 5 for OBS and Scarlett Switch (linked in).
/// </summary>
internal static class PanelArt
{
    public const string SettingKey = "size";
    public const float X = 6, Y = 8, W = 188, H = 84, Radius = 10;
    /// <summary>Layout key of the panel layer (lowest item, full screen) in layouts without a full-screen picture.</summary>
    public const string LayerKey = "panel";

    /// <summary>Panel unless the dial was set to Full.</summary>
    public static bool IsPanel(string? size) => size != "full";

    private static readonly Dictionary<string, string> Cache = new();

    /// <summary>
    /// The picture for a layout item at <paramref name="item"/> (in screen pixels), cut to the panel.
    /// <paramref name="fill"/> paints under the picture first (black for a cover whose layout used a black
    /// background). <paramref name="onPanel"/>: the rim and panel under it, so the result covers the whole item
    /// (for the lowest, full-screen item); otherwise everything outside the panel is transparent (for a layer
    /// above, such as the dark base under the volume). Accepts a data URL (PNG, JPEG, SVG) or a file path relative
    /// to <paramref name="baseDir"/>. Returns the original value when it cannot be read.
    /// </summary>
    public static string? Cut(string? image, Rectangle item, string baseDir, Color? fill = null, bool onPanel = true)
    {
        if (image == null && fill == null && !onPanel) return null;
        var key = $"{item}|{fill?.ToArgb()}|{onPanel}|{image}";
        lock (Cache)
            if (Cache.TryGetValue(key, out var hit)) return hit;
        string? result;
        try { result = Render(image, item, baseDir, fill, cut: true, onPanel: onPanel); }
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

    /// <summary>The panel layer alone: rim and recessed panel, for dials whose own items stay inside the panel.</summary>
    public static string Layer() => Cut(null, new Rectangle(0, 0, 200, 100), "", null, onPanel: true)!;

    private static string? Render(string? image, Rectangle item, string baseDir, Color? fill, bool cut = true, bool onPanel = false)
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
        if (onPanel)
        {
            using var under = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(under))
            {
                g.ScaleTransform(scale, scale);
                g.TranslateTransform(-item.X, -item.Y);
                Backdrop(g);
                g.ResetTransform();
                g.DrawImage(bmp, new Rectangle(0, 0, w, h));
            }
            return Png(under);
        }
        return Png(bmp);
    }

    private static string Png(Bitmap bmp)
    {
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

    /// <summary>The rim and the recessed panel of one 200x100 dial (as Discord Control's PanelBackdrop).</summary>
    public static void Backdrop(Graphics g)
    {
        // The rim: a little lighter towards the top and bottom edges, as on the touch-strip background.
        using (var rim = new LinearGradientBrush(new RectangleF(0, 0, 200, 100), Color.FromArgb(0x1D, 0x1D, 0x1D), Color.FromArgb(0x1D, 0x1D, 0x1D), 90f))
        {
            rim.InterpolationColors = new ColorBlend
            {
                Colors = new[] { Color.FromArgb(0x17, 0x17, 0x17), Color.FromArgb(0x20, 0x20, 0x20), Color.FromArgb(0x0C, 0x0C, 0x0C), Color.FromArgb(0x0C, 0x0C, 0x0C), Color.FromArgb(0x10, 0x10, 0x10) },
                Positions = new[] { 0f, 0.07f, 0.09f, 0.92f, 1f },
            };
            g.FillRectangle(rim, 0, 0, 200, 100);
        }
        RecessedPanel(g, new RectangleF(X, Y, W, H));
    }

    /// <summary>One panel: a dark edge, a light lip along the bottom and left, a shadow along the top and right, and a flat middle.</summary>
    private static void RecessedPanel(Graphics g, RectangleF p)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var edge = Rounded(new RectangleF(p.X - 1.5f, p.Y - 1, p.Width + 3, p.Height + 2), Radius + 1))
        using (var dark = new SolidBrush(Color.FromArgb(0x05, 0x05, 0x05))) g.FillPath(dark, edge);
        using var path = Rounded(p, Radius);
        using (var fill = new SolidBrush(Color.FromArgb(0x14, 0x14, 0x14))) g.FillPath(fill, path);
        var state = g.Save();
        g.SetClip(path, CombineMode.Intersect);
        void Fade(RectangleF r, Color from, float angle)
        {
            using var b = new LinearGradientBrush(new RectangleF(r.X - 0.5f, r.Y - 0.5f, r.Width + 1, r.Height + 1), from, Color.FromArgb(0, from), angle);
            g.FillRectangle(b, r);
        }
        Fade(new RectangleF(p.X, p.Y, p.Width, 10), Color.FromArgb(0x04, 0x04, 0x04), 90f);                 // top: shadow
        Fade(new RectangleF(p.X, p.Bottom - 11, p.Width, 11), Color.FromArgb(0x1E, 0x1E, 0x1E), 270f);      // bottom: light lip
        Fade(new RectangleF(p.X, p.Y, 11, p.Height), Color.FromArgb(0x1D, 0x1D, 0x1D), 0f);                 // left: light lip
        Fade(new RectangleF(p.Right - 10, p.Y, 10, p.Height), Color.FromArgb(0x05, 0x05, 0x05), 180f);      // right: shadow
        g.Restore(state);
        g.SmoothingMode = smoothing;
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

    /// <summary>Set by the plugin that links this file, so problems end up in its own log.</summary>
    public static Action<string> Log { get; set; } = _ => { };
}
