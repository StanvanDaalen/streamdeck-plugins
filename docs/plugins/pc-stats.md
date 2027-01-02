<!-- top: made by catalog.ps1 from catalog.json -->

# PC Stats

Temperature, load, FPS, memory, network, ping and disk, with a graph, and the heaviest programs.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You want to see while you play how warm your PC gets, how many FPS you have and whether your connection is the problem, without a picture over your game. |
| **You do not need it when** | You only want to look once in a while: Task Manager is enough. The numbers of the graphics card need an NVIDIA card. |
| **You need** | Core Temp or MSI Afterburner for the CPU temperature, RivaTuner for FPS |
| **Works on** | Keys and dials |
| **Your first step** | Put PC Stats Key on your Stream Deck. Load, memory, network and ping work right away; the settings show what you need for the CPU temperature and FPS. |

**What it does**

- CPU, graphics card, memory, FPS, network, ping and disk
- As a graph, a gauge, a list or one large number
- Turns orange and red when it gets too hot
- A dial with the heaviest programs, to close them

**Goes well with**

- [Volume & Launcher](volume-and-launcher.md): start your game and set its volume from the same page

## Everything it can do

<!-- /top -->

How your PC is doing, on keys and Stream Deck + dials.

- **Stats**: temperature, load and speed of the CPU; temperature, load, speed, power, fan and video memory of the graphics card; FPS, memory, download, upload, ping (to 1.1.1.1) and disk activity. **Shows** under **General** is the one on screen now; tick under **Switch between** the ones you also want to go to. With **List** and **Overview** you choose the four stats themselves.
- **PC Stats Key**: **Graph** (the number with the last minute below it), **Small** (a small line in the corner), **Gauge**, or **List** with the first four stats.
- **PC Stats Dial**: **Graph**, or **Overview** with the first four stats as gauges. Turning goes to the next stat.
- **Look** of a key: **Border**, **Plain** (only the number and graph) or **Color** (your own background, which turns red when a value is too high). **Show** both, only the number or only the graph.
- **PC Stats Wide Key**: put two directly beside each other and they become one wide key, with the number on the left and the last minute over both. Settings of one half also go to the other.
- **PC Stats History Dial**: load and temperature of the CPU or graphics card, or download and upload, over the last 1, 5 or 30 minutes. Turn to change the time.
- **Heaviest Programs Dial**: the programs that use the most memory or CPU. Turn to choose, click to go to that program, hold to close it. It asks first: press the dial or tap **Close** to go on; turning, tapping **Keep** or waiting leaves the program open. Closing is the same as the X of its windows, so a program can still ask to save. What stays behind without a window is ended after five seconds. Windows itself, services and Stream Deck are not in the list.
- **Click**: more numbers for six seconds, such as the apps that use the most CPU or memory. **Double-click** (key): next stat. **Hold**: Task Manager. Each can be changed.
- **Temperature colors**: green, orange and red, with your own limits for CPU and GPU.
- **CPU temperature** needs [Core Temp](https://www.alcpu.com/CoreTemp/) or MSI Afterburner running, because Windows does not share it. **FPS** needs RivaTuner Statistics Server, which comes with MSI Afterburner. MSI Afterburner alone is enough for both: take **4.6.6 Final** or a newer Final version (not the beta), and leave RivaTuner ticked while installing. **Sources** in the settings shows what you have, which version to take, and opens the download page or starts the program.
- Graphics card stats need an NVIDIA card.
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

Nothing is measured while no key or dial of the plugin is in sight, unless you use a History Dial: that keeps measuring, so its graph is complete when you come back. That stops when you have not used one for two weeks.
