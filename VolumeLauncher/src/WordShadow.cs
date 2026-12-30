using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace GameVolume;

/// <summary>
/// Words, a logo or a sign on a picture with a soft shadow that follows their shape, so the rest of the picture stays as it is.
/// On a light part of the picture the shadow is stronger than on a dark one. Shared with the Spotify plugin.
/// </summary>
internal static class WordShadow
{
    // How far it goes, in pixels of a key of 144, and how dark.
    private static readonly (double Far, double Dark)[] Layers = [(1.4, .95), (3, .85), (7.5, .55), (13, .4)];

    /// <summary>Puts <paramref name="words"/> (see-through around them) on the picture with its corner at x, y.</summary>
    public static void Lay(Bitmap picture, Bitmap words, int x = 0, int y = 0)
    {
        int w = words.Width, h = words.Height;
        var shape = Pixels(words);
        int left = w, top = h, right = -1, bottom = -1;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
                if (shape[(j * w + i) * 4 + 3] > 60) (left, top, right, bottom) = (Math.Min(left, i), Math.Min(top, j), Math.Max(right, i), Math.Max(bottom, j));
        if (right < 0) return;
        var strength = .45 + .55 * Math.Min(1, Light(picture, Rectangle.FromLTRB(x + left - 5, y + top - 5, x + right + 6, y + bottom + 6)) * 1.25);

        var clear = new float[w * h]; // how much of the picture still comes through
        Array.Fill(clear, 1f);
        var alpha = new float[w * h];
        for (int i = 0; i < alpha.Length; i++) alpha[i] = shape[i * 4 + 3] / 255f;
        foreach (var (far, dark) in Layers)
        {
            var soft = Blur(alpha, w, h, far);
            for (int i = 0; i < soft.Length; i++) clear[i] *= (float)(1 - Math.Min(1, soft[i]) * dark * strength);
        }
        var bytes = new byte[w * h * 4];
        for (int i = 0; i < clear.Length; i++) (bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2], bytes[i * 4 + 3]) = (16, 11, 7, (byte)Math.Round((1 - clear[i]) * 255));
        using var shadow = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var d = shadow.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(bytes, 0, d.Scan0, bytes.Length);
        shadow.UnlockBits(d);

        using var g = Graphics.FromImage(picture);
        g.DrawImage(shadow, new Rectangle(x, y, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
        g.DrawImage(words, new Rectangle(x, y, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
    }

    /// <summary>From 0 (black) to 1 (white).</summary>
    private static double Light(Bitmap b, Rectangle part)
    {
        part.Intersect(new Rectangle(0, 0, b.Width, b.Height));
        if (part.Width <= 0 || part.Height <= 0) return .5;
        var d = b.LockBits(part, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[part.Width * 3];
            double sum = 0;
            for (int j = 0; j < part.Height; j++)
            {
                Marshal.Copy(d.Scan0 + j * d.Stride, row, 0, row.Length);
                for (int i = 0; i < row.Length; i += 3) sum += .114 * row[i] + .587 * row[i + 1] + .299 * row[i + 2];
            }
            return sum / 255 / part.Width / part.Height;
        }
        finally { b.UnlockBits(d); }
    }

    private static byte[] Pixels(Bitmap b)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { var o = new byte[b.Width * b.Height * 4]; Marshal.Copy(d.Scan0, o, 0, o.Length); return o; }
        finally { b.UnlockBits(d); }
    }

    /// <summary>Along the rows and then along the columns; the shape stops at the edge.</summary>
    private static float[] Blur(float[] from, int w, int h, double far)
    {
        int reach = (int)Math.Ceiling(far * 2.5);
        var weight = new float[2 * reach + 1];
        for (int i = 0; i < weight.Length; i++) weight[i] = (float)Math.Exp(-(i - reach) * (i - reach) / (2 * far * far));
        float all = weight.Sum();
        for (int i = 0; i < weight.Length; i++) weight[i] /= all;
        float[] Along(float[] a, int n, int lines, int step, int next)
        {
            var o = new float[a.Length];
            for (int line = 0; line < lines; line++)
                for (int i = 0; i < n; i++)
                {
                    float v = a[line * next + i * step];
                    if (v == 0) continue;
                    for (int k = Math.Max(0, i - reach); k <= Math.Min(n - 1, i + reach); k++) o[line * next + k * step] += v * weight[k - i + reach];
                }
            return o;
        }
        return Along(Along(from, w, h, 1, w), h, w, w, 1);
    }
}
