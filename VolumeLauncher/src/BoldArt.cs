using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace GameVolume;

/// <summary>An icon of a few paths in a box of 24 by 24. A width of 0 fills the path; a color of its own wins over the color it is drawn in.</summary>
internal sealed class Glyph(params (string Path, float Width, string? Color)[] parts)
{
    public readonly (string Path, float Width, string? Color)[] Parts = parts;
    public static string Ring(float x, float y, float r) => FormattableString.Invariant($"M{x - r} {y}a{r} {r} 0 1 0 {2 * r} 0a{r} {r} 0 1 0 {-2 * r} 0z");

    private const string Speaker = "M3 8h3l5-4v16l-5-4H3z";
    public static readonly Glyph Volume = new((Speaker, 0, null), ("M14.5 8.5a5 5 0 0 1 0 7M17 6a8.5 8.5 0 0 1 0 12", 1.8f, null));
    public static readonly Glyph Muted = new((Speaker, 0, null), ("M15 9l6 6M21 9l-6 6", 1.8f, null));
    public static readonly Glyph Play = new(("M7.5 1.75v12.5a.75.75 0 0 0 1.13.65l10.3-6.25a.75.75 0 0 0 0-1.3L8.63 1.1a.75.75 0 0 0-1.13.65Z", 0, null));
    public static readonly Glyph Pause = new(("M6.7 1h2.6a.7.7 0 0 1 .7.7v12.6a.7.7 0 0 1-.7.7H6.7a.7.7 0 0 1-.7-.7V1.7a.7.7 0 0 1 .7-.7Zm8 0h2.6a.7.7 0 0 1 .7.7v12.6a.7.7 0 0 1-.7.7h-2.6a.7.7 0 0 1-.7-.7V1.7a.7.7 0 0 1 .7-.7Z", 0, null));
    public static readonly Glyph Playing = new(("M6.5 4.3v15.4a1 1 0 0 0 1.5.87l13-7.7a1 1 0 0 0 0-1.74l-13-7.7a1 1 0 0 0-1.5.87z", 0, null));
    public static readonly Glyph Paused = new(("M6.5 3.5h3a1 1 0 0 1 1 1v15a1 1 0 0 1-1 1h-3a1 1 0 0 1-1-1v-15a1 1 0 0 1 1-1zM14.5 3.5h3a1 1 0 0 1 1 1v15a1 1 0 0 1-1 1h-3a1 1 0 0 1-1-1v-15a1 1 0 0 1 1-1z", 0, null));
    public static readonly Glyph Bookmark = new(("M7 2.5h10a2 2 0 0 1 2 2v16.2a.9.9 0 0 1-1.42.73L12 17.4l-5.58 4.03A.9.9 0 0 1 5 20.7V4.5a2 2 0 0 1 2-2z", 0, null));
    public static readonly Glyph Next = new(("M4 4.6v14.8a1 1 0 0 0 1.53.85l11.6-7.4a1 1 0 0 0 0-1.7L5.53 3.75A1 1 0 0 0 4 4.6zM18.6 3.5h1.4a1 1 0 0 1 1 1v15a1 1 0 0 1-1 1h-1.4a1 1 0 0 1-1-1v-15a1 1 0 0 1 1-1z", 0, null));
    public static readonly Glyph Start = new(("M20 4.6v14.8a1 1 0 0 1-1.53.85l-11.6-7.4a1 1 0 0 1 0-1.7l11.6-7.4A1 1 0 0 1 20 4.6zM5.4 3.5H4a1 1 0 0 0-1 1v15a1 1 0 0 0 1 1h1.4a1 1 0 0 0 1-1v-15a1 1 0 0 0-1-1z", 0, null));
    private const string Shuffling = "M4 2.75h.4c1.1 0 2.1.5 2.8 1.3l6 7.1c.7.8 1.7 1.3 2.8 1.3H19M4 13.25h.4c1.1 0 2.1-.5 2.8-1.3l1.1-1.3M11.7 5.4l1.1-1.3c.7-.8 1.7-1.3 2.8-1.3H19M16.7 1.45 19 3.75l-2.3 2.3M16.7 10.15 19 12.45l-2.3 2.3";
    private const string Green = "#1ED760";
    public static readonly Glyph Shuffle = new((Shuffling, 1.5f, null));
    public static readonly Glyph ShuffleOn = new((Shuffling, 1.5f, Green), (Ring(12, 19, 2), 0, Green));
    private const string Again = "M9 12.75H7.75a3 3 0 0 1-3-3v-5a3 3 0 0 1 3-3h8.5a3 3 0 0 1 3 3v5a3 3 0 0 1-3 3H12.5M14.6 10.65 12.5 12.75l2.1 2.1";
    public static readonly Glyph Repeat = new((Again, 1.5f, null));
    public static readonly Glyph RepeatOn = new((Again, 1.5f, Green), (Ring(12, 19, 2), 0, Green));
    public static readonly Glyph RepeatOne = new(("M9 12.75H7.75a3 3 0 0 1-3-3v-5a3 3 0 0 1 3-3H8.5M15.5 1.75h.75a3 3 0 0 1 3 3v5a3 3 0 0 1-3 3H12.5M14.6 10.65 12.5 12.75l2.1 2.1", 1.5f, Green),
        ("M13.5 8H12V3.1h-1.8V2c.7-.05 1.2-.2 1.5-.4.3-.2.5-.5.6-.9h1.2V8Z", 0, Green), (Ring(12, 19, 2), 0, Green));
    public static readonly Glyph Clock = new((Ring(12, 12, 8.6f), 2, null), ("M12 7v5l3 2", 2, null));
    public static readonly Glyph Flag = new(("M5 3v18", 2, null), ("M6 4c3-1.5 6 1.5 13 0v9c-7 1.5-10-1.5-13 0z", 0, null));
    public static readonly Glyph Calendar = new(("M6.5 5h11a2.5 2.5 0 0 1 2.5 2.5v10a2.5 2.5 0 0 1-2.5 2.5h-11a2.5 2.5 0 0 1-2.5-2.5v-10a2.5 2.5 0 0 1 2.5-2.5zM4 10h16M8.5 3v4M15.5 3v4", 2, null));
    public static readonly Glyph Headphones = new(("M2 12C2 6.5 6.5 2 12 2s10 4.5 10 10c0 3.7-1.2 7-4.5 9.4-1.6 1.2-3.6.2-4.2-1.4-.25-.75-.1-1.6.35-2.2l1.95-2.6c.6-.75 1.5-1.2 2.5-1.2h1.85c.1-.65.15-1.3.15-2a8 8 0 0 0-16 0c0 .7.05 1.35.15 2H6c1 0 1.9.45 2.5 1.2l1.95 2.6c.45.6.6 1.45.35 2.2-.6 1.6-2.6 2.6-4.2 1.4C3.2 19 2 15.7 2 12z", 0, null));
    public static readonly Glyph Microphone = new(("M12 1a4 4 0 0 1 4 4v6a4 4 0 0 1-8 0V5a4 4 0 0 1 4-4z", 0, null), ("M4 10v1a8 8 0 0 0 16 0v-1M12 19v3M9 22h6", 2, null));
    public static readonly Glyph Box = new(("M8 2h8a2.5 2.5 0 0 1 2.5 2.5v15a2.5 2.5 0 0 1-2.5 2.5h-8a2.5 2.5 0 0 1-2.5-2.5v-15a2.5 2.5 0 0 1 2.5-2.5z", 2, null), (Ring(12, 14.5f, 3.4f), 2, null), (Ring(12, 7, 1.6f), 0, null));
    public static readonly Glyph Camera = new(("M5.5 6h6a3 3 0 0 1 3 3v6a3 3 0 0 1-3 3h-6a3 3 0 0 1-3-3v-6a3 3 0 0 1 3-3z", 0, null), ("M16 10.5l5.5-3.5v10L16 13.5z", 0, null));
    public static readonly Glyph Heart = new(("M12 20.5C5 15.5 3 12 3 8.7A4.7 4.7 0 0 1 12 6.7a4.7 4.7 0 0 1 9 2C21 12 19 15.5 12 20.5z", 0, null));
    public static readonly Glyph Note = new(("M9 18.5a3 3 0 1 1-2-2.8V5l12-2v12.5a3 3 0 1 1-2-2.8V7.3L9 8.7z", 0, null));
    public static readonly Glyph Sun = new((Ring(12, 12, 4.3f), 2, null), ("M12 2v2.5M12 19.5V22M2 12h2.5M19.5 12H22M4.9 4.9l1.8 1.8M17.3 17.3l1.8 1.8M4.9 19.1l1.8-1.8M17.3 6.7l1.8-1.8", 2, null));
    public static readonly Glyph Moon = new(("M20 14.5A8.5 8.5 0 0 1 9.5 4a8.5 8.5 0 1 0 10.5 10.5z", 2, null));
    public static readonly Glyph Computer = new(("M4.5 4h15a2 2 0 0 1 2 2v8.500a2 2 0 0 1-2 2h-15a2 2 0 0 1-2-2v-8.500a2 2 0 0 1 2-2zM8.5 20.5h7M12 17v3.5", 2, null));
    public static readonly Glyph Television = new(("M4 4.5h16a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2h-16a2 2 0 0 1-2-2v-9a2 2 0 0 1 2-2zM7 21h10", 2, null));
    public static readonly Glyph Phone = new(("M9 2h6a2.5 2.500 0 0 1 2.5 2.5v15a2.5 2.5 0 0 1-2.5 2.5h-6a2.5 2.5 0 0 1-2.5-2.5v-15a2.5 2.5 0 0 1 2.5-2.500zM11 18.5h2", 2, null));
    public static readonly Glyph Bulb = new(("M9 21c0 .55.45 1 1 1h4c.55 0 1-.45 1-1v-1H9v1zm3-19C8.14 2 5 5.14 5 9c0 2.38 1.19 4.47 3 5.74V17c0 .55.45 1 1 1h6c.55 0 1-.45 1-1v-2.26c1.81-1.27 3-3.36 3-5.74 0-3.86-3.14-7-7-7z", 0, null));
    public static readonly Glyph Power = new(("M12 3v9M6.5 6.8a8 8 0 1 0 11 0", 2.2f, null));
}

/// <summary>
/// Draws a dial of 200 by 100 (at twice that size) for <see cref="BoldDial"/>: text on a baseline, paths as in an SVG, pictures
/// with round corners. Everything is drawn with <see cref="Alpha"/>, so a part of a dial can fade.
/// </summary>
internal sealed class BoldArt : IDisposable
{
    public const int Scale = 2;
    public readonly Bitmap Picture;
    public readonly Graphics G;
    public double Alpha = 1;

    public BoldArt(float width = 200, float height = 100, float scale = Scale)
    {
        Picture = new Bitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), PixelFormat.Format32bppArgb);
        G = Graphics.FromImage(Picture);
        G.SmoothingMode = SmoothingMode.AntiAlias;
        G.InterpolationMode = InterpolationMode.HighQualityBicubic;
        G.PixelOffsetMode = PixelOffsetMode.HighQuality;
        G.ScaleTransform(scale, scale);
    }
    public void Dispose() { G.Dispose(); Picture.Dispose(); }

    // ---------- colors ----------

    public static readonly Color White = Color.White, Black = Color.Black;
    public static Color Hex(string? c, Color? or = null)
    {
        if (c is ['#', ..] && c.Length is 7 or 9 && uint.TryParse(c.AsSpan(1, 6), NumberStyles.HexNumber, null, out var v)) return Color.FromArgb(255, (int)(v >> 16), (int)(v >> 8 & 255), (int)(v & 255));
        return or ?? Color.White;
    }
    public static Color Mix(Color a, Color b, double t) { int P(int x, int y) => (int)Math.Round(x * t + y * (1 - t)); return Color.FromArgb(255, P(a.R, b.R), P(a.G, b.G), P(a.B, b.B)); }
    /// <summary>The same color, as bright as it can be; a dark one (blue) also a little lighter.</summary>
    public static Color Bright(Color c)
    {
        double f = Math.Min(1.25, 255.0 / Math.Max(1, Math.Max((int)c.R, Math.Max((int)c.G, (int)c.B)))), r = c.R * f, g = c.G * f, b = c.B * f;
        double l = (.3 * r + .59 * g + .11 * b) / 255, w = l < .46 ? (.46 - l) / (1 - l) : 0;
        int P(double v) => (int)Math.Clamp(Math.Round(v + (255 - v) * w), 0, 255);
        return Color.FromArgb(255, P(r), P(g), P(b));
    }
    private Color Seen(Color c, double opacity) => Color.FromArgb((int)Math.Clamp(Math.Round(c.A * Alpha * opacity), 0, 255), c);

    // ---------- shapes ----------

    public void Fill(GraphicsPath p, Color c, double opacity = 1) { using var b = new SolidBrush(Seen(c, opacity)); if (b.Color.A > 0) G.FillPath(b, p); }
    public void Line(GraphicsPath p, Color c, double width, double opacity = 1, bool flat = false)
    {
        if (width <= 0) return;
        var end = flat ? LineCap.Flat : LineCap.Round;
        using var pen = new Pen(Seen(c, opacity), (float)width) { LineJoin = LineJoin.Round, StartCap = end, EndCap = end };
        if (pen.Color.A > 0) G.DrawPath(pen, p);
    }
    public static GraphicsPath Box(double x, double y, double w, double h, double r)
    {
        r = Math.Min(r, Math.Min(w, h) / 2);
        if (r <= .05) { var p = new GraphicsPath(); p.AddRectangle(new RectangleF((float)x, (float)y, (float)Math.Max(0, w), (float)Math.Max(0, h))); return p; }
        return PanelRound(new RectangleF((float)x, (float)y, (float)w, (float)h), (float)r);
    }
    private static GraphicsPath PanelRound(RectangleF r, float radius)
    {
        float d = radius * 2; var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
    public void Rect(double x, double y, double w, double h, double r, Color c, double opacity = 1) { if (w <= 0 || h <= 0) return; using var p = Box(x, y, w, h, r); Fill(p, c, opacity); }
    public void RectLine(double x, double y, double w, double h, double r, Color c, double width, double opacity = 1) { if (w <= 0 || h <= 0) return; using var p = Box(x, y, w, h, r); Line(p, c, width, opacity); }
    public void Circle(double x, double y, double r, Color c, double opacity = 1) { if (r <= 0) return; using var b = new SolidBrush(Seen(c, opacity)); G.FillEllipse(b, (float)(x - r), (float)(y - r), (float)(2 * r), (float)(2 * r)); }
    public void CircleLine(double x, double y, double r, Color c, double width, double opacity = 1) { if (r <= 0 || width <= 0) return; using var p = new Pen(Seen(c, opacity), (float)width); G.DrawEllipse(p, (float)(x - r), (float)(y - r), (float)(2 * r), (float)(2 * r)); }
    public void Gradient(double x, double y, double w, double h, Color a, Color b)
    {
        // from the top left corner to the bottom right one, in the box itself, as an SVG does
        using var brush = new LinearGradientBrush(new RectangleF(0, 0, 1, 1), Seen(a, 1), Seen(b, 1), 45f) { WrapMode = WrapMode.TileFlipXY };
        brush.MultiplyTransform(new Matrix((float)w, 0, 0, (float)h, (float)x, (float)y), MatrixOrder.Append);
        G.FillRectangle(brush, (float)x, (float)y, (float)w, (float)h);
    }
    public void Fade(double x, double y, double w, double h, Color c, double from, double to)
    {
        using var brush = new LinearGradientBrush(new PointF(0, (float)y - .5f), new PointF(0, (float)(y + h) + .5f), Seen(c, from), Seen(c, to)) { WrapMode = WrapMode.TileFlipXY };
        G.FillRectangle(brush, (float)x, (float)y, (float)w, (float)h);
    }

    /// <summary>A path written as in an SVG.</summary>
    public void Path(string d, Color c, float width = 0, double opacity = 1) { var p = SvgPath.Of(d); if (width > 0) Line(p, c, width, opacity); else Fill(p, c, opacity); }
    public void Icon(Glyph icon, double x, double y, double size, Color? c = null, double opacity = 1)
    {
        var s = G.Save();
        G.TranslateTransform((float)x, (float)y); G.ScaleTransform((float)(size / 24), (float)(size / 24));
        foreach (var (d, width, own) in icon.Parts) Path(d, own != null ? Hex(own) : c ?? White, width, opacity);
        G.Restore(s);
    }
    public void Arrow(double x, double y, Color c, bool up) => Path(FormattableString.Invariant(up ? (FormattableString)$"M{x + 6} {y + 15}V{y + 2}M{x} {y + 8}l6 -6 6 6" : $"M{x + 6} {y + 1}v13M{x} {y + 8}l6 6 6 -6"), c, 2.6f);

    public void At(double x, double y, double scale, Action draw, double turn = 0)
    {
        var s = G.Save();
        G.TranslateTransform((float)x, (float)y); if (turn != 0) G.RotateTransform((float)turn); G.ScaleTransform((float)scale, (float)scale);
        draw(); G.Restore(s);
    }
    public void Inside(double x, double y, double w, double h, Action draw) { var s = G.Save(); G.SetClip(new RectangleF((float)x, (float)y, (float)w, (float)h), CombineMode.Intersect); draw(); G.Restore(s); }
    public void Faded(double opacity, Action draw) { if (opacity <= .004) return; var was = Alpha; Alpha *= Math.Min(1, opacity); draw(); Alpha = was; }

    /// <summary>A part on a layer of its own, for holes in it: <paramref name="draw"/> gets that layer, with the same coordinates.</summary>
    public void Layer(double x, double y, double w, double h, Action<BoldArt> draw)
    {
        using var on = new BoldArt((float)w, (float)h, 4);
        on.G.TranslateTransform((float)-x, (float)-y);
        draw(on);
        Image(on.Picture, x, y, Math.Ceiling(w * 4) / 4, Math.Ceiling(h * 4) / 4, 0, keep: false);
    }
    public void Hole(double x, double y, double r)
    {
        var was = G.CompositingMode; G.CompositingMode = CompositingMode.SourceCopy;
        using (var none = new SolidBrush(Color.Transparent)) G.FillEllipse(none, (float)(x - r), (float)(y - r), (float)(2 * r), (float)(2 * r));
        G.CompositingMode = was;
    }
    /// <summary>Cuts a line along this shape out of a layer.</summary>
    public void HoleLine(GraphicsPath p, float width)
    {
        var was = G.CompositingMode; G.CompositingMode = CompositingMode.SourceCopy;
        using var pen = new Pen(Color.Transparent, width) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }; G.DrawPath(pen, p); G.CompositingMode = was;
    }
    public void Hole(GraphicsPath p, float width)
    {
        var was = G.CompositingMode; G.CompositingMode = CompositingMode.SourceCopy;
        using (var pen = new Pen(Color.Transparent, width) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) G.DrawPath(pen, p);
        using (var none = new SolidBrush(Color.Transparent)) G.FillPath(none, p);
        G.CompositingMode = was;
    }

    // ---------- pictures ----------

    private static readonly ConditionalWeakTable<Bitmap, Dictionary<(int, int), Bitmap>> Scaled = new();

    /// <summary>A picture over the whole place, cut off where it has other proportions.</summary>
    public void Image(Bitmap? bmp, double x, double y, double w, double h, double r = 0, double opacity = 1, bool keep = true)
    {
        if (bmp == null || w < 1 || h < 1) return;
        int pw = Math.Max(1, (int)Math.Round(w * Scale)), ph = Math.Max(1, (int)Math.Round(h * Scale));
        Bitmap small;
        var all = keep ? Scaled.GetOrCreateValue(bmp) : null;
        if (all == null || !all.TryGetValue((pw, ph), out small!))
        {
            small = new Bitmap(pw, ph, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(small);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            lock (bmp)
            {
                double z = Math.Max((double)pw / bmp.Width, (double)ph / bmp.Height), sw = pw / z, sh = ph / z;
                using var edge = new ImageAttributes(); edge.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(bmp, new Rectangle(0, 0, pw, ph), (float)((bmp.Width - sw) / 2), (float)((bmp.Height - sh) / 2), (float)sw, (float)sh, GraphicsUnit.Pixel, edge);
            }
            if (all != null) { if (all.Count > 24) all.Clear(); all[(pw, ph)] = small; }
        }
        using var look = new ImageAttributes();
        look.SetWrapMode(WrapMode.TileFlipXY);
        look.SetColorMatrix(new ColorMatrix { Matrix33 = (float)Math.Clamp(Alpha * opacity, 0, 1) });
        using var brush = new TextureBrush(small, new Rectangle(0, 0, pw, ph), look);
        brush.TranslateTransform((float)x, (float)y); brush.ScaleTransform((float)(w / pw), (float)(h / ph));
        using var place = Box(x, y, w, h, r);
        G.FillPath(brush, place);
        if (!keep) small.Dispose();
    }
    /// <summary>A whole picture in the middle of a place.</summary>
    public void Logo(Bitmap? bmp, double cx, double cy, double maxW, double maxH, double opacity = 1)
    {
        if (bmp == null) return;
        double z = Math.Min(maxW / bmp.Width, maxH / bmp.Height);
        Image(bmp, cx - bmp.Width * z / 2, cy - bmp.Height * z / 2, bmp.Width * z, bmp.Height * z, 0, opacity);
    }

    [System.Runtime.InteropServices.DllImport("user32", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern uint PrivateExtractIcons(string file, int index, int w, int h, out nint icon, out uint id, uint count, uint flags);
    [System.Runtime.InteropServices.DllImport("user32")] private static extern bool DestroyIcon(nint icon);
    private static readonly ConcurrentDictionary<string, Bitmap?> Apps = new();
    /// <summary>The icon of a program, large, from its own file; null when it has none.</summary>
    public static Bitmap? AppIcon(string? exe)
    {
        if (string.IsNullOrEmpty(exe)) return null;
        return Apps.GetOrAdd(exe, file =>
        {
            if (!File.Exists(file) || PrivateExtractIcons(file, 0, 128, 128, out var h, out _, 1, 0) is 0 or uint.MaxValue || h == 0) return null;
            try { using var icon = System.Drawing.Icon.FromHandle(h); return icon.ToBitmap(); } catch (Exception e) when (e is ArgumentException or System.Runtime.InteropServices.ExternalException) { return null; } finally { DestroyIcon(h); }
        });
    }

    private static readonly ConditionalWeakTable<Image, Bitmap> Own = new();
    /// <summary>A copy of a picture that the plugin uses elsewhere too, or throws away: made once.</summary>
    public static Bitmap? Copy(Image? from)
    {
        if (from == null) return null;
        try { return Own.GetValue(from, f => { lock (f) return new Bitmap(f); }); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException) { return null; }
    }

    private static readonly ConcurrentDictionary<string, Bitmap?> Loaded = new();

    /// <summary>A picture from a data URL or a file, kept; null when it can not be read.</summary>
    public static Bitmap? Load(string? from, string dir = "", int size = 200)
    {
        if (string.IsNullOrEmpty(from)) return null;
        var key = size + "|" + from;
        if (Loaded.TryGetValue(key, out var known)) return known;
        if (Loaded.Count > 120) Loaded.Clear();
        Bitmap? made = null;
        try { made = Read(from, dir, size); } catch (Exception e) when (e is IOException or ArgumentException or FormatException or System.Runtime.InteropServices.ExternalException or UnauthorizedAccessException or System.Xml.XmlException) { }
        return Loaded[key] = made;
    }
    private static Bitmap? Read(string from, string dir, int size)
    {
        byte[] data;
        bool svg;
        if (from.StartsWith("data:", StringComparison.Ordinal))
        {
            int comma = from.IndexOf(','); if (comma < 0) return null;
            svg = from.AsSpan(0, comma).Contains("svg", StringComparison.OrdinalIgnoreCase);
            data = from.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(from[(comma + 1)..]) : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(from[(comma + 1)..]));
        }
        else
        {
            var file = System.IO.Path.IsPathRooted(from) ? from : System.IO.Path.Combine(dir, from);
            if (!File.Exists(file)) return null;
            svg = file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase); data = File.ReadAllBytes(file);
        }
        if (svg)
        {
#if SKIA
            return null;
#else
            var doc = Svg.SvgDocument.FromSvg<Svg.SvgDocument>(System.Text.Encoding.UTF8.GetString(data));
            var b = doc.GetDimensions(); float z = size / Math.Max(1, Math.Max(b.Width, b.Height));
            return doc.Draw((int)Math.Max(1, b.Width * z), (int)Math.Max(1, b.Height * z));
#endif
        }
        using var ms = new MemoryStream(data); using var raw = new Bitmap(ms);
        return new Bitmap(raw);
    }

    // ---------- text ----------

    private static readonly ConcurrentDictionary<int, FontFamily> Families = new();
    private static (FontFamily Family, FontStyle Style) Face(int weight)
    {
        var f = Families.GetOrAdd(weight >= 600 && weight < 700 ? 600 : 400, w => { try { return new FontFamily(w == 600 ? "Segoe UI Semibold" : "Segoe UI"); } catch (ArgumentException) { return FontFamily.GenericSansSerif; } });
        return (f, weight >= 700 ? FontStyle.Bold : FontStyle.Regular);
    }
    private static readonly StringFormat Plain = new(StringFormat.GenericTypographic) { FormatFlags = StringFormat.GenericTypographic.FormatFlags | StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };
    private static readonly Graphics Ruler = Graphics.FromImage(new Bitmap(1, 1));
    private static readonly Dictionary<(string, int), float> Widths = new();
    private const float Measured = 50;

    public static double Width(string t, double size, int weight = 400)
    {
        if (t.Length == 0) return 0;
        lock (Widths)
        {
            if (!Widths.TryGetValue((t, weight), out var w))
            {
                var (family, style) = Face(weight);
                using var font = new Font(family, Measured, style, GraphicsUnit.Pixel);
                w = Ruler.MeasureString(t, font, PointF.Empty, Plain).Width;
                if (Widths.Count > 2000) Widths.Clear();
                Widths[(t, weight)] = w;
            }
            return w * size / Measured;
        }
    }
    public static string Fit(string t, double size, int weight, double room)
    {
        if (Width(t, size, weight) <= room) return t;
        while (t.Length > 1 && Width(t + "…", size, weight) > room) t = t[..^(t.Length > 2 && char.IsLowSurrogate(t[^1]) ? 2 : 1)];
        return t.TrimEnd() + "…";
    }
    /// <summary>The largest size from <paramref name="size"/> down to 11.5 that fits.</summary>
    public static double Shrink(string t, double size, int weight, double room) { while (size > 11.5 && Width(t, size, weight) > room) size -= .5; return size; }

    /// <param name="side">0: from x on, 1: around x, 2: up to x.</param>
    public void Text(double x, double y, double size, string? t, int weight = 400, int side = 0, double opacity = 1, Color? color = null)
    {
        if (string.IsNullOrEmpty(t)) return;
        var (family, style) = Face(weight);
        if (side != 0) x -= Width(t, size, weight) / (side == 1 ? 2 : 1);
        y -= size * family.GetCellAscent(style) / family.GetEmHeight(style);
        using var p = new GraphicsPath();
        p.AddString(t, family, (int)style, (float)size, new PointF((float)x, (float)y), Plain);
        Fill(p, color ?? White, opacity);
    }
    /// <summary>Text that gets smaller first, and then an end of three dots.</summary>
    public void Fitted(double x, double y, double size, string t, double room, double opacity = 1, int side = 0)
    {
        size = Shrink(t, size, 600, room);
        Text(x, y, size, Fit(t, size, 600, room), 600, side, opacity);
    }
    /// <summary>A large number with its unit, which is smaller; ° and × are as large as the number.</summary>
    public void Number(double x, double y, double size, string v, string unit = "", int side = 0, double opacity = 1)
    {
        bool same = unit is "°" or "×"; double us = same ? size : size * .55, w = Width(v, size, 600), uw = Width(unit, us, 600);
        if (side == 1) x -= (w + uw) / 2; else if (side == 2) x -= w + uw;
        Text(x, y, size, v, 600, 0, opacity); Text(x + w, y, us, unit, 600, 0, same ? opacity : opacity * .8);
    }

    // ---------- small things that come back ----------

    public void Bar(double x, double y, double w, double h, double part, Color c)
    {
        Rect(x, y, w, h, h / 2, White, .22);
        if (part > 0) Rect(x, y, Math.Max(h, w * Math.Min(1, part)), h, h / 2, c);
    }
    public string Png()
    {
        using var ms = new MemoryStream(); Picture.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);
    }
}

/// <summary>Reads the "d" of an SVG path.</summary>
internal static class SvgPath
{
    private static readonly ConcurrentDictionary<string, GraphicsPath> Known = new();
    public static GraphicsPath Of(string d)
    {
        if (Known.TryGetValue(d, out var p)) return p;
        if (Known.Count > 400) Known.Clear(); // the ones of something that moves
        return Known[d] = Read(d);
    }

    private static GraphicsPath Read(string d)
    {
        var path = new GraphicsPath(FillMode.Alternate);
        int i = 0; double x = 0, y = 0, sx = 0, sy = 0, cx = 0, cy = 0; char c = ' ', before = ' ';
        void Skip() { while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++; }
        double N()
        {
            Skip(); int s = i; if (i < d.Length && d[i] is '-' or '+') i++;
            bool dot = false;
            while (i < d.Length && (char.IsDigit(d[i]) || d[i] == '.' && !dot || d[i] is 'e' or 'E')) { if (d[i] == '.') dot = true; if (d[i] is 'e' or 'E' && i + 1 < d.Length && d[i + 1] is '-' or '+') i++; i++; }
            return double.Parse(d.AsSpan(s, i - s), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        double Flag() { Skip(); return d[i++] - '0'; }
        void To(double a, double b) { if (a != x || b != y || c is 'h' or 'v') path.AddLine((float)x, (float)y, (float)a, (float)b); x = a; y = b; }
        void Curve(double a, double b, double e, double f, double g, double h) { path.AddBezier((float)x, (float)y, (float)a, (float)b, (float)e, (float)f, (float)g, (float)h); cx = e; cy = f; x = g; y = h; }
        while (true)
        {
            Skip(); if (i >= d.Length) break;
            if (char.IsLetter(d[i])) c = d[i++]; else if (c == 'M') c = 'L'; else if (c == 'm') c = 'l';
            bool r = char.IsLower(c); double ox = r ? x : 0, oy = r ? y : 0;
            switch (char.ToUpperInvariant(c))
            {
                case 'M': path.StartFigure(); x = sx = ox + N(); y = sy = oy + N(); break;
                case 'L': { double a = ox + N(), b = oy + N(); if (a == x && b == y) path.AddLine((float)x, (float)y, (float)x + .01f, (float)y); To(a, b); break; }
                case 'H': To(ox + N(), y); break;
                case 'V': To(x, oy + N()); break;
                case 'C': Curve(ox + N(), oy + N(), ox + N(), oy + N(), ox + N(), oy + N()); break;
                case 'S': { bool on = char.ToUpperInvariant(before) is 'C' or 'S'; Curve(on ? 2 * x - cx : x, on ? 2 * y - cy : y, ox + N(), oy + N(), ox + N(), oy + N()); break; }
                case 'Q': { double qx = ox + N(), qy = oy + N(), a = ox + N(), b = oy + N(); Curve(x + (qx - x) * 2 / 3, y + (qy - y) * 2 / 3, a + (qx - a) * 2 / 3, b + (qy - b) * 2 / 3, a, b); break; }
                case 'A': { double rx = N(), ry = N(), turn = N(); bool large = Flag() == 1, sweep = Flag() == 1; Arc(rx, ry, turn, large, sweep, ox + N(), oy + N()); break; }
                case 'Z': path.CloseFigure(); x = sx; y = sy; break;
                default: throw new FormatException("path: " + c);
            }
            before = c;
        }
        return path;

        void Arc(double rx, double ry, double turn, bool large, bool sweep, double ex, double ey)
        {
            if (rx == 0 || ry == 0) { To(ex, ey); return; }
            double a = turn * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a), dx = (x - ex) / 2, dy = (y - ey) / 2, px = cos * dx + sin * dy, py = cos * dy - sin * dx;
            rx = Math.Abs(rx); ry = Math.Abs(ry);
            double l = px * px / (rx * rx) + py * py / (ry * ry); if (l > 1) { rx *= Math.Sqrt(l); ry *= Math.Sqrt(l); }
            double q = Math.Sqrt(Math.Max(0, (rx * rx * ry * ry - rx * rx * py * py - ry * ry * px * px) / (rx * rx * py * py + ry * ry * px * px))) * (large == sweep ? -1 : 1);
            double mx = q * rx * py / ry, my = -q * ry * px / rx, mid = cos * mx - sin * my + (x + ex) / 2, mid2 = sin * mx + cos * my + (y + ey) / 2;
            double from = Math.Atan2((py - my) / ry, (px - mx) / rx), to = Math.Atan2((-py - my) / ry, (-px - mx) / rx), all = to - from;
            if (sweep && all < 0) all += 2 * Math.PI; if (!sweep && all > 0) all -= 2 * Math.PI;
            int n = (int)Math.Ceiling(Math.Abs(all) / (Math.PI / 2) - 1e-9); double step = all / Math.Max(1, n), k = 4.0 / 3 * Math.Tan(step / 4);
            (double, double) P(double u, double v) => (mid + cos * u * rx - sin * v * ry, mid2 + sin * u * rx + cos * v * ry);
            for (int j = 0; j < n; j++)
            {
                double s = from + j * step, t = s + step;
                var (a1, b1) = P(Math.Cos(s) - k * Math.Sin(s), Math.Sin(s) + k * Math.Cos(s)); var (a2, b2) = P(Math.Cos(t) + k * Math.Sin(t), Math.Sin(t) - k * Math.Cos(t)); var (a3, b3) = P(Math.Cos(t), Math.Sin(t));
                Curve(a1, b1, a2, b2, j == n - 1 ? ex : a3, j == n - 1 ? ey : b3);
            }
        }
    }
}
