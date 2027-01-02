<!-- top: made by catalog.ps1 from catalog.json -->

# Monitor

Switch a monitor between PC and console, and set brightness, HDR and Night light.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | Your PC and a console or laptop share one monitor and you are tired of its buttons. Also to make your screens darker in the evening, or switch HDR on for a game. |
| **You do not need it when** | Each of your devices has its own screen and you never change the brightness. |
| **You need** | A monitor with DDC/CI, for switching and brightness |
| **Works on** | Keys and dials |
| **Your first step** | Put PC / Console on two keys next to each other, and choose your monitor and its inputs on one of them. Or put Screen Dial on a dial for the brightness. |

**What it does**

- Switch the input of a monitor with one key
- Two keys for PC and console that show what is on
- Brightness of one or all screens on a dial
- Keys for HDR and Night light of Windows

**What it adds to your other plugins**

- [Setup](setup.md): a setup puts your monitor on the right input too

**Goes well with**

- [Console Audio Dial](console-audio-dial.md): the volume of that console, if you hear it through your PC

## Everything it can do

<!-- /top -->

- **Monitor Input**: switch between the inputs of a monitor with a key. The monitor must support DDC/CI. Click, double-click and hold each do what you choose: next input, previous input, straight to this PC, straight to a second device, or nothing. Default: click = next, double-click = previous.
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

- **PC / Console**: two keys next to each other. The left one puts the monitor on this PC, the right one on your console or other second device; what is on is filled. A key finds out itself which side it is, or choose it. Set up the monitor and its inputs on one of the two: the other uses the same. Keeping the PC awake and the other options of Monitor Input work here too.
- **HDR**: HDR of Windows on or off, for all displays that have it or for one. Dim while off.
- **Night Light**: Night light of Windows on or off. Windows has no official switch for it, so a Windows update can stop this key from working.
- **Screen Dial**: turn for the brightness of all displays or of one. Together they keep the difference between them. Press and turn, or tap, to choose the display. Click: HDR. Double-click: your fixed brightness. Hold: the evening setting, dim and with Night light; hold again and everything goes back. Every gesture can be changed. **Lock to this display** keeps a dial on one display, and under **All displays** you choose which ones take part and give them a name. The monitors must support DDC/CI.

These keys and the dial each have their own **Style**: **Border**, **Icon** (nothing behind it) or **Color** (a background of your own). The two PC / Console keys can also have one border around both. Then **What is on** can be **Filled** (the whole key is lit) or **Switch**: a slot over both keys, with a knob that slides to what is on.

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
