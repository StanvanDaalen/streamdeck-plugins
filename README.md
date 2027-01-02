# Stream Deck plugins

Free plugins for the Elgato Stream Deck on Windows: sound, Discord, OBS, Spotify, Formula 1, your lights, your whole desk and more.

Every plugin stands on its own, so you only install what you want. Some do more together; where that is so, it says so.

**New here?** [Install the app](#install), then look at [Where to start](#where-to-start). **Looking for one thing?** See [Which plugin does what](#which-plugin-does-what).

**What you need:** Windows 10 or 11, a Stream Deck and the Stream Deck app 6.6 or newer. **Keys** work on every Stream Deck. **Dials** are the knobs of a Stream Deck +; without them, skip what says *Dials* only.

## Install

1. Download **[Stream-Deck-Plugins.exe](https://github.com/StanvanDaalen/streamdeck-plugins/releases/latest/download/Stream-Deck-Plugins.exe)** and open it.
2. Click **Install** behind a plugin you want.
3. Confirm it in Stream Deck, which asks for every plugin.
4. The app then shows what you need for that plugin, and which others can add something to it. Tick what you have a use for and install it together.
5. In the Stream Deck app, the plugin now has its own heading in the list at the right. Drag something from it onto a key or dial; its settings are below your Stream Deck.

![The app with all plugins](docs/app.png)

The app is small and needs nothing else. Under **Where to start** it tells what to install for what you do. Click a plugin to read what it is for, when you do not need it, your first step and what goes well with it. It also shows which ones you have and what has an update, and also gets what a plugin needs, such as its Chrome extension. It is not signed, so Windows may warn you the first time: choose **More info → Run anyway**.

**Rather one file?** Click **Download** behind a plugin below and double-click it. All files are in [one place](https://github.com/StanvanDaalen/streamdeck-plugins/releases/tag/plugins).

## Update

Install **Plugin Updates** from the same app and put its key on your Stream Deck. It shows how many plugins have an update; press it and click **Update all**. Stream Deck asks to confirm each one. Your keys, dials and settings stay.

Without that key, open Stream-Deck-Plugins.exe again. What is new is in [CHANGELOG.md](CHANGELOG.md).

## Where to start

Find what you do, and install what is under **Start with**. Put its keys on your Stream Deck first; add the rest when you miss something. Each page tells what the plugin is for, when you do not need it, and your first step.

<!-- start: made by catalog.ps1 from catalog.json -->

| What you do | Start with | Add later |
|---|---|---|
| **Gaming on your PC**<br>Volume of the game and of your friends, clips, and how your PC keeps up. | [Volume & Launcher](docs/plugins/volume-and-launcher.md), [Discord Control](docs/plugins/discord-control.md) | [Clipper Control](docs/plugins/clipper-control.md), [PC Stats](docs/plugins/pc-stats.md) |
| **Console on the same desk**<br>One monitor for your PC and your console, and the sound of both. | [Monitor](docs/plugins/monitor.md), [Console Audio Dial](docs/plugins/console-audio-dial.md) | [Discord Control](docs/plugins/discord-control.md) |
| **Streaming**<br>Scenes, going live, your camera and a break without mistakes. | [OBS Control](docs/plugins/obs-control.md), [Setup](docs/plugins/setup.md) | [Camera Control](docs/plugins/camera-control.md), [Discord Control](docs/plugins/discord-control.md), [Hue Control](docs/plugins/hue-control.md) |
| **Series and videos**<br>Go on where you stopped, beside your work, also from another country. | [Volume & Launcher](docs/plugins/volume-and-launcher.md), [Video Snap](docs/plugins/video-snap.md) | [VPN Control](docs/plugins/vpn-control.md), [Hue Control](docs/plugins/hue-control.md) |
| **Formula 1**<br>The race layout, flags and standings. Brings its own profile. | [F1 Party Control](docs/plugins/f1-party-control.md) | [Hue Control](docs/plugins/hue-control.md) |
| **Working at your desk**<br>Your apps in place, and never late for a call. | [Setup](docs/plugins/setup.md), [Calendar](docs/plugins/calendar.md) | [Pull Requests](docs/plugins/pull-requests.md), [Pages](docs/plugins/pages.md) |
| **Music**<br>Spotify and your speakers. | [Better Spotify](docs/plugins/better-spotify.md) | [Sonos Control](docs/plugins/sonos-control.md), [Scarlett Switch](docs/plugins/scarlett-switch.md) |

<!-- /start -->

Whatever you choose, also take **[Plugin Updates](docs/plugins/plugin-updates.md)**: Stream Deck does not tell you when these plugins have an update. With more keys than fit on one page, take **[Pages](docs/plugins/pages.md)**; with more dials than you have, **[Hold Dial Stack](docs/plugins/hold-dial-stack.md)**.

## Which plugin does what

Click a name for what it is for, what goes with it and everything it can do.

<!-- plugins: made by catalog.ps1 from catalog.json -->

### Sound & music

Volume, music and speakers.

| | Plugin | What it does | You need | |
|---|---|---|---|---|
| <img src="docs/icons/store/Volume-and-Launcher.png" width="48" alt=""> | **[Volume & Launcher](docs/plugins/volume-and-launcher.md)**<br><sub>Keys and dials</sub> | Volume of games, apps and Windows on dials. Keys that start, hide and close games and apps, and that continue your series. | Nothing. Optional: its Chrome extension, to show what a streaming site plays | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Volume-and-Launcher.streamDeckPlugin) |
| <img src="docs/icons/store/Better-Spotify.png" width="48" alt=""> | **[Better Spotify](docs/plugins/better-spotify.md)**<br><sub>Keys and dials</sub> | Spotify on dials and keys: your own action for every click, lyrics, the queue and playlists. | Spotify. Playlists, likes and the queue need Premium and a login | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Better-Spotify.streamDeckPlugin) |
| <img src="docs/icons/store/Sonos-Control.png" width="48" alt=""> | **[Sonos Control](docs/plugins/sonos-control.md)**<br><sub>Keys and dials</sub> | Put Sonos rooms together with one key, start music, and set the volume of each room on a dial. | Sonos speakers on your network | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Sonos-Control.streamDeckPlugin) |
| <img src="docs/icons/store/Scarlett-Switch.png" width="48" alt=""> | **[Scarlett Switch](docs/plugins/scarlett-switch.md)**<br><sub>Keys and dials</sub> | Switch a Focusrite Scarlett between speakers and headphones. | Focusrite Scarlett (4th generation) and Windows 11 25H2, with two free programs | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Scarlett-Switch.streamDeckPlugin) |
| <img src="docs/icons/store/Console-Audio-Dial.png" width="48" alt=""> | **[Console Audio Dial](docs/plugins/console-audio-dial.md)**<br><sub>Dials</sub> | Volume of a PlayStation, Xbox or Switch that you hear through a capture card. | A capture card. OBS is optional | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Console-Audio-Dial.streamDeckPlugin) |

### Calls, streaming & clips

Discord, OBS, your camera and your clips.

| | Plugin | What it does | You need | |
|---|---|---|---|---|
| <img src="docs/icons/store/Discord-Control.png" width="48" alt=""> | **[Discord Control](docs/plugins/discord-control.md)**<br><sub>Keys and dials</sub> | Mute, deafen, join and leave calls, the volume of each person, share your screen, and a soundboard. | Discord. The settings explain the one-time login | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Discord-Control.streamDeckPlugin) |
| <img src="docs/icons/store/OBS-Control.png" width="48" alt=""> | **[OBS Control](docs/plugins/obs-control.md)**<br><sub>Keys</sub> | Scenes, sources, going live, recording and saving a clip in OBS Studio. | OBS Studio with its WebSocket server on | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/OBS-Control.streamDeckPlugin) |
| <img src="docs/icons/store/Clipper-Control.png" width="48" alt=""> | **[Clipper Control](docs/plugins/clipper-control.md)**<br><sub>Keys and dials</sub> | Save clips with Clipper and see that it worked. Copy, play and shorten them. | The clip recorder Clipper | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Clipper-Control.streamDeckPlugin) |
| <img src="docs/icons/store/Camera-Control.png" width="48" alt=""> | **[Camera Control](docs/plugins/camera-control.md)**<br><sub>Keys and dials</sub> | Aim an Insta360 Link, go to the setups you saved, and switch AI tracking on and off. | Insta360 Link, Link 2 or Link 2 Pro | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Camera-Control.streamDeckPlugin) |

### Watching

Formula 1, videos and series.

| | Plugin | What it does | You need | |
|---|---|---|---|---|
| <img src="docs/icons/store/F1-Party-Control.png" width="48" alt=""> | **[F1 Party Control](docs/plugins/f1-party-control.md)**<br><sub>Keys and dials</sub> | Watch F1 with MultiViewer: open race and quali layouts, flags on your Hue lights, latency and volume. Comes with its own profiles. | MultiViewer. Also works on Linux with OpenDeck | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/F1-Party-Control.streamDeckPlugin) |
| <img src="docs/icons/store/Video-Snap.png" width="48" alt=""> | **[Video Snap](docs/plugins/video-snap.md)**<br><sub>Keys</sub> | Put a video in Chrome on one side of the screen and keep the rest free. Also fills a wide screen, or puts the video in a small window. | Chrome. Installs its own extension; also works without a Stream Deck | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Video-Snap.exe) |
| <img src="docs/icons/store/VPN-Control.png" width="48" alt=""> | **[VPN Control](docs/plugins/vpn-control.md)**<br><sub>Keys and dials</sub> | NordVPN for Chrome only: on, off and the country. Games and other apps keep their normal connection. | NordVPN and Chrome. Installs its own Chrome extension | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/VPN-Control.streamDeckPlugin) |

### PC & desk

Your screens, lights, windows and work.

| | Plugin | What it does | You need | |
|---|---|---|---|---|
| <img src="docs/icons/store/Setup.png" width="48" alt=""> | **[Setup](docs/plugins/setup.md)**<br><sub>Keys</sub> | Your whole desk on one key: your apps, websites and Chrome tabs, each in its own place. With a Be Right Back key for when you walk away. | Nothing. Its Chrome extension is for the tabs | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Setup.streamDeckPlugin) |
| <img src="docs/icons/store/Monitor.png" width="48" alt=""> | **[Monitor](docs/plugins/monitor.md)**<br><sub>Keys and dials</sub> | Switch a monitor between PC and console, and set brightness, HDR and Night light. | A monitor with DDC/CI, for switching and brightness | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Monitor.streamDeckPlugin) |
| <img src="docs/icons/store/PC-Stats.png" width="48" alt=""> | **[PC Stats](docs/plugins/pc-stats.md)**<br><sub>Keys and dials</sub> | Temperature, load, FPS, memory, network, ping and disk, with a graph, and the heaviest programs. | Core Temp or MSI Afterburner for the CPU temperature, RivaTuner for FPS | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/PC-Stats.streamDeckPlugin) |
| <img src="docs/icons/store/Hue-Control.png" width="48" alt=""> | **[Hue Control](docs/plugins/hue-control.md)**<br><sub>Keys and dials</sub> | Philips Hue lights: brightness, on and off, scenes, colors and a Sleep key. | A Philips Hue Bridge | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Hue-Control.streamDeckPlugin) |
| <img src="docs/icons/store/Calendar.png" width="48" alt=""> | **[Calendar](docs/plugins/calendar.md)**<br><sub>Keys and dials</sub> | Your next appointment, counting down. Changes color when it is almost time; press to join the call. | Google Calendar, Outlook or another calendar with an iCal link | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Calendar.streamDeckPlugin) |
| <img src="docs/icons/store/Pull-Requests.png" width="48" alt=""> | **[Pull Requests](docs/plugins/pull-requests.md)**<br><sub>Keys and dials</sub> | The open pull requests of your GitHub repositories, and who approved them. | GitHub | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Pull-Requests.streamDeckPlugin) |

### Helpers

For your Stream Deck itself: your pages, your updates and more on one dial.

| | Plugin | What it does | You need | |
|---|---|---|---|---|
| <img src="docs/icons/store/Pages.png" width="48" alt=""> | **[Pages](docs/plugins/pages.md)**<br><sub>Keys</sub> | Keys that open a page of your profile, and keys for Windows itself, such as a screenshot or the desktop. | Stream Deck 6.6 or newer. For the page keys a profile with more pages | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Pages.streamDeckPlugin) |
| <img src="docs/icons/store/Plugin-Updates.png" width="48" alt=""> | **[Plugin Updates](docs/plugins/plugin-updates.md)**<br><sub>Keys</sub> | The app that installs these plugins, on a key. It shows how many of them have an update; press it to install those, or to add another plugin. | Nothing. Recommended for everyone | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Plugin-Updates.streamDeckPlugin) |
| <img src="docs/icons/store/Hold-Dial-Stack.png" width="48" alt=""> | **[Hold Dial Stack](docs/plugins/hold-dial-stack.md)**<br><sub>Dials</sub> | Puts several dials on one dial: hold to go to the next. Works with the dials of all your plugins. | A Stream Deck with dials, and other plugins with dials | [Download](https://github.com/StanvanDaalen/streamdeck-plugins/releases/download/plugins/Hold-Dial-Stack.streamDeckPlugin) |

### Chrome extensions

These work by themselves, without a Stream Deck. Extensions that belong to a plugin come along with that plugin.

| | Extension | What it does | You need | |
|---|---|---|---|---|
| <img src="docs/icons/store/Volume-Booster.png" width="48" alt=""> | **[Volume Booster](https://github.com/StanvanDaalen/chrome-extensions/tree/main/volume-booster)** | Makes the sound of any website louder, up to 600%, with settings for each website. | Chrome | [Download](https://github.com/StanvanDaalen/chrome-extensions/releases/latest/download/Install-VolumeBooster.exe) |

<!-- /plugins -->

## Better together

Every plugin works by itself. Some add something to another plugin: when you have both, that happens by itself or you can choose it in the settings.

<!-- together: made by catalog.ps1 from catalog.json -->

### Setup

[Setup](docs/plugins/setup.md) works by itself. Do you also use one of these? Then it can do this as well:

- **[Volume & Launcher](docs/plugins/volume-and-launcher.md)**: Be Right Back pauses your series or video too
- **[Better Spotify](docs/plugins/better-spotify.md)**: Be Right Back pauses your music too
- **[Scarlett Switch](docs/plugins/scarlett-switch.md)**: a setup chooses your speakers or headphones too
- **[Discord Control](docs/plugins/discord-control.md)**: Be Right Back mutes you too, and can turn off your camera and stop sharing your screen
- **[OBS Control](docs/plugins/obs-control.md)**: while you are live, Be Right Back shows a break scene, with your stream microphone and camera off
- **[Camera Control](docs/plugins/camera-control.md)**: Be Right Back turns your camera away too
- **[Monitor](docs/plugins/monitor.md)**: a setup puts your monitor on the right input too
- **[Hue Control](docs/plugins/hue-control.md)**: a setup changes your lights too

### Volume & Launcher

[Volume & Launcher](docs/plugins/volume-and-launcher.md) works by itself. Do you also use one of these? Then it can do this as well:

- **[Video Snap](docs/plugins/video-snap.md)**: a volume dial or app key can put your video on one side of the screen
- **[VPN Control](docs/plugins/vpn-control.md)**: the VPN goes on by itself before a service or series that needs it
- **[Pages](docs/plugins/pages.md)**: a game, app or series key can open a page of your profile

### Better Spotify

[Better Spotify](docs/plugins/better-spotify.md) works by itself. Do you also use one of these? Then it can do this as well:

- **[Sonos Control](docs/plugins/sonos-control.md)**: the Spotify dial sets the volume of your speakers while Spotify plays on them
- **[Pages](docs/plugins/pages.md)**: a music key can open a page of your profile

### Hue Control

[Hue Control](docs/plugins/hue-control.md) works by itself. Do you also use one of these? Then it can do this as well:

- **[Pages](docs/plugins/pages.md)**: a light key can open a page of your profile

### Sonos Control

[Sonos Control](docs/plugins/sonos-control.md) works by itself. Do you also use one of these? Then it can do this as well:

- **[Better Spotify](docs/plugins/better-spotify.md)**: the song that plays on your PC goes along to your speakers, and back

### Camera Control

[Camera Control](docs/plugins/camera-control.md) works by itself. Do you also use one of these? Then it can do this as well:

- **[Pages](docs/plugins/pages.md)**: a camera key can open a page of your profile

<!-- /together -->

## More

- [Remove a plugin, Linux, Chrome extensions and problems](docs/help.md)
- [The Chrome extensions by themselves](https://github.com/StanvanDaalen/chrome-extensions), with Volume Booster
- [Streaming services that Volume & Launcher knows](docs/streaming-services.md)
- [Build it yourself](docs/building.md)
