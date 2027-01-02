<!-- top: made by catalog.ps1 from catalog.json -->

# Video Snap

Put a video in Chrome on one side of the screen and keep the rest free. Also fills a wide screen, or puts the video in a small window.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You watch a series, a stream or YouTube on a wide or second screen and want the video on one side, without black bars, and your work or game beside it. |
| **You do not need it when** | You only watch in full screen, or in another browser than Chrome. |
| **You need** | Chrome. Installs its own extension; also works without a Stream Deck |
| **Works on** | Keys |
| **Your first step** | Download it and follow the steps for Chrome. Then open a video and press the new button in the player, or put the key Video Snap on your Stream Deck. |

**What it does**

- Puts the video on one side and keeps the rest free
- Fills a wide screen with the video
- Or a small window that stays on top
- Also works without a Stream Deck

**What it adds to your other plugins**

- [Volume & Launcher](volume-and-launcher.md): a volume dial or app key can put your video on one side of the screen

**Goes well with**

- [VPN Control](vpn-control.md): series that are only in another country

## Everything it can do

<!-- /top -->

A Chrome extension for Windows that snaps a video to one side of the screen, without black bars, and leaves the rest free for another app or a second video. On a wide monitor the video goes left or right, on a vertical one to the top or bottom, with up to three videos above each other. It adds its own button to the video player, and works on its own or from the **Video Snap on / off** gesture of App Volume and App Key in Volume & Launcher. Its own texts are in Dutch.

**[Download Video Snap for Windows](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Video-Snap.exe)** (64-bit; no PowerShell or .NET needed)

1. Double-click the file and click **Install**. It installs the extension and the small Windows helper that places the windows, for your account only, and with a Stream Deck also the [three keys](#video-snap-keys), which you confirm in Stream Deck. The file is not signed, so Windows can warn about an unknown publisher.
2. Follow the steps for Chrome that the installer shows.
3. Refresh the tabs that were open.

Loading only the extension is not enough: without the helper there is no choice of apps beside the video.

**An app is too wide?** With Windows scaling at 125% or 150% many apps need more than the free space. Right-click the Video Snap icon and turn on **Video kleiner maken als een app niet past**: such an app then gets the room it needs and the video becomes a little smaller. Off by default, so the video keeps the full height.

**Updating**: run the new file; close Chrome first when it says so. **Removing**: run `"%LOCALAPPDATA%\VideoSnap\hulpprogramma\SideVideoHost.exe" --remove` and remove the extension in Chrome.

**Building it yourself** (needs the .NET 10 SDK): run `VideoSnap\install.ps1` and load `VideoSnap\extension`. Run `install.ps1 -Remove` to undo it. `package.ps1` makes the installer.

## Video Snap keys

Three keys for the video you watch in Chrome. They are in the [Video Snap installer](video-snap.md). A key shows whether it is on, and is dimmed without a video. Press again to go back.

- **Video Snap**: the video to one side of the screen, the rest free.
- **Zoom to Fill**: fills a wide screen with the video. Presses the button of the separate Chrome extension **Zoom to Fill - Ultrawide Video** where that has one; on other services, such as SkyShowtime, or without that extension, Video Snap fills the screen itself.
- **Picture-in-Picture**: the video in Chrome's own small window, which stays on top.

The keys need version 1.14 or newer of the [Video Snap extension](video-snap.md) and go to the video that plays; when none plays, to the one you used last. Chrome only allows Video Snap and Picture-in-Picture after a key press in the page, so the window with the video comes to the front for a moment; after Picture-in-Picture you are back where you were. A warning sign means it did not work, for example because no video is open.

**Look**, for each key: **Border** (dark with a blue border, filled while it is on), **Icon** (only the icon, blue while it is on) or **Color** (your own background, with a ring while it is on). With **One block** on, keys with a border that are beside each other share one border.
