using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace MonitorPlugin;

/// <summary>
/// The look of a key or dial, called the same in the settings of the other plugins: "border" (the default), "icon"
/// (nothing behind it) or "color" (a background of your own).
/// </summary>
/// <param name="Switch">PC / Console keys with one border: a knob in a slot over both keys is on what is on, instead of a filled key.</param>
internal readonly record struct Look(string Kind, Color Back, bool Switch = false)
{
    private const string DefaultColor = "#2b4a7a"; // keep in step with pi.html and screen.html
    public static Look Of(string kind, string color) => new(kind is "icon" or "color" ? kind : "border",
        ColorTranslator.FromHtml(color.Length == 7 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit) ? color : DefaultColor));

    /// <summary>What is drawn on it goes dark on a light color.</summary>
    public Color Ink => Kind == "color" && .299 * Back.R + .587 * Back.G + .114 * Back.B > 150 ? Color.FromArgb(17, 19, 24) : Color.White;
}

/// <summary>Pictures of the PC / Console key, the HDR and Night light keys and the Screen dial.</summary>
internal static class ScreenArt
{
    public const string Blue = "#4d90ff", HdrGrey = "#9aa3b2", NightGrey = "#8b93a3", Yellow = "#ffd34d";
    private const int K = 144;
    /// <summary>The room between two keys, so that a frame over two keys goes on straight.</summary>
    private const int Gap = GameVolume.Block.Gap;

    // ---------- icons: 24 x 24, drawn for these plugins ----------

    private const string Sun = "<circle cx='12' cy='12' r='4'/><path d='M12 2.5v2.5M12 19v2.5M2.5 12H5M19 12h2.5M5.3 5.3L7 7M17 17l1.7 1.7M18.7 5.3L17 7M7 17l-1.7 1.7'/>";
    private const string Moon = "<path d='M20 14.5A8.5 8.5 0 1 1 9.5 4a7 7 0 0 0 10.5 10.5z'/>";
    private const string Pc = "<rect x='2.5' y='4' width='19' height='13' rx='2'/><path d='M8.5 21h7M12 17v4'/>";
    /// <summary>A controller, 400 x 263: the outline, the light middle part and its buttons.</summary>
    private const string Pad = "<g transform='translate(-3 2.14) scale(.075)' stroke='none' fill='INK'><path fill-rule='evenodd' d='"
        + "M50 14 Q53 9 62 6 Q82 0 101 1 Q104 3 104 7 L114 8 Q200 -4 286 8 L296 7 Q296 3 299 1 Q318 0 338 6 Q347 9 350 14 L350 17 Q357 19 360 24 "
        + "C382 66 400 130 400 190 C400 235 388 262 352 263 Q343 263 339 256 L309 191 Q301 171 279 171 L121 171 Q99 171 91 191 L61 256 Q57 263 48 263 C12 262 0 235 0 190 C0 130 18 66 40 24 Q43 19 50 17 Z "
        + "M46 23 C24 62 6 130 6 190 C6 226 14 250 33 256 Q38 256 41 249 C56 192 78 140 122 92 Q126 86 126 76 L116 22 Q114 12 107 12 Q76 15 46 23 Z "
        + "M354 23 C376 62 394 130 394 190 C394 226 386 250 367 256 Q362 256 359 249 C344 192 322 140 278 92 Q274 86 274 76 L284 22 Q286 12 293 12 Q324 15 354 23 Z "
        + "M136 9 Q129 10 130 17 L140 71 Q144 86 160 86 L240 86 Q256 86 260 71 L270 17 Q271 10 264 9 Q200 4 136 9 Z "
        + "M137 97 A36 36 0 1 0 137 169 A36 36 0 1 0 137 97 Z M263 97 A36 36 0 1 0 263 169 A36 36 0 1 0 263 97 Z'/>"
        + "<circle cx='137' cy='130' r='23'/><circle cx='263' cy='130' r='23'/>"
        + "<circle cx='323' cy='51' r='11'/><circle cx='323' cy='100' r='11'/><circle cx='298' cy='76' r='11'/><circle cx='347' cy='76' r='11'/>"
        + "<path d='M69 46Q77 43 86 46V56L77.500 65L69 56ZM69 105Q77 108 86 105V95L77.500 86L69 95ZM48 68Q45 76 48 84H58L67 75.500L58 68ZM107 68Q110 76 107 84H97L88 75.500L97 68Z'/></g>";

    // ---------- keys ----------

    /// <summary>HDR or Night light, on or off.</summary>
    /// <param name="filled">On fills the key with its color.</param>
    /// <param name="works">False when this PC does not have it: the key stays dim.</param>
    public static string Switch(bool moon, bool on, bool works, string text, bool filled, Look look)
    {
        using var b = Draw(moon, on && works, text, filled, look);
        return Art.DataUrl(b);
    }

    private static Bitmap Draw(bool moon, bool on, string text, bool filled, Look look)
    {
        string accent = moon ? NightGrey : HdrGrey, icon = moon ? Moon : Sun;
        if (look.Kind == "icon") text = "";
        var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        if (look.Kind == "border")
        {
            bool wash = GameVolume.Block.Wash(g, ColorTranslator.FromHtml(accent), 1, on && filled);
            if (wash) GameVolume.Block.Rim(g, ColorTranslator.FromHtml(accent));
            else Glow(g, ColorTranslator.FromHtml(accent));
            Svg(g, (on && filled && !wash ? $"<rect x='4' y='4' width='136' height='136' rx='16' fill='{accent}' opacity='.55'/>" : ""));
            if (!on && !wash) Veil(g);
        }
        else if (look.Kind == "color") Tile(g, look, on);
        float strength = on ? 1 : look.Kind == "icon" ? .38f : .5f;
        float size = text.Length > 0 ? 2.35f : look.Kind == "icon" ? 4.2f : 3.4f;
        float x = 72 - 12 * size, y = text.Length > 0 ? 26 : 72 - 12 * size;
        Icon(g, icon, x, y, size, look.Ink, strength);
        if (text.Length > 0) Text(g, text, 72, 118, 21, Color.FromArgb((int)(255 * strength), look.Ink), .5f, K - 14);
        if (look.Kind == "icon" && on) Bar(g);
        return b;
    }

    /// <summary>One side of PC / Console. Filled is what is on the monitor now.</summary>
    /// <param name="device">pc, or the kind of second device.</param>
    /// <param name="part">-1: a key with a rim of its own. 0 or 1: the left or right part of one frame over two keys.</param>
    /// <param name="slide">0 to 1: the light slides here from the key beside it, or away to that key when this one goes off.</param>
    /// <param name="right">The key beside it is on the left.</param>
    public static string Side(string device, string? iconPath, bool on, Look look, int part, double slide = 1, bool right = false)
    {
        // The front of the light shoots ahead, its back follows and gives a little when it lands.
        static double Ease(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
        static double Bump(double x) => x is <= 0 or >= 1 ? 0 : Math.Sin(Math.PI * x);
        bool moves = slide < 1, toRight = on == right;
        float there = right ? -(K + Gap) : K + Gap, from = on ? there : 0, to = on ? 0 : there;
        float front = from + (to - from) * (float)Ease(slide / .6), rear = from + (to - from) * (float)Ease((slide - .16) / .62) + (toRight ? 1 : -1) * 9 * (float)Bump((slide - .74) / .26);
        float left = toRight ? rear : front, end = (toRight ? front : rear) + K, slim = 6 * (float)Bump(slide / .8);
        // The light fills a key; as a switch it is a knob with the slot around it.
        bool knob = look.Switch && part >= 0 && look.Kind == "border";
        float side = knob ? 25 : 0, top = (knob ? 31 : 0) + slim;
        GraphicsPath Light() => Rounded(left + side, top, Math.Max(knob ? 46 : 41, end - left - 2 * side), K - 2 * top, knob ? 23 : 20);
        float lights = moves ? Math.Clamp((Math.Min(end, 112) - Math.Max(left, 32)) / 80, 0, 1) : on ? 1 : 0;
        void Shine(Graphics g)
        {
            // Brighter at its front while it moves.
            float s = (float)Bump(slide / .75), x = toRight ? end - side - 60 : left + side;
            if (s <= 0) return;
            using var bright = new LinearGradientBrush(new RectangleF(x - 1, 0, 62, K), Color.FromArgb(toRight ? 0 : (int)(80 * s), Color.White), Color.FromArgb(toRight ? (int)(80 * s) : 0, Color.White), 0f);
            var kept = g.Save();
            using (var path = Light()) g.SetClip(path, CombineMode.Intersect);
            g.FillRectangle(bright, x, 0, 60, K);
            g.Restore(kept);
        }
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using (var g = Open(b))
        {
            if (knob)
            {
                var blue = ColorTranslator.FromHtml(Blue);
                // One background over both keys, also when the rim has a color of its own.
                using (GameVolume.Block.Use(GameVolume.Block.Now with { Frame = null })) GameVolume.Block.Wash(g, blue);
                var kept = g.Save();
                using (var key = GameVolume.Block.Shape(new RectangleF(0, 0, K, K), GameVolume.Block.Round)) g.SetClip(key);
                float start = part == 1 ? -(K + Gap) : 0, wide = 2 * K + Gap;
                using (var slot = Rounded(start + 18, 24, wide - 36, 96, 30)) using (var dark = new SolidBrush(Color.FromArgb(184, 12, 13, 16))) g.FillPath(dark, slot);
                using (var edge = Rounded(start + 19.5f, 25.5f, wide - 39, 93, 28.5f)) using (var line = new Pen(Color.FromArgb(33, Color.White), 3)) g.DrawPath(line, edge);
                if (on || moves)
                {
                    using var light = Light();
                    using (var dark = new SolidBrush(Color.FromArgb(17, 18, 22))) g.FillPath(dark, light);
                    using (var full = new SolidBrush(Color.FromArgb(166, GameVolume.Block.Tinted(blue)))) g.FillPath(full, light);
                    Shine(g);
                    g.SetClip(light, CombineMode.Intersect);
                    using var line = new Pen(Color.FromArgb(71, Color.White), 6); // half of it is outside the knob
                    g.DrawPath(line, light);
                }
                g.Restore(kept);
                GameVolume.Block.Rim(g, blue);
            }
            else if (look.Kind == "border" && GameVolume.Block.Now.Frame != null) // part of a larger block with one rim
            {
                GameVolume.Block.Wash(g, ColorTranslator.FromHtml(Blue), 1, on && !moves);
                if (moves)
                {
                    var kept = g.Save();
                    using (var path = Light()) g.SetClip(path);
                    GameVolume.Block.Wash(g, ColorTranslator.FromHtml(Blue), 1, true);
                    g.Restore(kept);
                    kept = g.Save();
                    using (var key = GameVolume.Block.Shape(new RectangleF(0, 0, K, K), GameVolume.Block.Round)) g.SetClip(key);
                    Shine(g);
                    g.Restore(kept);
                }
                GameVolume.Block.Rim(g, ColorTranslator.FromHtml(Blue));
            }
            else if (look.Kind == "border")
            {
                int w = part < 0 ? K : 2 * K + Gap, x = part == 1 ? -(K + Gap) : 0;
                var blue = ColorTranslator.FromHtml(Blue);
                var whole = g.Save();
                g.TranslateTransform(x, 0);
                using (var tile = Rounded(0, 0, w, K, 20))
                {
                    using (var back = new SolidBrush(ColorTranslator.FromHtml("#111115"))) g.FillPath(back, tile);
                    // Across the corners, as on the design: 50% to 8%.
                    using var fade = new LinearGradientBrush(new PointF(0, 0), new PointF(1, 1), Color.FromArgb(128, blue), Color.FromArgb(34, blue)) { WrapMode = WrapMode.TileFlipXY };
                    fade.ScaleTransform(w, K);
                    g.FillPath(fade, tile);
                }
                using (var rim = new SolidBrush(blue)) GameVolume.Block.WideRim(g, rim, w);
                if (on && !moves) using (var full = new SolidBrush(Color.FromArgb(191, blue))) using (var fill = Rounded(part == 1 ? K + Gap : 0, 0, K, K, 20)) g.FillPath(full, fill);
                g.Restore(whole);
                if (moves)
                {
                    var kept = g.Save();
                    using (var tile = Rounded(x, 0, w, K, 20)) g.SetClip(tile);
                    using (var full = new SolidBrush(Color.FromArgb(191, blue))) using (var fill = Light()) g.FillPath(full, fill);
                    Shine(g);
                    g.Restore(kept);
                }
            }
            else if (look.Kind == "color") Tile(g, look, on);

            if (moves)
            {
                // The icon is taken along a little, and lands with it.
                float push = (toRight ? 7 : -7) * (float)Bump((slide - (on ? .25 : 0)) / .6), grow = on ? 1 + .1f * (float)Bump((slide - .5) / .5) : 1;
                g.TranslateTransform(72 + push, 72); g.ScaleTransform(grow, grow); g.TranslateTransform(-72, -72);
            }
            float strength = moves ? .5f + .5f * lights : on ? 1 : look.Kind == "icon" ? .38f : .5f, size = knob ? device == "pc" ? 1.9f : 2.15f : look.Kind == "icon" ? 3.6f : 2.65f;
            if (Custom(iconPath, look.Ink, strength) is { } own) using (own) g.DrawImage(own, 72 - 13 * size, 72 - 13 * size, 26 * size, 26 * size);
            else if (device is "pc" or "ps5") Icon(g, device == "pc" ? Pc : Pad, 72 - 12 * (device == "pc" ? size * 1.45f : size), 72 - (device == "pc" ? 12.5f * size * 1.45f : 12 * size), device == "pc" ? size * 1.45f : size, look.Ink, strength);
            else using (var glyph = Art.DeviceGlyph(device, 288, look.Ink)) Faded(g, glyph, new RectangleF(72 - 15 * size, 72 - 15 * size, 30 * size, 30 * size), strength);
            if (look.Kind == "icon" && on) Bar(g);
        }
        return Art.DataUrl(b);
    }

    private static Bitmap? Custom(string? path, Color ink, float strength)
    {
        if (Art.OwnIcon(path) is not { } icon) return null;
        using (icon)
        {
            var b = new Bitmap(icon.Width, icon.Height, PixelFormat.Format32bppArgb);
            using var g = Open(b);
            Faded(g, icon, new RectangleF(0, 0, b.Width, b.Height), strength);
            return b;
        }
    }

    // ---------- dial ----------

    /// <param name="percent">Null: the display does not tell its brightness.</param>
    /// <param name="label">What it is about: Brightness, or the name of the display.</param>
    /// <param name="bright">The label in white: you are choosing now.</param>
    public static string Dial(int? percent, string label, bool bright, bool hdr, bool evening, Look look)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = Open(b))
        {
            g.ScaleTransform(2, 2);
            bool own = look.Kind == "color";
            string accent = own ? Hex(look.Ink) : Yellow;
            if (look.Kind == "border")
                Svg(g, $"<rect width='200' height='100' fill='#1b1b1b'/><rect x='6.8' y='8.8' width='186.4' height='82.4' rx='5.2' fill='#111' stroke='{Yellow}' stroke-width='2'/>", 200, 100);
            else if (own)
                Svg(g, $"<rect x='5.8' y='7.8' width='188.4' height='84.4' rx='6' fill='{Hex(look.Back)}'/>", 200, 100);
            float strength = percent == null ? .45f : 1;
            Icon(g, evening ? Moon : Sun, 17, 19, 1.35f, ColorTranslator.FromHtml(accent), strength, 200, 100);
            Text(g, percent is { } p ? p + "%" : "–", 181, 45, 30, Color.FromArgb((int)(255 * strength), look.Ink), 1, 110);
            string track = own ? $"fill='{Hex(look.Ink)}' opacity='.25'" : "fill='#3a3d42'";
            float w = (percent ?? 0) * 1.62f;
            Svg(g, $"<rect x='19' y='56' width='162' height='7' rx='3.5' {track}/>"
                + (w > 0 ? $"<rect x='19' y='56' width='{N(Math.Max(w, 7))}' height='7' rx='3.5' fill='{accent}'/>" : ""), 200, 100);
            var quiet = own ? Color.FromArgb(190, look.Ink) : Color.FromArgb(169, 173, 184);
            Text(g, label, 19, 81, 12.5f, bright ? look.Ink : quiet, 0, hdr ? 125 : 162, semibold: bright);
            if (hdr) Text(g, "HDR", 181, 81, 12.5f, ColorTranslator.FromHtml(accent), 1, 40);
        }
        return Art.DataUrl(b);
    }

    // ---------- parts ----------

    private static Graphics Open(Bitmap b)
    {
        var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        return g;
    }

    private static string N(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    private static GraphicsPath Rounded(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        p.AddArc(x, y, 2 * r, 2 * r, 180, 90);
        p.AddArc(x + w - 2 * r, y, 2 * r, 2 * r, 270, 90);
        p.AddArc(x + w - 2 * r, y + h - 2 * r, 2 * r, 2 * r, 0, 90);
        p.AddArc(x, y + h - 2 * r, 2 * r, 2 * r, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>The frame of a key: dark, a soft light in the middle and a rim.</summary>
    private static void Glow(Graphics g, Color c)
    {
        using var tile = Rounded(0, 0, K, K, 20);
        using (var back = new SolidBrush(ColorTranslator.FromHtml("#111115"))) g.FillPath(back, tile);
        using (var round = new GraphicsPath())
        {
            round.AddEllipse(0, 0, K, K);
            using var soft = new PathGradientBrush(round) { CenterColor = Color.FromArgb(107, c), SurroundColors = [Color.FromArgb(0, c)] };
            g.FillPath(soft, round);
        }
        using var rim = new Pen(c, 4);
        using var edge = Rounded(2, 2, K - 4, K - 4, 18);
        g.DrawPath(rim, edge);
    }

    private static void Veil(Graphics g) => Svg(g, "<rect width='144' height='144' rx='20' fill='#0b0c0e' opacity='.55'/>");

    /// <summary>A background of your own: a thick line on the edge while it is on.</summary>
    private static void Tile(Graphics g, Look look, bool on) =>
        Svg(g, $"<rect width='144' height='144' rx='20' fill='{Hex(look.Back)}'/>" + (on
            ? $"<rect x='6' y='6' width='132' height='132' rx='15' fill='none' stroke='{Hex(look.Ink)}' stroke-width='6'/>"
            : $"<rect x='2' y='2' width='140' height='140' rx='18' fill='none' stroke='{Hex(look.Ink)}' stroke-opacity='.3' stroke-width='2.5'/>"));

    /// <summary>Without a background a line below the icon says that it is on.</summary>
    private static void Bar(Graphics g) => Svg(g, "<rect x='42' y='129' width='60' height='7' rx='3.5' fill='#fff'/>");

    private static void Svg(Graphics g, string inner, int w = K, int h = K)
    {
        const int sharp = 2;
        var doc = global::Svg.SvgDocument.FromSvg<global::Svg.SvgDocument>($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {w} {h}' width='{w * sharp}' height='{h * sharp}'>{inner}</svg>");
        using var picture = doc.Draw(w * sharp, h * sharp);
        g.DrawImage(picture, new RectangleF(0, 0, w, h));
    }

    private static void Icon(Graphics g, string shape, float x, float y, float size, Color ink, float strength, int w = K, int h = K)
    {
        string c = Hex(ink);
        const int sharp = 2;
        var doc = global::Svg.SvgDocument.FromSvg<global::Svg.SvgDocument>($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {w} {h}' width='{w * sharp}' height='{h * sharp}'>"
            + $"<g transform='translate({N(x)} {N(y)}) scale({N(size)})' fill='none' stroke='{c}' stroke-width='1.7' stroke-linecap='round' stroke-linejoin='round'>{shape.Replace("INK", c)}</g></svg>");
        using var picture = doc.Draw(w * sharp, h * sharp);
        Faded(g, picture, new RectangleF(0, 0, w, h), strength);
    }

    private static void Faded(Graphics g, Bitmap picture, RectangleF at, float strength)
    {
        if (strength >= 1) { g.DrawImage(picture, at); return; }
        using var look = new ImageAttributes();
        look.SetColorMatrix(new ColorMatrix { Matrix33 = strength });
        g.DrawImage(picture, [new(at.Left, at.Top), new(at.Right, at.Top), new(at.Left, at.Bottom)], new RectangleF(0, 0, picture.Width, picture.Height), GraphicsUnit.Pixel, look);
    }

    /// <param name="side">0: x is the start, .5: the middle, 1: the end.</param>
    /// <param name="y">The line the letters stand on.</param>
    private static void Text(Graphics g, string text, float x, float y, float size, Color color, float side, float room, bool semibold = true)
    {
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
        for (bool cut = false; ; size -= .5f)
        {
            using var font = new Font(semibold ? "Segoe UI Semibold" : "Segoe UI", size, FontStyle.Regular, GraphicsUnit.Pixel);
            float width = g.MeasureString(text, font, int.MaxValue, fmt).Width;
            if (width > room && size > 11 && !cut) continue;
            while (width > room && text.Length > 2)
            {
                cut = true;
                text = text.TrimEnd('…')[..^1].TrimEnd() + "…";
                width = g.MeasureString(text, font, int.MaxValue, fmt).Width;
            }
            // Drawn as shapes: letters of Windows itself come out thinner on a picture.
            float ascent = size * font.FontFamily.GetCellAscent(FontStyle.Regular) / font.FontFamily.GetEmHeight(FontStyle.Regular);
            using var shape = new GraphicsPath();
            shape.AddString(text, font.FontFamily, (int)FontStyle.Regular, size, new PointF(x - width * side, y - ascent), fmt);
            g.FillPath(brush, shape);
            return;
        }
    }

    // ---------- pictures for the action list and for checking ----------

    public static void WriteAssets(string dir)
    {
        foreach (var (name, shape) in new[] { ("side", Pc), ("hdr", Sun), ("night", Moon), ("screen", Sun) })
            foreach (var (suffix, factor) in new[] { ("", 1), ("@2x", 2) })
            {
                using (var small = new Bitmap(20 * factor, 20 * factor, PixelFormat.Format32bppArgb))
                {
                    using (var g = Open(small)) { g.ScaleTransform(small.Width / 144f, small.Height / 144f); Icon(g, shape, 6, 6, 5.5f, Color.White, 1); }
                    small.Save(Path.Combine(dir, $"action-{name}{suffix}.png"), ImageFormat.Png);
                }
                using var key = new Bitmap(72 * factor, 72 * factor, PixelFormat.Format32bppArgb);
                using (var g = Open(key)) { g.ScaleTransform(key.Width / 144f, key.Height / 144f); Icon(g, shape, 31.2f, 31.2f, 3.4f, Color.FromArgb(0x70, 0x70, 0x70), 1); }
                key.Save(Path.Combine(dir, $"key-{name}{suffix}.png"), ImageFormat.Png);
            }
    }

    /// <summary>Every picture of these keys and the dial, as files.</summary>
    public static void WritePreviews(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, string url) => File.WriteAllBytes(Path.Combine(dir, name + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        foreach (var (kind, color) in new[] { ("border", ""), ("icon", ""), ("color", "#7a1f5c"), ("color", "#f2d16b") })
        {
            var look = Look.Of(kind, color);
            string k = kind + (color == "#f2d16b" ? "-light" : "");
            foreach (bool on in new[] { true, false })
            {
                string o = on ? "on" : "off";
                Save($"{k}-hdr-{o}", Switch(false, on, true, "HDR", false, look));
                Save($"{k}-night-{o}", Switch(true, on, true, "Night light", true, look));
                foreach (var device in new[] { "pc", "ps5", "xbox", "laptop" }) Save($"{k}-{device}-{o}", Side(device, null, on, look, -1));
                if (kind == "border")
                    foreach (int part in new[] { 0, 1 })
                        using (GameVolume.Block.Use(GameVolume.BlockPlace.Alone with { Left = part == 1, Right = part == 0, Column = part, Columns = 2 }))
                            Save($"switch-{(part == 0 ? "pc" : "ps5")}-{o}", Side(part == 0 ? "pc" : "ps5", null, on, look with { Switch = true }, part));
                if (kind == "border") { Save($"block-pc-{o}", Side("pc", null, on, look, 0)); Save($"block-ps5-{o}", Side("ps5", null, on, look, 1)); }
            }
            Save($"{k}-dial", Dial(70, "Brightness", false, false, false, look));
            Save($"{k}-dial-main", Dial(65, "Main", true, true, false, look));
            Save($"{k}-dial-evening", Dial(25, "Brightness", false, false, true, look));
            Save($"{k}-dial-none", Dial(null, "No brightness control", false, false, false, look));
        }
    }
}
