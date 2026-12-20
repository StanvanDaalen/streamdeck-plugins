using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using GameVolume;

namespace PS5Plugin;

/// <summary>
/// The Look window (look.html, shared with Volume &amp; Launcher): the dial as it would look with the settings being
/// tried there, with the console on, off and with OBS closed, on your own touch strip background (Size Panel) or on
/// black (Full). Nothing changes on the dial until Apply. The previews come from the dial's own <see cref="Render"/>:
/// what it would send to Stream Deck is caught (see <see cref="Captured"/>) and painted by <see cref="LayoutPainter"/>.
/// </summary>
internal static partial class Program
{
    /// <summary>The settings the Look window may try; anything else in a draft is ignored.</summary>
    private static readonly HashSet<string> LookFields = new() { "look", "ring", "glow", "accentBar", "accentLogo", "title", "size" };

    /// <summary>The folder with layouts/ (the exe may sit in a folder below it).</summary>
    private static readonly string PluginDir =
        Directory.Exists(Path.Combine(AppContext.BaseDirectory, "layouts")) ? AppContext.BaseDirectory : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));

    private sealed class Capture
    {
        public string? Layout;
        public readonly Dictionary<string, JsonNode?> Items = new();
    }

    private static readonly Dictionary<string, Capture> Captures = new();

    /// <summary>A message for a preview dial is kept here instead of going to Stream Deck.</summary>
    private static bool Captured(JsonObject msg)
    {
        if (msg["context"]?.GetValue<string>() is not { } id || !Captures.TryGetValue(id, out var cap)) return false;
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

    private static async Task<JsonArray> LookPreviews(Ctx c, JsonObject draft)
    {
        var settings = (JsonObject)c.Settings.DeepClone();
        foreach (var (key, value) in draft)
            if (LookFields.Contains(key) && value is JsonValue) settings[key] = value.DeepClone();
        // A size tried here wins over "All dials" for the preview.
        if (draft["size"] != null) settings[DialSize.AtKey] = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000).ToString();

        var list = new JsonArray();
        foreach (var (title, state) in new[] { ("Console on", Ps5State.On), ("Console off", Ps5State.Off), ("OBS closed", Ps5State.ObsClosed) })
        {
            var t = new Ctx { Id = c.Id + "#look", Settings = (JsonObject)settings.DeepClone(), Column = c.Column, SdTitle = c.SdTitle, Preview = state };
            var cap = Captures[t.Id] = new Capture();
            try { await Render(t); }
            catch (Exception e) { Log.Write("look preview: " + e.Message); }
            finally { Captures.Remove(t.Id); }
            if (cap.Layout == null) continue;
            try
            {
                using var dial = LayoutPainter.Paint(PluginDir, cap.Layout, cap.Items);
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
                if (TouchStrip() is { } strip)
                    g.DrawImage(strip, new Rectangle(0, 0, 400, 200), new Rectangle(Math.Clamp(t.Column, 0, 3) * 200, 0, 200, 100), GraphicsUnit.Pixel);
                else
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
        return Art.DataUrl(bmp);
    }

    private static readonly string ProfilesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "ProfilesV3");
    private static Bitmap? _strip;
    private static DateTime _stripChecked;

    /// <summary>The touch strip background (800x100) of the profile with a Console Volume dial; looked up again every minute.</summary>
    private static Bitmap? TouchStrip()
    {
        if (DateTime.UtcNow - _stripChecked < TimeSpan.FromMinutes(1)) return _strip;
        _stripChecked = DateTime.UtcNow;
        try
        {
            foreach (var profile in Directory.Exists(ProfilesRoot) ? Directory.GetDirectories(ProfilesRoot, "*.sdProfile") : Array.Empty<string>())
            {
                var manifest = Path.Combine(profile, "manifest.json");
                if (!File.Exists(manifest)) continue;
                if (JsonNode.Parse(File.ReadAllText(manifest))?["Backgrounds"]?["Encoder"]?.GetValue<string>() is not { Length: > 0 } rel) continue;
                var pages = Path.Combine(profile, "Profiles");
                if (!Directory.Exists(pages) || !Directory.GetFiles(pages, "manifest.json", SearchOption.AllDirectories)
                    .Any(f => File.ReadAllText(f).Contains("com.stan.ps5."))) continue;
                var file = Path.Combine(profile, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(file)) continue;
                using var original = new Bitmap(new MemoryStream(File.ReadAllBytes(file)));
                var strip = new Bitmap(800, 100, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(strip))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(original, new Rectangle(0, 0, 800, 100));
                }
                _strip?.Dispose();
                return _strip = strip;
            }
        }
        catch (Exception e) { Log.Write("touch strip: " + e.Message); }
        return _strip;
    }
}
