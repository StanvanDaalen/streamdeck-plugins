using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DiscordControl;

/// <summary>
/// How one or two calls look while you are in no call (Look → Not in a call): "details" (the server's logo small, the name
/// and who is in it), "logo" (the server's logo large with the name below) or "backdrop" (the logo fills the tile, the name over it).
/// </summary>
internal static partial class Program
{
    private static Image? LogoOf(string? guild) => ServerOf(guild) is { } s ? ServerLogos.Get(s.Id, s.Icon) : null;

    private static string LobbyStyle(Ctx c) => Str(c, "lobbyStyle", "details") is "logo" or "backdrop" ? Str(c, "lobbyStyle", "details") : "details";

    private static void TileFrame(Graphics g, float x, float y, float w, float h, bool chosen, bool one, int fillAlpha, float radius, bool whiteEdge = true)
    {
        using (var fill = new SolidBrush(Color.FromArgb(fillAlpha, 255, 255, 255)))
        using (var path = RoundRect(x, y, w, h, radius)) g.FillPath(fill, path);
        if (chosen && !one && whiteEdge)
            using (var edge = new Pen(Color.FromArgb(110, 255, 255, 255), 1))
            using (var path = RoundRect(x + 0.5f, y + 0.5f, w - 1, h - 1, radius)) g.DrawPath(edge, path);
    }

    /// <summary>A small round mark at a corner: how many are in the call (green dot and number) on a dark pill.</summary>
    private static void CountPill(Graphics g, float right, float top, int count, bool chosen, bool fromLeft = false)
    {
        using var f = new Font("Segoe UI Semibold", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        // The digits' real ink, so they sit exactly in the middle (a font's box has extra room above and below).
        using var digits = new GraphicsPath();
        digits.AddString(count.ToString(), f.FontFamily, (int)f.Style, f.Size, PointF.Empty, StringFormat.GenericTypographic);
        var ink = digits.GetBounds();
        const float h = 14, dot = 5, pad = 5, gap = 3;
        float w = MathF.Round(pad + dot + gap + ink.Width + pad);
        float left = MathF.Round(fromLeft ? right : right - w); // with fromLeft, "right" is the left edge
        top = MathF.Round(top);
        using (var bg = new SolidBrush(Color.FromArgb(205, 0x14, 0x14, 0x14)))
        using (var path = Pill(left, top, w, h)) g.FillPath(bg, path);
        using (var d = new SolidBrush(Color.FromArgb(0x23, 0xA5, 0x5A))) g.FillEllipse(d, left + pad, top + (h - dot) / 2, dot, dot);
        using (var m = new Matrix())
        {
            m.Translate(left + pad + dot + gap - ink.X, top + (h - ink.Height) / 2 - ink.Y);
            digits.Transform(m);
        }
        using var b = new SolidBrush(chosen ? Color.White : Color.FromArgb(0xB0, 0xB0, 0xB0));
        g.FillPath(b, digits);
    }

    /// <summary>Your empty seat on its own: a dashed ring with a plus (you are not in the call yet).</summary>
    private static void Seat(Graphics g, float x, float y, float s, bool chosen, bool onDark = false)
    {
        if (onDark) using (var bg = new SolidBrush(Color.FromArgb(170, 0x18, 0x18, 0x18))) g.FillEllipse(bg, x - 1, y - 1, s + 2, s + 2);
        var seat = chosen ? Color.FromArgb(0xD8, 0xD8, 0xD8) : Color.FromArgb(0x80, 0x80, 0x80);
        using (var dash = new Pen(seat, s > 18 ? 1.6f : 1.3f) { DashPattern = new[] { 2.5f, 2f } })
            g.DrawEllipse(dash, x + 0.8f, y + 0.8f, s - 1.6f, s - 1.6f);
        using var plus = new Pen(seat, s > 18 ? 2f : 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float q = s * 0.32f;
        g.DrawLine(plus, x + s / 2, y + q, x + s / 2, y + s - q);
        g.DrawLine(plus, x + q, y + s / 2, x + s - q, y + s / 2);
    }

    /// <summary>"Big logo": the server's logo large, how many are in the call on its corner, your seat beside it, and the call's name below.</summary>
    private static void TilesLogo(Graphics g, Ctx c, List<ListRow> rows, int at)
    {
        bool one = rows.Count == 1;
        var rects = TileRects(c, rows.Count);
        if (PanelSize(c) && rects.Length == 2) { PanelSeam(g, rects); c.DrewPanel = true; }
        float radius = TileRadius(c);
        c.BandTop = 0; c.BandBottom = 100; c.TileSplit = !one;
        c.Rings = one ? null : rects.Select((r, i) => (r, i == at)).ToList();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            bool chosen = one || i == at;
            var people = row.People ?? new List<DiscordMember>();
            float x = rects[i].X, y = rects[i].Y, w = rects[i].Width, h = rects[i].Height;
            TileFrame(g, x, y, w, h, chosen, one, chosen ? 30 : 12, radius, RingColor(c) == null);
            var nameColor = chosen ? (people.Count > 0 ? Color.White : EmptyName) : Dim;
            if (one)
            {
                // One call: the logo large on the left, the name and who is in it on the right.
                float s = 59, lx = x + 10, ly = y + (h - s) / 2;
                row.Logo?.Invoke(new RectangleF(lx, ly, s, s));
                if (people.Count > 0) CountPill(g, lx + s + 4, ly - 3, people.Count, chosen);
                float nx = lx + s + 10, right = x + w - 8;
                int lines = WrapName(g, row.Name, nx, nx, right, y + 9, new[] { 15f, 14, 13, 12 }, 2, nameColor, 17, true);
                var seats = new RectangleF(nx, y + h - 29, right - nx, 20);
                Seats(g, people, seats, chosen, true);
            }
            else
            {
                float s = 36, lx = x + (w - s) / 2, ly = y + 6;
                row.Logo?.Invoke(new RectangleF(lx, ly, s, s));
                if (people.Count > 0) CountPill(g, lx + s + 6, ly - 2, people.Count, chosen);
                Seat(g, lx + s - 9, ly + s - 9, 14, chosen, true);
                CenteredName(g, row.Name, x + 4, x + w - 4, ly + s + 3, nameColor);
            }
        }
    }

    /// <summary>"Logo backdrop": the logo fills the tile, darkened towards the bottom, with the call's name over it.</summary>
    private static void TilesBackdrop(Graphics g, Ctx c, List<ListRow> rows, int at)
    {
        bool one = rows.Count == 1;
        var rects = TileRects(c, rows.Count);
        if (PanelSize(c) && rects.Length == 2) { PanelSeam(g, rects); c.DrewPanel = true; }
        float radius = TileRadius(c);
        c.BandTop = 0; c.BandBottom = 100; c.TileSplit = !one;
        c.Rings = one ? null : rects.Select((r, i) => (r, i == at)).ToList();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            bool chosen = one || i == at;
            var people = row.People ?? new List<DiscordMember>();
            float x = rects[i].X, y = rects[i].Y, w = rects[i].Width, h = rects[i].Height;
            // Cut a hair inside the tile: with the color ring on, under its solid part (it starts 0.2 px outside the edge and
            // is 2 px wide), so its soft outer pixels never have the picture behind them; without it, half a pixel in, so the
            // hard cut-out has no pixels sticking out past the tile's edge.
            float cut = RingColor(c) != null ? 1.2f : 0.6f;
            using var clip = RoundRect(x + cut, y + cut, w - 2 * cut, h - 2 * cut, radius - cut + 0.5f);
            var state = g.Save();
            g.SetClip(clip);
            using (var bg = new SolidBrush(Color.FromArgb(0x2A, 0x2A, 0x2A))) g.FillRectangle(bg, x, y, w, h);
            if (one)
            {
                // One call: the logo round on the left, as Discord shows it (its square corners would clash with the tile's), on a
                // blur of its own colors that fades into the right, where the name and who is in it are.
                if (row.Picture != null) BlurFill(g, row.Picture, new RectangleF(x, y, h * 1.4f, h));
                using (var fade = new LinearGradientBrush(new RectangleF(x + h * 0.35f, y, h * 0.7f, h), Color.FromArgb(0, 0x18, 0x18, 0x18), Color.FromArgb(255, 0x18, 0x18, 0x18), 0f))
                    g.FillRectangle(fade, x + h * 0.35f + 0.5f, y, h * 0.7f, h);
                using (var rest = new SolidBrush(Color.FromArgb(0x18, 0x18, 0x18))) g.FillRectangle(rest, x + h * 1.05f - 1, y, w - h * 1.05f + 1, h);
                // The logo last, over the fade: drawn before it, its right half went dark, as if it did not fit.
                if (row.Picture != null) RoundLogo(g, row.Picture, new RectangleF(x + 4, y + 4, h - 8, h - 8));
                else row.Logo?.Invoke(new RectangleF(x + (h - 44) / 2, y + (h - 44) / 2, 44, 44));
            }
            else
            {
                // Two calls: the logo covers the tile, cut to its shape.
                var cover = new RectangleF(x + (w - Math.Max(w, h)) / 2, y + (h - Math.Max(w, h)) / 2, Math.Max(w, h), Math.Max(w, h));
                if (row.Picture != null)
                {
                    // The tile you are not on: its logo greyed and darker (a black veil over it looked muddy).
                    using var look = new ImageAttributes();
                    if (!chosen) look.SetColorMatrix(Dimmed(0.3f, 0.5f));
                    g.DrawImage(row.Picture, Rectangle.Round(cover), 0, 0, row.Picture.Width, row.Picture.Height, GraphicsUnit.Pixel, look);
                }
                else row.Logo?.Invoke(new RectangleF(x + (w - 36) / 2, y + 10, 36, 36)); // no logo (yet): its letter, small
                // A soft shade along the top for the seat and the count, and a darkening from the middle down for the name:
                // eased, so it starts unseen and is deepest only where the text is.
                // The darkening follows the name: it starts a little above its first line, however many lines it has.
                using var nf = new Font("Segoe UI Semibold", 12, FontStyle.Regular, GraphicsUnit.Pixel);
                int nameLines = Math.Clamp(Wrap(g, row.Name, nf, w - 12, w - 12, StringFormat.GenericTypographic, out _).Count, 1, 3);
                float nameTop = y + h - 5 - nameLines * 14;
                var area = new RectangleF(x, y - 1, w, h + 2);
                float At(float py) => Math.Clamp((py - area.Y) / area.Height, 0.001f, 0.999f);
                float top0 = Math.Max(At(nameTop - 22), 0.27f), top1 = At(nameTop - 6), top2 = At(nameTop + 8);
                top1 = Math.Max(top1, top0 + 0.02f); top2 = Math.Min(Math.Max(top2, top1 + 0.02f), 0.99f);
                using var fade = new LinearGradientBrush(area, Color.Black, Color.Black, 90f) { WrapMode = WrapMode.TileFlipXY };
                fade.InterpolationColors = new ColorBlend
                {
                    Colors = new[] { A(70), A(0), A(0), A(90), A(190), A(225) },
                    Positions = new[] { 0f, 0.26f, top0, top1, top2, 1f },
                };
                g.FillRectangle(fade, area);
                static Color A(int alpha) => Color.FromArgb(alpha, 0, 0, 0);
            }
            if (!chosen && (one || row.Picture == null)) using (var veil = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRectangle(veil, x, y, w, h);
            g.Restore(state);
            if (chosen && !one && RingColor(c) == null)
                using (var edge = new Pen(Color.FromArgb(170, 255, 255, 255), 1.2f))
                using (var path = RoundRect(x + 0.6f, y + 0.6f, w - 1.2f, h - 1.2f, radius)) g.DrawPath(edge, path);

            var nameColor = chosen ? Color.White : Color.FromArgb(0xC0, 0xC0, 0xC0);
            if (one)
            {
                float nx = x + h * 0.95f, right = x + w - 8;
                // How many are in the call sits in the top left corner, so the name has the whole width.
                if (people.Count > 0) CountPill(g, x + 6, y + 6, people.Count, chosen, fromLeft: true);
                if (WrapName(g, row.Name, nx, nx, right, y + 7, new[] { 15f, 14, 13, 12 }, 2, nameColor, 17, false) == 0)
                    WrapName(g, row.Name, nx, nx, right, y + 5, new[] { 12f }, 3, nameColor, 14, true);
                Seats(g, people, new RectangleF(nx, y + h - 28, right - nx, 19), chosen, true);
            }
            else
            {
                // The count mirrors your seat: same height, same distance from the corner.
                if (people.Count > 0) CountPill(g, x + w - 6, y + 6, people.Count, chosen);
                Seat(g, x + 6, y + 6, 14, chosen, true);
                // The name at the bottom, over up to two lines.
                using var f = new Font("Segoe UI Semibold", 12, FontStyle.Regular, GraphicsUnit.Pixel);
                var lines = Wrap(g, row.Name, f, w - 12, w - 12, StringFormat.GenericTypographic, out _);
                int n = Math.Min(lines.Count, 3);
                WrapName(g, row.Name, x + 6, x + 6, x + w - 6, y + h - 5 - n * 14, new[] { 12f, 11 }, 3, nameColor, 14, true);
            }
        }
    }

    /// <summary>Colors made greyer (saturation 0..1) and darker (brightness 0..1), for what is not chosen.</summary>
    private static ColorMatrix Dimmed(float saturation, float brightness)
    {
        const float r = 0.299f, gr = 0.587f, bl = 0.114f;
        float s = saturation, k = brightness, o = 1 - s;
        return new ColorMatrix(new[]
        {
            new[] { (o * r + s) * k, o * r * k, o * r * k, 0, 0 },
            new[] { o * gr * k, (o * gr + s) * k, o * gr * k, 0, 0 },
            new[] { o * bl * k, o * bl * k, (o * bl + s) * k, 0, 0 },
            new[] { 0f, 0, 0, 1, 0 },
            new[] { 0f, 0, 0, 0, 1 },
        });
    }

    /// <summary>A rectangle filled with a soft blur of an image's colors, a little darker.</summary>
    private static void BlurFill(Graphics g, Image logo, RectangleF r)
    {
        using var tiny = new Bitmap(6, 6);
        using (var t = Graphics.FromImage(tiny))
        {
            t.InterpolationMode = InterpolationMode.HighQualityBilinear;
            t.DrawImage(logo, new Rectangle(0, 0, 6, 6));
        }
        var mode = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        using (var attributes = new ImageAttributes())
        {
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(tiny, Rectangle.Round(new RectangleF(r.X - r.Width * 0.1f, r.Y - r.Height * 0.1f, r.Width * 1.2f, r.Height * 1.2f)), 0.5f, 0.5f, 5, 5, GraphicsUnit.Pixel, attributes);
        }
        g.InterpolationMode = mode;
        using var dark = new SolidBrush(Color.FromArgb(90, 0, 0, 0));
        g.FillRectangle(dark, r);
    }

    /// <summary>A name centered under a logo, over up to two lines (smaller when long, then cut off with "…").</summary>
    private static void CenteredName(Graphics g, string name, float left, float right, float top, Color color)
    {
        var typo = StringFormat.GenericTypographic;
        foreach (var size in new[] { 11.5f, 11, 10.5f })
        {
            using var f = new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel);
            var lines = Wrap(g, name, f, right - left, right - left, typo, out bool broken);
            if (lines.Count > 2 || broken && size > 10.5f) continue;
            if (lines.Count > 2) lines = lines.Take(2).ToList();
            using var b = new SolidBrush(color);
            var hint = g.TextRenderingHint;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            for (int i = 0; i < lines.Count; i++)
            {
                float lw = g.MeasureString(lines[i], f, PointF.Empty, typo).Width;
                g.DrawString(lines[i], f, b, left + (right - left - lw) / 2, top + i * 14, typo);
            }
            g.TextRenderingHint = hint;
            return;
        }
        // Too long even at the smallest size: two lines, the second cut off.
        using var small = new Font("Segoe UI Semibold", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        WrapName(g, name, left, left, right, top, new[] { 10.5f }, 2, color, 14, true);
    }
}
