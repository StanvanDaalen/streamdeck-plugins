using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace DiscordControl;

/// <summary>
/// The keys for mute, deafen, screen share, camera and calls: a flat icon, or the server's picture, and a short movement when
/// something changes. Muted and deafened are red with a stroke; sharing and camera are green while on and dim while off;
/// a call has color while you are in it. "Outlined" also draws a rim in Discord's color.
/// </summary>
internal static partial class Program
{
    /// <summary>What a key shows. Icon: mic, headphones, share, camera or call.</summary>
    internal sealed record KeyFace(string Icon, bool On, bool Dim, string Name, string Value, string Guild = "", string GuildName = "");

    private static readonly Color Red = Color.FromArgb(0xF2, 0x3F, 0x43), Going = Color.FromArgb(0x23, 0xA5, 0x5A), Rim = Color.FromArgb(0x6D, 0x78, 0xFF);

    private const int KeyFrames = 6, KeyFrameTime = 45;

    /// <summary>The face of a key with the Outlined or Color look, or of one for sharing or the camera; null for the others, which look as they always did.</summary>
    private static KeyFace? FaceOf(Ctx c)
    {
        bool keys = UsesKeybinds, connected = DiscordRpc.Connected || keys;
        string Value(string s) => connected ? s : "Offline";
        if (KeyStyle(c) is not ("rim" or "color") && Gesture(c, "singleAction") is not ("share" or "camera")) return null;
        switch (Gesture(c, "singleAction"))
        {
            case "mute":
                bool muted = DiscordRpc.SelfMute || DiscordRpc.SelfDeaf;
                return new("mic", muted, !connected, keys ? "Mute" : muted ? "Muted" : "Mic on", Value(""));
            case "deafen":
                return new("headphones", DiscordRpc.SelfDeaf, !connected, keys ? "Deafen" : DiscordRpc.SelfDeaf ? "Deafened" : "Hearing", Value(""));
            case "share":
                return new("share", DiscordRpc.Sharing, !DiscordRpc.Sharing, "Share", Value(DiscordRpc.Sharing ? "On" : "Off"));
            case "camera":
                return new("camera", DiscordRpc.Camera, !DiscordRpc.Camera, "Camera", Value(DiscordRpc.Camera ? "On" : "Off"));
            case "join" when KeyStyle(c) == "rim" && SelectedCalls(c) is { Count: > 0 } calls:
                var call = calls.FirstOrDefault(x => x.Id == DiscordRpc.ChannelId) ?? calls[0];
                bool inIt = call.Id == DiscordRpc.ChannelId;
                return new("call", inIt, !inIt, CallName(call), "", call.Guild, call.GuildName);
            default:
                return null;
        }
    }

    private static async Task RenderFace(Ctx c, KeyFace face)
    {
        var before = c.Face;
        c.Face = face;
        // Something you see changed on a key that was already there: move to it. Not when Discord comes or goes.
        if (before != null && before.Icon == face.Icon && before.Guild == face.Guild && before.On != face.On && face.Value != "Offline" && before.Value != "Offline")
        {
            c.FaceAnim?.Cancel();
            c.FaceShown = null; // so the last picture of the movement is always drawn, also when you switch back halfway
            var cts = c.FaceAnim = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                for (int i = 1; i < KeyFrames && !cts.IsCancellationRequested; i++)
                {
                    float p = (float)i / KeyFrames;
                    await Locked(() => cts.IsCancellationRequested || !Contexts.ContainsKey(c.Id) ? Task.CompletedTask : SendFace(c, face, p));
                    try { await Task.Delay(KeyFrameTime, cts.Token); } catch (OperationCanceledException) { return; }
                }
                await Locked(() =>
                {
                    if (cts.IsCancellationRequested) return Task.CompletedTask;
                    c.FaceAnim = null;
                    return Contexts.ContainsKey(c.Id) ? RenderKey(c) : Task.CompletedTask;
                });
            });
            return;
        }
        if (c.FaceAnim != null) return;
        // Drawn already (this runs for every word someone speaks).
        var shown = $"{face} {KeyStyle(c)} {KeyColor(c)} {FaceLogo(face) != null}";
        if (c.KeyHash != null && c.FaceShown == shown) return;
        c.FaceShown = shown;
        await SendFace(c, face, 1);
    }

    private static Image? FaceLogo(KeyFace face) =>
        face.Icon == "call" && ServerOf(face.Guild) is { } s ? ServerLogos.Get(s.Id, s.Icon) : null;

    private static async Task SendFace(Ctx c, KeyFace face, float p)
    {
        using var bmp = DrawFace(face, KeyStyle(c), FaceLogo(face), p, KeyColor(c));
        var url = DataUrl(bmp);
        if (url == c.KeyHash) return;
        c.KeyHash = url;
        await Send(new System.Text.Json.Nodes.JsonObject
        {
            ["event"] = "setImage", ["context"] = c.Id,
            ["payload"] = new System.Text.Json.Nodes.JsonObject { ["image"] = url, ["target"] = 0 },
        });
    }

    /// <summary>The key, 144x144; p goes from 0 (the other state) to 1 (this one).</summary>
    private static Bitmap DrawFace(KeyFace f, string style, Image? logo, float p, string back = OwnColorDefault)
    {
        float ease = 1 - (1 - p) * (1 - p), on = f.On ? ease : 1 - ease;
        var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        bool rim = style == "rim", own = style == "color", mutes = f.Icon is "mic" or "headphones", lights = f.Icon is "share" or "camera";
        // How bright the rim is: a mute key always, the others while on.
        float light = mutes ? (f.Dim ? 0 : 1) : on;
        if (rim) g.Clear(Color.Black);
        if (f.Icon == "call") { DrawCallFace(g, f, logo, on); DrawRim(g, light); return bmp; }
        if (rim)
        {
            using var path = RoundRect(0, 0, 144, 144, 20);
            using (var b = new SolidBrush(Color.FromArgb(0x11, 0x12, 0x15))) g.FillPath(b, path);
            using var glow = new GraphicsPath();
            glow.AddEllipse(-8, -8, 160, 160);
            using var soft = new PathGradientBrush(glow) { CenterColor = Color.FromArgb((int)(28 + 50 * light), Rim), SurroundColors = [Color.FromArgb(0, Rim)] };
            g.FillPath(soft, path);
        }
        var tile = ColorTranslator.FromHtml(back);
        if (own)
        {
            using (var path = RoundRect(0, 0, 144, 144, 20)) using (var b = new SolidBrush(tile)) g.FillPath(b, path);
            // On is a ring, which shows on every color.
            using var pen = new Pen(Color.FromArgb((int)(255 * on), Ink(tile)), 8);
            using var ring = RoundRect(7, 7, 130, 130, 15);
            if (on > 0.02f) g.DrawPath(pen, ring);
        }
        // The icon dips and springs back a little, as in Discord.
        float dip = p >= 1 ? 1 : p < 0.4f ? 1 - 0.14f * (p / 0.4f) : p < 0.75f ? 0.86f + 0.19f * ((p - 0.4f) / 0.35f) : 1.05f - 0.05f * ((p - 0.75f) / 0.25f);
        var grey = Color.FromArgb(0x87, 0x88, 0x8C);
        var color = lights ? Blend(grey, Going, on) : f.Dim ? grey : Blend(Color.White, Red, on);
        if (own) color = f.Dim ? Blend(tile, Ink(tile), 0.6f) : Ink(tile);
        bool name = style is "name" or "full", value = style == "full" && f.Value.Length > 0;
        float size = rim || own ? 72 : style == "icon" ? 92 : value ? 62 : 80, cy = rim || own || style == "icon" ? 72 : value ? 69 : 84;
        using (var icon = IconLayer(f.Icon, color, mutes ? on : 0, lights ? on : 0))
        {
            float d = size * 1.25f * dip; // the layer has room around the icon for the stroke
            g.DrawImage(icon, 72 - d / 2, cy - d / 2, d, d);
        }
        if (name) KeyText(g, f.Name, 21, 19, FontStyle.Bold, f.Dim ? Color.FromArgb(0x77, 0x77, 0x77) : Color.White);
        if (value) KeyText(g, f.Value, 122, 17, FontStyle.Regular, f.Dim ? Color.FromArgb(0x8C, 0x8C, 0x8C) : Color.White);
        if (rim) DrawRim(g, light);
        return bmp;
    }

    private static void KeyText(Graphics g, string text, float cy, int size, FontStyle style, Color color)
    {
        using var font = new Font("Segoe UI", size, style, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(Fit(text, size, style == FontStyle.Bold), font, brush, new RectangleF(0, cy - 16, 144, 32), fmt);
    }

    private static void DrawRim(Graphics g, float light)
    {
        using var pen = new Pen(Color.FromArgb((int)(115 + 140 * light), Rim), 4);
        using var path = RoundRect(2, 2, 140, 140, 18);
        g.DrawPath(pen, path);
    }

    private static Color Blend(Color a, Color b, float t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>The server's picture over the whole key with the call's name on it: in color while you are in it, else grey and darker.</summary>
    private static void DrawCallFace(Graphics g, KeyFace f, Image? logo, float on)
    {
        using var clip = RoundRect(0, 0, 144, 144, 20);
        if (logo != null)
        {
            using var flat = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
            using (var fg = Graphics.FromImage(flat))
            {
                fg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                fg.Clear(Color.Black);
                float k = 0.12f + 0.88f * on, dark = 0.5f + 0.5f * on, r = 0.3f * (1 - k) * dark, gr = 0.59f * (1 - k) * dark, b = 0.11f * (1 - k) * dark, full = k * dark;
                using var look = new ImageAttributes();
                look.SetWrapMode(WrapMode.TileFlipXY);
                look.SetColorMatrix(new ColorMatrix([[r + full, r, r, 0, 0], [gr, gr + full, gr, 0, 0], [b, b, b + full, 0, 0], [0, 0, 0, 1, 0], [0, 0, 0, 0, 1]]));
                fg.DrawImage(logo, new Rectangle(0, 0, 144, 144), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, look);
            }
            using var brush = new TextureBrush(flat);
            g.FillPath(brush, clip);
        }
        else
        {
            using (var b = new SolidBrush(Blend(Color.FromArgb(0x1E, 0x1F, 0x24), Color.FromArgb(0x3A, 0x42, 0xA8), on))) g.FillPath(b, clip);
            var letter = CleanName(f.GuildName.Length > 0 ? f.GuildName : f.Name);
            DrawCentered(g, letter.Length > 0 ? letter[..1].ToUpperInvariant() : "#", new Rectangle(0, 8, 144, 70), 52, Color.FromArgb((int)(130 + 125 * on), Color.White));
        }
        using (var fade = new LinearGradientBrush(new Rectangle(0, 30, 144, 115), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(240, 0, 0, 0), 90f))
        {
            var state = g.Save();
            g.SetClip(new Rectangle(0, 31, 144, 113));
            g.FillPath(fade, clip);
            g.Restore(state);
        }
        // Up to three lines, from the bottom up.
        using var font = new Font("Segoe UI Semibold", 20, FontStyle.Regular, GraphicsUnit.Pixel);
        using var white = new SolidBrush(Color.FromArgb((int)(190 + 65 * on), Color.White));
        using var tight = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        var lines = new List<string>();
        foreach (var word in f.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (lines.Count > 0 && (lines.Count == 3 || g.MeasureString(lines[^1] + " " + word, font, int.MaxValue, tight).Width <= 118)) lines[^1] += " " + word;
            else lines.Add(word);
        for (int i = 0; i < lines.Count; i++)
            g.DrawString(lines[i], font, white, new RectangleF(13, 110 - (lines.Count - 1 - i) * 23, 120, 28), tight);
    }

    // ---------- the icons ----------

    /// <summary>An icon on a see-through layer, drawn large so gaps stay clean: a 24-unit grid with 3 units of room around it.
    /// slash: how far the stroke is drawn; swap: from the arrow (share) to the cross (stop sharing).</summary>
    private static Bitmap IconLayer(string icon, Color color, float slash, float swap)
    {
        const int u = 16, n = 30 * u;
        var layer = new Bitmap(n, n, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(layer);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(3 * u, 3 * u);
        g.ScaleTransform(u, u);
        using var fill = new SolidBrush(color);
        Pen Round(Color c, float w) => new(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        // Cuts a line out of what is drawn. Without smoothing: a see-through pen would leave a grey edge.
        void Cut(float w, params PointF[] pts)
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.SmoothingMode = SmoothingMode.None;
            using (var pen = Round(Color.Transparent, w)) g.DrawLines(pen, pts);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingMode = CompositingMode.SourceOver;
        }
        switch (icon)
        {
            case "mic":
                using (var capsule = RoundRect(8, 1, 8, 14, 4)) g.FillPath(fill, capsule);
                using (var pen = Round(color, 2))
                {
                    g.DrawArc(pen, 4, 2.5f, 16, 16, 0, 180);
                    g.DrawLine(pen, 12, 18.5f, 12, 21.8f);
                    g.DrawLine(pen, 9, 22, 15, 22);
                }
                break;
            case "headphones":
                using (var pen = Round(color, 2.1f)) g.DrawArc(pen, 2.3f, 2.3f, 19.4f, 19.4f, 163, 214);
                foreach (int side in new[] { -1, 1 })
                {
                    var state = g.Save();
                    g.TranslateTransform(12 + side * 6.1f, 17.3f);
                    g.RotateTransform(side * 27);
                    using (var cup = RoundRect(-2.8f, -4.7f, 5.6f, 9.4f, 2.7f)) g.FillPath(fill, cup);
                    g.Restore(state);
                }
                break;
            case "camera":
                using (var body = RoundRect(0.8f, 4, 16.4f, 16, 3.2f)) g.FillPath(fill, body);
                using (var pen = Round(color, 1.6f))
                {
                    PointF[] lens = [new(18.8f, 9.6f), new(22.4f, 7.7f), new(22.4f, 16.3f), new(18.8f, 14.4f)];
                    g.FillPolygon(fill, lens);
                    g.DrawPolygon(pen, lens);
                }
                break;
            case "share":
                using (var screen = RoundRect(1, 1.4f, 22, 15, 3.2f)) g.FillPath(fill, screen);
                using (var pen = Round(color, 2.2f))
                {
                    g.DrawLine(pen, 12, 17.6f, 12, 21);
                    g.DrawLine(pen, 8.6f, 21.6f, 15.4f, 21.6f);
                }
                if (swap < 0.5f)
                {
                    // The arrow flies out to the right on its way to "sharing".
                    float dx = swap * 14;
                    var state = g.Save();
                    g.SetClip(new RectangleF(1, 1.4f, 22, 15));
                    Cut(2.1f, new(7 + dx, 12.6f), new(7.5f + dx, 10.4f), new(9.4f + dx, 8.7f), new(12 + dx, 8.1f), new(16.2f + dx, 8.1f));
                    Cut(2.1f, new(13.4f + dx, 5), new(16.6f + dx, 8.1f), new(13.4f + dx, 11.2f));
                    g.Restore(state);
                }
                else
                {
                    float r = 3.1f * (swap - 0.5f) * 2;
                    if (r > 0.3f)
                    {
                        Cut(2.2f, new(12 - r, 8.9f - r), new(12 + r, 8.9f + r));
                        Cut(2.2f, new(12 + r, 8.9f - r), new(12 - r, 8.9f + r));
                    }
                }
                break;
        }
        if (slash > 0.02f)
        {
            // From the bottom left to the top right, with an open gap along it.
            PointF from = new(0.4f, 23.6f), to = new(0.4f + 23.2f * slash, 23.6f - 23.2f * slash);
            Cut(5, from, to);
            using var pen = Round(color, 2.1f);
            g.DrawLine(pen, from, to);
        }
        return layer;
    }
}
