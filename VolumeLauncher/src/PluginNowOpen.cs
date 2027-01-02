using System.Drawing;
using System.Drawing.Imaging;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// The key Now Open: only what you are really busy with, a game, a series or video you watch (also while it is paused), or AI you worked in,
/// during the last hours and as long as it is open: after an episode you still go back to your AI. One thing: a press brings it to the front. More: a press goes to the next one.
/// </summary>
internal sealed partial class Plugin
{
    private sealed record OpenThing(string Id, string Picture, Action Show);

    private static readonly string[] AiApps = { "claude", "chatgpt", "codex", "herdr-app", "herdr" };
    /// <summary>An AI chat in the browser, by the title of its tab.</summary>
    private static readonly Regex AiPage = new(@"(^|[-–|] )(Claude|ChatGPT|Google Gemini|Gemini|Codex)( [-–] (Google Chrome|.*Edge|Opera).*)?$");
    private static readonly TimeSpan Stays = TimeSpan.FromHours(4);

    private (IntPtr Window, string? Exe, DateTime At) _ai;
    /// <summary>What was in front last, of the things that count.</summary>
    private string _inFront = "";
    private readonly Dictionary<string, (Bitmap From, string Picture)> _openPictures = new();

    /// <summary>Every second: which of them is in front.</summary>
    private void LookAtFront()
    {
        var window = Native.GetForegroundWindow();
        if (window == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(window, out uint pid);
        if (_game?.Pids.Contains((int)pid) == true) { _inFront = "game"; return; }
        if (Native.ProcessPath(pid) is not { } exe) return;
        var app = Path.GetFileNameWithoutExtension(exe);
        var title = Native.WindowTitle(window);
        if (AiApps.Contains(app, StringComparer.OrdinalIgnoreCase)) (_ai, _inFront) = ((window, exe, DateTime.UtcNow), "ai");
        else if (!StreamingServices.IsBrowser(app)) return;
        else if (AiPage.IsMatch(title)) (_ai, _inFront) = ((window, null, DateTime.UtcNow), "ai");
        else if (SeriesNow() is { } v && v.App.Equals(app, StringComparison.OrdinalIgnoreCase) && v.Page.Length > 1 && title.Contains(StreamingServices.WithoutCount(v.Page), StringComparison.OrdinalIgnoreCase)) _inFront = "series";
    }

    /// <summary>What plays, else what you paused last: you pause it to go on in your AI, and then want to go back.</summary>
    private BrowserVideo? SeriesNow() => _open.Select(x => x.Video).Where(v => !v.Muted && (v.Playing || v.Stopped > 0 && StoppedFor(v) < Stays))
        .OrderByDescending(v => v.Playing).ThenByDescending(v => v.Playing ? v.Used : v.Stopped).FirstOrDefault();

    private List<OpenThing> OpenThings()
    {
        var list = new List<OpenThing>();
        if (_game is { } game) list.Add(new("game", OpenPicture("game:" + game.Entry.Id, _art.LargeIcon(game), false), () => WindowControl.Activate(game.Window)));
        if (SeriesNow() is { } v && _open.First(x => x.Video == v).Item is var w)
        {
            var service = WatchHistory.Of(v, DateTime.UtcNow)?.Info;
            var info = BrowserVideos.Info(v) with { Service = v.Service };
            // The logo of the service: a small picture of an episode says less.
            var picture = service != null && ServiceLogos.Tile(service.Id, G.EpisodeArt) is { } logo ? OpenPicture("service:" + service.Id, logo, true, service.Color) : SeriesArt.Nothing(SeriesArt.Look.Border);
            list.Add(new("series", picture, () => _ = Task.Run(() =>
            {
                if (BrowserTabs.Find(v.App, info) is { } tab) { WindowControl.Activate(tab.Window); if (!tab.Selected) tab.Select(); }
                else if (WindowControl.FindWindow(v.App, info.WindowText) is var window && window != IntPtr.Zero) WindowControl.Activate(window);
            })));
        }
        if (_ai.Window != IntPtr.Zero && DateTime.UtcNow - _ai.At < Stays && Native.IsWindow(_ai.Window))
        {
            var window = _ai.Window;
            var icon = _ai.Exe is { } exe ? _art.ForExe("ai:" + Path.GetFileName(exe), exe) : null;
            list.Add(new("ai", icon != null ? OpenPicture(icon.Id, icon.KeyIcon, false) : SeriesArt.Spark(), () => WindowControl.Activate(window)));
        }
        return list;
    }

    /// <summary>Square with round corners; a poster shows its upper part.</summary>
    private string OpenPicture(string key, Bitmap from, bool fill, string? back = null)
    {
        if (_openPictures.TryGetValue(key, out var known) && known.From == from) return known.Picture;
        const int size = 172;
        using var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        lock (from)
            using (var g = ArtworkService.HighQuality(b))
            using (var shape = PanelArt.Rounded(new RectangleF(0, 0, size, size), 30))
            {
                using var fillWith = new SolidBrush(ColorTranslator.FromHtml(back ?? "#23262d"));
                if (fill) g.FillPath(fillWith, shape);
                using var whole = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (var w = ArtworkService.HighQuality(whole))
                {
                    float scale = Math.Max(size / (float)from.Width, size / (float)from.Height);
                    w.DrawImage(from, new RectangleF((size - from.Width * scale) / 2, 0, from.Width * scale, from.Height * scale));
                }
                using var brush = new TextureBrush(whole);
                g.FillPath(brush, shape);
            }
        var picture = ArtworkService.DataUrl(b);
        if (_openPictures.Count > 40) _openPictures.Clear();
        _openPictures[key] = (from, picture);
        return picture;
    }

    private static int FrontOf(List<OpenThing> list, string front) => Math.Max(0, list.FindIndex(x => x.Id == front));

    private async Task PressNowOpen(SKey k)
    {
        LookAtFront();
        var list = OpenThings();
        if (list.Count == 0) { await Alert(k); return; }
        var next = list[(FrontOf(list, _inFront) + 1) % list.Count];
        _inFront = next.Id;
        if (SettingsStore.Testing) SettingsStore.Log("now open: " + next.Id); // a test leaves your windows alone
        else next.Show();
        await RenderKeys();
    }

    private string NowOpenImage(SKey k)
    {
        var list = OpenThings();
        return SeriesArt.NowOpen(k.Look, list.Select(x => x.Picture).ToList(), FrontOf(list, _inFront));
    }
}
