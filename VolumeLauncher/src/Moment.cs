using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>Something else on a key for a moment, such as the arrow of the soundboard that flies off and comes back.</summary>
internal static class Moment
{
    private const int Frame = 40;
    private sealed class Going { public required long Start; public required double End; public required Func<double, string?> Draw; public required Func<JsonObject, Task> Send; }
    private static readonly ConcurrentDictionary<string, Going> Busy = new();

    public static void Gone(string id) => Busy.TryRemove(id, out _);

    /// <summary>For every picture of the plugin: true while its key still moves; it ends with the last one.</summary>
    public static bool Holds(string id) => Busy.ContainsKey(id);

    /// <summary>Shows something else on a key for a while, a picture every 40 ms; then what the plugin drew last.</summary>
    /// <param name="draw">The picture after so many milliseconds; null: the same as before.</param>
    public static void Play(string id, double ms, Func<double, string?> draw, Func<JsonObject, Task> send) => Start(id, new() { Start = Environment.TickCount64, End = ms, Draw = draw, Send = send });

    private static int _running;

    private static void Start(string id, Going going)
    {
        Busy[id] = going;
        if (Interlocked.Exchange(ref _running, 1) == 0) _ = Task.Run(Run);
    }

    private static Task Show(Func<JsonObject, Task> send, string id, string picture) =>
        send(new JsonObject { ["event"] = "setImage", ["context"] = id, ["moment"] = true, ["payload"] = new JsonObject { ["image"] = picture, ["target"] = 0 } });

    private static async Task Run()
    {
        while (true)
        {
            long began = Environment.TickCount64;
            foreach (var (id, going) in Busy)
                try
                {
                    double t = Environment.TickCount64 - going.Start;
                    if (t < going.End) { if (going.Draw(Math.Max(0, t)) is { } picture && Busy.ContainsKey(id)) await Show(going.Send, id, picture); continue; }
                    if (!Busy.TryRemove(new(id, going)) || LastPicture.Of(id) is not { } last) continue;
                    await Show(going.Send, id, last);
                    if (LastPicture.Of(id) is { } newer && newer != last && !Busy.ContainsKey(id)) await Show(going.Send, id, newer); // drawn at that very moment
                }
                catch (Exception) { Busy.TryRemove(new(id, going)); } // Stream Deck went away
            if (Busy.IsEmpty)
            {
                Interlocked.Exchange(ref _running, 0);
                if (Busy.IsEmpty || Interlocked.Exchange(ref _running, 1) != 0) return;
            }
            await Task.Delay((int)Math.Clamp(Frame - (Environment.TickCount64 - began), 5, Frame));
        }
    }

    /// <summary>cubic-bezier(x1, y1, x2, y2) of CSS.</summary>
    internal static double Ease(double t, double x1, double y1, double x2, double y2)
    {
        if (t <= 0 || t >= 1) return Math.Clamp(t, 0, 1);
        double low = 0, high = 1, s = t;
        for (int i = 0; i < 24; i++)
        {
            double x = 3 * x1 * s * (1 - s) * (1 - s) + 3 * x2 * s * s * (1 - s) + s * s * s;
            if (x < t) low = s; else high = s;
            s = (low + high) / 2;
        }
        return 3 * y1 * s * (1 - s) * (1 - s) + 3 * y2 * s * s * (1 - s) + s * s * s;
    }
}
