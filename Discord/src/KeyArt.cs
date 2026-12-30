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
    /// <summary>What a key shows. Icon: mic, headphones, share, camera, call or claude. Live: Claude listens now.</summary>
    internal sealed record KeyFace(string Icon, bool On, bool Dim, string Name, string Value, string Guild = "", string GuildName = "", bool Live = false);

    private static readonly Color Red = Color.FromArgb(0xF2, 0x3F, 0x43), Going = Color.FromArgb(0x23, 0xA5, 0x5A), Rim = Color.FromArgb(0x6D, 0x78, 0xFF);

    // How long a key moves after a change, and how often it is drawn meanwhile (milliseconds).
    private const int KeyMoves = 560, KeyFrameTime = 40, KeyFrames = KeyMoves / KeyFrameTime;

    /// <summary>The face of a key with the Outlined or Color look, or of one for mute, deafen, sharing or the camera in any look; null for the others.</summary>
    private static KeyFace? FaceOf(Ctx c)
    {
        bool keys = UsesKeybinds, connected = DiscordRpc.Connected || keys;
        string Value(string s) => connected ? s : "Offline";
        if (KeyStyle(c) is not ("rim" or "color") && Gesture(c, "singleAction") is not ("mute" or "deafen" or "share" or "sharescreen" or "camera" or "automute")) return null;
        switch (Gesture(c, "singleAction"))
        {
            case "mute":
                bool muted = DiscordRpc.SelfMute || DiscordRpc.SelfDeaf;
                return new("mic", muted, !connected, keys ? "Mute" : muted ? "Muted" : "Mic on", Value(""));
            case "deafen":
                return new("headphones", DiscordRpc.SelfDeaf, !connected, keys ? "Deafen" : DiscordRpc.SelfDeaf ? "Deafened" : "Hearing", Value(""));
            case "share" or "sharescreen":
                return new("share", DiscordRpc.Sharing, !DiscordRpc.Sharing, "Share", Value(DiscordRpc.Sharing ? "On" : "Off"));
            case "camera":
                return new("camera", DiscordRpc.Camera, !DiscordRpc.Camera, "Camera", Value(DiscordRpc.Camera ? "On" : "Off"));
            case "automute":
                // A setting of the plugin itself, so it shows also while Discord is closed.
                bool auto = AutoMute.On && !keys;
                return new("claude", auto, !auto, "Claude mute", auto ? "On" : "Off", Live: auto && AutoMute.Heard);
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
        if (face.Icon is "mic" or "headphones" or "share" or "camera")
        {
            bool mutes = face.Icon is "mic" or "headphones", offline = face.Value == "Offline" || mutes && face.Dim;
            if (GameVolume.Movement.Show(c.Id, face.On ? "on" : "off", "#5865f2", Send, offline ? .3 : mutes == face.On ? .5 : 1)) { c.KeyHash = null; c.FaceShown = null; return; }
        }
        // Something you see changed on a key that was already there: move to it. Not when Discord comes or goes.
        if (before != null && before.Icon == face.Icon && before.Guild == face.Guild && (before.On != face.On || before.Live != face.Live) && face.Value != "Offline" && before.Value != "Offline")
        {
            bool turns = before.On != face.On, spark = before.Live != face.Live;
            c.FaceAnim?.Cancel();
            c.FaceShown = null; // so the last picture of the movement is always drawn, also when you switch back halfway
            var cts = c.FaceAnim = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                // By the clock, so a busy PC skips pictures and does not slow the movement down.
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < KeyMoves && !cts.IsCancellationRequested)
                {
                    float p = Math.Max(0.02f, (float)clock.ElapsedMilliseconds / KeyMoves);
                    await Locked(() => cts.IsCancellationRequested || !Contexts.ContainsKey(c.Id) ? Task.CompletedTask : SendFace(c, face, p, turns, spark));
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
        var shown = $"{PlaceOf(c)} {face} {KeyStyle(c)} {KeyColor(c)} {FaceLogo(face) != null}";
        if (c.KeyHash != null && c.FaceShown == shown) return;
        c.FaceShown = shown;
        await SendFace(c, face, 1);
    }

    private static Image? FaceLogo(KeyFace face) =>
        face.Icon == "call" && ServerOf(face.Guild) is { } s ? ServerLogos.Get(s.Id, s.Icon) : null;

    private static async Task SendFace(Ctx c, KeyFace face, float p, bool turns = true, bool spark = false)
    {
        string url;
        using (GameVolume.Block.Use(PlaceOf(c)))
        {
            using var bmp = DrawFace(face, KeyStyle(c), FaceLogo(face), p, KeyColor(c), turns, spark);
            url = DataUrl(bmp);
        }
        if (url == c.KeyHash) return;
        c.KeyHash = url;
        await Send(new System.Text.Json.Nodes.JsonObject
        {
            ["event"] = "setImage", ["context"] = c.Id,
            ["payload"] = new System.Text.Json.Nodes.JsonObject { ["image"] = url, ["target"] = 0 },
        });
    }

    /// <summary>The key, 144x144; p goes from 0 (the other state) to 1 (this one). What moves: the key itself (on or off), the spark (Claude listens or stops), or both.</summary>
    private static Bitmap DrawFace(KeyFace f, string style, Image? logo, float p, string back = OwnColorDefault, bool turns = true, bool spark = false)
    {
        float ms = p >= 1 || !turns ? 10000 : p * KeyMoves, on = Ease(ms / 300);
        if (!f.On) on = 1 - on;
        var bmp = new Bitmap(144, 144, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        // The whole key gives way for a moment, as when you press it.
        if (ms < 300)
        {
            // In a block only the icon does: the rim is one with the keys beside it.
            float q = GameVolume.Block.Now.Joined ? 1 : ms / 300, press = q < 0.35f ? 1 - 0.09f * q / 0.35f : 0.91f + 0.09f * Ease((q - 0.35f) / 0.65f);
            g.TranslateTransform(72, 72);
            g.ScaleTransform(press, press);
            g.TranslateTransform(-72, -72);
        }
        bool rim = style == "rim", own = style == "color", mutes = f.Icon is "mic" or "headphones", lights = f.Icon is "share" or "camera" or "claude";
        // How bright the rim is: a mute key always, the others while on.
        float light = mutes ? (f.Dim ? 0 : 1) : on;
        if (f.Icon == "call") { DrawCallFace(g, f, logo, on); DrawRim(g, light); return bmp; }
        bool block = false;
        if (rim)
        {
            using var path = GameVolume.Block.Shape(new RectangleF(0, 0, 144, 144), 20);
            using (var b = new SolidBrush(Color.FromArgb(0x11, 0x12, 0x15))) g.FillPath(b, path);
            block = GameVolume.Block.Wash(g, Rim, 0.7 + 0.3 * light);
            if (!block)
            {
            using var glow = new GraphicsPath();
            glow.AddEllipse(0, 0, 144, 144);
            using var soft = new PathGradientBrush(glow) { CenterColor = Color.FromArgb((int)(48 + 59 * light), Rim), SurroundColors = [Color.FromArgb(0, Rim)] };
            g.FillPath(soft, path);
            }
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
        var grey = Color.FromArgb(0x87, 0x88, 0x8C);
        var color = lights ? Blend(grey, Going, on) : f.Dim ? grey : Blend(Color.White, Red, on);
        if (own) color = f.Dim ? Blend(tile, Ink(tile), 0.6f) : Ink(tile);
        bool name = style is "name" or "full", value = style == "full" && f.Value.Length > 0;
        // The icons do not fill their grid alike, so each has its own size.
        float size = (rim || own ? 72 : style == "icon" ? 92 : value ? 62 : 80) * f.Icon switch { "mic" or "claude" => 0.88f, "headphones" => 0.97f, "share" => 0.855f, _ => 1 };
        float cy = rim || own || style == "icon" ? 72 : value ? 69 : 84, stroke = Ease(ms / 350);
        using (var icon = IconLayer(f.Icon, color, !mutes ? 0 : f.On ? stroke : 1 - stroke, f.On, ms, SparkOf(f.Live, spark ? p : 1), own ? Ink(tile) : Color.White))
        {
            float d = size * 1.25f; // the layer has room around the icon for the stroke
            var state = g.Save();
            // Sharing starts or stops: the screen shrinks, tips and springs back.
            var (scale, tip) = f.Icon != "share" ? (1f, 0f) : f.On ? ShareStarts(ms / KeyMoves) : (Through(ms / 500, (0, 1), (0.3f, 0.88f), (0.65f, 1.07f), (1, 1)), 0f);
            g.TranslateTransform(72, cy);
            g.RotateTransform(tip);
            g.ScaleTransform(scale, scale);
            g.DrawImage(icon, -d / 2, -d / 2, d, d);
            g.Restore(state);
        }
        if (name) KeyText(g, f.Name, 21, 19, FontStyle.Bold, f.Dim ? Color.FromArgb(0x77, 0x77, 0x77) : Color.White);
        if (value) KeyText(g, f.Value, 122, 17, FontStyle.Regular, f.Dim ? Color.FromArgb(0x8C, 0x8C, 0x8C) : Color.White);
        if (rim) DrawRim(g, light);
        return bmp;
    }

    /// <summary>The spark beside the microphone: small at rest. Claude starts to listen: it turns, springs to full size and lights up.</summary>
    private static (float Size, float Turn, float Light) SparkOf(bool live, float t) => live
        ? (Through(t, (0, 0.6f), (0.18f, 0.3f), (0.58f, 1.3f), (0.8f, 0.93f), (1, 1)), 180 * Ease(t / 0.75f), Ease(t / 0.5f))
        : (Through(t, (0, 1), (0.6f, 0.5f), (1, 0.6f)), -90 * Ease(t), 1 - Ease(t / 0.6f));

    private static float Ease(float t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

    /// <summary>A value that goes through these points, softly from one to the next.</summary>
    private static float Through(float t, params (float At, float Value)[] points)
    {
        for (int i = 1; i < points.Length; i++)
            if (t < points[i].At) return points[i - 1].Value + (points[i].Value - points[i - 1].Value) * Ease((t - points[i - 1].At) / (points[i].At - points[i - 1].At));
        return points[^1].Value;
    }

    private static (float Scale, float Tip) ShareStarts(float t) =>
        (Through(t, (0, 1), (0.28f, 0.84f), (0.62f, 1.13f), (0.82f, 0.97f), (1, 1)), Through(t, (0, 0), (0.28f, -5), (0.62f, 3), (0.82f, 0), (1, 0)));

    private static void KeyText(Graphics g, string text, float cy, int size, FontStyle style, Color color)
    {
        using var font = new Font("Segoe UI", size, style, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(Fit(text, size, style == FontStyle.Bold), font, brush, new RectangleF(0, cy - 16, 144, 32), fmt);
    }

    private static void DrawRim(Graphics g, float light)
    {
        GameVolume.Block.Rim(g, Color.FromArgb(GameVolume.Block.Now.Joined ? 255 : (int)(115 + 140 * light), Rim));
    }

    private static Color Blend(Color a, Color b, float t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>The server's picture over the whole key with the call's name on it: in color while you are in it, else grey and darker.</summary>
    private static void DrawCallFace(Graphics g, KeyFace f, Image? logo, float on)
    {
        using var clip = GameVolume.Block.Shape(new RectangleF(0, 0, 144, 144), 20);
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
    /// slash: how far the stroke is drawn. on and ms: for sharing, which way it goes and for how long it has been moving
    /// (the arrow flies out and a cross is drawn, or the arrow flies back in).</summary>
    private static Bitmap IconLayer(string icon, Color color, float slash, bool on, float ms = 10000, (float Size, float Turn, float Light)? spark = null, Color? lit = null)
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
        void Cut(float w, GraphicsPath path)
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.SmoothingMode = SmoothingMode.None;
            using (var pen = Round(Color.Transparent, w)) g.DrawPath(pen, path);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingMode = CompositingMode.SourceOver;
        }
        switch (icon)
        {
            case "mic" or "claude":
                using (var capsule = RoundRect(8, 1, 8, 14, 4)) g.FillPath(fill, capsule);
                using (var pen = Round(color, 2))
                using (var holder = new GraphicsPath())
                {
                    holder.AddLine(20, 10, 20, 11);
                    holder.AddArc(4, 3, 16, 16, 0, 180);
                    holder.AddLine(4, 11, 4, 10);
                    g.DrawPath(pen, holder);
                    g.DrawLine(pen, 12, 19, 12, 22);
                    g.DrawLine(pen, 9, 22, 15, 22);
                }
                // Muted by itself while Claude listens: the same microphone with a spark at the top right.
                if (icon == "claude")
                {
                    var (size, turn, light) = spark ?? (1, 0, 0);
                    var plain = g.Save();
                    g.TranslateTransform(21, 3.4f);
                    g.RotateTransform(turn);
                    g.ScaleTransform(size, size);
                    const float far = 4.4f, near = 0.9f;
                    using var star = new GraphicsPath();
                    star.AddBezier(0, -far, near, -near, near, -near, far, 0);
                    star.AddBezier(far, 0, near, near, near, near, 0, far);
                    star.AddBezier(0, far, -near, near, -near, near, -far, 0);
                    star.AddBezier(-far, 0, -near, -near, -near, -near, 0, -far);
                    star.CloseFigure();
                    using (var shine = new SolidBrush(Blend(color, lit ?? color, light))) g.FillPath(shine, star);
                    g.Restore(plain);
                }
                break;
            case "headphones":
                using (var shape = new GraphicsPath())
                {
                    // The band with a cup on each side, the left half first.
                    PointF M(float x, float y, bool right) => new(right ? 24 - x : x, y);
                    shape.AddArc(2, 2, 20, 20, 180, 180);
                    shape.AddBezier(M(2, 12, true), M(2, 15.7f, true), M(3.2f, 19, true), M(6.5f, 21.4f, true));
                    shape.AddBezier(M(6.5f, 21.4f, true), M(8.1f, 22.6f, true), M(10.1f, 21.6f, true), M(10.7f, 20, true));
                    shape.AddBezier(M(10.7f, 20, true), M(10.95f, 19.25f, true), M(10.8f, 18.4f, true), M(10.35f, 17.8f, true));
                    shape.AddLine(M(10.35f, 17.8f, true), M(8.4f, 15.2f, true));
                    shape.AddBezier(M(8.4f, 15.2f, true), M(7.8f, 14.45f, true), M(6.9f, 14, true), M(5.9f, 14, true));
                    shape.AddLine(M(5.9f, 14, true), M(4.2f, 14, true));
                    shape.AddArc(4, 4, 16, 16, 14, -208);
                    shape.AddLine(M(4.2f, 14, false), M(5.9f, 14, false));
                    shape.AddBezier(M(5.9f, 14, false), M(6.9f, 14, false), M(7.8f, 14.45f, false), M(8.4f, 15.2f, false));
                    shape.AddLine(M(8.4f, 15.2f, false), M(10.35f, 17.8f, false));
                    shape.AddBezier(M(10.35f, 17.8f, false), M(10.8f, 18.4f, false), M(10.95f, 19.25f, false), M(10.7f, 20, false));
                    shape.AddBezier(M(10.7f, 20, false), M(10.1f, 21.6f, false), M(8.1f, 22.6f, false), M(6.5f, 21.4f, false));
                    shape.AddBezier(M(6.5f, 21.4f, false), M(3.2f, 19, false), M(2, 15.7f, false), M(2, 12, false));
                    shape.CloseFigure();
                    g.FillPath(fill, shape);
                }
                break;
            case "camera":
                using (var body = RoundRect(1, 4, 17, 16, 3)) g.FillPath(fill, body);
                using (var pen = Round(color, 1.4f))
                {
                    PointF[] lens = [new(17.4f, 11), new(18.7f, 8.9f), new(22.3f, 7.3f), new(22.3f, 16.7f), new(18.7f, 15.1f), new(17.4f, 13)];
                    g.FillPolygon(fill, lens);
                    g.DrawPolygon(pen, lens);
                }
                break;
            case "share":
                using (var screen = RoundRect(1.27f, 1.27f, 21.45f, 15, 3.2f)) g.FillPath(fill, screen);
                using (var pen = Round(color, 2.15f))
                {
                    g.DrawLine(pen, 12, 17.6f, 12, 21);
                    g.DrawLine(pen, 8.8f, 21.65f, 15.2f, 21.65f);
                }
                var whole = g.Save();
                g.SetClip(new RectangleF(1.27f, 1.27f, 21.45f, 15));
                // Starting: the arrow speeds up and leaves at the top right. Stopping: it comes in from the left and overshoots a little.
                float go = Math.Clamp(ms / 340, 0, 1), back = Math.Clamp(ms / 420, 0, 1) - 1, dx, dy;
                if (on) (dx, dy) = (17 * go * go * go, -3 * go * go * go);
                else { float left = -(1 + 2.4f * back * back * back + 1.4f * back * back) + 1; (dx, dy) = (-17 * left, 5 * left); }
                if (!on || go < 1)
                {
                    using var bow = new GraphicsPath();
                    bow.AddArc(7.71f + dx, 7.71f + dy, 10.7f, 10.7f, 180, 90);
                    bow.AddLine(13.07f + dx, 7.71f + dy, 17.2f + dx, 7.71f + dy);
                    Cut(2.15f, bow);
                    using var tip = new GraphicsPath();
                    tip.AddLines(new PointF[] { new(14.15f + dx, 4.5f + dy), new(17.36f + dx, 7.71f + dy), new(14.15f + dx, 10.92f + dy) });
                    Cut(2.15f, tip);
                }
                // The cross, one line after the other.
                foreach (var (from, to, wait) in new[] { (new PointF(8.9f, 5.68f), new PointF(15.1f, 11.88f), 200), (new PointF(15.1f, 5.68f), new PointF(8.9f, 11.88f), 320) })
                {
                    float drawn = on ? Ease((ms - wait) / 200) : 1 - Ease(ms / 200);
                    if (drawn <= 0.02f) continue;
                    using var line = new GraphicsPath();
                    line.AddLine(from.X, from.Y, from.X + (to.X - from.X) * drawn, from.Y + (to.Y - from.Y) * drawn);
                    Cut(2.15f, line);
                }
                g.Restore(whole);
                break;
        }
        if (slash > 0.02f)
        {
            // From the bottom left to the top right, with an open gap along it.
            PointF from = new(1.4f, 22.6f), to = new(1.4f + 21.2f * slash, 22.6f - 21.2f * slash);
            using var line = new GraphicsPath();
            line.AddLine(from, to);
            Cut(5.5f, line);
            using var pen = Round(color, 2.1f);
            g.DrawLine(pen, from, to);
        }
        return layer;
    }
}
