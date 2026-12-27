"""A made up Stream Deck, Spotify and lyrics site, to see and test the plugin without touching the real ones.

    dotnet build Spotify/Spotify.csproj -c Release -p:TestDeck=true -o Spotify/tests/out/bin
    python Spotify/tests/deck.py        (needs: pip install websockets pillow)

Pictures go to Spotify/tests/out/shots; the checks are printed.
"""
import asyncio, base64, hashlib, io, json, math, os, shutil, subprocess, sys, tempfile, threading, time, urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import websockets
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
OUT = Path(os.environ.get('DECK_OUT') or ROOT / 'tests/out'); SHOTS = OUT / 'shots'  # DECK_OUT: another build, see update.py
LOG = Path(tempfile.gettempdir()) / 'StanSpotifyTest'
P, KEY, GAP = 'com.stan.spotify.', 144, 21
SONGS = [('Africa', 'TOTO', 295), ('Bohemian Rhapsody - Remastered 2011', 'Queen', 354), ("Don't You (Forget About Me) - Extended Version", 'Simple Minds', 260),
         ('Take On Me', 'a-ha', 225), ('Everybody Wants to Rule the World', 'Tears for Fears', 251), ('Running Up That Hill', 'Kate Bush', 298)]
LISTS = ['Road trip', 'Late night drive through the whole city', 'Rock', 'Focus', "80's"] + [f'Playlist {i}' for i in range(6, 56)]
LRC = [(0, 'I hear the drums echoing tonight'), (68, 'But she hears only whispers of some quiet conversation'), (74, "She's coming in"), (80, 'The moonlit wings reflect the stars that guide me'), (200, 'Last line')]
asked, volume, checks = [], [65], []


def cover(i, size=640):
    im = Image.new('RGB', (size, size))
    a, b = [((224, 92, 48), (40, 26, 90)), ((30, 120, 160), (230, 200, 90)), ((120, 30, 70), (30, 160, 110))][i % 3]
    px = im.load()
    for y in range(size):
        for x in range(size):
            t = (x + y) / 2 / size
            px[x, y] = tuple(int(a[k] + (b[k] - a[k]) * t) for k in range(3))
    d = ImageDraw.Draw(im)
    d.ellipse((size * .15, size * .15, size * .85, size * .85), outline='white', width=size // 40)
    d.line((0, 0, size, size), fill='white', width=size // 80)
    d.text((size * .5, size * .5), 'ABC'[i % 3], font=ImageFont.truetype('arial.ttf', size // 2), fill='white', anchor='mm')
    return im


def song():
    try: return int([l for l in (LOG / 'plugin.log').read_text('utf-8', 'replace').splitlines() if 'fake: song' in l][-1].split()[-1])
    except (OSError, IndexError): return 0


class Web(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def do_PUT(self):
        n = int(self.headers.get('Content-Length') or 0); self.rfile.read(n)
        asked.append(('PUT', self.path))
        if 'volume_percent=' in self.path: volume[0] = int(self.path.split('volume_percent=')[1].split('&')[0])
        self.send_response(204); self.end_headers()
    do_POST = do_DELETE = do_PUT
    def do_GET(self):
        u = urllib.parse.urlparse(self.path); q = dict(urllib.parse.parse_qsl(u.query)); p = u.path
        base = f'http://127.0.0.1:{self.server.server_port}'
        if p.startswith('/cover/'):
            b = io.BytesIO(); cover(int(p.split('/')[-1])).save(b, 'PNG'); return self.reply(b.getvalue(), 'image/png')
        if not p.startswith('/lyrics'): asked.append(('GET', p))
        pic = lambda i: [{'url': f'{base}/cover/{i}', 'width': 640}]
        track = lambda i: {'uri': f'spotify:track:{i}', 'type': 'track', 'name': SONGS[i][0], 'artists': [{'name': SONGS[i][1]}], 'album': {'images': pic(i)}, 'external_ids': {}, 'duration_ms': SONGS[i][2] * 1000}
        s = song()
        if p == '/me/player': r = {'device': {'volume_percent': volume[0]}, 'item': track(s), 'context': {'uri': 'spotify:playlist:2'}}
        elif p == '/me/player/queue': r = {'currently_playing': track(s), 'queue': [track((s + i) % len(SONGS)) for i in range(1, 6)]}
        elif p == '/me/playlists':
            o = int(q.get('offset', 0)); r = {'items': [{'uri': f'spotify:playlist:{i}', 'name': n, 'images': pic(i), 'owner': {'id': 'me'}} for i, n in list(enumerate(LISTS))[o:o + 50]]}
        elif p == '/me/library/contains': r = [False] * len(q['uris'].split(','))
        elif p == '/lyrics/get': r = {'syncedLyrics': '\n'.join(f'[{t // 60:02}:{t % 60:02}.00] {x}' for t, x in LRC)}
        else: r = {'items': [], 'total': 0}
        self.reply(json.dumps(r).encode(), 'application/json')
    def reply(self, b, kind):
        self.send_response(200); self.send_header('Content-Type', kind); self.send_header('Content-Length', str(len(b))); self.end_headers(); self.wfile.write(b)


def check(name, ok, more=''):
    checks.append(ok); print(('ok   ' if ok else 'FAIL ') + name, more)


class Deck:
    def __init__(self): self.sent, self.ws, self.info, self.keys, self.dials = [], None, {}, {}, {}
    async def on(self, ws):
        self.ws = ws
        try: await self.read(ws)
        except websockets.ConnectionClosed: pass
    async def read(self, ws):
        async for m in ws:
            m = json.loads(m); m['t'] = time.time(); self.sent.append(m); c, e = m.get('context'), m['event']
            if e == 'setImage': self.keys[c] = Image.open(io.BytesIO(base64.b64decode(m['payload']['image'].split(',', 1)[1]))).convert('RGB').resize((KEY, KEY))
            elif e == 'setFeedbackLayout': self.dials[c] = {'layout': m['payload']['layout'], 'items': {}}
            elif e == 'setFeedback':
                d = self.dials.setdefault(c, {'layout': self.info[c][3], 'items': {}})
                for k, v in m['payload'].items(): d['items'].setdefault(k, {}).update(v if isinstance(v, dict) else {'value': v})
            elif e == 'setSettings': self.info[c][2] = m['payload']
            elif e == 'getGlobalSettings': await self.tell('didReceiveGlobalSettings', None, settings={'account': True})
    async def tell(self, event, c, **payload):
        m = {'event': event, 'device': 'DECK', 'payload': payload}
        if c: a = self.info[c]; m |= {'context': c, 'action': P + a[0]}; payload.setdefault('settings', a[2]); payload['coordinates'] = a[1]; payload['controller'] = a[4]
        await self.ws.send(json.dumps(m))
    async def add(self, c, action, col, row=0, settings=None, dial=None):
        self.info[c] = [action, {'column': col, 'row': row}, settings or {}, dial, 'Encoder' if dial else 'Keypad']; await self.tell('willAppear', c)
    async def clear(self):
        for c in list(self.info): await self.tell('willDisappear', c)
        await asyncio.sleep(.3); self.info.clear(); self.keys.clear(); self.dials.clear()
    async def press(self, c, hold=.08):
        a, b = ('dialDown', 'dialUp') if self.info[c][3] else ('keyDown', 'keyUp')
        await self.tell(a, c); await asyncio.sleep(hold); await self.tell(b, c)
    async def turn(self, c, n, pressed=False): await self.tell('dialRotate', c, ticks=n, pressed=pressed)
    def images(self, since, cs=None): return [m for m in self.sent if m['event'] == 'setImage' and m['t'] >= since and (cs is None or m['context'] in cs)]
    def shot(self, name, cs=None):
        cs = [c for c in (cs or self.info) if c in self.keys]
        x0, y0 = (min(self.info[c][1][k] for c in cs) for k in ('column', 'row'))
        w, h = (max(self.info[c][1][k] for c in cs) - o + 1 for k, o in (('column', x0), ('row', y0)))
        im = Image.new('RGB', (w * KEY + (w - 1) * GAP, h * KEY + (h - 1) * GAP), (45, 45, 48))
        for c in cs: p = self.info[c][1]; im.paste(self.keys[c], ((p['column'] - x0) * (KEY + GAP), (p['row'] - y0) * (KEY + GAP)))
        im.save(SHOTS / (name + '.png')); return im
    def strip(self, name, cs):
        jobs = [{'layout': self.dials[c]['layout'], 'items': self.dials[c]['items'], 'out': str(SHOTS / f'_{i}.png')} for i, c in enumerate(cs)]
        f = SHOTS / '_paint.json'; f.write_text(json.dumps(jobs), 'utf-8'); subprocess.run([OUT / 'bin/StanSpotify.exe', '--paint', str(f)], check=True)
        im = Image.new('RGB', (400 * len(cs), 200))
        for i in range(len(cs)): one = Image.open(SHOTS / f'_{i}.png').convert('RGBA'); im.paste(one, (400 * i, 0), one); one.close(); (SHOTS / f'_{i}.png').unlink()
        f.unlink(); im.save(SHOTS / (name + '.png'))


async def covers(d):
    for size, at in ((2, (1, 0)), (3, (0, 1)), (4, (5, 0))):
        await d.clear()
        cs = [f'c{x}{y}' for y in range(size) for x in range(size)]
        for c in cs: await d.add(c, 'cover', at[0] + int(c[1]), at[1] + int(c[2]), {'coverSize': str(size), 'press1': 'playPause'})
        await asyncio.sleep(1.5); s = song(); im = d.shot(f'cover-{size}x{size}')
        want = cover(s).resize(im.size, Image.LANCZOS); off = []
        for c in cs:
            x, y = int(c[1]) * (KEY + GAP) + 12, int(c[2]) * (KEY + GAP) + 12; box = (x, y, x + 120, y + 120)
            a, b = im.crop(box).resize((12, 12), Image.BOX), want.crop(box).resize((12, 12), Image.BOX)
            off.append(sum(abs(i - j) for p, q in zip(a.get_flattened_data(), b.get_flattened_data()) for i, j in zip(p, q)) / 432)
        check(f'cover {size}x{size}: every key has its own piece', max(off) < 8, f'largest difference {max(off):.1f} of 255')
        t = time.time(); await d.add('next', 'playback', 4 if size < 4 else 0, 0, {'command': 'next'}); await asyncio.sleep(.6); t = time.time()
        await d.press('next'); await asyncio.sleep(.3); d.shot(f'cover-{size}x{size}-moving', cs); await asyncio.sleep(2)
        n = d.images(t, cs); check(f'cover {size}x{size}: a new song', 0 < len(n) <= size * size * 7, f'{len(n)} pictures = {len(n) / size / size:.1f} per key in {n[-1]["t"] - n[0]["t"] if n else 0:.2f} s, {sum(len(m["payload"]["image"]) for m in n) // 1024} kB')
        t = time.time(); await asyncio.sleep(3); check(f'cover {size}x{size}: still = nothing sent', not d.images(t, cs))
        t = time.time(); await d.press(cs[0]); await asyncio.sleep(1.2); d.shot(f'cover-{size}x{size}-paused', cs)
        check(f'cover {size}x{size}: press pauses and dims', len({m['context'] for m in d.images(t, cs)}) == size * size); await d.press(cs[0]); await asyncio.sleep(.8)

    await d.clear()
    for c in ('c00', 'c10', 'c01', 'c11'): await d.add(c, 'cover', int(c[1]), int(c[2]))
    await asyncio.sleep(1); d.info['c10'][2] = d.info['c10'][2] | {'coverSize': '2', 'press1': 'next'}; await d.tell('didReceiveSettings', 'c10'); await asyncio.sleep(1)
    check('a setting of one key counts for the whole cover', all(d.info[c][2].get('coverSize') == '2' and d.info[c][2].get('press1') == 'next' for c in d.info))
    await d.add('c20', 'cover', 2, 0); await asyncio.sleep(1); check('a key put beside it joins in', d.info['c20'][2].get('coverSize') == '2')


async def keys(d):
    await d.clear()
    for i in range(3): await d.add(f't{i}', 'title', i, 0)
    for i, (a, s) in enumerate([('playback', {'command': 'previous'}), ('playback', {'command': 'playPause'}), ('playback', {'command': 'next'}), ('like', {}), ('shuffle', {}), ('repeat', {})]): await d.add(f'k{i}', a, i % 3, 1 + i // 3, s | {'look': 'border', 'moves': True})
    await d.add('q', 'queue', 3, 0, {'look': 'border', 'moves': True}); await d.add('old', 'shuffle', 3, 1, {'x': 1}); await d.add('one', 'cover', 3, 2, {}); await asyncio.sleep(2)
    d.shot('keys'); check('an old key keeps its settings', d.info['old'][2] == {'x': 1})
    t = time.time(); await asyncio.sleep(3); still = d.images(t); check('nothing moves by itself', all(m['context'][0] == 't' for m in still) and len(still) <= 4, f'{len(still)} pictures in 3 s')
    for c, n in (('k1', 'pause'), ('k4', 'shuffle'), ('k5', 'repeat'), ('k5', 'repeat-one'), ('k2', 'next'), ('k0', 'previous')):
        t = time.time(); await d.press(c); await asyncio.sleep(1.2); im = d.images(t, [c])
        frames = [Image.open(io.BytesIO(base64.b64decode(m['payload']['image'].split(',', 1)[1]))).convert('RGB').resize((KEY, KEY)) for m in im]
        row = Image.new('RGB', (KEY * max(1, len(frames)), KEY))
        for i, f in enumerate(frames): row.paste(f, (i * KEY, 0))
        row.save(SHOTS / f'move-{n}.png'); check(f'{n} moves after a press', 3 <= len(im) <= 16, f'{len(im)} pictures, the first after {(im[0]["t"] - t) * 1000 if im else 0:.0f} ms')
    d.shot('keys-after'); await d.press('k1'); await asyncio.sleep(.5)


async def looks(d):
    """Every key in every look, on and off; and which keys count as new."""
    KEYS = [('playback', {'command': 'playPause'}), ('playback', {'command': 'seekForward'}), ('like', {}), ('shuffle', {}), ('repeat', {}), ('volume', {'command': 'mute', 'volumeOf': 'spotify'}), ('sleep', {}), ('device', {}),
            ('window', {}), ('addto', {}), ('search', {}), ('queue', {}), ('collection', {'uri': 'spotify:playlist:2', 'uriName': 'Rock'}), ('nowplaying', {}), ('lyrics', {})]
    LOOKS = [{}, {'look': 'icon'}, {'look': 'border'}, {'look': 'color', 'color': '#7a1f5c'}, {'look': 'color', 'color': '#ffd166'}, {'look': 'color', 'color': 'broken'}]
    await d.clear()
    for r, l in enumerate(LOOKS):
        for i, (a, s) in enumerate(KEYS): await d.add(f'{r}-{i}', a, i, r, s | l)
        for i in range(3): await d.add(f'{r}-t{i}', 'title', 16 + i, r, l)
    await asyncio.sleep(2.5); d.shot('looks'); same = lambda a, b: d.keys[a].tobytes() == d.keys[b].tobytes()
    check('no look = the icon only', all(same(f'0-{i}', f'1-{i}') for i in range(len(KEYS))))
    check('every look is another picture', all(len({d.keys[f'{r}-{i}'].tobytes() for r in (1, 2, 3, 4)}) == 4 for i in range(len(KEYS))))
    off = dict(d.keys); await d.press('2-3'); await d.press('2-4'); await asyncio.sleep(1); d.shot('looks-on')
    check('on and off differ in every look', all(off[f'{r}-{i}'].tobytes() != d.keys[f'{r}-{i}'].tobytes() for r in range(6) for i in (3, 4))); await d.press('2-3')
    async def drop(c, a, dial=None, wait=.1, **more):
        await d.add(c, a, 9, 9, {}, dial); await asyncio.sleep(wait); await d.tell('propertyInspectorDidAppear', c); await asyncio.sleep(.6); s = d.info[c][2]; await d.tell('willDisappear', c); d.info.pop(c); await asyncio.sleep(3.2); return s
    await d.clear(); await asyncio.sleep(3.2)
    check('a key you add gets the border', (await drop('n1', 'shuffle')).get('look') == 'border'); s = await drop('n2', 'lyrics', 'layouts/lyrics.json'); check('a Lyrics dial you add gets the three lines', s.get('lines') == 'three', s)
    check('an empty key you click later stays old', await drop('n3', 'shuffle', wait=2) == {})
    await d.add('p1', 'repeat', 1, 1); check('an empty key that came with a page stays old', await drop('n4', 'shuffle') == {})


async def record(d, file):
    """For update.py: what this build does with keys and dials from an older version."""
    KEYS = {'nowplaying': [{'press1': 'next'}], 'playback': [{'command': 'next'}, {'command': 'seekBack', 'seekStep': '15'}], 'like': [], 'addto': [{'playlist': 'spotify:playlist:1'}, {'playlist': 'spotify:playlist:1', 'playlistName': 'Late', 'showName': False}],
            'collection': [{'uri': 'spotify:playlist:2'}, {'uri': 'spotify:playlist:2', 'uriName': 'Rock', 'uriImage': '', 'showName': False}], 'search': [{'searchText': 'lofi'}], 'shuffle': [], 'repeat': [],
            'volume': [{'command': 'mute'}, {'command': 'volumeDown', 'volumeStep': 2}], 'sleep': [{'minutes': 15}], 'device': [{'deviceId': 'x', 'deviceName': 'TV'}], 'queue': [{'position': 2}], 'lyrics': []}
    DIALS = {'player': [{'press1': 'next'}, {'look': 'player', 'dialId': 'x', 'defaults': 1}], 'lyrics': [{'textSize': 'large'}, {'turn': 'volume', 'align': 'right', 'volumeStep': 2}, {'turn': 'track', 'background': 'cover'}], 'queue': [], 'collection': [{'uri': 'spotify:playlist:2', 'uriName': 'Rock'}], 'search': [{'searchText': 'lofi'}], 'device': []}
    odd = {'look': 5, 'color': None, 'moves': 'x', 'showName': 'no', 'press1': 7, 'volumeStep': None, 'command': None}
    out, n = {}, 0
    async def one(c, a, st, dial):
        await d.add(c, a, 20 + 3 * n, 0, json.loads(json.dumps({'volumeOf': 'spotify'} | st if st else {})), f'layouts/{a if a in ("player", "lyrics") else "browse"}.json' if dial else None)
    names = []
    for kind, dial in ((KEYS, False), (DIALS, True)):
        for a, sets in kind.items():
            for i, st in enumerate([{}, odd] + sets): names.append(f'{"dial" if dial else "key"} {a} {i} {json.dumps(st)[:60]}'); await one(names[-1], a, st, dial); n += 1
    def state(step):
        for c in names:
            r = out.setdefault(c, {}); s = dict(d.info[c][2]); s.pop('dialId', None)
            r[step] = {'settings': s, 'picture': hashlib.md5(d.keys[c].tobytes()).hexdigest() if c in d.keys else None, 'dial': d.dials.get(c), 'pictures': len(d.images(since, [c]))}
    since = time.time(); await asyncio.sleep(4); since = 0; state('shown')
    for c in names: d.dials.get(c, {}) # what follows is compared per action
    for c in names:
        if c.startswith('key') and ' {}' in c and c.split()[1] in ('shuffle', 'repeat', 'like', 'sleep', 'volume'):
            since = time.time(); before = len(asked); await d.press(c); await asyncio.sleep(1.4); out[c]['pressed'] = {'asked': sorted(p for m, p in asked[before:] if m == 'PUT'), 'pictures': len(d.images(since, [c])), 'picture': hashlib.md5(d.keys[c].tobytes()).hexdigest()}
    for c in names:
        if c.startswith('dial lyrics') or c.startswith('dial player'):
            before = len(asked); await d.turn(c, 1); await asyncio.sleep(.7); out[c]['turned'] = {'asked': sorted(p for m, p in asked[before:] if m == 'PUT'), 'dial': json.loads(json.dumps(d.dials.get(c)))}
            await d.tell('dialDown', c); await d.turn(c, 1, True); await asyncio.sleep(1.1); out[c]['pressed and turned'] = {'dial': json.loads(json.dumps(d.dials.get(c)))}; await d.tell('dialUp', c); await asyncio.sleep(1.3)
    Path(file).write_text(json.dumps(out), 'utf-8')


async def dials(d):
    await d.clear()
    app = {'volumeOf': 'spotify'}
    await d.add('v', 'volume', 0, 0, app, 'layouts/volume.json'); await d.add('p', 'playlists', 3, 0, {}, 'layouts/playlists.json')
    for i in (1, 2): await d.add(f'l{i}', 'lyrics', i, 0, {'lines': 'three', 'align': 'center', 'turn': 'auto'}, 'layouts/lyrics.json')
    await asyncio.sleep(3); order = ['v', 'l1', 'l2', 'p']; d.strip('dials', order)
    await d.turn('v', 3); await asyncio.sleep(1); check('volume dial turns Spotify', volume[0] > 65, volume[0])
    await d.press('v'); await asyncio.sleep(1); check('volume dial press mutes', volume[0] == 0, volume[0]); d.strip('dials-muted', order); await d.press('v'); await asyncio.sleep(1)
    s = song(); await d.tell('dialDown', 'v'); await d.turn('v', 1, True); await d.turn('v', 1, True); await asyncio.sleep(1); d.strip('dials-choosing', order)
    check('choosing plays nothing yet', song() == s); await d.tell('dialUp', 'v'); await asyncio.sleep(2); check('letting go plays the song you see', song() == (s + 2) % 3, f'{s} -> {song()}')
    await d.turn('l1', 1); await asyncio.sleep(.7); d.strip('dials-scrolled', order); before = [l for l in (LOG / 'plugin.log').read_text('utf-8').splitlines() if 'fake: seek' in l]
    await d.turn('l2', 6); await asyncio.sleep(.6); d.strip('dials-seeking', order); after = [l for l in (LOG / 'plugin.log').read_text('utf-8').splitlines() if 'fake: seek' in l]
    check('the right lyrics dial goes through the song', len(after) > len(before), after[-1][-20:] if after else '')
    await d.turn('p', 2); await asyncio.sleep(1); d.strip('dials-playlist', order); n = len(asked); await d.press('p'); await asyncio.sleep(1)
    check('playlists dial plays', any('/me/player/play' in p for _, p in asked[n:]), asked[n:])


async def away(d):
    name = r'\\.\pipe\StanRemote.spotify-test'
    def ask(q):
        for _ in range(20):
            try:
                with open(name, 'r+b', buffering=0) as f: f.write((json.dumps(q) + '\n').encode()); return json.loads(f.readline())
            except OSError: time.sleep(.1)
    go = lambda q: asyncio.to_thread(ask, q)
    a = await go({'cmd': 'away', 'parts': ['music']}); check('away pauses', a == {'ok': True, 'undo': {'music': True}}, a)
    b = await go({'cmd': 'away', 'parts': ['music']}); check('away while paused changes nothing', b == {'ok': True, 'undo': {}}, b)
    c = await go({'cmd': 'back', 'undo': {}}); e = await go({'cmd': 'away', 'parts': ['music']}); check('back without undo does not play', c == {'ok': True} and e['undo'] == {})
    c = await go({'cmd': 'back', 'undo': a['undo']}); c2 = await go({'cmd': 'back', 'undo': a['undo']}); e = await go({'cmd': 'away', 'parts': ['mic']}); f = await go({'cmd': 'away', 'parts': ['music']})
    check('back plays, twice is still playing', c == c2 == {'ok': True} and e['undo'] == {} and f['undo'] == {'music': True}, f); await go({'cmd': 'back', 'undo': f['undo']})


async def lend(d):
    """Another plugin borrows the dials: it draws on them and gets what you do, and gives them back."""
    await d.clear()
    for i, a in enumerate(('volume', 'lyrics', 'lyrics', 'playlists')): await d.add(f'd{i}', a, i, 0, {'volumeOf': 'spotify'} if i == 0 else {}, f'layouts/{a}.json')
    await asyncio.sleep(3); cs = list(d.info); d.strip('lend-before', cs); was = {c: d.dials[c]['layout'] for c in cs}
    f = open(rf'\\.\pipe\StanSpotifyTestCover{d.port}.com.stan.spotify', 'r+b', buffering=0)
    say = lambda m: asyncio.to_thread(f.write, (json.dumps(m) + '\n').encode())
    hear = lambda: asyncio.wait_for(asyncio.to_thread(lambda: json.loads(f.readline())), 5)
    await say({'cmd': 'dials', 'device': 'DECK'}); got = await hear(); check('all four dials can be borrowed', sorted(x['context'] for x in got['dials']) == cs, got)
    await say({'cmd': 'cover', 'contexts': cs}); await say({'cmd': 'show', 'context': 'd0', 'image': 'data:test'}); await asyncio.sleep(.5)
    check('borrowed dials get one picture', all(d.dials[c]['layout'] == '$A0' for c in cs) and d.dials['d0']['items']['full-canvas']['value'] == 'data:test')
    s, v, t = song(), volume[0], time.time(); await d.turn('d0', 4); e = await hear(); await d.press('d3'); e2, e3 = await hear(), await hear(); await d.turn('d2', 3); e4 = await hear(); await asyncio.sleep(1.5)
    check('turning and pressing go to the borrower', [e['event'], e.get('ticks'), e2['event'], e3['event'], e4['context']] == ['dialRotate', 4, 'dialDown', 'dialUp', 'd2'], e)
    check('Spotify does nothing meanwhile', (song(), volume[0]) == (s, v) and not [m for m in d.sent if m['t'] > t and m['event'].startswith('setFeedback')])
    await d.add('n', 'playback', 0, 0, {'command': 'next'}); await d.press('n'); await asyncio.sleep(2)
    check('a new song does not draw over it', all(d.dials[c]['layout'] == '$A0' for c in cs)); f.close(); await asyncio.sleep(1.5); d.strip('lend-after', cs)
    check('the dials come back', {c: d.dials[c]['layout'] for c in cs} == was, was)
    check('with the new song', SONGS[(song() + 1) % len(SONGS)][0] in d.dials['d0']['items']['below']['value'], d.dials['d0']['items']['below'])
    await d.turn('d0', 1); await asyncio.sleep(1); check('and they work again', volume[0] != v, volume[0])


async def main():
    shutil.rmtree(SHOTS, ignore_errors=True); SHOTS.mkdir(parents=True); shutil.rmtree(LOG, ignore_errors=True)
    if 'DECK_OUT' not in os.environ: shutil.copytree(ROOT / 'sdPlugin', OUT, dirs_exist_ok=True)
    pics = OUT / 'covers'; pics.mkdir(exist_ok=True)
    for i in range(3): cover(i).save(pics / f'{i + 1}.png')
    web = ThreadingHTTPServer(('127.0.0.1', 0), Web); threading.Thread(target=web.serve_forever, daemon=True).start()
    d = Deck()
    async with websockets.serve(d.on, '127.0.0.1', 0, max_size=None) as srv:
        port = d.port = srv.sockets[0].getsockname()[1]
        env = os.environ | {'STANSPOTIFY_TEST_API': f'http://127.0.0.1:{web.server_port}', 'STANSPOTIFY_TEST_COVERS': str(pics), 'STAN_DIALSTACK_PIPE': f'StanSpotifyTestStack{port}', 'STAN_COVER_PIPE': f'StanSpotifyTestCover{port}.'}
        plugin = subprocess.Popen([OUT / 'bin/StanSpotify.exe', '-port', str(port), '-pluginUUID', 'x', '-registerEvent', 'registerPlugin', '-info', '{}'], env=env)
        try:
            while d.ws is None: await asyncio.sleep(.1)
            await asyncio.sleep(1)
            if sys.argv[1:2] == ['record']: await record(d, sys.argv[2])
            else:
                for part in (covers, keys, looks, dials, away, lend):
                    if len(sys.argv) < 2 or part.__name__ in sys.argv[1:]: await part(d)
        finally: plugin.kill()
    log = (LOG / 'plugin.log').read_text('utf-8', 'replace') if (LOG / 'plugin.log').exists() else ''
    bad = [l for l in log.splitlines() if 'error' in l.lower() or 'picture:' in l or 'cover:' in l]
    check('no errors in the log', not bad, bad[:5]); print(len(asked), 'requests to Spotify:', {p: sum(x == p for x in asked) for p in dict.fromkeys(asked)})
    sys.exit(0 if all(checks) else 1)

if __name__ == '__main__': asyncio.run(main())
