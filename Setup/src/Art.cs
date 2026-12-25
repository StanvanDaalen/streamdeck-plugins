using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using GameVolume;

namespace SetupKey;

/// <summary>The key: your monitors as they stand on the desk, with the windows of the setup on them.</summary>
internal static class Art
{
    private const int K = 144;

    /// <summary>The monitors now, as rectangles; a saved monitor that is off is not drawn.</summary>
    public sealed record Screen(string Id, string Model, RectangleF Bounds);

    public static List<Screen> Screens() => WindowPlacement.Monitors().Select(m =>
        new Screen(m.Id, m.Model, RectangleF.FromLTRB(m.Bounds.Left, m.Bounds.Top, m.Bounds.Right, m.Bounds.Bottom))).ToList();

    /// <param name="active">The setup used last: bright.</param>
    /// <param name="step">While it is being put back: which dot of the running light is lit; -1 = not busy.</param>
    public static string Key(SavedSetup? setup, List<Screen> screens, bool active, bool showName, int step = -1)
    {
        using var bmp = Draw(setup, screens, active, showName, step);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private static Bitmap Draw(SavedSetup? setup, List<Screen> screens, bool active, bool showName, int step)
    {
        var bmp = new Bitmap(K, K, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Color accent;
        try { accent = ColorTranslator.FromHtml(setup?.Color ?? "#6A6E78"); } catch { accent = Color.DodgerBlue; }
        bool lit = active || step >= 0;

        // The house key style: dark, with a soft glow and a border in the setup's color.
        using (var tile = Rounded(new RectangleF(0, 0, K, K), 20))
        {
            g.SetClip(tile);
            g.Clear(Color.FromArgb(16, 16, 20));
            using var wash = new LinearGradientBrush(new PointF(0, -1), new PointF(0, K), Color.FromArgb(lit ? 90 : 34, accent), Color.FromArgb(0, accent));
            g.FillRectangle(wash, 0, 0, K, K);
            g.ResetClip();
        }
        using (var path = Rounded(new RectangleF(2, 2, K - 4, K - 4), 18))
        using (var border = new Pen(lit ? accent : Mix(accent, Color.FromArgb(16, 16, 20), .45f), 4f)) g.DrawPath(border, path);

        string text = setup == null ? "Choose setup" : showName ? setup.Name : "";
        var room = new RectangleF(14, 15, K - 28, text.Length > 0 ? 82 : K - 30);
        if (screens.Count > 0)
        {
            var all = screens.Select(s => s.Bounds).Aggregate(RectangleF.Union);
            float scale = Math.Min(room.Width / all.Width, room.Height / all.Height);
            float ox = room.X + (room.Width - all.Width * scale) / 2, oy = room.Y + (room.Height - all.Height * scale) / 2;
            foreach (var s in screens)
            {
                var r = new RectangleF(ox + (s.Bounds.X - all.X) * scale + 1, oy + (s.Bounds.Y - all.Y) * scale + 1, s.Bounds.Width * scale - 2, s.Bounds.Height * scale - 2);
                using var frame = Rounded(r, 3);
                using (var back = new SolidBrush(Color.FromArgb(38, 40, 48))) g.FillPath(back, frame);
                if (setup != null)
                {
                    var state = g.Save();
                    g.SetClip(frame, CombineMode.Intersect);
                    // From the back to the front, each with a dark edge so windows on top of each other stay apart.
                    foreach (var w in Enumerable.Reverse(setup.Windows).Where(w => w.On && w.Place.State != "min" && On(w.Place, s, screens)))
                    {
                        var p = w.Place;
                        float sx = r.Width / Math.Max(1, p.MonitorW), sy = r.Height / Math.Max(1, p.MonitorH);
                        var box = p.State == "max" ? r : new RectangleF(r.X + p.X * sx, r.Y + p.Y * sy, p.W * sx, p.H * sy);
                        using var fill = new SolidBrush(Mix(accent, Color.White, .12f + .1f * (Math.Abs(w.Name.Sum(c => c)) % 4)));
                        using var edge = new Pen(Color.FromArgb(38, 40, 48), 1.5f);
                        g.FillRectangle(fill, box);
                        g.DrawRectangle(edge, box.X, box.Y, box.Width, box.Height);
                    }
                    g.Restore(state);
                }
                using var line = new Pen(Color.FromArgb(lit ? 235 : 150, Color.White), 2f);
                g.DrawPath(line, frame);
            }
        }
        if (step >= 0)
        {
            for (int i = 0; i < 3; i++)
            {
                using var dot = new SolidBrush(i == step % 3 ? Color.White : Color.FromArgb(70, Color.White));
                g.FillEllipse(dot, K / 2f - 24 + i * 20, 111, 8, 8);
            }
        }
        else if (text.Length > 0) Text(g, text, new RectangleF(8, 101, K - 16, 32), Color.FromArgb(lit ? 255 : 200, Color.White));
        return bmp;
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

    private static Color Mix(Color a, Color b, float part) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * part), (int)(a.G + (b.G - a.G) * part), (int)(a.B + (b.B - a.B) * part));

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
    private static void Logo(Graphics g, float s, Color c)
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
        Save("category", 28, (g, s) => Logo(g, s, Color.White));
        Save("plugin", 256, (g, s) =>
        {
            using var tile = Rounded(new RectangleF(0, 0, s, s), s * .2f);
            using var fill = new LinearGradientBrush(new PointF(0, -1), new PointF(0, s), Color.FromArgb(40, 62, 110), Color.FromArgb(16, 16, 20));
            g.FillPath(fill, tile);
            g.TranslateTransform(s * .16f, s * .16f);
            Logo(g, s * .68f, Color.White);
        });
        Save("key", 72, (g, s) => { using var b = Draw(null, new(), false, false, -1); g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(b, 0, 0, s, s); g.TranslateTransform(s * .2f, s * .14f); Logo(g, s * .6f, Color.White); });
    }
}
