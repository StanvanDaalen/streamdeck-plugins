using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace DiscordControl;

/// <summary>
/// "DiscordControl.exe --preview sheet.png" draws the call list in its typical situations, three times enlarged, with the
/// 12-pixel margins of the other plugins as thin red lines. For checking the look without a Stream Deck.
/// </summary>
internal static partial class Program
{
    private static int Preview(string path)
    {
        GameVolume.TouchStrip.ProfilesRoot = @"\\localhost\c$\Users\stann\AppData\Roaming\Elgato\StreamDeck\ProfilesV3";
        var people = new[] { "Jer", "Sam", "Mo", "Bo", "Lisa", "Tom", "Kai", "Noor", "Daan" }
            .Select((n, i) => new DiscordMember("p" + i, n, null, 100, false, false, false)).ToList();
        List<DiscordMember> Few(int n) => people.Take(n).ToList();
        var none = new List<DiscordMember>();
        var colors = new Dictionary<string, Color> { ["G"] = Color.FromArgb(0x58, 0x65, 0xF2), ["B"] = Color.FromArgb(0xC0, 0x39, 0x2B), ["M"] = Color.FromArgb(0x16, 0xA0, 0x85) };

        Image? Load(string file) { try { return new Bitmap(new MemoryStream(File.ReadAllBytes(file))); } catch { return null; } }
        var real = Load(@"\\localhost\c$\Users\stann\AppData\Roaming\StanDiscord\servers\976402244763283486_10e2135297713a3af108453de6da9b7f.png");
        var other = Load(@"\\localhost\c$\Users\stann\AppData\Roaming\StanDiscord\servers\1287714877896392726_08759f0979498676ea06172a50b09ca6.png");
        var pictures = new Dictionary<string, Image?> { ["G"] = real, ["B"] = real, ["M"] = other };
        var scenarios = new List<(string Title, Func<Graphics, List<ListRow>> Rows, int At, string Style)>();
        foreach (var style in new[] { "details", "logo", "backdrop" })
        {
            var name = style switch { "logo" => "Big logo", "backdrop" => "Logo backdrop", _ => "Details (now)" };
            scenarios.Add((name + ": your 2 calls", g => Calls(g, ("Het Grote Wiet Schuurtje", "G", Few(3)), ("Het Kleine Wiet Schuurtje", "B", none)), 0, style));
            scenarios.Add((name + ": 1 call", g => Calls(g, ("Het Grote Wiet Schuurtje", "G", Few(3))), 0, style));
        }

        List<ListRow> Calls(Graphics g, params (string Name, string Logo, List<DiscordMember> People)[] calls) =>
            calls.Select(x => new ListRow(x.Name, box =>
            {
                using var clip = new GraphicsPath();
                clip.AddEllipse(box);
                if (pictures[x.Logo] is { } pic) { RoundLogo(g, pic, box); return; }
                using var fill = new SolidBrush(colors[x.Logo]);
                g.FillPath(fill, clip);
                DrawCentered(g, x.Logo, Rectangle.Round(box), box.Width * 0.5f, Color.White);
            }, x.People, Picture: pictures[x.Logo], Server: x.Logo == "G" ? "Gamers United" : x.Logo == "B" ? "Bros" : "Movie club")).ToList();

        const int scale = 3, cols = 2, cellW = 200 * scale + 40, cellH = 100 * scale + 70;
        int rowsN = (scenarios.Count + cols - 1) / cols;
        using var sheet = new Bitmap(cols * cellW + 20, rowsN * cellH + 20);
        using var sg = Graphics.FromImage(sheet);
        sg.Clear(Color.FromArgb(0x1E, 0x1E, 0x1E));
        sg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var label = new Font("Segoe UI", 20, FontStyle.Regular, GraphicsUnit.Pixel);
        for (int i = 0; i < scenarios.Count; i++)
        {
            var (title, rows, at, style) = scenarios[i];
            using var dial = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(dial))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Black);
                var c = new Ctx { Id = "preview", Action = "preview", Encoder = true, Settings = new System.Text.Json.Nodes.JsonObject { ["lobbyStyle"] = style } };
                CallList(g, c, rows(g), at, null, "", tiles: true);
            }
            int x0 = 20 + (i % cols) * cellW, y0 = 20 + (i / cols) * cellH;
            sg.DrawString(title, label, Brushes.White, x0, y0);
            sg.InterpolationMode = InterpolationMode.NearestNeighbor;
            sg.PixelOffsetMode = PixelOffsetMode.Half;
            sg.DrawImage(dial, x0, y0 + 34, 200 * scale, 100 * scale);
            using var guide = new Pen(Color.FromArgb(110, 255, 60, 60), 1) { DashPattern = new[] { 4f, 4f } };
            sg.DrawRectangle(guide, x0 + 12 * scale, y0 + 34 + 12 * scale, 176 * scale, 79 * scale);
        }
        sheet.Save(path, ImageFormat.Png);

        // The touch strip as on the Stream Deck: the user's background with four dials on it, once as panels and once full.
        var bgFile = @"\\localhost\c$\Users\stann\AppData\Roaming\Elgato\StreamDeck\ProfilesV3\7F6ECE09-CED4-4333-8FF0-56C82AB43164.sdProfile\Images\HCWP4K6A0T6JW16HEGL5ASH85CZ.png";
        var strip = Load(bgFile);
        var dials = new (Func<Graphics, List<ListRow>> Rows, int At, string Style)[]
        {
            (g => Calls(g, ("Het Grote Wiet Schuurtje", "G", Few(3)), ("Het Kleine Wiet Schuurtje", "B", none)), 0, "details"),
            (g => Calls(g, ("Het Grote Wiet Schuurtje", "G", Few(3)), ("Het Kleine Wiet Schuurtje", "B", none)), 0, "logo"),
            (g => Calls(g, ("Het Grote Wiet Schuurtje", "G", Few(3)), ("Het Kleine Wiet Schuurtje", "B", none)), 0, "backdrop"),
            (g => Calls(g, ("Het Grote Wiet Schuurtje", "G", Few(3))), 0, "details"),
        };
        using var both = new Bitmap(1600, 470);
        using var bg2 = Graphics.FromImage(both);
        bg2.Clear(Color.FromArgb(0x1E, 0x1E, 0x1E));
        bg2.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        foreach (var (size, top) in new[] { ("panel", 30), ("full", 265) })
        {
            bg2.DrawString(size == "panel" ? "Size: Panel (on your background)" : "Size: Full", label, Brushes.White, 0, top - 28);
            using var row = new Bitmap(800, 100);
            using (var rg = Graphics.FromImage(row))
            {
                if (strip != null) rg.DrawImage(strip, 0, 0, 800, 100); else rg.Clear(Color.Black);
                for (int d = 0; d < 4; d++)
                {
                    using var dial = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(dial))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        g.Clear(Color.Transparent);
                        var c = new Ctx { Id = "p", Action = "p", Encoder = true, Settings = new System.Text.Json.Nodes.JsonObject { ["lobbyStyle"] = dials[d].Style, ["size"] = size } };
                        CallList(g, c, dials[d].Rows(g), dials[d].At, null, "", tiles: true);
                        Ring(g, c, 1, c.Rings);
                        c.Rings = null;
                    }
                    rg.DrawImage(dial, d * 200, 0);
                }
            }
            bg2.InterpolationMode = InterpolationMode.NearestNeighbor;
            bg2.PixelOffsetMode = PixelOffsetMode.Half;
            bg2.DrawImage(row, 0, top, 1600, 200);
        }
        both.Save(Path.ChangeExtension(path, null) + "-strip.png", ImageFormat.Png);

        // Other screens through Png(): the server list (a wheel) and the Discord cover, as Panel and as Full.
        Bitmap FromUrl(string url) => new Bitmap(new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])));
        using var more = new Bitmap(1600, 470);
        using var mg = Graphics.FromImage(more);
        mg.Clear(Color.FromArgb(0x1E, 0x1E, 0x1E));
        mg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        foreach (var (size, top) in new[] { ("panel", 30), ("full", 265) })
        {
            mg.DrawString(size == "panel" ? "Panel: server list, cover, 1 call, 3 calls" : "Full", label, Brushes.White, 0, top - 28);
            using var row = new Bitmap(800, 100);
            using (var rg = Graphics.FromImage(row))
            {
                if (strip != null) rg.DrawImage(strip, 0, 0, 800, 100); else rg.Clear(Color.Black);
                var c = new Ctx { Id = "p", Action = "p", Encoder = true, Settings = new System.Text.Json.Nodes.JsonObject { ["size"] = size, ["lobbyStyle"] = "backdrop" } };
                string Draw(Func<Graphics, List<ListRow>> rows, bool tiles)
                {
                    var dial = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(dial))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        g.Clear(Color.Transparent);
                        CallList(g, c, rows(g), 1, null, "", tiles: tiles);
                    }
                    using (dial) return Png(c, dial);
                }
                using (var a = FromUrl(Draw(g => Calls(g, ("Gamers United", "G", none), ("Bros", "B", none), ("Movie club", "M", none), ("Gamers", "G", none)), false))) rg.DrawImage(a, 0, 0, 200, 100);
                using (var a = FromUrl(ClosedCanvas(c))) rg.DrawImage(a, 200, 0, 200, 100);
                using (var a = FromUrl(Draw(g => Calls(g, ("Het Grote Wiet Schuurtje", "G", Few(3))), true))) rg.DrawImage(a, 400, 0, 200, 100);
                using (var a = FromUrl(Draw(g => Calls(g, ("Grote Schuur", "G", Few(2)), ("Kleine Schuur", "B", none), ("onboard-radio", "M", Few(1))), true))) rg.DrawImage(a, 600, 0, 200, 100);
            }
            mg.InterpolationMode = InterpolationMode.NearestNeighbor;
            mg.PixelOffsetMode = PixelOffsetMode.Half;
            mg.DrawImage(row, 0, top, 1600, 200);
        }
        more.Save(Path.ChangeExtension(path, null) + "-more.png", ImageFormat.Png);

        // What the Look window shows, for Panel and Full (with made-up servers, as there is no Discord here).
        _servers ??= new() { new("1", "Gamers United", null), new("2", "Bros", null), new("3", "Movie club", null) };
        foreach (var size in new[] { "panel", "full" })
        {
            var lc = new Ctx { Id = "look", Action = DialAction, Encoder = true, Settings = new System.Text.Json.Nodes.JsonObject { ["lobbyStyle"] = "backdrop" } };
            var shots = LookPreviews(lc, new System.Text.Json.Nodes.JsonObject { ["size"] = size });
            using var page = new Bitmap(420, shots.Count * 210);
            using (var pg = Graphics.FromImage(page))
                for (int i = 0; i < shots.Count; i++)
                    using (var shot = FromUrl(shots[i]!["image"]!.GetValue<string>())) pg.DrawImage(shot, 10, 5 + i * 210, 400, 200);
            page.Save(Path.ChangeExtension(path, null) + "-look-" + size + ".png", ImageFormat.Png);
        }

        // The Matching background itself.
        foreach (int d in new[] { 4, 6 })
            using (var bgStrip = BackgroundStrip(d)) bgStrip.Save(Path.ChangeExtension(path, null) + $"-background-{d}.png", ImageFormat.Png);
        return 0;
    }

    /// <summary>"DiscordControl.exe --assets images": the pictures of the mute, deafen, share and camera keys in Stream Deck's list and on a new key.</summary>
    private static int Assets(string folder)
    {
        foreach (var (icon, name) in new[] { ("mic", "mute"), ("headphones", "deafen"), ("share", "share"), ("camera", "camera"), ("claude", "claude") })
            foreach (var (file, size) in new[] { ($"action-{name}", 20), ($"action-{name}@2x", 40), ($"key-{name}", 72), ($"key-{name}@2x", 144) })
            {
                using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using var layer = IconLayer(icon, Color.White, 0, false);
                    float d = file.StartsWith("key") ? size * 0.625f : size * 1.2f;
                    g.DrawImage(layer, (size - d) / 2, (size - d) / 2, d, d);
                }
                bmp.Save(Path.Combine(folder, file + ".png"), ImageFormat.Png);
            }
        return 0;
    }

    /// <summary>"DiscordControl.exe --keysheet sheet.png [--logos folder]": the outlined keys in both states and halfway, the other styles, and the people on the dials.</summary>
    private static int KeySheet(string path, string? logos)
    {
        using var sheet = new Bitmap(2180, 1710);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.Black);
        var pictures = logos == null ? new List<Image>() : Directory.GetFiles(logos, "*.png").Take(3).Select(f => (Image)new Bitmap(f)).ToList();
        void Put(Bitmap b, int x, int y, int w, int h) { using (b) g.DrawImage(b, x, y, w, h); }
        int row = 0;
        foreach (var on in new[] { false, true })
        {
            int x = 0;
            foreach (var icon in new[] { "mic", "headphones", "share", "camera", "claude" })
                Put(DrawFace(new(icon, on, !on && icon is "share" or "camera" or "claude" && !on, "Name", on ? "On" : "Off"), "rim", null, 1), 10 + 154 * x++, 10 + 154 * row, 144, 144);
            Put(DrawFace(new("call", on, !on, "Het Grote Wiet Schuurtje", ""), "rim", pictures.FirstOrDefault(), 1), 10 + 154 * x++, 10 + 154 * row, 144, 144);
            Put(DrawFace(new("call", on, !on, "Algemeen", ""), "rim", pictures.LastOrDefault(), 1), 10 + 154 * x++, 10 + 154 * row, 144, 144);
            Put(DrawFace(new("call", on, !on, "Algemeen", "", "", "Bros"), "rim", null, 1), 10 + 154 * x++, 10 + 154 * row, 144, 144);
            row++;
        }
        foreach (var (icon, on) in new[] { ("mic", true), ("share", true), ("share", false) })
        {
            for (int i = 1; i <= KeyFrames; i++) Put(DrawFace(new(icon, on, false, "", ""), "rim", null, (float)i / KeyFrames), 10 + 154 * (i - 1), 10 + 154 * row, 144, 144);
            row++;
        }
        // The Claude key: Claude starts to listen, and stops.
        foreach (var live in new[] { true, false })
        {
            for (int i = 1; i <= KeyFrames; i++) Put(DrawFace(new("claude", true, false, "", "", Live: live), "rim", null, (float)i / KeyFrames, turns: false, spark: true), 10 + 154 * (i - 1), 10 + 154 * row, 144, 144);
            row++;
        }
        int s = 0;
        foreach (var style in new[] { "icon", "name", "full" })
            foreach (var icon in new[] { "mic", "camera" })
                Put(DrawFace(new(icon, true, false, icon == "mic" ? "Muted" : "Camera", icon == "mic" ? "" : "On"), style, null, 1), 10 + 154 * s++, 10 + 154 * row, 144, 144);
        int y0 = 30 + 154 * (row + 1);
        var tiles = new[]
        {
            EveryoneTile(true, 60, 100, false), PersonTile(true, "1", null, "Jeremy", 120, 200, false, "", true, Green, -1),
            PersonTile(true, "2", null, "Alexandria the Great", 65, 200, true, "Muted for you", false, Green, 2),
            PersonTile(true, "3", null, "You", 80, 100, false, "", false, Green, 0), EmptyTile(true), EveryoneTile(false, 0, 100, true),
        };
        for (int i = 0; i < tiles.Length; i++) Put(tiles[i], 10 + 420 * (i % 3), y0 + 210 * (i / 3), 400, 200);
        sheet.Save(path, ImageFormat.Png);
        return 0;
    }
}
