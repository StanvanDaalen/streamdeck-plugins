using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace Pages;

internal static class Art
{
    private const int K = Block.Side;
    private static readonly Color Tile = ColorTranslator.FromHtml("#34373e");
    private static readonly Dictionary<string, (DateTime Of, Bitmap? Picture)> Icons = new();

    /// <summary>A grey key with its icon, or one in the color of its page.</summary>
    public static string Page(string icon, int page, Color? lit, string name = "")
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using (var tile = Block.Shape(new RectangleF(0, 0, K, K), Block.Round))
            {
                using var fill = new SolidBrush(lit ?? Tile);
                g.FillPath(fill, tile);
            }
            if (name.Length > 0)
            {
                using var small = new Font("Segoe UI Semibold", 30, GraphicsUnit.Pixel);
                using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(name, small, Brushes.White, new RectangleF(4, 0, K - 8, K), center);
            }
            else if (Picture(icon) is { } picture)
            {
                float scale = Math.Min(K / (float)picture.Width, K / (float)picture.Height), w = picture.Width * scale, h = picture.Height * scale;
                g.DrawImage(picture, (K - w) / 2, (K - h) / 2, w, h);
            }
            else
            {
                using var font = new Font("Segoe UI Semibold", 62, GraphicsUnit.Pixel);
                using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(page.ToString(), font, Brushes.White, new RectangleF(0, 0, K, K), middle);
            }
        }
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>Your own picture, the size of a key; a name without a folder is one in %APPDATA%\StanPages.</summary>
    private static Bitmap? Picture(string icon)
    {
        if (icon.Length == 0) return null;
        try
        {
            var path = Path.IsPathRooted(icon) ? icon : Path.Combine(Log.Dir, icon + ".png");
            var of = File.GetLastWriteTimeUtc(path);
            if (Icons.TryGetValue(icon, out var known) && known.Of == of) return known.Picture;
            using var from = File.Exists(path) ? new Bitmap(new MemoryStream(File.ReadAllBytes(path))) : null;
            var picture = from == null ? null : new Bitmap(from);
            Icons[icon] = (of, picture);
            return picture;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { Log.Write("icon: " + e.Message); return null; }
    }

    /// <summary>The keys of the row with the pages, as Stream Deck itself shows them until the plugin has drawn: with their icon instead of black.</summary>
    public static readonly (string Icon, string Color)[] Row = { ("main", "#7b8495"), ("games", "#e06a12"), ("series", "#b98a1f"), ("music", "#169c45"), ("f1", "#d10a00"), ("stream", "#8a35d6"), ("pc", "#2f6fdc") };

    public static void WriteRow(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var (icon, color) in Row)
            foreach (bool lit in new[] { false, true })
            {
                var png = Convert.FromBase64String(Page("n." + icon, 1, lit ? ColorTranslator.FromHtml(color) : null).Split(',')[1]);
                File.WriteAllBytes(Path.Combine(dir, icon + (lit ? "-lit" : "") + "@2x.png"), png);
                using var big = new Bitmap(new MemoryStream(png)); using var small = new Bitmap(72, 72, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(big, 0, 0, 72, 72); }
                small.Save(Path.Combine(dir, icon + (lit ? "-lit" : "") + ".png"), ImageFormat.Png);
            }
    }

    public static void Write(string dir)
    {
        const string stack = "<path d='M8 4h10a2 2 0 0 1 2 2v10'/><rect x='4' y='8' width='12' height='12' rx='2'/>";
        string Svg(int size, string box, string back) => $"<svg xmlns='http://www.w3.org/2000/svg' width='{size}' height='{size}' viewBox='{box}'>{back}<g fill='none' stroke='#fff' stroke-width='1.8' stroke-linejoin='round' stroke-linecap='round'>{stack}</g></svg>";
        File.WriteAllText(Path.Combine(dir, "page.svg"), Svg(20, "0 0 24 24", ""));
        File.WriteAllText(Path.Combine(dir, "category.svg"), Svg(28, "0 0 24 24", ""));
        File.WriteAllText(Path.Combine(dir, "key.svg"), "<svg xmlns='http://www.w3.org/2000/svg' width='144' height='144'><rect width='144' height='144' rx='20' fill='#34373e'/></svg>");
        using var b = new Bitmap(256, 256, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(256 / 144f, 256 / 144f);
            using (var tile = Block.Shape(new RectangleF(0, 0, K, K), Block.Round)) using (var fill = new SolidBrush(Tile)) g.FillPath(fill, tile);
            g.TranslateTransform(30, 30);
            g.ScaleTransform(3.5f, 3.5f);
            using var pen = new Pen(Color.White, 1.8f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var box = Block.Shape(new RectangleF(4, 8, 12, 12), 2);
            g.DrawPath(pen, box);
            g.DrawLines(pen, new[] { new PointF(8, 4), new PointF(20, 4), new PointF(20, 16) });
        }
        b.Save(Path.Combine(dir, "plugin.png"), ImageFormat.Png);
    }
}
