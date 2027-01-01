using System.Drawing;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using GameVolume;

namespace CameraControl;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // Stream Deck starts us inside the plugin folder; anything we launch would keep it locked. Work from the user folder.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        PanelArt.Log = Log.Write;
        DialSize.Logger = Log.Write;
        if (Arg("--assets") is { } dir) { Art.WriteAssets(dir); return 0; }
        if (Arg("--art") is { } art) { Pictures(art); return 0; }
        // Diagnostic: --do "setup Desk;wait 3000;pan -5;tracking" moves the real camera and says where it went.
        if (Arg("--do") is { } steps) { await Try(steps); return 0; }

        var port = Arg("-port"); var uuid = Arg("-pluginUUID"); var register = Arg("-registerEvent");
        if (port == null || uuid == null || register == null) return 1;
        try { await new Plugin(int.Parse(port), uuid, register).RunAsync(); }
        catch (Exception e) { Log.Write("fatal: " + e); return 1; }
        return 0;
    }

    private static void Pictures(string dir)
    {
        void Save(string name, string url) => File.WriteAllBytes(Path.Combine(dir, name + ".png"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        var l = Setups.Load(null);
        int shot = 0;
        foreach (var m in new[] { Bold.Camera(new(-19, 2, 100, 0), "pan", false, false), Bold.Camera(new(60, 2, 100, 0), "pan", false, false), Bold.Camera(new(0, 30, 100, 0), "tilt", false, false), Bold.Camera(new(0, -20, 100, 0), "tilt", false, false),
            Bold.Camera(new(0, 0, 240, 0), "pan", false, true), Bold.Camera(new(-19, -65, 100, 0), "pan", true, false), Bold.Camera(new(0, 100, 100, 0), "tilt", false, false), Bold.Camera(new(0, -60, 100, 0), "tilt", false, false), Bold.Camera(new(30, 0, 100, 0), "pan", false, false), Bold.Camera(new(40, 0, 100, Device.Tracking), "pan", false, false), Bold.Camera(new(-50, 20, 100, Device.Tracking), "tilt", false, false), Bold.Camera(new(-5, 0, 100, 1), "pan", false, false), Bold.Camera(new(-19, -65, 100, 0), "tilt", true, false), Bold.Camera(new(-19, -65, 100, 0), "zoom", true, false), Bold.LookingAway(), Bold.Closed(true), Bold.Following(l.Count, null) }.Concat(l.Select((s, i) => Bold.Setup(s, i, l.Count, i is 1 or 3, false, i == 3, i == 3 ? "AI tracking" : i == 1 ? "In use" : "Tap to use", () => Art.FilmOf(s.Name) is { } f ? GameVolume.Movement.Picture(f, i == 1 ? "on" : "off", "", 99999, out _) : null, GameVolume.Glyph.Camera, null, 0))))
            using (var b = GameVolume.BoldDial.Still(null, m)) b.Save(Path.Combine(dir, $"bold-{shot++:00}.png"));
        Save("dial-pan", Art.Dial(new(-50, -13, 140, 0), "pan", false, true, false, true));
        Save("dial-tilt", Art.Dial(new(12, 20, 100, 0), "tilt", false, true, false, true));
        Save("dial-tracking", Art.Dial(new(-8, -9, 100, 1), "pan", false, true, true, true));
        Save("dial-away", Art.Dial(new(0, -65, 100, 0), "pan", true, true, false, true));
        Save("dial-zoom", Art.Dial(new(-140, -80, 400, 0), "zoom", false, true, false, true));
        Save("dial-center", Art.Dial(new(0, 0, 100, 0), "pan", false, true, false, true));
        Save("dial-far", Art.Dial(new(-145, 100, 100, 0), "pan", false, true, false, true));
        Save("dial-zoom-tracking", Art.Dial(new(-8, -9, 140, 1), "zoom", false, true, true, true));
        Save("dial-none", Art.Dial(default, "pan", false, false, false, true));
        Save("dial-asleep", Art.Asleep(false));
        Save("setups-empty", Art.SetupsDial(new List<Setup>(), 0, false, true, null, Color.White, true, false));
        for (int i = 0; i < l.Count; i++)
        {
            Save("setups-" + i, Art.SetupsDial(l, i, i == 3, i == 5, i == 3 ? "AI tracking" : null, Art.On, true, i % 2 == 0, Art.FilmOf(l[i].Name) is { } film ? Movement.Picture(film, i == 3 ? "on" : "off", "", 99999, out _) : null));
            Save("key-setup-" + i, Art.LookKey(Look.Of("", ""), l[i].Name, Art.IconOf(l[i].Name, null), i == 5 ? l[i].Photo : null, i == 3, i is 2 or 5, i != 4));
        }
        foreach (var icon in new[] { "up", "down", "left", "right", "zoomIn", "zoomOut", "ahead", "text:1×", "text:5°", "text:1°", "spot", "check", "typing" })
            foreach (var (look, color) in new[] { ("border", ""), ("icon", ""), ("color", "#f2c230"), ("classic", "") })
                foreach (var (state, on, dim) in new[] { ("normal", false, false), ("chosen", true, false), ("dim", false, true) })
                    Save($"new-{icon.Replace("text:", "").Replace("×", "x").Replace("°", "deg")}-{look}-{state}", Art.LookKey(Look.Of(look, color), icon is "spot" or "check" ? "Spot 1" : null, icon, null, on, false, true, dim));
        for (int t = 0; t < Art.TypingTime; t += 100) Save($"typing-{t:000}", Art.LookKey(Look.Of("border", ""), null, "typing:" + t, null, true, false, true));
        foreach (var (look, color) in new[] { ("classic", ""), ("border", ""), ("icon", ""), ("color", ""), ("color", "#f2c230") })
            foreach (var icon in new[] { "person", "keyboard", "tracking", "away" })
                foreach (var state in new[] { "normal", "chosen", "dim", "looksaway", "nocamera" })
                    foreach (var name in new[] { null, "Name" })
                        Save($"look-{look}{color.TrimStart('#')}-{icon}-{state}{(name == null ? "" : "-name")}", Art.LookKey(Look.Of(look, color), name, icon, null, state == "chosen", state == "looksaway", state != "nocamera", state == "dim"));
    }

    private static async Task Try(string steps)
    {
        var c = new Camera { Watched = true };
        await Task.Delay(2500);
        static string Name((Setup? Setup, bool Tracking, bool Away) x) => x.Setup?.Name ?? (x.Tracking ? "tracking" : "-");
        void Show(string what) => Console.WriteLine($"{DateTime.Now:ss.fff} {what,-16} connected={c.Connected} pan={c.Pose.Pan:0.0} tilt={c.Pose.Tilt:0.0} zoom={c.Pose.Zoom} mode={c.Pose.Mode} away={c.Away} setup={c.Active(Setups.Load(c.Serial))?.Name} chosen={Name(c.Chosen(Setups.Load(c.Serial)))}");
        Show("start");
        foreach (var step in steps.Split(';'))
        {
            var p = step.Split(' ', 2);
            var list = Setups.Load(c.Serial);
            switch (p[0])
            {
                case "setup": c.Go(list.First(s => s.Name == p[1])); break;
                case "pan": c.Nudge(double.Parse(p[1]), 0); break;
                case "tilt": c.Nudge(0, double.Parse(p[1])); break;
                case "zoom": c.NudgeZoom(int.Parse(p[1])); break;
                case "tracking": c.ToggleTracking(); break;
                case "spot": c.Go(new Pose(double.Parse(p[1]), 0, 100, 0)); break;
                case "zoomkey": c.Zoom(int.Parse(p[1])); break;
                case "cycle": c.Cycle(list); break;
                case "track": c.Track(); break;
                case "away": c.ToggleAway(list); break;
                case "center": c.Center(); break;
                case "check": using (var d = Device.Open()!) { var (sp, st) = d.Standard(); Console.WriteLine($"         standard UVC pan={sp} tilt={st} asleep={d.Asleep()}"); } break;
                case "watch": // what the camera itself tells, while we leave it alone
                    using (var d = Device.Open()!)
                        for (var until = DateTime.UtcNow.AddMilliseconds(int.Parse(p[1])); DateTime.UtcNow < until; await Task.Delay(400)) { var r = d.Read(); var (sp, st) = d.Standard(); Console.WriteLine($"         {DateTime.Now:ss.fff} zoom={r.Zoom} mode={r.Mode} pan={r.Pan:0.0}/{sp} tilt={r.Tilt:0.0}/{st}"); }
                    break;
                case "wait": await Task.Delay(int.Parse(p[1])); break;
            }
            Show(step);
        }
    }
}

internal static class Log
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanCamera");
    private static readonly object Lock = new();

    public static void Write(string msg)
    {
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var path = Path.Combine(Dir, "plugin.log");
                if (new FileInfo(path) is { Exists: true, Length: > 1_000_000 }) File.Move(path, Path.ChangeExtension(path, ".old.log"), true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
            }
            catch { }
        }
    }
}
