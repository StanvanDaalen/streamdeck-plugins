using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using GameVolume;

namespace SetupKey;

/// <summary>The key: the icon of the setup, if you like with its name or your monitors below it.</summary>
internal static class Art
{
    private const int K = 144;
    /// <summary>How large an icon is on a switch.</summary>
    public const float InSlot = .76f;

    /// <summary>The monitors now, as rectangles; a saved monitor that is off is not drawn.</summary>
    public sealed record Screen(string Id, string Model, RectangleF Bounds);

    public static List<Screen> Screens() => WindowPlacement.Monitors().Select(m =>
        new Screen(m.Id, m.Model, RectangleF.FromLTRB(m.Bounds.Left, m.Bounds.Top, m.Bounds.Right, m.Bounds.Bottom))).ToList();

    /// <param name="style">icon | name (the icon with the name below it) | screens (the icon with small monitors below it)</param>
    /// <param name="on">The setup is on and the next press puts it back: a brighter glow.</param>
    /// <param name="step">While it is being put back: which dot of the running light is lit; -1 = not busy.</param>
    public static string Key(SavedSetup? setup, List<Screen> screens, string style, bool on, int step = -1, Look? look = null)
    {
        using var bmp = Draw(setup, screens, style, on, step, look ?? Look.Border);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    internal static Bitmap Draw(SavedSetup? setup, List<Screen> screens, string style, bool on, int step, Look look)
    {
        var bmp = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Color accent;
        try { accent = ColorTranslator.FromHtml(setup?.Color ?? "#8A8F9C"); } catch { accent = Color.DodgerBlue; }
        bool orange = look.Orange && setup != null;
        if (orange) accent = Color.FromArgb(0xFF, 0x83, 0x30);

        var ink = Color.White;
        if (look.Slot is { } slot)
        {
            slot.Draw(g, accent);
            using var icon = new Bitmap(K, K, PixelFormat.Format32bppPArgb);
            using (var q = Graphics.FromImage(icon))
            {
                q.SmoothingMode = SmoothingMode.AntiAlias;
                q.PixelOffsetMode = PixelOffsetMode.HighQuality;
                Icons.Draw(q, setup == null ? "desk" : Icons.Of(setup, orange), K / 2f, K / 2f, 74 * InSlot, ink, setup, orange);
            }
            using var faded = new ImageAttributes();
            faded.SetColorMatrix(new ColorMatrix { Matrix33 = slot.Ink });
            g.DrawImage(icon, new Rectangle(0, 0, K, K), 0, 0, K, K, GraphicsUnit.Pixel, faded);
            return bmp;
        }
        if (look.Style == "border") Tile(g, accent, on || step >= 0 ? 190 : orange ? 107 : 100, orange);
        else if (look.Style == "color")
        {
            var back = look.Color ?? accent;
            ink = Look.Ink(back);
            Plate(g, back, on ? ink : null);
        }
        // Only the icon: a line in the setup's color while it is on.
        else if (on && step < 0)
        {
            using var line = new SolidBrush(accent);
            using var bar = Rounded(new RectangleF(K / 2f - 30, 132, 60, 8), 4);
            g.FillPath(line, bar);
        }

        string text = setup == null ? "Choose" : style == "name" ? setup.Name : "";
        bool small = text.Length > 0 || style == "screens" && screens.Count > 0;
        Icons.Draw(g, setup == null ? "desk" : Icons.Of(setup, orange), K / 2f, small ? 56 : step >= 0 ? 66 : 72, small ? 58 : 74, ink, setup, orange);
        if (step >= 0)
        {
            for (int i = 0; i < 3; i++)
            {
                using var dot = new SolidBrush(i == step % 3 ? ink : Color.FromArgb(70, ink));
                g.FillEllipse(dot, K / 2f - 24 + i * 20, 116, 8, 8);
            }
        }
        else if (text.Length > 0) Text(g, text, new RectangleF(10, 97, K - 20, 32), ink);
        else if (small) Monitors(g, setup!, screens, new RectangleF(32, 96, K - 64, 34), ink);
        return bmp;
    }

    /// <summary>The house key style: dark, a glow behind the icon and a border, all around.</summary>
    /// <param name="even">The glow fades evenly up to the border.</param>
    public static void Tile(Graphics g, Color accent, int glowing, bool even = false)
    {
        using (var tile = Block.Shape(new RectangleF(0, 0, K, K), 20))
        {
            using var back = new SolidBrush(Color.FromArgb(17, 17, 21));
            g.FillPath(back, tile);
            using var round = new GraphicsPath();
            // In a block the color runs on in the next key; 107 is how a key glows at rest.
            if (!Block.Wash(g, accent, glowing / 107.0))
            {
                if (even) round.AddEllipse(0, 0, K, K); else round.AddEllipse(-6, -6, K + 12, K + 12);
                using var glow = new PathGradientBrush(round) { CenterColor = Color.FromArgb(glowing, accent), SurroundColors = new[] { Color.FromArgb(0, accent) } };
                if (!even) glow.SetSigmaBellShape(1f);
                g.FillPath(glow, even ? round : tile);
            }
        }
        Block.Rim(g, accent);
    }

    /// <summary>A background of one color; a ring means on, which shows on every color.</summary>
    public static void Plate(Graphics g, Color back, Color? ring)
    {
        using var brush = new SolidBrush(back);
        using var tile = Rounded(new RectangleF(0, 0, K, K), 20);
        g.FillPath(brush, tile);
        if (ring is not { } color) return;
        using var pen = new Pen(color, 7);
        using var path = Rounded(new RectangleF(7, 7, K - 14, K - 14), 15);
        g.DrawPath(pen, path);
    }

    /// <summary>What is below the icon of a key with a name or monitors.</summary>
    public static void Below(Graphics g, SavedSetup setup, List<Screen> screens, string style, Color ink, Color full)
    {
        if (style == "name") Text(g, setup.Name, new RectangleF(10, 97, K - 20, 32), ink);
        else Monitors(g, setup, screens, new RectangleF(32, 96, K - 64, 34), ink.A == 255 ? full : ink);
    }

    /// <summary>The monitors as they stand on the desk; filled where the setup puts something.</summary>
    private static void Monitors(Graphics g, SavedSetup setup, List<Screen> screens, RectangleF room, Color ink)
    {
        var all = screens.Select(s => s.Bounds).Aggregate(RectangleF.Union);
        float scale = Math.Min(room.Width / all.Width, room.Height / all.Height);
        float ox = room.X + (room.Width - all.Width * scale) / 2, oy = room.Y + (room.Height - all.Height * scale) / 2;
        foreach (var s in screens)
        {
            using var frame = Rounded(new RectangleF(ox + (s.Bounds.X - all.X) * scale + 1, oy + (s.Bounds.Y - all.Y) * scale + 1, s.Bounds.Width * scale - 2, s.Bounds.Height * scale - 2), 2);
            bool used = setup.Windows.Any(w => w.On && w.At.State != "min" && On(w.At, s, screens));
            using var white = new SolidBrush(ink);
            using var line = new Pen(used ? ink : ink == Color.White ? Color.FromArgb(120, 122, 132) : Color.FromArgb(130, ink), 1.5f);
            if (used) g.FillPath(white, frame);
            g.DrawPath(line, frame);
        }
    }

    private static bool On(Place p, Screen s, List<Screen> all) =>
        p.Monitor.Equals(s.Id, StringComparison.OrdinalIgnoreCase)
        || !all.Any(x => x.Id.Equals(p.Monitor, StringComparison.OrdinalIgnoreCase)) && p.MonitorName == s.Model && all.Count(x => x.Model == s.Model) == 1;

    private static void Text(Graphics g, string text, RectangleF r, Color color)
    {
        using var f = new StringFormat(StringFormat.GenericTypographic)
        { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        using var brush = new SolidBrush(color);
        float size = 23;
        while (true)
        {
            using var font = new Font("Segoe UI Semibold", size, GraphicsUnit.Pixel);
            if (size > 15 && g.MeasureString(text, font, 1000, f).Width > r.Width) { size--; continue; }
            g.DrawString(text, font, brush, r, f);
            return;
        }
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---------- icons in the Stream Deck app ----------

    /// <summary>Two screens with windows, white, in a 20x20 box.</summary>
    public static void Logo(Graphics g, float s, Color c)
    {
        float u = s / 20f;
        using var pen = new Pen(c, 1.5f * u) { LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(c);
        using (var a = Rounded(new RectangleF(1.5f * u, 4 * u, 11 * u, 12 * u), 1.5f * u)) g.DrawPath(pen, a);
        using (var b = Rounded(new RectangleF(14.5f * u, 4 * u, 4 * u, 12 * u), 1.5f * u)) g.DrawPath(pen, b);
        g.FillRectangle(brush, 3.7f * u, 6.2f * u, 3 * u, 7.6f * u);
        g.FillRectangle(brush, 7.6f * u, 6.2f * u, 2.8f * u, 3.4f * u);
        g.FillRectangle(brush, 7.6f * u, 10.4f * u, 2.8f * u, 3.4f * u);
    }

    public static void WriteAssets(string dir)
    {
        Directory.CreateDirectory(dir);
        void Save(string name, int size, Action<Graphics, int> draw)
        {
            foreach (int k in new[] { 1, 2 })
            {
                using var b = new Bitmap(size * k, size * k, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(b)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; draw(g, size * k); }
                b.Save(Path.Combine(dir, name + (k == 2 ? "@2x" : "") + ".png"), ImageFormat.Png);
            }
        }
        Save("action", 20, (g, s) => Logo(g, s, Color.White));
        Save("away", 20, (g, s) => { g.ScaleTransform(s / 72f, s / 72f); g.TranslateTransform(-36, -36); Away.Icon(g, "walk", Color.White); });
        Save("awaykey", 72, (g, s) => Away.Draw(g, s, false, new(Look.Plain, null)));
        Save("brbkey", 72, (g, s) => Away.Draw(g, s, false, Look.Border));
        // The plugin and category logos are drawn files in the repo (docs/icons), not made here.
Save("key", 72, (g, s) => { using var b = Draw(new SavedSetup { Icon = "desk", Color = "#8A8F9C" }, new(), "icon", false, -1, Look.Border); g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(b, 0, 0, s, s); });
    }
}
