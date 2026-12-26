using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using Windows.Media;
using GameVolume;

namespace StanSpotify;

/// <summary>
/// The Look window (look.html, shared with Volume &amp; Launcher): the dial as it would look with the settings being
/// tried there, in a few situations, on your own touch strip background (Size Panel) or on black (Full). Nothing
/// changes on the dial until Apply. The previews come from the dial's own <see cref="Draw"/>, painted by the shared
/// <see cref="LayoutPainter"/>.
/// </summary>
internal sealed partial class Plugin
{
    /// <summary>The settings the Look window may try; anything else in a draft is ignored.</summary>
    private static readonly HashSet<string> LookFields = new()
    {
        "look", "accentPlay", "accentTimeline", "accentLogo", "accentLogoColor", "likedMark", "ring", "size",
    };

    /// <summary>Something that plays, for the previews while Spotify plays nothing.</summary>
    private static readonly MediaState SampleTrack = new(true, true, "Song title", "Artist", "imgs/sample-cover.svg",
        TimeSpan.FromSeconds(72), TimeSpan.FromSeconds(214), false, MediaPlaybackAutoRepeatMode.None, true,
        "imgs/sample-backdrop.svg", "imgs/sample-backdrop-dim.svg");

    private async Task<JsonArray> LookPreviews(Ctx c, JsonObject draft)
    {
        var settings = (JsonObject)c.Settings.DeepClone();
        foreach (var (key, value) in draft)
            if (LookFields.Contains(key) && value is JsonValue) settings[key] = value.DeepClone();
        // A size tried here wins over "All dials" for the preview.
        if (draft["size"] != null) settings[DialSize.AtKey] = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000).ToString();
        var t = new Ctx { Id = c.Id + "#look", Action = c.Action, Settings = settings, Column = c.Column };

        // The views are drawn under the gate (the icon cache is shared with the timer), the pictures painted after.
        var drawn = new List<(string Title, string Layout, Dictionary<string, JsonObject> Items)>();
        await WithGate(() =>
        {
            var live = _media.State;
            bool playing = SpotifyMedia.IsRunning && live.HasSession && live.Title.Length > 0;
            var s = playing ? live : SampleTrack;
            int volume = (UsesAppVolume(c) ? _appVolume : SpotifyAudio.Volume()) ?? 60;
            // The liked mark needs the login; then the previews show it, so you see it with the timeline and the volume.
            bool liked = AccountOn && Str(t, "likedMark") != "off";
            void Add(string title, View v) { var (layout, items) = Draw(t, v); drawn.Add((title, layout, items)); }
            Add("Playing", new View(true, s, s.Position, false, null, false, false));
            if (liked) Add("Liked song", new View(true, s, s.Position, false, null, false, true));
            Add("Turning the volume", new View(true, s, s.Position, true, volume, false, liked));
            Add("Spotify closed", new View(false, MediaState.Empty, TimeSpan.Zero, false, null, false, false));
            return Task.CompletedTask;
        });

        var list = new JsonArray();
        foreach (var (title, layout, items) in drawn)
        {
            try
            {
                using var dial = LayoutPainter.Paint(PluginDir, layout, items.ToDictionary(i => i.Key, i => (JsonNode?)i.Value));
                list.Add(new JsonObject { ["title"] = title, ["image"] = OnBackground(t, dial) });
            }
            catch (Exception e) { Log.Write("look preview: " + e.Message); }
        }
        return list;
    }

    /// <summary>A dial picture on what is behind it: your touch strip background under this dial (Panel), or black (Full).</summary>
    private static string OnBackground(Ctx t, Bitmap dial)
    {
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Black);
            if (DialSize.IsPanel(t.Settings))
            {
                if (!TouchStrip.Draw(g, new Rectangle(0, 0, 400, 200), PlayerAction, t.Column))
                {
                    // No background found: a plain dark panel like the usual one.
                    g.Clear(Color.FromArgb(0x1C, 0x1C, 0x1C));
                    using var panel = PanelArt.Rounded(new RectangleF(PanelArt.X * 2, PanelArt.Y * 2, PanelArt.W * 2, PanelArt.H * 2), PanelArt.Radius * 2);
                    using var fill = new SolidBrush(Color.FromArgb(0x0C, 0x0C, 0x0C));
                    g.FillPath(fill, panel);
                }
            }
            g.DrawImage(dial, new Rectangle(0, 0, 400, 200));
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }
}
