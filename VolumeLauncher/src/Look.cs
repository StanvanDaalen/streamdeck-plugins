using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// The Look window of the Game Volume dial: the dial as it would look with the settings being tried there, in a few
/// situations, on your own touch strip background (Panel) or on black (Full). Nothing changes on the dial until Apply.
/// Built like Discord Control's Look window.
/// </summary>
internal sealed partial class Plugin
{
    private static readonly string[] LookFields = { "titleMode", "customTitle", "display", "theme", "size" };

    private JsonArray LookPreviews(Ctx c, JsonObject draft)
    {
        var settings = (JsonObject)c.Settings.DeepClone();
        foreach (var (key, value) in draft)
            if (LookFields.Contains(key) && value is JsonValue) settings[key] = value.DeepClone();
        // A size tried here wins over "All dials" for the preview.
        if (draft["size"] != null) settings[DialSize.AtKey] = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000).ToString();
        var t = new Ctx { Id = c.Id + "#look", Action = c.Action, Encoder = true, Settings = settings, Column = c.Column };

        var list = new JsonArray();
        void Add(string title, Bitmap dial) { using (dial) list.Add(new JsonObject { ["title"] = title, ["image"] = OnBackground(t, dial) }); }

        var running = DialGame(c);
        var fixedGame = FixedEntry(c);
        var entry = running?.Entry ?? fixedGame
            ?? (G.LastGameId is { } last ? _library.Entries.FirstOrDefault(e => e.Id == last) : null)
            ?? _library.Entries.FirstOrDefault();
        var art = running != null ? _art.ForGame(running) : entry != null ? _art.ForGame(AsGame(entry)) : _art.NoGame;
        var name = entry != null ? DisplayName(entry) : "Game";
        int level = 64;
        if (running != null && SessionsFor(c) is { Count: > 0 } sessions) level = (int)Math.Round((AudioSessions.Volume(sessions) ?? 0.64f) * 100f);

        bool themed = Str(t, "theme", "standard") == "game";
        var color = themed ? art.Accent : Standard;
        Add(name, GameDialPicture(t, art, Title(t, name), $"{level}%", level, Standard, color));
        Add("Muted", GameDialPicture(t, art, Title(t, name), "Mute", level, Standard, MutedBar));
        if (fixedGame != null) Add("Game closed", GameDialPicture(t, art, Title(t, name), "", 0, Dim, color));
        else Add("No game", GameDialPicture(t, _art.NoGame, "No game", "", 0, Dim, color));
        return list;
    }

    private static string Title(Ctx t, string name) =>
        Str(t, "titleMode", "app") == "custom" && Str(t, "customTitle", "").Trim() is { Length: > 0 } custom ? custom : name;

    private static RunningGame AsGame(GameEntry e) => new()
    {
        Entry = e, Window = IntPtr.Zero, ExePath = e.ExactExe ?? GameLibrary.GuessExe(e), Pids = new(), Started = DateTime.Now,
    };

    /// <summary>The Game Volume dial as RenderDial draws it (Classic look), for one situation.</summary>
    internal static Bitmap GameDialPicture(Ctx t, Art art, string title, string value, int bar, string titleColor, string barColor)
    {
        bool background = Str(t, "display", "icon") == "background";
        var items = new Dictionary<string, JsonNode?>
        {
            ["title"] = new JsonObject { ["value"] = title, ["color"] = titleColor },
            ["value"] = new JsonObject { ["value"] = value, ["color"] = Standard },
            ["indicator"] = new JsonObject { ["value"] = bar, ["bar_fill_c"] = barColor },
        };
        if (background) items["background"] = InPanel(t) ? PanelArt.Cut(art.BackgroundUrl, FullScreen, PluginDir) : art.BackgroundUrl;
        else { items["icon"] = art.IconUrl; items["base"] = Base(t); }
        return LayoutPainter.Paint(PluginDir, background ? "layouts/background.json" : "layouts/icon.json", items);
    }

    /// <summary>A dial picture on what is behind it: your touch strip background under this dial (Panel), or black (Full).</summary>
    internal static string OnBackground(Ctx t, Bitmap dial)
    {
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Black);
            if (InPanel(t))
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
        return ArtworkService.DataUrl(bmp);
    }

    internal static string ProfilesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "ProfilesV3");
    private static Bitmap? _strip;
    private static DateTime _stripChecked;

    /// <summary>The touch strip background (800x100) of the profile with a Volume &amp; Launcher dial; looked up again every minute.</summary>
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
                    .Any(f => File.ReadAllText(f).Contains(GameAction))) continue;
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
        catch (Exception e) { SettingsStore.Log("touch strip: " + e.Message); }
        return _strip;
    }
}
