using System.Text.Json;
using System.Text.RegularExpressions;
using GameVolume;
using Microsoft.Win32;

namespace SetupKey;

/// <summary>The real size of each monitor, in millimeters: it tells Windows that itself (its EDID).</summary>
internal static class Screens
{
    /// <summary>What you changed in the layout window: where a monitor stands on your desk (mm), and its size when it does not tell the right one.</summary>
    public sealed class Own
    {
        public double? X { get; set; }
        public double? Y { get; set; }
        /// <summary>The diagonal, in inches.</summary>
        public double? Inch { get; set; }
        /// <summary>Your name for it; without one the layout window says Main, Left, Top and so on.</summary>
        public string? Name { get; set; }
    }

    private static readonly string FilePath = Path.Combine(Store.Dir, "screens.json");
    private static readonly Dictionary<string, Own> Mine = Load();

    private static Dictionary<string, Own> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Own>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); } // nothing changed yet
    }

    public static Own? Of(string id) { lock (Mine) return Mine.GetValueOrDefault(id); }

    public static void Change(Dictionary<string, Own> own)
    {
        lock (Mine)
        {
            foreach (var (id, o) in own)
            {
                o.Name = o.Name?.Trim() is { Length: > 0 } n ? n[..Math.Min(20, n.Length)] : null;
                if (o.X == null && o.Y == null && o.Inch == null && o.Name == null) Mine.Remove(id); else Mine[id] = o;
            }
            Directory.CreateDirectory(Store.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Mine));
        }
    }

    public static (double W, double H) Millimeters(WindowPlacement.Mon m)
    {
        double pw = m.Bounds.Right - m.Bounds.Left, ph = m.Bounds.Bottom - m.Bounds.Top;
        if (Of(m.Id)?.Inch is > 3 and < 200 and var inch)
        {
            double f = inch * 25.4 / Math.Sqrt(pw * pw + ph * ph);
            return (pw * f, ph * f);
        }
        if (Told(m.Id) is { } t)
        {
            var (w, h) = pw < ph != t.W < t.H ? (t.H, t.W) : t; // turned to stand up
            // Some tell a rough or wrong height: then the shape of the picture is better.
            return Math.Abs(w / h / (pw / ph) - 1) > .15 ? pw > ph ? (w, w * ph / pw) : (h * pw / ph, h) : (w, h);
        }
        double mm = 25.4 / Win.DpiAt(m.Handle); // does not tell (some TVs and adapters): as large as Windows shows things there
        return (pw * mm, ph * mm);
    }

    private static (double W, double H)? Told(string id)
    {
        try
        {
            if (Regex.Match(id, @"DISPLAY#([^#]+)#([^#]+)#", RegexOptions.IgnoreCase) is not { Success: true } p) return null;
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{p.Groups[1].Value}\{p.Groups[2].Value}\Device Parameters");
            if (key?.GetValue("EDID") is not byte[] { Length: >= 128 } e) return null;
            double cw = e[21] * 10, ch = e[22] * 10; // in whole centimeters
            // The first timing says it in millimeters. Not when it is a shape such as 1600 × 900.
            double w = e[66] | (e[68] >> 4) << 8, h = e[67] | (e[68] & 15) << 8;
            if ((e[54] | e[55]) != 0 && w > 50 && h > 30 && (cw == 0 || Math.Abs(w - cw) <= 30)) return (w, h);
            return cw > 0 && ch > 0 ? (cw, ch) : null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }
}
