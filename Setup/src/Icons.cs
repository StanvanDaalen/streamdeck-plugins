using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SetupKey;

/// <summary>The white icons for a setup: from the icon font of Windows, and two drawn here. Keep in step with ICONS in pi.html.</summary>
internal static class Icons
{
    private static readonly Dictionary<string, int> Glyphs = new()
    {
        ["game"] = 0xE7FC, ["tv"] = 0xE7F4, ["music"] = 0xE8D6, ["work"] = 0xE821, ["flag"] = 0xE7C1, ["chat"] = 0xE8BD,
        ["web"] = 0xE774, ["video"] = 0xE714, ["camera"] = 0xE722, ["code"] = 0xE943, ["mail"] = 0xE715, ["calendar"] = 0xE787,
        ["home"] = 0xE80F, ["moon"] = 0xE708, ["star"] = 0xE734, ["heart"] = 0xEB51, ["headphones"] = 0xE7F6, ["folder"] = 0xE8B7,
        ["edit"] = 0xE70F, ["stream"] = 0xE93E,
    };

    /// <summary>The icon to draw. Without a choice: one that fits the name, or the logo of the app when there is just one.</summary>
    public static string Of(SavedSetup s)
    {
        if (s.Icon is "ai" or "desk" or "app" || Glyphs.ContainsKey(s.Icon)) return s.Icon;
        if (s.Pick && s.Windows.Count(w => w.On) == 1) return "app";
        bool Has(string words) => Regex.IsMatch(s.Name, $@"\b({words})", RegexOptions.IgnoreCase);
        return Has("ai\\b|claude|chatgpt|codex") ? "ai" : Has("gam|minecraft|play") ? "game" : Has("serie|film|movie|tv|netflix|watch") ? "tv"
            : Has("stream|twitch|obs|live") ? "stream" : Has("f1|race|racing") ? "flag" : Has("work|werk|office|kantoor") ? "work"
            : Has("music|muziek|spotify") ? "music" : Has("chat|discord|whatsapp") ? "chat" : Has("mail|outlook") ? "mail" : Has("code|dev|program") ? "code"
            : "desk";
    }

    public static void Draw(Graphics g, string icon, float cx, float cy, float size, Color color, SavedSetup? setup)
    {
        if (icon == "app")
        {
            var app = setup?.Windows.FirstOrDefault(w => w.On);
            if (app != null && Logo(app) is { } logo)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                lock (logo) g.DrawImage(logo, cx - size / 2, cy - size / 2, size, size);
                return;
            }
            icon = "desk";
        }
        using var brush = new SolidBrush(color);
        if (icon == "ai")
        {
            Spark(g, brush, cx - size * .08f, cy + size * .06f, size * .46f);
            Spark(g, brush, cx + size * .36f, cy - size * .34f, size * .18f);
            return;
        }
        if (!Glyphs.TryGetValue(icon, out int glyph))
        {
            // Two screens beside each other, like the plugin's own icon.
            var m = g.Transform;
            g.TranslateTransform(cx - size / 2, cy - size / 2);
            Art.Logo(g, size, color);
            g.Transform = m;
            return;
        }
        using var family = Family();
        using var path = new GraphicsPath();
        path.AddString(char.ConvertFromUtf32(glyph), family, 0, size, new PointF(0, 0), StringFormat.GenericTypographic);
        // Centered on what is drawn, not on the box of the letter.
        var box = path.GetBounds();
        using var move = new Matrix();
        move.Translate(cx - box.X - box.Width / 2, cy - box.Y - box.Height / 2);
        path.Transform(move);
        g.FillPath(brush, path);
    }

    private static FontFamily Family()
    {
        foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            try { return new FontFamily(name); } catch (ArgumentException) { }
        return new FontFamily("Segoe UI Symbol");
    }

    private static void Spark(Graphics g, Brush b, float cx, float cy, float r)
    {
        static float Cube(double v) => (float)(v * v * v);
        g.FillPolygon(b, Enumerable.Range(0, 240).Select(i => i / 240.0 * 2 * Math.PI).Select(a => new PointF(cx + r * Cube(Math.Cos(a)), cy + r * Cube(Math.Sin(a)))).ToArray());
    }

    // ---------- logos of apps ----------

    private static readonly Dictionary<string, Bitmap?> Logos = new();
    private static readonly Dictionary<string, string> Urls = new();

    /// <summary>The logo as a picture for the layout window; null when there is none.</summary>
    public static byte[]? LogoPng(SavedWindow w)
    {
        if (Logo(w) is not { } logo) return null;
        using var small = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            lock (logo) g.DrawImage(logo, 0, 0, 64, 64);
        }
        using var ms = new MemoryStream();
        small.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>The logo, small, for the list in the panel; "" when there is none.</summary>
    public static string LogoUrl(SavedWindow w)
    {
        var key = Desk.StartKey(w);
        lock (Urls)
        {
            if (Urls.TryGetValue(key, out var known)) return known;
            if (Logo(w) is not { } logo) return Urls[key] = "";
            using var small = new Bitmap(40, 40, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                lock (logo) g.DrawImage(logo, 0, 0, 40, 40);
            }
            using var ms = new MemoryStream();
            small.Save(ms, ImageFormat.Png);
            return Urls[key] = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
    }

    /// <summary>The app's own logo. A copy is kept, since the path of many apps changes with every update.</summary>
    private static Bitmap? Logo(SavedWindow w)
    {
        var key = Desk.StartKey(w);
        lock (Logos)
        {
            if (Logos.TryGetValue(key, out var known)) return known;
            var file = Path.Combine(Store.Dir, "icons", Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..16] + ".png");
            Bitmap? logo = null;
            try
            {
                if (File.Exists(w.Exe) && Icon.ExtractIcon(w.Exe, 0, 256) is { } icon)
                    using (icon) logo = icon.ToBitmap();
                logo ??= w.Store || w.Shortcut != null ? Apps.ShellIcon(w.Store ? w.AppId : w.Shortcut!) : null; // an app from the Start menu
                if (logo != null) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); logo.Save(file, ImageFormat.Png); }
            }
            catch (Exception e) { Log.Write($"logo of {w.Name}: {e.Message}"); }
            try { if (logo == null && File.Exists(file)) using (var saved = new Bitmap(file)) logo = new Bitmap(saved); } catch (ArgumentException) { }
            return Logos[key] = logo;
        }
    }
}
