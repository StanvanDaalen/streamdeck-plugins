using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace StanSpotify;

/// <summary>
/// The volume slider in the window of the Spotify app, moved the way a screen reader does it: no mouse, no window in front.
/// Spotify refuses the volume of some speakers (Sonos: "Restricted device") to other programs, but its own slider changes
/// them. That slider goes in steps of 10%.
/// </summary>
internal static class Slider
{
    private const int ControlType = 30003, SliderControl = 50015, RangeValue = 10003;
    private static CUIAutomation? _uia;
    private static IUIAutomationRangeValuePattern? _found;

#if TEST
    public static int? Made; // the slider of the made up Spotify
    public static bool Set(int percent) { Made = percent; Log.Write("fake: slider " + percent); return true; }
#else
    /// <summary>False when the Spotify window is not open (only in the tray), or shows no slider.</summary>
    public static bool Set(int percent)
    {
        var task = Task.Run(() =>
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    _found ??= Find();
                    if (_found == null) return false;
                    _found.SetValue(Math.Clamp(percent, 0, 100) / 100.0);
                    return true;
                }
                catch (Exception e) when (e is COMException or InvalidOperationException) { _found = null; } // Spotify drew its bar anew
            }
            return false;
        });
        try { return task.Wait(TimeSpan.FromSeconds(3)) && task.Result; }
        catch (Exception e) { Log.Write("slider: " + e.GetBaseException().Message); return false; }
    }
#endif

    private const int ButtonControl = 50000, TogglePattern = 10015, InvokePattern = 10000;

    /// <summary>
    /// Chooses a speaker in Spotify's own list of devices, as you do by hand: the song goes on there at the same place. For the
    /// speakers that Spotify lets no other program choose. The list is open for a moment. False when it is not in there.
    /// </summary>
    /// <param name="marks">Its name, number or network name; one of them is enough.</param>
    public static bool Choose(params string?[] marks)
    {
#if TEST
        Log.Write("fake: choose " + string.Join(" ", marks));
        return false;
#else
        var task = Task.Run(() =>
        {
            _uia ??= new CUIAutomation();
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("Spotify"))
                using (p)
                {
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    var window = _uia.ElementFromHandle(p.MainWindowHandle);
                    if (Devices(window) is not { } button) continue;
                    bool open = button.CurrentToggleState == ToggleState.ToggleState_On;
                    if (open) { button.Toggle(); Thread.Sleep(500); button = Devices(window) ?? button; } // open for a while: an old list
                    button.Toggle();
                    try
                    {
                        for (int i = 0; i < 15; i++)
                        {
                            Thread.Sleep(300);
                            var all = window.FindAll(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(ControlType, ButtonControl));
                            for (int k = 0; k < all.Length; k++)
                                if (IsRow(all.GetElement(k), marks) && all.GetElement(k).GetCurrentPattern(InvokePattern) is IUIAutomationInvokePattern row)
                                { row.Invoke(); Thread.Sleep(400); return true; }
                        }
                        return false;
                    }
                    finally { if (!open && Devices(window) is { } again && again.CurrentToggleState == ToggleState.ToggleState_On) again.Toggle(); }
                }
            return false;
        });
        try { return task.Wait(TimeSpan.FromSeconds(12)) && task.Result; }
        catch (Exception e) { Log.Write("devices: " + e.GetBaseException().Message); return false; }
#endif
    }

    /// <summary>
    /// Speakers found on the home network have a button without a name. The hint beside it is called "onClickHint", followed by the
    /// name and network name of the speaker, or by its number once Spotify knows it.
    /// </summary>
    private static bool IsRow(IUIAutomationElement button, string?[] marks)
    {
        try
        {
            return _uia!.RawViewWalker.GetNextSiblingElement(button)?.CurrentAutomationId is { } hint && hint.StartsWith("onClickHint", StringComparison.Ordinal)
                && marks.Any(m => m is { Length: > 5 } && hint.Contains(m, StringComparison.OrdinalIgnoreCase));
        }
        catch (COMException) { return false; } // the list was drawn anew
    }

    /// <summary>The button that opens the list: in any language the last one before the volume slider that goes on and off.</summary>
    private static IUIAutomationTogglePattern? Devices(IUIAutomationElement window)
    {
        var want = _uia!.CreateOrCondition(_uia.CreatePropertyCondition(ControlType, ButtonControl), _uia.CreatePropertyCondition(ControlType, SliderControl));
        for (int i = 0; i < 4; i++)
        {
            var all = window.FindAll(TreeScope.TreeScope_Descendants, want);
            IUIAutomationTogglePattern? last = null;
            for (int k = 0; k < all.Length; k++)
            {
                var e = all.GetElement(k);
                if (e.GetCurrentPattern(RangeValue) is IUIAutomationRangeValuePattern r && r.CurrentMinimum == 0 && r.CurrentMaximum == 1) return last;
                if (e.GetCurrentPattern(TogglePattern) is IUIAutomationTogglePattern t) last = t;
            }
            Thread.Sleep(300);
        }
        return null;
    }

    private static IUIAutomationRangeValuePattern? Find()
    {
        _uia ??= new CUIAutomation();
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("Spotify"))
            using (p)
            {
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                // The page only tells what is in it after it was asked once.
                for (int i = 0; i < 4; i++)
                {
                    var all = _uia.ElementFromHandle(p.MainWindowHandle).FindAll(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(ControlType, SliderControl));
                    // In any language: the timeline goes to the length of the song and the sidebar to its width, only the volume from 0 to 1.
                    for (int k = 0; k < all.Length; k++)
                        if (all.GetElement(k).GetCurrentPattern(RangeValue) is IUIAutomationRangeValuePattern r && r.CurrentMinimum == 0 && r.CurrentMaximum == 1 && r.CurrentIsReadOnly == 0) return r;
                    Thread.Sleep(300);
                }
            }
        return null;
    }
}
