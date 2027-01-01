using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using GameVolume;

namespace ScarlettSwitch;

/// <summary>
/// The look of a key: "border" (dark with a border), "icon" (nothing behind it) or "color" (a background of your own).
/// The names are the same in the other plugins. A key without one of these keeps the look it always had ("classic").
/// </summary>
internal sealed record KeyLook(string Style, string Color)
{
    public const string DefaultColor = "#2b4a7a"; // keep in step with pi.html

    public static KeyLook? Of(string style, string color) => style is not ("border" or "icon" or "color") ? null
        : new(style, color.Length == 7 && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit) ? color : DefaultColor);

    /// <summary>What is drawn on it: dark on a light background of your own, else white.</summary>
    public Color Ink => Style == "color" && ColorTranslator.FromHtml(Color) is var c && .299 * c.R + .587 * c.G + .114 * c.B > 150
        ? System.Drawing.Color.FromArgb(0x11, 0x13, 0x18) : System.Drawing.Color.White;
}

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

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, object> Plain = new();

    /// <summary>Whether a picture is a drawing in only white, only black or one grey: that may be drawn in the color that reads best.</summary>
    public static bool OneGrey(Bitmap picture) => (bool)Plain.GetValue(picture, p =>
    {
        int low = 255, high = 0;
        for (int y = 0; y < p.Height; y += 2)
            for (int x = 0; x < p.Width; x += 2)
            {
                var c = p.GetPixel(x, y);
                if (c.A < 200) continue;
                int most = Math.Max(c.R, Math.Max(c.G, c.B)), least = Math.Min(c.R, Math.Min(c.G, c.B));
                if (most - least > 24) return false;
                (low, high) = (Math.Min(low, least), Math.Max(high, most));
                if (high - low > 60) return false;
            }
        // A picture that fills its whole square would become an empty block.
        return high >= low && p.GetPixel(0, 0).A + p.GetPixel(p.Width - 1, 0).A + p.GetPixel(0, p.Height - 1).A + p.GetPixel(p.Width - 1, p.Height - 1).A < 1020;
    });

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, Bitmap> White = new();

    /// <summary>The picture, in white when it is a drawing in only black or grey: that is lost on a dark screen.</summary>
    public static Bitmap? Inked(Bitmap? picture) => picture == null ? null : White.GetValue(picture, p =>
    {
        lock (Logos)
        {
            var copy = new Bitmap(p.Width, p.Height, PixelFormat.Format32bppArgb);
            bool grey = OneGrey(p);
            for (int y = 0; y < p.Height; y++)
                for (int x = 0; x < p.Width; x++) { var c = p.GetPixel(x, y); copy.SetPixel(x, y, grey ? Color.FromArgb(c.A, Color.White) : c); }
            return copy;
        }
    });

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
            Block.Rim(g, ready ? Red : Color.FromArgb(0x55, 0x55, 0x55));
        }
        return ArtworkService.DataUrl(bmp);
    }

    /// <summary>A key in one of the looks. <paramref name="on"/>: this output is in use. Not <paramref name="ready"/>: dim, with a stripe through it.</summary>
    /// <param name="headphones">The picture, and whether it is drawn in one color (an icon of your own with colors keeps them).</param>
    public static string Draw(KeyLook look, (Bitmap Picture, bool Ink) headphones, (Bitmap Picture, bool Ink) speakers, float side, bool on, bool ready)
    {
        side = Math.Clamp(side, 0f, 1f);
        float ease = side * side * (3 - 2 * side), alpha = !ready ? 0.4f : on ? 1f : look.Style == "color" ? 0.5f : 0.4f;
        bool lit = ready && on;
        using var icons = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(icons))
        {
            using var inside = PanelArt.Rounded(new RectangleF(4, 4, Size - 8, Size - 8), 16);
            var state = g.Save();
            g.SetClip(inside);
            if (ease < 1) DrawPicture(g, headphones.Picture, -Size * ease, alpha, headphones.Ink ? look.Ink : null);
            if (ease > 0) DrawPicture(g, speakers.Picture, Size * (1 - ease), alpha, speakers.Ink ? look.Ink : null);
            g.Restore(state);
            if (!ready)
            {
                // The stripe, with an open edge around it so it shows on every picture.
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var gap = new Pen(Color.Transparent, 18)) g.DrawLine(gap, 34, 110, 110, 34);
                g.CompositingMode = CompositingMode.SourceOver;
                using var stripe = new Pen(look.Style == "color" ? look.Ink : Color.FromArgb(0xF2, 0x3F, 0x42), 8) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(stripe, 36, 108, 108, 36);
            }
        }
        using var bmp = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            bool wash = look.Style == "border" && Block.Wash(g, Red, lit ? 1 : .3);
            if (look.Style != "icon" && !wash)
            {
                using var shape = PanelArt.Rounded(new RectangleF(0, 0, Size, Size), 20);
                using var back = new SolidBrush(look.Style == "color" ? ColorTranslator.FromHtml(look.Color) : Color.FromArgb(0x11, 0x11, 0x15));
                g.FillPath(back, shape);
            }
            if (look.Style == "border" && lit && !wash)
            {
                using var circle = new GraphicsPath();
                circle.AddEllipse(0, 0, Size, Size);
                using var glow = new PathGradientBrush(circle) { CenterColor = Color.FromArgb(107, Red), SurroundColors = [Color.FromArgb(0, Red)] };
                g.FillPath(glow, circle);
            }
            g.DrawImage(icons, 0, 0, Size, Size);
            if (look.Style == "border")
            {
                Block.Rim(g, !ready ? Color.FromArgb(0x55, 0x55, 0x55) : on ? Red : Color.FromArgb(102, Red));
            }
            else if (look.Style == "color" && lit)
            {
                using var edge = PanelArt.Rounded(new RectangleF(3, 3, Size - 6, Size - 6), 17);
                using var pen = new Pen(look.Ink, 6);
                g.DrawPath(pen, edge);
            }
        }
        return ArtworkService.DataUrl(bmp);
    }

    /// <summary>A logo in white in the middle, moved <paramref name="dx"/> sideways. Wide and round logos look about as large.</summary>
    private static void DrawWhite(Graphics g, Bitmap logo, float dx, float alpha) => DrawPicture(g, logo, dx, alpha, Color.White);

    /// <summary>The same in any color, or in the picture's own colors without one.</summary>
    private static void DrawPicture(Graphics g, Bitmap logo, float dx, float alpha, Color? ink)
    {
        float scale = Math.Min(Math.Min(102f / logo.Width, 74f / logo.Height), MathF.Sqrt(6000f / (logo.Width * logo.Height)));
        float w = logo.Width * scale, h = logo.Height * scale;
        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(ink is not { } c ? new ColorMatrix { Matrix33 = alpha } : new ColorMatrix(new[]
        {
            new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 },
            new float[] { 0, 0, 0, alpha, 0 }, new float[] { c.R / 255f, c.G / 255f, c.B / 255f, 0, 1 },
        }));
        g.DrawImage(logo, Rectangle.Round(new RectangleF((Size - w) / 2 + dx, (Size - h) / 2, w, h)), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, attrs);
    }
}
