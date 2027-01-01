using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Keys that together get other contents (the next sounds, games in another order): the picture that comes slides in, or the
/// key turns over like a card, one key a little after the other. The plugin says so beforehand with <see cref="Expect"/> and
/// then draws its keys as always.
/// </summary>
internal static class Turn
{
    private const int Frames = 6, Frame = 45, Size = 112;

    private sealed class Going { public required JsonObject Last; }
    private static readonly ConcurrentDictionary<string, (bool Flip, int Way, int Wait, long Until)> Due = new();
    private static readonly ConcurrentDictionary<string, Going> Busy = new();
    [ThreadStatic] private static bool _own;

    /// <summary>The next picture of this key comes with a movement.</summary>
    /// <param name="flip">Over like a card; otherwise it slides.</param>
    /// <param name="way">1: the new one comes from the right, -1: from the left.</param>
    /// <param name="wait">How many milliseconds later than the first key.</param>
    public static void Expect(string id, bool flip, int way, int wait) => Due[id] = (flip, way, wait, Environment.TickCount64 + 1000);

    /// <summary>For every message to Stream Deck; true: this sends it, at the end of the movement.</summary>
    public static bool Take(JsonObject message, Func<JsonObject, Task> send)
    {
        if (_own || Due.IsEmpty && Busy.IsEmpty || (string?)message["event"] != "setImage" || (string?)message["context"] is not { } id) return false;
        // Another picture during the movement: that is the one it ends with.
        if (Busy.TryGetValue(id, out var going)) lock (going) if (Busy.ContainsKey(id)) { going.Last = message; return true; }
        if (!Due.TryRemove(id, out var how) || Environment.TickCount64 > how.Until) return false;
        if (LastPicture.Of(id) is not { } old || (string?)message["payload"]?["image"] is not { } picture || old == picture || !Drawn(old) || !Drawn(picture)) return false;
        Busy[id] = going = new() { Last = message };
        bool bare = Block.Of(id).Bare;
        _ = Task.Run(async () =>
        {
            Task Own(JsonObject m) { _own = true; try { return send(m); } finally { _own = false; } }
            try
            {
                using Bitmap from = Read(old), to = Read(picture);
                await Task.Delay(how.Wait);
                for (int i = 1; i < Frames; i++)
                {
                    await Own(new() { ["event"] = "setImage", ["context"] = id, ["payload"] = new JsonObject { ["image"] = Draw(from, to, i / (double)Frames, how.Flip, how.Way, bare), ["target"] = 0 } });
                    await Task.Delay(Frame);
                }
            }
            catch (Exception) { } // then at once
            lock (going) Busy.TryRemove(id, out _);
            try { await Own(going.Last); } catch (Exception) { } // Stream Deck went away
        });
        return true;
    }

    private static bool Drawn(string url) => url.StartsWith("data:image/png;base64,", StringComparison.Ordinal) || url.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal);

    private static Bitmap Read(string url)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        using var image = Image.FromStream(stream);
        return new Bitmap(image, Size, Size);
    }

    /// <summary>One moment of it, <paramref name="t"/> from 0 to 1.</summary>
    internal static string Draw(Bitmap from, Bitmap to, double t, bool flip, int way, bool bare)
    {
        using var b = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (flip)
            {
                float wide = Size * (float)Math.Max(.04, Math.Abs(Math.Cos(Math.PI * t)));
                g.DrawImage(t < .5 ? from : to, (Size - wide) / 2, 0, wide, Size);
            }
            else
            {
                // The rim stays where it is; what is inside goes past.
                float edge = bare ? 0 : Size * 11f / 144, inside = Size - 2 * edge, gone = inside * (float)(1 - Math.Pow(1 - t, 3)) * way;
                g.DrawImage(to, 0, 0, Size, Size);
                using var shape = Block.Shape(new RectangleF(edge, edge, inside, inside), bare ? Size * Block.Round / 144 : Size * 12f / 144);
                g.SetClip(shape);
                var part = new RectangleF(edge, edge, inside, inside);
                g.DrawImage(from, new RectangleF(edge - gone, edge, inside, inside), part, GraphicsUnit.Pixel);
                g.DrawImage(to, new RectangleF(edge - gone + inside * way, edge, inside, inside), part, GraphicsUnit.Pixel);
            }
        }
        using var stream = new MemoryStream();
        b.Save(stream, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
    }
}
