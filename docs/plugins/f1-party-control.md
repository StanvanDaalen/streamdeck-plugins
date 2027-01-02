<!-- top: made by catalog.ps1 from catalog.json -->

# F1 Party Control

Watch F1 with MultiViewer: open race and quali layouts, flags on your Hue lights, latency and volume. Comes with its own profiles.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You watch Formula 1 with MultiViewer and want the whole race layout open with one press, and the flags, weather and standings next to your screen. Also for watching together with friends. |
| **You do not need it when** | You watch F1 on your TV or in a normal browser tab: almost everything here needs MultiViewer. |
| **You need** | MultiViewer. Also works on Linux with OpenDeck |
| **Works on** | Keys and dials |
| **Your first step** | Put the key F1 profile on your page and press it. It installs a ready-made profile for your Stream Deck, so you do not have to place keys yourself. |

**What it does**

- One press opens your race or quali layout
- Track status on the key, and as flags on your Hue lights
- Dials for delay and volume, so you stay in sync
- Weather, top 3, standings and time left
- Comes with ready-made profiles

**Goes well with**

- [Hue Control](hue-control.md): your own lights the rest of the week; the flags on your lights also work without it

## Everything it can do

<!-- /top -->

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
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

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
