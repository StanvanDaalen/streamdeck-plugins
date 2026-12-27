using NAudio.CoreAudioApi;

namespace DiscordControl;

/// <summary>Discord's volume in the Windows volume mixer (every Discord sound on every output device), 0-100%.</summary>
internal static class Mixer
{
    private static readonly string[] Names = { "Discord", "DiscordPTB", "DiscordCanary" };

    private static void Each(Action<SimpleAudioVolume> action)
    {
        if (Store.Testing) return;
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                try
                {
                    var manager = device.AudioSessionManager;
                    manager.RefreshSessions();
                    var sessions = manager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        if (s.IsSystemSoundsSession) continue;
                        string name;
                        try { using var p = System.Diagnostics.Process.GetProcessById((int)s.GetProcessID); name = p.ProcessName; }
                        catch { continue; }
                        if (Names.Contains(name, StringComparer.OrdinalIgnoreCase)) action(s.SimpleAudioVolume);
                    }
                }
                catch (Exception e) { Store.Log("mixer: " + e.Message); }
            }
        }
    }

    /// <summary>Discord's mixer volume in percent, or null when Discord is not in the mixer.</summary>
    public static int? Volume()
    {
        float? max = null;
        Each(v => { var x = v.Volume; if (max == null || x > max) max = x; });
        return max is { } m ? (int)Math.Round(m * 100) : null;
    }

    public static bool Muted()
    {
        bool any = false, all = true;
        Each(v => { any = true; if (!v.Mute) all = false; });
        return any && all;
    }

    /// <summary>Sets every Discord sound in the mixer; false when Discord is not there.</summary>
    public static bool SetVolume(int percent)
    {
        bool any = false;
        float value = Math.Clamp(percent, 0, 100) / 100f;
        Each(v => { any = true; v.Volume = value; if (value > 0 && v.Mute) v.Mute = false; });
        return any;
    }
}
