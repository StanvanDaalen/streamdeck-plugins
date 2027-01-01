# Help

[All plugins](../README.md)

## Chrome extensions

Video Snap, VPN Control, Setup and Volume & Launcher have a Chrome extension. Chrome lets no program install an extension like these. The app puts the files in the right folder and shows the last steps: turn on **Developer mode**, click **Load unpacked** and paste the folder. It sees by itself when Chrome has it, and you do this once. To see what is loaded it reads the list of extensions in your Chrome profiles, on your own PC; it sends nothing and changes nothing there.

## Remove a plugin

In Stream Deck, open **Preferences → Plugins**, select the plugin and click **–** (or right-click → Uninstall). Nothing else is installed on your PC. Settings and cached pictures stay behind in a small folder, which you can delete by hand: `%APPDATA%\StanGameVolume` (Volume & Launcher), `%APPDATA%\ScarlettSwitch`, `%APPDATA%\StanMonitor`, `%APPDATA%\StanSpotify`, `%APPDATA%\StanDiscord`, `%APPDATA%\StanF1`, `%APPDATA%\StanHue`, `%APPDATA%\StanCamera`, `%APPDATA%\StanClipper`, `%APPDATA%\StanDeck` (shared by the dials), and for the Volume & Launcher Chrome extension `%LOCALAPPDATA%\Stream Deck Now Playing` (remove the extension in `chrome://extensions` first). Console Audio Dial keeps everything in its own plugin folder.

The app itself is one file you can delete. Opened from the key, it is in `%LOCALAPPDATA%\Stream Deck Plugins`.

## Linux

F1 Party Control also runs on Linux. Install [OpenDeck](https://github.com/nekename/OpenDeck), open its **Plugins** tab and choose the downloaded [F1-Party-Control.streamDeckPlugin](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/F1-Party-Control.streamDeckPlugin).

## A plugin cannot be updated or removed

If Stream Deck says it cannot remove or update a plugin from version 1.1.77 or older, close the apps you started from its keys or dials (such as Steam, a game, Spotify or Chrome) or restart the PC, then try again. Newer versions no longer have this problem.

## Coming from an older version

Audio and Launcher are now one plugin, **Volume & Launcher**, and the Scarlett keys are in the separate **Scarlett Switch** plugin. Install Volume & Launcher over Audio: your Game Volume and App Volume dials keep working. Then remove the old Launcher plugin in Stream Deck and place your Game and App keys again from the Volume & Launcher category. If you use the Scarlett keys, also install Scarlett Switch and place those keys again.
