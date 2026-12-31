using System.Drawing;
using SkiaSharp;

namespace GameVolume;

/// <summary>What BlockDraw.cs does with System.Drawing, for this plugin that also runs on Linux.</summary>
internal static partial class Block
{
    static partial void InkPng(ref string png, Color ink, bool rim)
    {
        using var from = SKBitmap.Decode(Convert.FromBase64String(png));
        if (from == null) return;
        using var b = from.Copy(SKColorType.Bgra8888);
        int skip = rim ? 11 * b.Width / Side : 0;
        double[] to = [ink.R * .8 + 51, ink.G * .8 + 51, ink.B * .8 + 51];
        for (int y = skip; y < b.Height - skip; y++)
            for (int x = skip; x < b.Width - skip; x++)
            {
                var c = b.GetPixel(x, y);
                int low = Math.Min(c.Red, Math.Min(c.Green, c.Blue)), high = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
                if (c.Alpha == 0 || high - low > 48) continue;
                double white = rim ? Math.Clamp((low - 90) / 165.0, 0, 1) : low / 255.0;
                if (white <= 0) continue;
                byte P(byte was, int i) => (byte)(was * (1 - white) + to[i] * low / 255 * white);
                b.SetPixel(x, y, new SKColor(P(c.Red, 0), P(c.Green, 1), P(c.Blue, 2), c.Alpha));
            }
        using var data = b.Encode(SKEncodedImageFormat.Png, 100);
        png = Convert.ToBase64String(data.AsSpan());
    }
}
