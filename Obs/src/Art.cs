using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;
using Svg;

namespace ObsControl;

/// <summary>Normal: can be used. Lit: is on now. Off: switched off, red with a line. Red: recording. Dim: not running. Grey: OBS is closed or does not have it.</summary>
internal enum Mode { Normal, Lit, Off, Red, Dim, Grey }

/// <summary>Everything a key shows. Two equal ones are the same picture, so it is not sent again.</summary>
/// <param name="Style">"border" as designed, also for keys from before there was a choice. "icon": no background and no rim. "color": a background of your own.</param>
/// <param name="Color">The rim of a border, the background with "color", and with "icon" what is on now.</param>
internal sealed record Look(string Icon, string Label, string Color, Mode Mode, string Style = "border");

internal static class Art
{
    public const string Orange = "#ff8330", Purple = "#b45cff", Background = "#2b4a7a"; // keep in step with pi.html
    private static readonly Color Back = ColorTranslator.FromHtml("#111115"), Red = ColorTranslator.FromHtml("#f23f43"), Grey = Color.FromArgb(112, 115, 124), Track = Color.FromArgb(52, 54, 61);
    private const int K = 144;

    private static Graphics Open(Bitmap b)
    {
        var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    private static Color Hex(string s) { try { return ColorTranslator.FromHtml(s); } catch { return Color.FromArgb(180, 92, 255); } }

    public static string Key(Look look)
    {
        using var b = Draw(look);
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static double Light(Color c) => .299 * c.R + .587 * c.G + .114 * c.B;
    private static Color Mix(Color a, Color b, double part) => Color.FromArgb((int)(a.R + (b.R - a.R) * part), (int)(a.G + (b.G - a.G) * part), (int)(a.B + (b.B - a.B) * part));
    private static bool Alike(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 190;

    /// <summary>Only what is on it. On now: in its color, light enough to see on black.</summary>
    private static Bitmap DrawIcon(Look look)
    {
        var on = Hex(look.Color);
        while (Light(on) < 120) on = Mix(on, Color.White, .15);
        var ink = look.Mode switch { Mode.Grey => Grey, Mode.Dim => Color.FromArgb(150, 154, 164), Mode.Off or Mode.Red => Red, Mode.Lit => on, _ => Color.White };
        var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.DrawImage(Layer(look.Icon, ink, look.Mode == Mode.Off, look.Mode == Mode.Grey ? Grey : on), 0, 0, K, K);
        Text(g, look.Label, new RectangleF(9, 96, K - 18, 30), look.Mode is Mode.Off or Mode.Red ? Color.White : ink);
        return b;
    }

    /// <summary>On your own background. On now: a thick rim. What is red turns white or black where red would not show.</summary>
    private static Bitmap DrawColor(Look look)
    {
        bool grey = look.Mode == Mode.Grey;
        var back = grey ? Color.FromArgb(34, 35, 41) : Hex(look.Color);
        var ink = grey ? Grey : Light(back) > 150 ? Color.FromArgb(17, 19, 24) : Color.White;
        var red = Alike(back, Red) ? ink : Red;
        bool on = look.Mode is Mode.Lit or Mode.Red;
        var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        using (var fill = new SolidBrush(back)) using (var tile = PanelArt.Rounded(new RectangleF(1, 1, K - 2, K - 2), 19)) g.FillPath(fill, tile);
        // A dark rim would vanish against the black of the deck, so on a light color it lies a little inward.
        float w = on ? 7 : 2.5f, e = on && ink != Color.White ? 6 : 1;
        using (var rim = new Pen(on ? ink : Mix(back, ink, .3), w)) using (var path = PanelArt.Rounded(new RectangleF(e + w / 2, e + w / 2, K - 2 * e - w, K - 2 * e - w), 20 - e - w / 2)) g.DrawPath(rim, path);
        var draw = look.Mode switch { Mode.Dim => Mix(back, ink, .5), Mode.Off or Mode.Red => red, _ => ink };
        g.DrawImage(Layer(look.Icon, draw, look.Mode == Mode.Off, draw, back, red), 0, 0, K, K);
        Text(g, look.Label, new RectangleF(16, 95, K - 32, 30), look.Mode == Mode.Dim ? Mix(back, ink, .65) : ink);
        return b;
    }

    public static Bitmap Draw(Look look)
    {
        if (look.Style == "icon") return DrawIcon(look);
        if (look.Style == "color") return DrawColor(look);
        var c = Hex(look.Color);
        bool grey = look.Mode == Mode.Grey, dim = look.Mode == Mode.Dim;
        var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        using (var tile = PanelArt.Rounded(new RectangleF(1, 1, K - 2, K - 2), 19))
        {
            using (var back = new SolidBrush(Back)) g.FillPath(back, tile);
            if (!grey)
            {
                g.SetClip(tile);
                using var glow = new GraphicsPath();
                glow.AddEllipse(0, 0, K, K);
                using var soft = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(dim ? 45 : 107, c), SurroundColors = new[] { Color.FromArgb(0, c) } };
                g.FillPath(soft, glow);
                if (look.Mode == Mode.Lit) using (var full = new SolidBrush(Color.FromArgb(140, c))) g.FillPath(full, tile);
                g.ResetClip();
            }
        }
        using (var rim = new Pen(grey ? Track : dim ? Color.FromArgb(105, c) : c, 4)) using (var path = PanelArt.Rounded(new RectangleF(2.5f, 2.5f, K - 5, K - 5), 18)) g.DrawPath(rim, path);

        var ink = grey ? Grey : dim ? Color.FromArgb(150, 154, 164) : look.Mode is Mode.Off or Mode.Red ? Red : Color.White;
        g.DrawImage(Layer(look.Icon, ink, look.Mode == Mode.Off, grey ? Grey : c), 0, 0, K, K);
        Text(g, look.Label, new RectangleF(9, 96, K - 18, 30), grey ? Grey : dim ? Color.FromArgb(170, 174, 184) : Color.White);
        return b;
    }

    // ---------- icons: 24 x 24, drawn for this plugin ----------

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
    private const string Monitor = "<rect x='2.5' y='4' width='19' height='13' rx='2'/><path d='M8.5 21h7M12 17v4'/>";

    private static readonly Dictionary<string, string> Shapes = new()
    {
        ["pad"] = Pad, ["padcam"] = "<g transform='translate(-1.5 -1.5)'>" + Pad + "</g>",
        ["mon"] = Monitor, ["moncam"] = "<g transform='translate(-1.5 -1)'>" + Monitor + "</g>",
        ["user"] = "<circle cx='12' cy='8' r='4'/><path d='M4.5 20a7.5 7.5 0 0 1 15 0'/>",
        ["soon"] = "<circle cx='12' cy='13' r='8'/><path d='M12 8.5V13l3 2M9.5 2.5h5'/>",
        ["brb"] = "<path d='M4 9h13v6a5 5 0 0 1 -5 5H9a5 5 0 0 1 -5 -5zM17 10.5h1.5a2.5 2.5 0 0 1 0 5H17M8 3v2.5M12.5 3v2.5'/>",
        ["end"] = "<circle cx='12' cy='12' r='9'/><path d='M9 9h6v6H9z'/>",
        ["scene"] = "<rect x='2.5' y='5' width='19' height='14' rx='2'/><path d='M10 9.2v5.600l5 -2.800z' fill='INK'/>",
        ["mic"] = "<rect x='9' y='2.5' width='6' height='11.5' rx='3'/><path d='M5.5 11a6.5 6.5 0 0 0 13 0M12 17.5V21M8.500 21h7'/>",
        ["video"] = "<rect x='2.5' y='6.5' width='12.5' height='11' rx='2'/><path d='M15 11l6.5 -3.500v9L15 13'/>",
        ["chat"] = "<path d='M4 4.5h16a1.5 1.5 0 0 1 1.5 1.5v9a1.5 1.5 0 0 1 -1.5 1.5h-8L7 20.5v-4H4A1.5 1.5 0 0 1 2.5 15V6A1.5 1.5 0 0 1 4 4.5z'/>",
        ["speaker"] = "<path d='M3 9h4l5 -4.500v15L7 15H3zM15.5 9a4.2 4.2 0 0 1 0 6M18.5 6a8.5 8.5 0 0 1 0 12'/>",
        ["music"] = "<path d='M9 18V5.500l11 -2v12.500'/><circle cx='6.3' cy='18' r='2.7'/><circle cx='17.3' cy='16' r='2.7'/>",
        ["image"] = "<rect x='3' y='4' width='18' height='16' rx='2'/><circle cx='8.500' cy='9.300' r='1.600'/><path d='M3.500 17.500l5 -4.500l3.500 3l4 -4.500l5 5'/>",
        ["live"] = "<circle cx='12' cy='12' r='2' fill='INK'/><path d='M8.2 15.8a5.4 5.4 0 0 1 0 -7.600M15.8 8.2a5.4 5.4 0 0 1 0 7.600M5 19a10 10 0 0 1 0 -14M19 5a10 10 0 0 1 0 14'/>",
        ["record"] = "<circle cx='12' cy='12' r='9'/><circle cx='12' cy='12' r='4.5' fill='INK'/>",
        ["clip"] = "<path d='M4 5v5h5M4.6 10a8.5 8.5 0 1 1 -1 4.500M12 8v4.500l3 2'/>",
        ["check"] = "<path d='M20 6 9 17l-5 -5'/>",
    };

    private static readonly Dictionary<string, Bitmap> Layers = new();

    /// <summary>The icon on a transparent key at twice its size, with a gap around the line and the badge.</summary>
    private static Bitmap Layer(string icon, Color ink, bool slash, Color badge, Color? person = null, Color? line = null)
    {
        if (!Shapes.ContainsKey(icon)) icon = "scene";
        bool cam = icon is "padcam" or "moncam";
        var key = $"{icon}|{ink.ToArgb()}|{slash}|{(cam ? badge.ToArgb() : 0)}|{person?.ToArgb()}|{line?.ToArgb()}";
        if (Layers.TryGetValue(key, out var done)) return done;
        if (Layers.Count > 80) { foreach (var l in Layers.Values) l.Dispose(); Layers.Clear(); }

        var hex = ColorTranslator.ToHtml(Color.FromArgb(ink.R, ink.G, ink.B));
        var svg = SvgDocument.FromSvg<SvgDocument>($"<svg xmlns='http://www.w3.org/2000/svg' width='144' height='144' viewBox='0 0 144 144'><g transform='translate(44 26) scale(2.35)' fill='none' stroke='{hex}' stroke-width='1.7' stroke-linecap='round' stroke-linejoin='round'>{Shapes[icon].Replace("INK", hex)}</g></svg>");
        var b = svg.Draw(K * 2, K * 2);
        using var g = Open(b);
        g.ScaleTransform(2, 2);
        void Line(Color c, float w) { using var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round }; g.DrawLine(pen, 47, 79, 97, 29); }
        void Dot(Color c, float x, float y, float r) { using var fill = new SolidBrush(c); g.FillEllipse(fill, 44 + (x - r) * 2.35f, 26 + (y - r) * 2.35f, r * 4.7f, r * 4.7f); }
        void Erase(Action draw) { g.CompositingMode = CompositingMode.SourceCopy; draw(); g.CompositingMode = CompositingMode.SourceOver; }
        if (cam)
        {
            Erase(() => Dot(Color.Transparent, 21.5f, 17.8f, 7.2f));
            Dot(badge, 21.5f, 17.8f, 5.7f);
            Dot(person ?? Color.White, 21.5f, 16.1f, 1.75f);
            using var white = new SolidBrush(person ?? Color.White);
            g.FillPie(white, 44 + 18.3f * 2.35f, 26 + 18.4f * 2.35f, 6.4f * 2.35f, 5.4f * 2.35f, 180, 180);
        }
        if (slash) { Erase(() => Line(Color.Transparent, 13)); Line(line ?? Red, 5); }
        return Layers[key] = b;
    }

    // ---------- text ----------

    private static void Text(Graphics g, string t, RectangleF r, Color c)
    {
        float size = 21;
        Font Face() => new("Segoe UI Semibold", size, GraphicsUnit.Pixel);
        float Width() { using var f = Face(); return g.MeasureString(t, f, 10000, StringFormat.GenericTypographic).Width; }
        while (size > 14 && Width() > r.Width) size -= .5f;
        using var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        using var font = Face();
        using var brush = new SolidBrush(c);
        g.DrawString(t, font, brush, r, format);
    }

    // ---------- files ----------

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (int k in new[] { 1, 2 })
        {
            var end = (k == 2 ? "@2x" : "") + ".png";
            foreach (var (name, icon, label, color) in new[] { ("scene", "scene", "Scene", Orange), ("source", "mic", "Stream mic", Purple), ("live", "live", "Go live", Purple), ("record", "record", "OBS record", Purple), ("clip", "clip", "OBS clip", Purple) })
            {
                using (var small = new Bitmap(20 * k, 20 * k, PixelFormat.Format32bppArgb))
                {
                    using (var g = Open(small)) g.DrawImage(Layer(icon, Color.White, false, Color.White), new RectangleF(0, 0, 20 * k, 20 * k), new RectangleF(84, 48, 120, 120), GraphicsUnit.Pixel);
                    small.Save(Path.Combine(dir, name + end), ImageFormat.Png);
                }
                using var whole = Draw(new(icon, label, color, Mode.Normal));
                using var key = new Bitmap(72 * k, 72 * k, PixelFormat.Format32bppArgb);
                using (var g = Open(key)) g.DrawImage(whole, 0, 0, 72 * k, 72 * k);
                key.Save(Path.Combine(dir, name + "key" + end), ImageFormat.Png);
            }
        }
    }

    /// <summary>One sheet with every key and every state.</summary>
    public static void WriteAll(string path)
    {
        var looks = new List<Look>();
        void Add(string icon, string label, string color, params Mode[] modes) { foreach (var m in modes) looks.Add(new(icon, label, color, m)); }
        foreach (var (i, l) in new[] { ("pad", "PS5"), ("padcam", "PS5 + cam"), ("mon", "PC"), ("moncam", "PC + cam"), ("user", "Cam only"), ("soon", "Starting"), ("brb", "Be right back"), ("end", "Ending"), ("scene", "Just chatting") }) Add(i, l, Orange, Mode.Normal, Mode.Lit, Mode.Grey);
        foreach (var (i, l) in new[] { ("mic", "Stream mic"), ("video", "Facecam"), ("chat", "Discord"), ("speaker", "PS5 sound"), ("music", "Spotify"), ("image", "Alerts") }) Add(i, l, Purple, Mode.Normal, Mode.Off, Mode.Grey);
        Add("live", "Go live", Purple, Mode.Normal, Mode.Grey); Add("live", "LIVE 1:12:35", Purple, Mode.Lit);
        Add("record", "OBS record", Purple, Mode.Normal, Mode.Grey); Add("record", "1:06", Purple, Mode.Red);
        Add("clip", "OBS clip", Purple, Mode.Normal, Mode.Dim); Add("check", "Saved", Purple, Mode.Lit);
        const int cols = 9, step = 156;
        using var sheet = new Bitmap(cols * step, (looks.Count + cols - 1) / cols * step);
        using (var g = Open(sheet))
        {
            g.Clear(Color.Black);
            for (int i = 0; i < looks.Count; i++) using (var b = Draw(looks[i])) g.DrawImage(b, i % cols * step + 6, i / cols * step + 6, K, K);
        }
        sheet.Save(path, ImageFormat.Png);
    }
}
