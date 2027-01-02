using System.Drawing;
using System.Text.Json.Nodes;

namespace GameVolume;

internal sealed partial class Plugin
{
    /// <summary>For --info-look: what is chosen on one key reaches its whole block and no other; and what a hold with a page becomes.</summary>
    internal async Task<string> ShareTest()
    {
        foreach (var (id, column, row) in Enumerable.Range(0, 9).Select(i => ($"a{i}", i % 3, i / 3)).Concat(Enumerable.Range(0, 4).Select(i => ($"b{i}", 5 + i % 2, i / 2))))
            _keys[id] = new SKey { Id = id, Action = PictureKey, Device = "d", Row = row, Column = column };
        _keys["w"] = new SKey { Id = "w", Action = WideKey, Device = "d", Row = 3, Column = 0, Settings = new JsonObject { ["hold"] = "page", ["holdPage"] = 5 } };
        _keys["a4"].Settings = JsonNode.Parse("""{"info":{"1,2":{"big":"left","small":"ends","at":"middle","side":"right"}},"infoVideo":{}}""")!.AsObject();
        await ShareWithBlock(_keys["a4"]);
        bool all = Enumerable.Range(0, 9).All(i => PictureInfo.Of(_keys[$"a{i}"].Settings, false) is { Count: 1 } s && s[(1, 2)] == new PictureInfo.Spot("left", "ends", "middle", "right") && PictureInfo.Of(_keys[$"a{i}"].Settings, true) is { Count: 0 });
        bool others = Enumerable.Range(0, 4).All(i => _keys[$"b{i}"].Settings.Count == 0) && PictureInfo.Of(_keys["b0"].Settings, false) == null;
        return $"whole block {all}, other block untouched {others}, sizes {PictureSize(_keys["a8"])} {PictureSize(_keys["b0"])}, hold = {BlockGesture(_keys["w"], "hold")}, click = {BlockGesture(_keys["w"], "click")}";
    }
}

/// <summary>For --info-look: the keys of a Series Picture with text on them, side by side as on the device.</summary>
internal static class InfoLook
{
    public static void Draw(string dir, Bitmap art, BlockArt.Scene scene, VideoFacts.Facts? facts, string dislikes = "")
    {
        var fields = facts != null ? new[] { "title", "channel", "views", "likes", "age", "date", "left", "ends", "progress", "length", "followers" } : ["series", "episode", "code", "service", "left", "ends", "progress", "length"];
        foreach (var show in facts != null ? new[] { "chapter", "likes", "none" } : [""])
            using (var beside = BlockArt.Title(scene, SeriesArt.Look.Border, 3, "14:37", facts != null ? new(show, facts.Likes, dislikes, facts.Playing(700) is var (n, _) ? $"Chapter {n} / {facts.Chapters!.Length}" : "", facts.Playing(700)?.Title ?? "") : null)) beside.Save(Path.Combine(dir, $"title{show}.png"));
        if (facts != null)
            foreach (int size in new[] { 3, 4 })
            {
                // What a video shows by itself.
                using var whole = BlockArt.Picture(scene, art, size, apart: true);
                using var words = BlockArt.About(facts, scene.Episode, size, ColorTranslator.FromHtml(SeriesArt.ServiceColor(scene.Service)), liked: dislikes.Length == 0);
                using var all = new Bitmap(BlockArt.Wide(size), BlockArt.Wide(size));
                using (var g = Graphics.FromImage(all))
                {
                    g.Clear(Color.FromArgb(45, 45, 48));
                    for (int i = 0; i < size * size; i++)
                    {
                        using var key = new Bitmap(new MemoryStream(Convert.FromBase64String(BlockArt.Piece(whole, null, 1, i % size, i / size, true, i / size == size - 1 ? words : null, (ColorTranslator.FromHtml(SeriesArt.ServiceColor(scene.Service)), size), null, true).Split(',')[1])));
                        g.DrawImage(key, i % size * (BlockArt.Side + BlockArt.Gap), i / size * (BlockArt.Side + BlockArt.Gap), BlockArt.Side, BlockArt.Side);
                    }
                }
                all.Save(Path.Combine(dir, $"{size}-default.png"));
            }
        var service = StreamingServices.All.First(s => s.Id == scene.Service);
        foreach (int size in new[] { 1, 2, 3, 4 })
            foreach (var at in new[] { "top", "middle", "bottom" })
                foreach (bool plays in new[] { true, false })
                foreach (int skip in size < 3 ? new[] { -1, 0 } : [-1, 0, 4])
                {
                    var map = new JsonObject();
                    for (int row = 0, n = 0; row < size; row++)
                        for (int column = 0; column < size; column++, n++)
                            if (n != skip) map[$"{column},{row}"] = new JsonObject { ["big"] = facts != null && (column, row) == (0, size - 1) ? "channelpicture" : fields[n % fields.Length], ["small"] = row == 1 ? "none" : fields[(n + 3) % fields.Length], ["at"] = at };
                    var spots = PictureInfo.Of(new JsonObject { ["info"] = map }, false)!;
                    int middle = size % 2 == 1 ? size / 2 : size - 1;
                    using var whole = BlockArt.Picture(scene with { Playing = plays }, art, size, PictureInfo.On(spots, 0, 0) == null, PictureInfo.On(spots, middle, middle) == null);
                    using var all = new Bitmap(BlockArt.Wide(size), BlockArt.Wide(size));
                    using (var g = Graphics.FromImage(all))
                    {
                        g.Clear(Color.FromArgb(45, 45, 48));
                        for (int i = 0; i < size * size; i++)
                        {
                            int column = i % size, row = i / size;
                            var spot = PictureInfo.On(spots, column, row);
                            string Say(string field) => PictureInfo.Say(field, scene, service, 4980, facts);
                            using var words = spot == null ? null : BlockArt.Info(new(spot.Channel ? "" : Say(spot.Big), Say(spot.Small), spot.Place, PictureInfo.SmallInRow(spots, row, spot.Place), spot.Channel ? facts?.Channel : null, !plays && (column, row) == (middle, middle)), PictureInfo.EdgesOf(spot.Side, column, size, size > 1));
                            var url = BlockArt.Piece(whole, null, 1, column, row, true, null, size > 1 ? (ColorTranslator.FromHtml(SeriesArt.ServiceColor(scene.Service)), size) : null, words);
                            using var key = new Bitmap(new MemoryStream(Convert.FromBase64String(url.Split(',')[1])));
                            g.DrawImage(key, column * (BlockArt.Side + BlockArt.Gap), row * (BlockArt.Side + BlockArt.Gap), BlockArt.Side, BlockArt.Side);
                        }
                    }
                    all.Save(Path.Combine(dir, $"{size}-{at}{(plays ? "" : "-paused")}{(skip < 0 ? "" : "-without" + skip)}.png"));
                }
    }
}
