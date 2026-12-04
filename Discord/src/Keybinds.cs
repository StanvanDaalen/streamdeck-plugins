using System.Runtime.InteropServices;

namespace DiscordControl;

/// <summary>
/// Mute and deafen without logging in: the plugin presses two keybinds you add once in Discord (User Settings > Keybinds).
/// Ctrl+Shift+Alt with a numpad key, which games and other apps rarely use.
/// </summary>
public static class Keybinds
{
    private const byte Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Numpad7 = 0x67, Numpad9 = 0x69;

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);

    /// <summary>Presses Discord's mute or deafen keybind; false when Discord is not running.</summary>
    public static bool Toggle(bool deafen)
    {
        bool running = false;
        foreach (var name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name)) { running = true; p.Dispose(); }
        if (!running) return false;
        // With real scan codes and short pauses, so Discord's global keybinds see every key.
        var keys = new[] { Ctrl, Shift, Alt, deafen ? Numpad9 : Numpad7 };
        foreach (var k in keys) { keybd_event(k, (byte)MapVirtualKey(k, 0), 0, UIntPtr.Zero); Thread.Sleep(15); }
        Thread.Sleep(40);
        for (int i = keys.Length - 1; i >= 0; i--) { keybd_event(keys[i], (byte)MapVirtualKey(keys[i], 0), 2, UIntPtr.Zero); Thread.Sleep(15); }
        Store.Log("keybind: " + (deafen ? "deafen" : "mute"));
        return true;
    }
}
