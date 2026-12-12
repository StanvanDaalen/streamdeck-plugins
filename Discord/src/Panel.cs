using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DiscordControl;

/// <summary>
/// Look → Size. "Panel": the dial draws the same dark, rounded panel as the touch strip background (x 6-194, y 8-92 of each
/// 200x100 dial, inside a near-black rim) and keeps everything in it; with two calls it draws two panels with the same seam
/// as between two dials. "Full": the whole 200x100.
/// </summary>
internal static partial class Program
{
    // The corners of the panels in your touch strip background are about 6 px round.
    private const float PanelRadius = 6;
    private static readonly RectangleF OnePanel = new(6, 8, 188, 84);

    private static bool PanelSize(Ctx c) => DialSize.IsPanel(c.Settings);

    /// <summary>"Same look on" (this page, profile or everywhere) was used by this or another plugin: take it and draw again.</summary>
    private static async Task SharedSizeLoop()
    {
        DialSize.Logger = Store.Log;
        DialSize.Refresh();
        int known = DialSize.Version;
        while (Ws.State == System.Net.WebSockets.WebSocketState.Open)
        {
            await Task.Delay(2000);
            DialSize.Refresh();
            if (DialSize.Version == known) continue;
            known = DialSize.Version;
            await Locked(async () =>
            {
                foreach (var c in Contexts.Values)
                {
                    c.Sent.Clear();
                    await KeepDialId(c);
                }
                await RenderAll();
            });
        }
    }

    /// <summary>Where one or two tiles go: the panels, or the whole screen.</summary>
    private static RectangleF[] TileRects(Ctx c, int count)
    {
        if (PanelSize(c))
            return count == 1 ? new[] { new RectangleF(6, 8, 188, 84) } : new[] { new RectangleF(6, 8, 88, 84), new RectangleF(106, 8, 88, 84) };
        return count == 1 ? new[] { new RectangleF(0, 0, 200, 100) } : new[] { new RectangleF(0, 0, 98, 100), new RectangleF(102, 0, 98, 100) };
    }

    private static float TileRadius(Ctx c) => PanelSize(c) ? PanelRadius : 8;

    /// <summary>The rim and the recessed panels, drawn like the touch strip background so the seam between two panels looks real.</summary>
    private static void PanelBackdrop(Graphics g, RectangleF[] panels)
    {
        // The rim: a little lighter towards the top and bottom edges, as on the background.
        using (var rim = new LinearGradientBrush(new RectangleF(0, 0, 200, 100), Color.FromArgb(0x1D, 0x1D, 0x1D), Color.FromArgb(0x1D, 0x1D, 0x1D), 90f))
        {
            rim.InterpolationColors = new ColorBlend
            {
                Colors = new[] { Color.FromArgb(0x17, 0x17, 0x17), Color.FromArgb(0x20, 0x20, 0x20), Color.FromArgb(0x0C, 0x0C, 0x0C), Color.FromArgb(0x0C, 0x0C, 0x0C), Color.FromArgb(0x10, 0x10, 0x10) },
                Positions = new[] { 0f, 0.07f, 0.09f, 0.92f, 1f },
            };
            g.FillRectangle(rim, 0, 0, 200, 100);
        }
        foreach (var p in panels) RecessedPanel(g, p);
    }

    /// <summary>One panel: a dark edge, a light lip along the bottom and left, a shadow along the top and right, and a flat middle.</summary>
    private static void RecessedPanel(Graphics g, RectangleF p)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var edge = RoundRect(p.X - 1.5f, p.Y - 1, p.Width + 3, p.Height + 2, PanelRadius + 1))
        using (var dark = new SolidBrush(Color.FromArgb(0x05, 0x05, 0x05))) g.FillPath(dark, edge);
        using var path = RoundRect(p.X, p.Y, p.Width, p.Height, PanelRadius);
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

    /// <summary>A finished canvas as a PNG data URL. In Panel size only what lies inside the panel of your background is kept
    /// (rounded, transparent outside), so your real background shows around it; two tiles drew their own seam and stay as they are.
    /// Any canvas size works (the Discord cover is drawn at twice the size).</summary>
    private static string Png(Ctx c, Bitmap content)
    {
        bool own = c.DrewPanel;
        c.DrewPanel = false;
        var rings = c.Rings;
        c.Rings = null;
        if (own)
        {
            if (RingColor(c) == null) return DataUrl(content);
            using var copy = new Bitmap(content);
            using (var g = Graphics.FromImage(copy)) Ring(g, c, copy.Width / 200f, rings);
            return DataUrl(copy);
        }
        if (!PanelSize(c))
        {
            // Full: black wherever the dial draws nothing, so the background never shows through in odd places.
            using var black = new Bitmap(content.Width, content.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(black))
            {
                g.Clear(Color.Black);
                g.DrawImage(content, 0, 0, content.Width, content.Height);
                Ring(g, c, content.Width / 200f, rings);
            }
            return DataUrl(black);
        }
        using var framed = new Bitmap(content.Width, content.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(framed))
        {
            float k = content.Width / 200f;
            g.ScaleTransform(k, k);
            using var brush = new TextureBrush(content, WrapMode.Clamp);
            brush.ScaleTransform(1 / k, 1 / k);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundRect(OnePanel.X, OnePanel.Y, OnePanel.Width, OnePanel.Height, PanelRadius);
            g.FillPath(brush, path);
            g.ResetTransform();
            Ring(g, c, k, rings);
        }
        return DataUrl(framed);
    }

    /// <summary>Discord's own color, the color ring's default.</summary>
    private const string Blurple = "#5865F2";

    /// <summary>The color ring: Discord's color, one of your own, or none ("off").</summary>
    private static Color? RingColor(Ctx c)
    {
        var s = Str(c, "ring", "app");
        if (s == "off") return null;
        if (!System.Text.RegularExpressions.Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}$")) s = Blurple;
        return ColorTranslator.FromHtml(s);
    }

    /// <summary>Where the ring goes around the whole dial: the panel, or the whole screen.</summary>
    private static RectangleF RingRect(Ctx c) => PanelSize(c) ? OnePanel : new RectangleF(0, 0, 200, 100);

    /// <summary>A ring in the app's color just inside the edge, as the other plugins draw it: around the dial, or with two
    /// tiles one per tile, the chosen one at full strength and the other at 40%.</summary>
    private static void Ring(Graphics g, Ctx c, float k, List<(RectangleF Rect, bool Chosen)>? tiles)
    {
        if (RingColor(c) is not { } color) return;
        var state = g.Save();
        g.ResetTransform();
        g.ScaleTransform(k, k);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // On the same pixel grid as the tiles (drawn with HighQuality): with the default grid the ring sat half a pixel
        // right of and below them, leaving a dark seam on the right and bottom and the picture showing at the top left.
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float radius = TileRadius(c);
        var list = tiles ?? new List<(RectangleF, bool)> { (RingRect(c), true) };
        // Just the line, no glow: 2 px on the edge (its outer side a hair past it, so nothing of the picture shows outside).
        foreach (var (r, chosen) in list)
        {
            using var pen = new Pen(Color.FromArgb(chosen ? 255 : 102, color), 2f);
            using var path = RoundRect(r.X + 0.8f, r.Y + 0.8f, r.Width - 1.6f, r.Height - 1.6f, radius - 0.8f);
            g.DrawPath(pen, path);
        }
        g.Restore(state);
    }

    /// <summary>Two calls side by side: only the piece between the two tiles is drawn (the rim with the panel edges on both
    /// sides), so one panel of your background looks like two; everything else is your real background.</summary>
    private static void PanelSeam(Graphics g, RectangleF[] tiles)
    {
        // The real thing: the piece between your two left dials, taken from your own touch strip background.
        if (RealSeam() is { } real)
        {
            var mode = g.InterpolationMode;
            var offset = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(real, new RectangleF(tiles[0].Right - PanelRadius, 0, real.Width, 100));
            g.InterpolationMode = mode;
            g.PixelOffsetMode = offset;
            return;
        }
        // No background found: drawn to look like it.
        var state = g.Save();
        g.SetClip(new RectangleF(tiles[0].Right - PanelRadius, tiles[0].Y, tiles[1].X - tiles[0].Right + 2 * PanelRadius, tiles[0].Height));
        PanelBackdrop(g, tiles);
        g.Restore(state);
    }

    private static string DataUrl(Bitmap bmp)
    {
        using var output = new MemoryStream();
        bmp.Save(output, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(output.ToArray());
    }

    private static string? _blackImage;
    // Fully see-through (made here, so it is certainly empty).
    private static readonly string NoImage = MakeClear();

    private static string MakeClear()
    {
        using var bmp = new Bitmap(1, 1, PixelFormat.Format32bppArgb);
        bmp.SetPixel(0, 0, Color.Transparent);
        return DataUrl(bmp);
    }

    /// <summary>Behind the dial's own layout (not the call screens): black in Full, nothing in Panel.</summary>
    private static string LayoutBackground(Ctx c)
    {
        if (PanelSize(c)) return NoImage;
        if (_blackImage != null) return _blackImage;
        using var bmp = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.Black);
        return _blackImage = DataUrl(bmp);
    }

    /// <summary>Where Stream Deck keeps the profiles (the preview points it elsewhere).</summary>
    internal static string ProfilesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "ProfilesV3");
    private static Bitmap? _seam, _strip;

    /// <summary>Your whole touch strip background (800x100), or null when it is not found.</summary>
    private static Bitmap? RealStrip() { RealSeam(); return _strip; }
    private static DateTime _seamChecked;

    /// <summary>x 188-212 of the touch strip background of the profile with the Discord dial: the right edge of the first
    /// dial's panel, the 12 px between the dials and the left edge of the second. Looked up again every minute.</summary>
    private static Bitmap? RealSeam()
    {
        if (DateTime.UtcNow - _seamChecked < TimeSpan.FromMinutes(1)) return _seam;
        _seamChecked = DateTime.UtcNow;
        try
        {
            foreach (var profile in Directory.Exists(ProfilesRoot) ? Directory.GetDirectories(ProfilesRoot, "*.sdProfile") : Array.Empty<string>())
            {
                var manifest = Path.Combine(profile, "manifest.json");
                if (!File.Exists(manifest)) continue;
                if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifest))?["Backgrounds"]?["Encoder"]?.GetValue<string>() is not { Length: > 0 } rel) continue;
                var pages = Path.Combine(profile, "Profiles");
                if (!Directory.Exists(pages) || !Directory.GetFiles(pages, "manifest.json", SearchOption.AllDirectories)
                    .Any(f => File.ReadAllText(f).Contains("com.stan.discord.dial"))) continue;
                var file = Path.Combine(profile, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(file)) continue;
                using var original = new Bitmap(new MemoryStream(File.ReadAllBytes(file)));
                var strip = new Bitmap(800, 100, PixelFormat.Format32bppArgb);
                using (var sg = Graphics.FromImage(strip))
                {
                    sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    sg.DrawImage(original, new Rectangle(0, 0, 800, 100));
                }
                _strip?.Dispose();
                _strip = strip;
                float sx = 1, sy = 1;
                var seam = new Bitmap(24, 100, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(seam))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(strip, new Rectangle(0, 0, 24, 100), new RectangleF(188 * sx, 0, 24 * sx, 100 * sy), GraphicsUnit.Pixel);
                }
                _seam?.Dispose();
                return _seam = seam;
            }
        }
        catch (Exception e) { Store.Log("seam: " + e.Message); }
        return _seam;
    }

    /// <summary>The matching touch strip background: four dials, each with its panel (800x100, what Stream Deck asks for).</summary>
    private static Bitmap BackgroundStrip()
    {
        var bmp = new Bitmap(800, 100, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        for (int d = 0; d < 4; d++)
        {
            var state = g.Save();
            g.TranslateTransform(d * 200, 0);
            PanelBackdrop(g, new[] { OnePanel });
            g.Restore(state);
        }
        return bmp;
    }

    private static string BackgroundPreview()
    {
        using var bmp = BackgroundStrip();
        return DataUrl(bmp);
    }

    /// <summary>Saves the background in Pictures\Stream Deck and shows it in Explorer; returns where it went (null: it failed).</summary>
    private static string? SaveBackground()
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Stream Deck");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "Dial panels background.png");
            using (var bmp = BackgroundStrip()) bmp.Save(file, ImageFormat.Png);
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\"");
            return file;
        }
        catch (Exception e) { Store.Log("background: " + e.Message); return null; }
    }
}
