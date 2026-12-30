using System.Drawing;
using System.Text.Json.Nodes;
using Windows.Media;

namespace StanSpotify;

/// <summary>
/// Only in the test build (tests/deck.py): Spotify as three songs in memory, so nothing on this PC plays or changes.
/// The covers and the length come from the folder STANSPOTIFY_TEST_COVERS (1.png, 2.png, 3.png).
/// </summary>
internal sealed partial class SpotifyMedia
{
    private static readonly (string Title, string Artist, int Seconds)[] Songs =
    {
        ("Africa", "TOTO", 295), ("Bohemian Rhapsody - Remastered 2011", "Queen", 354), ("Don't You (Forget About Me) - Extended Version", "Simple Minds, Another Artist", 260),
    };
    private int _song;
    private TimeSpan _from = TimeSpan.FromSeconds(70);
    private DateTime _since = DateTime.UtcNow;
    private bool _plays = Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_PAUSED") == null, _shuffles;
    private MediaPlaybackAutoRepeatMode _repeats = MediaPlaybackAutoRepeatMode.None;

    public static bool IsRunning => Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_CLOSED") == null && !File.Exists(Path.Combine(Path.GetTempPath(), "StanSpotifyTest", "closed"));

    private TimeSpan At => _plays ? _from + (DateTime.UtcNow - _since) : _from;

    public Task RefreshAsync()
    {
        if (!IsRunning) { State = MediaState.Empty; return Task.CompletedTask; }
        var (title, artist, seconds) = Songs[_song];
        var key = $"{title}\u0001{artist}";
        if (key != _trackKey)
        {
            (_trackKey, _title, _artist) = (key, title, artist);
            using var src = new Bitmap(Path.Combine(Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_COVERS")!, _song + 1 + ".png"));
            var crop = Middle(src);
            (_backdrop, _backdropDim, _keyCover, _cover) = (Backdrop(src, crop, 150), Backdrop(src, crop, 215), Square(src, crop), new CoverArt(key, Whole(src, crop)));
        }
        State = Wanted(new MediaState(true, _plays, title, artist, _keyCover, At, TimeSpan.FromSeconds(seconds), _shuffles, _repeats, true, _backdrop, _backdropDim, _keyCover, DateTime.UtcNow, _cover));
        return Task.CompletedTask;
    }

    private Task Skip(int by) { _song = (_song + by + Songs.Length) % Songs.Length; (_from, _since) = (TimeSpan.Zero, DateTime.UtcNow); Log.Write("fake: song " + _song); return Task.CompletedTask; }
    private void Set(bool plays) { (_from, _since, _plays) = (At, DateTime.UtcNow, plays); Want(playing: plays); }

    public Task PlayPause() { Set(!_plays); return Task.CompletedTask; }
    public Task Play() { Set(true); return Task.CompletedTask; }
    public Task Pause() { Set(false); return Task.CompletedTask; }
    public Task Next() => Skip(1);
    public Task Previous() => Skip(-1);
    public Task Seek(TimeSpan position) { (_from, _since) = (position, DateTime.UtcNow); Log.Write("fake: seek " + position); return Task.CompletedTask; }
    public Task ToggleShuffle() { _shuffles = !_shuffles; Want(shuffle: _shuffles); return Task.CompletedTask; }
    public Task CycleRepeat()
    {
        _repeats = _repeats switch { MediaPlaybackAutoRepeatMode.None => MediaPlaybackAutoRepeatMode.List, MediaPlaybackAutoRepeatMode.List => MediaPlaybackAutoRepeatMode.Track, _ => MediaPlaybackAutoRepeatMode.None };
        Want(repeat: _repeats);
        return Task.CompletedTask;
    }
}

internal static class TestPaint
{
    /// <summary>Paints dials as Stream Deck would: a JSON list of {layout, items, out}.</summary>
    public static void Run(string file)
    {
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        foreach (var d in JsonNode.Parse(File.ReadAllText(file))!.AsArray())
        {
            if (d!["queue"] is { } queue)
            {
                // The queue dial: {queue: [[title, artist, picture file]], look, out}.
                string Url(JsonNode? f) { using var s = File.OpenRead((string)f!); return SpotifyMedia.Cover(s, 160)!; }
                var rows = queue.AsArray().Select(r => new QueueArt.Row((string)r![0]!, (string)r[1]!, Url(r[2]))).ToList();
                var url = (string)d["look"]! == "next" ? QueueArt.Scroll(rows, (int)d["at"]!, true).Url : QueueArt.Draw(rows, "", true, (string)d["look"]!);
                using var dial = GameVolume.LayoutPainter.Paint(dir, "layouts/lyrics.json", new Dictionary<string, JsonNode?> { ["canvas"] = new JsonObject { ["value"] = url }, ["ring"] = new JsonObject { ["value"] = GameVolume.PanelArt.Ring("#1DB954", true, 1f) } });
                dial.Save((string)d["out"]!);
                continue;
            }
            if (d!["title"] is { } title)
            {
                // The three keys of the wide title: {title, artist, year, at, length (seconds), out}.
                using var wide = new Bitmap(3 * BlockArt.Side + 2 * BlockArt.Gap, BlockArt.Side);
                using var on = Graphics.FromImage(wide);
                TimeSpan at = TimeSpan.FromSeconds((double)d["at"]!), length = TimeSpan.FromSeconds((double)d["length"]!);
                for (int key = 0; key < 3; key++)
                {
                    using var one = BlockArt.Title(Plugin.SongWords(key, 3, (string)title!, (string)d["artist"]!, (string?)d["year"], at, length), at / length, true, true, key, 3);
                    on.DrawImage(one, key * (BlockArt.Side + BlockArt.Gap), 0, BlockArt.Side, BlockArt.Side);
                }
                wide.Save((string)d["out"]!);
                continue;
            }
            using var bmp = GameVolume.LayoutPainter.Paint(dir, (string)d!["layout"]!, d["items"]!.AsObject().ToDictionary(p => p.Key, p => p.Value));
            bmp.Save((string)d["out"]!);
        }
    }
}
