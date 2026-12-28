using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace SonosControl;

internal enum Look { Off, On, Busy, Failed, Offline }

/// <summary>The pictures of the setup key and the dial: the speakers of PanelTiles, one for each room up to three.</summary>
internal static class Art
{
    public const string Lit = "#FFFFFF", Own = "#22252C";
    private static readonly Color Orange = Color.FromArgb(255, 160, 50), Red = Color.FromArgb(255, 92, 92), Grey = Color.FromArgb(119, 119, 119);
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

    private static Color Ink(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 135 ? Color.FromArgb(16, 18, 22) : Color.White;

    /// <param name="style">border (dark with a rim, white when on), icon (only the speakers) or color (your own background).</param>
    /// <param name="text">Below the speakers: the name, or what went wrong.</param>
    public static string Key(string style, Color own, Look look, int rooms, string text) => Cached($"{style}|{own.ToArgb()}|{look}|{Math.Min(rooms, 3)}|{text}", K, K, g =>
    {
        g.Clear(Color.Black);
        var state = look switch { Look.On => Color.White, Look.Busy => Orange, Look.Failed => Red, Look.Offline => Grey, _ => PanelTiles.Quiet };
        PanelTiles.Ground(g, style, own, state, style != "color" || look != Look.Off);
        bool below = text.Length > 0 || look == Look.Busy;
        Speakers(g, new RectangleF(20, below ? 17 : 29, 104, below ? 74 : 86), Math.Clamp(rooms, 1, 3), look is Look.On or Look.Busy || (look == Look.Off && style != "icon"));
        var ink = look == Look.Failed ? Red : style == "color" ? Ink(own) : look is Look.On ? Color.White : look == Look.Offline ? Grey : Color.FromArgb(200, 204, 212);
        if (look == Look.Busy) foreach (int x in new[] { -18, 0, 18 }) using (var dot = new SolidBrush(Orange)) g.FillEllipse(dot, 72 + x - 5, 112 - 5, 10, 10);
        else if (text.Length > 0) Text(g, text, new RectangleF(10, 98, K - 20, 32), 23, ink);
    });

    /// <summary>One speaker, or two or three beside each other with the middle one in front.</summary>
    private static void Speakers(Graphics g, RectangleF r, int count, bool on)
    {
        float mid = r.X + r.Width / 2;
        void One(float x, float height) => PanelTiles.Speaker(g, x - height * .35f, r.Bottom - height, height / 40, on, height < 44);
        if (count == 2) { float h = Math.Min(r.Height, r.Width / 1.52f); One(mid - h * .39f, h); One(mid + h * .39f, h); return; }
        if (count >= 3) { One(mid - r.Height * .46f, r.Height * .74f); One(mid + r.Height * .46f, r.Height * .74f); }
        One(mid, r.Height);
    }

    /// <summary>Where the cover is on the other dials, while there is no cover.</summary>
    public static string Tile(int rooms, bool playing) => Cached($"tile{Math.Min(rooms, 2)}{playing}", 160, 160, g =>
    {
        using var path = PanelArt.Rounded(new RectangleF(0, 0, 160, 160), 18);
        using var fill = new SolidBrush(ColorTranslator.FromHtml(playing ? "#4a4f5a" : "#2a2d34"));
        g.FillPath(fill, path);
        Speakers(g, new RectangleF(14, 20, 132, 120), Math.Clamp(rooms, 1, 2), playing);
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
        // The white icons (menu, list and the round under the dial) are drawn files: dial-icons.py and docs/icons.
        void Full(Graphics g, int s, Look look)
        {
            var url = Key("border", Color.Black, look, 3, "");
            using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
            using var b = new Bitmap(ms);
            g.DrawImage(b, 0, 0, s, s);
        }
        Save("key-open", 72, (g, s) => { var url = PanelTiles.Key("border", Color.Black, "", false, false); using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])); using var b = new Bitmap(ms); g.DrawImage(b, 0, 0, s, s); });
        Save("key", 72, (g, s) => Full(g, s, Look.Off));
    }
}
