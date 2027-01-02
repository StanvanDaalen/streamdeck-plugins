using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using GameVolume;
using Svg;

namespace CameraControl;

/// <summary>
/// How a key looks, each key by itself. Keep in step with DEFAULTS in pi.html. A key without a choice, or with one we do
/// not know, keeps the look of 1.0.1: such a key can have been made by that version.
/// </summary>
internal sealed record Look(string Style, string Color)
{
    public const string StandardColor = "#a8336b";

    public static Look Of(string style, string color) => new(style is "border" or "icon" or "color" ? style : "classic",
        System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$") ? color : StandardColor);
}

internal static class Art
{
    public static readonly Color Accent = ColorTranslator.FromHtml("#1FB4CC"), On = ColorTranslator.FromHtml("#43C463"), Away = ColorTranslator.FromHtml("#FF4545");
    /// <summary>The keys: every subject has its own color, and the setups of the camera are silver.</summary>
    internal static readonly Color Silver = ColorTranslator.FromHtml("#B4BFD0");
    private static readonly Color Red = ColorTranslator.FromHtml("#F23F43");
    private static readonly Color Ink = Color.White, Dim = Color.FromArgb(150, 154, 164), Off = Color.FromArgb(90, 94, 104), Back = Color.FromArgb(16, 16, 20), Track = Color.FromArgb(60, 62, 70);

    public static string Url(Bitmap b)
    {
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static Bitmap Picture(string url)
    {
        using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        using var read = new Bitmap(ms);
        return new Bitmap(read);
    }

    private static Graphics Open(Bitmap b)
    {
        var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return g;
    }

    // ---------- photos of the setups ----------

    private static readonly Dictionary<string, (DateTime Time, Bitmap? Image)> Photos = new();

    private static Bitmap? Photo(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var time = File.GetLastWriteTimeUtc(path);
            if (Photos.TryGetValue(path, out var had) && had.Time == time) return had.Image;
            Bitmap? image = null;
            // Read it whole, so Link Controller can always replace the file.
            if (File.Exists(path)) { using var ms = new MemoryStream(File.ReadAllBytes(path)); using var read = new Bitmap(ms); image = new Bitmap(read); }
            had.Image?.Dispose();
            Photos[path] = (time, image);
            return image;
        }
        catch (Exception e) { Log.Write("photo: " + e.Message); return null; }
    }

    /// <summary>The photo fills the box; what sticks out is cut off.</summary>
    private static void Fill(Graphics g, Bitmap p, RectangleF r)
    {
        float k = Math.Max(r.Width / p.Width, r.Height / p.Height), w = r.Width / k, h = r.Height / k;
        g.DrawImage(p, r, new RectangleF((p.Width - w) / 2, (p.Height - h) / 2, w, h), GraphicsUnit.Pixel);
    }

    // ---------- keys ----------

    private const int K = 144;

    /// <summary>The house key style: dark with a soft glow and a border; off is grey.</summary>
    private static void Tile(Graphics g, Color c, bool on)
    {
        using (var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20)) g.SetClip(tile);
        g.Clear(Back);
        if (on) using (var wash = new LinearGradientBrush(new PointF(0, -1), new PointF(0, K), Color.FromArgb(150, c), Color.FromArgb(60, c))) g.FillRectangle(wash, 0, 0, K, K);
        g.ResetClip();
        Border(g, on ? c : Track);
    }

    private static void Border(Graphics g, Color c)
    {
        Block.Rim(g, c);
    }

    /// <summary>One key in the look that was chosen for it. A state shows in every look: chosen, looking away, or no camera.</summary>
    public static string LookKey(Look look, string? name, string icon, string? photo, bool active, bool away, bool connected, bool dim = false) => look.Style switch
    {
        "border" => Bordered(name, icon, photo, active, away, connected, dim),
        "icon" => Bare(name, icon, active, away, connected, dim),
        "color" => Colored(look.Color, name, icon, photo, active, away, connected, dim),
        // Dim says off here; the line is kept for looking away.
        _ when dim => Key(icon, On, false, connected, plain: true),
        // Tracking and looking away had their own colors in 1.0.1.
        _ => icon switch
        {
            "tracking" when !away => Key(icon, On, active, connected),
            "away" => Key(icon, Away, active, connected),
            _ => ClassicSetup(name, icon, photo, active, away, connected),
        },
    };

    /// <summary>The simpler drawings of the newer looks.</summary>
    private static string Plain(string icon) => icon switch { "person" => "face", "keyboard" => "keys", _ => icon };

    /// <summary>Every icon about as large on the key as the others, whatever its shape.</summary>
    private static float Size(string icon) => icon.Split(':')[0] switch
    {
        "face" or "camera" or "away" => 79,
        "typing" => 91,
        "up" or "down" or "left" or "right" => 86,
        "ahead" => 76,
        "text" => 80,
        _ => 70,
    };

    private static void Mark(Graphics g, string? name, string icon, Color c, Color text, bool slash)
    {
        icon = Plain(icon);
        float size = Size(icon) * (name == null ? 1.1f : .92f);
        Slashed(g, icon, new PointF(K / 2f, name == null ? K / 2f : 57), size, c, slash);
        if (name != null) Text(g, name, new RectangleF(12, 102, K - 24, 32), text, 23, StringAlignment.Center, 13);
    }

    /// <summary>Only the icon: blue when chosen, red with a line through it while the camera looks away.</summary>
    private static string Bare(string? name, string icon, bool active, bool away, bool connected, bool dim)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        Mark(g, name, icon, !connected ? Off : away ? Red : active ? Accent : dim ? Dim : Ink, !connected || dim ? Dim : active && !away ? Accent : Ink, away && connected);
        return Url(b);
    }

    /// <summary>Your own background. Chosen is a ring; looking away is dark with a rim, as red does not show on every color.</summary>
    private static string Colored(string color, string? name, string icon, string? photo, bool active, bool away, bool connected, bool dim)
    {
        var c = ColorTranslator.FromHtml(color);
        away &= connected;
        active &= connected;
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        bool light = .299 * c.R + .587 * c.G + .114 * c.B > 150;
        var ink = dim ? Color.FromArgb(200, 203, 210) : light && connected && !away ? Color.FromArgb(17, 17, 17) : Ink;
        using (var tile = PanelArt.Rounded(new RectangleF(0, 0, K, K), 20))
        {
            using (var fill = new SolidBrush(away ? Back : c)) g.FillPath(fill, tile);
            if (!connected || dim) using (var dark = new SolidBrush(Color.FromArgb(connected ? 140 : 190, Back))) g.FillPath(dark, tile);
        }
        if (Photo(photo) is { } picture)
        {
            using (var clip = PanelArt.Rounded(new RectangleF(8, 8, K - 16, K - 16), 13)) g.SetClip(clip);
            Fill(g, picture, new RectangleF(8, 8, K - 16, K - 16));
            using (var shade = new LinearGradientBrush(new PointF(0, 75), new PointF(0, K), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(235, 0, 0, 0))) g.FillRectangle(shade, 0, 76, K, K - 76);
            if (!connected || away) using (var grey = new SolidBrush(Color.FromArgb(170, Back))) g.FillRectangle(grey, 0, 0, K, K);
            g.ResetClip();
            if (away) Mark(g, name, icon, Red, Ink, true);
            else if (name != null) Text(g, name, new RectangleF(14, 102, K - 28, 32), connected ? Color.White : Dim, 23, StringAlignment.Center, 13);
        }
        else Mark(g, name, icon, !connected ? Dim : away ? Red : ink, !connected ? Dim : ink, away);
        // A very dark color would hide the rim.
        if (away) Border(g, .299 * c.R + .587 * c.G + .114 * c.B < 45 ? Track : c);
        else if (active)
        {
            using var path = PanelArt.Rounded(new RectangleF(5, 5, K - 10, K - 10), 16);
            using var ring = new Pen(ink, 6);
            g.DrawPath(ring, path);
        }
        return Url(b);
    }

    /// <summary>The look of 1.0.1, pixel for pixel: a rim and a soft glow, and filled where the camera is now.</summary>
    private static string ClassicSetup(string? name, string icon, string? photo, bool active, bool away, bool connected)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        away &= connected;
        Tile(g, Accent, active);
        if (!active && connected)
        {
            using (var glow = new GraphicsPath()) { glow.AddEllipse(-10, -20, K + 20, K + 20); using var soft = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(70, Accent), SurroundColors = new[] { Color.FromArgb(0, Accent) } }; g.FillPath(soft, glow); }
            Border(g, Color.FromArgb(150, Accent));
        }
        if (Photo(photo) is { } p)
        {
            using (var clip = PanelArt.Rounded(new RectangleF(4, 4, K - 8, K - 8), 16)) g.SetClip(clip);
            Fill(g, p, new RectangleF(4, 4, K - 8, K - 8));
            using (var shade = new LinearGradientBrush(new PointF(0, 75), new PointF(0, K), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(235, 0, 0, 0))) g.FillRectangle(shade, 0, 76, K, K - 76);
            if (!connected || away) using (var grey = new SolidBrush(Color.FromArgb(170, Back))) g.FillRectangle(grey, 0, 0, K, K);
            g.ResetClip();
            Border(g, active ? Accent : Track);
        }
        else if (!away) Drawn(g, icon, name == null ? new RectangleF(34, 34, 76, 76) : new RectangleF(39, 24, 66, 66), connected ? Ink : Off);
        if (away) Slashed(g, icon, new PointF(K / 2f, name == null ? K / 2f : 57), name == null ? 76 : 66, Red, true);
        if (name != null) Text(g, name, new RectangleF(12, 102, K - 24, 32), connected ? Ink : Dim, 23, StringAlignment.Center, 13);
        return Url(b);
    }

    /// <summary>
    /// A setup, or tracking: a rim and a soft glow, and filled when it is chosen. While the camera looks away from it
    /// the icon is red with a line through it.
    /// </summary>
    private static string Bordered(string? name, string icon, string? photo, bool active, bool away, bool connected, bool dim)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        active &= connected;
        away &= connected;
        using (var tile = Block.Shape(new RectangleF(0, 0, K, K), 20)) g.SetClip(tile);
        g.Clear(Back);
        if (Block.Wash(g, Silver, connected ? dim ? .7 : 1 : .4, active)) { }
        else if (connected)
        {
            using (var glow = new GraphicsPath()) { glow.AddEllipse(0, 0, K, K); using var soft = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(dim ? 30 : 107, Silver), SurroundColors = new[] { Color.FromArgb(0, Silver) } }; g.FillPath(soft, glow); }
            if (active) using (var fill = new SolidBrush(Color.FromArgb(140, Silver))) g.FillRectangle(fill, 0, 0, K, K);
        }
        g.ResetClip();
        var picture = Photo(photo);
        if (picture != null)
        {
            using (var clip = Block.Shape(new RectangleF(4, 4, K - 8, K - 8), 16)) g.SetClip(clip);
            Fill(g, picture, new RectangleF(4, 4, K - 8, K - 8));
            using (var shade = new LinearGradientBrush(new PointF(0, 75), new PointF(0, K), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(235, 0, 0, 0))) g.FillRectangle(shade, 0, 76, K, K - 76);
            if (!connected || away) using (var grey = new SolidBrush(Color.FromArgb(170, Back))) g.FillRectangle(grey, 0, 0, K, K);
            g.ResetClip();
        }
        Border(g, Block.Now.Joined ? Silver : !connected || picture != null && !active ? Track : dim ? Color.FromArgb(120, Silver) : Silver);
        icon = Plain(icon);
        if (picture == null || away)
        {
            // Without a name the icon is in the middle and a little larger.
            float size = Size(icon) * (name == null ? 1 : .88f);
            Slashed(g, icon, new PointF(K / 2f, name == null ? K / 2f : 57), size, away ? Red : !connected ? Off : dim ? Dim : Ink, away);
        }
        if (name != null) Text(g, name, new RectangleF(12, 102, K - 24, 32), connected && !dim ? Ink : Dim, 23, StringAlignment.Center, 13);
        return Url(b);
    }

    /// <summary>One of a few setups of which one is chosen, as a switch. <paramref name="film"/>: the icon as it moves, a png in base64.</summary>
    public static string SlotKey(Slot slot, string? film, string icon, string state, bool connected)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        slot.Draw(g, Silver, connected ? 1 : .4, 95);
        using var picture = film != null ? new Bitmap(new MemoryStream(Convert.FromBase64String(film))) : new Bitmap(K, K, PixelFormat.Format32bppArgb);
        if (film == null) using (var q = Open(picture)) Slashed(q, Plain(icon), new PointF(K / 2f, K / 2f), Size(Plain(icon)) * .9f, state == "away" ? Red : state == "on" ? On : Ink, state == "away");
        const float side = K * .88f;
        using var faded = new ImageAttributes();
        // Green and red a little brighter than on the other keys, as the knob behind them is lighter. White stays white.
        float more = state == "off" ? 1 : 1.33f, up = state == "off" ? 0 : .06f;
        faded.SetColorMatrix(new ColorMatrix { Matrix00 = more, Matrix11 = more, Matrix22 = more, Matrix40 = up, Matrix41 = up, Matrix42 = up, Matrix33 = slot.Ink * (connected ? 1 : .45f) });
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        PointF[] to = [new((K - side) / 2, (K - side) / 2), new((K + side) / 2, (K - side) / 2), new((K - side) / 2, (K + side) / 2)];
        g.DrawImage(picture, to, new RectangleF(0, 0, picture.Width, picture.Height), GraphicsUnit.Pixel, faded);
        return Url(b);
    }

    /// <summary>The icon, with a gap around the line so both stay clear.</summary>
    private static void Slashed(Graphics g, string icon, PointF at, float size, Color c, bool slash, int w = K, int h = K)
    {
        // Twice as fine, as the dials are drawn at twice their size.
        using var b = new Bitmap(w * 2, h * 2, PixelFormat.Format32bppArgb);
        using (var on = Open(b))
        {
            on.ScaleTransform(2, 2);
            Drawn(on, icon, new RectangleF(at.X - size / 2, at.Y - size / 2, size, size), c, 1.7f);
            if (slash)
            {
                float r = size >= 70 ? 30 : size * .44f, thick = Math.Min(6, size * .085f);
                PointF from = new(at.X - r, at.Y + r), to = new(at.X + r, at.Y - r);
                on.CompositingMode = CompositingMode.SourceCopy;
                using (var gap = new Pen(Color.Transparent, thick * 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) on.DrawLine(gap, from, to);
                on.CompositingMode = CompositingMode.SourceOver;
                using var line = new Pen(c, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                on.DrawLine(line, from, to);
            }
        }
        g.DrawImage(b, new Rectangle(0, 0, w, h));
    }

    /// <summary>On is bright, off is dark with a line through it.</summary>
    public static string Key(string icon, Color c, bool on, bool connected, bool plain = false)
    {
        using var b = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Open(b);
        on &= connected;
        Tile(g, c, on);
        Icon(g, icon, new RectangleF(32, 32, 80, 80), on ? Ink : plain && connected ? Dim : Off, !on && icon == "tracking" && !plain);
        return Url(b);
    }

    // ---------- dials: 200 x 100, drawn at twice that size ----------

    private static Bitmap Canvas(bool panel, out Graphics g)
    {
        var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        g = Open(b);
        if (!panel) g.Clear(Color.Black);
        g.ScaleTransform(2, 2);
        return b;
    }

    /// <summary>
    /// Left a map of everywhere the camera can look, with the piece it sees now; right how far it is turned.
    /// The arrows on the map are what turning does.
    /// </summary>
    public static string Dial(Pose p, string axis, bool away, bool connected, bool panel, bool simple, string? lens = null)
    {
        using var b = Canvas(panel, out var g);
        using var _ = g;
        if (!connected) { Missing(g); return Url(b); }
        bool tracking = p.Mode == Device.Tracking;
        var c = away ? Away : tracking ? On : Accent;
        var map = new RectangleF(24, 26, 74, 48);
        using (var pen = new Pen(Track, 1.5f)) using (var path = PanelArt.Rounded(map, 5)) g.DrawPath(pen, path);
        // Right of the picture is a lower pan, so the map runs from high to low.
        float zoom = Math.Max(1, p.Zoom / 100f), w = Math.Max(8, 24 / zoom), h = Math.Max(6, 15 / zoom);
        float x = map.X + map.Width * (float)((Camera.PanMax - p.Pan) / (2 * Camera.PanMax)), y = map.Y + map.Height * (float)((90 - Math.Clamp(p.Tilt, -90, 90)) / 180);
        var view = new RectangleF(Math.Clamp(x - w / 2, map.X + 2.5f, map.Right - w - 2.5f), Math.Clamp(y - h / 2, map.Y + 2.5f, map.Bottom - h - 2.5f), w, h);
        using (var fill = new SolidBrush(Color.FromArgb(70, c))) using (var pen = new Pen(c, 2)) using (var path = PanelArt.Rounded(view, 2.5f)) { g.FillPath(fill, path); g.DrawPath(pen, path); }
        void Arrow(float ax, float ay, float dx, float dy, bool on)
        {
            using var pen = new Pen(on ? Ink : Track, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[] { new PointF(ax - dx * 3 + dy * 4, ay - dy * 3 + dx * 4), new PointF(ax, ay), new PointF(ax - dx * 3 - dy * 4, ay - dy * 3 - dx * 4) });
        }
        float cx = map.X + map.Width / 2, cy = map.Y + map.Height / 2;
        Arrow(map.X - 6, cy, -1, 0, axis == "pan"); Arrow(map.Right + 6, cy, 1, 0, axis == "pan");
        Arrow(cx, map.Y - 6, 0, -1, axis == "tilt"); Arrow(cx, map.Bottom + 6, 0, 1, axis == "tilt");

        if (!simple)
        {
            var column = new RectangleF(114, 0, 74, 0);
            string title = away ? "Looking away" : tracking ? "AI tracking" : axis switch { "pan" => "Left / right", "tilt" => "Up / down", _ => "Zoom" };
            Text(g, title, column with { Y = 20, Height = 16 }, away || tracking ? c : Dim, 12.5f, StringAlignment.Center);
            string value = axis switch { "pan" => Degrees(p.Pan), "tilt" => Degrees(p.Tilt), _ => Times(p.Zoom) };
            Text(g, value, column with { Y = 36, Height = 28 }, Ink, 25, StringAlignment.Center);
            string side = axis switch
            {
                "pan" => Math.Round(p.Pan) == 0 ? "center" : p.Pan > 0 ? "left" : "right",
                "tilt" => Math.Round(p.Tilt) == 0 ? "level" : p.Tilt > 0 ? "up" : "down",
                _ => "zoom",
            };
            // Zoomed in shows beside the direction; without zoom that would be one number too many.
            if (axis != "zoom" && p.Zoom > 105) side += " · " + Times(p.Zoom);
            if (axis != "zoom") Text(g, side, column with { Y = 64, Height = 16 }, Dim, 12.5f, StringAlignment.Center);
            return Url(b);
        }

        // One thing to read: how far, and below it which way. While the camera follows you or looks away the direction
        // says nothing, so then an icon tells what it does. The zoom only shows where you turn the zoom.
        var right = new RectangleF(112, 0, 76, 0);
        string label;
        if (axis != "zoom" && (away || tracking))
        {
            // Looking away: the camera of the Look Away key, with its padlock.
            if (away && lens != null) Film(g, lens, new RectangleF(112, 14, 74, 74));
            else Slashed(g, away ? "camera" : "tracking", new PointF(150, away ? 50 : 41), away ? 44 : 34, c, away, 200, 100);
            label = away ? "" : "Following"; // the icon says enough
        }
        else
        {
            Text(g, axis switch { "pan" => Degrees(p.Pan), "tilt" => Degrees(p.Tilt), _ => Times(p.Zoom) }, right with { Y = 23, Height = 36 }, Ink, 32, StringAlignment.Center);
            label = axis switch
            {
                "pan" => Math.Round(p.Pan) == 0 ? "Center" : p.Pan > 0 ? "Left" : "Right",
                "tilt" => Math.Round(p.Tilt) == 0 ? "Level" : p.Tilt > 0 ? "Up" : "Down",
                _ => "Zoom",
            };
        }
        Text(g, label, right with { Y = 60, Height = 18 }, axis != "zoom" && (away || tracking) ? c : Dim, 15, StringAlignment.Center);
        return Url(b);
    }

    private static string Degrees(double v) => Math.Abs(Math.Round(v)).ToString("0") + "°";
    private static string Times(int zoom) => (zoom / 100.0).ToString("0.0") + "×";

    /// <summary>The setup you turned to with its photo; dots show which one of how many.</summary>
    /// <param name="icon">The picture of its key (Movement.cs) as it is now; without one a line icon.</param>
    /// <param name="before">The setup that slides out of the tile, with its picture.</param>
    /// <param name="slide">0 to 1, below 0 when turned back.</param>
    public static string SetupsDial(IReadOnlyList<Setup> setups, int at, bool active, bool photo, string? note, Color noteColor, bool connected, bool panel, string? icon = null, (Setup Setup, string? Icon)? before = null, float slide = 1, string? state = null)
    {
        using var b = Canvas(panel, out var g);
        using var _ = g;
        if (!connected) { Missing(g); return Url(b); }
        if (setups.Count == 0)
        {
            Text(g, "No setups yet", new RectangleF(14, 28, 172, 22), Ink, 16, StringAlignment.Center);
            Text(g, "Save them in Link Controller", new RectangleF(14, 52, 172, 18), Dim, 12, StringAlignment.Center);
            return Url(b);
        }
        var s = setups[at];
        var box = panel ? new RectangleF(PanelArt.X, PanelArt.Y, PanelArt.W, PanelArt.H) : new RectangleF(0, 0, 200, 100);
        var image = photo ? Photo(s.Photo) : null;
        if (image != null)
        {
            var whole = g.Save();
            using (var clip = PanelArt.Rounded(box, panel ? PanelArt.Radius : .1f)) g.SetClip(clip);
            Fill(g, image, box);
            using (var shade = new LinearGradientBrush(new PointF(0, box.Y + box.Height * .35f - 1), new PointF(0, box.Bottom), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(240, 0, 0, 0))) g.FillRectangle(shade, box.X, box.Y + box.Height * .35f, box.Width, box.Height);
            g.Restore(whole);
            Text(g, s.Name, new RectangleF(16, 56, 168, 24), Ink, 19, StringAlignment.Near);
        }
        else
        {
            // The icon of its key, always in the same place, on the color of what the camera does; the name beside it.
            var tile = new RectangleF(15, 18, 64, 64);
            using (var shape = PanelArt.Rounded(tile, 11))
            {
                using (var back = new SolidBrush(ColorTranslator.FromHtml(!active || state == null ? "#26282E" : state == "away" ? "#4A1F25" : "#1C3D29"))) g.FillPath(back, shape);
                var all = g.Save();
                g.SetClip(shape, CombineMode.Intersect);
                float gone = Math.Abs(slide), way = slide < 0 ? -1 : 1;
                void Put(Setup x, string? png, float y)
                {
                    if (png == null) { Drawn(g, IconOf(x.Name, null), new RectangleF(tile.X + 13, tile.Y + 13 + y, 38, 38), active ? On : Ink); return; }
                    Film(g, png, tile with { Y = tile.Y + y });
                }
                if (gone < 1 && before is { } old) Put(old.Setup, old.Icon, -way * gone * 64);
                Put(s, icon, way * (1 - gone) * 64);
                g.Restore(all);
            }
            bool line = note != null || active;
            Text(g, s.Name, new RectangleF(90, line ? 22 : 28, 98, 30), Ink, 24, StringAlignment.Near, 14);
            if (line) Text(g, note ?? "In use", new RectangleF(90, 51, 98, 17), note != null ? noteColor : Dim, 13, StringAlignment.Near);
            for (int i = 0; i < setups.Count && setups.Count > 1; i++)
                using (var dot = new SolidBrush(i == at ? Ink : Color.FromArgb(90, 200, 200, 210))) g.FillEllipse(dot, 92 + i * 8, 74, 4, 4);
            return Url(b);
        }
        if (note != null)
        {
            float w = Width(g, note, 11.5f) + 12;
            var tag = new RectangleF(184 - w, 14, w, 17);
            using (var back = new SolidBrush(Color.FromArgb(200, 0, 0, 0))) using (var path = PanelArt.Rounded(tag, 5)) g.FillPath(back, path);
            Text(g, note, tag, noteColor, 11.5f, StringAlignment.Center);
        }
        if (setups.Count > 1)
            for (int i = 0; i < setups.Count; i++)
                using (var dot = new SolidBrush(i == at ? Ink : Color.FromArgb(120, 200, 200, 210))) g.FillEllipse(dot, 100 - setups.Count * 3.5f + 1.5f + i * 7, 83, 4, 4);
        return Url(b);
    }

    /// <summary>A picture of a key's film, without the empty edge around it.</summary>
    private static void Film(Graphics g, string png, RectangleF to)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(png));
        using var film = new Bitmap(stream);
        g.DrawImage(film, to, new RectangleF(16, 16, 112, 112), GraphicsUnit.Pixel);
    }

    /// <summary>In its own privacy mode the camera listens to nobody.</summary>
    public static string Asleep(bool panel)
    {
        using var b = Canvas(panel, out var g);
        using var _ = g;
        Text(g, "Camera is asleep", new RectangleF(14, 27, 172, 22), Ink, 17, StringAlignment.Center);
        Text(g, "Lift the lens by hand", new RectangleF(14, 51, 172, 20), Dim, 13, StringAlignment.Center);
        return Url(b);
    }

    private static void Missing(Graphics g)
    {
        Icon(g, "camera", new RectangleF(84, 18, 32, 32), Off, true);
        Text(g, "No camera", new RectangleF(14, 56, 172, 22), Dim, 15, StringAlignment.Center);
    }

    // ---------- icons of the setups: Lucide (lucide.dev, ISC license), 24 x 24 ----------

    private static readonly Dictionary<string, string> Lucide = new()
    {
        ["person"] = "<path d='M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2'/><circle cx='12' cy='7' r='4'/>",
        ["check"] = "<path d='M20 6 9 17l-5-5'/>",
        ["face"] = "<circle cx='12' cy='8' r='4'/><path d='M4.5 20a7.5 7.5 0 0 1 15 0'/>",
        ["car"] = "<path d='m21 8-2 2-1.5-3.7A2 2 0 0 0 15.646 5H8.4a2 2 0 0 0-1.903 1.257L5 10 3 8M7 14h.01M17 14h.01M5 18v2M19 18v2'/><rect width='18' height='8' x='3' y='10' rx='2'/>",
        ["keyboard"] = "<path d='M6 8h.01M10 8h.01M14 8h.01M18 8h.01M8 12h.01M12 12h.01M16 12h.01M7 16h10'/><rect width='20' height='16' x='2' y='4' rx='2'/>",
        ["keys"] = "<rect x='1.5' y='6' width='21' height='12.5' rx='2'/><path d='M5 9.5h.01M8.5 9.5h.01M12 9.5h.01M15.5 9.5h.01M19 9.5h.01M5 12.3h.01M8.5 12.3h.01M12 12.3h.01M15.5 12.3h.01M19 12.3h.01M8 15.3h8'/>",
        ["tracking"] = "<path d='M3 8V5a2 2 0 0 1 2-2h3M16 3h3a2 2 0 0 1 2 2v3M21 16v3a2 2 0 0 1-2 2h-3M8 21H5a2 2 0 0 1-2-2v-3'/><circle cx='12' cy='10' r='2.5'/><path d='M7.5 17a4.5 4.5 0 0 1 9 0'/>",
        ["bed"] = "<path d='M2 20v-8a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v8M4 10V6a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v4M12 4v6M2 18h20'/>",
        ["wrench"] = "<path d='M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z'/>",
        ["home"] = "<path d='M15 21v-8a1 1 0 0 0-1-1h-4a1 1 0 0 0-1 1v8M3 10a2 2 0 0 1 .709-1.528l7-6a2 2 0 0 1 2.582 0l7 6A2 2 0 0 1 21 10v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z'/>",
        ["game"] = "<path d='M6 12h4M8 10v4M15 13h.01M18 11h.01'/><rect width='20' height='12' x='2' y='6' rx='2'/>",
    };

    /// <summary>The chosen icon, or one that fits the name.</summary>
    public static string IconOf(string name, string? chosen)
    {
        if (chosen is { Length: > 0 } and not "auto") return chosen;
        bool Has(params string[] words) => words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Has("sim", "race", "rig", "car") ? "car" : Has("desk", "bureau", "keyboard") ? "keyboard" : Has("bed", "sleep") ? "bed"
            : Has("bouw", "build", "work", "tool") ? "wrench" : Has("game", "console", "ps5") ? "game" : Has("room", "home", "kamer") ? "home"
            : Has("cam", "face", "me", "person") ? "person" : "camera";
    }

    /// <summary>The film (Movement.cs) that the key of such a setup plays.</summary>
    public static string? FilmOf(string name) => IconOf(name, null) switch
    {
        "car" => name.Contains('2') ? "c.sim2" : "c.sim", "keyboard" => "c.desk", "bed" => "c.bed", "wrench" => "c.bouw", "person" => "c.cam", _ => null,
    };

    /// <summary>Icons that are one filled shape: the arrows and zoom (Material Design Icons, Apache 2.0) and the pin.</summary>
    private static readonly Dictionary<string, string> Solid = new()
    {
        ["up"] = "M15,20H9V12H4.16L12,4.16L19.84,12H15V20Z",
        ["down"] = "M9,4H15V12H19.84L12,19.84L4.16,12H9V4Z",
        ["left"] = "M20,9V15H12V19.84L4.16,12L12,4.16V9H20Z",
        ["right"] = "M4,15V9H12V4.16L19.84,12L12,19.84V15H4Z",
        ["zoomIn"] = "M9,2A7,7 0 0,1 16,9C16,10.57 15.5,12 14.61,13.19L15.41,14H16L22,20L20,22L14,16V15.41L13.19,14.61C12,15.5 10.57,16 9,16A7,7 0 0,1 2,9A7,7 0 0,1 9,2M8,5V8H5V10H8V13H10V10H13V8H10V5H8Z",
        ["zoomOut"] = "M9,2A7,7 0 0,1 16,9C16,10.57 15.5,12 14.61,13.19L15.41,14H16L22,20L20,22L14,16V15.41L13.19,14.61C12,15.5 10.57,16 9,16A7,7 0 0,1 2,9A7,7 0 0,1 9,2M5,8V10H13V8H5Z",
        ["ahead"] = "M12,9A3,3 0 0,0 9,12A3,3 0 0,0 12,15A3,3 0 0,0 15,12A3,3 0 0,0 12,9M19,19H15V21H19A2,2 0 0,0 21,19V15H19M19,3H15V5H19V9H21V5A2,2 0 0,0 19,3M5,5H9V3H5A2,2 0 0,0 3,5V9H5M5,15H3V19A2,2 0 0,0 5,21H9V19H5V15Z",
        ["spot"] = "M12 2a7.5 7.5 0 0 0-7.5 7.5C4.5 15 12 22 12 22s7.5-7 7.5-12.5A7.5 7.5 0 0 0 12 2zm0 10.2a2.7 2.7 0 1 1 0-5.4 2.7 2.7 0 0 1 0 5.4z",
    };

    // ---------- the typing keyboard: a case with four rows of loose keys, each row a little further ----------

    /// <summary>How long six keys going down one after the other takes, in milliseconds.</summary>
    public const int TypingTime = 960;
    // When which key goes down: left and right in turn, the space bar last.
    private static readonly Dictionary<int, int> Typed = new() { [10] = 0, [20] = 100, [18] = 200, [13] = 300, [3] = 400, [12] = 500, [25] = 640 };
    private static readonly float[][] KeyRows = { new[] { 1, 1, 1, 1, 1, 1, 1, 2f }, new[] { 1.5f, 1, 1, 1, 1, 1, 1, 1.5f }, new[] { 1.75f, 1, 1, 1, 1, 1, 2.25f }, new[] { 1.25f, 1.25f, 4, 1.25f, 1.25f } };

    /// <summary>In a 24 x 24 box, so many milliseconds after the press.</summary>
    private static void TypingKeyboard(Graphics g, RectangleF r, Color c, int at)
    {
        const float unit = 2.11f, gap = .5f;
        var state = g.Save();
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(r.Width / 24, r.Height / 24);
        using (var pen = new Pen(c, .85f)) using (var frame = PanelArt.Rounded(new RectangleF(1.15f, 6.43f, 21.7f, 11.14f), 1.9f)) g.DrawPath(pen, frame);
        int n = 0;
        for (int row = 0; row < KeyRows.Length; row++)
        {
            float x = 12 - 4.5f * unit;
            foreach (var wide in KeyRows[row])
            {
                // Quickly down, a moment there, softly up again.
                float t = Typed.TryGetValue(n++, out int from) ? (at - from) / 320f : -1;
                float down = t is <= 0 or >= 1 ? 0 : t < .3f ? t / .3f : t < .45f ? 1 : 1 - (t - .45f) / .55f;
                var key = new RectangleF(x + gap / 2, 12 - 2 * unit + row * unit + gap / 2, wide * unit - gap, unit - gap);
                key.Inflate(-key.Width * .09f * down, -key.Height * .09f * down);
                key.Offset(0, .25f * down);
                using var fill = new SolidBrush(Color.FromArgb((int)(c.A * (1 - .88f * down)), c));
                using var cap = PanelArt.Rounded(key, .42f);
                g.FillPath(fill, cap);
                x += wide * unit;
            }
        }
        g.Restore(state);
    }

    private static void Drawn(Graphics g, string icon, RectangleF r, Color c, float width = 2)
    {
        if (icon.StartsWith("typing", StringComparison.Ordinal)) { TypingKeyboard(g, r, c, icon.Length > 7 ? int.Parse(icon.AsSpan(7)) : TypingTime); return; }
        if (icon.StartsWith("text:", StringComparison.Ordinal))
        {
            using var bold = new Font("Segoe UI", r.Height * .43f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(c);
            using var middle = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip };
            g.DrawString(icon[5..], bold, brush, r, middle);
            return;
        }
        if (Solid.TryGetValue(icon, out var path))
        {
            var filled = SvgDocument.FromSvg<SvgDocument>($"<svg xmlns='http://www.w3.org/2000/svg' width='24' height='24' viewBox='0 0 24 24'><path fill='{ColorTranslator.ToHtml(Color.FromArgb(c.R, c.G, c.B))}' fill-rule='evenodd' d='{path}'/></svg>");
            using var solid = filled.Draw(288, 288);
            g.DrawImage(solid, r);
            return;
        }
        if (!Lucide.TryGetValue(icon, out var shape)) { Icon(g, icon == "away" ? "away" : "camera", r, c); return; }
        var svg = SvgDocument.FromSvg<SvgDocument>($"<svg xmlns='http://www.w3.org/2000/svg' width='24' height='24' viewBox='0 0 24 24' fill='none' stroke='{ColorTranslator.ToHtml(Color.FromArgb(c.R, c.G, c.B))}' stroke-width='{width.ToString(System.Globalization.CultureInfo.InvariantCulture)}' stroke-linecap='round' stroke-linejoin='round'>{shape}</svg>");
        using var image = svg.Draw(192, 192);
        g.DrawImage(image, r);
    }

    // ---------- icons, in a 20 x 20 box ----------

    private static void Icon(Graphics g, string name, RectangleF r, Color c, bool slash = false)
    {
        var state = g.Save();
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(r.Width / 20, r.Height / 20);
        using var pen = new Pen(c, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(c);
        void Corners(float a, float z, float l)
        {
            foreach (var (x, y, dx, dy) in new[] { (a, a, 1, 1), (z, a, -1, 1), (a, z, 1, -1), (z, z, -1, -1) })
                g.DrawLines(pen, new[] { new PointF(x + dx * l, y), new PointF(x, y), new PointF(x, y + dy * l) });
        }
        switch (name)
        {
            case "tracking": // a person in a viewfinder
                Corners(1.8f, 18.2f, 3.4f);
                g.FillEllipse(fill, 7.4f, 4.6f, 5.2f, 5.2f);
                using (var body = new GraphicsPath()) { body.AddArc(4.8f, 10.8f, 10.4f, 9.6f, 180, 180); body.CloseFigure(); g.FillPath(fill, body); }
                break;
            case "setups": // a camera head with two more behind it
                g.DrawLine(pen, 6, 2.2f, 14, 2.2f);
                g.DrawLine(pen, 4, 5.4f, 16, 5.4f);
                using (var path = PanelArt.Rounded(new RectangleF(1.8f, 8.6f, 16.4f, 9.6f), 2)) g.DrawPath(pen, path);
                g.FillEllipse(fill, 7.6f, 11, 4.8f, 4.8f);
                break;
            case "away": // the lens turned down
                g.DrawEllipse(pen, 5.6f, 1.6f, 12.8f, 12.8f);
                g.FillEllipse(fill, 9.4f, 7.8f, 5.2f, 5.2f);
                g.DrawLine(pen, 12, 14.4f, 12, 18.2f);
                g.DrawLine(pen, 7.6f, 18.2f, 16.4f, 18.2f);
                g.DrawLines(pen, new[] { new PointF(.6f, 7), new PointF(2.6f, 9.4f), new PointF(4.6f, 7) });
                break;
            default: // a webcam on its foot
                g.DrawEllipse(pen, 3.6f, 1.6f, 12.8f, 12.8f);
                g.FillEllipse(fill, 7.4f, 5.4f, 5.2f, 5.2f);
                g.DrawLine(pen, 10, 14.4f, 10, 18.2f);
                g.DrawLine(pen, 5.6f, 18.2f, 14.4f, 18.2f);
                break;
        }
        if (slash)
        {
            using var cut = new Pen(Back, 4.4f);
            g.DrawLine(cut, 2.4f, 1.2f, 18.8f, 17.6f);
            g.DrawLine(pen, 1.8f, 1.8f, 18.2f, 18.2f);
        }
        g.Restore(state);
    }

    private static Font Face(float size) => new("Segoe UI Semibold", size, GraphicsUnit.Pixel);

    private static float Width(Graphics g, string t, float size)
    {
        if (t.Length == 0) return 0;
        using var f = Face(size);
        return g.MeasureString(t, f, 10000, StringFormat.GenericTypographic).Width;
    }

    private static void Text(Graphics g, string t, RectangleF r, Color c, float size, StringAlignment align, float min = 9)
    {
        while (size > min && Width(g, t, size) > r.Width) size -= .5f;
        using var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = align, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip, Trimming = StringTrimming.EllipsisCharacter };
        using var font = Face(size);
        using var brush = new SolidBrush(c);
        g.DrawString(t, font, brush, r, f);
    }

    // ---------- icons in the Stream Deck app ----------

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, int size, Action<Graphics> draw)
        {
            foreach (int k in new[] { 1, 2 })
            {
                using var b = new Bitmap(size * k, size * k, PixelFormat.Format32bppArgb);
                using (var g = Open(b)) { g.ScaleTransform(k, k); draw(g); }
                b.Save(Path.Combine(dir, name + (k == 2 ? "@2x" : "") + ".png"), ImageFormat.Png);
            }
        }
        foreach (var (file, icon) in new[] { ("action", "camera"), ("setups", "setups"), ("tracking", "tracking"), ("away", "away") })
            Save(file, 20, g => Icon(g, icon, new RectangleF(0, 0, 20, 20), Color.White));
        foreach (var (file, icon) in new[] { ("move", "ahead"), ("spot", "spot") })
        {
            Save(file, 20, g => Drawn(g, icon, new RectangleF(-1, -1, 22, 22), Color.White));
            Save(file + "key", 72, g => { g.ScaleTransform(.5f, .5f); using var on = Picture(Bordered(null, icon, null, false, false, true, false)); g.DrawImage(on, 0, 0, K, K); });
        }
        // The plugin and category logos are drawn files in the repo (docs/icons), not made here.
        foreach (var (file, icon, c) in new[] { ("key", "setups", Accent), ("trackingkey", "tracking", On), ("awaykey", "away", Away) })
            Save(file, 72, g => { g.ScaleTransform(.5f, .5f); Tile(g, c, true); Icon(g, icon, new RectangleF(32, 32, 80, 80), Ink); });
    }
}
