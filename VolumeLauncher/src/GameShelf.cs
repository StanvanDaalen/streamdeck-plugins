using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Game Volume while no game runs: a list of games to start, like the list of calls on the Discord dial. Turn to choose,
/// click (or tap the chosen row) to start it; tap the row above or below to move there. The list is the dial's own
/// games (setting gameList, in the user's order) or, while that is empty, every game of the library with the last
/// played first. Once the game runs the dial is its volume dial again. Look → No game: List (default) | Controller.
/// </summary>
internal sealed partial class Plugin
{
    /// <summary>Setting "noGame": "list" shows the games to start, "controller" the old No game screen.</summary>
    private const string NoGameKey = "noGame";
    private const string ShelfLayout = "layouts/game-list.json";

    private const float ShelfTop = 12, ShelfBottom = 91, ShelfLeft = 12, ShelfRight = 184, ShelfBarX = 186;

    /// <summary>True while the dial shows its list: a Game Volume dial without one fixed game, with List chosen and no game running.</summary>
    private bool ShelfMode(Ctx c) =>
        c.Action == GameAction && c.Preview == null && FixedId(c).Length == 0
        && Str(c, NoGameKey, "list") == "list" && DialGame(c) == null && ShelfGames(c).Count > 0;

    /// <summary>The games in the list: the dial's own, or every game of the library with the last played first.</summary>
    private List<GameEntry> ShelfGames(Ctx c)
    {
        var own = Str(c, "gameList", "").Split('|', StringSplitOptions.RemoveEmptyEntries).Distinct()
            .Select(id => _library.Entries.FirstOrDefault(e => e.Id == id)).OfType<GameEntry>().ToList();
        if (own.Count > 0) return own;
        return _library.Entries.Where(e => !G.HiddenGames.Contains(e.Id))
            .OrderByDescending(LastPlayed)
            .ThenBy(DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>When the game was last played; the last game from before this was kept counts as long ago, but before the rest.</summary>
    private static DateTime LastPlayed(GameEntry e) =>
        G.LastPlayed.TryGetValue(e.Id, out var t) ? t : e.Id == G.LastGameId ? new DateTime(2000, 1, 1) : DateTime.MinValue;

    /// <summary>The program of each game in the list, guessed once (searching a game's folder takes a moment).</summary>
    private readonly Dictionary<string, string?> _shelfExe = new();

    private string? ShelfExe(GameEntry e)
    {
        if (e.ExactExe != null) return e.ExactExe;
        if (!_shelfExe.TryGetValue(e.Id, out var exe)) _shelfExe[e.Id] = exe = GameLibrary.GuessExe(e);
        return exe;
    }

    private Art ShelfArt(GameEntry e) => _art.ForGame(new RunningGame
    {
        Entry = e, Window = IntPtr.Zero, ExePath = ShelfExe(e), Pids = new(), Started = DateTime.Now,
    });

    /// <summary>The chosen row, kept inside the list. The list always starts at its first game.</summary>
    private int ShelfAt(Ctx c, List<GameEntry> games)
    {
        if (!c.ShelfShown) { c.ShelfShown = true; c.GamePick = 0; }
        return c.GamePick = Math.Clamp(c.GamePick, 0, Math.Max(0, games.Count - 1));
    }

    private async Task ShelfTurn(Ctx c, int ticks)
    {
        var games = ShelfGames(c);
        c.GamePick = Math.Clamp(ShelfAt(c, games) + ticks, 0, games.Count - 1);
        c.ShelfStarting = null;
        await RenderDial(c);
    }

    /// <summary>Starts the chosen game; the row says "Starting…" until the game runs (then the dial is its volume dial).</summary>
    private async Task ShelfStart(Ctx c)
    {
        var games = ShelfGames(c);
        if (games.Count == 0) return;
        var e = games[ShelfAt(c, games)];
        var target = LaunchTarget(e.Id, ShelfExe(e));
        if (target == null) { await ShowOverlay(c, "Can't start this game"); return; }
        Launch(target);
        c.ShelfStarting = e.Id;
        c.ShelfStartUntil = DateTime.UtcNow.AddSeconds(60);
        await RenderDial(c);
        _ = Task.Delay(61000).ContinueWith(_ => WithGate(() => _contexts.ContainsKey(c.Id) ? RenderDial(c) : Task.CompletedTask));
    }

    /// <summary>A tap on the chosen row starts it; above or below it moves there.</summary>
    private async Task ShelfTap(Ctx c, JsonObject? payload)
    {
        var games = ShelfGames(c);
        int at = ShelfAt(c, games);
        int y = payload?["tapPos"] is JsonArray { Count: > 1 } pos ? pos[1]!.GetValue<int>() : 50;
        int target = y < c.ShelfBandTop ? at - 1 : y > c.ShelfBandBottom ? at + 1 : at;
        if (target == at) { await ShelfStart(c); return; }
        if (target < 0 || target >= games.Count) return;
        c.GamePick = target;
        c.ShelfStarting = null;
        await RenderDial(c);
    }

    private async Task RenderShelf(Ctx c)
    {
        if (c.Layout != ShelfLayout)
        {
            c.Layout = ShelfLayout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = ShelfLayout } });
        }
        var games = ShelfGames(c);
        int at = ShelfAt(c, games);
        if (c.ShelfStarting != null && DateTime.UtcNow > c.ShelfStartUntil) c.ShelfStarting = null;
        string? overlay = c.Overlay != null && DateTime.UtcNow < c.OverlayUntil ? c.Overlay : null;
        bool panel = InPanel(c);

        // Only redraw when something you can see changed.
        var shown = string.Join(",", Enumerable.Range(Math.Clamp(at - 1, 0, Math.Max(0, games.Count - 3)), 3).Where(i => i >= 0 && i < games.Count).Select(i => games[i].Id + ":" + DisplayName(games[i])));
        var key = $"{panel}|{games.Count}|{at}|{shown}|{c.ShelfStarting}|{overlay}";
        if (c.MediaSent.GetValueOrDefault("shelfKey") == key) return;
        c.MediaSent["shelfKey"] = key;

        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.ScaleTransform(2, 2);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Black);
            DrawShelf(g, c, games, at, overlay);
        }
        var url = ArtworkService.DataUrl(bmp);
        if (panel) url = PanelArt.Cut(url, FullScreen, PluginDir) ?? url;
        await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject { ["backdrop"] = new JsonObject { ["value"] = url } } });
    }

    private static readonly Color ShelfDim = Color.FromArgb(0x9A, 0x9A, 0x9A), ShelfFaint = Color.FromArgb(0x6A, 0x6A, 0x6A);

    private void DrawShelf(Graphics g, Ctx c, List<GameEntry> games, int at, string? overlay)
    {
        var e = games[at];
        // Only the name, in the middle of its band; a second line only for a moment: "Starting…" or a message.
        string? sub = overlay ?? (c.ShelfStarting == e.Id ? "Starting…" : null);

        if (games.Count == 1)
        {
            // One game: a tile with its icon large, the name and how to start it.
            c.ShelfBandTop = 0; c.ShelfBandBottom = 100;
            Band(g, ShelfLeft, ShelfTop, ShelfRight + 4 - ShelfLeft, ShelfBottom - ShelfTop);
            g.DrawImage(ShelfArt(e).KeyIcon, new RectangleF(ShelfLeft + 10, 28, 44, 44));
            Name(g, DisplayName(e), new RectangleF(ShelfLeft + 64, sub == null ? 40 : 32, ShelfRight - ShelfLeft - 64, 20), 16, Color.White);
            if (sub != null) Line(g, sub, new RectangleF(ShelfLeft + 64, 52, ShelfRight - ShelfLeft - 64, 16), 12, ShelfDim);
            return;
        }

        // Three games at a time, from the top: the chosen one in a band, the others small above and below it.
        // The window only scrolls once the band would leave it, so the first game starts at the top.
        const float bandH = 36, rowH = 15, gap = 2;
        int first = Math.Clamp(at - 1, 0, Math.Max(0, games.Count - 3)), last = Math.Min(games.Count - 1, first + 2);
        float y = ShelfTop, bandTop = ShelfTop;
        for (int i = first; i <= last; i++)
        {
            if (i == at) { bandTop = y; y += bandH + gap; continue; }
            Row(g, games[i], new RectangleF(ShelfLeft + 6, y, ShelfRight - ShelfLeft - 12, rowH), true);
            y += rowH + gap;
        }
        if (games.Count > 3)
        {
            // Where the chosen game is in the list: one step of the track per game, so every turn moves it
            // (the window above scrolls less often than that).
            float trackH = ShelfBottom - ShelfTop, h = Math.Max(8, trackH / games.Count), barY = ShelfTop + (trackH - h) * at / (games.Count - 1);
            using (var track = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
            using (var trackPath = PanelArt.Rounded(new RectangleF(ShelfBarX, ShelfTop, 3, trackH), 1.5f)) g.FillPath(track, trackPath);
            using (var thumb = PanelArt.Rounded(new RectangleF(ShelfBarX, barY, 3, h), 1.5f)) g.FillPath(Brushes.White, thumb);
        }
        c.ShelfBandTop = bandTop; c.ShelfBandBottom = bandTop + bandH;

        Band(g, ShelfLeft, bandTop, ShelfRight - ShelfLeft, bandH);
        g.DrawImage(ShelfArt(e).KeyIcon, new RectangleF(ShelfLeft + 5, bandTop + 5, 26, 26));
        Name(g, DisplayName(e), new RectangleF(ShelfLeft + 37, sub == null ? bandTop + (bandH - 19) / 2 : bandTop + 1, ShelfRight - ShelfLeft - 42, 19), 14, Color.White);
        if (sub != null) Line(g, sub, new RectangleF(ShelfLeft + 37, bandTop + 19, ShelfRight - ShelfLeft - 42, 15), 11, Color.White);
    }

    private static void Band(Graphics g, float x, float y, float w, float h)
    {
        using var fill = new SolidBrush(Color.FromArgb(30, 255, 255, 255));
        using var path = PanelArt.Rounded(new RectangleF(x, y, w, h), 9);
        g.FillPath(fill, path);
    }

    /// <summary>A game above or below the chosen one: its small icon and name, in grey.</summary>
    private void Row(Graphics g, GameEntry e, RectangleF r, bool near)
    {
        const float s = 12;
        var icon = ShelfArt(e).KeyIcon;
        {
            using var attrs = new ImageAttributes();
            attrs.SetColorMatrix(new ColorMatrix { Matrix33 = 0.6f });
            g.DrawImage(icon, Rectangle.Round(new RectangleF(r.X, r.Y + (r.Height - s) / 2, s, s)), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
        }
        Line(g, DisplayName(e), new RectangleF(r.X + s + 6, r.Y, r.Width - s - 6, r.Height), 11, near ? ShelfDim : ShelfFaint, semibold: true);
    }

    /// <summary>A name at <paramref name="size"/> pixels, smaller (down to 11) when long, then cut off with "…".</summary>
    private static void Name(Graphics g, string text, RectangleF r, float size, Color color)
    {
        using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        for (; size > 11; size -= 1)
        {
            using var probe = new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel);
            if (g.MeasureString(text, probe, new SizeF(10000, 100), fmt).Width <= r.Width) break;
        }
        Line(g, text, r, size, color, semibold: true);
    }

    private static void Line(Graphics g, string text, RectangleF r, float size, Color color, bool semibold = false)
    {
        using var f = new Font(semibold ? "Segoe UI Semibold" : "Segoe UI", size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var b = new SolidBrush(color);
        using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, b, r, fmt);
    }
}

internal sealed partial class Plugin
{
    /// <summary>"Lunar" for Lunar Client; other editions as they are (Java, Bedrock).</summary>
    private static string ShortEdition(string edition) => edition == "Lunar Client" ? "Lunar" : edition;

    /// <summary>How long the game has been running: "42m", "1h 05m".</summary>
    private static string PlayTime(RunningGame g)
    {
        var t = DateTime.Now - g.Started;
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{(int)t.TotalMinutes}m";
    }

    /// <summary>The status line while a game runs: the playtime, after the edition for a game installed more than once ("Lunar · 1h 05m").</summary>
    private static string PlayingStatus(RunningGame g) =>
        g.Entry.Edition is { } ed ? $"{ShortEdition(ed)} · {PlayTime(g)}" : $"Playing · {PlayTime(g)}";
}

internal sealed partial class Plugin
{
    private readonly Dictionary<string, string> _smallIcons = new();

    /// <summary>The Choose games window: a small icon of every game, as on the dial (sent once it asks for them).</summary>
    private async Task SendGameIcons(Ctx c)
    {
        var icons = new JsonObject();
        foreach (var e in _library.Entries.Where(e => !G.HiddenGames.Contains(e.Id)))
        {
            if (!_smallIcons.TryGetValue(e.Id, out var url))
                try
                {
                    using var small = ArtworkService.Cover(ShelfArt(e).KeyIcon, 40, 40);
                    _smallIcons[e.Id] = url = ArtworkService.DataUrl(small);
                }
                catch (Exception ex) { SettingsStore.Log("game icon: " + ex.Message); continue; }
            icons[e.Id] = url;
        }
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
            ["payload"] = new JsonObject { ["gameIcons"] = icons },
        });
    }
}
