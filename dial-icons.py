"""The icons in the round under a dial in the Stream Deck app: white, no background, all about as large as Discord's.
Stream Deck shows the State image there. Writes 72 and 144 pixels, drawn by Chrome.   python dial-icons.py   (needs: pip install pillow)"""
import os, re, subprocess, tempfile
from pathlib import Path
from PIL import Image

ROOT = Path(__file__).resolve().parent
CHROME = r'C:\Program Files\Google\Chrome\Application\chrome.exe'
S = lambda d, w=2: f'<g fill="none" stroke="#fff" stroke-width="{w}" stroke-linecap="round" stroke-linejoin="round">{d}</g>'
P = lambda d: S(f'<path d="{d}"/>')
F = lambda d: f'<path fill="#fff" fill-rule="evenodd" d="{d}"/>'
CUT = lambda white, holes: f'<mask id="m" maskUnits="userSpaceOnUse" x="-10" y="-10" width="60" height="60"><rect x="-10" y="-10" width="60" height="60" fill="#fff"/><g fill="#000" stroke="#000" stroke-width="0" stroke-linecap="round">{holes}</g></mask><g mask="url(#m)">{white}</g>'
hue = (ROOT / 'Hue/src/Art.cs').read_text('utf-8-sig')
path = lambda name: F(re.search(name + r' = "([^"]+)"', hue)[1])
pad = F('M21.580 16.090l-1.090-7.660C20.210 6.460 18.520 5 16.530 5H7.470C5.480 5 3.790 6.460 3.510 8.430l-1.090 7.660C2.200 17.630 3.390 19 4.940 19c.68 0 1.320-.27 1.800-.75L9 16h6l2.250 2.250c.48.48 1.130.75 1.800.75 1.560 0 2.750-1.370 2.530-2.910zM11 11H9v2H8v-2H6v-1h2V8h1v2h2v1zm4-1c-.55 0-1-.45-1-1s.45-1 1-1 1 .45 1 1-.45 1-1 1zm2 3c-.55 0-1-.45-1-1s.45-1 1-1 1 .45 1 1-.45 1-1 1z')
film = re.search(r'\["film"\] = "(.*?)",\n', (ROOT / 'Clipper/src/Art.cs').read_text('utf-8-sig').replace('\r', ''))[1]
flags = re.search(r'<g[^>]*>(.*)</g>', (ROOT / 'F1/sdPlugin/images/action-flags.svg').read_text('utf-8-sig'))[1]
speaker = F('M3 9.2h3.2L11 5.1a.6.6 0 0 1 1 .5v12.8a.6.6 0 0 1-1 .5l-4.8-4.100H3a.7.7 0 0 1-.7-.7V9.900a.7.7 0 0 1 .7-.7Z') + P('M15.2 9a4.400 4.400 0 0 1 0 6M17.900 6.400a8 8 0 0 1 0 11.200')
playlist = P('M3 6h18M3 11h11M3 16h9') + F('M16 12.600v7.800a.6.6 0 0 0 .92.5l6-3.900a.6.6 0 0 0 0-1l-6-3.900a.6.6 0 0 0-.92.5Z')
# A loose Sonos speaker: smooth top, a line, and the grille. The same shape as in Sonos/src/PanelTiles.cs.
ONE_BODY = 'M4 0h20q3.500 0 3.600 3.500L28 36q0 4-4 4H4q-4 0-4-4L.4 3.500Q.5 0 4 0z'
ONE = CUT(f'<path fill="#fff" d="{ONE_BODY}"/>', '<path d="M-2 7.600h32" stroke-width="1.500"/>' + ''.join(f'<circle cx="{x}" cy="{y}" r="1.250"/>' for y in (13, 18.200, 23.400, 28.600, 33.800) for x in (5.4, 9.7, 14, 18.300, 22.600)))

ICONS = {
    'Calendar/dial': S('<rect x="3" y="4.500" width="18" height="16.500" rx="2.500"/><path d="M3 10h18M8 2.500v4M16 2.500v4M12 13v2.800l2 1.200"/>'),
    'Camera/dial': S('<circle cx="12" cy="9.500" r="7"/><path d="M12 16.500V21M7.500 21h9"/>') + '<circle cx="12" cy="9.500" r="2.600" fill="#fff"/>',
    'Camera/setups': S('<rect x="3" y="9.500" width="18" height="11.500" rx="2.500"/><path d="M5.500 6h13M8.500 2.500h7"/>') + '<circle cx="12" cy="15.250" r="2.300" fill="#fff"/>',
    'Clipper/dial': S(film, 6),
    'ConsoleAudioDial/dial': pad,
    'DialStack/dial': S('<circle cx="8.500" cy="12" r="6"/><path d="M8.500 12L6 9.500M16.500 6.500a8 8 0 0 1 0 11M20 6.500a8 8 0 0 1 0 11"/>'),
    'F1/flags': flags,
    'F1/zone': path('BulbPath'),
    'F1/volume': speaker,
    'F1/latency': S('<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3.300 2"/>'),
    'Hue/dial': path('BulbPath'), 'Hue/color': path('DropPath'), 'Hue/white': path('SunPath'),
    'Monitor/screen': S('<circle cx="12" cy="12" r="4"/><path d="M12 2.500v2.500M12 19v2.500M2.500 12H5M19 12h2.500M5.300 5.300L7 7M17 17l1.700 1.700M18.700 5.300L17 7M7 17l-1.700 1.700"/>'),
    'PcStats/dial': P('M4.600 18.500a9.200 9.200 0 1 1 14.800 0M12 13.500l4-4.500') + '<circle cx="12" cy="13.500" r="2" fill="#fff"/>',
    'PcStats/history': P('M4 4v16h16M8 15.500l3.500-4.500 3 2.500L20 7'),
    'PcStats/programs': P('M4 6h16M4 12h11M4 18h6'),
    'PullRequests/dial': S('<circle cx="6" cy="5" r="2.6"/><circle cx="6" cy="19" r="2.6"/><path d="M6 7.6v8.8M18 15V8.700A3.500 3.500 0 0 0 14.500 5.200H11.500M14.600 2.100L11.500 5.200L14.600 8.300"/>') + '<circle cx="18" cy="17.500" r="3.700" fill="#fff"/>',
    'Scarlett/dial': P('M4 15.500V12a8 8 0 0 1 16 0v3.500') + '<rect x="3" y="13.500" width="4.600" height="7.500" rx="1.800" fill="#fff"/><rect x="16.400" y="13.500" width="4.600" height="7.500" rx="1.800" fill="#fff"/>',
    'Sonos/dial': ONE,
    'Spotify/player': CUT('<circle cx="12" cy="12" r="11" fill="#fff"/>', '<path d="M6.200 9.200c3.900-1.200 8.300-.9 11.700 1.100M6.800 12.400c3.200-.9 6.800-.6 9.700 1M7.400 15.400c2.600-.7 5.300-.4 7.600.8" fill="none" stroke-width="1.700"/>'),
    'Spotify/lyrics': '<rect x="9" y="2.500" width="6" height="11" rx="3" fill="#fff"/>' + P('M5.500 11a6.500 6.500 0 0 0 13 0M12 17.500V21M8.500 21h7'),
    'Spotify/queue': S('<rect x="3" y="3.400" width="18" height="6" rx="1.800"/><path d="M3 13.500h18M3 17.300h18M3 21.100h18"/>'),
    'Spotify/playlists': playlist, 'Spotify/collection': playlist,
    'Spotify/search': S('<circle cx="10.500" cy="10.500" r="6.800"/><path d="M15.600 15.600L21 21"/>', 2.200),
    'Spotify/volume': speaker,
    'Spotify/device': S('<rect x="2.500" y="4" width="12.500" height="9.500" rx="1.400"/><path d="M6 17.500h5M8.700 13.800v3.500"/>') + CUT('<rect x="16.500" y="7" width="6.500" height="13" rx="1.500" fill="#fff"/>', '<circle cx="19.750" cy="15.500" r="1.700"/><circle cx="19.750" cy="10.300" r=".9"/>'),
    'VPN/dial': P('M12 2.500l8 3v6c0 5-3.400 8.600-8 10.300-4.600-1.700-8-5.300-8-10.300v-6zM8.500 12l2.500 2.500L15.500 9.700'),
    'VolumeLauncher/game': CUT('<rect x="2" y="6" width="20" height="12" rx="6" fill="#fff"/>', '<path d="M8 9.700v4.600M5.700 12h4.600" stroke-width="1.700"/><circle cx="15.300" cy="13.300" r="1.150"/><circle cx="17.700" cy="10.700" r="1.150"/>'),
    'VolumeLauncher/app': speaker,
    'VolumeLauncher/system': P('M11 5L6.500 9H3v6h3.500l4.500 4zM15 9.200a4.200 4.200 0 0 1 0 5.600M17.900 6.400a8 8 0 0 1 0 11.200'),
    'VolumeLauncher/seek': S('<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3.300 2"/>'),
    'VolumeLauncher/watch': S('<rect x="2.500" y="4" width="19" height="13" rx="2.500"/><path d="M8 20.500h8"/>') + F('M10 7.700v5.600l4.800-2.800z'),
}
VIEW = {'Clipper/dial': '20 20 104 104', 'Sonos/dial': '-10 -5 50 50'}
BIG = 1024  # pixels for each drawing


def place(im):
    """As large to the eye as Discord's, in the middle."""
    im = im.crop(im.getchannel('A').getbbox()); w, h = im.size
    k = min(71 / (w * h) ** .5, 84 / max(w, h)) * 2  # of a circle of 144, drawn at 288
    im = im.resize((round(w * k), round(h * k)), Image.LANCZOS)
    out = Image.new('RGBA', (288, 288), (255, 255, 255, 0)); out.paste(im, ((288 - im.width) // 2, (288 - im.height) // 2))
    return out


def save(im, name):
    plugin, icon = name.split('/')
    folder = ROOT / plugin / 'sdPlugin' / ('imgs' if plugin == 'Spotify' else 'images') / 'dial'; folder.mkdir(parents=True, exist_ok=True)
    for size, tail in ((72, ''), (144, '@2x')):
        a = im.getchannel('A').resize((size, size), Image.LANCZOS)
        white = Image.new('RGBA', (size, size), (255, 255, 255, 0)); white.putalpha(a); white.save(folder / f'{icon}{tail}.png', optimize=True)


def small(im, name, size):
    """The same drawing for the list of actions, filling it."""
    im = im.crop(im.getchannel('A').getbbox())
    for n, tail in ((size, ''), (size * 2, '@2x')):
        k = min(n * .92 / im.width, n * .92 / im.height); a = im.getchannel('A').resize((round(im.width * k), round(im.height * k)), Image.LANCZOS)
        out = Image.new('L', (n, n)); out.paste(a, ((n - a.width) // 2, (n - a.height) // 2))
        white = Image.new('RGBA', (n, n), (255, 255, 255, 0)); white.putalpha(out); white.save(ROOT / f'{name}{tail}.png', optimize=True)


def main():
    work = Path(tempfile.mkdtemp()); cols = 6; rows = -(-len(ICONS) // cols)
    cells = ''.join(f'<svg xmlns="http://www.w3.org/2000/svg" style="position:absolute;left:{i % cols * BIG}px;top:{i // cols * BIG}px" width="{BIG}" height="{BIG}" viewBox="{VIEW.get(n, "-15 -15 54 54")}">{svg.replace("url(#m)", f"url(#m{i})").replace(chr(34) + "m" + chr(34), chr(34) + f"m{i}" + chr(34))}</svg>' for i, (n, svg) in enumerate(ICONS.items()))
    (work / 'i.html').write_text(f'<body style="margin:0">{cells}', 'utf-8')
    subprocess.run([CHROME, '--headless=new', f'--user-data-dir={work / "p"}', '--default-background-color=00000000', '--hide-scrollbars', f'--window-size={cols * BIG},{rows * BIG}', f'--screenshot={work / "i.png"}', (work / 'i.html').as_uri()], capture_output=True, check=True)
    sheet = Image.open(work / 'i.png').convert('RGBA')
    for i, name in enumerate(ICONS): save(place(sheet.crop((i % cols * BIG, i // cols * BIG, (i % cols + 1) * BIG, (i // cols + 1) * BIG))), name)
    i = list(ICONS).index('Sonos/dial'); one = sheet.crop((i % cols * BIG, i // cols * BIG, (i % cols + 1) * BIG, (i // cols + 1) * BIG)); one = one.crop(one.getchannel('A').getbbox())
    for name in ('action-dial', 'action-open'): small(one, 'Sonos/sdPlugin/images/' + name, 20)
    two = Image.new('RGBA', (one.width * 2 + one.width // 7, one.height)); two.paste(one, (0, 0)); two.paste(one, (two.width - one.width, 0)); small(two, 'Sonos/sdPlugin/images/action-setup', 20)
    # Discord's own (key-dial) comes from the Discord on the PC: see Brand.cs.


if __name__ == '__main__': main()
