using System.Drawing;
using System.Drawing.Drawing2D;

namespace DiscordControl;

/// <summary>
/// The list of calls (or servers) while you are in no call, inside the same margins as the other plugins' dials
/// (12 pixels from the top and sides, down to 91 where their bar ends). No header: the chosen row gets the room.
/// A call with people in it gets a tall band with the server's logo, the call's name and below it their pictures with
/// their names (or, when the names don't fit, as many pictures as fit and how many are in it). An empty call gets a
/// narrow band, and the room left shows more rows above and below.
/// </summary>
internal static partial class Program
{
    private sealed record ListRow(string Name, Action<RectangleF>? Logo, List<DiscordMember>? People, string? Note = null, string? Server = null, Image? Picture = null);

    private const float ListTop = 12, ListBottom = 91, ListLeft = 12, ListRight = 184, BarX = 186;

    private static readonly Color Far = Color.FromArgb(0x58, 0x58, 0x58), EmptyName = Color.FromArgb(0xB4, 0xB4, 0xB4);

    /// <summary>Draws the list and remembers where the chosen band is, for taps above and below it.</summary>
    private static void CallList(Graphics g, Ctx c, List<ListRow> rows, int at, string? overlay, string empty, bool tiles = false)
    {
        if (overlay != null || rows.Count == 0)
        {
            using var b = new SolidBrush(overlay != null ? Light : Dim);
            using var f = new Font("Segoe UI", overlay != null ? 14 : 12, overlay != null ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            g.DrawString(overlay ?? empty, f, b, new RectangleF(ListLeft, ListTop, ListRight - ListLeft, ListBottom - ListTop), fmt);
            c.BandTop = 0; c.BandBottom = 100;
            return;
        }
        at = Math.Clamp(at, 0, rows.Count - 1);
        var row = rows[at];
        bool tall = row.People is { Count: > 0 };
        if (tiles && rows.Count <= 2)
        {
            switch (LobbyStyle(c))
            {
                case "logo": TilesLogo(g, c, rows, at); break;
                case "backdrop": TilesBackdrop(g, c, rows, at); break;
                default: Tiles(g, c, rows, at); break;
            }
            return;
        }
        // A short list that fits on the screen as a whole: drawn as one block in the middle, the band moving through it.
        float total = (tall ? 44 : 23) + (rows.Count - 1) * 16;
        if (total <= ListBottom - ListTop)
        {
            float y = ListTop + (ListBottom - ListTop - total) / 2;
            for (int i = 0; i < rows.Count; i++)
            {
                if (i == at) { Band(g, c, row, y, y + (tall ? 44 : 23), tall); y += (tall ? 44 : 23) + 2; }
                else { SideRow(g, new RectangleF(ListLeft + 6, y, ListRight - ListLeft - 12, 14), rows[i], true); y += 16; }
            }
            return;
        }
        float bandTop, bandBottom;
        if (tall)
        {
            // One row above (12-26), the band (29-73), one row below (76-90).
            bandTop = 29; bandBottom = 73;
            if (at > 0) SideRow(g, new RectangleF(ListLeft + 6, 12, ListRight - ListLeft - 12, 14), rows[at - 1], true);
            if (at < rows.Count - 1) SideRow(g, new RectangleF(ListLeft + 6, 76, ListRight - ListLeft - 12, 14), rows[at + 1], true);
        }
        else
        {
            // Two rows above (12-25, 25-38), a narrow band (40-63), two rows below (65-78, 78-91).
            bandTop = 40; bandBottom = 63;
            float w = ListRight - ListLeft - 12;
            if (at > 1) SideRow(g, new RectangleF(ListLeft + 6, 12, w, 13), rows[at - 2], false);
            if (at > 0) SideRow(g, new RectangleF(ListLeft + 6, 25, w, 13), rows[at - 1], true);
            if (at < rows.Count - 1) SideRow(g, new RectangleF(ListLeft + 6, 65, w, 13), rows[at + 1], true);
            if (at < rows.Count - 2) SideRow(g, new RectangleF(ListLeft + 6, 78, w, 13), rows[at + 2], false);
        }
        Band(g, c, row, bandTop, bandBottom, tall);

        if (rows.Count > 1)
        {
            using var track = new SolidBrush(Color.FromArgb(40, 255, 255, 255));
            g.FillRectangle(track, BarX, ListTop, 2, ListBottom - ListTop);
            float h = Math.Max(6, (ListBottom - ListTop) / rows.Count), y = ListTop + (ListBottom - ListTop - h) * at / (rows.Count - 1);
            g.FillRectangle(Brushes.White, BarX, y, 2, h);
        }
    }

    /// <summary>The chosen row: a band with the server's logo and the call's name, and below it who is in the call.</summary>
    private static void Band(Graphics g, Ctx c, ListRow row, float bandTop, float bandBottom, bool tall)
    {
        c.BandTop = bandTop; c.BandBottom = bandBottom; c.TileSplit = false;
        using (var band = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
        using (var path = RoundRect(ListLeft, bandTop, ListRight - ListLeft, bandBottom - bandTop, 9)) g.FillPath(band, path);

        // The name line: the server's logo, then the call's name (smaller for long names, then cut off with "…").
        float logo = tall ? 16 : 14, x = ListLeft + 6, nameTop = tall ? bandTop + 3 : bandTop + (bandBottom - bandTop - 20) / 2;
        if (row.Logo != null) { row.Logo(new RectangleF(x, nameTop + (20 - logo) / 2, logo, logo)); x += logo + 6; }
        float right = ListRight - 6;
        if (row.Note != null)
        {
            using var nf = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
            float nw = g.MeasureString(row.Note, nf).Width;
            using var nb = new SolidBrush(Color.FromArgb(0x23, 0xA5, 0x5A));
            g.DrawString(row.Note, nf, nb, right - nw, nameTop + 3);
            right -= nw + 4;
        }
        FitName(g, row.Name, new RectangleF(x, nameTop, right - x, 20), tall ? Color.White : EmptyName);
        if (tall) PeopleLine(g, row.People!, new RectangleF(ListLeft + 6, bandTop + 26, ListRight - ListLeft - 12, 14));
    }

    /// <summary>
    /// One or two calls: each a tile you tap to join (or turn to and click). One call fills the screen; two sit side by side.
    /// A tile has the server's logo, the call's name and who is in it, followed by an empty dashed seat with a plus: your place,
    /// because you are not in the call yet.
    /// </summary>
    private static void Tiles(Graphics g, Ctx c, List<ListRow> rows, int at)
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
            using (var fill = new SolidBrush(Color.FromArgb(chosen ? 30 : 12, 255, 255, 255)))
            using (var path = RoundRect(x, y, w, h, radius)) g.FillPath(fill, path);
            if (chosen && !one && RingColor(c) == null)
                using (var edge = new Pen(Color.FromArgb(110, 255, 255, 255), 1))
                using (var path = RoundRect(x + 0.5f, y + 0.5f, w - 1, h - 1, radius)) g.DrawPath(edge, path);

            float logo = one ? 20 : 16, pad = one ? 8 : 7, seatSize = one ? 22 : 14, rowY = y + h - (one ? 30 : 21);
            row.Logo?.Invoke(new RectangleF(x + pad, y + pad, logo, logo));
            var nameColor = chosen ? (people.Count > 0 ? Color.White : EmptyName) : Dim;
            // The name gets the whole width beside and below the logo: how many are in the call sits at the bottom right instead.
            float nameX = x + pad + logo + (one ? 7 : 5), nameRight = x + w - (one ? pad : 5);
            if (one)
            {
                // One call: the name on one line (smaller when long), or over two lines in place of the server's name.
                int lines = WrapName(g, row.Name, nameX, nameX, nameRight, y + pad - 1, new[] { 15f, 14, 13, 12 }, 1, nameColor, 20, false);
                if (lines == 0) WrapName(g, row.Name, nameX, nameX, nameRight, y + pad - 2, new[] { 14f, 13, 12 }, 2, nameColor, 17, true);
                else if (row.Server is { Length: > 0 } server)
                {
                    using var sf = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
                    using var sb = new SolidBrush(Dim);
                    using var sfmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                    g.DrawString(server, sf, sb, new RectangleF(nameX, y + pad + 20, nameRight - nameX, 16), sfmt);
                }
            }
            else
                // Two calls: up to three lines, the first beside the logo (smaller before anything is cut off).
                WrapName(g, row.Name, nameX, x + pad, nameRight, y + pad, new[] { 12.5f, 12, 11 }, 3, nameColor, 15.5f, true);
            float countWidth = 0;
            // Two calls: how many are in each at the bottom right. One call shows its pictures and "+N" instead.
            if (people.Count > 0 && !one)
            {
                using var cf = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
                var t = people.Count.ToString();
                float tw = g.MeasureString(t, cf).Width;
                countWidth = tw + 7;
                float cy = rowY + seatSize / 2;
                using var cb = new SolidBrush(chosen ? Color.FromArgb(0xB0, 0xB0, 0xB0) : Faint);
                g.DrawString(t, cf, cb, x + w - (one ? pad : 5) - tw + 2, cy - 8);
                using var dot = new SolidBrush(Color.FromArgb(0x23, 0xA5, 0x5A));
                g.FillEllipse(dot, x + w - (one ? pad : 5) - tw - 5, cy - 2.5f, 5, 5);
            }
            Seats(g, people, new RectangleF(x + pad, rowY, w - pad * 2 - countWidth, seatSize), chosen, one);
        }
    }

    /// <summary>
    /// Writes a name over up to <paramref name="maxLines"/> lines, the first starting at <paramref name="firstX"/> and the
    /// others at <paramref name="restX"/>, word by word, at the largest of the sizes where all of it fits. Returns the lines used,
    /// or 0 when it fits at none of them: then, with <paramref name="cut"/>, it is written at the smallest size and cut off with "…".
    /// </summary>
    private static int WrapName(Graphics g, string name, float firstX, float restX, float right, float top, float[] sizes, int maxLines, Color color, float lineHeight, bool cut)
    {
        var typo = StringFormat.GenericTypographic;
        List<string>? lines = null;
        float size = sizes[^1];
        // First a size where no word has to be broken, then one where a long word may be.
        foreach (var wholeWords in new[] { true, false })
        {
            foreach (var candidate in sizes)
            {
                using var probe = new Font("Segoe UI Semibold", candidate, FontStyle.Regular, GraphicsUnit.Pixel);
                lines = Wrap(g, name, probe, right - firstX, right - restX, typo, out bool broken);
                if (lines.Count <= maxLines && !(wholeWords && broken)) { size = candidate; break; }
                lines = null;
            }
            if (lines != null) break;
        }
        using var f = new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel);
        if (lines == null)
        {
            if (!cut) return 0;
            lines = Wrap(g, name, f, right - firstX, right - restX, typo, out _).Take(maxLines).ToList();
            // The last line ends in "…".
            var last = lines[^1] + "…";
            float room = right - (lines.Count == 1 ? firstX : restX);
            while (last.Length > 1 && g.MeasureString(last, f, PointF.Empty, typo).Width > room) last = last[..^2].TrimEnd() + "…";
            lines[^1] = last;
        }
        using var b = new SolidBrush(color);
        var hint = g.TextRenderingHint;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        for (int i = 0; i < lines.Count; i++)
            g.DrawString(lines[i], f, b, i == 0 ? firstX : restX, top + i * lineHeight + (lineHeight - size * 1.33f) / 2 + 1, typo);
        g.TextRenderingHint = hint;
        return lines.Count;
    }

    /// <summary>Word wrap with a shorter first line; a word too long for a line is broken where it must.</summary>
    private static List<string> Wrap(Graphics g, string text, Font f, float firstWidth, float width, StringFormat typo, out bool broken)
    {
        broken = false;
        var lines = new List<string>();
        var line = "";
        float Room() => lines.Count == 0 ? firstWidth : width;
        bool Fits(string s) => g.MeasureString(s, f, PointF.Empty, typo).Width <= Room();
        // Words, and the parts of a word after a hyphen ("onboard-" "radio"), which join without a space.
        foreach (System.Text.RegularExpressions.Match token in System.Text.RegularExpressions.Regex.Matches(text, @"\s*[^\s-]*-+|\s*[^\s-]+"))
        {
            bool space = token.Value.Length > 0 && char.IsWhiteSpace(token.Value[0]);
            var word = token.Value.Trim();
            if (word.Length == 0) continue;
            var tryLine = line.Length == 0 ? word : line + (space ? " " : "") + word;
            if (Fits(tryLine)) { line = tryLine; continue; }
            if (line.Length > 0) { lines.Add(line); line = ""; }
            var rest = word;
            while (!Fits(rest) && rest.Length > 1)
            {
                int n = rest.Length - 1;
                while (n > 1 && !Fits(rest[..n])) n--;
                lines.Add(rest[..n]);
                broken = true;
                rest = rest[n..];
            }
            line = rest;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    /// <summary>The pictures of who is in the call (as many as fit, on one call with "+N" for the rest) and after them your empty seat.</summary>
    private static void Seats(Graphics g, List<DiscordMember> people, RectangleF r, bool chosen, bool one)
    {
        float s = r.Height, step = one ? s * 0.78f : s * 0.68f, x = r.X;
        // As many pictures as fit before your seat. On two calls the number on the right says how many are in each;
        // on one call "+N" after the pictures counts the rest.
        using var sf = new Font("Segoe UI", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        float room = r.Width - s - 4;
        int shown = people.Count;
        float Width(int n) => (n == 0 ? 0 : s + (n - 1) * step + 4) + (one && n < people.Count ? g.MeasureString($"+{people.Count - n}", sf).Width + 2 : 0);
        while (shown > 0 && Width(shown) > room) shown--;
        for (int k = 0; k < shown; k++)
        {
            var m = people[k];
            using (var edge = new SolidBrush(Color.FromArgb(0x26, 0x26, 0x26))) g.FillEllipse(edge, x - 1.2f, r.Y - 1.2f, s + 2.4f, s + 2.4f);
            DrawAvatar(g, m.Id, m.Avatar, m.Name, Rectangle.Round(new RectangleF(x, r.Y, s, s)));
            x += step;
        }
        if (shown > 0) x += s - step + 4;
        if (one && shown < people.Count)
        {
            var more = $"+{people.Count - shown}";
            using var mb = new SolidBrush(Color.FromArgb(0xB0, 0xB0, 0xB0));
            g.DrawString(more, sf, mb, x - 2, r.Y + (s - 16) / 2);
            x += g.MeasureString(more, sf).Width + 2;
        }
        // Your seat: a dashed ring with a plus, brighter on the chosen call.
        var seat = chosen ? Color.FromArgb(0xC8, 0xC8, 0xC8) : Color.FromArgb(0x70, 0x70, 0x70);
        using (var dash = new Pen(seat, one ? 1.6f : 1.3f) { DashPattern = new[] { 2.5f, 2f } })
            g.DrawEllipse(dash, x + 0.8f, r.Y + 0.8f, s - 1.6f, s - 1.6f);
        using (var plus = new Pen(seat, one ? 2f : 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float q = s * 0.32f;
            g.DrawLine(plus, x + s / 2, r.Y + q, x + s / 2, r.Y + s - q);
            g.DrawLine(plus, x + q, r.Y + s / 2, x + s - q, r.Y + s / 2);
        }
    }

    /// <summary>The name at 15 pixels, or smaller (down to 12) when it is long; past that it is cut off with "…".</summary>
    private static void FitName(Graphics g, string name, RectangleF r, Color color)
    {
        using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        float size = 15;
        for (; size > 12; size -= 1)
        {
            using var probe = new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel);
            if (g.MeasureString(name, probe, new SizeF(10000, 100), fmt).Width <= r.Width) break;
        }
        using var f = new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var b = new SolidBrush(color);
        g.DrawString(name, f, b, new RectangleF(r.X, r.Y + (20 - size * 1.33f) / 2, r.Width, size * 1.4f), fmt);
    }

    /// <summary>A row above or below the band: a small logo and the name, dimmer the further away.</summary>
    private static void SideRow(Graphics g, RectangleF r, ListRow row, bool near)
    {
        float s = near ? 10 : 9, x = r.X;
        if (row.Logo != null) { row.Logo(new RectangleF(x, r.Y + (r.Height - s) / 2, s, s)); x += s + 6; }
        using var f = new Font("Segoe UI Semibold", near ? 11 : 10, FontStyle.Regular, GraphicsUnit.Pixel);
        using var b = new SolidBrush(near ? (row.People is { Count: > 0 } ? Dim : Faint) : Far);
        using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        float right = r.Right;
        if (row.People is { Count: > 0 } people)
        {
            using var cf = new Font("Segoe UI", near ? 10 : 9, FontStyle.Regular, GraphicsUnit.Pixel);
            var t = people.Count.ToString();
            float tw = g.MeasureString(t, cf).Width;
            g.DrawString(t, cf, b, right - tw, r.Y + (r.Height - 13) / 2);
            using var dot = new SolidBrush(near ? Color.FromArgb(0x23, 0xA5, 0x5A) : Color.FromArgb(0x2E, 0x6B, 0x45));
            g.FillEllipse(dot, right - tw - 5, r.Y + r.Height / 2 - 2, 4, 4);
            right -= tw + 9;
        }
        g.DrawString(row.Name, f, b, new RectangleF(x, r.Y, right - x, r.Height), fmt);
    }

    /// <summary>Who is in the call: their pictures with their names, or when the names don't fit, as many pictures as fit and how many.</summary>
    private static void PeopleLine(Graphics g, List<DiscordMember> people, RectangleF r)
    {
        const float s = 14, step = 10;
        using var f = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
        using var b = new SolidBrush(Color.FromArgb(0xB0, 0xB0, 0xB0));
        string names = string.Join(", ", people.Select(p => p.Name));
        float Pictures(int n) => n == 0 ? 0 : s + (n - 1) * step;
        string text;
        int shown;
        if (people.Count <= 4 && Pictures(people.Count) + 6 + g.MeasureString(names, f).Width <= r.Width) { shown = people.Count; text = names; }
        else
        {
            text = $"{people.Count} in call";
            float tw = g.MeasureString(text, f).Width;
            shown = Math.Min(people.Count, 6);
            while (shown > 1 && Pictures(shown) + 6 + tw > r.Width) shown--;
        }
        float x = r.X;
        for (int k = 0; k < shown; k++)
        {
            var m = people[k];
            using (var edge = new SolidBrush(Color.FromArgb(0x26, 0x26, 0x26))) g.FillEllipse(edge, x - 1.2f, r.Y - 1.2f, s + 2.4f, s + 2.4f);
            DrawAvatar(g, m.Id, m.Avatar, m.Name, Rectangle.Round(new RectangleF(x, r.Y, s, s)));
            x += step;
        }
        x += s - step + 6;
        using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, f, b, new RectangleF(x, r.Y - 1, r.Right - x, 16), fmt);
    }

    /// <summary>A tap above the band goes one up, below it one down; on the band it opens or joins.</summary>
    private static int TapTarget(Ctx c, int x, int y, int at) =>
        c.TileSplit ? (x < 100 ? 0 : 1) : y < c.BandTop ? at - 1 : y > c.BandBottom ? at + 1 : at;
}
