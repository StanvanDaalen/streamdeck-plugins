using NAudio.CoreAudioApi;

namespace PS5Plugin;

/// <summary>
/// "Sound through: Windows": the console is heard without OBS, because Windows ("Listen to this device") or the
/// card's own app plays the capture card. The volume is then the input level of the card in Windows, so it also
/// counts for anything that records the card. On or off comes from the sound alone.
/// </summary>
public sealed class WindowsCard : IDisposable
{
    private const float SoundThreshold = 0.004f; // about -48 dB, as in Detector
    private readonly MMDevice _device;
    private DateTime _lastSound = DateTime.MinValue;
    private float? _asked, _got;
    private static string? _lastError;

    public string Id { get; }
    public Ps5State State { get; private set; } = Ps5State.Unknown;

    private WindowsCard(MMDevice device) { _device = device; Id = device.ID; }

    public static WindowsCard? Open(string id)
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            var d = e.GetDevice(id);
            _ = d.AudioEndpointVolume.MasterVolumeLevelScalar; // throws when Windows cannot set this card
            _ = d.AudioMeterInformation.MasterPeakValue;
            return new WindowsCard(d);
        }
        catch (Exception e)
        {
            if (_lastError != e.Message) Log.Write("windows card: " + e.Message); // tried every 2 s: once per kind of error
            _lastError = e.Message;
            return null;
        }
    }

    /// <summary>The recording devices that are connected now.</summary>
    public static List<(string Id, string Name)> All()
    {
        var list = new List<(string, string)>();
        try
        {
            using var e = new MMDeviceEnumerator();
            foreach (var d in e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                using (d) try { list.Add((d.ID, d.FriendlyName)); } catch { }
        }
        catch (Exception e) { Log.Write("recording devices: " + e.Message); }
        return list;
    }

    public float? Volume
    {
        get
        {
            try
            {
                var v = _device.AudioEndpointVolume.MasterVolumeLevelScalar;
                // Some cards only know coarse steps: 35% can read back as 33%. Keep what was asked, or turning gets stuck.
                return _got is { } g && Math.Abs(v - g) < 0.0005f ? _asked : v;
            }
            catch { return null; }
        }
    }

    public bool Muted { get { try { return _device.AudioEndpointVolume.Mute; } catch { return false; } } }

    public void SetVolume(float value)
    {
        value = Math.Clamp(value, 0f, 1f);
        try
        {
            _device.AudioEndpointVolume.MasterVolumeLevelScalar = value;
            _asked = value;
            _got = _device.AudioEndpointVolume.MasterVolumeLevelScalar;
        }
        catch (Exception e) { Log.Write("card volume: " + e.Message); }
    }

    public void SetMute(bool mute)
    {
        try { _device.AudioEndpointVolume.Mute = mute; } catch (Exception e) { Log.Write("card mute: " + e.Message); }
    }

    public float? Peak { get { try { return _device.AudioMeterInformation.MasterPeakValue; } catch { return null; } } }

    /// <summary>Several times a second. The level can count in the peak, so a quiet setting lowers what counts as sound.</summary>
    public void Sample()
    {
        if (Peak is not { } peak) return;
        float gain = 1f;
        try { gain = Math.Clamp(MathF.Pow(10f, _device.AudioEndpointVolume.MasterVolumeLevel / 20f), 0.02f, 1f); } catch { }
        if (peak > SoundThreshold * gain) _lastSound = DateTime.UtcNow;
    }

    /// <summary>Every 2 s. Muted or at 0 there is nothing to hear, so the last known state stays.</summary>
    public void Decide()
    {
        if (DateTime.UtcNow - _lastSound < TimeSpan.FromSeconds(20)) State = Ps5State.On;
        else if (Muted || Volume is null or < 0.01f) _lastSound = State == Ps5State.On ? DateTime.UtcNow : _lastSound;
        else State = Ps5State.Off;
    }

    public void Dispose() { try { _device.Dispose(); } catch { } }
}
