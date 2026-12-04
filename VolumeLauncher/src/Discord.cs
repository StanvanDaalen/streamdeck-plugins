namespace GameVolume;

/// <summary>
/// Mute and deafen inside Discord. Discord lets no plugin change its voice settings directly, so the plugin
/// presses two global keybinds you add once in Discord (User Settings > Keybinds). Those work in any game too.
/// </summary>
public static class Discord
{
    // Ctrl+Shift+Alt with a numpad key: Minecraft uses F13-F24 and letters, the Chrome extension Ctrl+Alt+Shift+M/K.
    private const byte Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Numpad7 = 0x67, Numpad9 = 0x69;
    public const string MuteKeys = "Ctrl + Shift + Alt + Numpad 7", DeafenKeys = "Ctrl + Shift + Alt + Numpad 9";

    public static bool IsDiscord(string app) =>
        app.Equals("discord", StringComparison.OrdinalIgnoreCase) || app.Equals("discordptb", StringComparison.OrdinalIgnoreCase)
        || app.Equals("discordcanary", StringComparison.OrdinalIgnoreCase);

    /// <summary>Presses Discord's mute or deafen keybind; false when Discord is not running.</summary>
    public static bool Toggle(bool deafen)
    {
        bool running = false;
        foreach (var name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name)) { running = true; p.Dispose(); }
        if (!running) return false;
        Native.ChordScan(Ctrl, Shift, Alt, deafen ? Numpad9 : Numpad7);
        SettingsStore.Log("discord: " + (deafen ? "deafen" : "mute"));
        return true;
    }
}
