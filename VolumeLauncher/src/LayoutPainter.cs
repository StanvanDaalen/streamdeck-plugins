using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Draws a dial the way Stream Deck would from a layout file and the items a plugin sends with setFeedback, for the
/// previews in the Look window. It knows the items the layouts here use: pixmap, text and the rounded bar.
/// </summary>
internal static class LayoutPainter
{
    private static readonly Dictionary<string, JsonArray> Layouts = new();

    /// <summary>A 200x100 picture (drawn at twice that size) of <paramref name="layout"/> with <paramref name="items"/> on it.</summary>
    public static Bitmap Paint(string pluginDir, string layout, IReadOnlyDictionary<string, JsonNode?> items)
    {
        const int s = 2;
        var bmp = new Bitmap(200 * s, 100 * s, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(s, s);
        foreach (var item in Items(pluginDir, layout).OrderBy(i => Num(i?["zOrder"]) ?? 0))
        {
            var key = (string?)item["key"];
            if (key == null) continue;
            var it = (JsonObject)item.DeepClone();
            // A plain value sets "value"; an object sets the properties it names.
            if (items.TryGetValue(key, out var sent) && sent != null)
            {
                if (sent is JsonObject o) foreach (var (k, v) in o) it[k] = v?.DeepClone();
                else it["value"] = sent.DeepClone();
            }
            float opacity = (float)(Num(it["opacity"]) ?? 1);
            if (opacity <= 0) continue;
            var r = it["rect"] is JsonArray ra && ra.Count == 4
                ? new RectangleF((float)(Num(ra[0]) ?? 0), (float)(Num(ra[1]) ?? 0), (float)(Num(ra[2]) ?? 200), (float)(Num(ra[3]) ?? 100))
                : new RectangleF(0, 0, 200, 100);
            try
            {
                switch ((string?)it["type"])
                {
                    case "pixmap": Pixmap(g, pluginDir, (string?)it["value"], r, opacity); break;
                    case "text": Text(g, it, r, opacity); break;
                    case "bar": Bar(g, it, r, opacity); break;
                }
            }
            catch (Exception e) { PanelArt.Log($"look preview {key}: {e.Message}"); }
        }
        return bmp;
    }

    private static JsonArray Items(string pluginDir, string layout)
    {
        lock (Layouts)
        {
            if (Layouts.TryGetValue(layout, out var hit)) return hit;
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(pluginDir, layout)))?["items"] as JsonArray ?? new JsonArray();
            return Layouts[layout] = json;
        }
    }

    private static void Pixmap(Graphics g, string pluginDir, string? value, RectangleF r, float opacity)
    {
        if (string.IsNullOrEmpty(value)) return;
        using var img = Load(pluginDir, value, (int)(r.Width * 2), (int)(r.Height * 2));
        if (img == null) return;
        // Stream Deck fits the picture into the item, keeping its proportions.
        float scale = Math.Min(r.Width / img.Width, r.Height / img.Height);
        float w = img.Width * scale, h = img.Height * scale;
        var dest = new RectangleF(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
        g.DrawImage(img, new[] { dest.Location, new PointF(dest.Right, dest.Top), new PointF(dest.Left, dest.Bottom) },
            new RectangleF(0, 0, img.Width, img.Height), GraphicsUnit.Pixel, attrs);
    }

    private static Bitmap? Load(string pluginDir, string value, int w, int h)
    {
        if (value.StartsWith("data:", StringComparison.Ordinal))
        {
            int comma = value.IndexOf(',');
            if (comma < 0) return null;
            var head = value[..comma];
            var body = value[(comma + 1)..];
            if (head.Contains("svg", StringComparison.OrdinalIgnoreCase))
            {
                var text = head.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                    ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(body)) : Uri.UnescapeDataString(body);
                return Svg.SvgDocument.FromSvg<Svg.SvgDocument>(text).Draw(w, h);
            }
            using var ms = new MemoryStream(Convert.FromBase64String(body));
            using var b = new Bitmap(ms);
            return new Bitmap(b);
        }
        var path = Path.IsPathRooted(value) ? value : Path.Combine(pluginDir, value);
        if (!File.Exists(path)) return null;
        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return Svg.SvgDocument.Open<Svg.SvgDocument>(path).Draw(w, h);
        using (var b = new Bitmap(path)) return new Bitmap(b);
    }

    private static void Text(Graphics g, JsonObject it, RectangleF r, float opacity)
    {
        var value = it["value"]?.ToString();
        if (string.IsNullOrEmpty(value)) return;
        float size = (float)(Num(it["font"]?["size"]) ?? 16);
        int weight = (int)(Num(it["font"]?["weight"]) ?? 400);
        var color = Color((string?)it["color"], System.Drawing.Color.White, opacity);
        using var font = new Font(weight >= 600 ? "Segoe UI Semibold" : "Segoe UI", size * 0.75f, weight >= 700 ? FontStyle.Bold : FontStyle.Regular);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(StringFormatFlags.NoWrap)
        {
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            Alignment = (string?)it["alignment"] switch { "right" => StringAlignment.Far, "center" => StringAlignment.Center, _ => StringAlignment.Near },
        };
        g.DrawString(value, font, brush, r, format);
    }

    private static void Bar(Graphics g, JsonObject it, RectangleF r, float opacity)
    {
        float h = (float)(Num(it["bar_h"]) ?? r.Height);
        // Stream Deck draws the rounded bar (subtype 4, "groove") half as thick as bar_h, in the middle of its item:
        // measured on the touch strip, an 8 px bar_h shows as about 4 px with room above and below.
        if ((Num(it["subtype"]) ?? 0) == 4) h /= 2;
        var track = new RectangleF(r.X, r.Y + (r.Height - h) / 2, r.Width, h);
        double min = Num(it["range"]?["min"]) ?? 0, max = Num(it["range"]?["max"]) ?? 100;
        double value = Num(it["value"]) ?? 0;
        float part = max > min ? (float)Math.Clamp((value - min) / (max - min), 0, 1) : 0;
        using (var bg = new SolidBrush(Color((string?)it["bar_bg_c"], System.Drawing.Color.FromArgb(0x44, 0x44, 0x44), opacity)))
        using (var path = PanelArt.Rounded(track, h / 2)) g.FillPath(bg, path);
        if (part <= 0) return;
        var fill = new RectangleF(track.X, track.Y, Math.Max(h, track.Width * part), h);
        using var fg = new SolidBrush(Color((string?)it["bar_fill_c"], System.Drawing.Color.White, opacity));
        using var fp = PanelArt.Rounded(fill, h / 2);
        g.FillPath(fg, fp);
    }

    /// <summary>A number from the layout or the payload, whether it was written as an int or a double.</summary>
    private static double? Num(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
            && double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;

    private static Color Color(string? html, Color fallback, float opacity)
    {
        var c = fallback;
        if (!string.IsNullOrEmpty(html)) try { c = ColorTranslator.FromHtml(html); } catch { }
        return System.Drawing.Color.FromArgb((int)(c.A * opacity), c);
    }
}
