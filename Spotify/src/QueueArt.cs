using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace StanSpotify;

/// <summary>The queue on a dial: the next song with its cover, and the two after it below. The same calm green as the title keys.</summary>
internal static class QueueArt
{
    public sealed record Row(string Name, string Sub, string? Cover);

    private const int Scale = 2;
    /// <summary>The space between the color ring and what is in it, the same on every side.</summary>
    private const float Air = 8, Left = PanelArt.X + 2 + Air, Top = PanelArt.Y + 2 + Air, Right = 200 - Left, High = 100 - 2 * Top;
    private static readonly Dictionary<string, Bitmap?> Covers = new();
    private static readonly string Face = LyricsArt.Exists("Segoe UI Variable Display Semib") ? "Segoe UI Variable Display Semib" : "Segoe UI Semibold";

    public static string Draw(IReadOnlyList<Row> rows, string empty, bool panel, string look)
    {
        using var bmp = new Bitmap(200 * Scale, 100 * Scale, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.ScaleTransform(Scale, Scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            var whole = panel ? new RectangleF(PanelArt.X, PanelArt.Y, PanelArt.W, PanelArt.H) : new RectangleF(0, 0, 200, 100);
            using (var shape = PanelArt.Rounded(whole, panel ? PanelArt.Radius : 0.1f)) Block.FillGlow(g, shape, KeyArt.Green, whole);
            var soft = Block.Soft(KeyArt.Green);
            if (rows.Count == 0)
            {
                using var font = new Font(Face, 16, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(soft);
                var text = LyricsArt.Cut(g, empty, font, Right - Left);
                g.DrawString(text, font, brush, (200 - LyricsArt.Width(g, text, font)) / 2, 40, StringFormat.GenericTypographic);
                return Url(bmp);
            }
            if (look == "cover") One(g, rows, soft);
            else Three(g, rows, soft);
        }
        return Url(bmp);
    }

    private const float BandTop = 15, BandHigh = 36, RowHigh = 15, Gap = 2, BandLeft = 14, BandRight = 178, BarX = 182;

    /// <summary>
    /// The queue to scroll through, like the list of games on Game Volume: the chosen song in a band, the ones around it small,
    /// and beside it where you are. Gives the picture and where the band is, for a tap above or below it.
    /// </summary>
    public static (string Url, float Top, float Bottom) Scroll(IReadOnlyList<Row> all, int at, bool panel)
    {
        using var bmp = new Bitmap(200 * Scale, 100 * Scale, PixelFormat.Format32bppArgb);
        float bandTop = BandTop;
        using (var g = Graphics.FromImage(bmp))
        {
            g.ScaleTransform(Scale, Scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            const float big = 28, small = 13, middle = BandLeft + 4 + big / 2, text = BandLeft + 4 + big + 8;
            // The window only moves once the band would leave it, so the first song starts at the top.
            int first = Math.Clamp(at - 1, 0, Math.Max(0, all.Count - 3)), last = Math.Min(all.Count - 1, first + 2);
            float y = BandTop;
            for (int i = first; i <= last; i++)
            {
                if (i != at)
                {
                    Cover(g, all[i].Cover, new RectangleF(middle - small / 2, y + (RowHigh - small) / 2, small, small), 2, .6f);
                    Text(g, all[i].Name, 11.5f, Color.FromArgb(0x9A, 0x9A, 0x9A), text, y - .5f, BandRight);
                    y += RowHigh + Gap;
                    continue;
                }
                bandTop = y;
                using (var fill = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
                using (var band = PanelArt.Rounded(new RectangleF(BandLeft, y, BandRight - BandLeft, BandHigh), 9)) g.FillPath(fill, band);
                Cover(g, all[i].Cover, new RectangleF(BandLeft + 4, y + 4, big, big), 5);
                Text(g, all[i].Name, 14, Color.White, text, y + 1.5f, BandRight - 6);
                Text(g, all[i].Sub, 11.5f, Block.Soft(KeyArt.Green), text, y + 18.5f, BandRight - 6);
                y += BandHigh + Gap;
            }
            if (all.Count > 1)
            {
                const float high = 100 - 2 * BandTop;
                float h = Math.Max(8, high / all.Count);
                using var track = new SolidBrush(Color.FromArgb(40, 255, 255, 255));
                using (var path = PanelArt.Rounded(new RectangleF(BarX, BandTop, 3, high), 1.5f)) g.FillPath(track, path);
                using (var path = PanelArt.Rounded(new RectangleF(BarX, BandTop + (high - h) * at / (all.Count - 1), 3, h), 1.5f)) g.FillPath(Brushes.White, path);
            }
        }
        return (Url(bmp), bandTop, bandTop + BandHigh);
    }

    /// <summary>The next song with a cover as high as the panel, and below a line the one after it.</summary>
    private static void One(Graphics g, IReadOnlyList<Row> rows, Color soft)
    {
        const float text = Left + High + 10;
        Cover(g, rows[0].Cover, new RectangleF(Left, Top, High, High), 5);
        Text(g, rows[0].Name, 16, Color.White, text, Top - 1, Right);
        Text(g, rows[0].Sub, 13, soft, text, Top + 18, Right);
        if (rows.Count < 2) return;
        using (var line = new SolidBrush(Color.FromArgb(45, 255, 255, 255))) g.FillRectangle(line, text, Top + 38.5f, Right - text, 1);
        Text(g, rows[1].Name, 12.5f, Color.FromArgb(200, 255, 255, 255), text, Top + 47, Right);
    }

    /// <summary>Three covers beside each other with their titles.</summary>
    private static void Three(Graphics g, IReadOnlyList<Row> rows, Color soft)
    {
        const float side = 48, step = (Right - Left - side) / 2;
        for (int i = 0; i < rows.Count; i++)
        {
            float x = Left + i * step;
            Cover(g, rows[i].Cover, new RectangleF(x, Top, side, side), 4);
            using var font = new Font(Face, 11, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(i == 0 ? Color.White : Color.FromArgb(190, 255, 255, 255));
            const float room = side + 7;
            var name = LyricsArt.Cut(g, rows[i].Name, font, room);
            float w = LyricsArt.Width(g, name, font);
            g.DrawString(name, font, brush, x + (side - w) / 2, Top + side + 4, StringFormat.GenericTypographic);
        }
    }

    private static float Text(Graphics g, string s, float size, Color c, float x, float y, float right)
    {
        using var font = new Font(Face, size, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(c);
        s = LyricsArt.Cut(g, s, font, right - x);
        g.DrawString(s, font, brush, x, y, StringFormat.GenericTypographic);
        return x + LyricsArt.Width(g, s, font);
    }

    private static void Cover(Graphics g, string? url, RectangleF r, float radius, float strength = 1)
    {
        using var shape = PanelArt.Rounded(r, radius);
        if (Picture(url) is not { } cover)
        {
            using var none = new SolidBrush(Color.FromArgb(40, 255, 255, 255));
            g.FillPath(none, shape);
            return;
        }
        // Drawn first and then used as paint: smooth corners.
        int side = (int)(r.Width * Scale);
        using var one = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using (var c = Graphics.FromImage(one))
        {
            c.InterpolationMode = InterpolationMode.HighQualityBicubic;
            c.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var edge = new ImageAttributes();
            edge.SetWrapMode(WrapMode.TileFlipXY);
            edge.SetColorMatrix(new ColorMatrix { Matrix33 = strength });
            int cut = cover.Width / 24; // the picture has round corners of its own
            c.DrawImage(cover, new Rectangle(0, 0, side, side), cut, cut, cover.Width - 2 * cut, cover.Height - 2 * cut, GraphicsUnit.Pixel, edge);
        }
        using var paint = new TextureBrush(one, WrapMode.Clamp);
        paint.TranslateTransform(r.X, r.Y);
        paint.ScaleTransform(1f / Scale, 1f / Scale);
        g.FillPath(paint, shape);
    }

    private static Bitmap? Picture(string? url)
    {
        if (url == null || !url.StartsWith("data:image/png", StringComparison.Ordinal)) return null;
        if (Covers.TryGetValue(url, out var known)) return known;
        if (Covers.Count > 40) { foreach (var b in Covers.Values) b?.Dispose(); Covers.Clear(); }
        try { using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])); using var b = new Bitmap(ms); return Covers[url] = new Bitmap(b); }
        catch (ArgumentException) { return Covers[url] = null; }
    }

    private static string Url(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }
}
