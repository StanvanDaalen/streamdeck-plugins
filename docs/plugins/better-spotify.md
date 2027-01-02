<!-- top: made by catalog.ps1 from catalog.json -->

# Better Spotify

Spotify on dials and keys: your own action for every click, lyrics, the queue and playlists.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You listen to Spotify on your PC and want more than play and pause: see what plays, add a song to your Liked Songs, start a playlist or read the lyrics, without opening Spotify. |
| **You do not need it when** | You listen to another music app. Only the volume of Spotify also works with App Volume of Volume & Launcher. |
| **You need** | Spotify. Playlists, likes and the queue need Premium and a login |
| **Works on** | Keys and dials |
| **Your first step** | Put Player on a dial, or Now Playing on a key, and play a song. That works without logging in. Turn on Spotify account in the settings only when you want playlists, likes and the queue. |

**What it does**

- Cover, title and progress on the dial
- Choose what click, double-click, hold, turn and tap do
- Lyrics that move along with the song
- The queue and your playlists on a dial
- Album covers over 4, 9 or 16 keys

**Do you also use one of these?** Better Spotify works without them, but together it can do more:

- [Sonos Control](sonos-control.md): the Spotify dial sets the volume of your speakers while Spotify plays on them
- [Pages](pages.md): a music key can open a page of your profile

**What it adds to your other plugins**

- [Setup](setup.md): Be Right Back pauses your music too
- [Sonos Control](sonos-control.md): the song that plays on your PC goes along to your speakers, and back

**Goes well with**

- [Hold Dial Stack](hold-dial-stack.md): the player, the lyrics and the queue together on one dial

## Everything it can do

<!-- /top -->

Spotify on a Stream Deck + dial, with the same screen as the official Spotify plugin: cover, title, artist, time, progress, shuffle, play and repeat. The difference: you choose what the dial does.

- **Dial and screen gestures**: click 1x, 2x and 3x, hold, click + hold (click, then press again and keep it down), tap, double tap and long touch. Per gesture choose play/pause, next or previous track, volume, mute, shuffle, repeat (off / playlist / song, like the button in Spotify), add to Liked Songs or a playlist, seek, play a playlist, show your playlists, the songs of a playlist, the queue, your devices or the lyrics on the dial, a sleep timer, or show the Spotify window. Default: click = play/pause, double-click = next track, triple-click = previous track, hold = show or hide Spotify, tap = repeat, long touch = add to Liked Songs. Long touch can also be left = previous, right = next.
- **Playlists** (all dials): Liked Songs plus the playlists you add, by link or, with the account on, from your own Spotify playlists. You choose them in their own window: the **Playlists…** button behind any gesture set to Show playlists or Play playlist. Each gesture set to **Play playlist** has its own choice from that list. **Show playlists** puts the list on the dial as a wheel with covers (previous small above, chosen one larger in the middle, next small below): turn to choose, click or tap to play. The gesture that opened the list (for example a double tap) closes it again without playing, as do hold and long touch.
- **Spotify account** (Off by default, all dials, at the bottom of the settings): off, everything works through Windows' media controls without a login. On, you log in with your own free Spotify developer app (needs Premium; the settings explain the 2 minutes of setup). Then the dial marks songs in your Liked Songs (any release of it counts; under Look → **Liked mark**: a green ring (on the edge of the cover, or in Picture around the whole picture; in Picture the color ring takes its place, then the check on the cover shows), a check or dot (on the cover, or in Picture after the title), a check before the artist, the artist in green, or the small white logo turning green), liking works without Spotify coming to the front, the dial can move Spotify's own volume slider, your own playlists can be picked, and a playlist starts playing right away.
- **Add to Liked Songs** without the account uses Spotify's own shortcut (Alt+Shift+B): Spotify comes to the front for a moment and the focus goes back to where it was. Doing it again removes the song from Liked Songs.
- **Turn**: Spotify volume or previous/next. **Volume via** chooses the Windows mixer or, with the Spotify login, Spotify's own volume slider (then the mixer can stay at 100%). While Spotify plays on Sonos, **On Sonos** changes the volume of the speakers with a step of its own (needs the Sonos Control plugin); **Spotify's slider** moves the bar in the Spotify app instead, which only goes per 10% and needs the Spotify window open. **Press and turn** seeks 5, 10, 15, 30 or 60 seconds per step (**Seek step**), or does the other one.
- **Look editor** (*Edit look* under Look): a window with every look option and previews of the dial (playing, a liked song, turning the volume, Spotify closed) on your own touch strip background (Panel) or on black (Full); Apply puts them on the dial, Cancel leaves it as it is. **Style**: Picture (the default: the cover across the whole screen) or Player (like the official dial). **Size**: Panel (inside the rounded panel of a touch-strip background) or Full (the whole screen). **Spotify green** on the play button, the timeline and/or the small Spotify logo, which can also be white (each can be ticked), makes the dial recognizable next to other media dials. In Picture the green liked ring runs just around the picture (around the rounded panel with Size Panel), clear of the timeline and volume bar, and stays visible while you turn the volume.
- **Controls** are grouped as **Turning**, **Pressing the dial** and **Touch screen**.
- **Lyrics** (dial or key, or **Show / hide lyrics** on the player dial): the words turn from grey to white as they are sung (with the exact moment of every word for many songs, else at the pace of the line), and lines glide up in time with the music, on a background in the color of the cover. Three dots count down during a break. Settings: text size, side, background (color, blurred cover or none), words and movement. On the Lyrics dial, turn to scroll (or for volume or previous/next) and click to go to that line. Lyrics dials next to each other make one wide display. The words come from [lrclib.net](https://lrclib.net), a free database that gets the title, artist and length of the song; it is only asked while lyrics show, and it does not have every song.
- **Queue** (dial or key): what comes next. Dial: turn to scroll, press to play from there. Key: the next song (or the second to fifth) with its cover; press to play it.
- **Keys**: **Now Playing** (cover, title, timeline; own action for click, double-click, triple-click and hold), **Playback** (play/pause, next, previous, seek), **Add to Liked Songs**, **Add to Playlist** (both green when the song is in there; press again to remove it), **Play Playlist** (also an album, artist or podcast), **Saved Search**, **Shuffle**, **Repeat**, **Volume** (hold to keep going), **Sleep Timer** (counts down; hold stops it), **Play on Device** and **Show / Hide Spotify**. Play Playlist, Saved Search and Play on Device are also dials with a list. The queue, Add to Playlist, Saved Search and devices need the Spotify account.
- **Album Cover** (key): put 2×2 (fits a Stream Deck +), 3×3 or 4×4 of these keys together and choose that **Size**; every key shows its own piece of the cover, anywhere on the page. A new song flows over the old one and a paused song is darker. What you set on one key counts for the whole square.
- **About song** on the Album Cover: choose for each key what it tells (title, artist, year, how long ago, genre, album, where the artist is from), at which height and along which side. It comes from iTunes, Wikidata and MusicBrainz, which only get the title and the artist. Off by default.
- **Title and Artist** (key): keys next to each other form one wide display with the song, the artist and the timeline.
- **Style** (every key): **Border**, a green border around the key; **Icon**, only the icon or the picture; or **Color**, a background in your own color, with the icon in black or white, whichever reads best. What is on is green with Border and Icon, and has a ring with Color. **Movement** lets a key move for a moment when you press it. New keys start with Border and Movement; keys from before version 2.2 stay as they were.
- **Play on Device** as a key brings the music back to this PC, or to the device you choose; a double-click can go to another device. The dial lists the devices Spotify names and those it finds on your home network, such as TVs, consoles and speakers. Some take the music only after you open Spotify on them; the dial then says so. **Google TV** (also Android TV): click **Connect** in the settings and type the code the TV shows, once. From then on, choosing the TV turns it on, opens Spotify on it and moves the music there. The key for it is kept in Windows Credential Manager; **Disconnect** removes it.
- **Volume** (dial): turn for Spotify's volume, press to mute. **Press and turn** goes through the next songs and plays the one you let go on (needs the Spotify account), or seeks, or goes to the previous / next song. **Above it** shows the next song, the song that plays, or nothing: then only the speaker and the volume.
- **Playlists** (dial): Liked Songs and all your playlists. Turn to choose, press to play; it starts at the one that plays. Without the account it has the playlists you added yourself.
- **Lyrics** (dial) → **Lines**: *Three* (the line now large, the one before and after small) or *As in Spotify* (as many lines as fit). New dials start with Three and **Turn: Automatic**, which scrolls, and with Lyrics dials next to each other the last one goes through the song. How the lyrics look is set once for all Lyrics dials next to each other.
- If Spotify is closed, every action starts Spotify, on the screen you chose under **Window** of one of them.
- **Window**: on which monitor Spotify opens (a monitor by name, the main display, or where the mouse is) and where on it: full screen (maximized), the left, right, top or bottom half, or a quarter. **When**: only when it starts (Opening), or also every time Show / hide Spotify brings it back. Default: Don't change, so Spotify opens where it was last time.
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

Works with the Spotify app for Windows, without a sign-in in the plugin: everything goes through Windows' media controls, unless you turn on the Spotify account. If Elgato's official Spotify plugin is also installed, the dial uses its icons, so it looks exactly the same.
