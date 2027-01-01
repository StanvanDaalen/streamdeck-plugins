using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Game Picture: the game you play, large over 2x2, 3x3 or 4x4 keys, with what you chose to read on each key. With no game open it
/// is the one you played last, and a click goes on with it. Game Sort: puts the Game Keys of its page that join in ("sorted") in another order.
/// </summary>
internal sealed partial class LauncherKeys
{
    public const string PictureKey = "com.stan.gamevolume.gamepicture";
    public const string SortKey = "com.stan.gamevolume.gamesort";

    // ---------- what is on the keys ----------

    private sealed record Spot(string Show, string At, string Side);

    /// <summary>"info" while a game is open and "infoIdle" while none is. Keep in step with standard in game.html.</summary>
    private static Dictionary<(int Column, int Row), Spot> SpotsOf(JsonObject settings, bool playing, int size)
    {
        var spots = new Dictionary<(int, int), Spot>();
        if (settings[playing ? "info" : "infoIdle"] is JsonObject map)
        {
            foreach (var (key, value) in map)
            {
                if (value is not JsonObject o || key.Split(',') is not [var c, var r] || !int.TryParse(c, out var column) || !int.TryParse(r, out var row)) continue;
                string Text(string name, string none) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : none;
                if (Text("show", "none") is var show && show != "none") spots[(column, row)] = new(show, Text("at", "bottom"), Text("side", "auto"));
            }
            return spots;
        }
        if (size == 1) return spots;
        int last = size - 1;
        spots[(0, 0)] = new("logo", "top", "auto");
        // Only the corners, so that the picture stays calm.
        if (playing) spots[(last, 0)] = new("speed", "top", "auto");
        spots[(0, last)] = new(playing ? "times" : "total", "bottom", "auto");
        if (size > 2 && !playing) spots[(1, last)] = new("last", "bottom", "auto");
        spots[(last, last)] = new(playing ? "achievements" : "continue", "bottom", "auto");
        return spots;
    }

    /// <summary>The two lines of a field, and for achievements how far the bar is; empty when that is not known. Keep in step with FIELDS in game.html.</summary>
    private static (string Big, string Small, double? Bar) Say(string show, string name, GameFacts.Facts f, RunningGame? game)
    {
        static (string, string, double?) Two(string big, string small) => big.Length == 0 ? ("", "", null) : (big, small, null);
        var time = game == null ? TimeSpan.Zero : DateTime.Now - game.Started;
        return show switch
        {
            "session" => Two(game == null ? "" : $"{(int)time.TotalHours}:{time.Minutes:00}", "this session"),
            "total" => Two(GameFacts.Hours(f.Minutes), "played"),
            // Two that belong together on one key; the one that is known takes the place of the other.
            "times" => game == null ? Two(GameFacts.Hours(f.Minutes), "played") : Two($"{(int)time.TotalHours}:{time.Minutes:00}", GameFacts.Hours(f.Minutes) is { Length: > 0 } all ? all + " total" : "this session"),
            "speed" => Speed(game != null ? PcStats.Rtss.Read(out _) : null, GameFacts.PingNow()),
            "weeks" => Two(GameFacts.Hours(f.Weeks), "last 2 weeks"),
            "last" => Two(game != null ? "Now" : GameFacts.Day(f.Last), "last played"),
            "achievements" => f.Total == 0 ? ("", "", null) : ($"{f.Done}/{f.Total}", "", (double)f.Done / f.Total),
            "next" => Two(f.Next, "next achievement"),
            "nextshare" => Two(f.NextShare > 0 ? $"{Math.Round(f.NextShare)}%" : "", "have the next"),
            "fps" => Two(game != null && PcStats.Rtss.Read(out _) is { } fps ? Math.Round(fps).ToString() : "", "FPS"),
            "ping" => Two(GameFacts.PingNow() is { } ms ? $"{ms:0} ms" : "", "ping"),
            "gpu" => Two(PcStats.Afterburner.Read().GpuTemp is { } gpu ? $"{gpu:0}\u00b0" : "", "GPU"),
            "cpu" => Two((PcStats.CoreTemp.Read() ?? PcStats.Afterburner.Read().CpuTemp) is { } cpu ? $"{cpu:0}\u00b0" : "", "CPU"),
            "name" => (name, "", null),
            "continue" => game == null ? ("Continue", "playing", null) : ("", "", null),
            _ => ("", "", null),
        };
    }

    private static (string, string, double?) Speed(double? fps, double? ping) =>
        fps is { } f ? ping is { } p ? ($"{Math.Round(f)}\tFPS\n{p:0}\tms", "", null) : ($"{Math.Round(f)}", "FPS", null) : ping is { } only ? ($"{only:0} ms", "ping", null) : ("", "", null);

    // ---------- the picture ----------

    private static StanSpotify.Blocks.Cell CellOf(Key k) => new(k.Id, k.Column, k.Row);

    private List<Key> BlockOf(Key k)
    {
        if (k.Row < 0) return [k];
        var near = _keys.Values.Where(o => o.Action == PictureKey && o.Device == k.Device && o.Row >= 0).ToList();
        var touching = StanSpotify.Blocks.Touching(near.Select(CellOf).ToList(), k.Id);
        return near.Where(o => touching.Contains(o.Id)).ToList();
    }

    private (int Size, int Column, int Row) PlaceOf(Key k)
    {
        if (k.Row < 0) return (1, 0, 0);
        var block = BlockOf(k);
        int size = Math.Clamp(Math.Min(block.Max(o => o.Column) - block.Min(o => o.Column), block.Max(o => o.Row) - block.Min(o => o.Row)) + 1, 1, 4);
        var (column, row, _) = StanSpotify.Blocks.Squares(block.Select(CellOf), size).GetValueOrDefault(k.Id);
        return (size, column, row);
    }

    /// <summary>The game that is open, or else the one you played last.</summary>
    private GameEntry? Subject() => _game?.Entry ?? _library.Entries.Where(e => !G.HiddenGames.Contains(e.Id))
        .Select(e => (Entry: e, GameFacts.Of(e, _library.SteamRoot).Last)).Where(x => x.Last != null).MaxBy(x => x.Last).Entry;

    private bool _pictureSoon;
    private int _pictureChanged;

    /// <summary>
    /// The keys of a page come and go one by one, and how large the picture is depends on all of them: it is drawn when no more of them
    /// come. Sooner, the first rows would show it for a moment as if it were smaller. Until then what was on the keys stays.
    /// </summary>
    private void PictureSoon()
    {
        _pictureChanged++;
        if (_pictureSoon) return;
        _pictureSoon = true;
        _ = Task.Run(async () =>
        {
            for (int i = 0; _pictureSoon; i++)
            {
                int seen = Volatile.Read(ref _pictureChanged);
                await Task.Delay(30);
                await _withGate(async () =>
                {
                    if (seen != _pictureChanged && i < 20) return;
                    _pictureSoon = false;
                    foreach (var k in _keys.Values.Where(k => k.Action == PictureKey).ToList()) await Render(k);
                });
            }
        });
    }

    private async Task RenderPicture(Key k)
    {
        if (_pictureSoon) return; // it comes when all keys of the picture are there
        if (Subject() is not { } entry)
        {
            if (k.Hash == "none") return;
            k.Hash = "none";
            using var empty = new Bitmap(144, 144);
            using (var g = Graphics.FromImage(empty)) g.Clear(ColorTranslator.FromHtml("#17191E"));
            await Send(k, ArtworkService.DataUrl(empty));
            return;
        }
        var (size, column, row) = PlaceOf(k);
        var made = GameArt.Large(entry, _library.SteamRoot, size, out bool loading);
        if (made == null && loading) return; // what is on the key stays for a moment
        var name = DisplayName(entry);
        var spots = SpotsOf(k.Settings, _game != null, size);
        var spot = spots.GetValueOrDefault((column, row));
        var (big, small, bar) = spot == null ? ("", "", null) : Say(spot.Show, name, GameFacts.Of(entry, _library.SteamRoot), _game);
        bool logo = spot?.Show == "logo" && made?.Logo != null;
        // Without a logo its name, unless that is in the picture already.
        if (spot?.Show == "logo" && !logo && made is not { Named: true }) big = name;
        using var place = Block.Use(Block.Of(k.Id));
        var look = $"{entry.Id}|{made?.Stamp}|{size}|{column}|{row}|{big}|{small}|{bar:0.000}|{logo}|{spot}|{Block.Now.Bare}{Block.Now.Thin}";
        if (look == k.Hash) return;
        k.Hash = look;
        var color = ColorTranslator.FromHtml(made?.Color ?? "#5b6472");
        await Send(k, BlockArt.Game(made, color, size, column, row, big, small, bar, logo, spot?.At ?? "bottom", spot?.Side ?? "auto"));
    }

    private Task Send(Key k, string image) => _send(new JsonObject { ["event"] = "setImage", ["context"] = k.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });

    /// <summary>All keys of one picture have the same settings.</summary>
    private async Task ShareWithBlock(Key k)
    {
        foreach (var o in BlockOf(k).Where(o => o != k && !JsonNode.DeepEquals(o.Settings, k.Settings)))
        {
            o.Settings = (JsonObject)k.Settings.DeepClone();
            await _send(new JsonObject { ["event"] = "setSettings", ["context"] = o.Id, ["payload"] = o.Settings.DeepClone() });
        }
    }

    private Task TellPlace(Key k)
    {
        var (size, column, row) = PlaceOf(k);
        return _send(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = k.Id, ["action"] = k.Action,
            ["payload"] = new JsonObject { ["place"] = new JsonObject { ["size"] = size, ["column"] = column, ["row"] = row, ["playing"] = _game != null } },
        });
    }

    /// <summary>Settings "click" (standard: play) and "hold" (standard: close). Keep in step with game.html.</summary>
    private void Gesture(Key k, string gesture)
    {
        switch (Str(k, gesture, gesture == "click" ? "play" : "close"))
        {
            case "play":
                if (_game != null) ToggleGame(_game, WindowPlacement.From(k.Settings));
                else if (Subject() is { } entry) Play(entry, WindowPlacement.From(k.Settings));
                break;
            case "close": if (_game != null) WindowControl.CloseWindows(_game.Pids); break;
            case "steam": if (Subject()?.SteamAppId is { } app) Start("steam://nav/games/details/" + app); else _ = Alert(k); break;
            case "page": OpenPage(k, int.TryParse(k.Settings[gesture + "Page"]?.ToString(), out var page) ? page : 1); break;
        }
    }

    private Task Alert(Key k) => _send(new JsonObject { ["event"] = "showAlert", ["context"] = k.Id });

    /// <summary>A page of the profile, through the Pages plugin.</summary>
    private void OpenPage(Key k, int page) => _ = Task.Run(async () =>
    {
        bool went = false;
        try { went = (bool?)(await StanRemote.Remote.Ask("pages", new JsonObject { ["cmd"] = "go", ["page"] = page }, 4))?["ok"] == true; }
        catch (Exception e) { SettingsStore.Log("page: " + e.Message); }
        if (!went) await Alert(k);
    });

    internal static async Task LookTest(string dir, GameLibrary library, string? only, JsonObject? settings = null, bool fps = true)
    {
        int n = 0;
        foreach (var sort in new[] { ("My", "order"), ("Most", "played"), ("Last", "played"), ("A \u2013 Z", "by name") }) File.WriteAllBytes(Path.Combine(dir, $"sort{n++}.png"), Convert.FromBase64String(BlockArt.Sort(sort.Item1, sort.Item2).Split(',')[1]));
        foreach (var e in library.Entries.Where(e => only == null || e.Id == only))
        {
            GameArt.Big? made = null;
            for (int i = 0; i < 80; i++) { made = GameArt.Large(e, library.SteamRoot, 3, out bool loading); if (!loading) break; await Task.Delay(50); }
            var f = GameFacts.Of(e, library.SteamRoot);
            Console.WriteLine($"{e.Id} {e.Name}: {made?.Color ?? "none"} logo={made?.Logo != null} {f}");
            foreach (var playing in new[] { true, false })
            {
                using var all = new Bitmap(BlockArt.Wide(3), BlockArt.Wide(3));
                using (var g = Graphics.FromImage(all))
                    for (int i = 0; i < 9; i++)
                    {
                        var spot = SpotsOf(settings ?? new(), playing, 3).GetValueOrDefault((i % 3, i / 3));
                        var (big, small, bar) = spot == null ? ("", "", null) : spot.Show switch
                        {
                            "fps" => (fps ? "118" : "", fps ? "FPS" : "", null), "times" when playing => ("1:41", GameFacts.Hours(f.Minutes) + " total", null), "speed" => Speed(fps ? 118 : null, 6), "ping" => ("18 ms", "ping", null), "session" => ("1:12", "this session", null), "continue" => ("Continue", "playing", null),
                            var show => Say(show, DisplayName(e), f, null),
                        };
                        bool logo = spot?.Show == "logo" && made?.Logo != null;
                        if (spot?.Show == "logo" && !logo && made is not { Named: true }) big = DisplayName(e);
                        var url = BlockArt.Game(made, ColorTranslator.FromHtml(made?.Color ?? "#5b6472"), 3, i % 3, i / 3, big, small, bar, logo, spot?.At ?? "bottom", spot?.Side ?? "auto");
                        using var key = new Bitmap(new MemoryStream(Convert.FromBase64String(url.Split(',')[1])));
                        g.DrawImage(key, i % 3 * 184, i / 3 * 184, 144, 144);
                    }
                all.Save(Path.Combine(dir, $"{string.Concat(e.Id.Select(c => char.IsLetterOrDigit(c) ? c : '_'))}-{(playing ? "play" : "idle")}.png"));
            }
        }
    }

    // ---------- the order of the game keys ----------

    private static readonly string[] Orders = ["own", "last", "most", "name"];
    private static string Order => Orders.Contains(G.GameOrder) ? G.GameOrder : "own";

    private static bool IsSorted(Key k) => IsFixed(k) && Bool(k, "sorted", false);

    /// <summary>The key whose game and settings this one shows: itself, or another one of its page while they are sorted.</summary>
    private Key Source(Key k)
    {
        if (!IsSorted(k) || Order == "own" || k.Row < 0) return k;
        var keys = _keys.Values.Where(o => IsSorted(o) && o.Device == k.Device && o.Row >= 0).OrderBy(o => o.Row).ThenBy(o => o.Column).ToList();
        var games = keys.Select(o => (Key: o, Entry: OwnEntry(o))).Select(x => (x.Key, Name: x.Entry == null ? "\uffff" : DisplayName(x.Entry), Of: x.Entry == null ? new() : GameFacts.Of(x.Entry, _library.SteamRoot),
            Open: x.Entry != null && _game != null && GameFacts.Same(_game.Entry.Id, x.Entry.Id)));
        // What is equal keeps your own order.
        var sorted = (Order switch
        {
            "last" => games.OrderByDescending(x => x.Open).ThenByDescending(x => x.Of.Last ?? DateTime.MinValue),
            "most" => games.OrderByDescending(x => x.Of.Minutes),
            _ => games.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
        }).Select(x => x.Key).ToList();
        return sorted[keys.IndexOf(k)];
    }

    private bool _sortSoon;
    private int _came;

    /// <summary>
    /// The keys of a page come one by one; they are drawn when no more of them come. Sooner, a game whose key is still on its way
    /// would seem to be missing, and show for a moment in the place of the game of the picture.
    /// </summary>
    private void SortSoon()
    {
        _came++;
        if (_sortSoon) return;
        _sortSoon = true;
        _ = Task.Run(async () =>
        {
            for (int i = 0; _sortSoon; i++)
            {
                int seen = Volatile.Read(ref _came);
                await Task.Delay(80);
                await _withGate(async () =>
                {
                    if (seen != _came && i < 20) return;
                    _sortSoon = false;
                    foreach (var k in _keys.Values.Where(IsFixed).ToList()) await Render(k);
                });
            }
        });
    }

    private async Task NextOrder()
    {
        _oldOrder = Order;
        G.GameOrder = Orders[(Array.IndexOf(Orders, Order) + 1) % Orders.Length];
        SettingsStore.MarkDirty();
        foreach (var k in _keys.Values.Where(k => IsSorted(k) || k.Action == SortKey).ToList()) await Render(k);
    }

    private string? _oldOrder;

    private static (string Big, string Small) Words(string order) => order switch { "last" => ("Last", "played"), "most" => ("Most", "played"), "name" => ("A \u2013 Z", "by name"), _ => ("My", "order") };

    private async Task RenderSort(Key k)
    {
        using var place = Block.Use(Block.Of(k.Id));
        var look = $"{Order}|{Block.Now}";
        if (look == k.Hash) return;
        k.Hash = look;
        var (big, small) = Words(Order);
        var (wasBig, wasSmall) = Words(_oldOrder ?? Order);
        if (_oldOrder == null || _oldOrder == Order) { await Send(k, BlockArt.Sort(big, small)); return; }
        _ = Task.Run(async () =>
        {
            for (int i = 1; i <= 10; i++)
            {
                if (k.Hash != look) return; // pressed again
                string image;
                using (Block.Use(Block.Of(k.Id))) image = BlockArt.Sort(big, small, wasBig, wasSmall, i / 10.0);
                try { await Send(k, image); } catch (Exception) { return; } // Stream Deck went away
                await Task.Delay(45);
            }
        });
    }
}

internal static partial class BlockArt
{
    /// <summary>One key of the picture of a game.</summary>
    public static string Game(GameArt.Big? made, Color color, int size, int column, int row, string big, string small, double? bar, bool logo, string at, string side)
    {
        Bitmap? plain = null;
        if (made == null)
        {
            plain = new Bitmap(Wide(size), Wide(size), PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(plain);
            using var fill = GameArt.Field(color);
            g.DrawImage(fill, new Rectangle(0, 0, plain.Width, plain.Height), 2, 2, 140, 140, GraphicsUnit.Pixel);
        }
        bool rim = !GameVolume.Block.Now.Bare;
        var edges = PictureInfo.EdgesOf(side, column, size, rim);
        using var words = logo ? new Bitmap(Side, Side, PixelFormat.Format32bppArgb) : big.Length + small.Length == 0 ? null : Info(new(big, small, at, small.Length > 0, null, false), edges, bar);
        if (logo)
        {
            using var g = Start(words!);
            var sign = made!.Logo!;
            float scale = Math.Min((Side - edges.Left - edges.Right - 2) / sign.Width, 76f / sign.Height), w = sign.Width * scale, h = sign.Height * scale;
            float x = edges.Side switch { "left" => edges.Left, "right" => Side - edges.Right - w, _ => (Side - w) / 2 }, y = at switch { "top" => 22, "middle" => (Side - h) / 2, _ => Side - 22 - h };
            lock (sign) g.DrawImage(sign, x, y, w, h);
        }
        try { lock (made?.Picture ?? plain!) return Piece(made?.Picture ?? plain!, null, 1, column, row, true, null, (color, size), words); }
        finally { plain?.Dispose(); }
    }

    /// <summary>Two arrows and how the games stand now.</summary>
    /// <param name="t">0 to 1: the arrows change places and the words roll on.</param>
    public static string Sort(string big, string small, string wasBig = "", string wasSmall = "", double t = 1)
    {
        var orange = ColorTranslator.FromHtml("#e06a12");
        using var b = new Bitmap(Side, Side, PixelFormat.Format32bppArgb);
        using (var g = Start(b))
        {
            if (!GameVolume.Block.Wash(g, orange))
            {
                using var shape = GameVolume.Block.Shape(new RectangleF(0, 0, Side, Side), GameVolume.Block.Round);
                using var dark = new SolidBrush(Color.FromArgb(17, 17, 21));
                g.FillPath(dark, shape);
                using var glow = new LinearGradientBrush(new PointF(-1, -1), new PointF(Side + 1, Side + 1), Color.FromArgb(150, orange), Color.FromArgb(60, orange));
                g.FillPath(glow, shape);
            }
            using var pen = new Pen(Color.White, 6) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            float gone = (float)(t * t * (3 - 2 * t));
            var all = g.Save();
            g.SetClip(new RectangleF(40, 18, 64, 50), CombineMode.Intersect);
            foreach (float y in t < 1 ? new[] { gone * 52, gone * 52 - 52 } : new[] { 0f })
            {
                g.DrawLine(pen, 59, 25 + y, 59, 59 + y); g.DrawLines(pen, new PointF[] { new(48, 49 + y), new(59, 60 + y), new(70, 49 + y) });
                g.DrawLine(pen, 86, 27 - y, 86, 61 - y); g.DrawLines(pen, new PointF[] { new(75, 37 - y), new(86, 26 - y), new(97, 37 - y) });
            }
            g.Restore(all); all = g.Save();
            g.SetClip(new RectangleF(11, 74, 122, 54), CombineMode.Intersect);
            foreach (var (text, high, bold, y) in new[] { (big, 25f, true, 95 + 54 * (1 - gone)), (small, 20f, true, 119 + 54 * (1 - gone)), (wasBig, 25f, true, 95 - 54 * gone), (wasSmall, 20f, true, 119 - 54 * gone) })
            {
                if (text.Length == 0 || y < 60 && t >= 1) continue;
                using var font = FontOf(bold, high);
                Write(g, text, font, Color.White, (Side - Width(g, text, font)) / 2, y);
            }
            g.Restore(all);
            GameVolume.Block.Rim(g, orange);
        }
        return ArtworkService.DataUrl(b);
    }
}
