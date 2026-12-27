using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using GameVolume;

namespace ScarlettSwitch;

/// <summary>
/// The frames of a switch on the dial, made from the pictures the looks draw at rest: the light that moves from one
/// tile to the other (Side by side, Tiles), the logo changing in the glow (Picture), or one icon
/// sliding past the other (Player, Classic).
/// "side" is 0 for the headphones, 1 for the speakers.
/// </summary>
internal static class DialArt
{
    /// <summary>The two tiles in dial pixels, <paramref name="up"/> 0 at rest and 1 while turning; the same as PictureArt.Tiles draws them.</summary>
    public static (RectangleF Left, RectangleF Right, float Radius) TileRects(bool full, float up)
    {
        up = Math.Clamp(up, 0f, 1f);
        float ease = up * up * (3 - 2 * up);
        return full
            ? (Mix(new(0, 0, 98, 100), new(4, 4, 94, 54), ease), Mix(new(102, 0, 98, 100), new(102, 4, 94, 54), ease), 8)
            : (Mix(new(6, 8, 88, 84), new(10, 12, 86, 46), ease), Mix(new(106, 8, 88, 84), new(104, 12, 86, 46), ease), 6);
    }

    private static RectangleF Mix(RectangleF a, RectangleF b, float t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Width + (b.Width - a.Width) * t, a.Height + (b.Height - a.Height) * t);

    /// <summary>
    /// The light on its way: under a window that moves from the left tile to the right one the tiles are lit, elsewhere
    /// they are dark. The pictures: neither lit, left lit, right lit.
    /// </summary>
    public static string Light(string dark, string left, string right, RectangleF l, RectangleF r, float radius, float side, string? ring)
    {
        using Bitmap a = Decode(dark), b = Decode(left), c = Decode(right);
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            g.DrawImage(a, 0, 0, 400, 200);
            var window = Mix(l, r, side);
            using var shape = PanelArt.Rounded(new RectangleF(window.X * 2, window.Y * 2, window.Width * 2, window.Height * 2), radius * 2);
            // Only the inside of a tile lights up: the edge of the moving light is its own line, not the tile's as well.
            foreach (var (lit, tile) in new[] { (b, l), (c, r) })
            {
                var state = g.Save();
                g.SetClip(shape);
                using var inside = PanelArt.Rounded(new RectangleF(tile.X * 2 + 4, tile.Y * 2 + 4, tile.Width * 2 - 8, tile.Height * 2 - 8), radius * 2 - 4);
                g.SetClip(inside, CombineMode.Intersect);
                g.DrawImage(lit, 0, 0, 400, 200);
                g.Restore(state);
            }
            if (ring != null)
            {
                g.ScaleTransform(2, 2);
                PanelArt.DrawRing(g, window, radius, ColorTranslator.FromHtml(ring));
            }
        }
        return ArtworkService.DataUrl(bmp);
    }

    /// <summary>The headphones' picture going out to the left while the speakers' picture comes in from the right.</summary>
    public static string Slide(string headphones, string speakers, float side, float radius = 0, Color? fill = null)
    {
        using Bitmap a = Decode(headphones), b = Decode(speakers);
        using var bmp = new Bitmap(a.Width, a.Height, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            using var shape = PanelArt.Rounded(new RectangleF(0, 0, a.Width, a.Height), Math.Max(radius, 0.1f));
            if (radius > 0) g.SetClip(shape);
            if (fill is { } color) using (var back = new SolidBrush(color)) g.FillRectangle(back, 0, 0, a.Width, a.Height);
            int dx = (int)MathF.Round(a.Width * side);
            g.DrawImage(a, -dx, 0, a.Width, a.Height);
            g.DrawImage(b, a.Width - dx, 0, a.Width, a.Height);
        }
        return ArtworkService.DataUrl(bmp);
    }

    /// <summary>
    /// The Picture look: the glow stays where it is, only the icon or logo in it moves: the headphones' one fades out to the
    /// left, the speakers' one comes in from the right. <paramref name="empty"/> is the same picture without a logo.
    /// </summary>
    public static string Swap(string empty, string headphones, string speakers, float side)
    {
        const int Way = 120;
        using Bitmap bg = Decode(empty), a = Decode(headphones), b = Decode(speakers);
        int w = bg.Width, h = bg.Height;
        int[] pe = Pixels(bg), pa = Pixels(a), pb = Pixels(b), res = new int[w * h];
        int da = (int)(Way * side), db = (int)(Way * (1 - side));
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, ia = x + da < w ? i + da : -1, ib = x - db >= 0 ? i - db : -1;
                int color = 0;
                for (int s = 0; s <= 16; s += 8)
                {
                    float v = (pe[i] >> s) & 255;
                    // What the logo adds to the empty picture at its own place, moved here.
                    if (ia >= 0) v += (1 - side) * (((pa[ia] >> s) & 255) - ((pe[ia] >> s) & 255));
                    if (ib >= 0) v += side * (((pb[ib] >> s) & 255) - ((pe[ib] >> s) & 255));
                    color |= (int)Math.Clamp(v, 0f, 255f) << s;
                }
                res[i] = color | (pe[i] & unchecked((int)0xFF000000));
            }
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        System.Runtime.InteropServices.Marshal.Copy(res, 0, data.Scan0, res.Length);
        bmp.UnlockBits(data);
        return ArtworkService.DataUrl(bmp);
    }

    private static int[] Pixels(Bitmap b)
    {
        var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var px = new int[b.Width * b.Height];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
        b.UnlockBits(data);
        return px;
    }

    private static Bitmap Decode(string url)
    {
        using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        using var src = new Bitmap(ms);
        return new Bitmap(src);
    }
}
