using System.Drawing;
using GameVolume;

namespace SonosControl;

/// <summary>The dial in the Bold look.</summary>
internal sealed partial class Plugin
{
    private static readonly Color Warm = BoldArt.Hex("#D08A4A");

    private BoldModel BoldOf(Ctx c)
    {
        var now = _home.Now; var g = _home.Online ? GroupOf(c) : null; var k = Str(c, PanelArt.RingKey, "app") is { Length: 7 } own ? BoldArt.Hex(own) : Warm;
        if (g == null) return new() { Kind = BoldModel.Kinds.Media, Color = BoldDial.Grey, Off = true, Title = "Sonos", Below = _home.Online ? "Room not found" : "No speakers", PictureKey = "none", Picture = BoldDial.Tile(Glyph.Box, BoldDial.Grey) };
        var play = now.PlayOf(g); var only = OnlyRoom(c, g); var level = LevelOf(g, only) ?? new Level(0, false); int volume = VolumeOf(g, only) ?? 0;
        string room = only != null ? Names.Of(only, now) : g.Rooms.Count > 1 && g.Rooms.Count == now.Rooms.Count() ? "All rooms"
            : (Str(c, "room", "auto") is var mineId && g.Rooms.FirstOrDefault(r => r.Id == mineId) is { } mine ? Names.Of(mine, now) : Names.Of(g.Lead, now)) + (g.Rooms.Count > 1 ? $" + {g.Rooms.Count - 1}" : "");
        if (DateTime.UtcNow < c.TurningUntil) return BoldModel.Volume(k, room, volume, level.Muted);
        bool paused = play.State == "PAUSED_PLAYBACK"; string song = play.OnTv ? "TV" : play.Title;
        Bitmap? cover = !play.OnTv && (play.Now || paused) && CoverOf(play) is { } bytes ? Covers.GetValue(bytes, b => { try { return new(new Bitmap(new MemoryStream(b))); } catch (ArgumentException) { return new(null); } }).Value : null;
        return new()
        {
            Kind = BoldModel.Kinds.Game, Color = k, Title = (play.Now || paused) && song.Length > 0 ? song : room, Below = (play.Now || paused) && song.Length > 0 ? room : "Stopped",
            Value = volume, Word = level.Muted ? "Mute" : "", Fill = level.Muted ? 0 : volume / 100.0, PictureKey = (play.Cover ?? "") + (cover != null),
            Picture = cover != null ? BoldDial.Photo(cover, k) : BoldDial.Tile(play.OnTv ? Glyph.Television : Glyph.Box, k),
        };
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], System.Runtime.CompilerServices.StrongBox<Bitmap?>> Covers = new();
}
