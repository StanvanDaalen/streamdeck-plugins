using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;

namespace StanSpotify;

/// <summary>A cover to cut into pieces. The picture never changes; <paramref name="Song"/> says whose it is.</summary>
internal sealed record CoverArt(string Song, Bitmap Picture)
{
    public string Id { get; } = Song + "|" + Picture.Width;
}

/// <summary>Draws what goes over several keys: the cover in pieces, and the title with the timeline.</summary>
internal static class BlockArt
{
    /// <summary>A key, and the space between two keys on the same scale: the picture runs on behind it.</summary>
    public const int Side = 144, Gap = 21;

    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);

    internal static string JpegUrl(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        using var quality = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(Encoder.Quality, 91L) } };
        bmp.Save(ms, Jpeg, quality);
        return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>
    /// One key of a cover over <paramref name="size"/> × <paramref name="size"/> keys. <paramref name="mix"/>: how far
    /// <paramref name="now"/> has come in over <paramref name="before"/>; <paramref name="dim"/>: 1 = paused.
    /// </summary>
    public static Bitmap Piece(CoverArt? now, CoverArt? before, double mix, double dim, int size, int column, int row)
    {
        var bmp = new Bitmap(Side, Side, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (mix < 1) Part(g, before, 1, size, column, row);
        Part(g, now, mix, size, column, row);
        if (dim > 0)
        {
            using var shade = new SolidBrush(Color.FromArgb((int)(150 * dim), 0, 0, 0));
            g.FillRectangle(shade, 0, 0, Side, Side);
        }
        return bmp;
    }

    private static void Part(Graphics g, CoverArt? cover, double opacity, int size, int column, int row)
    {
        if (opacity <= 0) return;
        int whole = size * Side + (size - 1) * Gap, step = Side + Gap;
        using var look = new ImageAttributes();
        look.SetWrapMode(WrapMode.TileFlipXY);
        look.SetColorMatrix(new ColorMatrix { Matrix33 = (float)opacity });
        if (cover == null)
        {
            // Nothing plays: a grey sleeve with a note in the middle.
            using var sleeve = new SolidBrush(Color.FromArgb((int)(255 * opacity), 0x22, 0x23, 0x27));
            g.FillRectangle(sleeve, 0, 0, Side, Side);
            int note = whole * 2 / 5, at = (whole - note) / 2;
            using var icon = KeyArt.Glyph("nowPlaying", Color.FromArgb(0x55, 0x57, 0x5E), note);
            g.DrawImage(icon, new Rectangle(at - column * step, at - row * step, note, note), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, look);
            return;
        }
        lock (cover.Picture) // GDI+ pictures can only be read by one at a time
        {
            float scale = cover.Picture.Width / (float)whole;
            g.DrawImage(cover.Picture, new Rectangle(0, 0, Side, Side), column * step * scale, row * step * scale, Side * scale, Side * scale, GraphicsUnit.Pixel, look);
        }
    }

    // ---------- title and artist ----------

    private const int First = 16, Inner = 4, BarWidth = 8;
    private const string Face = "Segoe UI Variable Display Semib";
    private static readonly string TitleFont = Exists(Face) ? Face : "Segoe UI Semibold";

    private static bool Exists(string name)
    {
        using var f = new Font(name, 12, GraphicsUnit.Pixel);
        return f.Name == name;
    }

    /// <summary>A line of text cut into what stands on each key, in the size that fits.</summary>
    public sealed record Line(string[] Parts, float Size);

    /// <summary>
    /// Spreads a text over the keys. No letter ends up half on one key and half on the next, and a word that would only
    /// just begin on a key starts on the next one.
    /// </summary>
    public static Line Spread(string text, bool title, int keys)
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        float most = title ? 36 : 25, least = title ? 27 : 21;
        for (float size = most; ; size -= 1.5f)
        {
            using var font = FontOf(title, size);
            var parts = Fill(g, text, font, keys, out bool all);
            if (all || size - 1.5f < least) return new Line(parts, size);
        }
    }

    private static Font FontOf(bool title, float size) => new(title ? TitleFont : "Segoe UI", size, GraphicsUnit.Pixel);

    private static float Room(int key, int keys) => Side - (key == 0 ? First : Inner) - (key == keys - 1 ? First : Inner);

    private static string[] Fill(Graphics g, string text, Font font, int keys, out bool all)
    {
        var parts = new string[keys];
        Array.Fill(parts, "");
        all = true;
        int at = 0;
        for (int k = 0; k < keys && at < text.Length; k++)
        {
            float room = Room(k, keys);
            var rest = text[at..];
            if (LyricsArt.Width(g, rest, font) <= room) { parts[k] = rest; at = text.Length; break; }
            if (k == keys - 1) { parts[k] = LyricsArt.Cut(g, rest, font, room); all = false; break; }
            int n = 1;
            while (n < rest.Length && LyricsArt.Width(g, rest[..(n + 1)], font) <= room) n++;
            if (char.IsLowSurrogate(rest[n]) && n > 1) n--;
            // One or two letters of a word before the edge: the word starts on the next key.
            int space = rest.LastIndexOf(' ', n);
            if (space > 0 && n - space <= 3) n = space;
            parts[k] = rest[..n];
            at += n;
            while (at < text.Length && text[at] == ' ') at++;
        }
        return parts;
    }

    /// <summary>
    /// One key of the title. <paramref name="played"/>: 0-1, null: no timeline. <paramref name="strength"/>: the words fade in with a new song.
    /// </summary>
    public static Bitmap Title(Line title, Line artist, double? played, double strength, bool framed, bool running, int key, int keys, Color? back = null)
    {
        var bmp = new Bitmap(Side, Side, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        if (framed) KeyArt.WideFrame(g, key, keys, running, back);
        var ink = back is { } color ? KeyArt.Ink(color) : Color.White;
        float x = key == 0 ? First : Inner;
        bool bar = played != null, two = artist.Parts.Any(p => p.Length > 0);
        float titleY = (bar ? 50 : 64) - (two ? 0 : -14) - title.Size * 0.66f, artistY = (bar ? 84 : 100) - artist.Size * 0.66f;
        int alpha = (int)(255 * Math.Clamp(strength, 0, 1));
        using (var font = FontOf(true, title.Size))
        using (var white = new SolidBrush(Color.FromArgb(running ? alpha : alpha / 2, ink)))
            g.DrawString(title.Parts[key], font, white, x, titleY, StringFormat.GenericTypographic);
        using (var font = FontOf(false, artist.Size))
        using (var grey = new SolidBrush(back != null ? Color.FromArgb(alpha * 4 / 5, ink) : Color.FromArgb(alpha, 0xB9, 0xBD, 0xC7)))
            g.DrawString(artist.Parts[key], font, grey, x, artistY, StringFormat.GenericTypographic);
        if (played is { } p)
        {
            float from = First + 2, to = keys * Side - First - 2, shift = key * Side;
            using var track = new SolidBrush(back != null ? Color.FromArgb(70, ink) : Color.FromArgb(0x45, 0x48, 0x50));
            using var fill = new SolidBrush(back != null ? ink : KeyArt.Green);
            using (var path = PanelArt.Rounded(new RectangleF(from - shift, 108, to - from, BarWidth), BarWidth / 2f)) g.FillPath(track, path);
            using (var path = PanelArt.Rounded(new RectangleF(from - shift, 108, Math.Max(BarWidth, BarEnd(p, keys) - from), BarWidth), BarWidth / 2f)) g.FillPath(fill, path);
        }
        return bmp;
    }

    /// <summary>Where the timeline ends, in pixels from the left of the first key; steps of two pixels keep the pictures few.</summary>
    public static int BarEnd(double played, int keys)
    {
        float from = First + 2, to = keys * Side - First - 2;
        return (int)(Math.Round((from + (to - from) * Math.Clamp(played, 0, 1)) / 2) * 2);
    }
}
