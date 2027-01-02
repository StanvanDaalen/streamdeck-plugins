<!-- top: made by catalog.ps1 from catalog.json -->

# Camera Control

Aim an Insta360 Link, go to the setups you saved, and switch AI tracking on and off.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You call or stream with an Insta360 Link and want to aim it, zoom or go to a fixed shot without opening Link Controller. |
| **You do not need it when** | You have another webcam. The Link 2C does not work either: it has no motor. |
| **You need** | Insta360 Link, Link 2 or Link 2 Pro |
| **Works on** | Keys and dials |
| **Your first step** | Put Camera Dial on a dial to aim, or a Camera Setup Key on a key for a setup that you saved in Link Controller. |

**What it does**

- A dial to aim and zoom, with a map of where it looks
- Keys for the setups you saved in Link Controller
- Switch AI tracking on and off
- Look away: the camera turns aside and comes back

**Do you also use one of these?** Camera Control works without them, but together it can do more:

- [Pages](pages.md): a camera key can open a page of your profile

**What it adds to your other plugins**

- [Setup](setup.md): Be Right Back turns your camera away too

**Goes well with**

- [OBS Control](obs-control.md): scenes and going live, if you stream
- [Hue Control](hue-control.md): Stream Light gives white light for in front of the camera

## Everything it can do

<!-- /top -->

For an **Insta360 Link**, **Link 2** or **Link 2 Pro** on USB. (The Link 2C models have no motor and do not work.) The plugin talks to the camera itself, beside the app that shows the picture; Insta360 Link Controller does not have to run.

- **Camera Dial**: turn to aim the camera, click to switch between left / right and up / down, press and turn to zoom. The map shows where the camera looks. Two dials instead of one? Set **Turn** to **Left / right** on one and **Up / down** on the other. **Text** set to **Simple** shows one large number.
- **Camera Setups Dial**: turn through the setups you saved in Insta360 Link Controller. The camera goes when you stop turning, or only when you press (**Go there**). **Order** is the order you turn through them.
- **Camera Setup Key**: goes to one setup, or to the next one. It lights up while the camera is there. Shows an icon that fits the name, one you choose, or the photo from Link Controller. With **Press again** set to **Look away**, pressing the setup you are in makes the camera look down: the icon turns red with a line through it. Press once more to go back to that setup. With **Tracking off** it only stops following you and keeps looking the same way; press once more and it follows you again. **Name** hides the name. **Hold** set to **Look away**, here and on the AI Tracking Key, makes the camera look down and back when you hold the key. Setup keys with a border that are beside each other can have **One border with the keys beside it**; **What is on** set to **Switch** then shows a slot over all of them, with a knob on the setup the camera is at. Aim it somewhere else and the slot is empty.
- **AI Tracking Key**: AI tracking on and off. The camera keeps looking the same way when you switch it off. With **Press again** set to **Look away** a second press makes the camera look down, and a third follows you again; if a setup with tracking of its own is chosen, the key of that setup then lights up instead. **Off, then away** goes round three steps: it follows you (filled), stands still (dimmed), looks away (red with a line). It goes on from what the camera really does, also when you changed that elsewhere. Turning a dial also switches it off, because it would turn the camera back.
- **Camera Move Key**: turns the camera up, down, left or right, zooms in or out, looks straight ahead without zoom, or zooms back to 1×. Hold an arrow or zoom to keep moving. The arrows and zoom switch AI tracking off, because it would turn the camera back. **Fine steps** makes the arrows and the Camera Dials go in steps of 1° until you press it again.
- **Camera Spot Key**: hold to save where the camera looks now, press to go there. Dimmed means nothing is saved yet; filled means the camera is there. Keys with the same spot number share one place.
- **Look Away Key**: makes the camera look straight down, as in its own privacy mode, and back to where it was with the next press. The camera itself stays on, and other apps still get its picture.
- **Style** of each key: **Classic**, a silver **Border**, only the **Icon**, or a background **Color** of your own.
- On the dials, a tap or click switches AI tracking and holding looks away. Every gesture can be changed, also to one of your setups.
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

A setup brings back direction, zoom and mode (AI tracking, DeskView). Things Link Controller adds to the picture itself, such as a background, blur or filter, do not change.

With its lens straight down the camera goes to sleep by itself and ignores the plugin; lift the lens by hand to wake it.
