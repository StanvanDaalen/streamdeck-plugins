using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;
using Windows.Media.Ocr;

namespace GameVolume;

/// <summary>
/// Which part of a picture goes on the keys. Windows finds the faces and the words in it (on this PC): a face belongs in the
/// middle of a key, not behind the space between two, and a title in the picture is not cut through.
/// </summary>
internal static class Framing
{
    /// <summary>In pixels of the picture.</summary>
    public sealed record Seen(RectangleF[] Faces, RectangleF[] Words);

    private static readonly Seen Nothing = new([], []);
    private static readonly ConditionalWeakTable<Bitmap, Seen> Known = new();

    public static Seen Of(Bitmap picture) => Known.TryGetValue(picture, out var seen) ? seen : Nothing;

    /// <summary>Looks once, right after the picture came in. In a process of its own: the finders of Windows now and then crash
    /// the program they run in, and that must not be the plugin.</summary>
    public static async Task Look(Bitmap picture)
    {
        var file = Path.Combine(Path.GetTempPath(), $"stan-framing-{Guid.NewGuid():N}.png");
        try
        {
            lock (picture) picture.Save(file, ImageFormat.Png);
            using var finder = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--framing-find", file }, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string said;
            try { said = await finder.StandardOutput.ReadToEndAsync(limit.Token); }
            catch (OperationCanceledException) { finder.Kill(); throw new TimeoutException("the finder took too long"); }
            // One line per thing: f or w, then its place.
            var found = said.Split('\n').Select(l => l.Trim().Split(' ')).Where(p => p.Length == 5 && p[0] is ("f" or "w"))
                .Select(p => (Kind: p[0], At: new RectangleF(int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]), int.Parse(p[4])))).ToList();
            Known.AddOrUpdate(picture, new Seen(found.Where(x => x.Kind == "f").Select(x => x.At).ToArray(), found.Where(x => x.Kind == "w").Select(x => x.At).ToArray()));
        }
        catch (Exception e) { SettingsStore.Log("picture framing: " + e.Message); }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    /// <summary>What that process does (--framing-find).</summary>
    public static async Task Find(string file)
    {
        using var picture = new Bitmap(file);
        RectangleF[] faces = [], words = [];
        try
        {
            using var color = Copy(picture);
            if (FaceDetector.IsSupported)
            {
                var format = FaceDetector.GetSupportedBitmapPixelFormats().Contains(BitmapPixelFormat.Gray8) ? BitmapPixelFormat.Gray8 : BitmapPixelFormat.Nv12;
                using var grey = SoftwareBitmap.Convert(color, format);
                var found = await (await FaceDetector.CreateAsync()).DetectFacesAsync(grey);
                faces = found.Select(f => new RectangleF(f.FaceBox.X, f.FaceBox.Y, f.FaceBox.Width, f.FaceBox.Height)).OrderByDescending(f => f.Width).Take(4).ToArray();
            }
            if (OcrEngine.TryCreateFromUserProfileLanguages() is { } reader)
            {
                var text = await reader.RecognizeAsync(color);
                // Small print does not matter: only what you would read on a key.
                words = text.Lines.Select(l => l.Words.Select(w => new RectangleF((float)w.BoundingRect.X, (float)w.BoundingRect.Y, (float)w.BoundingRect.Width, (float)w.BoundingRect.Height)).Aggregate(RectangleF.Union))
                    .Where(r => r.Height > picture.Height * .06f && r.Width > r.Height).ToArray();
            }
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); }
        foreach (var (kind, all) in new[] { ("f", faces), ("w", words) })
            foreach (var r in all) Console.WriteLine($"{kind} {(int)r.X} {(int)r.Y} {(int)r.Width} {(int)r.Height}");
        Console.Out.Flush();
    }

    private static SoftwareBitmap Copy(Bitmap picture)
    {
        var all = new Rectangle(0, 0, picture.Width, picture.Height);
        byte[] bytes;
        lock (picture)
        {
            var data = picture.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { bytes = new byte[data.Stride * data.Height]; Marshal.Copy(data.Scan0, bytes, 0, bytes.Length); }
            finally { picture.UnlockBits(data); }
        }
        return SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(), BitmapPixelFormat.Bgra8, all.Width, all.Height, BitmapAlphaMode.Ignore);
    }

    /// <summary>A part of this shape that begins at the top of the picture, as high as it can be, with the faces in it.</summary>
    public static (RectangleF Part, bool Cuts) FromTop(Size picture, Seen seen, float shape)
    {
        float h = Math.Min(picture.Height, picture.Width / shape), w = h * shape;
        (double Cost, RectangleF Part, bool Cuts) best = (double.MaxValue, default, false);
        const int steps = 30;
        for (int i = 0; i <= steps; i++)
        {
            var part = new RectangleF((picture.Width - w) * i / steps, 0, w, h);
            double Shown(RectangleF r) => RectangleF.Intersect(r, part) is { IsEmpty: false } s ? s.Width * s.Height / (r.Width * r.Height) : 0;
            bool cuts = seen.Words.Any(r => Shown(r) is > .05 and < .97);
            double cost = .2 * Math.Abs(i - steps / 2) / steps + (cuts ? .4 : 0); // people matter more than words here
            for (int f = 0; f < seen.Faces.Length; f++) if (Shown(seen.Faces[f]) is var share and < .99) cost += (f == 0 ? 2 : share < .05 ? .5 : 1.5) * (f == 0 ? 1 : .6 * seen.Faces[f].Width / seen.Faces[0].Width);
            if (cost < best.Cost) best = (cost, part, cuts);
        }
        return (best.Part, best.Cuts);
    }

    /// <summary>The best part for this many keys. Cuts: some words are cut through whatever part is taken.</summary>
    public static (RectangleF Part, bool Cuts) Choose(Size picture, Seen seen, int columns, int rows)
    {
        float width = BlockArt.Wide(columns), height = BlockArt.Wide(rows), step = BlockArt.Side + BlockArt.Gap;
        float fill = Math.Max(width / picture.Width, height / picture.Height);
        (double Cost, RectangleF Part, bool Cuts) best = (double.MaxValue, default, false);
        for (int z = 0; z <= (seen.Faces.Length > 0 ? 6 : 0); z++)
        {
            float scale = fill * (1 + z * .06f), w = width / scale, h = height / scale;
            const int steps = 24;
            for (int ix = 0; ix <= steps; ix++)
                for (int iy = 0; iy <= steps; iy++)
                {
                    var part = new RectangleF((picture.Width - w) * ix / steps, (picture.Height - h) * iy / steps, w, h);
                    double cost = z * .05;
                    // Without anything to go by: the middle, and of a poster the upper part.
                    cost += .2 * Math.Abs(ix - steps / 2) / steps + .2 * Math.Abs(iy / (double)steps - (picture.Height > picture.Width ? .2 : .5));
                    bool cuts = false;
                    foreach (var r in seen.Words)
                    {
                        var shown = RectangleF.Intersect(r, part);
                        double share = shown.IsEmpty ? 0 : shown.Width * shown.Height / (r.Width * r.Height);
                        if (share is > .05 and < .97) { cost += 3; cuts = true; }
                    }
                    for (int f = 0; f < seen.Faces.Length; f++)
                    {
                        var r = seen.Faces[f];
                        double weight = f == 0 ? 1 : .6 * r.Width / seen.Faces[0].Width;
                        var shown = RectangleF.Intersect(r, part);
                        double share = shown.IsEmpty ? 0 : shown.Width * shown.Height / (r.Width * r.Height);
                        if (share < .99) { cost += weight * (f == 0 ? 2 : share < .05 ? .5 : 1.5); continue; }
                        cost += weight * (Off((r.X + r.Width / 2 - part.X) * scale) + Off((r.Y + r.Height / 2 - part.Y) * scale));
                    }
                    if (cost < best.Cost) best = (cost, part, cuts);
                }
        }
        return (best.Part, best.Cuts);
        // 0 in the middle of a key, 1 in the middle of the space between two.
        double Off(float at) { float inside = at % step - BlockArt.Side / 2f; if (inside > step / 2) inside -= step; return Math.Pow(Math.Abs(inside) / (step / 2), 1.5); }
    }
}
