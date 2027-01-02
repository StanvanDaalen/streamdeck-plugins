<!-- top: made by catalog.ps1 from catalog.json -->

# Scarlett Switch

Switch a Focusrite Scarlett between speakers and headphones.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | Your speakers and your headphones are both on a Focusrite Scarlett, and you are tired of changing the output in Focusrite Control 2. |
| **You do not need it when** | You have no Focusrite Scarlett of the 4th generation. To switch between devices of Windows, use Output Device of Volume & Launcher. |
| **You need** | Focusrite Scarlett (4th generation) and Windows 11 25H2, with two free programs |
| **Works on** | Keys and dials |
| **Your first step** | Install it with the app, which also gets the two programs it needs. Then put Scarlett Switch on a key, press it, and choose the MIDI port FC2 MIDI Control in Focusrite Control 2. |

**What it does**

- One key or dial switches, and shows what is on
- Separate keys for speakers and headphones
- Your own names and pictures for both
- Starts Focusrite Control 2 hidden when it is needed

**What it adds to your other plugins**

- [Setup](setup.md): a setup chooses your speakers or headphones too

**Goes well with**

- [Volume & Launcher](volume-and-launcher.md): the volume of each game and app, which the Scarlett does not know

## Everything it can do

<!-- /top -->

Switches a Focusrite Scarlett between speakers and headphones, from a key or a Stream Deck + dial. Requires a Focusrite Scarlett of the 4th generation, Focusrite Control 2, Microsoft's Windows MIDI Services Tools and Windows 11 25H2 or newer. The plugin sends the switch command to Focusrite Control 2 through a MIDI port that it makes with those tools.

**[Stream-Deck-Plugins.exe](https://github.com/StanvanDaalen/streamdeck-plugins/releases/latest/download/Stream-Deck-Plugins.exe)** installs it together with the two programs it needs. Then connect the Scarlett, place a Scarlett Switch key or dial and press it, and in Focusrite Control 2 turn on MIDI control and choose the port **FC2 MIDI Control**.

- **Scarlett Switch** (key or dial): switches between speakers and headphones and shows which one is on. Click, double-click, hold, tap, double tap and long touch each do what you choose: switch, speakers, headphones, mute or nothing. Default: click and tap switch, long touch mutes. On a dial, turning sets the Windows volume.
- **Speakers** and **Headphones** (keys): set the Scarlett straight to that device and light up while it is on.
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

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
