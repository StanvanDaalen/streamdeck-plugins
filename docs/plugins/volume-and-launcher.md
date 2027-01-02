<!-- top: made by catalog.ps1 from catalog.json -->

# Volume & Launcher

Volume of games, apps and Windows on dials. Keys that start, hide and close games and apps, and that continue your series.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You want the volume of your game, your browser and Windows under your fingers while you play, and start games and apps without looking for them. Also for who watches series: a key continues each series at the episode where you stopped. |
| **You do not need it when** | You only want the volume of Spotify or Discord: Better Spotify and Discord Control do that better. |
| **You need** | Nothing. Optional: its Chrome extension, to show what a streaming site plays |
| **Works on** | Keys and dials |
| **Your first step** | Put Game Volume on a dial and start a game. The dial finds the game by itself. On a Stream Deck without dials, start with a Game Key or App Key. |

**What it does**

- Dials for the volume of your game, of any app and of Windows
- The game dial finds the game you play by itself
- Keys that start, hide and close games and apps
- Large pictures over several keys, with facts about the game
- Series keys that continue where you stopped

**Do you also use one of these?** Volume & Launcher works without them, but together it can do more:

- [Video Snap](video-snap.md): a volume dial or app key can put your video on one side of the screen
- [VPN Control](vpn-control.md): the VPN goes on by itself before a service or series that needs it
- [Pages](pages.md): a game, app or series key can open a page of your profile

**What it adds to your other plugins**

- [Setup](setup.md): Be Right Back pauses your series or video too

**Goes well with**

- [Discord Control](discord-control.md): the volume of each person in the call, next to the volume of your game

## Everything it can do

<!-- /top -->

Volume dials for the game you are playing, for any app and for Windows itself, keys to start, hide and close games and apps, and keys for the Windows volume, output device and microphone. Everything shares one game library: a custom name or logo for a game shows up right away on every dial and key of that game.

Games are found automatically through Steam, Epic, Xbox and Lunar Client. You can add other games yourself in the Game library.

## Game Volume (dial)

Controls the volume of the game that is open right now, with that game's name and logo. Choose one game under **Game** and the dial always belongs to that game; while it is closed, the dial shows the game's logo, its name and *Click to play*, like App Volume with a closed app, and a click or tap starts it.

- **No game: List** (the default for a new dial; dials set up before keep **Controller**): while no game runs, the dial lists your games to start, like the list of calls on the Discord dial. The list starts at its first game, three at a time. Turn to choose, click (or tap the chosen row) to start it, tap the row above or below to move there The chosen game shows only its name, and *Starting…* after a click. Once the game runs, the dial is its volume dial again. **Games** (one line: *All games* or how many you chose) opens a window with every game and its icon: click a game to tick it, and drag the ticked ones into your own order (or use the arrows that show on hover); with none chosen, the list has every game in your library with the last played first. Not with one fixed game under **Game**.
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

- **While playing**: the status line shows how long the game has been running (*Playing · 1h 05m*). Minecraft says which one plays: *Lunar* (Lunar Client), *Java* (Microsoft's Minecraft Launcher) or *Bedrock* (Minecraft for Windows), each its own game in the library. **Color ring** *Game color* is the game's color while it runs and white while none runs.
- **Turn**: volume, in steps of 1, 2, 3, 5 or 10% (**Volume step**, 5% for a new dial).
- **Click, double-click, triple-click and hold** (also tap, double tap and long touch on the screen): for each gesture choose mute, mute microphone, minimize/open, close, favorite volume or nothing. Default: click = mute, double-click = minimize/open, hold = close.
- **Press and turn** (under Controls, Turning): with **Game / Discord balance** chosen, you shift the volume between the game and Discord: the game louder and Discord quieter, or the other way round.
- **Look**: **Style** *Player* (like the other dials: icon, name, status and volume; a controller when no game runs), *Picture* (the same on the game's artwork) or *Classic* (the old look, with the logo as a small icon or as the background); the game name or your own text as title; the volume bar in white or in the game's color.
- **Favorite volume**: set a fixed volume per game, or take the current one. With **Start games at favorite volume** the game always starts at that volume.
- **Game options** (apply to all Game Volume dials):
  - **Remember volume per game**: every game starts at the volume it had last time.
- **Game library** (folded away; click to open): pick a game and give it your own name or image (a file or from the Stream Deck icon **Library**), mark something as **Not a game** so it no longer counts as a game, or remove a game you added yourself. Under **Add game** you add a game with a name and its .exe. The game you are playing is at the top and already selected.

## App Volume (dial)

Controls the volume of one app, such as Discord, Chrome or Spotify.

- **Turn**: volume. While the app plays something, **press and turn** rewinds or fast-forwards per step, by 5, 10, 15, 30 or 60 seconds (the step right behind it, 5 by default).
- **Click, double-click, triple-click and hold**: the same choices as Game Volume, plus play/pause, next track, previous track and **fullscreen on / off** (brings the window with the video to the front; in a browser the Chrome extension presses the site's own fullscreen button, on any service or YouTube, otherwise F, and in an app F or F11; Esc when it is already fullscreen). **Video Snap on / off** is for those who have the [Video Snap](video-snap.md) extension in their browser: it presses that extension's button in the player, so the video goes to one side of the monitor, and back; Fullscreen and Minimize / open also know a video that is on the side. Default for a new dial: click = play/pause, double-click = next track, triple-click = previous track, hold = mute.
- **Tap and long touch**: the touch screen can have gestures of its own from the same list, or **Same as the dial** (a tap is a click and a long touch is a hold). **Double tap** has its own choice, Nothing by default; once set, a single tap waits a moment for a second one. Default for a new dial: tap = fullscreen, long touch = minimize/open.
- **While playing**: when the app plays something, for example a YouTube video, the dial shows the title, channel, picture, play/pause and a timeline. Styles: **Player** or **Picture** (the picture across the whole screen). Look → **Size**: **Panel** keeps the dial inside the rounded panel of a touch-strip background (full-screen pictures get its rounded corners), **Full** uses the whole screen. A short turn briefly shows the volume.
- **Identify app**: shows which app or service plays, so you can tell the dial apart from the Spotify dial: a browser gets YouTube red and Spotify gets green. Tick any of: the play button, the timeline and a small black-and-white logo; all three are on for a new dial.
- **Streaming services**: in a browser or in the service's own app, the dial recognizes YouTube, TikTok, Netflix, HBO Max, Paramount+, Viaplay, Videoland, SkyShowtime, F1 TV, MotoGP, WEC, Disney+, Apple TV, Prime Video, Ziggo GO, ESPN, KPN TV and Odido TV. It then uses that service's color and small logo, and shows the episode on top with the series below in lighter grey. A browser is recognized by its active tab; when no service is found it counts as YouTube. When a service reports no episode (Netflix in a browser), the dial shows the service's name. Titles like "Watch Sheriff Country Season 1 Episode 8: Death & Taxes - Paramount+" are split into the episode (Death & Taxes) and the series (Sheriff Country).
- **Service logos**: the small white logo is made on your PC from the service's real logo, fetched once from the service's own site, Google's icon service (only the service's web address is sent) or Wikimedia Commons, and kept in `%APPDATA%\StanGameVolume\logos\services`. With **Look up pictures online** off, the plugin uses its own simple drawings.
- **Episode pictures**: when a service gives no picture of its own (Paramount+, Netflix), the episode's still is looked up on TVmaze, a free public TV database (only the series name is sent), with the series poster as fallback. Turn it off under **Streaming** (Look up pictures online). **Original episode titles** (on by default) shows the episode's name as the series has it on TVmaze instead of the service's translation (Disney+ and Netflix use your account's language).
- **Football matches**: when the title names a match (*Chelsea v Liverpool*, *Ajax - PSV*), the picture shows both clubs' badges side by side, and with the Picture style large on either side of the screen. With the Player and Picture styles a small scoreboard shows the clubs one above the other, each behind its goals (**1** Chelsea / **0** Liverpool), and before kick-off the start time, from ESPN's public scoreboard (nothing is sent but the request for today's matches). The score is shown a minute late, so a goal is not on the dial before it is on your screen; turn it off with **Score** under Streaming → Football. No score? **Check score** (under Football) tests each step, from what the service reports to the connection with ESPN, shows where it stops, and **Copy report** gives it as text to send to whoever helps you. **Score in app colour** shows the goals in the service's colour (else white), and **Team colours** each club's name in its official colour (made lighter when it is too dark to read on black). Clubs of the big European leagues and cups (and a few more) and all national teams come from ESPN's public team lists, refreshed weekly, so short and long names, local spellings and Dutch country names all work (*FC Barcelona*, *Celta de Vigo*, *Spanje*); national teams show their federation's badge, else their flag. Other clubs are looked up on TheSportsDB, a free public sports database (only the club's name is sent). Badges are kept in `%APPDATA%\StanGameVolume\teams`. Off with **Look up pictures online**.
- **F1 TV, MotoGP and WEC**: the race on top (for example *Spanish GP*, *24 Hours of Le Mans*) and the session below (*Practice 1*, *Qualifying*, *Sprint*, *Race*, …), with the flag of the weekend's country as the picture (from flagcdn.com, only the country code is sent). Official names such as *Gran Premio Red Bull de España* become *Spanish GP*. Under **Streaming → Racing**: **Country flag** (the flag as the picture), **F2 and F3 colours** (F2 and F3 on F1 TV in their own colour and logo instead of F1 TV red) and **Muted streams** (a race that starts muted is still shown, read from its tab, and Mute on the dial puts the sound on).
- **Several videos open**: the dial is for the one you started or clicked last. It stays with that one while it is paused, also when another video plays on, until you start or click another one or close it. Play/pause, jumps, Fullscreen and Video Snap all go to that one (with the Chrome extension, which tells the plugin what each tab plays, on this PC only). The volume is that of the whole browser.
- **Chrome extension**: Netflix tells Windows only "Netflix", and other services often little more than the page title. The Stream Deck Now Playing extension reads what is playing from the page of every service above and passes it on, so the dial (and the Windows media flyout) shows it; a service that already reports a proper title is left alone. It also makes **Next track** and **Previous track** work on these sites, which ignore the media keys themselves: next presses the site's own **Skip intro / recap / credits** button when it shows, and otherwise **Next episode**; previous starts the episode over. On TikTok it shows the video that plays (its caption on top, the maker's @name below) instead of the collection or feed, and next and previous go to the next and previous video. It ships inside the plugin (`VolumeLauncher/sdPlugin/chrome-extension`), and the plugin keeps a copy in `%LOCALAPPDATA%\Stream Deck Now Playing`, refreshed after every update. Chrome only loads such an extension by hand: in the dial's settings under **Chrome extension**, click **Open extension folder** (or **Copy folder path**), then in `chrome://extensions` turn on **Developer mode**, click **Load unpacked** and choose that folder. After an update, click **Reload** on the extension. The settings warn when Chrome reports only a service's name and the Chrome profile that plays it does not have the extension. Every site with special handling, what works and what to test, is in [docs/streaming-services.md](../../docs/streaming-services.md).
- **When the app plays nothing**: **Player** shows the app in the same style, with the volume; **Picture** keeps a picture: the app's colours across the screen with its logo at the top right (the default when the Playing style is Picture); **Classic** is the original look with icon, title and volume bar (where the logo as background and the bar color can also be chosen). You can set the volume before the app makes a sound; it applies as soon as it does.
- **App closed**: the dial shows "Open" with the app's name, and a click starts it.
- **Title**: the app name or your own text.
- **Apps** (browsers): your streaming apps next to each other while nothing plays, also after ten minutes of pause and while the browser is closed. **Turn** to go through them, **click** or **tap** to open one: its tab when it has one open, otherwise its page. **Press and turn** is the volume. A country set under **VPN first** in Continue Watching is connected first. The tile **Series** shows your series as [Continue Watching](#continue-watching-dial-and-key) does; click goes on where you left off, **hold** goes back to the apps. In the settings, under **Apps**, you see your tiles as small blocks: drag them into your order, and use **Add an app or website** to search over fifty services (Discovery+, Peacock, Hulu, Crunchyroll, NPO Start, NLZIET, Plex and more), pick a site that is open in your browser, or type any web address. The gesture **Show apps** shows them while something plays, and **Show series** goes straight to your series; hold goes back to where you were.

## System Volume (dial)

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

## System Key (key)

The System Volume dial as a key: the device in use with the volume and a volume bar, or what plays. The same extras (except the microphone level, which needs a dial) and gestures: click, double-click, triple-click and hold.

**Key** under **Look** (System Key, Output Device and Microphone): **Icon** (only the icon, large; the default for a new System Key), **Icon + name**, or **Full** (name, icon and the volume with a bar, the other name, or the microphone level). **Name**: the device's name (Focusrite, AirPods, …) or its type (Speakers, Headphones).

## Output Device (key)

Switches the Windows output device.

- **Next device** (default): each press goes to the next device, of the ones you tick; the key shows the device in use, with a speaker or headphones icon.
- **One device**: choose it under **Switches to**. The key is bright while that device is in use and dim with a stroke while not; pressed again, it goes back to the device you used before.
- **Gestures**: click switches; hold opens the Windows sound settings. Also: mute and mute microphone.

## Microphone (key)

Mutes the Windows microphone (the default recording device, and the communications microphone when that is another one, so Discord, Teams and games all stop hearing you). Bright while on, dim with a stroke while muted, with the microphone level below it in the Full style. Hold opens the sound settings.

## Game Key (key)

A key with the logo, name and playtime of a game.

- Without a chosen game the key **follows the game that is open**. Choose one game under **Game** and the key belongs to that game and can also **start** it (through Steam, Epic, Lunar Client or its .exe).
- **Click**: start, minimize or show again. **Hold for 1 second**: close the game.
- **Look**: show the name while playing, show the playtime while playing, and for a chosen game show its name while it is closed.
- **Window**: on which monitor the game opens (a monitor by name, the main display, or where the mouse is) and where on it: full screen (maximized; a borderless game covers the whole monitor), the left, right, top or bottom half, or a quarter. **When**: only when it starts (Opening), or also every time the key brings it back. Default: Don't change, so the game opens where it was last time.
- **Logo**: pick your own image (PNG, JPG or SVG) or an icon from the Stream Deck **Library**. On a key that follows the open game, the logo applies to the game that is open right now. The plugin keeps a copy in `%APPDATA%\StanGameVolume\logos`, so the logo stays when you move the file. The logo applies to every key and dial of that game.

## App Key (key)

A key with the icon and name of one app.

- **While playing**: when the app plays something, the key shows it like the App Volume dial: the picture across the key (video thumbnail, episode still, album cover or the race weekend's flag), the title with the series, channel or artist below it in grey, and a timeline. The timeline can take the service's color and a small black-and-white logo shows the service (Netflix, YouTube, Spotify, …), each switchable. A small sign top right shows paused or muted. Turn it off with **Show what's playing**.
- **Gestures**: click, double-click and hold each do what you choose: minimize / open, play / pause, next, previous, mute, mute microphone, close or nothing. Defaults: click minimizes or opens, double-click plays or pauses, hold closes. A closed app opens with any gesture. Set double-click to Nothing to make a click act at once.
- **Close**: if the app keeps running in the system tray, like Discord, it is shut down completely after 3 seconds, unless a window is still open (for example a save prompt).
- **Look**: with or without the name.
- **Window**: on which monitor the app opens (a monitor by name, the main display, or where the mouse is) and where on it: full screen (maximized), the left, right, top or bottom half, or a quarter. **When**: only when it starts (Opening), or also every time the key brings it back from minimized. Default: Don't change, so the app opens where it was last time.

## Continue Watching (dial and key)

The series, films and videos you were watching in the browser, newest first, with the episode, its picture, the time left and a progress bar.

- **Look** (dial): all series as a row of posters, with a frame that goes along it, or one large. **Size** Panel or Full and a **Color ring** in the color of the service (or off), like the other dials.
- **Turn** (dial): choose a series. After 20 seconds it goes back to the one you watched last.
- **Click**: go on where you left off. A tab that still has it open comes to the front; otherwise its page opens in the browser you watched it in.
- **Hold**: open the service. Click and Hold can also open it on IMDb, remove it from the list, or do nothing.
- **While watching** (dial): shows what plays and controls it, like an App Volume dial. Turn for the volume, press and turn to seek, click for play/pause, double-click for the next episode. **Tap the screen** or **hold** goes to your series; choose one and click, or hold again to go back (it also does after 20 seconds). Opening another series pauses the one that plays. After ten minutes of pause, or when the tab closes, your series come back. All of it can be changed or turned off.
- **Service**: all services, or only one, such as a Netflix key next to a Disney+ key. YouTube is left out of "All services" unless you tick it.
- **VPN first**: a country per service, for services that only work there (Paramount+: United States). [VPN Control](vpn-control.md) connects Chrome first, then the service opens in Chrome. When connecting fails it stays closed and the key shows a warning. The VPN stays on until you turn it off or choose another country.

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

## Keys for your series

They use the same list, trackers and **VPN first** as Continue Watching.

- **Series Key**: one series per key. **Automatic** keys fill themselves in reading order, what you watched last first, and stay in place while you look at them; or choose a series for the key. Press: go on, or pause while it plays. Hold: open the service (or IMDb, remove from the list, nothing). A white rim: it plays. A dot: an episode of the last week you did not start yet.
- **Video Control**: back, play / pause, forward (5 to 60 seconds), next episode, fullscreen or watched. It controls the video you used last. With nothing open, play goes on with what you watched last. **Watched** needs a tracker; press again to take it back at Trakt and Simkl (not at TVmaze). Jumping in Netflix and Disney+ needs version 1.13.0 of the Chrome extension *Stream Deck Now Playing*. **One block** (off until you turn it on) gives keys beside each other one border together.
- **Game Picture**: the game you play over 2x2, 3x3 or 4x4 keys, one picture with a rim in its color. Choose per key what it tells: logo, this session, played in total or in the last 2 weeks (or this session and the total on one key), last played, achievements, the next achievement, FPS, ping (or both on one key; without FPS the ping takes its place), GPU and CPU temperature. There is a separate choice for when no game is open; then it shows the game you played last. Click: go on with it, or show / minimize it. Hold: close it. Play time and achievements come from Steam's files on your PC; for other games the plugin counts the time itself. FPS and temperatures need MSI Afterburner with RivaTuner. For a game without art, such as Minecraft, put your own picture in `%APPDATA%\StanGameVolume\art` (`lunar_minecraft.png`)
- **Game Sort**: each press puts the Game Keys of its page in another order: yours, last played, most played, A – Z. Only keys with **Sort with the others** on join in
- **Series Picture**: the picture of the episode you watch over 2x2, 3x3 or 4x4 keys. Place it on every key of the square; each finds its own part, and settings count for all of them. Darker with a play sign while it is paused. Click: play / pause. Double-click: fullscreen. Hold: open the service. Each can be changed.
- **Series Title**: series, episode, the time left to the second and what time it ends, over keys beside each other (three is best). No letter falls between two keys. On three keys or more the middle one has the scores of the series or film below the bar: what viewers give it at IMDb and Rotten Tomatoes (the audience, not the critics). [JustWatch](https://www.justwatch.com) gets only the name for this, and [Wikidata](https://www.wikidata.org) and Rotten Tomatoes only which series or film it is; a score that is not known stays away. Turn off **Look up pictures online** to leave them out. For a YouTube video beside a **Series Picture** the **Middle key** shows the chapter that plays and which one of how many it is, with the likes and dislikes below the bar. Without chapters that place stays empty. You can also choose the likes and dislikes in large, or nothing. YouTube no longer tells the dislikes: they are an estimate of [Return YouTube Dislike](https://returnyoutubedislike.com), which gets only the number of the video, and only when **Middle key** is not on nothing and **Look up pictures online** is on.
- **Continue Watching Wide**: what you watched last with its picture and the time left, over two keys.
- **Seek** (dial): when it ends, where you are and how long it still takes. Turn: 10 seconds back or forward; press and turn: a minute. Click or tap: play / pause. Double-click: the next chapter of a YouTube video, when it has chapters. Hold: skip the intro, or the next episode or video. Long touch: the start of the episode. Each can be changed. On the Bold look the dial shows for a moment what you did, and a ring around the icon fills while you hold: when it is round, the hold counts. While nothing plays: the episodes that come out soon (needs Trakt); click for a notification, hold to open it on Trakt. **Skip intro** presses the button the service shows. When it shows none, or one the extension does not know, it goes to the next episode.
- **Upcoming Key**: the next episode of each series you follow on Trakt, for a month ahead. Press: a Windows notification when it comes out, also later when the PC was off. Hold: open it on Trakt.
- **Trakt Key**: opens Trakt in the browser window you used last, or goes to its tab.
- **Now Open Key**: a game, a series or video you watch (also on YouTube, and while it is paused), or AI you worked in during the last four hours (Claude, ChatGPT or Codex, as an app or in the browser, and Gemini in the browser). Large is what is in front, small is what a press goes to.

**Style** of these keys: **Border** (the look above), **Icon** (only what is on it, without a background or border), or **Color** (your own background).
