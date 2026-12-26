using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Your touch strip background, read from the Stream Deck profile that holds a dial of this plugin: 200x100 per dial, so
/// 800x100 on a Stream Deck + and 1200x100 on a Stream Deck + XL. Looked up again every minute.
/// Shared by the plugins whose Look window shows a dial on your own background (linked into their projects).
/// </summary>
internal static class TouchStrip
{
    private const string PlusXl = "20GBX9901";

    /// <summary>Where Stream Deck keeps the profiles (tests point it elsewhere).</summary>
    public static string ProfilesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "ProfilesV3");

    public static Action<string> Log = _ => { };

    private sealed record Strip(Bitmap Image, Bitmap Seam, int Dials);
    private static readonly Dictionary<(string Uuid, bool Far), (DateTime At, Strip? Strip)> Known = new();

    /// <summary>Draws the background behind dial <paramref name="column"/> (0 is the left one); false when there is none.</summary>
    public static bool Draw(Graphics g, Rectangle to, string uuid, int column)
    {
        lock (Known)
        {
            if (Find(uuid, column) is not { } strip) return false;
            g.DrawImage(strip.Image, to, new Rectangle(Math.Clamp(column, 0, strip.Dials - 1) * 200, 0, 200, 100), GraphicsUnit.Pixel);
            return true;
        }
    }

    /// <summary>
    /// The piece between the first two dials (x 188-212), 24x100: the right edge of one panel, the rim between the dials and
    /// the left edge of the next. Drawn between two tiles on one dial, it makes one panel look like two. Null without a background.
    /// </summary>
    public static Bitmap? Seam(string uuid)
    {
        lock (Known) return Find(uuid, 0)?.Seam;
    }

    /// <summary>The background of a profile with an action whose UUID starts with <paramref name="uuid"/>. Dial 5 and 6 only
    /// exist on a + XL, so for those a profile of that device goes first.</summary>
    private static Strip? Find(string uuid, int column)
    {
        var key = (uuid, column >= 4);
        if (Known.TryGetValue(key, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(1)) return known.Strip;
        var strip = known.Strip;
        try
        {
            (string File, int Dials)? best = null;
            foreach (var profile in Directory.Exists(ProfilesRoot) ? Directory.GetDirectories(ProfilesRoot, "*.sdProfile") : Array.Empty<string>())
            {
                var manifest = Path.Combine(profile, "manifest.json");
                if (!File.Exists(manifest)) continue;
                var json = JsonNode.Parse(File.ReadAllText(manifest));
                if (json?["Backgrounds"]?["Encoder"]?.GetValue<string>() is not { Length: > 0 } rel) continue;
                var pages = Path.Combine(profile, "Profiles");
                if (!Directory.Exists(pages) || !Directory.GetFiles(pages, "manifest.json", SearchOption.AllDirectories)
                    .Any(f => File.ReadAllText(f).Contains(uuid))) continue;
                var file = Path.Combine(profile, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(file)) continue;
                int dials = (string?)json["Device"]?["Model"] == PlusXl ? 6 : 4;
                best ??= (file, dials);
                if (dials <= column) continue;
                best = (file, dials);
                break;
            }
            if (best is { } found) strip = Load(found.File, found.Dials);
        }
        catch (Exception e) { Log("touch strip: " + e.Message); }
        Known[key] = (DateTime.UtcNow, strip);
        return strip;
    }

    private static Strip Load(string file, int dials)
    {
        using var original = new Bitmap(new MemoryStream(File.ReadAllBytes(file)));
        float sx = original.Width / (dials * 200f), sy = original.Height / 100f;
        Bitmap Piece(int x, int width)
        {
            var piece = new Bitmap(width, 100, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(piece);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(original, new Rectangle(0, 0, width, 100), new RectangleF(x * sx, 0, width * sx, 100 * sy), GraphicsUnit.Pixel);
            return piece;
        }
        return new Strip(Piece(0, dials * 200), Piece(188, 24), dials);
    }
}
