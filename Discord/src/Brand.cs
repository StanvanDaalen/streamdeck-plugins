using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DiscordControl;

/// <summary>
/// Discord's own logo in white, taken from the Discord on this PC. The plugin ships without it: its pictures in Stream Deck's list
/// (and on keys about Discord itself) are a plain chat icon until this has run. Without Discord they stay that way.
/// </summary>
internal static class Brand
{
    private static readonly Dictionary<int, string?> Urls = new();

    /// <summary>The figure in the middle of Discord's icon, in white on nothing; null without a Discord that has a large icon.</summary>
    private static Bitmap? Logo()
    {
        // Another folder for tests.
        var local = Environment.GetEnvironmentVariable("STAN_DISCORD_APP") is { Length: > 0 } test ? test : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var folder in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
        {
            var file = Path.Combine(local, folder, "app.ico");
            if (!File.Exists(file)) continue;
            try
            {
                using var bmp = Largest(File.ReadAllBytes(file));
                if (bmp != null && Figure(bmp) is { } figure) return figure;
            }
            catch (Exception e) { Store.Log("logo: " + e.Message); }
        }
        return null;
    }

    /// <summary>The 256-pixel picture in an .ico file; .NET's own Icon stops at the 48-pixel one.</summary>
    private static Bitmap? Largest(byte[] ico)
    {
        for (int i = 0, n = BitConverter.ToUInt16(ico, 4); i < n; i++)
        {
            int entry = 6 + 16 * i, at = BitConverter.ToInt32(ico, entry + 12);
            if (ico[entry] != 0) continue; // 0 stands for 256
            if (ico[at] == 0x89) { using var ms = new MemoryStream(ico, at, BitConverter.ToInt32(ico, entry + 8)); using var png = new Bitmap(ms); return new Bitmap(png); }
            if (BitConverter.ToUInt16(ico, at + 14) != 32) continue;
            // Plain pixels, from the bottom row up.
            int size = BitConverter.ToInt32(ico, at + 4), from = at + BitConverter.ToInt32(ico, at);
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            for (int y = 0; y < size; y++) System.Runtime.InteropServices.Marshal.Copy(ico, from + (size - 1 - y) * size * 4, data.Scan0 + y * data.Stride, size * 4);
            bmp.UnlockBits(data);
            return bmp;
        }
        return null;
    }

    /// <summary>What is white on the icon's colored background, cut to its edges. Null when that does not look like the logo.</summary>
    private static Bitmap? Figure(Bitmap icon)
    {
        int w = icon.Width, h = icon.Height;
        if (w < 128) return null;
        var back = icon.GetPixel(w / 2, h / 14);
        float r = 255 - back.R, g = 255 - back.G, b = 255 - back.B, length = r * r + g * g + b * b;
        if (back.A < 200 || length < 10000) return null;
        var white = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        int x0 = w, y0 = h, x1 = 0, y1 = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = icon.GetPixel(x, y);
                // How far this pixel is from the background's color to white. The outer edge is see-through, not part of the figure.
                float t = c.A < 250 ? 0 : ((c.R - back.R) * r + (c.G - back.G) * g + (c.B - back.B) * b) / length;
                int a = (int)(255 * Math.Clamp((t - 0.03f) / 0.94f, 0, 1));
                white.SetPixel(x, y, Color.FromArgb(a, 255, 255, 255));
                if (a > 100) { x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); }
            }
        using (white)
        {
            float cw = x1 - x0 + 1, ch = y1 - y0 + 1;
            if (cw < w * 0.4f || cw > w * 0.95f || cw / ch is < 1 or > 1.7f) return null;
            return white.Clone(new Rectangle(x0, y0, (int)cw, (int)ch), PixelFormat.Format32bppArgb);
        }
    }

    /// <summary>The logo in a color, as a PNG data URL for on a key; null without one.</summary>
    public static string? Url(Color color)
    {
        lock (Urls)
        {
            if (Urls.TryGetValue(color.ToArgb(), out var known)) return known;
            using var logo = Logo();
            if (logo == null) return Urls[color.ToArgb()] = null;
            using var bmp = new Bitmap(192, 192, PixelFormat.Format32bppArgb);
            using (var g = Smooth(bmp)) Draw(g, logo, new RectangleF(0, 0, 192, 192), color);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return Urls[color.ToArgb()] = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
    }

    /// <summary>Puts the logo in the plugin's own pictures (installed copy only). Stream Deck reads those when it starts. Returns how many changed.</summary>
    public static int Write(string images)
    {
        using var logo = Logo();
        if (logo == null) return 0;
        using var s = new Bitmap(new MemoryStream(File.ReadAllBytes(Path.Combine(images, "icons", "s.png"))));
        int changed = 0;
        foreach (var (name, size, mark) in new[] { ("category", 28, true), ("plugin", 72, true), ("action-dial", 20, false), ("key-dial", 72, false) })
            foreach (int scale in new[] { 1, 2 })
            {
                int n = size * scale;
                using var bmp = new Bitmap(n, n, PixelFormat.Format32bppArgb);
                using (var g = Smooth(bmp))
                {
                    if (mark)
                    {
                        // The S of Stan's plugins in the corner, with a gap around it, as on the others.
                        float edge = name == "plugin" ? n * 0.1f : 0, room = n - 2 * edge;
                        Draw(g, logo, new RectangleF(edge, edge - room * 0.09f, room * 0.8f, room * 0.8f), Color.White);
                        var corner = new RectangleF(edge + room * 0.68f, edge + room * 0.69f, room * 0.32f, room * 0.31f);
                        g.CompositingMode = CompositingMode.SourceCopy;
                        using (var gap = new SolidBrush(Color.Transparent)) g.FillRectangle(gap, RectangleF.Inflate(corner, room * 0.05f, room * 0.05f));
                        g.CompositingMode = CompositingMode.SourceOver;
                        g.DrawImage(s, corner);
                    }
                    else
                    {
                        float d = name == "key-dial" ? n * 0.56f : n * 0.96f;
                        Draw(g, logo, new RectangleF((n - d) / 2, (n - d) / 2, d, d), Color.White);
                    }
                }
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                var file = Path.Combine(images, name + (scale == 2 ? "@2x" : "") + ".png");
                if (File.Exists(file) && File.ReadAllBytes(file).AsSpan().SequenceEqual(ms.ToArray())) continue;
                File.WriteAllBytes(file, ms.ToArray());
                changed++;
            }
        return changed;
    }

    private static Graphics Smooth(Bitmap bmp)
    {
        var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        return g;
    }

    /// <summary>As large as fits in the box, in the middle of it.</summary>
    private static void Draw(Graphics g, Bitmap logo, RectangleF box, Color color)
    {
        float k = Math.Min(box.Width / logo.Width, box.Height / logo.Height), w = logo.Width * k, h = logo.Height * k;
        using var look = new ImageAttributes();
        look.SetColorMatrix(new ColorMatrix([[0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 1, 0], [color.R / 255f, color.G / 255f, color.B / 255f, 0, 1]]));
        PointF at = new(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2);
        g.DrawImage(logo, [at, new(at.X + w, at.Y), new(at.X, at.Y + h)], new RectangleF(0, 0, logo.Width, logo.Height), GraphicsUnit.Pixel, look);
    }
}
