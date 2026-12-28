using System.Text;
using System.Text.Json.Nodes;

namespace SideVideo;

/// <summary>
/// The helper of the Side Video extension. Chrome starts it (native messaging) when a video goes fullscreen and stops
/// it afterwards. Messages are JSON with the length in front, over stdin and stdout.
///   in:  { cmd: "on", side: "left"|"right", tall: "top"|"bottom", fits }   a video went fullscreen: the side the video goes to, on a
///                                              wide monitor and on one on its side. fits: the page
///                                              itself puts the video there, so the window can stay as it is
///                                              was: where Chrome's window was before, [x, y, width, height] as parts of the monitor
///        { cmd: "fits", fits }                 the same, when it changed
///        { cmd: "bars", bars, taskbar }        what comes between three videos: "black", "melt" or "controls", and whether the taskbar stays; also with "on" and "cover"
///        { cmd: "toggle" }                     between the side and the whole monitor
///        { cmd: "off" }                        it left fullscreen
///        { cmd: "tabs", tabs: [{ id, title, image }] }   other tabs with a video, to choose for the free space
///        { cmd: "arrow", key, app }            like Win with that arrow key (its code); app: with the app beside it in front
///        { cmd: "click", x, y }                like a click there on the empty part
///        { cmd: "cover", video, side, tall, chosen }   the video goes in or out in a moment: see Curtain. Answer: state "covered"
///                                              video: its place in the page, { x, y, w, h, dpr, iw, ih }. chosen: not where Chrome's window is, but there
///        { cmd: "drawn" }                      the page has the video in its place
///        { cmd: "land", video }                out of fullscreen: where the video is in the page now
///        { cmd: "muted", muted }               whether the tab's sound is off: see Bar
///        { cmd: "key", key }                  an arrow or Enter for the choice, for tests
///        { cmd: "press" }                      press the key with which the page puts its video in fullscreen
///   out: { state: "sound"|"only"|"leave" }    clicked on the bar above it; "nobar": the bar is gone
///        { state: "tab", side: id }            that tab was chosen
///        { state: "side"|"whole"|"off"|"none", side: "left"|"right"|"top"|"bottom" }
/// </summary>
internal static class Program
{
    public static readonly string Dir = Environment.GetEnvironmentVariable("SIDE_VIDEO_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".side-video");
    private static readonly Stream Out = Console.OpenStandardOutput();

    private static readonly object LogGate = new();

    public static void Log(string text)
    {
        try
        {
            var file = new FileInfo(Path.Combine(Dir, "log.txt"));
            if (file.Exists && file.Length > 200_000) file.Delete();
            lock (LogGate) File.AppendAllText(file.FullName, $"{DateTime.Now:MM-dd HH:mm:ss.fff} {text}\n");
        }
        catch { }
    }

    private static void Main(string[] args)
    {
        if (Setup.Handles(args)) return; // a double click, in the build for other people
        if (args.Contains("--beside")) { VideoWindow.TestBeside(); return; } // diagnostics: what is beside each browser window now
        if (args is ["--curtain", ..]) { Directory.CreateDirectory(Dir); _ = Win.GetDesktopWindow(); Curtain.Test(args); return; } // diagnostics: the way in and out
        if (args is ["--melt", ..]) { Directory.CreateDirectory(Dir); Melt.Test(args); return; } // diagnostics: between two videos
        if (args is ["--picker", ..]) { Directory.CreateDirectory(Dir); Picker.Test(args); return; } // diagnostics: the choice
        // Chrome starts this in its own folder, which would then stay locked for an update.
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
        Directory.CreateDirectory(Dir);
        Taskbar.Recover();
        Bar.Clicked += what => VideoWindow.Answer(what);
        VideoWindow.Changed += (state, side) => Send(new JsonObject { ["state"] = state, ["side"] = side });
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { VideoWindow.Release(); Taskbar.Finish(); };
        try
        {
            var input = Console.OpenStandardInput();
            var head = new byte[4];
            while (input.ReadAtLeast(head, 4, false) == 4)
            {
                int length = BitConverter.ToInt32(head);
                if (length is <= 0 or > 1_000_000) break;
                var body = new byte[length];
                if (input.ReadAtLeast(body, length, false) < length) break;
                var m = JsonNode.Parse(body);
                switch ((string?)m?["cmd"])
                {
                    case "bars": VideoWindow.SetShrink((bool?)m["shrink"]); VideoWindow.SetBars((string?)m["bars"], (bool?)m["taskbar"]); break;
                    case "on": VideoWindow.SetShrink((bool?)m["shrink"]); VideoWindow.SetBars((string?)m["bars"], (bool?)m["taskbar"]); VideoWindow.TakeOver((string?)m["side"], (string?)m["tall"], (bool?)m["fits"] == true, (m["was"] as JsonArray)?.Select(x => (double)x!).ToArray()); break;
                    case "cover":
                        VideoWindow.SetBars((string?)m["bars"], (bool?)m["taskbar"]);
                        VideoWindow.Cover(m["video"], (string?)m["side"], (string?)m["tall"], (bool?)m["chosen"] == true);
                        VideoWindow.Covered();
                        break;
                    case "muted": Bar.SetMuted((bool?)m["muted"] == true); break;
                    case "drawn": VideoWindow.Drawn(); break;
                    case "land": VideoWindow.Land(m["video"]); break;
                    case "fits": VideoWindow.SetFits((bool?)m["fits"] == true); break;
                    case "tabs":
                        VideoWindow.SetTabs((m["tabs"] as JsonArray ?? []).Select(t => new Picker.Tab((int)t!["id"]!, (string?)t["title"] ?? "", (string?)t["image"] ?? "")).ToList());
                        break;
                    case "click": VideoWindow.ClickEmpty((int?)m["x"] ?? 0, (int?)m["y"] ?? 0); break;
                    case "arrow": VideoWindow.Arrow((int?)m["key"] ?? 0, (bool?)m["app"] == true); break;
                    case "key": Picker.Press((int?)m["key"] ?? 0); break;
                    case "toggle": VideoWindow.Toggle(); break;
                    case "off": VideoWindow.Release(); break;
                    case "press": Win.Chord(0x11, 0x12, 0x10, 0x87); break; // Ctrl+Alt+Shift+F24
                }
            }
        }
        catch (Exception e) { Log("stopped: " + e.Message); }
        VideoWindow.Release(); // Chrome closed, or the extension let go
        Curtain.Reveal();
        Curtain.Wait(800);
        VideoWindow.Settle();
        Taskbar.Finish();
    }

    private static void Send(JsonObject m)
    {
        var body = Encoding.UTF8.GetBytes(m.ToJsonString());
        try { lock (Out) { Out.Write(BitConverter.GetBytes(body.Length)); Out.Write(body); Out.Flush(); } }
        catch (IOException) { } // Chrome is gone
    }
}
