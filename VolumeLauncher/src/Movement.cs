using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameVolume;

/// <summary>
/// Icons that move, from your own files: with "motion":"name" in its settings a key plays %APPDATA%\StanMotion\name.json when
/// it is pressed or goes on or off. Shared by the key plugins; each one only tells what state a key is in.
/// A file: {"frames":[png in base64, …], "states":{"on":[0,1,…], "off":[…], "tap":[…]}}, 50 ms a frame. A list is what plays when
/// the key gets that state and its last frame is how it stays ("on<off" is for coming from one other state, when that moves differently); "tap" plays at a press of a key that has no state; with "tap2", "tap3" … too it is one of them.
/// Behind the icon is the color of the block (Block.cs). It plays once and then sends nothing.
/// </summary>
internal static class Movement
{
    private const int Frame = 50, Fade = 320;
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanMotion");

    private sealed record Film(string[] Frames, Dictionary<string, int[]> States);
    private static readonly ConcurrentDictionary<string, Film> Films = new();

    private sealed class Playing
    {
        public required string Name; public required Film Film; public required Func<JsonObject, Task> Send;
        public string State = "", Own = "#ffffff", Shown = "", Text = "";
        public double Strength = 1; public bool Lit, WasLit, Running;
        public Func<(double Away, double Part, bool Still)>? Light;
        public int[]? List; public long Since = -99999, LitSince = -99999;
    }
    private static readonly ConcurrentDictionary<string, Playing> Keys = new();

    // A file that is not there yet (or still being written) is looked for again the next time the key is drawn.
    private static Film? Load(string name)
    {
        if (Films.TryGetValue(name, out var known)) return known;
        if (Read(name) is not { } film) return null;
        return Films[name] = film;
    }

    private static Film? Read(string n)
    {
        try
        {
            if (n.AsSpan().ContainsAny("/\\:")) return null;
            var path = Path.Combine(Dir, n + ".json");
            if (!File.Exists(path)) path = Path.Combine(Path.Combine(AppContext.BaseDirectory, "..", "motion"), n + ".json"); // one that came with the plugin
            if (!File.Exists(path)) return null;
            using var d = JsonDocument.Parse(File.ReadAllBytes(path));
            var frames = d.RootElement.GetProperty("frames").EnumerateArray().Select(f => f.GetString()!).ToArray();
            var states = d.RootElement.GetProperty("states").EnumerateObject().ToDictionary(s => s.Name, s => s.Value.EnumerateArray().Select(v => v.GetInt32()).ToArray());
            return states.Values.All(s => s.Length > 0 && s.All(i => i >= 0 && i < frames.Length)) ? new(frames, states) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>One picture (a png in base64) of a film, for a dial that shows the icon of a key. Null: there is no such film.</summary>
    /// <param name="ms">How long ago it got this state; past the end is how it stays.</param>
    /// <param name="still">Nothing moves any more.</param>
    public static string? Picture(string name, string state, string before, long ms, out bool still)
    {
        still = true;
        if (Load(name) is not { } film) return null;
        var list = film.States.GetValueOrDefault($"{state}<{before}") ?? film.States.GetValueOrDefault(state) ?? film.States.GetValueOrDefault("off") ?? film.States.Values.First();
        long step = ms / Frame;
        still = step >= list.Length - 1;
        return film.Frames[list[still ? ^1 : (int)step]];
    }

    /// <summary>Hears what Stream Deck says about a key; called by <see cref="Block.Heard"/>.</summary>
    public static void Heard(string id, string? what)
    {
        if (what is "willAppear" or "willDisappear") { Keys.TryRemove(id, out _); return; }
        if (what == "keyDown") Tap(id);
    }

    /// <summary>Plays the press of a key without a state.</summary>
    public static void Tap(string id)
    {
        if (!Keys.TryGetValue(id, out var k) || !k.Film.States.TryGetValue("tap", out var tap)) return;
        // "tap2", "tap3" and so on: every press plays another one.
        var others = k.Film.States.Where(s => s.Key.StartsWith("tap", StringComparison.Ordinal) && s.Value != k.List).Select(s => s.Value).ToList();
        if (others.Count > 1) tap = others[Random.Shared.Next(others.Count)];
        lock (k) (k.List, k.Since) = (tap, Environment.TickCount64);
        Go(id, k);
    }

    /// <summary>Whether this key plays a film; then this draws the key and the plugin does not have to.</summary>
    /// <param name="own">The color of the key, for when its block has none.</param>
    /// <param name="strength">Below 0.5: it can do nothing now.</param>
    /// <param name="lit">The full color behind the icon.</param>
    /// <param name="light">Where the full color is, for keys it slides between: how many keys further, how much of it, and whether it is there.</param>
    /// <param name="text">A word under the icon that changes by itself, such as the time left.</param>
    public static bool Show(string id, string state, string own, Func<JsonObject, Task> send, double strength = 1, bool lit = false, string text = "", Func<(double Away, double Part, bool Still)>? light = null)
    {
        var name = Block.Setting(id, "motion");
        if (name.Length == 0 || Load(name) is not { } film) { Keys.TryRemove(id, out _); return false; }
        long now = Environment.TickCount64;
        bool first = !Keys.TryGetValue(id, out var k) || k.Name != name;
        if (first) Keys[id] = k = new() { Name = name, Film = film, Send = send, State = state, WasLit = lit, Lit = lit };
        lock (k!)
        {
            if (k.State != state)
            {
                var list = film.States.GetValueOrDefault($"{state}<{k.State}") ?? film.States.GetValueOrDefault(state);
                k.State = state;
                if (list != null) (k.List, k.Since) = (list, now);
            }
            if (k.Lit != lit) (k.WasLit, k.Lit, k.LitSince) = (k.Lit, lit, now);
            (k.Own, k.Strength, k.Text, k.Light) = (own, strength, text, light);
        }
        Go(id, k);
        return true;
    }

    /// <summary>The key shows something else for a while; the next <see cref="Show"/> starts it again.</summary>
    public static void Stop(string id) => Keys.TryRemove(id, out _);

    private static void Go(string id, Playing k)
    {
        lock (k) { if (k.Running) return; k.Running = true; }
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    string image; bool still;
                    lock (k)
                    {
                        long now = Environment.TickCount64;
                        (image, still) = Draw(id, k, now);
                        if (still && image == k.Shown || !ReferenceEquals(Keys.GetValueOrDefault(id), k)) { k.Running = false; return; }
                        if (image == k.Shown) image = ""; else k.Shown = image;
                    }
                    if (image.Length > 0) await k.Send(new JsonObject { ["event"] = "setImage", ["context"] = id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
                    await Task.Delay(Frame);
                }
            }
            catch (Exception) { lock (k) k.Running = false; } // Stream Deck went away
        });
    }

    private static (string Image, bool Still) Draw(string id, Playing k, long now)
    {
        int step = (int)((now - k.Since) / Frame);
        var rest = k.Film.States.GetValueOrDefault(k.State) ?? k.Film.States.GetValueOrDefault("tap") ?? k.Film.States.Values.First();
        bool playing = k.List != null && step < k.List.Length;
        int frame = playing ? k.List![step] : rest[^1];
        double t = Math.Clamp((now - k.LitSince) / (double)Fade, 0, 1), eased = 1 - Math.Pow(1 - t, 3);
        double lit = k.Lit == k.WasLit ? k.Lit ? 1 : 0 : k.Lit ? eased : 1 - eased;
        using var place = Block.Use(Block.Of(id));
        var slide = k.Light?.Invoke();
        // A scene is wiped in from the left and out to the right; everything else fades.
        var back = Block.WashSvg(k.Own, k.Strength, always: true) + (slide is { } s ? Block.LitSvg(k.Own, s.Part, s.Away) : lit > 0 ? Block.LitSvg(k.Own, lit, k.Name.StartsWith("sc.", StringComparison.Ordinal), k.Lit) : "");
        var svg = "<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' width='144' height='144' viewBox='0 0 144 144'>" + back
            + $"<image x='0' y='0' width='144' height='144' opacity='{(k.Strength < .5 ? ".45" : "1")}' xlink:href='data:image/png;base64,{k.Film.Frames[frame]}'/>" + (k.Text.Length == 0 ? "" : $"<text x='72' y='118' font-family='Segoe UI' font-size='20' font-weight='600' text-anchor='middle' fill='#fff'>{System.Net.WebUtility.HtmlEncode(k.Text)}</text>") + Block.RimSvg(k.Own) + "</svg>";
        return ("data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)), !playing && (slide?.Still ?? t >= 1));
    }
}
