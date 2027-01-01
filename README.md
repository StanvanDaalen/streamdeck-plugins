# Stream Deck plugins

Plugins for the Elgato Stream Deck on Windows. The F1 plugin also runs on Linux with OpenDeck.

## What's included

### Audio & Games

| Plugin | File | What it's for |
|---|---|---|
| [Volume & Launcher](#volume--launcher) | `Install-VolumeLauncher.exe` | Volume dials for games, apps and Windows, keys that start, hide and close games and apps, and keys for output device and microphone |
| [Better Spotify](#better-spotify) | `BetterSpotifyDial.streamDeckPlugin` | Spotify on a dial and keys: your own action for every click, lyrics, the queue and more |
| [Console Audio Dial](#console-audio-dial) (was PlayStation 5 for OBS) | `ConsoleAudioDial.streamDeckPlugin` | Volume of a console (PlayStation, Xbox, Switch, …) you hear through a capture card, with OBS or with Windows alone |
| [Scarlett Switch](#scarlett-switch) | `Install-ScarlettSwitch.exe` | Switch a Focusrite Scarlett between speakers and headphones |

### Discord Control

| Plugin | File | What it's for |
|---|---|---|
| [Discord Control](#discord-control) | `DiscordControl.streamDeckPlugin` | Mute, deafen, calls and the volume of each person in Discord |

### PC & Home

| Plugin | File | What it's for |
|---|---|---|
| [Hue Control](#hue-control) | `HueControl.streamDeckPlugin` | Philips Hue lights on dials and keys: brightness, on/off, scenes, colors and Sleep |
| [Sonos Control](#sonos-control) | `SonosControl.streamDeckPlugin` | Sonos speakers: put rooms together with one key, start music, and the volume on a dial |
| [Monitor](#monitor) | `Monitor.streamDeckPlugin` | Switch between the inputs of a monitor, and set brightness, HDR and Night light |
| [Setup](#setup) | `Install-Setup.exe` | Your whole desk on one key: windows, Chrome tabs, lights, sound and monitor input |
| [PC Stats](#pc-stats) | `PcStats.streamDeckPlugin` | Temperature, load, FPS, memory, network, ping and disk on keys and dials, and the heaviest programs |
| [Camera Control](#camera-control) | `CameraControl.streamDeckPlugin` | Aim an Insta360 Link, go to your saved setups and switch AI tracking, on dials and keys |
| [Pages](#pages) | `Pages.streamDeckPlugin` | Keys that open a page of your profile |
| [Clipper Control](#clipper-control) | `ClipperControl.streamDeckPlugin` | Save clips with Clipper, and copy, play or shorten them, on keys and a dial |
| [OBS Control](#obs-control) | `ObsControl.streamDeckPlugin` | Scenes, sources, going live, recording and clips in OBS Studio on keys |
| [Calendar](#calendar) | `Calendar.streamDeckPlugin` | Your next appointment from Google Calendar or Outlook, counting down on a key or a dial |
| [Pull Requests](#pull-requests) | `PullRequests.streamDeckPlugin` | The open pull requests of your GitHub repositories and their reviews, on a key or a dial |
| [VPN Control](#vpn-control) | `Install-VPNControl.exe` | NordVPN for Chrome: on, off and the country, on a dial or a key |
| [Hold Dial Stack](#hold-dial-stack) | `HoldDialStack.streamDeckPlugin` | Several dials on one dial: hold to go to the next |

### F1 Party

| Plugin | File | What it's for |
|---|---|---|
| [F1 Party Control](#f1-party-control) | `F1.streamDeckPlugin` | Watching F1 with MultiViewer, also on Linux |

### Video Snap

| Plugin | File | What it's for |
|---|---|---|
| [Video Snap](#video-snap-chrome-extension) | `Install-VideoSnap.exe` | A video in Chrome on one side of the screen, the rest free. Works without Stream Deck too; with one you also get [three keys](#video-snap-keys) |

What is new or improved in each version is listed in [CHANGELOG.md](CHANGELOG.md) and with every [release](https://github.com/StanvanDaalen/streamdeck-plugins/releases).

## Installing

1. Open the [latest release](https://github.com/StanvanDaalen/streamdeck-plugins/releases/latest).
2. Download the plugins you want (see the table above).
3. Double-click the file and confirm the installation in Stream Deck.

Every plugin installs separately. Most are a `.streamDeckPlugin` file that Stream Deck opens itself. The ones that need something more have an installer of their own, `Install-….exe`: Volume & Launcher, Setup, VPN Control and Video Snap with their Chrome extension, and Scarlett Switch with Focusrite Control 2 and Microsoft's MIDI tools. Such an installer shows what you have already and in which version, installs or updates only what is ticked, and leaves alone what is newer. If you only want the plugin, there is also a `.streamDeckPlugin` file of these (not for Video Snap).

Chrome lets no program install an extension like these. The installer puts the files in the right folder and shows the last steps: turn on **Developer mode**, click **Load unpacked** and paste the folder. It sees by itself when Chrome has it, and you do this once. To see what is loaded it reads the list of extensions in your Chrome profiles, on your own PC; it sends nothing and changes nothing there.

The extensions are also in a repository of their own, together with Volume Booster: [chrome-extensions](https://github.com/StanvanDaalen/chrome-extensions).

On Linux (F1 only): install [OpenDeck](https://github.com/nekename/OpenDeck), open its **Plugins** tab and choose the downloaded `F1.streamDeckPlugin`.

.NET does not need to be installed. The plugins and installers are not signed, so Windows or Stream Deck may show a warning.

**Updating**: download the new version and double-click it, just like installing. Your keys, dials and settings stay.

**Removing**: in Stream Deck, open **Preferences → Plugins**, select the plugin and click **–** (or right-click → Uninstall). Nothing else is installed on your PC. Settings and cached pictures stay behind in a small folder, which you can delete by hand: `%APPDATA%\StanGameVolume` (Volume & Launcher), `%APPDATA%\ScarlettSwitch`, `%APPDATA%\StanMonitor`, `%APPDATA%\StanSpotify`, `%APPDATA%\StanDiscord`, `%APPDATA%\StanF1`, `%APPDATA%\StanHue`, `%APPDATA%\StanCamera`, `%APPDATA%\StanClipper`, `%APPDATA%\StanDeck` (shared by the dials), and for the Volume & Launcher Chrome extension `%LOCALAPPDATA%\Stream Deck Now Playing` (remove the extension in `chrome://extensions` first). Console Audio Dial keeps everything in its own plugin folder.

If Stream Deck says it cannot remove or update a plugin from version 1.1.77 or older, close the apps you started from its keys or dials (such as Steam, a game, Spotify or Chrome) or restart the PC, then try again. Newer versions no longer have this problem.

**Coming from an older version?** Audio and Launcher are now one plugin, **Volume & Launcher**, and the Scarlett keys are in the separate **Scarlett Switch** plugin. Install Volume & Launcher over Audio: your Game Volume and App Volume dials keep working. Then remove the old Launcher plugin in Stream Deck and place your Game and App keys again from the Volume & Launcher category. If you use the Scarlett keys, also install Scarlett Switch and place those keys again.

## Volume & Launcher

Volume dials for the game you are playing, for any app and for Windows itself, keys to start, hide and close games and apps, and keys for the Windows volume, output device and microphone. Everything shares one game library: a custom name or logo for a game shows up right away on every dial and key of that game.

Games are found automatically through Steam, Epic, Xbox and Lunar Client. You can add other games yourself in the Game library.

### Game Volume (dial)

Controls the volume of the game that is open right now, with that game's name and logo. Choose one game under **Game** and the dial always belongs to that game; while it is closed, the dial shows the game's logo, its name and *Click to play*, like App Volume with a closed app, and a click or tap starts it.

- **No game: List** (the default for a new dial; dials set up before keep **Controller**): while no game runs, the dial lists your games to start, like the list of calls on the Discord dial. The list starts at its first game, three at a time. Turn to choose, click (or tap the chosen row) to start it, tap the row above or below to move there The chosen game shows only its name, and *Starting…* after a click. Once the game runs, the dial is its volume dial again. **Games** (one line: *All games* or how many you chose) opens a window with every game and its icon: click a game to tick it, and drag the ticked ones into your own order (or use the arrows that show on hover); with none chosen, the list has every game in your library with the last played first. Not with one fixed game under **Game**.

- **While playing**: the status line shows how long the game has been running (*Playing · 1h 05m*). Minecraft says which one plays: *Lunar* (Lunar Client), *Java* (Microsoft's Minecraft Launcher) or *Bedrock* (Minecraft for Windows), each its own game in the library. **Color ring** *Game color* is the game's color while it runs and white while none runs.
- **Turn**: volume, in steps of 1, 2, 3, 5 or 10% (**Volume step**, 5% for a new dial).
- **Click, double-click, triple-click and hold** (also tap, double tap and long touch on the screen): for each gesture choose mute, mute microphone, minimize/open, close, favorite volume or nothing. Default: click = mute, double-click = minimize/open, hold = close.
- **Press and turn** (under Controls, Turning): with **Game / Discord balance** chosen, you shift the volume between the game and Discord: the game louder and Discord quieter, or the other way round.
- **Look**: **Style** *Player* (like the other dials: icon, name, status and volume; a controller when no game runs), *Picture* (the same on the game's artwork) or *Classic* (the old look, with the logo as a small icon or as the background); the game name or your own text as title; the volume bar in white or in the game's color.
- **Favorite volume**: set a fixed volume per game, or take the current one. With **Start games at favorite volume** the game always starts at that volume.
- **Game options** (apply to all Game Volume dials):
  - **Remember volume per game**: every game starts at the volume it had last time.
- **Game library** (folded away; click to open): pick a game and give it your own name or image (a file or from the Stream Deck icon **Library**), mark something as **Not a game** so it no longer counts as a game, or remove a game you added yourself. Under **Add game** you add a game with a name and its .exe. The game you are playing is at the top and already selected.

### App Volume (dial)

Controls the volume of one app, such as Discord, Chrome or Spotify.

- **Turn**: volume. While the app plays something, **press and turn** rewinds or fast-forwards per step, by 5, 10, 15, 30 or 60 seconds (the step right behind it, 5 by default).
- **Click, double-click, triple-click and hold**: the same choices as Game Volume, plus play/pause, next track, previous track and **fullscreen on / off** (brings the window with the video to the front; in a browser the Chrome extension presses the site's own fullscreen button, on any service or YouTube, otherwise F, and in an app F or F11; Esc when it is already fullscreen). **Video Snap on / off** is for those who have the [Video Snap](#video-snap-chrome-extension) extension in their browser: it presses that extension's button in the player, so the video goes to one side of the monitor, and back; Fullscreen and Minimize / open also know a video that is on the side. Default for a new dial: click = play/pause, double-click = next track, triple-click = previous track, hold = mute.
- **Tap and long touch**: the touch screen can have gestures of its own from the same list, or **Same as the dial** (a tap is a click and a long touch is a hold). **Double tap** has its own choice, Nothing by default; once set, a single tap waits a moment for a second one. Default for a new dial: tap = fullscreen, long touch = minimize/open.
- **While playing**: when the app plays something, for example a YouTube video, the dial shows the title, channel, picture, play/pause and a timeline. Styles: **Player** or **Picture** (the picture across the whole screen). Look → **Size**: **Panel** keeps the dial inside the rounded panel of a touch-strip background (full-screen pictures get its rounded corners), **Full** uses the whole screen. A short turn briefly shows the volume.
- **Identify app**: shows which app or service plays, so you can tell the dial apart from the Spotify dial: a browser gets YouTube red and Spotify gets green. Tick any of: the play button, the timeline and a small black-and-white logo; all three are on for a new dial.
- **Streaming services**: in a browser or in the service's own app, the dial recognizes YouTube, TikTok, Netflix, HBO Max, Paramount+, Viaplay, Videoland, SkyShowtime, F1 TV, MotoGP, WEC, Disney+, Apple TV, Prime Video, Ziggo GO, ESPN, KPN TV and Odido TV. It then uses that service's color and small logo, and shows the episode on top with the series below in lighter grey. A browser is recognized by its active tab; when no service is found it counts as YouTube. When a service reports no episode (Netflix in a browser), the dial shows the service's name. Titles like "Watch Sheriff Country Season 1 Episode 8: Death & Taxes - Paramount+" are split into the episode (Death & Taxes) and the series (Sheriff Country).
- **Service logos**: the small white logo is made on your PC from the service's real logo, fetched once from the service's own site, Google's icon service (only the service's web address is sent) or Wikimedia Commons, and kept in `%APPDATA%\StanGameVolume\logos\services`. With **Look up pictures online** off, the plugin uses its own simple drawings.
- **Episode pictures**: when a service gives no picture of its own (Paramount+, Netflix), the episode's still is looked up on TVmaze, a free public TV database (only the series name is sent), with the series poster as fallback. Turn it off under **Streaming** (Look up pictures online). **Original episode titles** (on by default) shows the episode's name as the series has it on TVmaze instead of the service's translation (Disney+ and Netflix use your account's language).
- **Football matches**: when the title names a match (*Chelsea v Liverpool*, *Ajax - PSV*), the picture shows both clubs' badges side by side, and with the Picture style large on either side of the screen. With the Player and Picture styles a small scoreboard shows the clubs one above the other, each behind its goals (**1** Chelsea / **0** Liverpool), and before kick-off the start time, from ESPN's public scoreboard (nothing is sent but the request for today's matches). The score is shown a minute late, so a goal is not on the dial before it is on your screen; turn it off with **Score** under Streaming → Football. No score? **Check score** (under Football) tests each step, from what the service reports to the connection with ESPN, shows where it stops, and **Copy report** gives it as text to send to whoever helps you. **Score in app colour** shows the goals in the service's colour (else white), and **Team colours** each club's name in its official colour (made lighter when it is too dark to read on black). Clubs of the big European leagues and cups (and a few more) and all national teams come from ESPN's public team lists, refreshed weekly, so short and long names, local spellings and Dutch country names all work (*FC Barcelona*, *Celta de Vigo*, *Spanje*); national teams show their federation's badge, else their flag. Other clubs are looked up on TheSportsDB, a free public sports database (only the club's name is sent). Badges are kept in `%APPDATA%\StanGameVolume\teams`. Off with **Look up pictures online**.
- **F1 TV, MotoGP and WEC**: the race on top (for example *Spanish GP*, *24 Hours of Le Mans*) and the session below (*Practice 1*, *Qualifying*, *Sprint*, *Race*, …), with the flag of the weekend's country as the picture (from flagcdn.com, only the country code is sent). Official names such as *Gran Premio Red Bull de España* become *Spanish GP*. Under **Streaming → Racing**: **Country flag** (the flag as the picture), **F2 and F3 colours** (F2 and F3 on F1 TV in their own colour and logo instead of F1 TV red) and **Muted streams** (a race that starts muted is still shown, read from its tab, and Mute on the dial puts the sound on).
- **Several videos open**: the dial is for the one you started or clicked last. It stays with that one while it is paused, also when another video plays on, until you start or click another one or close it. Play/pause, jumps, Fullscreen and Video Snap all go to that one (with the Chrome extension, which tells the plugin what each tab plays, on this PC only). The volume is that of the whole browser.
- **Chrome extension**: Netflix tells Windows only "Netflix", and other services often little more than the page title. The Stream Deck Now Playing extension reads what is playing from the page of every service above and passes it on, so the dial (and the Windows media flyout) shows it; a service that already reports a proper title is left alone. It also makes **Next track** and **Previous track** work on these sites, which ignore the media keys themselves: next presses the site's own **Skip intro / recap / credits** button when it shows, and otherwise **Next episode**; previous starts the episode over. On TikTok it shows the video that plays (its caption on top, the maker's @name below) instead of the collection or feed, and next and previous go to the next and previous video. It ships inside the plugin (`VolumeLauncher/sdPlugin/chrome-extension`), and the plugin keeps a copy in `%LOCALAPPDATA%\Stream Deck Now Playing`, refreshed after every update. Chrome only loads such an extension by hand: in the dial's settings under **Chrome extension**, click **Open extension folder** (or **Copy folder path**), then in `chrome://extensions` turn on **Developer mode**, click **Load unpacked** and choose that folder. After an update, click **Reload** on the extension. The settings warn when Chrome reports only a service's name and the Chrome profile that plays it does not have the extension. Every site with special handling, what works and what to test, is in [docs/streaming-services.md](docs/streaming-services.md).
- **When the app plays nothing**: **Player** shows the app in the same style, with the volume; **Picture** keeps a picture: the app's colours across the screen with its logo at the top right (the default when the Playing style is Picture); **Classic** is the original look with icon, title and volume bar (where the logo as background and the bar color can also be chosen). You can set the volume before the app makes a sound; it applies as soon as it does.
- **App closed**: the dial shows "Open" with the app's name, and a click starts it.
- **Title**: the app name or your own text.
- **Apps** (browsers): your streaming apps next to each other while nothing plays, also after ten minutes of pause and while the browser is closed. **Turn** to go through them, **click** or **tap** to open one: its tab when it has one open, otherwise its page. **Press and turn** is the volume. A country set under **VPN first** in Continue Watching is connected first. The tile **Series** shows your series as [Continue Watching](#continue-watching-dial-and-key) does; click goes on where you left off, **hold** goes back to the apps. In the settings, under **Apps**, you see your tiles as small blocks: drag them into your order, and use **Add an app or website** to search over fifty services (Discovery+, Peacock, Hulu, Crunchyroll, NPO Start, NLZIET, Plex and more), pick a site that is open in your browser, or type any web address. The gesture **Show apps** shows them while something plays, and **Show series** goes straight to your series; hold goes back to where you were.

### System Volume (dial)

Controls the Windows volume: of the device in use (default), or of one device you choose under **Output**, so you can have a dial for your speakers and one for your headset side by side. The screen shows the device type (Speakers, Headphones), the device's name below it (turn off with **Device name**), and the volume. Each extra below has its own switch (Show what's playing under **Look**, the others under **Controls**); on a new dial only the microphone is on.

- **Turn**: volume, in steps of 1, 2, 3, 5 or 10% (**Volume step**, 5% for a new dial).
- **Click, double-click, triple-click and hold** (also tap, double tap and long touch): mute, switch output device, fixed level, mute microphone, play/pause, next, previous, sound settings or nothing. Only the gestures of extras that are on are offered. Default: click = mute, double-click = switch output device, hold = fixed level.
- **Show what's playing**: whatever Windows shows as playing (Spotify, a YouTube video, …) appears on the dial like on App Volume, in the Player or Picture style, with the app's color and logo. Play/pause, next and previous work on that app. With nothing playing, the dial shows the volume.
- **Switch output device**: a gesture switches Windows to the next output device, for music, games and calls at once. Tick the devices to switch between; with none ticked it goes through all of them.
- **Volume limit**: a highest volume per device, for example 60% for a headset. The dial stops there, and the volume goes back down when it is raised elsewhere (keyboard, Windows).
- **Fixed level**: a gesture sets the volume to one level, for example 25%, and unmutes.
- **Microphone**: **Press and turn** set to **Microphone** sets the microphone level; while you turn, the dial shows the microphone (its icon, name and level), then the volume again.
- **Style** (Look editor, while nothing plays): **Picture** (the default; like Scarlett Switch: the device's icon or your logo large at the right, in a glow you choose with its **Strength**: low, medium or high), **Player** (the device's icon, name and volume) or **Classic** (icon, title and volume bar). Picture can also show **Side by side**: your headphones on the left and your speakers on the right, the one in use bright; tap a side to switch Windows to it. Dials set up before keep the style they had.
- **Devices**: under **Devices** you set, per output device, its **Type** (speakers or headphones; you can have more than one of each, Windows' own guess is the starting point), your own **Name** (for example *Yamaha HS5*: the dial shows it as the title with the type below), its **Icon** (the default speakers or headphones, one from Stream Deck's icon library, or your own file) and a **Logo** for the Picture style (the maker's logo in white, PNG, SVG or WebP). A small picture next to Icon and Logo shows what the dial will show. It all applies to every System dial and key. Left empty, the name Windows uses is shown. The type is always in English (*Luidsprekers* becomes *Speakers*).

### System Key (key)

The System Volume dial as a key: the device in use with the volume and a volume bar, or what plays. The same extras (except the microphone level, which needs a dial) and gestures: click, double-click, triple-click and hold.

**Key** under **Look** (System Key, Output Device and Microphone): **Icon** (only the icon, large; the default for a new System Key), **Icon + name**, or **Full** (name, icon and the volume with a bar, the other name, or the microphone level). **Name**: the device's name (Focusrite, AirPods, …) or its type (Speakers, Headphones).

### Output Device (key)

Switches the Windows output device.

- **Next device** (default): each press goes to the next device, of the ones you tick; the key shows the device in use, with a speaker or headphones icon.
- **One device**: choose it under **Switches to**. The key is bright while that device is in use and dim with a stroke while not; pressed again, it goes back to the device you used before.
- **Gestures**: click switches; hold opens the Windows sound settings. Also: mute and mute microphone.

### Microphone (key)

Mutes the Windows microphone (the default recording device, and the communications microphone when that is another one, so Discord, Teams and games all stop hearing you). Bright while on, dim with a stroke while muted, with the microphone level below it in the Full style. Hold opens the sound settings.

### Game Key (key)

A key with the logo, name and playtime of a game.

- Without a chosen game the key **follows the game that is open**. Choose one game under **Game** and the key belongs to that game and can also **start** it (through Steam, Epic, Lunar Client or its .exe).
- **Click**: start, minimize or show again. **Hold for 1 second**: close the game.
- **Look**: show the name while playing, show the playtime while playing, and for a chosen game show its name while it is closed.
- **Window**: on which monitor the game opens (a monitor by name, the main display, or where the mouse is) and where on it: full screen (maximized; a borderless game covers the whole monitor), the left, right, top or bottom half, or a quarter. **When**: only when it starts (Opening), or also every time the key brings it back. Default: Don't change, so the game opens where it was last time.
- **Logo**: pick your own image (PNG, JPG or SVG) or an icon from the Stream Deck **Library**. On a key that follows the open game, the logo applies to the game that is open right now. The plugin keeps a copy in `%APPDATA%\StanGameVolume\logos`, so the logo stays when you move the file. The logo applies to every key and dial of that game.

### App Key (key)

A key with the icon and name of one app.

- **While playing**: when the app plays something, the key shows it like the App Volume dial: the picture across the key (video thumbnail, episode still, album cover or the race weekend's flag), the title with the series, channel or artist below it in grey, and a timeline. The timeline can take the service's color and a small black-and-white logo shows the service (Netflix, YouTube, Spotify, …), each switchable. A small sign top right shows paused or muted. Turn it off with **Show what's playing**.
- **Gestures**: click, double-click and hold each do what you choose: minimize / open, play / pause, next, previous, mute, mute microphone, close or nothing. Defaults: click minimizes or opens, double-click plays or pauses, hold closes. A closed app opens with any gesture. Set double-click to Nothing to make a click act at once.
- **Close**: if the app keeps running in the system tray, like Discord, it is shut down completely after 3 seconds, unless a window is still open (for example a save prompt).
- **Look**: with or without the name.
- **Window**: on which monitor the app opens (a monitor by name, the main display, or where the mouse is) and where on it: full screen (maximized), the left, right, top or bottom half, or a quarter. **When**: only when it starts (Opening), or also every time the key brings it back from minimized. Default: Don't change, so the app opens where it was last time.

### Continue Watching (dial and key)

The series, films and videos you were watching in the browser, newest first, with the episode, its picture, the time left and a progress bar.

- **Look** (dial): all series as a row of posters, with a frame that goes along it, or one large. **Size** Panel or Full and a **Color ring** in the color of the service (or off), like the other dials.
- **Turn** (dial): choose a series. After 20 seconds it goes back to the one you watched last.
- **Click**: go on where you left off. A tab that still has it open comes to the front; otherwise its page opens in the browser you watched it in.
- **Hold**: open the service. Click and Hold can also open it on IMDb, remove it from the list, or do nothing.
- **While watching** (dial): shows what plays and controls it, like an App Volume dial. Turn for the volume, press and turn to seek, click for play/pause, double-click for the next episode. **Tap the screen** or **hold** goes to your series; choose one and click, or hold again to go back (it also does after 20 seconds). Opening another series pauses the one that plays. After ten minutes of pause, or when the tab closes, your series come back. All of it can be changed or turned off.
- **Service**: all services, or only one, such as a Netflix key next to a Disney+ key. YouTube is left out of "All services" unless you tick it.
- **VPN first**: a country per service, for services that only work there (Paramount+: United States). [VPN Control](#vpn-control) connects Chrome first, then the service opens in Chrome. When connecting fails it stays closed and the key shows a warning. The VPN stays on until you turn it off or choose another country.

Something counts after half a minute of playing. Live TV, sport and TikTok are left out, and there is one entry per series. Series on Discovery+, Peacock, Hulu, Crunchyroll, NPO Start and the other added services need version 1.12.0 of the extension; a website you added yourself only opens. It needs the Chrome extension *Stream Deck Now Playing*, version 1.11.0 or newer. The list is kept on your PC, in `%APPDATA%\StanGameVolume\watched.json`; only trackers you connect get what you finish. Disney+ does not tell how far you are, so it has no time left.

**On all dials**: set **Tap the screen** to **All dials**, and a tap puts your series on all dials of the Stream Deck, four or six, without going to another page. Press one to open it. The last dial goes back, and turns through the rest. After a while without touching it the dials come back by themselves. An App Volume dial for a browser can do the same with your apps: choose **Series and apps on all dials** for a gesture. Dials of other plugins join when they can lend theirs.

**Trackers** (in the settings; once for all keys and dials):

| | Marks as watched | Next episodes in the list | To connect |
|---|---|---|---|
| Trakt | series and films | yes | the Client ID of your own free app at Trakt (needs a GitHub account) |
| Simkl | series and films | yes | the Client ID of your own free app at Simkl (AUTH V2, type *TV, devices & command line*) |
| TVmaze | series | no | your email address there |
| IMDb | no: IMDb lets no app do that | no | nothing: **Open on IMDb** opens the page |

A series from Trakt or Simkl that you did not watch in this browser yet opens on its own page at the streaming service, as far as TVmaze knows it (CBS series: Paramount+, when that has United States under **VPN first**); otherwise at the tracker. You log in on their own page. Something is marked when you played it to 85%, and not when you only jumped to the end. For Disney+ the plugin goes by how long it played. Without a connection it is passed on later. The logins are kept encrypted for your Windows account in `trackers.dat`. TV Time stopped in 2026 and Letterboxd gives no access to personal projects.

Volume & Launcher uses Trakt but is not endorsed or certified by Trakt.

### Keys for your series

They use the same list, trackers and **VPN first** as Continue Watching.

- **Series Key**: one series per key. **Automatic** keys fill themselves in reading order, what you watched last first, and stay in place while you look at them; or choose a series for the key. Press: go on, or pause while it plays. Hold: open the service (or IMDb, remove from the list, nothing). A white rim: it plays. A dot: an episode of the last week you did not start yet.
- **Video Control**: back, play / pause, forward (5 to 60 seconds), next episode, fullscreen or watched. It controls the video you used last. With nothing open, play goes on with what you watched last. **Watched** needs a tracker; press again to take it back at Trakt and Simkl (not at TVmaze). Jumping in Netflix and Disney+ needs version 1.13.0 of the Chrome extension *Stream Deck Now Playing*. **One block** (off until you turn it on) gives keys beside each other one border together.
- **Game Picture**: the game you play over 2x2, 3x3 or 4x4 keys, one picture with a rim in its color. Choose per key what it tells: logo, this session, played in total or in the last 2 weeks (or this session and the total on one key), last played, achievements, the next achievement, FPS, ping (or both on one key; without FPS the ping takes its place), GPU and CPU temperature. There is a separate choice for when no game is open; then it shows the game you played last. Click: go on with it, or show / minimize it. Hold: close it. Play time and achievements come from Steam's files on your PC; for other games the plugin counts the time itself. FPS and temperatures need MSI Afterburner with RivaTuner. For a game without art, such as Minecraft, put your own picture in `%APPDATA%\StanGameVolume\art` (`lunar_minecraft.png`)
- **Game Sort**: each press puts the Game Keys of its page in another order: yours, last played, most played, A – Z. Only keys with **Sort with the others** on join in
- **Series Picture**: the picture of the episode you watch over 2x2, 3x3 or 4x4 keys. Place it on every key of the square; each finds its own part, and settings count for all of them. Darker with a play sign while it is paused. Click: play / pause. Double-click: fullscreen. Hold: open the service. Each can be changed.
- **Series Title**: series, episode, minutes left and what time it ends, over keys beside each other (three is best). No letter falls between two keys.
- **Continue Watching Wide**: what you watched last with its picture and the time left, over two keys.
- **Seek** (dial): when it ends, where you are and how long it still takes. Turn: 10 seconds back or forward; press and turn: a minute. Click: skip the intro, or the next episode. Hold: the start of the episode. Tap: play / pause. While nothing plays: the episodes that come out soon (needs Trakt); click for a notification, hold to open it on Trakt. **Skip intro** presses the button the service shows. When it shows none, or one the extension does not know, the click goes to the next episode.
- **Upcoming Key**: the next episode of each series you follow on Trakt, for a month ahead. Press: a Windows notification when it comes out, also later when the PC was off. Hold: open it on Trakt.
- **Trakt Key**: opens Trakt in the browser window you used last, or goes to its tab.
- **Now Open Key**: a game, a series that plays, or AI you worked in during the last five minutes (Claude, ChatGPT or Codex, as an app or in the browser, and Gemini in the browser). Large is what is in front, small is what a press goes to.

**Style** of these keys: **Border** (the look above), **Icon** (only what is on it, without a background or border), or **Color** (your own background).

## Scarlett Switch

Switches a Focusrite Scarlett between speakers and headphones, from a key or a Stream Deck + dial. Requires a Focusrite Scarlett of the 4th generation, Focusrite Control 2, Microsoft's Windows MIDI Services Tools and Windows 11 25H2 or newer. The plugin sends the switch command to Focusrite Control 2 through a MIDI port that it makes with those tools.

**[Download the installer](https://github.com/StanvanDaalen/streamdeck-plugins/releases/latest/download/Install-ScarlettSwitch.exe)** and double-click it: it installs what you do not have yet. Then connect the Scarlett, place a Scarlett Switch key or dial and press it, and in Focusrite Control 2 turn on MIDI control and choose the port **FC2 MIDI Control**.

- **Scarlett Switch** (key or dial): switches between speakers and headphones and shows which one is on. Click, double-click, hold, tap, double tap and long touch each do what you choose: switch, speakers, headphones, mute or nothing. Default: click and tap switch, long touch mutes. On a dial, turning sets the Windows volume.
- **Speakers** and **Headphones** (keys): set the Scarlett straight to that device and light up while it is on.

Options:

- **Focusrite** (at the bottom of the settings, on the Speakers and Headphones keys together with their look): whether the Scarlett, Focusrite Control 2 and the MIDI port were found, with the reason when something is missing, plus the mixes, the start mode and MIDI below.
- **Look** (keys): **Border** (dark with a red border, the default for a new key), **Icon** (only the icon or logo, nothing behind it), **Color** (a background of your own) or **Classic** (the look of keys from before 1.7). The Speakers and Headphones keys are bright while that output is on and dim while it is off; a stripe means the Scarlett is not ready.
- **Style** (dial): **Picture** (the default for a new dial), a picture of the active output across the screen with its icon or your logo in a glow (**Glow**: off, white, Scarlett red or your own color, with **Strength** low, medium or high); **Player**, in the style of the media and Spotify dials with the device name as title; or **Classic** with icon, title and volume bar. With Classic you choose the device or your own text as title. Picture → **Shows: Side by side** puts the headphones on the left and the speakers on the right, the one in use bright; tap a side to switch to it.
- **Speakers** / **Headphones**: your own names (dial), such as "Yamaha HS5" or "DT 1990 Pro", your own **Icon** (Default, from the icons installed in Stream Deck with **Library…**, or a **File…**) and a **Logo** of the maker that you pick yourself (PNG, SVG or WebP with a transparent background), shown in white: on a dial in the Picture style, and on a key while its icon is Default. The key then shows the logo of the device in use in a red glow, and slides to the other one when you switch. A small picture next to each shows what the dial will show. The System Volume dial of Volume & Launcher sets devices up the same way.
- **Speaker mix** / **Headphone mix**: which Focusrite Control 2 mix (A, B or C) belongs to each device.
- **Focusrite**: start Focusrite Control 2 hidden and close it afterwards, start it hidden and keep it running, or never start it.
- **Volume step** (dial): 1, 2, 3, 5 or 10% per step.
- **MIDI**: the name of the loopback port, and **Apply again** to send the settings to Focusrite Control 2 again.

Settings are stored in `%APPDATA%\ScarlettSwitch`.

## Monitor

- **Monitor Input**: switch between the inputs of a monitor with a key. The monitor must support DDC/CI. Click, double-click and hold each do what you choose: next input, previous input, straight to this PC, straight to a second device, or nothing. Default: click = next, double-click = previous.

- **PC / Console**: two keys next to each other. The left one puts the monitor on this PC, the right one on your console or other second device; what is on is filled. A key finds out itself which side it is, or choose it. Set up the monitor and its inputs on one of the two: the other uses the same. Keeping the PC awake and the other options of Monitor Input work here too.
- **HDR**: HDR of Windows on or off, for all displays that have it or for one. Dim while off.
- **Night Light**: Night light of Windows on or off. Windows has no official switch for it, so a Windows update can stop this key from working.
- **Screen Dial**: turn for the brightness of all displays or of one. Together they keep the difference between them. Press and turn, or tap, to choose the display. Click: HDR. Double-click: your fixed brightness. Hold: the evening setting, dim and with Night light; hold again and everything goes back. Every gesture can be changed. **Lock to this display** keeps a dial on one display, and under **All displays** you choose which ones take part and give them a name. The monitors must support DDC/CI.

These keys and the dial each have their own **Style**: **Border**, **Icon** (nothing behind it) or **Color** (a background of your own). The two PC / Console keys can also have one border around both.

For Monitor Input and PC / Console, tick only the inputs that have something connected (**Inputs in use**). A monitor does not report which inputs have a signal.

Options:

- **Monitor**: which monitor the key controls, with your own name.
- **Edit input**: per input your own name, the device connected to it (automatic, PC, PlayStation 5 Pro, Xbox, Switch, Steam Deck / handheld, laptop, Google TV, media player, other device or none, each with its own drawing and color) and your own icon from a file or the Library.
- **Style**: **Basic**, **Tile** (bright while the display is connected; the default for a new key), **Glow** (a dark key with a white icon and a glow and border in the device's colour, like keys in the house style; dark grey while the display is not connected) or **Icon only**, and whether text is shown on the key.
- **Second device**: keep the PC and the other displays awake while a second device (any input with a device other than PC) is on screen, so OBS and Discord keep running, and choose which display becomes the main display meanwhile. With **Move windows to the new main display** (on by default) the app windows on this monitor (Steam, Spotify, …) move along to that display, and go back to their old spot when you switch back to the PC. With **Keep them minimized there** they wait minimized instead of on top of your other windows, and open again when you are back.
- **Disconnect while not on this PC**: see below.

LG monitors ignore the standard input command. On a PC with an NVIDIA graphics card the plugin therefore sends LG's own command through the graphics card. An LG monitor does not report which input is active; the key shows the input it last switched to itself. Other brands, such as Alienware, work as usual. The model name comes from the monitor's EDID, because some monitors (including LG) report a wrong model name over DDC/CI.

**Disconnect while not on this PC** (off by default, per key): when the monitor switches to an input other than this PC's, such as a console, Windows removes it from the display layout, so the mouse moves straight to the next display. Switching back to the PC restores the layout. If that ever fails, Windows + P → Extend restores everything.

You can choose your own icon per input. The plugin ships its own drawings of a PC, PS5 Pro, Xbox, Switch, Steam Deck, laptop, Google TV, media player and controller; they are in the Library under "Monitor".

## Better Spotify

Spotify on a Stream Deck + dial, with the same screen as the official Spotify plugin: cover, title, artist, time, progress, shuffle, play and repeat. The difference: you choose what the dial does.

- **Dial and screen gestures**: click 1x, 2x and 3x, hold, click + hold (click, then press again and keep it down), tap, double tap and long touch. Per gesture choose play/pause, next or previous track, volume, mute, shuffle, repeat (off / playlist / song, like the button in Spotify), add to Liked Songs or a playlist, seek, play a playlist, show your playlists, the songs of a playlist, the queue, your devices or the lyrics on the dial, a sleep timer, or show the Spotify window. Default: click = play/pause, double-click = next track, triple-click = previous track, hold = show or hide Spotify, tap = repeat, long touch = add to Liked Songs. Long touch can also be left = previous, right = next.
- **Playlists** (all dials): Liked Songs plus the playlists you add, by link or, with the account on, from your own Spotify playlists. You choose them in their own window: the **Playlists…** button behind any gesture set to Show playlists or Play playlist. Each gesture set to **Play playlist** has its own choice from that list. **Show playlists** puts the list on the dial as a wheel with covers (previous small above, chosen one larger in the middle, next small below): turn to choose, click or tap to play. The gesture that opened the list (for example a double tap) closes it again without playing, as do hold and long touch.
- **Spotify account** (Off by default, all dials, at the bottom of the settings): off, everything works through Windows' media controls without a login. On, you log in with your own free Spotify developer app (needs Premium; the settings explain the 2 minutes of setup). Then the dial marks songs in your Liked Songs (any release of it counts; under Look → **Liked mark**: a green ring (on the edge of the cover, or in Picture around the whole picture; in Picture the color ring takes its place, then the check on the cover shows), a check or dot (on the cover, or in Picture after the title), a check before the artist, the artist in green, or the small white logo turning green), liking works without Spotify coming to the front, the dial can move Spotify's own volume slider, your own playlists can be picked, and a playlist starts playing right away.
- **Add to Liked Songs** without the account uses Spotify's own shortcut (Alt+Shift+B): Spotify comes to the front for a moment and the focus goes back to where it was. Doing it again removes the song from Liked Songs.
- **Turn**: Spotify volume or previous/next. **Volume via** chooses the Windows mixer or, with the Spotify login, Spotify's own volume slider (then the mixer can stay at 100%). While Spotify plays on Sonos, **On Sonos** changes the volume of the speakers with a step of its own (needs the Sonos Control plugin); **Spotify's slider** moves the bar in the Spotify app instead, which only goes per 10% and needs the Spotify window open. **Press and turn** seeks 5, 10, 15, 30 or 60 seconds per step (**Seek step**), or does the other one.
- **Look editor** (*Edit look* under Look): a window with every look option and previews of the dial (playing, a liked song, turning the volume, Spotify closed) on your own touch strip background (Panel) or on black (Full); Apply puts them on the dial, Cancel leaves it as it is. **Style**: Picture (the default: the cover across the whole screen) or Player (like the official dial). **Size**: Panel (inside the rounded panel of a touch-strip background) or Full (the whole screen). **Spotify green** on the play button, the timeline and/or the small Spotify logo, which can also be white (each can be ticked), makes the dial recognizable next to other media dials. In Picture the green liked ring runs just around the picture (around the rounded panel with Size Panel), clear of the timeline and volume bar, and stays visible while you turn the volume.
- **Controls** are grouped as **Turn the dial**, **Press the dial** and **Touch the screen**.
- **Lyrics** (dial or key, or **Show / hide lyrics** on the player dial): the words turn from grey to white as they are sung (with the exact moment of every word for many songs, else at the pace of the line), and lines glide up in time with the music, on a background in the color of the cover. Three dots count down during a break. Settings: text size, side, background (color, blurred cover or none), words and movement. On the Lyrics dial, turn to scroll (or for volume or previous/next) and click to go to that line. Lyrics dials next to each other make one wide display. The words come from [lrclib.net](https://lrclib.net), a free database that gets the title, artist and length of the song; it is only asked while lyrics show, and it does not have every song.
- **Queue** (dial or key): what comes next. Dial: turn to scroll, press to play from there. Key: the next song (or the second to fifth) with its cover; press to play it.
- **Keys**: **Now Playing** (cover, title, timeline; own action for click, double-click, triple-click and hold), **Playback** (play/pause, next, previous, seek), **Add to Liked Songs**, **Add to Playlist** (both green when the song is in there; press again to remove it), **Play Playlist** (also an album, artist or podcast), **Saved Search**, **Shuffle**, **Repeat**, **Volume** (hold to keep going), **Sleep Timer** (counts down; hold stops it), **Play on Device** and **Show / Hide Spotify**. Play Playlist, Saved Search and Play on Device are also dials with a list. The queue, Add to Playlist, Saved Search and devices need the Spotify account.
- **Album Cover** (key): put 2×2 (fits a Stream Deck +), 3×3 or 4×4 of these keys together and choose that **Size**; every key shows its own piece of the cover, anywhere on the page. A new song flows over the old one and a paused song is darker. What you set on one key counts for the whole square.
- **About song** on the Album Cover: choose for each key what it tells (title, artist, year, how long ago, genre, album, where the artist is from), at which height and along which side. It comes from iTunes, Wikidata and MusicBrainz, which only get the title and the artist. Off by default.
- **Title and Artist** (key): keys next to each other form one wide display with the song, the artist and the timeline.
- **Style** (every key): **Border**, a green border around the key; **Icon**, only the icon or the picture; or **Color**, a background in your own color, with the icon in black or white, whichever reads best. What is on is green with Border and Icon, and has a ring with Color. **Movement** lets a key move for a moment when you press it. New keys start with Border and Movement; keys from before version 2.2 stay as they were.
- **Play on Device** as a key brings the music back to this PC, or to the device you choose; a double-click can go to another device. The dial lists the devices Spotify names and those it finds on your home network, such as TVs, consoles and speakers. Some take the music only after you open Spotify on them; the dial then says so. **Google TV** (also Android TV): click **Connect** in the settings and type the code the TV shows, once. From then on, choosing the TV turns it on, opens Spotify on it and moves the music there. The key for it is kept in Windows Credential Manager; **Disconnect** removes it.
- **Volume** (dial): turn for Spotify's volume, press to mute. **Press and turn** goes through the next songs and plays the one you let go on (needs the Spotify account), or seeks, or goes to the previous / next song.
- **Playlists** (dial): Liked Songs and all your playlists. Turn to choose, press to play; it starts at the one that plays. Without the account it has the playlists you added yourself.
- **Lyrics** (dial) → **Lines**: *Three* (the line now large, the one before and after small) or *As in Spotify* (as many lines as fit). New dials start with Three and **Turn: Automatic**, which scrolls, and with Lyrics dials next to each other the last one goes through the song.
- If Spotify is closed, every action starts Spotify, on the screen you chose under **Window** of one of them.
- **Window**: on which monitor Spotify opens (a monitor by name, the main display, or where the mouse is) and where on it: full screen (maximized), the left, right, top or bottom half, or a quarter. **When**: only when it starts (Opening), or also every time Show / hide Spotify brings it back. Default: Don't change, so Spotify opens where it was last time.

Works with the Spotify app for Windows, without a sign-in in the plugin: everything goes through Windows' media controls, unless you turn on the Spotify account. If Elgato's official Spotify plugin is also installed, the dial uses its icons, so it looks exactly the same.

## Discord Control

Controls Discord itself, through Discord's own link (the one Discord's official Stream Deck plugin uses): a Discord dial and nine keys. One login for all of them, set in the **Discord login** block at the bottom of the settings of any Discord dial or key (folded away once you are set up).

- **Connect by**: **Log in** (everything below) or **Keybinds** (only mute and deafen; nothing to set up except two keybinds in Discord: **Toggle Mute** = Ctrl + Shift + Alt + Numpad 7, **Toggle Deafen** = Ctrl + Shift + Alt + Numpad 9). Keybinds can get in the way of games, so Log in is the default.
- **Log in, once**: Discord only lets other programs control it through an app you make yourself. Open discord.com/developers/applications, click **New Application**, then under **OAuth2** copy the **Client ID**, click **Reset Secret** and copy the **Client Secret**, and add **http://localhost** under **Redirects**. Paste both under **Discord login** in the settings of any Discord dial or key, click **Save** and **Log in**, and click **Authorize** in Discord. The secret and login stay on your PC, encrypted for your Windows account; the plugin logs in again by itself after Discord restarts. Kept in `%APPDATA%\StanDiscord`. A friend can use your app once you add them under **App Testers**, or make their own.
- **Discord dial**: the settings fold open and closed: **General**, **Controls** (Turning, Pressing the dial, Touch screen), **Look**, **Names** and **Discord login**. Under **General** choose **Everyone in call** (the default) or **One person**. **Everyone in call** does everything at once without changing settings: the screen shows a header with the server's logo, the call's name (without emoji) and how many are in it, over a faint blur of that logo (**Server logo**: both, only the logo, only the backdrop, or off); below it everyone side by side, you first, up to 10, with a solid ring around who talks, like in Discord, and Discord's red mute or deafen mark. Up to 3 people show their names; with 4 or 5 the selected person is named, with more they get a small mark. The logo is fetched once from Discord's picture server and kept in `%APPDATA%\StanDiscord\servers`. Turn: the volume of who is selected (your microphone when that is you). Hold and turn: the volume of all of Discord, in the Windows volume mixer (or Discord's own output volume, under **Volume via**). Click: mute yourself (while deafened it undeafens you, like Discord's own button). Double-click: deafen. Hold: mute who is selected for you. Tap a picture: select that person, or yourself; tap again: mute them. Tap beside the pictures: next person. Long touch: join or leave the call you link to the dial (**Server** and **Call**), or with **Selected calls** switch call; nothing is on both the dial and the screen, and triple-click is free; while you are in no call, **Join** sets how the dial gets you into one: **Any server** (turn through your servers, each with how many people are in its calls; click or tap to see its calls, hold or long touch to go back), **One server** (that server's calls) or **Selected calls** (calls you pick yourself, from any of your servers, in your own order, in the window that opens when you click **Selected calls**: in no call the dial lists them with each server's logo and who is in it; with just one it shows that call's name, who is in it and an empty seat for you, over a grey blur of the server's logo). The **Switch call** gesture goes to your other selected call; with three or more it opens a list over the call (turn and click to choose, the last row is **Leave call**, hold or wait a few seconds to close it). On a key, **Switch call** goes to the next selected call. Every call in the lists shows who is in it, refreshed every few seconds; click, or tap the chosen row, to join (tap the row above or below to move there). **One person**: the person you choose, with their picture, name and volume; turn sets how loud you hear them, hold and turn sets all of Discord, double-click mutes them for you. **Press and turn** can also be next person, your microphone or nothing. While you turn, the person (or you, or all of Discord) shows large inside a volume ring that starts and ends at the bottom, with their name and the percentage beside it (with a small gap at the bottom where 0% and the maximum meet; your own microphone shows a small microphone and **Mic**). **Speaking color** sets the color of the ring around who talks and of this volume ring: green (like Discord), blurple, white, or any color from the color wheel. Every gesture can be changed, grouped as You, Call, People, Voice and Other. Under **Names** you can give anyone your own short name (for example "Alex" for "Alexander Smith"); it shows on every Discord dial and key and is kept in `%APPDATA%\StanDiscord\nicknames.json`.
- **Window**: on which monitor Discord opens (a monitor by name, the main display, or where the mouse is) and where on it: full screen (maximized), the left, right, top or bottom half, or a quarter. **When**: only when it starts (Opening), or also every time Show / hide Discord or Open a text channel brings it back. Default: Don't change, so Discord opens where it was last time.
- **Discord keys**: **Mute** (hold: deafen), **Deafen**, **Call** (joins the voice channel you choose and leaves it when you are in it; hold: leave), **Person** (their picture and volume; click mutes them for you, hold puts them back at 100%), **Voice Option** (noise suppression; or echo cancellation, automatic gain, push to talk) and **Text Channel** (opens the channel you choose; hold: show or hide Discord). A key shows what its click does: bright while on, dim while off. Every gesture of every key can be changed.
- **Soundboard**: **Soundboard Sound** keys show the sounds of your servers with their emoji, in order; with more sounds than keys the last key goes to the next ones, and holding it goes back. While a sound plays, the rim of its key (without rims the whole key) gets its color back clockwise. Dim while you are in no call. **Sound File** keys do the same with the files in `Documents\Soundboard`: an emoji at the start of the name, or a png or jpg with the same name, is the picture, and a number in front sets the order (`01 🏁 Box box.mp3`). With [Soundpad](https://www.leppsoft.com/soundpad) on your computer the others hear those through your own microphone. **Play with Soundpad** in the settings of the Soundboard Sound keys sends everything through Soundpad and puts your own files after the sounds of your servers, so one page has them all. Those then also work outside a Discord call. `order.txt` in that folder says what comes first: a name on each line, or `#` and a server id for all sounds of that server; `-` and a name leaves a sound out. A png or jpg in `Documents\Soundboard\Discord` with the name of a server sound is its picture.
- **A new Discord dial**: turn for the volume of the chosen person (tap a picture to choose), press and turn for all of Discord. Click mutes you, double-click deafens you and hold leaves the call; the touch screen does the same with a tap beside the pictures, a double tap and a long touch. Every choice is in a list under **Controls**, and **Reset → Controls** brings these back. Dials you already have keep what they do.
- **Everyone** (Look → Shows): the dial shows who is in your call, with a green ring around who talks, and turning makes everyone louder or quieter. Click or tap and all dials of the Stream Deck become the people, on the same page: **Everyone** always on the far left, then the others, then you. Turn for how loud you hear someone, click to mute them for you, press and turn for more people than dials. Click **Everyone** to close; it closes by itself after 12 seconds. The dials of my other plugins take part once they have the update for it; dials of other makers stay as they are. With only one dial to use, that dial shows the people itself. **Per person** and **Custom** work as before, and dials you already have keep what they do.
- **Mute me while Claude listens** (under **Claude**, for every Discord dial and key; off by default): while the Claude app, or Claude Code in a terminal, uses your microphone for voice input, you are muted in Discord, and unmuted after it. If you were muted already, or unmute yourself meanwhile, it leaves that alone. Needs **Log in**; it works while Stream Deck runs. If the plugin stops while you are muted, it unmutes you when it starts again. The key **Mute while Claude listens** (or any gesture) switches it on and off, green while on; its spark grows and lights up while Claude listens; switched off while Claude listens, your microphone is on again at once.
- **Share** and **Camera** keys: share your screen or turn your camera on and off in a call; green while on, dim while off. The first time Discord asks you to allow it.
- **Share the whole main screen**: a choice for every gesture, such as the click or hold of the Share key. It shares your main monitor instead of one app: Discord's own share window opens for a moment and the plugin chooses the screen in it. While you share, the same gesture stops it. When Discord recognizes a game that is running, Discord shares that game instead. If the plugin cannot find the screen, Discord's window stays open and you choose it yourself.
- **Look of a key**: the icon with its name and state, with its name, **Only the icon** (nothing behind it), **Outlined** or your **Own background color** (the icon turns black or white, whichever reads best, and a ring shows that it is on). Each key has its own look.
- **Outlined** keys: dark, with a rim in Discord's color. A key about a person, a call or a text channel also shows its name. A Call key shows the picture of its server, in color while you are in the call and grey while you are not. Muted and deafened are red with a stroke, with a short movement as in Discord. New keys start with it, and so do keys whose look you never chose. Discord's own logo comes from the Discord on your PC and is not part of the plugin.
- **Everything a gesture can do**: mute or deafen yourself, share your screen, share the whole main screen, camera on or off, show the people on the dials, join or leave a call, leave any call, mute a person for you, put a person back at 100%, next person in the call, noise suppression, echo cancellation, automatic gain, push to talk or voice activity, open a text channel, show or hide Discord, or nothing.

<a id="console-for-obs"></a>

## Console Audio Dial

Was called PlayStation 5 for OBS. For anyone who hears a console (PlayStation 5, Xbox, Nintendo Switch or another one) through a capture card with pass-through, in OBS or with Windows alone.

- **Console Volume** (dial): turn to set how loud you hear the console. Press and turn to set Discord's volume instead; the dial shows Discord's level meanwhile. Under **Press and turn** you set the Discord step, or choose 1% console steps instead. Click, double-click, hold, tap, double tap and long touch each do what you choose: mute (or start OBS when it is closed), mute Discord, back to your **Default volume**, or nothing. Default: click and tap mute, hold and long touch go back to the default volume.
- **Console**: PlayStation 5, Xbox, Nintendo Switch or Other. It gives the dial its name and color: PlayStation blue, Xbox green, Switch red, white for another console.
- **Style Player** looks like the Spotify dial: the name with **On** or **Off** below it, a speaker icon bottom left (crossed out when muted), the percentage bottom right and a bar in the console's color. With a PlayStation a small PlayStation logo sits in the corner of the tile. **Style Picture**: the console's color and its icon, large and faint, across the whole screen, with the same rows over it. While the console is off, everything turns grey.
- **Color ring**: a thin line on the edge of the dial in the console's color (faint while it is off), as on your other dials; off, or a color of your own.
- In the settings you turn the colored bar (otherwise white) and the small logo on or off separately, and choose your own icon from a file or the Stream Deck icon **Library**.
- The plugin reads on or off from the capture card's audio. With obs-websocket enabled (Tools > WebSocket Server Settings) it also looks at the picture and recognizes the card's "NO SIGNAL" screen. The plugin reads the password itself from the OBS settings on this PC.

- **Hear it through** (under **Sound**): **OBS** (the default) or **Windows**, for when you hear the console without OBS. With Windows you choose your capture card from the list, and OBS is not needed at all. Windows has to play the card: under **Recording devices**, double-click the card and turn on **Listen to this device** on the Listen tab (or use the card's own app). The dial sets and mutes the input level of the card, so a recording of the card also gets softer. On or off comes from the sound alone, so a console that is silent for 20 seconds shows as off.

With OBS, the volume is OBS in the Windows volume mixer: it only changes what you hear, not your stream or recording. The sources are called "PS5 beeld" and "PS5 geluid" by default; choose other names in the dial's settings. The audio source is also found when it is not in the active OBS scene collection.

## Hue Control

Philips Hue lights on a Stream Deck + dial, in the same Player style as the Spotify dial, and on keys.

- **Hue Dial**: one room or zone (under **General → Lights**; a new dial takes the one with the most color lights). The lamp at the left and the bar have the color of your lights, the title is the room and the line below it the scene, *On* or *Off*. Turning sets the brightness (1, 2, 5 or 10% per step; down to 0% turns the lights off, turning up turns them on); the bar is white while you turn.
- **Press and turn**: one scene per step.
- **Click, double-click, triple-click, hold, tap, double tap and long touch** each do what you choose: on/off, on, off, next scene, previous scene, one scene you pick, or nothing. Default: click and tap turn the lights on or off, double-click and long touch go to the next scene.
- **Scenes…** opens a window with every scene: tick the ones for this dial and drag them into the order that Next scene, Previous scene and Press and turn go through (with none ticked: the room's scenes, then your own). ▶ shows a scene on your lights. **+ New scene** makes your own: **One color** (your lights show it while you pick; works on any room) or **My lights now** (every light of the room as it is now). Your own scenes are kept by the plugin, not in the Hue app, and every Hue dial can use them.
- **Look**: a **Color ring** in the color of your lights (or off) and **Size** Panel or Full, like the other dials.
- **Hue Lights** (key): a room or zone as a drawn lamp in the color its lights have now, grey when off. Press: on/off, hold: the scene you chose last, on these lights only; click, double-click, triple-click and hold can each be changed. Under **Look** choose the lamp and the text: name, brightness or none. **Hue** (key) is the same for all your lights, as a white Hue lamp with a colored rim.
- **Hue Scene** (key): one scene, from the Hue app or your own, with a rim and a glow in its color and its name (can be hidden). While it is on, the key is filled with the bright color; **When it is on** sets whether pressing it again sets the scene again or turns the lights off. Some names get an icon (Reading, Nightlight, Dim, PC, Beach). Your own picture: put it in `%APPDATA%\StanHue\icons` with the name of the scene, such as `red bull.png` (or `.svg`). No logos are shipped with the plugin.
- **Style** of every Hue key, under **Look**: **Border** (dark with a rim in the color of the light), **Icon** (only the icon; a scene without an icon is a dot in its colors), **Color** (a background you choose, with a ring while the key is on) or **Filled** (the whole key in the color of the light). Each key has its own style.
- **Stream Light** (key): white light for in front of the camera, a little warm (4000 K). Choose the lights, the warmth and the brightness. Press again: every light goes back to exactly how it was, with its color and brightness, or off, and a scene that was on counts as on again. This also works after a restart of Stream Deck or the PC. A light that you gave another color or scene in the meantime, or switched off, stays like that; dimming it, or turning the White Dial, does not matter. A gradient light without a scene comes back in one color.
- **Sleep** (key): dims the lights to off in 5 to 90 minutes and shows the minutes left. Press again to stop; the lights stay as they are then. The bridge does the dimming, so the PC may be off. When you turn the lights on again they come back at the brightness from before.
- **Color Dial**: turn through every color, for the lights that are on. Click saves it as a scene of your own, named after the color. **White Dial**: from warm to cool white; click goes back to the scene.
- A Hue **smart plug** is never switched, not even as part of a room or a scene: your monitors or PC could be on it.
- **Hue bridge**: on a PC where F1 Party Control is already connected to the bridge, the dial uses that connection. Otherwise press the round button on the bridge and click **Connect** within 30 seconds.

Settings are stored in `%APPDATA%\StanHue`.

## Sonos Control

Sonos speakers, straight over your home network: no login and no cloud. It finds the speakers by itself, also with a VPN on; when it does not, type the IP address of one of them under **Speakers**.

- **Sonos Speakers** (key): turns the dials into your speakers, on the page you are on; press again for your own dials. Hold it to bring the music back to this PC, at the same place in the song (needs Better Spotify Dial, connected to Spotify); **Back to this PC** is also the last choice of the Setup dial. It borrows dials of plugins from this list that can lend them.
  - **All**: turn for the volume of the rooms that take part, press to pause, press and turn for the next or previous song. **A room**: turn for its volume, press to let it take part or not; the last room cannot leave, it pauses. **Setup**: turn to choose (all together, TV only, the others), press to set. **What plays**: turn for the next or previous song, press to pause.
  - With three rooms that is six dials. With fewer, Setup and then What plays are left out: four dials are All and the three rooms. With more rooms than dials, turning the last one goes through the rest.
  - The TV cannot be paused and has no next song: there a press mutes. **Logo**: a picture from your PC on the key instead of the speakers.
- **Names** (in the settings of every key and dial): how your rooms are called on the Stream Deck. The Sonos app keeps its own names.
- **Sonos Setup** (key): puts rooms together. **All rooms**, or the ones you tick; other rooms are left alone. What plays in one of the rooms goes on in all of them.
  - **Volume** when you press the key: **Keep** what the rooms have, **One** level for all of them (with the balance, when that is on), or **Per room**.
  - **Spotify**: when it still plays on your PC or headset it comes along to the rooms. That needs Better Spotify with its Spotify login. Spotify stays in control and nothing happens on your screen. When it does not want to come, they take over the same song at the same place, with the songs that come next, and your PC pauses. Choose **Stays** if you do not want it.
  - **Music**: keep playing, press play, a **Sonos favorite**, or a **Spotify link** (playlist, album, song or podcast), with shuffle if you want. Spotify goes through the account that is linked in the Sonos app. It replaces the queue, but only once the new list is there: a list of 2000 songs takes Sonos about 13 seconds.
  - **Press again**: separate the rooms, pause, or set everything again.
  - The key has a white border while the rooms are together, has an orange border and three dots while it is working and a red border when something failed. **Style**: Border, Icon or a background color of your own.
- **Balance** (in the settings of every key and dial): fill in how far each speaker is from where you sit. The ones close by then play softer than the ones far away, so the sound comes from everywhere, and turning the group keeps it that way. You can also set the percentages by hand.
- **Sonos Dial**: turn for the volume of a room or of its whole group (the difference between the rooms stays), press and turn for the next or previous song. Click: play or pause, double-click: next song, triple-click: previous song; every gesture can be changed, also to mute, all rooms together or separate the rooms. The TV cannot be paused, so there play and pause mutes. **Room** on Automatic follows the rooms that play.

A soundbar with its Sub and surrounds, or a stereo pair, is one room and always stays whole. Favorites that only open a page in the Sonos app, such as those of Sonos Radio, cannot be started. Spotify has no share link for Liked Songs.

Settings are stored in `%APPDATA%\StanSonos`. Testing without speakers: `Sonos/tests/deck.py`; `StanSonos.exe --dump` shows what the plugin sees on your network.

## VPN Control

NordVPN for Chrome. Only Chrome goes through the VPN: games, other apps and your own network keep their normal connection.

- **VPN Dial**: turn through your own list of countries, all flags in one row from left to right (the one that is on is underlined in green), click to connect or disconnect, hold for VPN off. A tap on the screen of a new dial puts the countries on all dials (when at least one more dial can be used; otherwise it does the same as a click); on a dial from before 1.7 you choose that under **Tap**. In the settings, **Countries → Edit**, you put that list together: add countries (search in all that NordVPN has), remove them and drag them into your order. **Look** has the same choices as the other dials: Style (Player or Picture), Color ring and Size (Panel or Full).
- **VPN Key**: one country, or the last one used. The flag is bright with a green ring while connected. Hold connects to another server in the same country. Under **Look** you choose its style: Basic, Border, Icon (only the flag) or Color (your own background). **Double click** can have a second country, so one key does two: click for the United States, double click for the Netherlands. The key shows the flag of the one that is on. Only then does a click wait a moment for a second one.
- **VPN Pause**: the VPN off for 5, 15 or 30 minutes, or 1 or 2 hours. The key shows how long is left; after that the VPN comes back on by itself. Press again and it is back on at once. A Pause key with another time starts that time instead.
- **VPN Site**: the site in the Chrome window that is in front, without VPN from now on. Press again and it uses the VPN again. A check mark means it goes through the VPN, a line through the globe that it does not. It is the same list as **Sites without VPN** in the menu in Chrome. Reload the page after a change. The key reads the address bar through Windows, only while it is on your Stream Deck, and keeps nothing.
- **Off by itself** (in the settings of a VPN Key or the VPN Dial): when **VPN first** in [Volume & Launcher](#volume--launcher) turned the VPN on, it goes off again as soon as you open a service or series there that does not need it. A VPN you turned on yourself stays on.
- **Choosing on the dials**: set **Connect to** of a VPN Key to **Choose** and the key shows four flags. Press it and every dial gets a country, with the rest as a list on the last dial: five and the list on a Stream Deck + XL, three and the list on a Stream Deck +. Press a dial to connect; your own dials come back by themselves. Press the country that is on to turn the VPN off, or the key again to go back. Dials of plugins that do not lend theirs stay as they are.
- **Menu in Chrome**: click the icon of Stream Deck VPN beside the address bar. It shows the country and the server, turns the VPN on and off, pauses it for 5, 15 or 30 minutes or an hour (it comes back on by itself, also after a restart), takes another server, and has all countries with a search field, with the five you used last at the top. Under **Sites without VPN** you switch the VPN off for the site you are on, or add others. It also works while the Stream Deck app is closed.

Setting up, once:

1. **Chrome extension**: open `chrome://extensions`, turn on **Developer mode**, click **Load unpacked** and choose the folder that **Open the folder** in the settings of the key or dial shows.
2. **Log in**: press the key or dial, or **Log in** in the settings. Your Nord Account opens; choose **Get access token**, generate one and copy it. The plugin sees that you copied it and does the rest.

The token is used once, to ask NordVPN for the login of the connection, and is then forgotten and taken off the clipboard. That login stays on your PC, encrypted for your Windows account. The clipboard is only looked at while you log in, at most ten minutes.

The official **NordVPN extension can stay installed**, but install it **after** this one. Chrome lets one extension at a time control the connection, and the one installed last goes first. If NordVPN was there already, it shows *Incompatible extension found* while this VPN is on: remove the NordVPN extension and install it again from the Chrome Web Store. After that both work: this VPN while NordVPN is disconnected, and NordVPN as soon as you connect in it (the dial then says *NordVPN is on*). Clicking **Reload** on Stream Deck VPN puts it last again, so leave that; updates of the extension come in by themselves when Chrome starts.

Chrome's connections go through the plugin on your PC (`127.0.0.1:38623`), which passes them on encrypted to the NordVPN server. A small background program of the plugin does this. It starts with Windows (**Stream Deck VPN** in the list of startup apps) and **keeps the VPN on while Stream Deck is closed, restarts or is updated**. Only an update of VPN Control itself interrupts it for a moment. If the program stops, Chrome goes back to your normal connection after about 15 seconds, **without VPN**; until then pages do not open. Starting Stream Deck starts it again. About ten minutes after you remove the plugin from Stream Deck it stops for good. Click the extension's icon for sites that should keep your normal connection. For each country the plugin keeps using the same server, until you choose **Connect to another server**: NordVPN seems to count every server as a device, and *Too many devices* means that its limit is reached. That goes away by itself after a while, or when you disconnect NordVPN on another device. When a server does not answer, the plugin tries another; if none works, Chrome keeps the connection it had.

Not affiliated with NordVPN. The list of countries and servers comes from NordVPN's public API, the flags from flagcdn.com.

## Hold Dial Stack

Several dials on one dial of a Stream Deck +. Stream Deck's own Dial Stack uses every press to go to the next dial; here only a **hold** (half a second) does, so click, double-click, triple-click, turning, press and turn, tap, double tap and long touch all keep working on the dial that is shown.

- The arrow behind **Content** in the settings opens the stack, the way Stream Deck shows its own: the dials in their order, the settings of the selected one below it, and at the right the dials of all your plugins, also those of other makers. Drag a dial into the stack (or double-click it) and drag the rows into the order you want. The plugin of a dial has to be installed. The same dial can be in a stack more than once, for example App Volume for two apps.
- Select a dial for its own settings; the Stream Deck shows that dial too. The trash can (click twice) takes it out together with its settings.
- **Copy from a Dial Stack** (at the bottom of the list): drag in the dials of a normal Dial Stack with all their settings; the original stays as it is. Stream Deck's own dials are left out.
- **Show Dial Stack icon**: a small icon in the corner of the screen shows that there are more dials behind this one.
- Not available in a stack: the dial's own **Hold** (and **Click + hold** of the Spotify dial), because hold goes to the next dial.
- The stack remembers which dial was shown.

**Dials of other makers** need nothing from their maker: Hold Dial Stack runs a second copy of that plugin and is Stream Deck for it. That means:

- Such a plugin runs twice while one of its dials is in a stack on the page you see. It may ask you to sign in or connect again, because the copy has its own settings.
- A press reaches the dial when you let go, because it could still become a hold.
- Many plugins from the Marketplace keep their list of dials to themselves. If one is missing, put it once on a dial or in a normal Dial Stack. If its settings can't be shown, set it up there and use **Copy from a Dial Stack**.
- With one of Stream Deck's built-in screen layouts there is no Dial Stack icon.
- Dials that are part of Stream Deck itself can't be added, and a plugin that allows only one copy of itself may not work.

<a id="f1-race-control"></a>

## Setup

One key for a whole setup, such as Gaming, Series or Work, or for one app or a few that each get their own place.

1. Drag **Setup** onto a key.
2. Choose **Make a layout** in its settings and drag apps and websites onto your screens. Or put your windows and Chrome tabs the way you want them and choose **Save what is open now**.
3. Choose lights, sound and a monitor input if you want those to change too.

- **Click**: starts apps that are closed, opens missing Chrome windows and tabs, and puts every window back on its monitor. Windows and tabs that are already open are used again. Nothing is ever closed.
- **Edit layout**: a window with your monitors at their real size, as the monitors themselves report it.
  - Drag an app from the left onto a monitor: near the side of a window that is there, the two share its space; in the middle it goes in front of it. A window you drag onto the middle of another one swaps places with it.
  - Drag an edge for the size; it sticks to halves, thirds and quarters, and the window beside it moves along. Hold **Alt** to place or size freely. Or choose a part on the right.
  - Under **Websites**, drag a site onto a screen for a new Chrome window, or onto a Chrome window to add it there. Type an address, or choose from your open tabs. Click an address on the right to change it, drag to change the order, ★ is the tab in front.
  - Under **Files**, **Choose files…** and **Choose folders…** open a window of Explorer for a document, picture, shortcut, program, script or folder. It opens as with a double-click and its window goes to its place; something without a window, such as many scripts, just runs, with every press. A game of Steam, Epic or Ubisoft may take its time: the key is ready at once, and the window goes to its place when it comes, up to ten minutes later. A game in fullscreen stays on the monitor it chooses itself. The settings of the key have the same buttons.
  - A folder opens in Explorer, or in VS Code: click it and set **Open with** to **VS Code**, such as for a repository. A folder that is open there already is recognized by its name in the title of the window, so two folders with the same name can be mixed up.
  - **Order on the taskbar**, on the right: **My order** puts the buttons in the order you drag them, the top one on the left. Windows of one app stay together, and a pinned app keeps its place.
  - Changes are saved at once; the arrows at the top left or Ctrl+Z take them back. **Open this setup** tries it.
  - Click an app for a map of your screens and its sizes, or right-click it for the same in a menu.
  - **Minimize**: drag an app to the bottom of a screen. It shows as a small icon on that taskbar, and opens on that screen later. Drag the icon back to open it with the setup again. Click it to choose where and how large it opens: drag the dashed outline or its edges, or choose a size on the right.
  - **A screen that is off**: its apps open minimized on the main screen. Their own place is kept for when that screen is on again.
  - The button at the top left holds your setups: choose one, rename it with the pencil, or make a new one.
  - **Arrange screens**: drag the monitors the way they stand on your desk. Lines show whether they are centered or level; click a label to put one exactly right. Give a screen your own name, or correct its size if it reports a wrong one.
- **Place**: a window goes back to where it was when you saved it. Or click it under **Opens** and choose a monitor and a part of it: full screen, a half, a third, two thirds or a quarter.
- **Chrome window**: when the tabs are not open yet and Chrome is already open on that monitor, they are added to that window. The tabs of the setup go first, in their order; the page with extensions goes last.
- **Chrome profile**: under **Chrome tabs**, choose the profile a setup opens in. **Automatic** uses the profile you chose last, with a separate one for setups that have Work in their name. Your choice stays on your PC.
- **Size**: the plugin asks each app how small and large its window may be. An app that needs more than its part gets it, and the windows beside it make room. One that cannot get that large stands in the middle. An app that does not fit on a monitor stays where it is; the settings show **too small** at that monitor. MultiViewer and Ultimate F1 Viewer windows are left alone, because F1 Race Control places those.
- **Pages**: click a Chrome window under **Opens** to add a page or take one out. A tab saved as the front page of a site, such as `netflix.com`, counts as open on every page of that site, also in another Chrome window: an episode you are watching stays where it is.
- **Other windows**: what happens to windows that are not in the setup. **Leave**, **Make room** (windows in the way move beside it and get smaller if they must; without room they stay behind it) or **Minimize**. On a monitor with a game in fullscreen nothing moves aside.
- **Press again**: **Same again**, or **Put back**: every window goes back to where it was before, and apps that were started are minimized. If you moved a window of the setup yourself, the press places it again instead. New layouts start with **Make room** and **Put back**.
- **Style**: for each key, **Border** (dark with a border in the color of the setup), **Icon** (only the icon) or **Color** (a background you choose). While the setup is on the key glows, or shows a line or a ring.
- **Theme**: **Orange** (the same on every key with this theme; new keys start with it) or **Per setup** (the color you choose for the setup). With Orange you can use your own picture for AI and for the controller: `ai.png` and `pad.png` in `%APPDATA%\StanSetup\look`, a square picture of the whole key with a see-through background.
- **Animation**: what the key shows while the setup opens. **Dots**, **Off**, or **Moving**: any mix of **Border** (fills up with every window that is ready), **Icon** and **Windows** (small windows fly to their places). New keys start with Border and Icon. Press again while it opens to stop the movement; the setup still opens. **Show on key** plays it without opening anything. The Be Right Back key has its own: **Fade**, **Pour**, **Circle**, **Peek** (a figure walks off the key and peeks around the edge until you are back), **Roll** (the same in a wheelchair) or **Off**, with a dip or the border.
- **Name and look**: an icon, an icon with the name, or an icon with small monitors (white where something goes). Choose the icon yourself, or the logo of the app.
- A warning on the key means something went wrong; the settings say what, and also have the smaller notes of the last press.
- **Hold**: only puts the windows that are open back in place.
- **Double-click**: nothing, or your own choice: **Show the next setup** puts your next setup on the key (nothing opens until you press), so one key is enough for several setups. Or save what is open now.
- Untick windows of a whole desk that you do not want in the setup, take apps you chose out with ✕, and do the same with tabs.
- Games and videos in fullscreen, MultiViewer and Video Snap are never saved or moved.
- Windows of apps that run as administrator cannot be moved.

**Be Right Back** is a second key, for when you walk away. It mutes your mic, deafens you, pauses the music and the series or video in Chrome and turns the camera away. It can also turn your camera off in Discord, stop sharing your screen and, while you are live, go to a break scene in OBS with your stream mic and camera off: turn those on in the settings. The key is orange while you are away.

- **Press again**: everything goes back as it was. What was already off stays off.
- **Hold**: the same as a press, and your PC locks as well. Hold it while you are away and it only locks; you stay away. Turn it off with **Hold: lock my PC too**.
- **Parts**: turn off what the key should leave alone.
- **Camera off in Discord** and **Stop sharing my screen**: turn these on yourself. Back in the same call, your camera is on again and you share the same screen, window or game as before. Discord opens its share window for a moment to choose the screen. Nothing starts when you left the call. Needs Discord Control 1.9.
- **In OBS, while you are live**: choose a break scene, your stream microphone and your camera. Back, OBS shows the scene from before, with the microphone and camera as they were. Needs OBS Control 1.3.
- **Style**: **Border**, **Icon** or **Color**, as on the Setup key.
- **Icon**: **Walking**, **Empty chair**, **Out of the door** or **Moon**.
- It asks the other plugins to do this: Discord Control 1.6 (logged in to Discord), Spotify 2.3, Volume & Launcher 3.39 and Camera Control 1.1, or newer. One that is older or not there is skipped.
- If something could not be put back, for example because Discord is closed, the key stays orange and the settings say why. Press once more to try again.

**Chrome tabs** need the extension that comes with the plugin, once in every Chrome profile you use: open `chrome://extensions`, turn on **Developer mode**, click **Load unpacked** and choose the folder that **Open the folder** in the settings shows. The extension only talks to the plugin on your PC. Your setups, with the addresses of your tabs, stay in `%APPDATA%\StanSetup`. Incognito windows get no tabs saved.

Lights, sound and monitor input go through [Hue Control](#hue-control), [Scarlett Switch](#scarlett-switch) and [Monitor](#monitor), which have to be installed.

## PC Stats

How your PC is doing, on keys and Stream Deck + dials.

- **Stats**: temperature, load and speed of the CPU; temperature, load, speed, power, fan and video memory of the graphics card; FPS, memory, download, upload, ping (to 1.1.1.1) and disk activity. **Shows** under **General** is the one on screen now; tick under **Switch between** the ones you also want to go to. With **List** and **Overview** you choose the four stats themselves.
- **PC Stats Key**: **Graph** (the number with the last minute below it), **Small** (a small line in the corner), **Gauge**, or **List** with the first four stats.
- **PC Stats Dial**: **Graph**, or **Overview** with the first four stats as gauges. Turning goes to the next stat.
- **Look** of a key: **Border**, **Plain** (only the number and graph) or **Color** (your own background, which turns red when a value is too high). **Show** both, only the number or only the graph.
- **PC Stats Wide Key**: put two directly beside each other and they become one wide key, with the number on the left and the last minute over both. Settings of one half also go to the other.
- **PC Stats History Dial**: load and temperature of the CPU or graphics card, or download and upload, over the last 1, 5 or 30 minutes. Turn to change the time.
- **Heaviest Programs Dial**: the programs that use the most memory or CPU. Turn to choose, click to go to that program, hold to close it. It asks first: press the dial or tap **Close** to go on; turning, tapping **Keep** or waiting leaves the program open. Closing is the same as the X of its windows, so a program can still ask to save. What stays behind without a window is ended after five seconds. Windows itself, services and Stream Deck are not in the list.
- **Click**: more numbers for six seconds, such as the apps that use the most CPU or memory. **Double-click** (key): next stat. **Hold**: Task Manager. Each can be changed.
- **Temperature colors**: green, orange and red, with your own limits for CPU and GPU.
- **CPU temperature** needs [Core Temp](https://www.alcpu.com/CoreTemp/) or MSI Afterburner running, because Windows does not share it. **FPS** needs RivaTuner Statistics Server, which comes with MSI Afterburner. MSI Afterburner alone is enough for both: take **4.6.6 Final** or a newer Final version (not the beta), and leave RivaTuner ticked while installing. **Sources** in the settings shows what you have, which version to take, and opens the download page or starts the program.
- Graphics card stats need an NVIDIA card.

Nothing is measured while no key or dial of the plugin is in sight, unless you use a History Dial: that keeps measuring, so its graph is complete when you come back. That stops when you have not used one for two weeks.

## Calendar

Your next appointment on a key or a Stream Deck + dial, counting down in minutes. Works with Google Calendar, Outlook and every other calendar with an iCal link, without logging in.

- **Colors**: the color of the calendar while there is time, orange from 15 minutes before, red from 5 minutes before, and green during the appointment, with the minutes that are left. You choose both moments.
- **Click**: opens the video call of the appointment (Google Meet, Teams, Zoom or Webex), otherwise that day in Google Calendar or Outlook. **Double-click** (key) or **turn** (dial): the appointments after it. **Hold**: the rest of your day, or the next day when today is done. Each can be changed.
- **Calendar Key**: **Calendar** (an icon with the time left below it), **Countdown** (large minutes), **Ring** or **Card**, each with a **Border**, **Plain**, as **Icon** only or on a **Color** of your own.
- **Several calendars**, each with its own color. An appointment that is in two of them shows once. A key can also show one calendar only.
- **At the same time**: a short task inside a long appointment goes first, and **+1** says there is another one.
- **All-day events** are hidden, and tasks marked as free are shown; both can be changed.

**Adding a calendar**: paste its iCal link under **Calendars** in the settings, which also show where to find it. For Google that is the *Secret address in iCal format*, for Outlook the *ICS* link under *Publish a calendar*. Whoever has that link can read your calendar, so it is kept in Windows Credential Manager on your PC and nowhere else. For a work calendar, check first that your employer allows it.

The plugin reads your calendars every five minutes while a key or dial is in sight. How soon a change is in the link is up to Google or Microsoft. Without internet it goes on with what it knew; a yellow triangle appears when that is over an hour old.

## Pull Requests

The open pull requests of your GitHub repositories, on a key or a Stream Deck + dial.

- **Pull Requests Key**: how many are open. **Click** opens the list on GitHub, **hold** refreshes. As **Icon** or **Count**, with a **Border**, **Plain**, as **Icon** only or on a **Color** of your own.
- **Pull Requests Dial**: a list for each repository, the newest on top. **Turn** to choose one, **click** to open it, **tap** to refresh. Each gesture can be changed.
- **Reviews**: a check is approved, a cross is changes requested and three dots is still waiting. With teams, **T** (test) and **D** (dev) each have their own verdict: one person who asks for changes is enough for a cross.
- **Ticket**: when titles start with something like ABC-123 the dial finds the tickets by itself, also in the branch or the description. Or fill in the letters under **Ticket prefix**. However it was written (*abc 123*, *Abc_123*), you see ABC-123. A repository without any tickets shows the titles.
- **Show**: choose what is on the dial: number, ticket, title, reviews, the owner and name of the repository, and the counter.

**Setting it up**: paste a fine-grained GitHub token under **GitHub login** in the settings, with read-only access to *Pull requests*, and to *Members* of the organization when you use teams. Then add your repositories, one on each line: `owner/repo | LABEL | dev, test`. Label and teams can be left out. The token is kept in Windows Credential Manager and only sent to GitHub.

GitHub is asked every minute, or as often as you choose, and only while a key or dial is in sight. Without internet the list stays, with a yellow triangle.

## Camera Control

For an **Insta360 Link**, **Link 2** or **Link 2 Pro** on USB. (The Link 2C models have no motor and do not work.) The plugin talks to the camera itself, beside the app that shows the picture; Insta360 Link Controller does not have to run.

- **Camera Dial**: turn to aim the camera, click to switch between left / right and up / down, press and turn to zoom. The map shows where the camera looks. Two dials instead of one? Set **Turn** to **Left / right** on one and **Up / down** on the other. **Text** set to **Simple** shows one large number.
- **Camera Setups Dial**: turn through the setups you saved in Insta360 Link Controller. The camera goes when you stop turning, or only when you press (**Go there**).
- **Camera Setup Key**: goes to one setup, or to the next one. It lights up while the camera is there. Shows an icon that fits the name, one you choose, or the photo from Link Controller. With **Press again** set to **Look away**, pressing the setup you are in turns the camera aside: the icon turns red with a line through it. Press once more to go back to that setup. **Name** hides the name. **Hold** set to **Look away**, here and on the AI Tracking Key, turns the camera aside and back when you hold the key.
- **AI Tracking Key**: AI tracking on and off. The camera keeps looking the same way when you switch it off. With **Press again** set to **Look away** a second press turns the camera aside, and a third follows you again; if a setup with tracking of its own is chosen, the key of that setup then lights up instead. **Off, then away** goes round three steps: it follows you (filled), stands still (dimmed), looks away (red with a line). It goes on from what the camera really does, also when you changed that elsewhere. Turning a dial also switches it off, because it would turn the camera back.
- **Camera Move Key**: turns the camera up, down, left or right, zooms in or out, looks straight ahead without zoom, or zooms back to 1×. Hold an arrow or zoom to keep moving. The arrows and zoom switch AI tracking off, because it would turn the camera back. **Fine steps** makes the arrows and the Camera Dials go in steps of 1° until you press it again.
- **Camera Spot Key**: hold to save where the camera looks now, press to go there. Dimmed means nothing is saved yet; filled means the camera is there. Keys with the same spot number share one place.
- **Look Away Key**: turns the camera all the way to the side, and back to where it was with the next press. The camera itself stays on, and other apps still get its picture.
- **Style** of each key: **Classic**, a pink **Border**, only the **Icon**, or a background **Color** of your own.
- On the dials, a tap or click switches AI tracking and holding looks away. Every gesture can be changed, also to one of your setups.

A setup brings back direction, zoom and mode (AI tracking, DeskView). Things Link Controller adds to the picture itself, such as a background, blur or filter, do not change.

With its lens straight down the camera goes to sleep by itself and ignores the plugin; lift the lens by hand to wake it.

## Pages

Keys that open a page of your profile.

- **Page**: choose the page, an icon and a color. The key of the page you are on is lit, and the color slides to the one you choose.
- On a page that you open from several others, the key of the page you came from stays lit and takes you back there.
- Keys of the other plugins can open a page too, for example when you hold them. That goes through this plugin. The other way around, holding a page key can ask another plugin for something, with the setting `hold`: `discord:normal` gives Discord your own microphone back and stops the sounds.

## Clipper Control

For the clip recorder **Clipper** on Windows. The plugin reads what Clipper is doing and presses the shortcuts you set in Clipper, so set those first (Settings, Shortcuts). It never changes Clipper's own settings.

- **Clip Key**: press to save a clip, double-press to start or stop a recording, hold for clipping on or off. The rim fills until a whole clip is ready. After a press you see a flash, and once Clipper has saved the clip its last picture with a check mark. If Clipper is closed a press starts it, and if clipping is off a press switches it on.
- **Other lengths**: Clipper has a normal, a short and a long clip, and you set their lengths in Clipper. Choose **Save a short clip** or **Save a long clip** for a gesture, or place one Clip Key for each: the key then shows its length. Clipper needs a shortcut for them: open its Settings, click **Add clip key** (the first is the short clip, the second the long clip) and press the key on your Stream Deck while Clipper waits; it fills in a shortcut that is on no keyboard. With a long clip, Clipper keeps that many minutes in memory.
- The Clip Key also warns: the rim fades in and out when a game runs while clipping is off, and the key turns orange when Clipper found a problem with its sound.
- **Last Clip Key**: shows the newest clip. Press to copy it (paste it in Discord with Ctrl+V), double-press to play it, hold until the rim is full to move it to the recycle bin. Let go earlier and nothing happens.
- **Clips Dial**: shows the game and how much of a clip is ready. Turn to go through your clips; click to copy the one you see, or to save a new clip when you are not browsing. Tap to play, hold for clipping on or off.
- **Shorten a clip**: press and turn the dial to choose how much of the end to keep, then click. You get a short copy beside the original, which is also ready to paste.
- The color is the accent color you chose in Clipper, or one of your own. Every gesture can be changed.

In Clipper's editor mode nothing is recorded: the key shows scissors and a press opens Clipper.

## OBS Control

Keys for **OBS Studio** on this PC. In OBS, open **Tools → WebSocket Server Settings** once and check **Enable WebSocket server**. The plugin reads the password from OBS itself, so there is nothing to fill in.

- **Scene Key**: switches to a scene. The key is filled while that scene is on, also when you switch in OBS itself.
- **Stream mic off once**: for scenes like Starting, Be right back and Ending. When such a scene starts, your microphone in OBS goes off, once: you can switch it on again whenever you want. Back on another scene it goes on again if it was on before. This also works after closing OBS in between. Your mic in Discord and your camera stay as they are.
- **Source Key**: switches a sound or a picture on or off, such as your stream mic, facecam or Discord. Red with a line while it is off. A picture goes on and off in every scene it is in, and a second one can go with it, such as the frame around your camera.
- **Go Live Key**: hold to start or stop your stream, so it never happens by accident. While you are live it shows how long. Choose **Press** if you do not want to hold.
- **Record Key**: starts and stops recording, with the time on the key.
- **Clip Key**: saves the last part with the replay buffer of OBS (Settings, Output, Replay Buffer). OBS keeps the last seconds in memory and a press saves them. While the buffer is off the key is dim and says **Clips off**; a press switches it on. **Hold** switches it on or off, or does nothing. Switching off loses only what you did not save.

Icon, text and color of every key can be changed, and so can its style: **Border** (dark with a colored border), **Icon** (no background or border) or **Color** (your own background). While OBS is closed the keys are grey and do nothing. A hidden OBS that another program brings along, such as the recorder of Clipper, is left alone.

## F1 Party Control

For watching F1 with [MultiViewer](https://multiviewer.app/download) (required) and [Ultimate F1 Viewer](https://github.com/MRAJEKO/UF1-Viewer-with-F1MV/releases/latest) (optional). If either is missing, the plugin says so and offers the download page.

- **F1 profile**: the plugin brings a ready profile for the Stream Deck + (8 keys and 4 dials), the Stream Deck (15 keys) and the Stream Deck XL (32 keys). Put the **F1 profile** key on your own page; the first press asks to install the profile for your Stream Deck and opens it. **Back** returns to the profile you came from. The profiles are built by `F1/profiles/make_profiles.py`.
- **With [F1 Party](https://github.com/Jeremy0538/f1party) installed**, the keys only tell F1 Party what to do: Race, Quali, Session and Close F1 open and close everything the way F1 Party's "Open with" says, and the Party key runs the watch party. Without F1 Party the plugin does it all itself, as below.
- **Race** / **Quali**: opens your MultiViewer setup and Ultimate F1 Viewer layout with that name, for the live session or otherwise the latest replay. Fills onboards of drivers outside the top teams with the best of the rest and picks the drivers in battle mode. Optionally zooms the Live Timing to fill its window (setting "Fit Live Timing to its window", on by default).
- **Grand Prix** and **Weekend session**: the race weekend that is on or comes next. The first key shows the flag, the name and the round; press it to look one weekend further (back after 15 seconds). Up to five session keys show each session with its time and day, sprint weekends too. The next session is lit and counts down. Press a session that is on to open it live, or one that is over to open its replay. Side by side on one row they can form one block with one border: turn on **One block** in the settings of each of them (off by default).
- **Track status**: the light panel beside the track: green, yellow, double yellow, red and the finish, and the SC and VSC board. Works without Philips Hue; with Hue a press sets whether your lights join in (a small crossed-out bulb: they do not).
- **Look**: every key has its own. **Border** is dark with a bright red border, **Icon** only the icon, **Color** your own background. Keys with an icon also have the two older styles: **F1** (the formula1.com card) and **Main menu**. Keys made before version 1.34 keep the style they had until you choose another.
- **Weather**: air, track and rain while you watch, otherwise the forecast for the next session (from 15 days ahead).
- **Top 3**: the first three of the session you watch, with their gaps, at your own delay, so without spoilers.
- **Standings**: the top 3 of the championship; press for drivers or teams. While you watch a race it shows the championship as it would stand now. Outside a session it shows the real standings, also when you have not watched the last race yet.
- **Session**: time or laps remaining; press for more pages (weather, wind, chance of rain, leader, fastest lap, safety cars and red flags). Without a running session it shows the next session with a countdown.
- **Start / end session** (was Close F1): with F1 Party and no session open, it opens F1 Party on its calendar to pick one. With a session open it ends it with one press. With F1 Party, F1 Party closes the streams and the rest as set there and the party stays; without it the plugin closes everything (the same as holding Race or Quali for 1 second).
- **Replay**, **Hide**, **Invite**: extra keys to swap in. Replay jumps 10 seconds back (onboards and, as the F1 Party host, the party follow); Hide minimizes F1 and mutes everything (press again to bring it back), hold it 1 second to refresh only the streams that are stuck (loading, frozen or broken) and start missing ones again, then the onboards sync and the best of the rest is picked again; Invite sends the F1 Party invite to Discord.
- **Start together**: F1 Party's five start lights for the whole party, then everyone plays at the same moment (starts a party first when you're not in one).
- **Fullscreen**: main MultiViewer screen fullscreen on or off.
- **Party** (was Sync; a screen with the number of people watching and a person for each, up to four; green: everyone in sync, amber: someone is not yet, red: no connection, grey: you're not in a party): **press** → no party yet: F1 Party starts one; in a party: sync (a guest jumps to the host, the host has everyone sync to their main screen). **Double-press** → copy the party code. **Triple-press** → send the Discord invite. **Hold 1 second** → leave the party. Set up Discord invites in F1 Party once. Without F1 Party a press syncs all streams to your main screen.
- **F1 Party**: when you join a party in [F1 Party](https://github.com/Jeremy0538/f1party) with "Stream Deck: F1 Race Control" chosen, the plugin opens the host's session as Race, Quali or Practice would. It listens on `127.0.0.1:9335` only (`GET /f1/status`, `POST /f1/open {"kind": "race", "contentId": "…"}`) and refuses requests from web pages.
- Dials: **Live delay**, **Volume**, **Track status** (flags on Philips Hue) and **Flag lights** (which Hue room).

**Older keys** (no longer in the action list; keys you already placed keep working):

- **F1 Mode**: sets everything up on a separate "F1" desktop. Double-click hides and mutes everything, hold for 1 second closes everything. The taskbar setting chooses what happens to the Windows taskbar meanwhile: main screen only, hide automatically or leave as it is (put back when F1 closes).
- **Pause** and **Go live**: MultiViewer controls. In an F1 Party, **Pause** pauses the whole party (setting "pause everyone"; off = only you, the party plays on and you catch up).

Philips Hue is optional: pair your bridge in the settings of the Track status dial. Without Hue those functions show "Not set up". Use your own logo locally: put it in `%APPDATA%\StanF1` as `f1-logo.svg` or `f1-logo.png`. F1 Mode shows it on its key, and `install.ps1` also puts it on the F1 Mode icons of the installed copy. No logo is shipped with the plugin.

**Privacy:** the plugin stores no F1 TV or MultiViewer sign-in and sends no data to its author. MultiViewer and Ultimate F1 Viewer use their own sign-in on your own PC. Settings, such as your Hue Bridge key and window positions, are only stored locally in `%APPDATA%\StanF1`. For the calendar and replays the plugin requests public data from OpenF1 and F1 TV, for the standings from Jolpica and for the weather from Open-Meteo, all without signing in. MultiViewer and Ultimate F1 Viewer are started with a debug port (9334 and 9333) that can only be reached from your own PC.

Works on Windows with the Stream Deck app or with [OpenDeck](https://github.com/nekename/OpenDeck), and on Linux (x64) with OpenDeck. The `F1.streamDeckPlugin` file contains both versions; install it in OpenDeck through the Plugins tab. Only one app can drive a Stream Deck at a time, so on Windows close the Stream Deck app completely before you start OpenDeck. Building from source: `F1\install.ps1 -OpenDeck` installs into OpenDeck instead of Stream Deck.

| | Windows (Stream Deck or OpenDeck) | Linux (OpenDeck) |
|---|---|---|
| Flags on Hue, latency, volume, pause, live, sync, fullscreen, Session | yes | yes |
| Race / Quali: MultiViewer setups, Ultimate F1 Viewer layouts, best of the rest, battle mode | yes | yes |
| Find the latest replay (OpenF1, F1 TV) and open it in MultiViewer | yes | yes |
| Start (with debug port) and close MultiViewer and Ultimate F1 Viewer | yes | yes |
| Separate "F1" desktop | yes | no, you stay on the current workspace |
| Put windows in place, stack by height, battle mode in front of the flag bar | yes | no, your window manager does that |
| Double-click F1 Mode: minimize everything | yes | no (muting does work) |
| Message when an app is missing | window with Yes/No | zenity or kdialog, otherwise a notification and the download page through `xdg-open` |

On Linux the plugin finds MultiViewer as .deb/.rpm (`multiviewer`), as Flatpak or as an extracted zip, and Ultimate F1 Viewer as an AppImage in for example `~/Applications` or `~/Downloads`, or through a shortcut in `~/.local/share/applications`. If an app is somewhere else, set its path as `MultiViewerPath` or `Uf1Path` in `~/.config/StanF1/settings.json`. On Linux the settings, the log and a custom logo are in `~/.config/StanF1`. The Stream Deck + dials depend on what OpenDeck and your device support.

## Video Snap (Chrome extension)

A Chrome extension for Windows that snaps a video to one side of the screen, without black bars, and leaves the rest free for another app or a second video. On a wide monitor the video goes left or right, on a vertical one to the top or bottom, with up to three videos above each other. It adds its own button to the video player, and works on its own or from the **Video Snap on / off** gesture of App Volume and App Key in Volume & Launcher. Its own texts are in Dutch.

**[Download Video Snap for Windows](https://github.com/StanvanDaalen/streamdeck-plugins/releases/latest/download/Install-VideoSnap.exe)** (64-bit; no PowerShell or .NET needed)

1. Double-click the file and click **Install**. It installs the extension and the small Windows helper that places the windows, for your account only, and with a Stream Deck also the [three keys](#video-snap-keys), which you confirm in Stream Deck. The file is not signed, so Windows can warn about an unknown publisher.
2. Follow the steps for Chrome that the installer shows.
3. Refresh the tabs that were open.

Loading only the extension is not enough: without the helper there is no choice of apps beside the video.

**An app is too wide?** With Windows scaling at 125% or 150% many apps need more than the free space. Right-click the Video Snap icon and turn on **Video kleiner maken als een app niet past**: such an app then gets the room it needs and the video becomes a little smaller. Off by default, so the video keeps the full height.

**Updating**: run the new file; close Chrome first when it says so. **Removing**: run `"%LOCALAPPDATA%\VideoSnap\hulpprogramma\SideVideoHost.exe" --remove` and remove the extension in Chrome.

**Building it yourself** (needs the .NET 10 SDK): run `VideoSnap\install.ps1` and load `VideoSnap\extension`. Run `install.ps1 -Remove` to undo it. `package.ps1` makes the installer.

## Video Snap keys

Three keys for the video you watch in Chrome. They are in the [Video Snap installer](#video-snap-chrome-extension). A key shows whether it is on, and is dimmed without a video. Press again to go back.

- **Video Snap**: the video to one side of the screen, the rest free.
- **Zoom to Fill**: fills a wide screen with the video. Presses the button of the separate Chrome extension **Zoom to Fill - Ultrawide Video** where that has one; on other services, such as SkyShowtime, or without that extension, Video Snap fills the screen itself.
- **Picture-in-Picture**: the video in Chrome's own small window, which stays on top.

The keys need version 1.14 or newer of the [Video Snap extension](#video-snap-chrome-extension) and go to the video that plays; when none plays, to the one you used last. Chrome only allows Video Snap and Picture-in-Picture after a key press in the page, so the window with the video comes to the front for a moment; after Picture-in-Picture you are back where you were. A warning sign means it did not work, for example because no video is open.

**Look**, for each key: **Border** (dark with a blue border, filled while it is on), **Icon** (only the icon, blue while it is on) or **Color** (your own background, with a ring while it is on). With **One block** on, keys with a border that are beside each other share one border.

## Building

Requires the .NET 10 SDK. `install.ps1` in `VolumeLauncher`, `Scarlett`, `Monitor`, `Spotify`, `ConsoleAudioDial`, `Hue`, `DialStack` or `F1` builds a plugin and installs it on this PC. Every `install.ps1` then also puts the update on GitHub as a new release, through `publish.ps1` (for `ConsoleAudioDial` only with `-Publish`). `package.ps1` only creates the files of a release, in two folders:

- `dist\plugins`: the Stream Deck plugins, for this repository
- `dist\extensions`: the Chrome extensions, for [chrome-extensions](https://github.com/StanvanDaalen/chrome-extensions)

What is both a plugin and an extension is in both. Those extensions have their source here; `package.ps1` copies them into a checkout of `chrome-extensions`, and `publish.ps1` pushes that and makes a release there when a version changed (`publish-extensions.ps1 -DryRun` shows what it would do). Volume Booster has its source in `chrome-extensions`. The list of extensions and installers is in `package.ps1`; the installer itself is in `Installer`, and `Installer\tests\test.ps1` tests all of them in a made-up user folder, without touching your own Stream Deck or Chrome.

`Scarlett` uses a few files from `VolumeLauncher\src` (icons, image loading, the log), so both plugins look the same.

`DialStack` carries a copy of the layouts and settings panels of the dials it can show, made by its build. After a change to one of those, also build and install `DialStack`. A plugin joins through `DialStack\shared\StackLink.cs`.

### Keeping track of what's new

For every change, add a line to [CHANGELOG.md](CHANGELOG.md) under **Unreleased**, in the group **New**, **Improved** or **Fixed**, with the plugin name first. `publish.ps1` uses those lines as the release notes of the new release and moves them in CHANGELOG.md under the new version number.
