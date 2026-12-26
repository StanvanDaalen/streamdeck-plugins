using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using GameVolume;

namespace ScarlettSwitch;

/// <summary>
/// The Look window (look.html, shared with Volume &amp; Launcher): the dial as it would look with the settings being
/// tried there, with headphones, with speakers and offline, on your own touch strip background (Size Panel) or on
/// black (Full). Nothing changes on the dial until Apply. The previews come from the dial's own drawing code: what it
/// would send to Stream Deck is caught (see <see cref="Captured"/>) and painted by <see cref="LayoutPainter"/>.
/// </summary>
internal sealed partial class Plugin
{
    /// <summary>The settings the Look window may try; anything else in a draft is ignored.</summary>
    private static readonly HashSet<string> LookFields = new()
    {
        "look", "pictureLayout", "glow", "glowLevel", "ring", "titleMode", "customTitle", "size",
    };

    private sealed class Capture
    {
        public string? Layout;
        public readonly Dictionary<string, JsonNode?> Items = new();
    }

    private readonly Dictionary<string, Capture> _captures = new();

    /// <summary>A message for a preview dial is kept here instead of going to Stream Deck.</summary>
    private bool Captured(JsonObject msg)
    {
        if (msg["context"]?.GetValue<string>() is not { } id || !_captures.TryGetValue(id, out var cap)) return false;
        switch (msg["event"]?.GetValue<string>())
        {
            case "setFeedbackLayout": cap.Layout = msg["payload"]?["layout"]?.GetValue<string>(); cap.Items.Clear(); break;
            case "setFeedback":
                if (msg["payload"] is JsonObject p)
                    foreach (var (k, v) in p)
                    {
                        if (cap.Items.GetValueOrDefault(k) is JsonObject old && v is JsonObject now)
                            foreach (var (pk, pv) in now) old[pk] = pv?.DeepClone();
                        else cap.Items[k] = v?.DeepClone();
                    }
                break;
        }
        return true;
    }

    private async Task<JsonArray> LookPreviews(Ctx c, JsonObject draft)
    {
        var settings = (JsonObject)c.Settings.DeepClone();
        foreach (var (key, value) in draft)
            if (LookFields.Contains(key) && value is JsonValue) settings[key] = value.DeepClone();
        // A size tried here wins over "All dials" for the preview.
        if (draft["size"] != null) settings[DialSize.AtKey] = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000).ToString();

        var list = new JsonArray();
        async Task Add(string title, bool ready, bool hp, float up = 0)
        {
            var t = new Ctx { Id = c.Id + "#look", Action = c.Action, Encoder = true, Settings = (JsonObject)settings.DeepClone(), Column = c.Column, Preview = (ready, hp), Up = up };
            var cap = _captures[t.Id] = new Capture();
            try { await RenderAsync(t); }
            catch (Exception e) { SettingsStore.Log("look preview: " + e.Message); }
            finally { _captures.Remove(t.Id); }
            if (cap.Layout == null) return;
            try
            {
                using var dial = LayoutPainter.Paint(PluginDir, cap.Layout, cap.Items);
                list.Add(new JsonObject { ["title"] = title, ["image"] = OnBackground(t, dial) });
            }
            catch (Exception e) { SettingsStore.Log("look preview: " + e.Message); }
        }

        await Add("Headphones", true, true);
        await Add("Speakers", true, false);
        // Tiles slide up while you turn the volume: show that too.
        var probe = new Ctx { Id = "", Action = "", Settings = settings };
        if (TilesShown(probe)) await Add("Turning the volume", true, true, 1);
        await Add("Offline", false, true);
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
            if (InPanel(t))
            {
                if (!TouchStrip.Draw(g, new Rectangle(0, 0, 400, 200), "com.stan.scarlett.", t.Column))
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
        return ArtworkService.DataUrl(bmp);
    }
}
