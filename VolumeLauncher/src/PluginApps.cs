using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>One tile of the app row. <see cref="Id"/> is also how the settings store it.</summary>
internal sealed record AppTile(string Id, string Name, string? Color, string Url);

/// <summary>
/// App Volume of a browser while nothing plays (Look → Not playing → Apps): your streaming apps next to each other, to turn
/// through and open. The tile Series shows your series on the same dial, as Continue Watching does; WatchKeys draws and
/// steers those, holding goes back. As soon as something plays the dial is the usual player again.
/// </summary>
internal sealed partial class Plugin
{
    private const string SeriesTile = "series", AppsLayout = "layouts/watch.json";
    // The same in pi.html comes from here (TilesForPi).
    private const string DefaultTiles = "series|youtube|paramount|hbomax|disney|twitch";
    private const int AppsShown = 6;

    private static readonly AppTile[] AllTiles = new[]
    {
        new AppTile(SeriesTile, "Series", null, ""), Service("youtube"), Service("netflix"), Service("hbomax"), Service("paramount"), Service("disney"),
        new AppTile("twitch", "Twitch", "#9146FF", WatchHistory.Start("twitch")!), Service("prime"), Service("appletv"),
    }.Concat(StreamingServices.All.Where(s => s.Id is not ("youtube" or "netflix" or "hbomax" or "paramount" or "disney" or "prime" or "appletv")).Select(s => Service(s.Id))).Concat(MoreServices.TilesOnly).ToArray();

    private static AppTile Service(string id)
    {
        var s = StreamingServices.All.First(x => x.Id == id);
        return new AppTile(id, s.Name, s.Color, WatchHistory.Start(id)!);
    }

    /// <summary>"youtube", or a website of your own: "web:name:address", both escaped. Null when that is no web page.</summary>
    internal static AppTile? ParseTile(string id)
    {
        if (!id.StartsWith("web:", StringComparison.Ordinal)) return AllTiles.FirstOrDefault(t => t.Id == id);
        var parts = id.Split(':');
        if (parts.Length != 3) return null;
        var url = Uri.UnescapeDataString(parts[2]);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return null; // never a program or file
        var name = Uri.UnescapeDataString(parts[1]).Trim();
        return new AppTile(id, name.Length > 0 ? name : u.Host, null, u.AbsoluteUri);
    }

    private static List<AppTile> TilesOf(Ctx c)
    {
        var tiles = Str(c, "appTiles", DefaultTiles).Split('|').Distinct().Select(ParseTile).OfType<AppTile>().ToList();
        foreach (var t in tiles) WatchHistory.Tiles[t.Id] = true;
        return tiles.Count > 0 ? tiles : DefaultTiles.Split('|').Select(ParseTile).OfType<AppTile>().ToList();
    }

    private static JsonObject TilesForPi(Ctx c) => new()
    {
        ["chosen"] = string.Join('|', TilesOf(c).Select(t => t.Id)),
        ["all"] = new JsonArray(AllTiles.Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["name"] = t.Name, ["color"] = t.Color, ["host"] = BrowserTabs.HostOf(t.Url) }).ToArray()),
    };

    /// <summary>The sites open in this browser now, to add one: only their address without the page.</summary>
    private async Task SendOpenSites(Ctx c)
    {
        var app = Str(c, "app", "");
        var hosts = StreamingServices.IsBrowser(app)
            ? await Task.Run(() => BrowserTabs.ActivePages(app).Select(p => BrowserTabs.HostOf(p.Url)).OfType<string>().Where(h => h.Contains('.')).Distinct().ToArray()) : [];
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action,
            ["payload"] = new JsonObject { ["openSites"] = new JsonArray(hosts.Select(h => (JsonNode)h).ToArray()) },
        });
    }

    /// <summary>The tile it stands on: the first again after a while without turning.</summary>
    private static AppTile TileOf(Ctx c)
    {
        var tiles = TilesOf(c);
        return DateTime.UtcNow < c.TileUntil ? tiles.FirstOrDefault(t => t.Id == c.Tile) ?? tiles[0] : tiles[0];
    }

    // ---------- when ----------

    /// <summary>The row instead of the usual look: nothing plays (or it is paused for ten minutes), or you asked for it.</summary>
    private bool AppsMode(Ctx c)
    {
        if (c.Action != AppAction || c.Guest || !StreamingServices.IsBrowser(Str(c, "app", ""))) return false;
        if (c.Preview is { } look) return look.Media == null && IdleStyle(c) == "apps";
        if (Browsing(c)) return true;
        if (IdleStyle(c) != "apps") return false;
        var media = MediaFor(c);
        return media == null || !media.Playing && DateTime.UtcNow - PausedSince(Str(c, "app", ""), media) > PausedLong;
    }

    private static readonly TimeSpan PausedLong = SettingsStore.Testing ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(10);

    // Per app, not per dial: another page of the Stream Deck does not start the ten minutes again.
    private readonly Dictionary<string, (string What, double At, DateTime Since)> _paused = new(StringComparer.OrdinalIgnoreCase);

    private DateTime PausedSince(string app, MediaInfo m)
    {
        var what = m.Title + "|" + m.Artist;
        if (!_paused.TryGetValue(app, out var p) || p.What != what || Math.Abs(p.At - m.Position.TotalSeconds) > 2)
            _paused[app] = p = (what, m.Position.TotalSeconds, DateTime.UtcNow);
        return p.Since;
    }

    /// <summary>Asked for while something plays: until a while after the last turn, or until something else (or that again) starts.</summary>
    private bool Browsing(Ctx c)
    {
        if (DateTime.UtcNow >= c.BrowseUntil) return false;
        if (!StartedSince(c)) return true;
        c.BrowseUntil = default;
        return false;
    }

    private void RememberPlaying(Ctx c)
    {
        var m = MediaFor(c);
        (c.BrowsePlayed, c.BrowseStopped) = (m == null ? "" : m.Title + "|" + m.Artist, m is not { Playing: true });
    }

    private bool StartedSince(Ctx c)
    {
        if (MediaFor(c) is not { Playing: true } m) { c.BrowseStopped = true; return false; }
        return c.BrowseStopped || m.Title + "|" + m.Artist != c.BrowsePlayed;
    }

    /// <summary>The gesture Show apps: the row over what plays, and back.</summary>
    private async Task BrowseApps(Ctx c)
    {
        if (c.Action != AppAction || c.Guest || !StreamingServices.IsBrowser(Str(c, "app", ""))) return;
        if (Browsing(c)) c.BrowseUntil = default;
        else
        {
            RememberPlaying(c);
            c.BrowseUntil = DateTime.UtcNow.AddSeconds(20);
        }
        await RenderDial(c);
    }

    // ---------- turning and opening ----------

    private async Task TurnApps(Ctx c, int ticks)
    {
        var tiles = TilesOf(c);
        c.Tile = tiles[Math.Clamp(tiles.IndexOf(TileOf(c)) + ticks, 0, tiles.Count - 1)].Id;
        c.TileUntil = DateTime.UtcNow.AddSeconds(20);
        if (DateTime.UtcNow < c.BrowseUntil) c.BrowseUntil = c.TileUntil;
        c.VolumeUntil = default;
        await RenderDial(c);
    }

    private async Task OpenTile(Ctx c)
    {
        var tile = TileOf(c);
        if (tile.Id == SeriesTile) { await ShowSeries(c); return; }
        if (c.Overlay != null && DateTime.UtcNow < c.OverlayUntil) return; // a second press while it opens
        c.Tile = tile.Id;
        c.TileUntil = DateTime.UtcNow.AddSeconds(20);
        if (Browsing(c)) c.BrowseUntil = DateTime.UtcNow.AddMinutes(1); // until the new one plays
        bool vpn = WatchKeys.NeedsVpn(tile.Id);
        c.Overlay = vpn ? "VPN first\u2026" : "Opening\u2026";
        c.OverlayUntil = DateTime.UtcNow.AddSeconds(vpn ? 90 : 3);
        await RenderDial(c);
        OpenApp(tile, Str(c, "app", ""), c.Id, _ =>
        {
            if (vpn) c.OverlayUntil = DateTime.UtcNow.AddSeconds(1);
            return _contexts.GetValueOrDefault(c.Id) == c ? RenderDial(c) : Task.CompletedTask;
        });
    }

    /// <summary>Its tab when it has one open, else its page; <paramref name="done"/> hears whether that worked (inside the gate).</summary>
    private void OpenApp(AppTile tile, string app, string id, Func<bool, Task> done)
    {
        var host = BrowserTabs.HostOf(tile.Url) ?? "";
        var service = StreamingServices.All.FirstOrDefault(s => s.Id == tile.Id);
        // The service on any of its addresses ("play.hbomax.com" and "www.hbomax.com"); a website of your own on its own.
        if (service is { ByAddress: true } && host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        else if (tile.Id is not ("f1tv" or "appletv" or "kpn" or "odido") && service is { ByAddress: false } && host.Split('.') is { Length: > 2 } parts) host = string.Join('.', parts[^2..]);
        // A page of KPN or Odido can be an invoice as well: those only by their address.
        string[] names = tile.Id is "kpn" or "odido" ? [] : service?.TitleNames ?? (tile.Id == "twitch" ? ["Twitch"] : []);
        _ = Task.Run(async () => // finding the tab may take a second, the VPN longer: the dials keep answering
        {
            bool opened = await _watch.OpenTile(tile.Id, tile.Url, app, () => !SettingsStore.Testing && tile.Id is not ("iplayer" or "itvx" or "vrtmax") && BrowserTabs.Show(app, host, names), id);
            await WithGate(() => done(opened));
        });
    }

    // ---------- the tile Series ----------

    /// <summary>From the tile, or at once with the gesture Show series. Holding goes back to where you were: the apps or the player.</summary>
    private async Task ShowSeries(Ctx c)
    {
        if (c.Action != AppAction || c.Series || !StreamingServices.IsBrowser(Str(c, "app", ""))) return;
        bool fromApps = AppsMode(c);
        var settings = new JsonObject { ["look"] = "row", ["now"] = "off", ["click"] = "continue" };
        foreach (var key in new[] { PanelArt.RingKey, DialSize.Key, DialSize.AtKey, DialSize.IdKey, BoldDial.LookKey, BoldDial.ColorKey, "rim" })
            if (c.Settings[key] is { } v) settings[key] = v.DeepClone();
        RememberPlaying(c);
        c.HoldTimer?.Cancel();
        c.Series = true;
        await _watch.Lend(c.Id, settings, async () =>
        {
            LeaveSeries(c);
            c.HoldFired = true; // letting go is no click
            (c.Tile, c.TileUntil) = (SeriesTile, DateTime.UtcNow.AddSeconds(20));
            c.BrowseUntil = fromApps && MediaFor(c) != null ? c.TileUntil : default;
            await RenderDial(c);
        });
    }

    /// <summary>Whether your series stay on the dial; otherwise it is this dial's own again, to be drawn from scratch.</summary>
    private bool SeriesStay(Ctx c)
    {
        bool started = StartedSince(c);
        if (_watch.Lent(c.Id) && !started) return true;
        LeaveSeries(c);
        if (started) c.BrowseUntil = default;
        return false;
    }

    private void LeaveSeries(Ctx c)
    {
        _watch.Return(c.Id);
        c.Series = false;
        (c.Layout, c.LastJson, c.ArtId, c.RingSent, c.RingLayout) = (null, null, null, null, null);
        c.MediaSent.Clear();
    }

    // ---------- drawing ----------

    private async Task RenderApps(Ctx c)
    {
        if (c.Layout != AppsLayout)
        {
            c.Layout = AppsLayout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            c.Motion.Reset();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = AppsLayout } });
        }
        var tiles = TilesOf(c);
        int at = Math.Max(0, tiles.IndexOf(TileOf(c)));
        if (c.Overlay != null && DateTime.UtcNow >= c.OverlayUntil) c.Overlay = null;

        (int Level, bool Muted)? volume = null;
        var sessions = SessionsFor(c);
        bool muted = sessions.Count > 0 && AudioSessions.Muted(sessions);
        if (c.Preview == null && DateTime.UtcNow < c.VolumeUntil)
            volume = ((int)Math.Round((AudioSessions.Volume(sessions) ?? G.AppVolumes.GetValueOrDefault(Str(c, "app", ""), 1f)) * 100), muted);
        string line = c.Overlay ?? (tiles[at].Id == SeriesTile
            ? WatchHistory.ListWithTrackers("", false).Count is > 0 and var n ? $"{n} to continue" : "Nothing watched yet"
            : "Click to open");

        bool panel = InPanel(c);
        var logos = tiles.Select(LogoOf).ToList();
        // The chosen tile stays in view with one next to it, where there is one.
        int first = Math.Clamp(at - AppsShown + 2, 0, Math.Max(0, tiles.Count - AppsShown));
        c.Motion.Aim(at, first, PanelArt.RingColor(Str(c, PanelArt.RingKey, "app"), tiles[at].Color ?? "#FFFFFF"));
        if (c.Preview == null)
            c.Motion.Run(WithGate, async () =>
            {
                if (_contexts.GetValueOrDefault(c.Id) != c || c.Series || c.Layout != AppsLayout) return false;
                await RenderDial(c);
                return true;
            });
        var state = $"{string.Join('|', tiles.Select((t, i) => t.Id + (logos[i] != null)))}#{at}#{line}#{volume}#{muted}#{panel}#{c.Motion.State}";
        if (state == c.LastJson) return;
        c.LastJson = state;
        await SendAsync(new JsonObject
        {
            ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = new JsonObject
            {
                ["backdrop"] = new JsonObject { ["value"] = AppRow(tiles, logos, at, first, c.Motion, line, volume, muted, panel) },
                ["name"] = new JsonObject { ["value"] = "" }, ["below"] = new JsonObject { ["value"] = "" }, ["place"] = new JsonObject { ["value"] = "" },
                ["left"] = new JsonObject { ["value"] = "" }, ["badge"] = new JsonObject { ["opacity"] = 0 }, ["progress"] = new JsonObject { ["opacity"] = 0 },
            },
        });
        // Back to the first tile, the overlay or the volume gone: the dial draws every second or two anyway, this is on time.
        if (volume != null && c.Preview == null)
            _ = Task.Delay(VolumeShown + TimeSpan.FromMilliseconds(60)).ContinueWith(_ => WithGate(() => _contexts.GetValueOrDefault(c.Id) == c ? RenderDial(c) : Task.CompletedTask));
    }

    private static bool OwnIcon(AppTile t) => t.Id is not (SeriesTile or "twitch") && !ServiceLogos.White(t.Id);

    internal static Bitmap? LogoOf(AppTile t) => OwnIcon(t)
        ? BrowserTabs.HostOf(t.Url) is { } host ? ServiceLogos.Site(host, G.EpisodeArt) : null : ServiceLogos.Tile(t.Id, G.EpisodeArt);

    /// <summary>The tiles with a frame around the chosen one, its name and a line below; at most six, then the row moves along.</summary>
    private static string AppRow(List<AppTile> tiles, List<Bitmap?> logos, int at, int first, RowMotion motion, string line, (int Level, bool Muted)? volume, bool muted, bool panel)
    {
        using var b = new Bitmap(400, 200, PixelFormat.Format32bppArgb); // twice the size: sharp on the screen
        using (var g = ArtworkService.HighQuality(b))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(panel ? Color.Transparent : Color.Black);
            // The same edges as the posters of Continue Watching: the panel is x 12-388, y 16-184.
            float x0 = panel ? 24 : 16, y0 = panel ? 30 : 18, size = panel ? 54 : 56, step = (400 - 2 * x0 - size) / (AppsShown - 1);
            int last = Math.Min(tiles.Count, first + AppsShown);
            // While the row moves, tiles come and go at its ends.
            g.SetClip(new RectangleF(x0 - 1, 0, 402 - 2 * x0, 200));
            for (int i = (int)MathF.Floor(motion.First); i < Math.Min(tiles.Count, (int)MathF.Ceiling(motion.First) + AppsShown); i++)
            {
                var r = new RectangleF(x0 + (i - motion.First) * step, y0, size, size);
                using var shape = WatchKeys.Box(r, 10);
                using (var fill = new SolidBrush(ColorTranslator.FromHtml(OwnIcon(tiles[i]) ? "#3A3A3A" : tiles[i].Color ?? "#4A4A4A"))) g.FillPath(fill, shape);
                Logo(g, tiles[i], logos[i], r);
                using var dim = new SolidBrush(Color.FromArgb((int)(125 * (1 - motion.Chosen(i))), 0, 0, 0));
                g.FillPath(dim, shape);
            }
            using (var frame = WatchKeys.Box(new RectangleF(x0 + (motion.At - motion.First) * step + 2, y0 + 2, size - 4, size - 4), 8.5f))
            using (var pen = new Pen(Color.White, 4)) g.DrawPath(pen, frame);
            g.ResetClip();
            motion.DrawRing(g, panel);
            float middle = y0 + size / 2;
            if (first > 0) g.FillPolygon(Brushes.White, new[] { new PointF(x0 - 7, middle), new PointF(x0 - 2, middle - 5), new PointF(x0 - 2, middle + 5) });
            if (last < tiles.Count) g.FillPolygon(Brushes.White, new[] { new PointF(407 - x0, middle), new PointF(402 - x0, middle - 5), new PointF(402 - x0, middle + 5) });

            using var fit = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
            using var right = new StringFormat(fit) { Alignment = StringAlignment.Far };
            using var big = new Font("Segoe UI Semibold", 30, GraphicsUnit.Pixel);
            using var small = new Font("Segoe UI", 24, GraphicsUnit.Pixel);
            using var grey = new SolidBrush(Color.FromArgb((int)(255 * motion.Text), 185, 185, 185));
            using var white = new SolidBrush(Color.FromArgb((int)(255 * motion.Text), Color.White));
            float nameY = panel ? 94 : 88, lineY = panel ? 136 : 140, wide = 400 - 2 * x0;
            if (volume is { } v)
            {
                g.DrawString("Volume", big, Brushes.White, new RectangleF(x0, nameY, wide, 40), fit);
                g.DrawString(v.Muted ? "Mute" : v.Level + "%", big, Brushes.White, new RectangleF(x0, nameY, wide, 40), right);
                using var track = WatchKeys.Box(new RectangleF(x0, lineY + 8, wide, 16), 8);
                using var dark = new SolidBrush(Color.FromArgb(90, 90, 90));
                g.FillPath(dark, track);
                if (v.Level > 0)
                {
                    using var bar = WatchKeys.Box(new RectangleF(x0, lineY + 8, Math.Max(16, wide * v.Level / 100f), 16), 8);
                    g.FillPath(v.Muted ? grey : Brushes.White, bar);
                }
            }
            else
            {
                g.DrawString(tiles[at].Name, big, white, new RectangleF(x0, nameY, wide, 40), fit);
                g.DrawString(line, small, grey, new RectangleF(x0, lineY, wide - (muted ? 60 : 0), 34), fit);
                if (muted) g.DrawString("Mute", small, grey, new RectangleF(x0, lineY, wide, 34), right);
            }
        }
        return ArtworkService.DataUrl(b);
    }

    private static void Logo(Graphics g, AppTile t, Bitmap? logo, RectangleF r)
    {
        // Own drawings, in a box of 54.
        var state = g.Save();
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(r.Width / 54, r.Height / 54);
        if (t.Id == SeriesTile)
        {
            // A screen with a play button, and a second one behind it: more than one.
            using var pen = new Pen(Color.White, 3) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            using var screen = WatchKeys.Box(new RectangleF(10, 19, 34, 23), 4);
            g.DrawPath(pen, screen);
            g.DrawLine(pen, 15, 12, 39, 12);
            g.FillPolygon(Brushes.White, new[] { new PointF(23, 24.5f), new PointF(23, 36.5f), new PointF(33, 30.5f) });
        }
        else if (t.Id == "twitch")
        {
            using var pen = new Pen(Color.White, 3.4f);
            g.DrawPolygon(pen, new[] { new PointF(15, 14), new PointF(40, 14), new PointF(40, 30), new PointF(33, 37), new PointF(27, 37), new PointF(22, 42), new PointF(22, 37), new PointF(15, 37) });
            g.FillRectangle(Brushes.White, 25, 20, 3.4f, 9);
            g.FillRectangle(Brushes.White, 32, 20, 3.4f, 9);
        }
        else if (logo != null)
        {
            lock (logo)
            {
                // A site's own icon: over the whole tile when it has a background, otherwise with some space around it.
                bool own = OwnIcon(t), full = own && ServiceLogos.Full(logo);
                float side = own && !full ? 36 : 54;
                using var shape = WatchKeys.Box(new RectangleF(0, 0, 54, 54), 10);
                if (full) g.SetClip(shape, System.Drawing.Drawing2D.CombineMode.Intersect);
                g.DrawImage(logo, new RectangleF((54 - side) / 2, (54 - side) / 2, side, side));
            }
        }
        else
        {
            using var font = new Font("Segoe UI Semibold", 28, GraphicsUnit.Pixel);
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(t.Name[..1].ToUpperInvariant(), font, Brushes.White, new RectangleF(0, 0, 54, 54), center);
        }
        g.Restore(state);
    }
}
