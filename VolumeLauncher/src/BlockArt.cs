using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace GameVolume;

/// <summary>
/// Draws what goes over several keys (PluginBlocks.cs): the picture of the episode, its title with the timeline, and what
/// you watched last. Each is drawn as one picture that runs on behind the space between the keys, and then cut into pieces.
/// </summary>
internal static partial class BlockArt
{
    public const int Side = 144, Gap = 40;
    private const int Step = Side + Gap;
    private static readonly Color Soft = ColorTranslator.FromHtml("#D5D8DE"), Ground = ColorTranslator.FromHtml("#17191E");

    /// <summary>What there is to show. Left and Ends are empty when that is not known.</summary>
    public sealed record Scene(string Name, string Episode, string? Service, (string Light, string Dark) Colors, double? Done, string Left, string Ends, bool Playing, string Busy);

    public static int Wide(int keys) => keys * Step - Gap;

    // ---------- pieces ----------

    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);

    /// <summary>One key of the whole. <paramref name="mix"/>: how far it has come in over <paramref name="before"/>.</summary>
    public static string Piece(Bitmap whole, Bitmap? before, double mix, int column, int row, bool photo, Bitmap? about = null, (Color Color, int Size)? rim = null, Bitmap? info = null)
    {
        using var bmp = new Bitmap(Side, Side, photo ? PixelFormat.Format24bppRgb : PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            var to = new Rectangle(0, 0, Side, Side);
            if (photo) g.Clear(Color.Black);
            if (before != null && mix < 1) g.DrawImage(before, to, column * Step, row * Step, Side, Side, GraphicsUnit.Pixel);
            using var look = new ImageAttributes();
            look.SetColorMatrix(new ColorMatrix { Matrix33 = (float)Math.Clamp(before == null ? 1 : mix, 0, 1) });
            g.DrawImage(whole, to, column * Step, row * Step, Side, Side, GraphicsUnit.Pixel, look);
            if (about != null) g.DrawImage(about, to, column * Step, 0, Side, Side, GraphicsUnit.Pixel);
            if (info != null) WordShadow.Lay(bmp, info);
            if (rim is { } r && !GameVolume.Block.Now.Bare)
            {
                // One rim around all of them.
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(-column * Step, -row * Step);
                using var brush = new SolidBrush(r.Color);
                GameVolume.Block.WideRim(g, brush, Wide(r.Size), Wide(r.Size));
            }
        }
        // A JPEG smears the color of a rim over the picture: only while it moves.
        if (!photo || rim != null && !GameVolume.Block.Now.Bare && mix >= 1) return ArtworkService.DataUrl(bmp);
        using var ms = new MemoryStream();
        using var quality = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 91L) } };
        bmp.Save(ms, Jpeg, quality);
        return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
    }

    // ---------- the parts ----------

    private static Graphics Start(Bitmap b)
    {
        var g = ArtworkService.HighQuality(b);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    /// <summary>The picture over all of it, with faces on the keys. When words in it would be cut through, and always for videos, it stands whole on the
    /// upper rows and the last one is calm.</summary>
    private static void Back(Graphics g, Bitmap? art, (string Light, string Dark) colors, int keys, bool videos)
    {
        int whole = Wide(keys);
        if (art == null) { Plain(g, colors, whole, whole); return; }
        lock (art)
        {
            var seen = Framing.Of(art);
            var (part, cuts) = Framing.Choose(art.Size, seen, keys, keys);
            if (!(cuts || videos) || keys == 1 && art.Height >= art.Width) { Draw(g, art, new Rectangle(0, 0, whole, whole), part); return; }
            if (keys == 1) Blurred(g, art, new Rectangle(0, 0, whole, whole), new RectangleF(0, 0, art.Width, art.Height), 130);
            if (keys == 1) { int high = whole * art.Height / art.Width; Draw(g, art, new Rectangle(0, 9, whole, high), new RectangleF(0, 0, art.Width, art.Height)); return; }
            // Below it the colors of its lowest part run on, so all of it is one picture.
            int high1 = Wide(keys - 1);
            var shown = Framing.Choose(art.Size, seen, keys, keys - 1).Part;
            Blurred(g, art, new Rectangle(0, high1, whole, whole - high1), new RectangleF(shown.X, shown.Bottom - shown.Height * .3f, shown.Width, shown.Height * .3f), 150);
            Draw(g, art, new Rectangle(0, 0, whole, high1), shown);
            Shade(g, whole, high1 - 70, high1, 0, 150);
        }
    }

    /// <summary>A picture to stand below a band on one key, 6 wide and 5 high: from its very top. When that cuts through words all of it, with its colors below.</summary>
    public static string Under(Bitmap art)
    {
        using var b = new Bitmap(240, 200, PixelFormat.Format24bppRgb);
        using (var g = Start(b))
            lock (art)
            {
                var (part, cuts) = Framing.FromTop(art.Size, Framing.Of(art), 1.2f);
                if (cuts && art.Width > art.Height && Framing.Of(art).Faces.Length == 0)
                {
                    int high = 240 * art.Height / art.Width;
                    Blurred(g, art, new Rectangle(0, 0, 240, 200), new RectangleF(0, art.Height * .7f, art.Width, art.Height * .3f), 110);
                    Draw(g, art, new Rectangle(0, 0, 240, high), new RectangleF(0, 0, art.Width, art.Height));
                }
                else Draw(g, art, new Rectangle(0, 0, 240, 200), part);
            }
        using var ms = new MemoryStream();
        using var quality = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 91L) } };
        b.Save(ms, Jpeg, quality);
        return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>A picture for one key, as an address.</summary>
    public static string Single(Bitmap art, bool videos)
    {
        using var b = new Bitmap(Side, Side, PixelFormat.Format24bppRgb);
        using (var g = Start(b)) Back(g, art, default, 1, videos);
        return Piece(b, null, 1, 0, 0, true);
    }

    private static void Plain(Graphics g, (string Light, string Dark) colors, int width, int height)
    {
        using var fill = new LinearGradientBrush(new Rectangle(-1, -1, width + 2, height + 2), ColorTranslator.FromHtml(colors.Light), ColorTranslator.FromHtml(colors.Dark), 60f);
        g.FillRectangle(fill, 0, 0, width, height);
    }

    private static void Draw(Graphics g, Bitmap art, Rectangle to, RectangleF part)
    {
        using var edge = new ImageAttributes();
        edge.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(art, to, part.X, part.Y, part.Width, part.Height, GraphicsUnit.Pixel, edge);
    }

    /// <summary>Only its colors, darker: shrunk to a few pixels and stretched again.</summary>
    private static void Blurred(Graphics g, Bitmap art, Rectangle to, RectangleF part, int dark)
    {
        using var few = new Bitmap(6, 6, PixelFormat.Format24bppRgb);
        using (var f = ArtworkService.HighQuality(few)) Draw(f, art, new Rectangle(0, 0, 6, 6), part);
        using var more = new Bitmap(36, 36, PixelFormat.Format24bppRgb);
        using (var m = ArtworkService.HighQuality(more)) Draw(m, few, new Rectangle(0, 0, 36, 36), new RectangleF(0, 0, 6, 6));
        Draw(g, more, to, new RectangleF(0, 0, 36, 36));
        using var shade = new SolidBrush(Color.FromArgb(dark, Color.Black));
        g.FillRectangle(shade, to);
    }

    private static void Shade(Graphics g, int width, float from, float to, int alphaFrom, int alphaTo)
    {
        using var shade = new LinearGradientBrush(new RectangleF(0, from - 1, width, to - from + 2), Color.FromArgb(alphaFrom, Color.Black), Color.FromArgb(alphaTo, Color.Black), 90f);
        g.FillRectangle(shade, 0, from, width, to - from);
    }

    private static void Logo(Graphics g, string? service, float x, float y, float size, bool dark = false)
    {
        if (SeriesArt.LogoPicture(service) is not { } logo) return;
        float side = logo.White ? size / .74f : size, off = (side - size) / 2; // the white ones have space around them
        using var paint = new ImageAttributes();
        if (dark && logo.White) paint.SetColorMatrix(new ColorMatrix(new float[][] { [0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 1, 0], [.067f, .075f, .094f, 0, 1] }));
        lock (logo.Picture)
            g.DrawImage(logo.Picture, Rectangle.Round(new RectangleF(x - off, y - off, side, side)), 0, 0, logo.Picture.Width, logo.Picture.Height, GraphicsUnit.Pixel, paint);
    }

    private static void Triangle(Graphics g, Color color, float x, float y, float w, float h)
    {
        using var brush = new SolidBrush(color);
        using var pen = new Pen(color, h / 9) { LineJoin = LineJoin.Round };
        var points = new[] { new PointF(x, y - h / 2), new PointF(x, y + h / 2), new PointF(x + w, y) };
        g.FillPolygon(brush, points);
        g.DrawPolygon(pen, points);
    }

    private static void Bar(Graphics g, float x, float y, float width, float height, double done, Color track, Color fill)
    {
        using (var back = new SolidBrush(track)) using (var path = PanelArt.Rounded(new RectangleF(x, y, width, height), height / 2)) g.FillPath(back, path);
        if (done <= 0) return;
        using (var front = new SolidBrush(fill)) using (var path = PanelArt.Rounded(new RectangleF(x, y, Math.Max(height, BarWidth(width, done)), height), height / 2)) g.FillPath(front, path);
    }

    /// <summary>In steps of two pixels, so the pictures stay few.</summary>
    private static float BarWidth(float width, double done) => (float)Math.Round(width * Math.Clamp(done, 0, 1) / 2) * 2;

    // ---------- text ----------

    private static Font FontOf(bool bold, float size) => new(bold ? "Segoe UI Semibold" : "Segoe UI", size, GraphicsUnit.Pixel);
    private static float Width(Graphics g, string s, Font f)
    {
        using var all = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };
        return g.MeasureString(s, f, int.MaxValue, all).Width;
    }

    private static string Cut(Graphics g, string s, Font f, float room)
    {
        if (Width(g, s, f) <= room) return s;
        for (int n = s.Length - 1; n > 0; n--) if (Width(g, s[..n].TrimEnd() + "\u2026", f) <= room) return s[..n].TrimEnd() + "\u2026";
        return "\u2026";
    }

    private static void Write(Graphics g, string s, Font f, Color color, float x, float baseline)
    {
        float ascent = f.Size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);
        using var brush = new SolidBrush(color);
        g.DrawString(s, f, brush, x, baseline - ascent, StringFormat.GenericTypographic);
    }

    /// <summary>A text on one key, in whole words over at most so many rows, in the largest size that fits; <paramref name="middle"/>:
    /// centred there. Gives how many rows it took.</summary>
    private static (string[] Rows, float Size) Fit(Graphics g, string text, bool bold, float most, float least, int rows, float room)
    {
        for (float size = most; ; size -= 1)
        {
            using var font = FontOf(bold, size);
            List<string> Fill(float wide)
            {
                var list = new List<string>();
                foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (list.Count > 0 && Width(g, list[^1] + " " + word, font) <= wide) list[^1] += " " + word;
                    else list.Add(word);
                return list;
            }
            var lines = Fill(room);
            bool fits = lines.Count <= rows && lines.All(l => Width(g, l, font) <= room);
            if (!fits && size - 1 >= least) continue;
            if (lines.Count > rows) lines = lines.Take(rows - 1).Append(string.Join(' ', lines.Skip(rows - 1))).ToList();
            // Rows about as long as each other: no single word left over at the end.
            else for (float wide = room - 4; wide > room / 3 && Fill(wide) is var even && even.Count == lines.Count && even.All(l => Width(g, l, font) <= wide); wide -= 4) lines = even;
            return (lines.Select(l => Cut(g, l, font, room)).ToArray(), size);
        }
    }

    /// <summary>The name of a series: large on one or two rows, a long one on three.</summary>
    private static (string[] Rows, float Size) Name(Graphics g, string name, float most, float room)
    {
        var two = Fit(g, name, true, most, 19, 2, room);
        return string.Join(' ', two.Rows) == string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)) ? two : Fit(g, name, true, 17, 15, 3, room);
    }

    /// <summary>Rows below each other from this top, at the left of x or around it. Gives where they end.</summary>
    private static float Rows(Graphics g, (string[] Rows, float Size) text, bool bold, Color color, float x, float top, bool centred = false)
    {
        using var font = FontOf(bold, text.Size);
        foreach (var row in text.Rows)
        {
            Write(g, row, font, color, centred ? x - Width(g, row, font) / 2 : x, top + text.Size * .95f);
            top += text.Size * 1.18f;
        }
        return top;
    }

    /// <summary>"S5 E12" and what comes after it.</summary>
    private static (string Code, string Title) Parts(string episode) =>
        episode.IndexOf("  ", StringComparison.Ordinal) is > 0 and var at ? (episode[..at], episode[(at + 2)..].Trim())
            : System.Text.RegularExpressions.Regex.IsMatch(episode, @"^(S\d+ )?E\d+$") ? (episode, "") : ("", episode);

    /// <summary>One text at the left of the first key and one at the right of the last; on a single key the left one goes first.</summary>
    private static void Ends(Graphics g, string left, string right, float size, Color color, float baseline, int keys, float edge)
    {
        using var font = FontOf(false, size);
        float room = Side - edge - 4;
        if (keys == 1 && left.Length > 0 && right.Length > 0 && Width(g, left, font) + Width(g, right, font) + 8 > Side - 2 * edge) right = "";
        if (left.Length > 0) Write(g, Cut(g, left, font, keys == 1 ? Side - 2 * edge : room), font, color, edge, baseline);
        if (right.Length == 0) return;
        right = Cut(g, right, font, room);
        Write(g, right, font, color, Wide(keys) - edge - Width(g, right, font), baseline);
    }

    // ---------- the large picture ----------

    /// <summary>The picture over <paramref name="size"/> × <paramref name="size"/> keys; darker with a play sign while it is not playing. Null: nothing watched yet.
    /// Without the logo or the sign when there is text on that key.</summary>
    public static Bitmap Picture(Scene? s, Bitmap? art, int size, bool logo = true, bool sign = true)
    {
        int whole = Wide(size);
        var b = new Bitmap(whole, whole, PixelFormat.Format24bppRgb);
        using var g = Start(b);
        // In the middle; with an even number of keys that is between them, so on the last key then.
        float middle = size % 2 == 1 ? whole / 2f : (size - 1) * Step + Side / 2f, round = size == 1 ? 34 : 50;
        if (s == null)
        {
            g.Clear(Ground);
            using var line = new Pen(Color.FromArgb(0x5A, 0x5D, 0x66), 7) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var screen = PanelArt.Rounded(new RectangleF(middle - 42, middle - 36, 84, 56), 9);
            g.DrawPath(line, screen);
            g.DrawLine(line, middle - 18, middle + 36, middle + 18, middle + 36);
            return b;
        }
        Back(g, art, s.Colors, size, s.Service is "youtube" or "tiktok");
        if (!s.Playing) using (var dim = new SolidBrush(Color.FromArgb(80, Color.Black))) g.FillRectangle(dim, 0, 0, whole, whole);
        if (logo)
        {
            using var on = new Bitmap(Side, Side, PixelFormat.Format32bppArgb);
            using (var l = Start(on)) Logo(l, s.Service, size == 1 ? 14 : 24, size == 1 ? 14 : 24, size == 1 ? 32 : 60);
            WordShadow.Lay(b, on);
        }
        if (s.Playing || !sign) return b;
        using (var disc = new SolidBrush(Color.FromArgb(150, Color.Black))) g.FillEllipse(disc, middle - round, middle - round, round * 2, round * 2);
        if (s.Busy.Length > 0) for (int i = -1; i < 2; i++) g.FillEllipse(Brushes.White, middle + i * round * .46f - round * .11f, middle - round * .11f, round * .22f, round * .22f);
        else Triangle(g, Color.White, middle - round * .29f, middle, round * .82f, round);
        return b;
    }

    // ---------- about a video, on the row below its picture ----------

    /// <summary>The channel, how often the video was watched and liked, and how old it is, each in the middle of its key. Without a ground of its own: it stands on the picture, which runs on there.</summary>
    public static Bitmap About(VideoFacts.Facts f, string channel, int keys, bool rim = true)
    {
        int whole = Wide(keys);
        var b = new Bitmap(whole, Side, PixelFormat.Format32bppArgb);
        using var g = Start(b);
        var soft = Soft;
        float room = Side - 2 * (rim ? 21 : 12);
        static float X(int key, float wide) => key * Step + (Side - wide) / 2;
        void Line(string text, bool bold, float most, Color color, int key, float baseline)
        {
            var fit = Fit(g, text, bold, most, 14, 1, room);
            if (fit.Rows.Length == 0) return;
            using var font = FontOf(bold, fit.Size);
            Write(g, fit.Rows[0], font, color, X(key, Width(g, fit.Rows[0], font)), baseline);
        }
        void Tell(int key, string big, string under, string last)
        {
            float down = f.Out != null && !f.Live || keys <= 3 && f.Likes.Length > 0 ? 0 : 12; // the same on every key
            Line(big, true, 36, Color.White, key, 62 + down);
            Line(under, false, 19, soft, key, 87 + down);
            Line(last, false, 17, soft, key, 113);
        }
        // A name too long for one row takes two, and the picture makes room for it.
        var name = Fit(g, channel, true, 20, 14, 1, room);
        if (string.Concat(name.Rows).EndsWith('\u2026')) name = Fit(g, channel, true, 17, 13, 2, room);
        float more = Math.Max(0, name.Rows.Length - 1) * name.Size * 1.14f, lower = f.Followers.Length > 0 ? 0 : 12;
        if (f.Channel != null)
        {
            float round = 52 - more * .95f;
            Circle(g, f.Channel, X(0, round), 14 + lower, round);
        }
        else lower -= 12;
        if (name.Rows.Length > 0)
        {
            using var font = FontOf(true, name.Size);
            for (int i = 0; i < name.Rows.Length; i++) Write(g, name.Rows[i], font, Color.White, X(0, Width(g, name.Rows[i], font)), 87 + lower - more + i * more);
        }
        if (f.Followers.Length > 0) Line(f.Followers + " subs", false, 17, soft, 0, 113);
        var likes = f.Likes.Length > 0 ? f.Likes + " likes" : "";
        Tell(1, f.Views, f.Live ? "watching" : "views", keys > 3 ? "" : likes);
        if (keys > 3 && f.Likes.Length > 0) Tell(2, f.Likes, "likes", "");
        var age = f.Age();
        if (f.Live) Tell(keys - 1, "Live", f.Out is { } from ? "since " + from.ToLocalTime().ToString(DateTime.UtcNow - from < TimeSpan.FromHours(20) ? "HH:mm" : "MMM d", CultureInfo.InvariantCulture) : "", "");
        else if (f.Out is { } day) Tell(keys - 1, age, age == "Today" ? "" : "ago", day.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture));
        return b;
    }

    // ---------- what you watched last, over two keys ----------

    /// <summary>What it is and how far you are on the first key, its picture on the second.</summary>
    public static Bitmap Continue(Scene s, Bitmap? art, SeriesArt.Look look, int keys)
    {
        int whole = Wide(keys);
        var b = new Bitmap(whole, Side, PixelFormat.Format32bppArgb);
        using var g = Start(b);
        var ink = ColorTranslator.FromHtml(look.Ink);
        var accent = ColorTranslator.FromHtml(SeriesArt.ServiceColor(s.Service));
        var soft = look.Light ? ink : look.IsBorder ? GameVolume.Block.Soft(accent) : Soft;
        bool shows = look.IsBorder && art != null && keys > 1;
        using (var shape = PanelArt.Rounded(new RectangleF(0, 0, whole, Side), 20))
        {
            if (look.Own) { using var fill = new SolidBrush(ColorTranslator.FromHtml(look.Color)); g.FillPath(fill, shape); }
            else if (look.IsBorder)
            {
                using var picture = new Bitmap(whole, Side, PixelFormat.Format24bppRgb);
                using (var p = Start(picture))
                {
                    using var all = new GraphicsPath();
                    all.AddRectangle(new RectangleF(0, 0, whole, Side));
                    GameVolume.Block.FillGlow(p, all, accent, new RectangleF(0, 0, whole, Side));
                    if (shows)
                    {
                        using var one = new Bitmap(Side, Side, PixelFormat.Format24bppRgb);
                        using (var o = Start(one)) Back(o, art, s.Colors, 1, s.Service is "youtube" or "tiktok");
                        p.DrawImage(one, (keys - 1) * Step, 0, Side, Side);
                    }
                }
                using var fill = new TextureBrush(picture);
                g.FillPath(fill, shape);
            }
        }
        float last = (keys - 1) * Step;
        var (code, title) = Parts(s.Episode);
        if (keys > 1)
        {
            // The whole title under the picture, and above it the sign to go on; while it plays the picture is free there.
            var words = title.Length > 0 && (code.Length > 0 || s.Name != title) ? Fit(g, title, true, 20, 15, 3, Side - 24) : ([], 0);
            float tall = words.Rows.Length * words.Size * 1.18f, y = (Side - 8 - tall) / 2 + 4;
            if (shows && tall > 0)
                using (var dusk = new LinearGradientBrush(new RectangleF(last, 0, Side, Side), Color.FromArgb(0, Color.Black), Color.FromArgb(235, Color.Black), 90f))
                {
                    dusk.Blend = new Blend { Positions = [0, Math.Clamp(1 - (tall + 46) / Side, .05f, .9f), Math.Clamp(1 - (tall + 12) / Side, .1f, .95f), 1], Factors = [0, 0, .8f, 1] };
                    g.FillRectangle(dusk, last, 0, Side, Side);
                }
            Rows(g, words, true, ink, last + Side / 2f, Side - 17 - tall, centred: true);
            if (!s.Playing)
            {
                float x = last + Side / 2f, round = tall > 50 ? 22 : 27;
                using (var disc = new SolidBrush(Color.FromArgb(look.Light ? 40 : 150, Color.Black))) g.FillEllipse(disc, x - round, y - round, round * 2, round * 2);
                Triangle(g, ink, x - round * .28f, y, round * .8f, round * .93f);
            }
        }
        else if (!s.Playing) Triangle(g, ink, whole - 41, 28, 20, 22);
        const float edge = 18, room = Side - 2 * edge;
        Logo(g, s.Service, edge, 16, 26, look.Light);
        var name = Name(g, s.Name, 34, room);
        bool beside = name.Rows.Length * name.Size * 1.18f > 48; // then the rest stands next to the logo
        var under = Fit(g, s.Busy.Length > 0 ? s.Busy : code.Length > 0 ? code : keys > 1 ? s.Left : title, false, 18, 17, 1, room);
        float high = name.Rows.Length * name.Size * 1.18f + (under.Rows.Length > 0 && !beside ? 22 : 0), top = 46 + Math.Max(0, 70 - high) / 2;
        top = Rows(g, name, true, ink, edge, top);
        if (beside) Rows(g, Fit(g, string.Concat(under.Rows), false, 17, 13, 1, room - 34), false, soft, edge + 34, 20);
        else Rows(g, under, false, soft, edge, top);
        if (s.Done is { } done) Bar(g, edge, 119, room, 6, done, Color.FromArgb(72, ink), look.Own ? ink : accent);
        Rim(g, look, whole, accent);
        return b;
    }

    private static void Rim(Graphics g, SeriesArt.Look look, int whole, Color color)
    {
        if (look.IsIcon || GameVolume.Block.Now.Bare) return;
        using var brush = new SolidBrush(look.Own ? ColorTranslator.FromHtml(look.Ink) : color);
        GameVolume.Block.WideRim(g, brush, whole);
    }

    // ---------- series and episode with the timeline ----------

    public static Bitmap Title(Scene s, SeriesArt.Look look, int keys)
    {
        int whole = Wide(keys);
        var b = new Bitmap(whole, Side, PixelFormat.Format32bppArgb);
        using var g = Start(b);
        var ink = ColorTranslator.FromHtml(look.Ink);
        var accent = ColorTranslator.FromHtml(SeriesArt.ServiceColor(s.Service));
        var soft = look.Light ? ink : look.IsBorder ? GameVolume.Block.Soft(accent) : Soft;
        using (var shape = PanelArt.Rounded(new RectangleF(0, 0, whole, Side), 20))
        {
            if (look.Own) { using var fill = new SolidBrush(ColorTranslator.FromHtml(look.Color)); g.FillPath(fill, shape); }
            else if (look.IsBorder)
            {
                // A calm glow in the color of the service: this tells something, the full color is for keys with an icon.
                GameVolume.Block.FillGlow(g, shape, accent, new RectangleF(0, 0, whole, Side));
            }
        }
        const float edge = 18, room = Side - 2 * edge, bar = 96;
        float last = (keys - 1) * Step;
        var (code, title) = Parts(s.Episode);
        // The first key: the series and which episode. The one in between, or the last of two: what it is called. The last: the service.
        var name = Name(g, s.Name, 34, room);
        float high = name.Rows.Length * name.Size * 1.18f + (code.Length > 0 ? 21 : 0), top = 13 + Math.Max(0, bar - 17 - high) / 2;
        top = Rows(g, name, true, ink, edge, top);
        if (code.Length > 0) Rows(g, Fit(g, code, false, 19, 17, 1, room), false, soft, edge, top + 1);
        bool logo = keys != 2 && SeriesArt.LogoPicture(s.Service) != null;
        if (title.Length > 0 && keys > 1)
        {
            var words = Fit(g, title, true, 21, 16, 3, Side - 16);
            float x = (keys == 2 ? last : (keys - 1) / 2 * Step) + Side / 2f;
            Rows(g, words, true, soft, x, 16 + (bar - 20 - words.Rows.Length * words.Size * 1.18f) / 2, centred: true);
        }
        if (logo && keys > 1) Logo(g, s.Service, last + Side / 2f - 22, 32, 44, look.Light);
        if (s.Done is { } done) Bar(g, edge, bar, whole - 2 * edge, 7, done, Color.FromArgb(56, ink), look.Own ? ink : accent);
        Ends(g, s.Busy.Length > 0 ? s.Busy : s.Left, s.Ends, 17, soft, 125, keys, edge);
        Rim(g, look, whole, accent);
        return b;
    }

    // ---------- the tile of the Seek dial ----------

    private static readonly Dictionary<string, string> Tiles = new();

    /// <summary>A clock, or a calendar or bell for an episode that comes out, on the color of the service.</summary>
    public static string Tile(string icon, string color)
    {
        if (Tiles.TryGetValue(icon + color, out var known)) return known;
        var c = ColorTranslator.FromHtml(color);
        var ink = .299 * c.R + .587 * c.G + .114 * c.B > 150 ? "#201a08" : "#ffffff";
        var paths = icon switch
        {
            "clock" => "<circle cx=\"12\" cy=\"12\" r=\"8.500\"/><path d=\"M12 7.500V12l3 1.800\"/>",
            "bell" => "<path d=\"M5 16.500c1.500-1.500 1.500-3 1.500-6a5.500 5.500 0 0 1 11 0c0 3 0 4.500 1.500 6zM10.300 19.700h3.400\"/>",
            _ => "<rect x=\"3.500\" y=\"5\" width=\"17\" height=\"15.500\" rx=\"2.500\"/><path d=\"M3.500 10h17M8 3v4M16 3v4\"/>",
        };
        using var b = Svg.SvgDocument.FromSvg<Svg.SvgDocument>($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"80\" height=\"80\" viewBox=\"0 0 40 40\"><rect width=\"40\" height=\"40\" rx=\"5\" fill=\"{color}\"/><g transform=\"translate(6.800 6.800) scale(1.1)\" fill=\"none\" stroke=\"{ink}\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{paths}</g></svg>").Draw(80, 80);
        return Tiles[icon + color] = ArtworkService.DataUrl(b);
    }

    public static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    public static string TimeOfDay(DateTime t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);
}
