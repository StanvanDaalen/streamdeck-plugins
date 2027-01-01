using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace DiscordControl;

/// <summary>
/// While Discord is not running, the dial shows the same cover as Better Spotify Dial and Volume &amp; Launcher's App Volume dial:
/// Discord's logo, "Open Discord" and "Discord not running". Click or tap the dial to start Discord.
/// </summary>
internal static partial class Program
{
    private static bool _discordClosed;
    private static readonly Dictionary<string, string> _closedCover = new();

    /// <summary>A dial while Discord is not running at all.</summary>
    private static bool Closed(Ctx c) => c.Encoder && _discordClosed;

    private static bool DiscordRunning()
    {
        if (Store.Testing) return true;
        bool any = false;
        foreach (var name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name)) { any = true; p.Dispose(); }
        return any;
    }

    /// <summary>Watches for Discord starting or quitting every 2 seconds, and redraws the dials when it does.</summary>
    private static async Task ClosedLoop()
    {
        while (Ws.State == System.Net.WebSockets.WebSocketState.Open)
        {
            bool closed = !DiscordRunning();
            if (closed != _discordClosed)
            {
                _discordClosed = closed;
                await Locked(RenderAll);
                // Discord just started: connect now instead of on the next round of the connect loop.
                if (!closed && !UsesKeybinds) _ = Task.Run(async () => { await Task.Delay(4000); await DiscordRpc.EnsureAsync(); await Locked(RenderAll); });
            }
            await Task.Delay(2000);
        }
    }

    /// <summary>Starts Discord, or shows its window from the tray; then puts it where this dial or key says (Window).</summary>
    private static void OpenDiscord(Ctx? c)
    {
        if (Store.Testing) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("discord://") { UseShellExecute = true }); }
        catch (Exception e) { Store.Log("open discord: " + e.Message); return; }
        if (_discordClosed) GameVolume.BoldDial.Opens("Discord");
        if (c != null) GameVolume.WindowPlacement.AfterLaunch(DiscordWindow, GameVolume.WindowPlacement.From(c.Settings), seconds: 60);
    }

    /// <summary>The cover, drawn at twice the size for a sharp screen: the logo, "Open Discord" and "Discord not running".</summary>
    private static string ClosedCanvas(Ctx c)
    {
        bool panel = PanelSize(c);
        string key = $"{panel}|{RingColor(c)?.ToArgb()}";
        if (_closedCover.TryGetValue(key, out var cached)) return cached;
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(panel ? Color.Transparent : Color.Black);
            // In the panel (y 16-184 here) everything a little smaller, around the middle, so it stays inside it.
            if (panel) { g.TranslateTransform(200, 100); g.ScaleTransform(0.82f, 0.82f); g.TranslateTransform(-200, -100); }
            using (var logo = DiscordLogo())
            {
                if (logo != null) g.DrawImage(logo, new RectangleF(168, 22, 64, 64));
                else
                {
                    using var blurple = new SolidBrush(Color.FromArgb(0x58, 0x65, 0xF2));
                    using var path = RoundRect(168, 22, 64, 64, 18);
                    g.FillPath(blurple, path);
                }
            }
            CoverText(g, "Open Discord", FontStyle.Bold, Color.White, new RectangleF(0, 104, 400, 40));
            CoverText(g, "Discord not running", FontStyle.Regular, Color.FromArgb(178, 255, 255, 255), new RectangleF(0, 144, 400, 40));
        }
        // Discord not running: the ring faint, as the other plugins do for a closed app.
        c.Rings = new() { (RingRect(c), false) };
        return _closedCover[key] = Png(c, bmp);
    }

    /// <summary>Discord's own icon from its install folder (not shipped with the plugin).</summary>
    private static Bitmap? DiscordLogo()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var folder in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
        {
            var ico = Path.Combine(local, folder, "app.ico");
            try
            {
                if (File.Exists(ico)) { using var icon = new System.Drawing.Icon(ico, 256, 256); return icon.ToBitmap(); }
                var exe = Path.Combine(local, folder, "Update.exe");
                if (File.Exists(exe) && System.Drawing.Icon.ExtractAssociatedIcon(exe) is { } assoc) { using (assoc) return assoc.ToBitmap(); }
            }
            catch (Exception e) { Store.Log("discord logo: " + e.Message); }
        }
        return null;
    }

    private static void CoverText(Graphics g, string s, FontStyle style, Color c, RectangleF r)
    {
        using var f = new Font("Segoe UI", 32, style, GraphicsUnit.Pixel);
        using var br = new SolidBrush(c);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(s, f, br, r, fmt);
    }
}
