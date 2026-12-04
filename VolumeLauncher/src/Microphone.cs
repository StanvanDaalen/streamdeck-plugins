using NAudio.CoreAudioApi;

namespace GameVolume;

/// <summary>
/// Mute for the Windows microphone (the default recording device, and the default communications device when
/// that is another one), so Discord, Teams and games all stop hearing you at once.
/// </summary>
public static class Microphone
{
    /// <summary>Mutes or unmutes; returns the new state, or null when there is no microphone.</summary>
    public static bool? ToggleMute()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var devices = Defaults(en);
            if (devices.Count == 0) return null;
            bool mute = !devices[0].AudioEndpointVolume.Mute;
            foreach (var d in devices) { d.AudioEndpointVolume.Mute = mute; d.Dispose(); }
            SettingsStore.Log("microphone " + (mute ? "muted" : "on"));
            return mute;
        }
        catch (Exception e) { SettingsStore.Log("microphone: " + e.Message); return null; }
    }

    private static List<MMDevice> Defaults(MMDeviceEnumerator en)
    {
        var list = new List<MMDevice>();
        foreach (var role in new[] { Role.Console, Role.Communications })
        {
            try
            {
                if (!en.HasDefaultAudioEndpoint(DataFlow.Capture, role)) continue;
                var d = en.GetDefaultAudioEndpoint(DataFlow.Capture, role);
                if (list.Any(x => x.ID == d.ID)) d.Dispose(); else list.Add(d);
            }
            catch { }
        }
        return list;
    }
}
