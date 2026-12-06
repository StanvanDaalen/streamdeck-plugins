using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace GameVolume;

/// <summary>
/// How Scarlett Switch and the System Volume dial show a sound device, the same way in both: your own name (else the
/// device's kind or Windows' name), its kind (speakers or headphones), its icon (the default one or your own file) and,
/// in the Picture style, your own logo instead of the large icon. The styles are Picture (the default), Player and
/// Classic; Picture shows the active device, or both side by side ("pictureLayout": "both"). Linked into Scarlett Switch.
/// </summary>
internal static class DeviceLook
{
    /// <summary>"one" (the active device, the default), "both" (headphones left, speakers right; tap a side to switch) or
    /// "tiles" (Scarlett Switch: the two as large squares that slide up while the dial turns).</summary>
    public const string LayoutKey = "pictureLayout";

    /// <summary>The dial's style setting: "picture", "player" or "classic"; anything else gives <paramref name="fallback"/>.</summary>
    public static string Style(string? setting, string fallback = "picture") => setting is "picture" or "player" or "classic" ? setting : fallback;

    public static bool Both(string? layout) => layout == "both";

    public static bool Tiles(string? layout) => layout == "tiles";

    public static string Kind(bool headphones) => headphones ? "Headphones" : "Speakers";

    private static readonly Bitmap HeadphonesGlyph = Glyphs.Headphones(96, Color.White), SpeakersGlyph = Glyphs.Speakers(96, Color.White);

    /// <summary>The default icon, in white.</summary>
    public static Bitmap Glyph(bool headphones) => headphones ? HeadphonesGlyph : SpeakersGlyph;

    /// <summary>A file path when the file is there, else null.</summary>
    public static string? Existing(string? path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;

    /// <summary>The icon to draw: your own file, else the white speakers or headphones.</summary>
    public static Bitmap Icon(ArtworkService art, bool headphones, string? iconFile) =>
        (Existing(iconFile) is { } f ? art.ForFile(f)?.KeyIcon : null) ?? Glyph(headphones);

    /// <summary>The Classic style's icon (64 x 64 on the dial): your own file, else the speakers or headphones (dim when off).</summary>
    public static Art ClassicArt(ArtworkService art, bool headphones, bool bright, string? iconFile)
    {
        if (bright && Existing(iconFile) is { } f && art.ForFile(f) is { } own) return own;
        var color = bright ? Color.White : Color.FromArgb(0x77, 0x77, 0x77);
        return art.ForGlyph($"device:{(headphones ? "hp" : "sp")}:{bright}", () => headphones ? Glyphs.Headphones(96, color) : Glyphs.Speakers(96, color));
    }

    private static readonly Dictionary<string, string> Covers = new();

    /// <summary>
    /// The device's icon on a dark rounded tile, like album art: the Player style's picture, and the small picture next to
    /// Icon in the settings. Dim when the device is off or missing.
    /// </summary>
    public static string Cover(ArtworkService art, bool headphones, bool bright, string? iconFile)
    {
        var file = Existing(iconFile);
        var key = $"{headphones}|{bright}|{file}|{(file != null ? File.GetLastWriteTimeUtc(file).Ticks : 0)}";
        lock (Covers) if (Covers.TryGetValue(key, out var hit)) return hit;
        using var bmp = new Bitmap(96, 96, PixelFormat.Format32bppArgb);
        using (var g = ArtworkService.HighQuality(bmp))
        {
            using var tile = PanelArt.Rounded(new RectangleF(0, 0, 96, 96), 12);
            using var fill = new SolidBrush(Color.FromArgb(0x2E, 0x2E, 0x2E));
            g.FillPath(fill, tile);
            var icon = (file != null ? art.ForFile(file)?.KeyIcon : null) ?? Glyph(headphones);
            using var attrs = new ImageAttributes();
            attrs.SetColorMatrix(new ColorMatrix { Matrix33 = bright ? 1f : 0.45f });
            g.DrawImage(icon, new Rectangle(18, 18, 60, 60), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
        }
        var url = ArtworkService.DataUrl(bmp);
        lock (Covers) { if (Covers.Count > 64) Covers.Clear(); Covers[key] = url; }
        return url;
    }

    private static readonly Dictionary<string, string?> LogoThumbs = new();

    /// <summary>The small picture next to Logo in the settings: the logo in white, as the dial shows it; null when there is
    /// no logo or the file can't be read.</summary>
    public static string? LogoThumb(string? logoFile)
    {
        if (Existing(logoFile) is not { } file) return null;
        var key = $"{file}|{File.GetLastWriteTimeUtc(file).Ticks}";
        lock (LogoThumbs) if (LogoThumbs.TryGetValue(key, out var hit)) return hit;
        var url = PictureArt.LogoThumb(file);
        lock (LogoThumbs) { if (LogoThumbs.Count > 32) LogoThumbs.Clear(); LogoThumbs[key] = url; }
        return url;
    }

    /// <summary>The Picture style for one device: its icon large and faint at the right, or your logo, in the glow.</summary>
    public static string Picture(ArtworkService art, string key, bool headphones, string? iconFile, string? logoFile, Color? glow, bool dim, float level) =>
        PictureArt.Backdrop($"{key}|{headphones}|{Existing(iconFile)}", Icon(art, headphones, iconFile), Existing(logoFile), glow, dim, level);

    /// <summary>A device on one side of the split Picture; null for a side without a device.</summary>
    public sealed record SideInfo(bool Headphones, string? IconFile, string? LogoFile);

    /// <summary>The split Picture: headphones left, speakers right; <paramref name="active"/> 0 left, 1 right, -1 neither.</summary>
    public static string Split(ArtworkService art, string key, SideInfo? left, SideInfo? right, int active, Color? glow, bool dim, float level, bool full = false, string? ring = null)
    {
        // A side without a device still shows its default icon (headphones left, speakers right).
        PictureArt.Side Side(SideInfo? s, bool headphones) => s == null ? new PictureArt.Side(Glyph(headphones), null) : new PictureArt.Side(Icon(art, s.Headphones, s.IconFile), Existing(s.LogoFile));
        var id = $"{key}|{Existing(left?.IconFile)}|{Existing(right?.IconFile)}|{left != null}|{right != null}";
        return PictureArt.Split(id, Side(left, true), Side(right, false), active, glow, dim, level, full, ring);
    }

    /// <summary>The Tiles picture: headphones left, speakers right, with their names; <paramref name="up"/> 0 at rest, 1 while turning.</summary>
    public static string Tiles(ArtworkService art, string key, SideInfo left, SideInfo right, string leftName, string rightName, int active, Color? glow, bool dim, float level, bool full, float up, Bitmap? seam = null, string? ring = null)
    {
        var id = $"{key}|{Existing(left.IconFile)}|{Existing(right.IconFile)}";
        return PictureArt.Tiles(id, new PictureArt.Side(Icon(art, left.Headphones, left.IconFile), Existing(left.LogoFile)),
            new PictureArt.Side(Icon(art, right.Headphones, right.IconFile), Existing(right.LogoFile)), leftName, rightName, active, glow, dim, level, full, up, seam, ring);
    }
}
