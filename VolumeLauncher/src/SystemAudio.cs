using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace GameVolume;

/// <summary>
/// A Windows output device: its id, its name and the line below it (your own, or Windows': "Speakers" on
/// "Focusrite USB Audio"), Windows' own name and line, and whether it is worn (headphones, headset).
/// </summary>
public sealed record OutputDevice(string Id, string Name, string Adapter, bool Headphones, string AutoName, string AutoAdapter, bool AutoHeadphones = false);

/// <summary>
/// The Windows volume itself: the volume and mute of an output device (the default one, or one you choose),
/// switching the default output device, and the microphone's volume and mute.
/// </summary>
public static class SystemAudio
{
    private static readonly object Lock = new();
    private static MMDeviceEnumerator? _enumerator;

    private static T? With<T>(Func<MMDeviceEnumerator, T?> f, string what)
    {
        lock (Lock)
        {
            try { return f(_enumerator ??= new MMDeviceEnumerator()); }
            catch (Exception e)
            {
                SettingsStore.Log($"system audio ({what}): {e.Message}");
                _enumerator = null;
                return default;
            }
        }
    }

    /// <summary>All active output devices, in Windows' order.</summary>
    public static List<OutputDevice> Outputs() => With(en =>
    {
        var list = new List<OutputDevice>();
        foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (d) list.Add(Describe(d));
        }
        return list;
    }, "list") ?? new();

    /// <summary>The device id of Windows' default output device, or null.</summary>
    public static string? DefaultId() => With(en =>
    {
        if (!en.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return null;
        using var d = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return d.ID;
    }, "default");

    /// <summary>The chosen device when it is connected, otherwise Windows' default output device.</summary>
    public static OutputDevice? Device(string? id) => With(en => Use(en, id, Describe), "device");

    public static (float Volume, bool Muted)? Level(string? id) => With<(float, bool)?>(en =>
        Use<(float, bool)?>(en, id, d => (d.AudioEndpointVolume.MasterVolumeLevelScalar, d.AudioEndpointVolume.Mute)), "level");

    public static void SetVolume(string? id, float value) => With(en => Use(en, id, d =>
    {
        d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(value, 0f, 1f);
        return true;
    }), "set volume");

    public static void SetMute(string? id, bool mute) => With(en => Use(en, id, d =>
    {
        d.AudioEndpointVolume.Mute = mute;
        return true;
    }), "mute");

    private static T? Use<T>(MMDeviceEnumerator en, string? id, Func<MMDevice, T> f)
    {
        MMDevice? d = null;
        if (!string.IsNullOrEmpty(id))
        {
            try { d = en.GetDevice(id); if (d.State != DeviceState.Active) { d.Dispose(); d = null; } }
            catch { d = null; }
        }
        if (d == null)
        {
            if (!en.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return default;
            d = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        using (d) return f(d);
    }

    /// <summary>What Windows says about a device: its name, its hardware and whether it is worn, read at <see cref="At"/>.</summary>
    private sealed record Raw(string Name, string Adapter, bool Worn, DateTime At);

    /// <summary>
    /// Reading a device's names takes Windows tens of milliseconds per device (more with Bluetooth or many devices), and
    /// the dials ask for them on every frame. So they are read once per device and again only after a while (a device
    /// renamed in Windows shows after at most that long). Which devices there are is still asked every time: that is fast.
    /// </summary>
    private static readonly Dictionary<string, Raw> Known = new();
    private static readonly TimeSpan KnownFor = TimeSpan.FromSeconds(30);

    /// <summary>Reads every device's names again on the next request, for the settings panel.</summary>
    public static void Forget()
    {
        lock (Lock) Known.Clear();
    }

    private static OutputDevice Describe(MMDevice d)
    {
        var id = d.ID;
        if (!Known.TryGetValue(id, out var raw) || DateTime.UtcNow - raw.At > KnownFor)
        {
            raw = Read(d);
            if (Known.Count > 64) Known.Clear();
            Known[id] = raw;
        }
        var own = SettingsStore.Current.DeviceNames.GetValueOrDefault(id);
        // You can say yourself whether a device is headphones or speakers (any number of each).
        bool worn = own?.Kind is "headphones" or "speakers" ? own.Kind == "headphones" : raw.Worn;
        return new OutputDevice(id,
            raw.Name,
            string.IsNullOrWhiteSpace(own?.Label) ? raw.Adapter : own.Label.Trim(),
            worn, raw.Name, raw.Adapter, raw.Worn);
    }

    private static Raw Read(MMDevice d)
    {
        // "Speakers (Focusrite USB Audio)": the first part is the name you can change in Windows, the rest the hardware.
        var full = d.FriendlyName ?? "";
        string name = full, adapter = "";
        try { adapter = d.DeviceFriendlyName ?? ""; } catch { }
        int open = full.IndexOf(" (", StringComparison.Ordinal);
        if (open > 0)
        {
            name = full[..open];
            if (adapter.Length == 0) adapter = full[(open + 2)..].TrimEnd(')');
        }
        bool worn = false;
        try
        {
            var v = d.Properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor]?.Value;
            worn = v != null && Convert.ToInt32(v) is 3 or 5; // headphones, headset
        }
        catch { }
        if (!worn) worn = System.Text.RegularExpressions.Regex.IsMatch(full, "headphone|headset|koptelefoon|hoofdtelefoon|earbud|buds", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return new Raw(English(name.Trim()), adapter.Trim(), worn, DateTime.UtcNow);
    }

    // Windows names devices in its own language; the plugin is in English.
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Luidsprekers"] = "Speakers", ["Luidspreker"] = "Speaker", ["Hoofdtelefoon"] = "Headphones", ["Koptelefoon"] = "Headphones",
        ["Microfoon"] = "Microphone", ["Microfoonmatrix"] = "Microphone Array", ["Digitale audio"] = "Digital Audio",
        ["Lautsprecher"] = "Speakers", ["Kopfhörer"] = "Headphones", ["Mikrofon"] = "Microphone",
        ["Haut-parleurs"] = "Speakers", ["Casque"] = "Headphones", ["Altavoces"] = "Speakers", ["Auriculares"] = "Headphones",
    };

    private static string English(string name)
    {
        foreach (var (word, english) in Words)
            if (name.StartsWith(word, StringComparison.OrdinalIgnoreCase) && (name.Length == word.Length || !char.IsLetter(name[word.Length])))
                return english + name[word.Length..];
        return name;
    }

    /// <summary>Makes a device the default for everything (music, games and calls), like choosing it in the volume flyout.</summary>
    public static bool SetDefault(string id)
    {
        try
        {
            var config = (IPolicyConfig)new PolicyConfigClient();
            for (int role = 0; role < 3; role++)
                Marshal.ThrowExceptionForHR(config.SetDefaultEndpoint(id, role));
            Marshal.ReleaseComObject(config);
            return true;
        }
        catch (Exception e) { SettingsStore.Log("switch output: " + e.Message); return false; }
    }

    // ---------- microphone: the default recording device ----------

    public static (float Volume, bool Muted)? Microphone() => With<(float, bool)?>(en =>
    {
        if (!en.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications) && !en.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Console)) return null;
        using var d = en.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
            ? en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
            : en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
        return (d.AudioEndpointVolume.MasterVolumeLevelScalar, d.AudioEndpointVolume.Mute);
    }, "microphone");

    /// <summary>The default microphone's name and hardware, or null.</summary>
    public static OutputDevice? MicrophoneDevice() => With(en =>
    {
        if (!en.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Console)) return null;
        using var d = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        return Describe(d);
    }, "microphone name");

    /// <summary>Sets the microphone level (also of the communications microphone when that is another one); returns it.</summary>
    public static float? SetMicrophone(float value) => With<float?>(en =>
    {
        value = Math.Clamp(value, 0f, 1f);
        var seen = new HashSet<string>();
        bool any = false;
        foreach (var role in new[] { Role.Console, Role.Communications })
        {
            if (!en.HasDefaultAudioEndpoint(DataFlow.Capture, role)) continue;
            using var d = en.GetDefaultAudioEndpoint(DataFlow.Capture, role);
            if (!seen.Add(d.ID)) continue;
            d.AudioEndpointVolume.MasterVolumeLevelScalar = value;
            any = true;
        }
        return any ? value : null;
    }, "microphone level");

    // Windows has no public way to change the default device; this interface is what the Sound settings use.
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string id, IntPtr format);
        [PreserveSig] int GetDeviceFormat(string id, int defaultFormat, IntPtr format);
        [PreserveSig] int ResetDeviceFormat(string id);
        [PreserveSig] int SetDeviceFormat(string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod(string id, int defaultPeriod, IntPtr defaultPeriodOut, IntPtr minPeriod);
        [PreserveSig] int SetProcessingPeriod(string id, IntPtr period);
        [PreserveSig] int GetShareMode(string id, IntPtr mode);
        [PreserveSig] int SetShareMode(string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string id, int store, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue(string id, int store, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility(string id, int visible);
    }
}
