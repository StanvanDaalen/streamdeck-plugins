#if !SKIA
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;

namespace GameVolume;

/// <summary>
/// An SVG of a key as a plain PNG. Stream Deck needs about five milliseconds for an SVG with a picture in it, and it does them one by one, so a
/// page full of them comes in slowly. This one is only for the moment a page comes back; the key itself stays the SVG.
/// </summary>
internal static class Flat
{
    private const string Start = "data:image/svg+xml;base64,";

    /// <summary>The same picture as a PNG; null when it is none or cannot be drawn here.</summary>
    public static string? Of(string picture)
    {
        if (!picture.StartsWith(Start, StringComparison.Ordinal)) return null;
        try
        {
            using var b = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
            using (var on = Graphics.FromImage(b))
            {
                on.CompositingQuality = CompositingQuality.HighSpeed; // the better one mixes colors lighter than Stream Deck does
                on.PixelOffsetMode = PixelOffsetMode.Half; // else a photo is half a pixel off
                using var renderer = Svg.SvgRenderer.FromGraphics(on);
                Svg.SvgDocument.FromSvg<Svg.SvgDocument>(Encoding.UTF8.GetString(Convert.FromBase64String(picture[Start.Length..]))).Draw(renderer);
            }
            using var ms = new MemoryStream();
            b.Save(ms, ImageFormat.Png);
            return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception) { return null; } // then the SVG itself, a little slower
    }
}
#endif
