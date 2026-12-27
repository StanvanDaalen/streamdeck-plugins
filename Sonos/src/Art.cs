using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace SonosControl;

internal enum Look { Off, On, Busy, Failed, Offline }

/// <summary>The pictures of the key and the dial: flat speakers, one for each room up to three.</summary>
internal static class Art
{
    public const string Teal = "#2EC4B6";
    private static readonly Color Accent = ColorTranslator.FromHtml(Teal), Orange = Color.FromArgb(255, 160, 50), Red = Color.FromArgb(255, 92, 92), Grey = Color.FromArgb(119, 119, 119), Plane = Color.FromArgb(17, 19, 23);
    private const int K = 144;
    private static readonly Dictionary<string, string> Cache = new();

    private static Graphics Canvas(Image b)
    {
        var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    private static string Url(Bitmap b)
    {
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static string Cached(string id, int w, int h, Action<Graphics> draw)
    {
        lock (Cache) if (Cache.TryGetValue(id, out var hit)) return hit;
        using var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Canvas(b)) draw(g);
        var url = Url(b);
        lock (Cache) { if (Cache.Count > 64) Cache.Clear(); Cache[id] = url; }
        return url;
    }

    private static Color Mix(Color a, Color b, float t) => Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    private static Color Ink(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 135 ? Color.FromArgb(16, 18, 22) : Color.White;

    /// <param name="style">border (dark with a rim, filled when on), icon (only the icon) or color (your own background).</param>
    /// <param name="text">Below the speakers: the name, or what went wrong.</param>
    public static string Key(string style, Color own, Look look, int rooms, string text) => Cached($"{style}|{own.ToArgb()}|{look}|{Math.Min(rooms, 3)}|{text}", K, K, g =>
    {
        bool on = look == Look.On;
        var state = look switch { Look.Busy => Orange, Look.Failed => Red, Look.Offline => Grey, _ => Accent };
        Color back, ink;
        if (style == "color")
        {
            back = on || look == Look.Busy ? own : Mix(own, Color.Black, .62f);
            ink = Ink(back);
            if (!on && look != Look.Busy) ink = Mix(ink, back, .3f);
        }
        else if (style == "icon") (back, ink) = (Color.Black, look == Look.Off ? Color.FromArgb(150, 156, 168) : state);
        else (back, ink) = on ? (Accent, Ink(Accent)) : (Plane, look is Look.Offline ? Grey : Color.FromArgb(200, 204, 212));
        g.Clear(Color.Black);
        if (style != "icon")
        {
            using var tile = PanelArt.Rounded(new RectangleF(3, 3, K - 6, K - 6), 18);
            using var fill = new SolidBrush(back);
            g.FillPath(fill, tile);
            var rim = style == "color" ? (look is Look.Busy or Look.Failed ? state : (Color?)null) : look == Look.Off ? Mix(Accent, Plane, .25f) : state;
            if (rim is { } c) using (var pen = new Pen(c, 5)) g.DrawPath(pen, tile);
        }
        Speakers(g, new RectangleF(24, text.Length > 0 || look == Look.Busy ? 20 : 34, 96, 76), Math.Clamp(rooms, 1, 3), ink, back);
        if (look == Look.Busy) foreach (int x in new[] { -18, 0, 18 }) using (var dot = new SolidBrush(ink)) g.FillEllipse(dot, 72 + x - 5, 112 - 5, 10, 10);
        else if (text.Length > 0) Text(g, text, new RectangleF(10, 98, K - 20, 32), 23, look == Look.Failed && style != "color" ? Red : ink);
    });

    /// <summary>One speaker, or two or three beside each other with the middle one in front.</summary>
    private static void Speakers(Graphics g, RectangleF r, int count, Color ink, Color back)
    {
        float h = r.Height, w = h * .6f, mid = r.X + r.Width / 2;
        void One(float x, float scale)
        {
            float hh = h * scale, ww = w * scale;
            var box = new RectangleF(x - ww / 2, r.Bottom - hh, ww, hh);
            using var body = PanelArt.Rounded(box, ww * .2f);
            using var fill = new SolidBrush(ink);
            using var hole = new SolidBrush(back);
            using (var gap = new Pen(back, h * .1f)) g.DrawPath(gap, body);
            g.FillPath(fill, body);
            float small = ww * .2f, large = ww * .56f;
            g.FillEllipse(hole, x - small / 2, box.Y + hh * .15f, small, small);
            g.FillEllipse(hole, x - large / 2, box.Y + hh * .42f, large, large);
            g.FillEllipse(fill, x - large * .2f, box.Y + hh * .42f + large * .3f, large * .4f, large * .4f);
        }
        if (count == 2) { One(mid - w * .6f, .92f); One(mid + w * .6f, .92f); return; }
        if (count >= 3) { One(mid - w * .82f, .72f); One(mid + w * .82f, .72f); }
        One(mid, 1);
    }

    /// <summary>Where the cover is on the other dials, while there is no cover.</summary>
    public static string Tile(int rooms, bool playing) => Cached($"tile{Math.Min(rooms, 3)}{playing}", 80, 80, g =>
    {
        var back = playing ? Accent : Color.FromArgb(0x33, 0x33, 0x33);
        using var path = PanelArt.Rounded(new RectangleF(0, 0, 80, 80), 10);
        using var fill = new SolidBrush(back);
        g.FillPath(fill, path);
        Speakers(g, new RectangleF(14, 17, 52, 46), Math.Clamp(rooms, 1, 3), playing ? Ink(back) : Color.FromArgb(0x99, 0x99, 0x99), back);
    });

    /// <summary>The cover with round corners, darker while paused.</summary>
    public static string? Cover(byte[] picture, bool playing)
    {
        try
        {
            using var ms = new MemoryStream(picture);
            using var from = new Bitmap(ms);
            using var b = new Bitmap(80, 80, PixelFormat.Format32bppArgb);
            using (var g = Canvas(b))
            {
                using var small = new Bitmap(80, 80, PixelFormat.Format32bppArgb);
                using (var s = Canvas(small))
                {
                    float side = Math.Min(from.Width, from.Height);
                    s.DrawImage(from, new RectangleF(0, 0, 80, 80), new RectangleF((from.Width - side) / 2, (from.Height - side) / 2, side, side), GraphicsUnit.Pixel);
                    if (!playing) using (var dark = new SolidBrush(Color.FromArgb(130, 0, 0, 0))) s.FillRectangle(dark, 0, 0, 80, 80);
                }
                using var path = PanelArt.Rounded(new RectangleF(0, 0, 80, 80), 8);
                using var brush = new TextureBrush(small);
                g.FillPath(brush, path);
            }
            return Url(b);
        }
        catch (Exception e) when (e is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { return null; }
    }

    /// <summary>The small speaker at the left of the percentage, struck through while muted.</summary>
    public static string VolumeIcon(bool muted)
    {
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path fill=\"#fff\" d=\"M3 9v6h4l5 5V4L7 9H3z\"/>"
            + (muted ? "<path d=\"M16 9l5 6M21 9l-5 6\" stroke=\"#fff\" stroke-width=\"2\" stroke-linecap=\"round\"/>"
                     : "<path d=\"M15.5 8.5a5 5 0 0 1 0 7M18 6a8.5 8.5 0 0 1 0 12\" fill=\"none\" stroke=\"#fff\" stroke-width=\"2\" stroke-linecap=\"round\"/>") + "</svg>";
        return "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg));
    }

    private static void Text(Graphics g, string text, RectangleF r, float size, Color color)
    {
        using var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        using var brush = new SolidBrush(color);
        for (float s = size; ; s--)
        {
            using var font = new Font("Segoe UI Semibold", s, GraphicsUnit.Pixel);
            if (s > size * .7f && g.MeasureString(text, font, 2000, f).Width > r.Width) continue;
            g.DrawString(text, font, brush, r, f);
            return;
        }
    }

    // ---------- icons in the Stream Deck app ----------

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, int size, Action<Graphics, int> draw)
        {
            foreach (var (s, end) in new[] { (size, ".png"), (size * 2, "@2x.png") })
            {
                using var b = new Bitmap(s, s, PixelFormat.Format32bppArgb);
                using (var g = Canvas(b)) draw(g, s);
                b.Save(Path.Combine(dir, name + end), ImageFormat.Png);
            }
        }
        // The holes have to be see-through in the white icons: drawn in black first, and black becomes clear.
        void White(Graphics g, int s, int count)
        {
            const int Large = 320;
            using var big = new Bitmap(Large, Large, PixelFormat.Format32bppArgb);
            using (var b = Canvas(big)) { b.Clear(Color.Black); Speakers(b, new RectangleF(10, count == 1 ? 20 : 50, 300, count == 1 ? 280 : 220), count, Color.White, Color.Black); }
            using var a = new ImageAttributes();
            a.SetColorMatrix(new ColorMatrix([[0, 0, 0, 1, 0], [0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [1, 1, 1, 0, 1]]));
            g.DrawImage(big, new Rectangle(0, 0, s, s), 0, 0, Large, Large, GraphicsUnit.Pixel, a);
        }
        Save("action-setup", 20, (g, s) => White(g, s, 3));
        Save("action-dial", 20, (g, s) => White(g, s, 1));
        Save("action-open", 20, (g, s) => White(g, s, 2));
        Save("category", 28, (g, s) => White(g, s, 3));
        void Full(Graphics g, int s, Look look)
        {
            var url = Key("border", Accent, look, 3, "");
            using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            using var b = new Bitmap(ms);
            g.DrawImage(b, 0, 0, s, s);
        }
        Save("key-open", 72, (g, s) => { var url = PanelTiles.Key("border", Color.Black, "", false, false); using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])); using var b = new Bitmap(ms); g.DrawImage(b, 0, 0, s, s); });
        Save("key", 72, (g, s) => Full(g, s, Look.Off));
        Save("plugin", 256, (g, s) => { using var p = PanelArt.Rounded(new RectangleF(0, 0, s, s), s * .18f); using var f = new SolidBrush(Accent); g.FillPath(f, p); Speakers(g, new RectangleF(s * .14f, s * .24f, s * .72f, s * .52f), 3, Ink(Accent), Accent); });
    }
}
