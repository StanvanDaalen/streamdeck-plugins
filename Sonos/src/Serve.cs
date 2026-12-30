using System.Text.Json.Nodes;

namespace SonosControl;

/// <summary>For the dials of Better Spotify: the volume of the speakers that Spotify plays on.</summary>
internal sealed partial class Plugin
{
    // Tests with made up speakers answer under a name of their own, or not at all.
    private static readonly string? RemoteName = Environment.GetEnvironmentVariable("STAN_SONOS_REMOTE") ?? (Finder.Testing ? null : "sonos");
    private DateTime _served = DateTime.MinValue;

    private async Task<JsonObject> OnRemote(JsonObject m)
    {
        string? cmd = m["cmd"] is JsonValue v && v.TryGetValue(out string? name) ? name : null;
        // Without a key or dial of this plugin in view nobody keeps up with the speakers.
        if ((_contexts.Count == 0 && _panel == null || !_home.Online) && DateTime.UtcNow - _served > TimeSpan.FromSeconds(2)) { _served = DateTime.UtcNow; await _home.Refresh(true); }
        var now = _home.Now;
        if (!_home.Online || now.Groups.Where(g => now.PlayOf(g) is { State: not "STOPPED", OnTv: false } p && (p.Uri.StartsWith("x-sonos-vli:", StringComparison.Ordinal) ? p.Uri.Contains("spotify", StringComparison.Ordinal) : p.Now && p.Uri.StartsWith("x-rincon-queue:", StringComparison.Ordinal)))
            .OrderByDescending(g => now.PlayOf(g).Now).FirstOrDefault() is not { } g) return new JsonObject { ["volume"] = null };
        // Spotify goes back to the PC: what the speakers play from a queue of their own, and quiet once it plays there.
        if (cmd == "song") return now.PlayOf(g).Connect || !now.PlayOf(g).Now ? new JsonObject() : await Music.Rest(g.Lead);
        if (cmd == "quiet") { await Home.Pause(g.Lead); Wake(); return new JsonObject { ["ok"] = true }; }
        var level = LevelOf(g, null);
        bool muted = level?.Muted == true;
        await WithGate(async () =>
        {
            if (cmd == "turn" && Number(m["by"]) is { } by)
            {
                if (TurnVolume(g, null, by, null)) muted &= by <= 0;
                await RenderAll();
            }
        });
        if (cmd == "mute")
        {
            await Home.SetGroupMute(g.Lead, !muted);
            muted = !muted;
            Wake();
        }
        return new JsonObject { ["volume"] = VolumeOf(g, null), ["muted"] = muted, ["connect"] = now.PlayOf(g).Uri.StartsWith("x-sonos-vli:", StringComparison.Ordinal), ["playing"] = now.PlayOf(g).Now };
    }
}
