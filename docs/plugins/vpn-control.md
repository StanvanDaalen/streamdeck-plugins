<!-- top: made by catalog.ps1 from catalog.json -->

# VPN Control

NordVPN for Chrome only: on, off and the country. Games and other apps keep their normal connection.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You want to watch something in Chrome that is only in another country, while your game and your calls keep their fast normal connection. |
| **You do not need it when** | You want your whole PC behind the VPN: use the NordVPN app for that. It only works with a NordVPN subscription. |
| **You need** | NordVPN and Chrome. Installs its own Chrome extension |
| **Works on** | Keys and dials |
| **Your first step** | Install it with the app, which also shows the steps for its Chrome extension. Then put VPN Key on your Stream Deck and press it to log in, once. |

**What it does**

- Choose the country on a dial or key, with its flag
- Games and other apps keep their normal connection
- Pause it for a while; it comes back by itself
- Leave out a site that does not work with a VPN

**What it adds to your other plugins**

- [Volume & Launcher](volume-and-launcher.md): the VPN goes on by itself before a service or series that needs it

**Goes well with**

- [Video Snap](video-snap.md): the video on one side of your screen

## Everything it can do

<!-- /top -->

NordVPN for Chrome. Only Chrome goes through the VPN: games, other apps and your own network keep their normal connection.

- **VPN Dial**: turn through your own list of countries, all flags in one row from left to right (the one that is on is underlined in green), click to connect or disconnect, hold for VPN off. A tap on the screen of a new dial puts the countries on all dials (when at least one more dial can be used; otherwise it does the same as a click); on a dial from before 1.7 you choose that under **Tap**. In the settings, **Countries → Edit**, you put that list together: add countries (search in all that NordVPN has), remove them and drag them into your order. **Look** has the same choices as the other dials: Style (Player or Picture), Color ring and Size (Panel or Full).
- **VPN Key**: one country, or the last one used. The flag is bright with a green ring while connected. Hold connects to another server in the same country. Under **Look** you choose its style: Basic, Border, Icon (only the flag) or Color (your own background). **Double click** can have a second country, so one key does two: click for the United States, double click for the Netherlands. The key shows the flag of the one that is on. Only then does a click wait a moment for a second one.
- **VPN Pause**: the VPN off for 5, 15 or 30 minutes, or 1 or 2 hours. The key shows how long is left; after that the VPN comes back on by itself. Press again and it is back on at once. A Pause key with another time starts that time instead.
- **VPN Site**: the site in the Chrome window that is in front, without VPN from now on. Press again and it uses the VPN again. A check mark means it goes through the VPN, a line through the globe that it does not. It is the same list as **Sites without VPN** in the menu in Chrome. Reload the page after a change. The key reads the address bar through Windows, only while it is on your Stream Deck, and keeps nothing.
- **Off by itself** (in the settings of a VPN Key or the VPN Dial): when **VPN first** in [Volume & Launcher](volume-and-launcher.md) turned the VPN on, it goes off again as soon as you open a service or series there that does not need it. A VPN you turned on yourself stays on.
- **Choosing on the dials**: set **Connect to** of a VPN Key to **Choose** and the key shows four flags. Press it and every dial gets a country, with the rest as a list on the last dial: five and the list on a Stream Deck + XL, three and the list on a Stream Deck +. Press a dial to connect; your own dials come back by themselves. Press the country that is on to turn the VPN off, or the key again to go back. Dials of plugins that do not lend theirs stay as they are.
- **Menu in Chrome**: click the icon of Stream Deck VPN beside the address bar. It shows the country and the server, turns the VPN on and off, pauses it for 5, 15 or 30 minutes or an hour (it comes back on by itself, also after a restart), takes another server, and has all countries with a search field, with the five you used last at the top. Under **Sites without VPN** you switch the VPN off for the site you are on, or add others. It also works while the Stream Deck app is closed.
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

Setting up, once:

1. **Chrome extension**: open `chrome://extensions`, turn on **Developer mode**, click **Load unpacked** and choose the folder that **Open the folder** in the settings of the key or dial shows.
2. **Log in**: press the key or dial, or **Log in** in the settings. Your Nord Account opens; choose **Get access token**, generate one and copy it. The plugin sees that you copied it and does the rest.

The token is used once, to ask NordVPN for the login of the connection, and is then forgotten and taken off the clipboard. That login stays on your PC, encrypted for your Windows account. The clipboard is only looked at while you log in, at most ten minutes.

The official **NordVPN extension can stay installed**, but install it **after** this one. Chrome lets one extension at a time control the connection, and the one installed last goes first. If NordVPN was there already, it shows *Incompatible extension found* while this VPN is on: remove the NordVPN extension and install it again from the Chrome Web Store. After that both work: this VPN while NordVPN is disconnected, and NordVPN as soon as you connect in it (the dial then says *NordVPN is on*). Clicking **Reload** on Stream Deck VPN puts it last again, so leave that; updates of the extension come in by themselves when Chrome starts.

Chrome's connections go through the plugin on your PC (`127.0.0.1:38623`), which passes them on encrypted to the NordVPN server. A small background program of the plugin does this. It starts with Windows (**Stream Deck VPN** in the list of startup apps) and **keeps the VPN on while Stream Deck is closed, restarts or is updated**. Only an update of VPN Control itself interrupts it for a moment. If the program stops, Chrome goes back to your normal connection after about 15 seconds, **without VPN**; until then pages do not open. Starting Stream Deck starts it again. About ten minutes after you remove the plugin from Stream Deck it stops for good. Click the extension's icon for sites that should keep your normal connection. For each country the plugin keeps using the same server, until you choose **Connect to another server**: NordVPN seems to count every server as a device, and *Too many devices* means that its limit is reached. That goes away by itself after a while, or when you disconnect NordVPN on another device. When a server does not answer, the plugin tries another; if none works, Chrome keeps the connection it had.

Not affiliated with NordVPN. The list of countries and servers comes from NordVPN's public API, the flags from flagcdn.com.
