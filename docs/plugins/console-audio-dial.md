<!-- top: made by catalog.ps1 from catalog.json -->

# Console Audio Dial

Volume of a PlayStation, Xbox or Switch that you hear through a capture card.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You play on a PlayStation, Xbox or Switch, hear it on your PC through a capture card, and want to make the game softer or louder than Discord. |
| **You do not need it when** | Your console only goes to your TV or monitor and not through your PC. For games on your PC, use Volume & Launcher. |
| **You need** | A capture card. OBS is optional |
| **Works on** | Dials |
| **Your first step** | Put Console Volume on a dial, choose your console, and choose whether you hear it through OBS or through Windows. |

**What it does**

- For PlayStation, Xbox, Switch or another console
- Shows whether the console is on
- Press and turn for the volume of Discord
- With OBS, or with Windows alone
- Changes what you hear, not your stream

**Goes well with**

- [Monitor](monitor.md): one key switches your monitor between your PC and the console
- [Discord Control](discord-control.md): the volume of each friend by themselves
- [OBS Control](obs-control.md): if you stream the console with OBS

## Everything it can do

<!-- /top -->

Was called PlayStation 5 for OBS. For anyone who hears a console (PlayStation 5, Xbox, Nintendo Switch or another one) through a capture card with pass-through, in OBS or with Windows alone.

- **Console Volume** (dial): turn to set how loud you hear the console. Press and turn to set Discord's volume instead; the dial shows Discord's level meanwhile. Under **Press and turn** you set the Discord step, or choose 1% console steps instead. Click, double-click, hold, tap, double tap and long touch each do what you choose: mute (or start OBS when it is closed), mute Discord, back to your **Default volume**, or nothing. Default: click and tap mute, hold and long touch go back to the default volume.
- **Console**: PlayStation 5, Xbox, Nintendo Switch or Other. It gives the dial its name and color: PlayStation blue, Xbox green, Switch red, white for another console.
- **Style Player** looks like the Spotify dial: the name with **On** or **Off** below it, a speaker icon bottom left (crossed out when muted), the percentage bottom right and a bar in the console's color. With a PlayStation a small PlayStation logo sits in the corner of the tile. **Style Picture**: the console's color and its icon, large and faint, across the whole screen, with the same rows over it. While the console is off, everything turns grey.
- **Color ring**: a thin line on the edge of the dial in the console's color (faint while it is off), as on your other dials; off, or a color of your own.
- In the settings you turn the colored bar (otherwise white) and the small logo on or off separately, and choose your own icon from a file or the Stream Deck icon **Library**.
- The plugin reads on or off from the capture card's audio. With obs-websocket enabled (Tools > WebSocket Server Settings) it also looks at the picture and recognizes the card's "NO SIGNAL" screen. The plugin reads the password itself from the OBS settings on this PC.
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

- **Hear it through** (under **Sound**): **OBS** (the default) or **Windows**, for when you hear the console without OBS. With Windows you choose your capture card from the list, and OBS is not needed at all. Windows has to play the card: under **Recording devices**, double-click the card and turn on **Listen to this device** on the Listen tab (or use the card's own app). The dial sets and mutes the input level of the card, so a recording of the card also gets softer. On or off comes from the sound alone, so a console that is silent for 20 seconds shows as off.

With OBS, the volume is OBS in the Windows volume mixer: it only changes what you hear, not your stream or recording. The sources are called "PS5 beeld" and "PS5 geluid" by default; choose other names in the dial's settings. The audio source is also found when it is not in the active OBS scene collection.
