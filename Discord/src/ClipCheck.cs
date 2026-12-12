using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace DiscordControl;

/// <summary>
/// "DiscordControl.exe --clipcheck out.png": draws one and two calls in every tile style and size, once with a red and once
/// with a green server picture, and counts the pixels outside the middle of the ring (or the tile's edge) that change with the
/// picture: those are the picture showing past the ring. For checking without a Stream Deck.
/// </summary>
internal static partial class Program
{
    private static int ClipCheck(string path)
    {
        ProfilesRoot = @"\\localhost\c$\Users\stann\AppData\Roaming\Elgato\StreamDeck\ProfilesV3";
        Bitmap Solid(Color color) { var b = new Bitmap(64, 64); using (var g = Graphics.FromImage(b)) g.Clear(color); return b; }
        using var red = Solid(Color.Red);
        using var green = Solid(Color.Lime);
        var people = new List<DiscordMember> { new("p0", "Jer", null, 100, false, false, false) };
        int total = 0;
        var shots = new List<Bitmap>();
        foreach (var size in new[] { "full", "panel" })
            foreach (var ring in new[] { "app", "off" })
                foreach (var style in new[] { "details", "logo", "backdrop" })
                    foreach (var (count, at) in new[] { (1, 0), (2, 0), (2, 1) })
                    {
                        Bitmap Render(Image pic)
                        {
                            var c = new Ctx { Id = "x", Action = "x", Encoder = true, Settings = new System.Text.Json.Nodes.JsonObject { ["lobbyStyle"] = style, ["size"] = size, ["sizeAt"] = "9999999999999", ["ring"] = ring } };
                            var rows = Enumerable.Range(0, count).Select(i => new ListRow("Het Grote Wiet Schuurtje", null, people, Picture: pic)).ToList();
                            rows = rows.Select(r => r with { Logo = box => RoundLogo(_g!, pic, box) }).ToList();
                            using var dial = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
                            using (var g = Graphics.FromImage(dial))
                            {
                                _g = g;
                                g.SmoothingMode = SmoothingMode.AntiAlias;
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                                g.Clear(Color.Transparent);
                                CallList(g, c, rows, at, null, "", tiles: true);
                            }
                            var url = Png(c, dial);
                            return new Bitmap(new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])));
                        }
                        var probe = new Ctx { Id = "x", Action = "x", Settings = new System.Text.Json.Nodes.JsonObject { ["size"] = size, ["sizeAt"] = "9999999999999", ["ring"] = ring } };
                        var rects = count == 1 ? new[] { RingRect(probe) } : TileRects(probe, 2);
                        float inset = ring == "off" ? -0.5f : 0.8f, radius = TileRadius(probe);
                        var a = Render(red);
                        using var b = Render(green);
                        int bad = 0;
                        for (int py = 0; py < 100; py++)
                            for (int px = 0; px < 200; px++)
                            {
                                var pt = new PointF(px + 0.5f, py + 0.5f);
                                bool inside = rects.Any(r =>
                                {
                                    using var p = RoundRect(r.X + inset, r.Y + inset, r.Width - 2 * inset, r.Height - 2 * inset, radius - inset);
                                    return p.IsVisible(pt);
                                });
                                if (inside) continue;
                                Color ca = a.GetPixel(px, py), cb = b.GetPixel(px, py);
                                if (Math.Abs(ca.R - cb.R) + Math.Abs(ca.G - cb.G) + Math.Abs(ca.B - cb.B) + Math.Abs(ca.A - cb.A) > 12)
                                {
                                    bad++;
                                    a.SetPixel(px, py, Color.Yellow);
                                }
                            }
                        Console.WriteLine($"{size,-6} ring={ring,-4} {style,-9} calls={count} at={at}: {bad} picture pixels outside the edge");
                        total += bad;
                        shots.Add(a);
                    }
        const int k = 3, cols = 6;
        using var sheet = new Bitmap(cols * (200 * k + 10), (shots.Count + cols - 1) / cols * (100 * k + 10));
        using (var sg = Graphics.FromImage(sheet))
        {
            sg.Clear(Color.FromArgb(0x30, 0x30, 0x30));
            sg.InterpolationMode = InterpolationMode.NearestNeighbor;
            sg.PixelOffsetMode = PixelOffsetMode.Half;
            for (int i = 0; i < shots.Count; i++) sg.DrawImage(shots[i], i % cols * (200 * k + 10), i / cols * (100 * k + 10), 200 * k, 100 * k);
        }
        sheet.Save(path, ImageFormat.Png);
        foreach (var s in shots) s.Dispose();
        Console.WriteLine($"TOTAL {total}");
        return total == 0 ? 0 : 2;
    }

    /// <summary>"--tilesample out.png a.png b.png [full]": two calls in the Logo backdrop look with these two pictures, as the dial sends it.</summary>
    private static int TileSample(string path, string a, string b, bool full)
    {
        ProfilesRoot = @"\\localhost\c$\Users\stann\AppData\Roaming\Elgato\StreamDeck\ProfilesV3";
        var pics = new[] { new Bitmap(new MemoryStream(File.ReadAllBytes(a))), new Bitmap(new MemoryStream(File.ReadAllBytes(b))) };
        var people = new List<DiscordMember> { new("p0", "Jer", null, 100, false, false, false) };
        var c = new Ctx { Id = "x", Action = "x", Encoder = true, Settings = new System.Text.Json.Nodes.JsonObject { ["lobbyStyle"] = "backdrop", ["size"] = full ? "full" : "panel", ["sizeAt"] = "9999999999999" } };
        using var dial = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dial))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            var rows = new List<ListRow> { new("Het Grote Wiet Schuurtje", null, people, Picture: pics[0]), new("Algemeen", null, null, Picture: pics[1]) };
            CallList(g, c, rows, 0, null, "", tiles: true);
        }
        var url = Png(c, dial);
        File.WriteAllBytes(path, Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        return 0;
    }

    [ThreadStatic] private static Graphics? _g;
}
