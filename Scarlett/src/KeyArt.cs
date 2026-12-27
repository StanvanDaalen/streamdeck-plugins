using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using GameVolume;

namespace ScarlettSwitch;

/// <summary>
/// The Scarlett Switch key with your own logos: the logo of the output in use, in white in a red glow with a red edge.
/// On a switch the logos slide past each other: the headphones sit on the left and the speakers on the right, as on the dial.
/// </summary>
internal static class KeyArt
{
    private const int Size = 144;
    private static readonly Color Red = Color.FromArgb(0xD8, 0x26, 0x2C);

    private static readonly Dictionary<string, Bitmap?> Logos = new();

    /// <summary>The logo cut to what is drawn in it (kept until the file changes); null when there is none or it can't be read.</summary>
    public static Bitmap? Logo(string? file)
    {
        if (DeviceLook.Existing(file) is not { } path) return null;
        try
        {
            var key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}";
            lock (Logos)
            {
                if (Logos.TryGetValue(key, out var hit)) return hit;
                Bitmap? logo = null;
                try
                {
                    using var src = ArtworkService.LoadImageFile(path);
                    logo = src.Clone(PictureArt.Drawn(src), PixelFormat.Format32bppArgb);
                }
                catch (Exception e) { SettingsStore.Log("key logo: " + e.Message); }
                return Logos[key] = logo;
            }
        }
        catch (Exception e) { SettingsStore.Log("key logo: " + e.Message); return null; }
    }

    /// <summary>The key's picture; <paramref name="side"/> 0 shows the headphones, 1 the speakers, in between is the slide.</summary>
    public static string Draw(Bitmap headphones, Bitmap speakers, float side, bool ready)
    {
        side = Math.Clamp(side, 0f, 1f);
        float ease = side * side * (3 - 2 * side);
        using var bmp = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            using var shape = PanelArt.Rounded(new RectangleF(0, 0, Size, Size), 20);
            using (var back = new SolidBrush(Color.FromArgb(0x11, 0x11, 0x15))) g.FillPath(back, shape);
            if (ready)
            {
                using var circle = new GraphicsPath();
                circle.AddEllipse(0, 0, Size, Size);
                using var glow = new PathGradientBrush(circle) { CenterColor = Color.FromArgb(107, Red), SurroundColors = [Color.FromArgb(0, Red)] };
                g.FillPath(glow, circle);
            }
            var state = g.Save();
            using (var inside = PanelArt.Rounded(new RectangleF(4, 4, Size - 8, Size - 8), 16)) g.SetClip(inside);
            if (ease < 1) DrawWhite(g, headphones, -Size * ease, ready ? 1f : 0.4f);
            if (ease > 0) DrawWhite(g, speakers, Size * (1 - ease), ready ? 1f : 0.4f);
            g.Restore(state);
            using var edge = PanelArt.Rounded(new RectangleF(2, 2, Size - 4, Size - 4), 18);
            using var pen = new Pen(ready ? Red : Color.FromArgb(0x55, 0x55, 0x55), 4);
            g.DrawPath(pen, edge);
        }
        return ArtworkService.DataUrl(bmp);
    }

    /// <summary>A logo in white in the middle, moved <paramref name="dx"/> sideways. Wide and round logos look about as large.</summary>
    private static void DrawWhite(Graphics g, Bitmap logo, float dx, float alpha)
    {
        float scale = Math.Min(Math.Min(102f / logo.Width, 74f / logo.Height), MathF.Sqrt(6000f / (logo.Width * logo.Height)));
        float w = logo.Width * scale, h = logo.Height * scale;
        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(new ColorMatrix(new[]
        {
            new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 },
            new float[] { 0, 0, 0, alpha, 0 }, new float[] { 1, 1, 1, 0, 1 },
        }));
        g.DrawImage(logo, Rectangle.Round(new RectangleF((Size - w) / 2 + dx, (Size - h) / 2, w, h)), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, attrs);
    }
}
