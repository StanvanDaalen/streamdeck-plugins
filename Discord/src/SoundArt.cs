using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace DiscordControl;

/// <summary>How the keys of the soundboard look; drawn inside <see cref="Block.Use"/>.</summary>
internal static class SoundArt
{
    private const int K = Block.Side;
    private static readonly Color Off = Color.FromArgb(0x6B, 0x70, 0x7C);

    private static string Key(Action<Graphics> draw)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) { Ready(g); draw(g); }
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static void Ready(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
    }

    /// <summary>The background, also for a key that stands alone.</summary>
    private static void Ground(Graphics g, Color color, bool full, bool lit)
    {
        using (Block.Use(Block.Now.Joined ? Block.Now : Block.Now with { Tint = Block.Now.Tint ?? color }))
            if (full || lit) Block.Wash(g, color, 1, lit); else Block.Glow(g, color);
    }

    public static string Sound(string name, Image? picture, Color color, bool dim, bool lit, double? played = null, bool photo = false) => Key(g => Sound(g, name, picture, color, dim, lit, played, photo));

    internal static void Sound(Graphics g, string name, Image? picture, Color color, bool dim, bool lit, double? played, bool photo)
    {
        if (dim) color = Off;
        Ground(g, color, false, lit);
        if (photo && picture != null) Photo(g, picture, name, dim);
        else
        {
            // Two lines, a little smaller if need be; three only for a name that does not go in two.
            var lines = Wrap(g, name, 114, 2, 22, out var font);
            if (lines[^1].EndsWith('…')) { font.Dispose(); lines = Wrap(g, name, 114, 3, 18, out font); }
            using (font)
            {
                float line = font.Size * 1.16f, text = lines.Count * line, size = lines.Count > 2 ? 36 : 50, top = (K - size - 6 - text) / 2;
                var box = new RectangleF((K - size) / 2, top, size, size);
                if (picture != null) Picture(g, picture, box, dim ? .45f : 1); else Loud(g, box, dim);
                Lines(g, lines, font, top + size + 6 + line / 2, dim ? Color.FromArgb(0x9A, 0x9E, 0xA8) : Color.White);
            }
        }
        Block.Rim(g, color);
        if (played is { } part) Turn(g, part);
    }

    /// <summary>While it plays: the rim is dark and gets its color back clockwise, from the top. Without rims the whole key does.</summary>
    private static void Turn(Graphics g, double played)
    {
        float from = 360 * (float)Math.Clamp(played, 0, 1);
        if (from >= 360) return;
        bool bare = Block.Now.Bare;
        using var shape = Block.Shape(new RectangleF(0, 0, K, K), Block.Round);
        using var over = new Bitmap(K, K, PixelFormat.Format32bppPArgb);
        using (var o = Graphics.FromImage(over))
        {
            Ready(o);
            using var dark = new SolidBrush(Color.FromArgb(bare ? 140 : 175, 0, 0, 0));
            o.FillPie(dark, -K, -K, 3 * K, 3 * K, from - 90, 360 - from);
            if (!bare)
            {
                o.CompositingMode = CompositingMode.SourceCopy;
                float rim = Block.Edge + 3.4f;
                using var inside = Block.Shape(new RectangleF(rim, rim, K - 2 * rim, K - 2 * rim), Block.Round - 6.4f);
                o.FillPath(Brushes.Transparent, inside);
            }
        }
        using var brush = new TextureBrush(over);
        if (bare) g.FillPath(brush, shape); else g.FillRectangle(brush, 0, 0, K, K);
    }

    /// <summary>A picture of your own fills the key, with the name over the dark lower part.</summary>
    private static void Photo(Graphics g, Image picture, string name, bool dim)
    {
        using var shape = Block.Shape(new RectangleF(0, 0, K, K), Block.Round);
        float scale = Math.Max(K / (float)picture.Width, K / (float)picture.Height), w = K / scale, h = K / scale;
        using (var fitted = new Bitmap(K, K, PixelFormat.Format32bppPArgb))
        {
            using (var f = Graphics.FromImage(fitted)) { Ready(f); using var edge = new ImageAttributes(); edge.SetWrapMode(WrapMode.TileFlipXY); f.DrawImage(picture, new Rectangle(0, 0, K, K), (picture.Width - w) / 2, (picture.Height - h) / 2, w, h, GraphicsUnit.Pixel, edge); }
            using var brush = new TextureBrush(fitted);
            g.FillPath(brush, shape); // no clip: that has a rough edge
        }
        if (dim) { using var grey = new SolidBrush(Color.FromArgb(150, 17, 18, 22)); g.FillPath(grey, shape); }
        if (name.Length == 0) return;
        var lines = Wrap(g, name, 114, 2, 22, out var font);
        using (font)
        {
            float line = font.Size * 1.14f, from = K - 17 - lines.Count * line;
            using (var dark = new LinearGradientBrush(new PointF(0, from - 34), new PointF(0, K), Color.Transparent, Color.Transparent))
            {
                dark.InterpolationColors = new ColorBlend { Colors = new[] { Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(190, 0, 0, 0), Color.FromArgb(225, 0, 0, 0) }, Positions = new[] { 0f, .02f, .5f, 1f } };
                using var part = new Region(shape); part.Intersect(new RectangleF(0, from - 33, K, K));
                g.FillRegion(dark, part);
            }
            Lines(g, lines, font, from + line / 2, Color.White);
        }
    }

    private static void Picture(Graphics g, Image picture, RectangleF box, float alpha)
    {
        float scale = Math.Min(box.Width / picture.Width, box.Height / picture.Height), w = picture.Width * scale, h = picture.Height * scale;
        using var att = new ImageAttributes();
        att.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
        g.DrawImage(picture, new[] { new PointF(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2), new(box.X + (box.Width + w) / 2, box.Y + (box.Height - h) / 2), new(box.X + (box.Width - w) / 2, box.Y + (box.Height + h) / 2) },
            new RectangleF(0, 0, picture.Width, picture.Height), GraphicsUnit.Pixel, att);
    }

    /// <summary>A speaker, for a sound without a picture.</summary>
    private static void Loud(Graphics g, RectangleF box, bool dim)
    {
        var state = g.Save();
        g.TranslateTransform(box.X, box.Y); g.ScaleTransform(box.Width / 24, box.Height / 24);
        var ink = dim ? Color.FromArgb(0x9A, 0x9E, 0xA8) : Color.White;
        using var fill = new SolidBrush(ink);
        using var pen = new Pen(ink, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.FillPolygon(fill, new PointF[] { new(3, 9), new(7, 9), new(12, 4.5f), new(12, 19.5f), new(7, 15), new(3, 15) });
        g.DrawArc(pen, 11, 8.5f, 6, 7, -60, 120); g.DrawArc(pen, 9.5f, 5, 11.5f, 14, -58, 116);
        g.Restore(state);
    }

    /// <summary>To the next sounds, with where you are.</summary>
    /// <param name="from">The part before, for the first half second: the arrow flies off and comes back, the number rolls.</param>
    /// <param name="way">1: on, -1: back.</param>
    public static string Next(int part, int parts, Color color, int from = 0, int way = 0, double ms = 9999) => Key(g =>
    {
        Ground(g, color, true, false);
        using var pen = new Pen(Color.White, 10) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        void Arrow(double x) => g.DrawLines(pen, new PointF[] { new((float)x + 58, 30), new((float)x + 84, 56), new((float)x + 58, 82) });
        static double Part(double t, double a, double b) => Math.Clamp((t - a) / (b - a), 0, 1);
        double Smooth(double t) => Moment.Ease(t, .4, 0, .2, 1);
        var all = g.Save();
        g.SetClip(new Rectangle(15, 15, 114, 80));
        if (way == 0 || ms >= 500) Arrow(0);
        else if (ms < 220) Arrow(ms < 66 ? -10 * way * Moment.Ease(Part(ms, 0, 66), .4, 0, .6, 1) : way * (-10 + 105 * Moment.Ease(Part(ms, 66, 220), .6, 0, .9, .5)));
        else Arrow(ms < 395 ? way * (-95 + 104 * Moment.Ease(Part(ms, 200, 395), .1, .6, .4, 1)) : way * (9 - 9 * Moment.Ease(Part(ms, 395, 500), .4, 0, .6, 1)));
        g.Restore(all);
        using var font = new Font("Segoe UI Semibold", 25, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(Color.White);
        float up = font.Size * font.FontFamily.GetCellAscent(font.Style) / font.FontFamily.GetEmHeight(font.Style);
        g.DrawString($"/ {parts}", font, ink, 66, 120 - up, StringFormat.GenericTypographic);
        void Number(int n, double y) { var t = $"{n + 1}"; g.DrawString(t, font, ink, 59 - g.MeasureString(t, font, 999, StringFormat.GenericTypographic).Width, (float)(120 - up + y), StringFormat.GenericTypographic); }
        all = g.Save();
        double rolled = way == 0 ? 1 : Smooth(Part(ms, 100, 380));
        if (rolled < 1) { g.SetClip(new Rectangle(30, 98, 34, 28)); Number(from, -30 * way * rolled); }
        Number(part, 30 * way * (1 - rolled));
        g.Restore(all);
        Block.Rim(g, color);
    });

    public static string Empty(string text) => Key(g =>
    {
        Ground(g, Off, false, false);
        if (text.Length > 0) { var lines = Wrap(g, text, 114, 4, 20, out var font); using (font) Lines(g, lines, font, 72 - (lines.Count - 1) * font.Size * .58f, Color.FromArgb(0xC0, 0xC4, 0xCC)); }
    });

    private static void Lines(Graphics g, List<string> lines, Font font, float middle, Color color)
    {
        using var brush = new SolidBrush(color);
        using var center = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        for (int i = 0; i < lines.Count; i++) g.DrawString(lines[i], font, brush, new PointF(72, middle + i * font.Size * 1.16f), center);
    }

    /// <summary>The name in whole words over a few lines, in the largest letters that fit; only a name that is far too long is cut.</summary>
    private static List<string> Wrap(Graphics g, string text, float width, int most, float size, out Font font)
    {
        text = text.Trim();
        float Wide(string s, Font f) => g.MeasureString(s, f, 9999, StringFormat.GenericTypographic).Width;
        List<string> lines = new();
        for (; ; size -= 1)
        {
            font = new Font("Segoe UI Semibold", size, GraphicsUnit.Pixel);
            lines = new() { "" };
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (lines[^1].Length == 0) lines[^1] = word;
                else if (Wide(lines[^1] + " " + word, font) <= width) lines[^1] += " " + word;
                else lines.Add(word);
            var f = font;
            if (lines.Count <= most && lines.All(l => Wide(l, f) <= width)) return lines;
            if (size <= 16) break;
            font.Dispose();
        }
        var small = font;
        lines = lines.Take(most).Select((l, i) => { bool cut = i == most - 1 && lines.Count > most; while (l.Length > 1 && Wide(cut ? l + "…" : l, small) > width) { l = l[..^1].TrimEnd(); cut = true; } return cut ? l + "…" : l; }).ToList();
        return lines;
    }

    /// <summary>"--soundkeys list.json": draws keys to files, for the pictures of keys of another plugin. Each has out, name, picture, color, and rim "off".</summary>
    public static int Write(string list)
    {
        foreach (var k in JsonNode.Parse(File.ReadAllText(list))!.AsArray().OfType<JsonObject>())
        {
            using var picture = (string?)k["picture"] is { Length: > 0 } p ? new Bitmap(p) : null;
            using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            {
                Ready(g);
                var color = ColorTranslator.FromHtml((string?)k["color"] ?? "#5865f2");
                using (Block.Use(BlockPlace.Alone with { Bare = (string?)k["rim"] == "off" })) Sound(g, (string?)k["name"] ?? "", picture, color, (bool?)k["dim"] ?? false, (bool?)k["lit"] ?? false, 0, (bool?)k["photo"] ?? false);
            }
            b.Save((string)k["out"]!, ImageFormat.Png);
        }
        return 0;
    }
}
