<!-- top: made by catalog.ps1 from catalog.json -->

# Sonos Control

Put Sonos rooms together with one key, start music, and set the volume of each room on a dial.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You have Sonos speakers in the room or the house and want to put rooms together, start music and set the volume of each room, without the Sonos app on your phone. |
| **You do not need it when** | You have speakers of another brand. |
| **You need** | Sonos speakers on your network |
| **Works on** | Keys and dials |
| **Your first step** | Put Sonos Setup on a key and tick the rooms that go together. It finds the speakers by itself. |

**What it does**

- One key puts rooms together and starts music
- A dial for the volume of each room
- Balance: speakers close to you play softer
- Works over your own network, without a login

**Do you also use one of these?** Sonos Control works without them, but together it can do more:

- [Better Spotify](better-spotify.md): the song that plays on your PC goes along to your speakers, and back

**What it adds to your other plugins**

- [Better Spotify](better-spotify.md): the Spotify dial sets the volume of your speakers while Spotify plays on them

## Everything it can do

<!-- /top -->

Sonos speakers, straight over your home network: no login and no cloud. It finds the speakers by itself, also with a VPN on; when it does not, type the IP address of one of them under **Speakers**.

- **Sonos Speakers** (key): turns the dials into your speakers, on the page you are on; press again for your own dials. Hold it to bring the music back to this PC, at the same place in the song (needs Better Spotify, connected to Spotify); **Back to this PC** is also the last choice of the Setup dial. It borrows dials of plugins from this list that can lend them.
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
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

A soundbar with its Sub and surrounds, or a stereo pair, is one room and always stays whole. Favorites that only open a page in the Sonos app, such as those of Sonos Radio, cannot be started. Spotify has no share link for Liked Songs.

Settings are stored in `%APPDATA%\StanSonos`. Testing without speakers: `Sonos/tests/deck.py`; `StanSonos.exe --dump` shows what the plugin sees on your network.
