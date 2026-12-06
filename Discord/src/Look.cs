using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace DiscordControl;

/// <summary>
/// The Look window: the dial as it would look with the settings being tried there, in a few situations, on your own touch
/// strip background (Panel) or on black (Full). Nothing changes on the dial until Apply.
/// </summary>
internal static partial class Program
{
    /// <summary>Canvases are drawn this many times larger (2 for the sharp pictures in the Look editor; the dial itself is 200x100).</summary>
    private static int CanvasScale = 1;

    /// <summary>Who seems to talk in the preview, so the speaking color shows.</summary>
    private static string? _previewTalker;

    private static JsonArray LookPreviews(Ctx c, JsonObject draft)
    {
        var settings = (JsonObject)c.Settings.DeepClone();
        foreach (var (key, value) in draft)
            if (Fields.Contains(key) && value is JsonValue) settings[key] = value.DeepClone();
        // A size tried here wins over "All dials" for the preview.
        if (draft["size"] != null) settings["sizeAt"] = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000).ToString();
        var t = new Ctx { Id = c.Id + "#look", Action = c.Action, Encoder = true, Settings = settings };
        var list = new JsonArray();
        void Add(string group, string title, string url) => list.Add(new JsonObject { ["group"] = group, ["title"] = title, ["image"] = OnBackground(t, url) });
        CanvasScale = 2;
        try
        {
            if (!UsesKeybinds && DiscordRpc.Connected && DiscordRpc.ChannelId != null)
            {
                _previewTalker = DiscordRpc.Members.FirstOrDefault(m => !m.Muted && !m.SelfMute)?.Id ?? DiscordRpc.UserId;
                Add("call", "Your call now", CallCanvas(t, null));
            }
            // In no call: exactly what your dial shows then, with the calls you chose (or all your servers when you chose none).
            int n = SelectedCalls(t).Count;
            Add("lobby", ChosenCalls(t).Count == 0 ? "All your servers" : n == 1 ? "Your call" : $"Your {n} calls", LobbyCanvas(t, null));
        }
        finally { CanvasScale = 1; _previewTalker = null; }
        return list;
    }

    /// <summary>A dial picture on what is behind it: your touch strip background under the first dial (Panel), or black (Full).</summary>
    private static string OnBackground(Ctx t, string url)
    {
        using var dial = new Bitmap(new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])));
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (PanelSize(t))
            {
                if (RealStrip() is { } strip) g.DrawImage(strip, new Rectangle(0, 0, 400, 200), new Rectangle(0, 0, 200, 100), GraphicsUnit.Pixel);
                else { g.ScaleTransform(2, 2); PanelBackdrop(g, new[] { OnePanel }); g.ResetTransform(); }
            }
            g.DrawImage(dial, new Rectangle(0, 0, 400, 200));
        }
        return DataUrl(bmp);
    }
}
