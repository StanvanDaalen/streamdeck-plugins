"""A made up Stream Deck with several models at once: does every key get the rim of the Stream Deck it is on?

    python VolumeLauncher/tests/rims.py <folder with a folder per built plugin> [folder for pictures]        (needs: pip install websockets pillow)
"""
import asyncio, base64, glob, io, json, re, subprocess, sys, urllib.parse
import websockets
from PIL import Image

KEYS = {'VolumeLauncher': 'com.stan.gamevolume.control', 'PcStats': 'com.stan.pcstats.key', 'Clipper': 'com.stan.clipper.clip', 'F1': 'com.stan.f1.new.sync',
        'Monitor': 'com.stan.monitor.side', 'Obs': 'com.stan.obs.scene', 'VideoSnapKeys': 'com.stan.videosnap.snap', 'Calendar': 'com.stan.calendar.key'}
MORE = {'VolumeLauncher': {'button': 'play', 'look': 'border', 'blockColor': '#46d39a'}, 'Calendar': {'look': 'border'}, 'Monitor': {'look': 'border'}, 'VideoSnapKeys': {'look': 'border', 'blockColor': '#4fb7e8'}} # what a key needs for a rim
# name: (type, named at the start, settings, the inside of the rim)
DECKS = {'plusxl': (13, True, {}, 9.5), 'xl': (2, True, {}, 9.5), 'plus': (7, True, {}, 4), 'neo': (9, True, {}, 4), 'late': (13, False, {}, 9.5),
         'plusthick': (7, True, {'rim': 'thick'}, 9.5), 'xlthin': (13, True, {'rim': 'thin'}, 4)}


def inside(image):
    """How far the rim reaches on the left, in the middle of the key."""
    head, data = image.split(',', 1)
    raw = base64.b64decode(data) if 'base64' in head else urllib.parse.unquote(data).encode()
    if 'svg' in head:
        m = re.search(rb"z ?M(?:24|20) (9\.5|4)[Hh]", raw)
        return float(m[1]) if m else None
    im = Image.open(io.BytesIO(raw)).convert('RGBA'); k = im.width / 144; row = [im.getpixel((x, int(50 * k))) for x in range(int(20 * k))]
    edge = row[2]; n = 0
    while n < len(row) and max(abs(a - b) for a, b in zip(row[n], edge)) < 24: n += 1
    return n / k if n / k > 8 or max(im.getpixel((int(2 * k), int(2 * k)))[:3]) < 40 else -1  # the thin rim has round corners, black outside them


async def one(name, action):
    pictures, sock, ready = {}, None, asyncio.Event()

    async def on(ws):
        nonlocal sock
        sock = ws; ready.set()
        try:
            async for t in ws:
                m = json.loads(t)
                if m['event'] == 'setImage' and m['payload'].get('image'): pictures[m['context']] = m['payload']['image']
        except websockets.ConnectionClosed: pass

    async with websockets.serve(on, '127.0.0.1', 0, max_size=None) as srv:
        exe = [f for f in glob.glob(f'{sys.argv[1]}/{name}/Stan*.exe') + glob.glob(f'{sys.argv[1]}/{name}/*.exe') if 'createdump' not in f][0]
        info = {'devices': [{'id': d, 'type': v[0]} for d, v in DECKS.items() if v[1]]}
        plugin = subprocess.Popen([exe, '-port', str(srv.sockets[0].getsockname()[1]), '-pluginUUID', 'x', '-registerEvent', 'registerPlugin', '-info', json.dumps(info)])
        try:
            await asyncio.wait_for(ready.wait(), 20)
            await sock.send(json.dumps({'event': 'deviceDidConnect', 'device': 'late', 'deviceInfo': {'type': 13}}))
            for d, v in DECKS.items():
                await sock.send(json.dumps({'event': 'willAppear', 'context': d, 'device': d, 'action': action, 'payload': {'settings': v[2] | MORE.get(name, {}), 'controller': 'Keypad', 'coordinates': {'column': 0, 'row': 0}}}))
            await asyncio.sleep(6)
        finally: plugin.kill()
    good = True
    for d, v in DECKS.items():
        got = inside(pictures[d]) if d in pictures else None
        ok = got is not None and abs(got - v[3]) <= 1.1
        good &= ok; print('ok  ' if ok else 'FAIL', name, d, got, 'wanted', v[3])
        if len(sys.argv) > 2 and d in pictures:
            head, data = pictures[d].split(',', 1)
            open(f"{sys.argv[2]}/{name}-{d}.{'svg' if 'svg' in head else 'png'}", 'wb').write(base64.b64decode(data) if 'base64' in head else urllib.parse.unquote(data).encode())
    return good


async def main(): return all(await asyncio.gather(*(one(*k) for k in KEYS.items())))

sys.exit(0 if asyncio.run(main()) else 1)
