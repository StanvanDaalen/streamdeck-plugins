<!-- top: made by catalog.ps1 from catalog.json -->

# OBS Control

Scenes, sources, going live, recording and saving a clip in OBS Studio.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You stream or record with OBS Studio and want to change scenes, mute your stream microphone, go live and save a clip without leaving your game. |
| **You do not need it when** | You do not use OBS. To only save clips of your games, look at Clipper Control. |
| **You need** | OBS Studio with its WebSocket server on |
| **Works on** | Keys |
| **Your first step** | In OBS, open Tools, WebSocket Server Settings and tick Enable WebSocket server. Then put a Scene Key on your Stream Deck for every scene. |

**What it does**

- Scene keys light up while their scene is on
- Switch your microphone, camera and other sources
- Hold to go live, so it never happens by accident
- Record, and save the last moments as a clip
- Reads the password from OBS, so there is nothing to type

**Also install, if you want this**

- [Setup](setup.md): for Be Right Back: a break scene with your stream microphone and camera off

**Goes well with**

- [Camera Control](camera-control.md): aim your camera while you are live
- [Discord Control](discord-control.md): your voice in the call, apart from your stream microphone
- [Hue Control](hue-control.md): Stream Light gives white light for in front of the camera

Everything else works without other plugins.

## Everything it can do

<!-- /top -->

Keys for **OBS Studio** on this PC. In OBS, open **Tools → WebSocket Server Settings** once and check **Enable WebSocket server**. The plugin reads the password from OBS itself, so there is nothing to fill in.

- **Scene Key**: switches to a scene. The key is filled while that scene is on, also when you switch in OBS itself.
- **Stream mic off once**: for scenes like Starting, Be right back and Ending. When such a scene starts, your microphone in OBS goes off, once: you can switch it on again whenever you want. Back on another scene it goes on again if it was on before. This also works after closing OBS in between. Your mic in Discord and your camera stay as they are.
- **Source Key**: switches a sound or a picture on or off, such as your stream mic, facecam or Discord. Red with a line while it is off. A picture goes on and off in every scene it is in, and a second one can go with it, such as the frame around your camera.
- **Go Live Key**: hold to start or stop your stream, so it never happens by accident. While you are live it shows how long. Choose **Press** if you do not want to hold.
- **Record Key**: starts and stops recording, with the time on the key.
- **Clip Key**: saves the last part with the replay buffer of OBS (Settings, Output, Replay Buffer). OBS keeps the last seconds in memory and a press saves them. While the buffer is off the key is dim and says **Clips off**; a press switches it on. **Hold** switches it on or off, or does nothing. Switching off loses only what you did not save.

Icon, text and color of every key can be changed, and so can its style: **Border** (dark with a colored border), **Icon** (no background or border) or **Color** (your own background). While OBS is closed the keys are grey and do nothing. A hidden OBS that another program brings along, such as the recorder of Clipper, is left alone.
