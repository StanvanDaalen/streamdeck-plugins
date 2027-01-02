<!-- top: made by catalog.ps1 from catalog.json -->

# Hue Control

Philips Hue lights: brightness, on and off, scenes, colors and a Sleep key.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You have Philips Hue lights at your desk or in the room and want to dim them, choose a scene or let them go out slowly when you go to bed, without your phone. |
| **You do not need it when** | You have lights of another brand, or Hue lights without a Hue Bridge (over Bluetooth only). |
| **You need** | A Philips Hue Bridge |
| **Works on** | Keys and dials |
| **Your first step** | Put Hue Dial on a dial or Hue Lights on a key. Press the round button on the bridge and click Connect in the settings within 30 seconds. |

**What it does**

- A dial for brightness, on and off, and scenes
- Keys in the color your lights have now
- Stream Light: white light for in front of the camera
- Sleep: dims slowly to off, even with the PC off
- Never switches a smart plug

**Do you also use one of these?** Hue Control works without them, but together it can do more:

- [Pages](pages.md): a light key can open a page of your profile

**What it adds to your other plugins**

- [Setup](setup.md): a setup changes your lights too

**Goes well with**

- [F1 Party Control](f1-party-control.md): the flags of the race on your lights

## Everything it can do

<!-- /top -->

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
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

Settings are stored in `%APPDATA%\StanHue`.
