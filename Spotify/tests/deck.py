"""A made up Stream Deck, Spotify and lyrics site, to see and test the plugin without touching the real ones.

    dotnet build Spotify/Spotify.csproj -c Release -p:TestDeck=true -o Spotify/tests/out/bin
    python Spotify/tests/deck.py        (needs: pip install websockets pillow)

Pictures go to Spotify/tests/out/shots; the checks are printed.
"""
import ctypes, asyncio, base64, hashlib, io, json, math, os, shutil, socket, ssl, subprocess, sys, tempfile, threading, time, urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import websockets
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
OUT = Path(os.environ.get('DECK_OUT') or ROOT / 'tests/out'); SHOTS = OUT / 'shots'  # DECK_OUT: another build, see update.py
LOG = Path(tempfile.gettempdir()) / 'StanSpotifyTest'; OFF = LOG / 'closed'; NOFACTS = False
P, KEY, GAP = 'com.stan.spotify.', 144, 40
SONGS = [('Africa', 'TOTO', 295), ('Bohemian Rhapsody - Remastered 2011', 'Queen', 354), ("Don't You (Forget About Me) - Extended Version", 'Simple Minds', 260),
         ('Take On Me', 'a-ha', 225), ('Everybody Wants to Rule the World', 'Tears for Fears', 251), ('Running Up That Hill', 'Kate Bush', 298)]
NOTIME = SONGS[2][0]  # the made up Spotify plays the first three
LISTS = ['Road trip', 'Late night drive through the whole city', 'Rock', 'Focus', "80's"] + [f'Playlist {i}' for i in range(6, 56)]
LRC = [(0, 'I hear the drums echoing tonight'), (68, 'But she hears only whispers of some quiet conversation'), (74, "She's coming in"), (80, 'The moonlit wings reflect the stars that guide me'), (200, 'Last line')]
asked, volume, checks, restricted = [], [65], [], [False]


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


moved, named = [], [] # what was asked with which text; the devices of the account


class Web(BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1' # closing after every answer now and then broke one off
    def log_message(self, *a): pass
    def do_PUT(self):
        n = int(self.headers.get('Content-Length') or 0); body = self.rfile.read(n)
        asked.append(('PUT', self.path)); moved.append((self.path, json.loads(body) if body else None))
        if self.path == '/me/player' and not tvset.takes: self.send_response(404); self.send_header('Content-Length', '0'); self.end_headers(); return
        if 'volume_percent=' in self.path and restricted[0]: self.send_response(403); self.send_header('Content-Length', '0'); self.end_headers(); return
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
        track = lambda i: {'uri': f'spotify:track:{i}', 'type': 'track', 'name': SONGS[i][0], 'artists': [{'name': SONGS[i][1]}], 'album': {'images': pic(i), 'release_date': '1982-05-01'}, 'external_ids': {}, 'duration_ms': SONGS[i][2] * 1000}
        s = song()
        if p == '/me/player': r = {'device': {'volume_percent': volume[0], 'is_restricted': restricted[0]}, 'item': track(s), 'context': {'uri': 'spotify:playlist:2'}}
        elif p == '/me/player/queue': r = {'currently_playing': track(s), 'queue': [track((s + i) % len(SONGS)) for i in range(1, 6)]}
        elif p == '/me/playlists':
            o = int(q.get('offset', 0)); r = {'items': [{'uri': f'spotify:playlist:{i}', 'name': n, 'images': pic(i), 'owner': {'id': 'me'}} for i, n in list(enumerate(LISTS))[o:o + 50]]}
        elif p == '/me/library/contains': r = ['DECK_LIKED' in os.environ] * len(q['uris'].split(','))
        elif p == '/me/player/devices' and tvset.port and not named: r = {'devices': [{'id': 'pc', 'name': 'PC', 'type': 'Computer', 'is_active': True}]}
        elif p == '/me/player/devices' and named: r = {'devices': named}
        elif p == '/lyrics/get' and q.get('track_name') == NOTIME: r = {'plainLyrics': '\n'.join(x for _, x in LRC)}
        elif NOFACTS and p in ('/itunes/search', '/mb/artist') and SONGS[0][1].lower() in urllib.parse.unquote(u.query).lower(): r = {}
        elif p == '/itunes/search': r = {'results': [{'trackName': n, 'artistName': a, 'collectionName': c, 'releaseDate': y, 'primaryGenreName': 'Pop'} for n, a, _ in SONGS for c, y in (('Greatest Hits', '1982-01-01'), ('Album IV', '1982-01-01'), ('Old Mistake', '1966-01-01'))]}
        elif p == '/wiki': r = {'search': []}
        elif p == '/mb/artist': r = {'artists': [{'name': a, 'score': 100, 'type': 'Group', 'country': 'US', 'life-span': {'begin': '1977'}} for _, a, _ in SONGS]}
        elif p == '/lyrics/get': r = {'syncedLyrics': '\n'.join(f'[{t // 60:02}:{t % 60:02}.00] {x}' for t, x in LRC)}
        else: r = {'items': [], 'total': 0}
        self.reply(json.dumps(r).encode(), 'application/json')
    def reply(self, b, kind):
        self.send_response(200); self.send_header('Content-Type', kind); self.send_header('Content-Length', str(len(b))); self.end_headers(); self.wfile.write(b)


class FakeTv:
    """A Google TV: shows a code, checks what the plugin makes of it, and opens Spotify when asked."""
    def __init__(self): self.port = self.pair = 0; self.takes, self.on, self.log = True, True, []
    def start(self):
        run = lambda *a: subprocess.run(['openssl', *a], check=True, capture_output=True, env=os.environ | {'MSYS2_ARG_CONV_EXCL': '*'}, cwd=SHOTS)
        run('req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-keyout', 'tv.key', '-out', 'tv.crt', '-days', '9', '-subj', '/CN=tv'); self.run = run
        self.takes = self.on = False; self.pair, self.port = self.serve(self.pairing), self.serve(self.remote)
    def serve(self, talk):
        s = socket.create_server(('127.0.0.1', 0))
        def loop():
            while True:
                c, _ = s.accept(); x = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); x.load_cert_chain(SHOTS / 'tv.crt', SHOTS / 'tv.key'); x.verify_mode = ssl.CERT_REQUIRED
                for _ in range(50):
                    if (LOG / 'tv.pem').exists(): break
                    time.sleep(.1)
                x.load_verify_locations(LOG / 'tv.pem')
                try: talk(x.wrap_socket(c, server_side=True))
                except (OSError, EOFError) as e: self.log.append(repr(e))
        threading.Thread(target=loop, daemon=True).start(); return s.getsockname()[1]
    @staticmethod
    def var(n):
        o = b''
        while True:
            b = n & 127; n >>= 7; o += bytes([b | (128 if n else 0)])
            if not n: return o
    def field(self, f, v): return self.var(f << 3) + self.var(v) if isinstance(v, int) else self.var(f << 3 | 2) + self.var(len(v)) + v
    def send(self, s, m): s.sendall(self.var(len(m)) + m)
    def read(self, s):
        f = s.makefile('rb', buffering=0); one = lambda: f.read(1)[0]
        def var(get):
            n = sh = 0
            while True:
                x = get(); n |= (x & 127) << sh; sh += 7
                if x < 128: return n
        try: b = io.BytesIO(f.read(var(one)))
        except IndexError: raise EOFError('closed')
        r = {}; get = lambda: b.read(1)[0]
        while b.tell() < len(b.getvalue()): t = var(get); r[t >> 3] = var(get) if t & 7 == 0 else b.read(var(get))
        return r
    def pairing(self, s):
        ok = lambda m: self.send(s, self.field(1, 2) + self.field(2, 200) + m)
        for got, answer in ((10, 11), (20, 20), (30, 31)): assert got in self.read(s); ok(self.field(answer, b''))
        mod = lambda pem: bytes.fromhex(subprocess.run(['openssl', 'x509', '-noout', '-modulus', '-in', str(pem)], check=True, capture_output=True, text=True).stdout.strip().split('=')[1])
        h = lambda nonce: hashlib.sha256(mod(LOG / 'tv.pem') + b'\1\0\1' + mod(SHOTS / 'tv.crt') + b'\1\0\1' + nonce).digest()
        nonce = b'\x3a\xf7'; self.code = (h(nonce)[:1] + nonce).hex().upper()
        m = self.read(s); good = m[40][2:] == h(nonce); self.log.append(('secret', good))
        if good: ok(self.field(41, b''))
    def remote(self, s):
        self.send(s, self.field(1, self.field(1, 622))); assert 1 in self.read(s)
        self.send(s, self.field(2, b'')); assert 2 in self.read(s)
        self.send(s, self.field(8, self.field(1, 300))); assert self.read(s)[9] == self.field(1, 300)
        self.send(s, self.field(40, self.field(1, int(self.on))))
        while True:
            m = self.read(s)
            if 10 in m: self.on = True; self.log.append('power')
            if 90 in m: self.log.append(m[90][2:].decode()); threading.Timer(5, lambda: setattr(self, 'takes', True)).start()


tvset = FakeTv()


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
            elif e == 'setFeedback' and c in self.info:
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
    t = time.time(); await asyncio.sleep(3); still = d.images(t); check('nothing moves by itself', all(m['context'][0] == 't' for m in still) and len(still) <= 6, f'{len(still)} pictures in 3 s: ' + ' '.join(m['context'] for m in still))
    for c, n in (('k1', 'pause'), ('k4', 'shuffle'), ('k5', 'repeat'), ('k5', 'repeat-one'), ('k2', 'next'), ('k0', 'previous')):
        t = time.time(); await d.press(c); await asyncio.sleep(1.2); im = d.images(t, [c])
        frames = [Image.open(io.BytesIO(base64.b64decode(m['payload']['image'].split(',', 1)[1]))).convert('RGB').resize((KEY, KEY)) for m in im]
        row = Image.new('RGB', (KEY * max(1, len(frames)), KEY))
        for i, f in enumerate(frames): row.paste(f, (i * KEY, 0))
        row.save(SHOTS / f'move-{n}.png'); check(f'{n} moves after a press', 3 <= len(im) <= 16, f'{len(im)} pictures, the first after {(im[0]["t"] - t) * 1000 if im else 0:.0f} ms')
    d.shot('keys-after'); await d.press('k1'); await asyncio.sleep(.5)


async def blocks(d):
    """The music page of a large deck: the title with a text of its own on each key, and rows of keys in one frame."""
    B = lambda place: {'look': 'border', 'moves': True, 'block': 'on', 'blockAt': place}
    await d.clear()
    for i in range(9): await d.add(f'c{i}', 'cover', i % 3, i // 3, {'coverSize': '3'})
    for i in range(3): await d.add(f't{i}', 'title', 3 + i, 1, {'look': 'border'})
    for i, c in enumerate(('previous', 'playPause', 'next')): await d.add(f'p{i}', 'playback', 3 + i, 2, {'look': 'border', 'moves': True, 'block': 'on', 'command': c})
    for i, (a, col, row) in enumerate([('window', 7, 0), ('sleep', 8, 0)]): await d.add(f'w{i}', a, col, row, B(f'{i + 1},0,3,1@{col},{row}'))
    for i, a in enumerate(('like', 'shuffle', 'repeat')): await d.add(f's{i}', a, 6 + i, 2, {'look': 'border', 'moves': True, 'block': 'b'})
    await d.add('q', 'queue', 6, 1, {'look': 'border', 'moves': True}); await asyncio.sleep(1.5); d.shot('blocks')
    edge = lambda c, x, y: d.keys[c].getpixel((x, y))
    green = lambda p: p[1] > 180 and p[0] < 90
    check('one block: a rim on the outside only', green(edge('p0', 7, 72)) and not green(edge('p0', 137, 72)) and not green(edge('p1', 7, 72)) and green(edge('p2', 137, 72)) and all(green(edge(f'p{i}', 72, 7)) for i in range(3)))
    check('one block: another block beside it stays apart', green(edge('p2', 137, 72)) and green(edge('s0', 7, 72)))
    check('one block: the first of the row may be another plugin', not green(edge('w0', 7, 72)) and green(edge('w1', 137, 72)))
    for n in range(5):
        await d.press('p2'); await asyncio.sleep(1.4); d.shot(f'title-{n}', ['t0', 't1', 't2'])
    await d.tell('willDisappear', 'p2'); d.info.pop('p2'); d.keys.pop('p2'); await asyncio.sleep(.6); check('one block: closes when a key goes', green(edge('p1', 137, 72)))
    await d.clear()
    for i, c in enumerate(('a', 'b')): await d.add(c, 'lyrics', i, 0, {'lines': 'three', 'align': 'center', 'turn': 'auto', 'background': 'none', 'ring': 'app'}, 'layouts/lyrics.json')
    await asyncio.sleep(2.5)
    for n in range(6): d.strip(f'lyrics-wide{n}', ['a', 'b']); await asyncio.sleep(1.1)


async def lines(d):
    """Lyrics on two dials with only the line now and the next one."""
    await d.clear()
    for i, c in enumerate(('a', 'b')): await d.add(c, 'lyrics', i, 0, {'lines': 'two', 'align': 'center', 'turn': 'auto', 'background': 'none', 'ring': 'app'}, 'layouts/lyrics.json')
    await asyncio.sleep(2.5)
    for n in range(14): d.strip(f'lyrics-two{n}', ['a', 'b']); await asyncio.sleep(.7)
    async def put(c, **more): d.info[c][2] = d.info[c][2] | more; await d.tell('didReceiveSettings', c); await asyncio.sleep(.6)
    of = lambda c, n: d.info[c][2].get(n)
    await put('b', words=False); check('words off on the right dial is off on both', of('a', 'words') is False)
    await put('a', words=True); check('words on on the left dial is on on both', of('b', 'words') is True)
    await put('b', turn='volume', press1='next'); check('turning and pressing stay per dial', of('a', 'turn') == 'auto' and of('a', 'press1') is None)
    await d.clear()
    await d.add('a', 'lyrics', 0, 0, {'lines': 'all', 'turn': 'auto'}, 'layouts/lyrics.json'); await d.add('b', 'lyrics', 1, 0, {'lines': 'two', 'words': False}, 'layouts/lyrics.json'); await d.add('c', 'lyrics', 3, 0, {}, 'layouts/lyrics.json')
    await asyncio.sleep(1); await put('b', align='right'); check('only what you change is shared', of('a', 'align') == 'right' and of('a', 'lines') == 'all' and of('a', 'words') is None)
    check('a dial that stands apart is left alone', of('c', 'align') is None, d.info['c'][2])
    await d.tell('propertyInspectorDidAppear', 'b'); await asyncio.sleep(.6); check('the settings show what the dials show', of('b', 'lines') == 'all' and of('b', 'words') is None and of('b', 'align') == 'right', d.info['b'][2])
    LRC[:0] = [(3, 'Three is sung now'), (6, 'Six is sung now')]  # the next song looks its lyrics up again
    try:
        await d.clear(); await d.add('a', 'lyrics', 0, 0, {'lines': 'two', 'words': False, 'background': 'none'}, 'layouts/lyrics.json'); await d.add('n', 'playback', 8, 1, {'command': 'next'}); await asyncio.sleep(1)
        while True:
            await d.press('n'); t = time.time(); await asyncio.sleep(.6)
            if SONGS[song()][0] != NOTIME: break
        await asyncio.sleep(7); moves = [m['t'] - t - 6 for m in d.sent if m['event'] == 'setFeedback' and m['context'] == 'a' and 'canvas' in m['payload'] and 5 < m['t'] - t < 7]
        check('a whole line stands there when it starts', moves and -.7 < moves[0] and moves[-1] < .05, moves and (round(moves[0], 2), round(moves[-1], 2)))
    finally: del LRC[:2]


async def closed(d):
    """Lyrics moved by hand; and with Spotify closed every key starts it, on the screen chosen for one of them."""
    await d.clear()
    for i, c in enumerate(('a', 'b')): await d.add(c, 'lyrics', i, 0, {'lines': 'two', 'align': 'center', 'turn': 'auto', 'background': 'none'}, 'layouts/lyrics.json')
    await d.add('n', 'playback', 8, 1, {'command': 'next'})
    if SONGS[song()][0] == NOTIME: await d.press('n')
    await asyncio.sleep(3); await d.tell('dialDown', 'a'); await d.turn('a', 2, True); await asyncio.sleep(.4); d.strip('shift', ['a', 'b']); await d.tell('dialUp', 'a')
    kept = [f for f in LOG.glob('lyrics-shift.json')]; check('the lyrics are moved and remembered', kept and list(json.loads(kept[0].read_text('utf-8')).values()) == [.5], kept)
    await d.tell('dialDown', 'a'); await d.turn('a', -2, True); await d.tell('dialUp', 'a')
    keys = {'c': ('cover', {'coverSize': '1', 'winMonitor': 'x', 'winMonitorName': 'EDGE'}), 't': ('title', {}), 's': ('shuffle', {}), 'r': ('repeat', {}), 'k': ('like', {}), 'z': ('sleep', {}), 'v': ('volume', {'command': 'volumeUp'}), 'p': ('playback', {'command': 'next'}), 'o': ('collection', {'uri': 'liked'})}
    for i, (c, (a, st)) in enumerate(keys.items()): await d.add(c, a, i, 1, st)
    log = lambda: (LOG / 'plugin.log').read_text('utf-8', 'replace').count("launch on 'EDGE'")
    OFF.touch(); await asyncio.sleep(1.5)
    try:
        for c in ['s', 'r', 'k', 'z', 'v', 'p', 'o']: n = log(); await d.press(c); await asyncio.sleep(.8); check(f'{keys[c][0]} starts Spotify', log() == n + 1, log() - n)
        # These wait for Spotify to play: one at a time.
        for c in ('c', 't'): n = log(); await d.press(c); await asyncio.sleep(13); check(f'{keys[c][0]} starts Spotify', log() == n + 1, log() - n)
    finally: OFF.unlink()


async def queue(d):
    """The queue on a dial: the next three songs; turning moves on, a click plays the one on top."""
    await d.clear()
    for c, x, s in (('a', 0, {}), ('b', 1, {'show': 'wheel'}), ('l', 2, {'lines': 'two', 'align': 'center', 'background': 'none'})): await d.add(c, 'lyrics' if c == 'l' else 'queue', x, 0, s, 'layouts/lyrics.json' if c == 'l' else 'layouts/browse.json')
    await asyncio.sleep(3); s = song(); d.strip('queue', ['a', 'b', 'l']); pic = lambda: d.dials['a']['items']['canvas']['value']; first = pic()
    im = Image.open(SHOTS / 'queue.png').crop((0, 0, 400, 200)).convert('RGB'); green = lambda p: p[1] > 150 and p[0] < 60 and p[2] < 120
    rim = max(x for x in range(60) if green(im.getpixel((x, 100)))); top = max(y for y in range(40) if green(im.getpixel((200, y)))); low = min(y for y in range(150, 200) if green(im.getpixel((200, y))))
    calm = lambda p: max(p) < 95 and p[1] >= p[0]
    check('nothing touches the rim', all(calm(im.getpixel((x, y))) for x in range(rim + 5, rim + 14) for y in range(top + 6, low - 6)) and all(calm(im.getpixel((x, y))) for x in range(rim + 8, 380) for y in [*range(top + 4, top + 10), *range(low - 9, low - 4)]), (rim, top, low))
    await d.turn('a', 1); await asyncio.sleep(.6); check('turning moves the list on', pic() != first); d.strip('queue-turned', ['a', 'b', 'l'])
    await d.press('a'); await asyncio.sleep(3); d.strip('queue-played', ['a', 'b', 'l']); check('a click plays the one on top', song() != s, song())
    t = time.time(); await asyncio.sleep(2.5); moved = [m for m in d.sent if m['t'] > t and m['event'] == 'setFeedback' and m.get('context') == 'l' and 'canvas' in m.get('payload', {})]
    check('the words do not fill one by one', len(moved) < 40, len(moved))


async def facts(d):
    """The year and more on the bottom row of the cover; and lyrics without timing stand still."""
    global NOFACTS; NOFACTS = True
    await d.clear(); cs = [f'c{x}{y}' for y in range(3) for x in range(3)]
    for c in cs: await d.add(c, 'cover', int(c[1]), int(c[2]), {'coverSize': '3', 'facts': True})
    dark = lambda c, y: sum(sum(p) for p in d.keys[c].crop((4, y, 20, y + 6)).getdata()) / 96
    await asyncio.sleep(3); d.shot('facts-none', cs); NOFACTS = False; words = sum(min(p) > 235 for p in d.keys['c12'].crop((0, 90, 144, 144)).getdata())
    check('no words, no shadow', words == 0 and dark('c12', 134) > dark('c12', 4) * .6, (words, dark('c12', 4), dark('c12', 134)))
    await d.add('n', 'playback', 4, 2, {'command': 'next'})
    await d.press('n')
    for i in range(3): await d.add(f't{i}', 'title', 3 + i, 1, {'look': 'border'})
    await d.add('l', 'lyrics', 0, 0, {'lines': 'two', 'align': 'center', 'background': 'none'}, 'layouts/lyrics.json')
    white = lambda c: sum(min(p) > 235 for p in d.keys[c].crop((0, 70, 144, 140)).getdata())
    for _ in range(24): # one artist a second is looked up
        await asyncio.sleep(.5)
        if white('c12') > 150 and white('c22') > 150: break
    d.shot('facts', cs + ['t0', 't1', 't2'])
    f4 = ['fa', 'fb', 'fc', 'fd']
    for i, c in enumerate(f4): await d.add(c, 'cover', 10 + i % 2, i // 2, {'coverSize': '2', 'facts': True, 'frame': True})
    for i, c in enumerate(('na', 'nb', 'nc', 'nd')): await d.add(c, 'cover', 14 + i % 2, i // 2, {'coverSize': '2', 'facts': True, 'frame': True, 'rim': 'off'})
    await asyncio.sleep(1.5); d.shot('frame', f4 + ['na', 'nb', 'nc', 'nd']); g = lambda c, x, y: (lambda p: p[1] > 180 and p[0] < 90)(d.keys[c].getpixel((x, y)))
    check('one rim around the four keys', g('fa', 6, 72) and g('fa', 72, 6) and not g('fa', 138, 72) and not g('fa', 72, 138) and g('fd', 138, 72) and g('fd', 72, 138) and not g('na', 6, 72))
    px = [d.keys['fa'].getpixel((x, 72)) for x in range(14)]; check('the green is the same up to its edge', all(p == (30, 215, 96) for p in px[:9]) and px[11][1] < 190, px)
    logo = lambda c, x: sum(min(p) > 200 for p in d.keys[c].crop((x, 16, x + 40, 56)).getdata()); check('the logo is in the top left', logo('fa', 16) > 150 and logo('fb', 88) < 150, (logo('fa', 16), logo('fb', 88)))
    white = lambda c: sum(min(p) > 235 for p in d.keys[c].crop((0, 70, 144, 140)).getdata()); check('about the song on the bottom row', all(white(f'c{x}2') > 150 for x in range(3)), [white(f'c{x}2') for x in range(3)])
    for _ in range(8):
        if SONGS[song()][0] == NOTIME: break
        await d.press('n'); await asyncio.sleep(1.2)
    await asyncio.sleep(1.5); d.strip('no-timing', ['l']); t = time.time(); await asyncio.sleep(4)
    check('lyrics without timing stand still', not [m for m in d.sent if m['t'] > t and m['event'] == 'setFeedback' and 'canvas' in m.get('payload', {})])
    await d.turn('l', 1); await asyncio.sleep(.6); d.strip('no-timing-turned', ['l'])


async def infos(d):
    """What you put where on the cover, and below the title on the dial and the keys."""
    said = subprocess.run([OUT / 'bin/StanSpotify.exe', '--title', 'You Spin Me Round (Like A Record) [Official 4K Video]|Hello (Official Music Video)|Praise The Lord (Da Shine) (feat. Skepta)|Song [Remastered] (Audio)|You & Me (With You)|Video Killed The Radio Star'], capture_output=True, text=True).stdout.splitlines()
    said = [x.split(' => ')[1] for x in said]; check('titles without what is no title', said == ['You Spin Me Round (Like A Record)', 'Hello', 'Praise The Lord (Da Shine)', 'Song', 'You & Me (With You)', 'Video Killed The Radio Star'], said)
    await d.clear(); cs = [f'c{x}{y}' for y in range(3) for x in range(3)]; two = [f'd{x}{y}' for y in range(2) for x in range(2)]
    mine = {'0,0': {'big': 'title', 'small': 'artist', 'at': 'top'}, '2,0': {'big': 'year', 'small': 'none', 'at': 'top'}, '1,1': {'big': 'genre', 'small': 'album', 'at': 'middle'}, '2,2': {'big': 'country', 'small': 'since', 'at': 'bottom'}}
    for c in cs: await d.add(c, 'cover', int(c[1]), int(c[2]), {'coverSize': '3', 'facts': True, 'frame': True, 'info': mine})
    for c in two: await d.add(c, 'cover', 4 + int(c[1]), int(c[2]), {'coverSize': '2', 'facts': True, 'frame': True, 'info': {'0,0': {'big': 'title', 'small': 'ago', 'at': 'top'}}})
    for i in range(3): await d.add(f't{i}', 'title', 4 + i, 3, {'look': 'border'})
    await d.add('p', 'player', 0, 0, {'look': 'player'}, 'layouts/player.json'); await asyncio.sleep(3)
    for _ in range(30): # one artist a second is looked up
        if sum(min(p) > 235 for p in d.keys['c22'].crop((14, 80, 130, 130)).getdata()) > 80: break
        await asyncio.sleep(.5)
    line = lambda: d.dials['p']['items']['artist']['value']
    check('below the title only the artist', line().startswith(SONGS[song()][1].split(';')[0]) and '19' not in line(), line()); d.shot('infos', cs + two + ['t0', 't1', 't2'])
    white = lambda c, y0, y1: sum(min(p) > 235 for p in d.keys[c].crop((14, y0, 130, y1)).getdata())
    check('only what you chose is on the cover', white('c20', 14, 60) > 80 and white('c22', 80, 130) > 80, (white('c20', 14, 60), white('c22', 80, 130)))
    d.info['p'][2]['below'] = 'artistYear'; await d.tell('didReceiveSettings', 'p', settings=d.info['p'][2]); await asyncio.sleep(1); check('with the year when you ask for it', line().endswith('1982'), line())
    d.info['p'][2]['below'] = 'none'; await d.tell('didReceiveSettings', 'p', settings=d.info['p'][2]); await asyncio.sleep(1); check('or nothing', line() == '', line())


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


async def bold(d):
    """Every dial in the Bold look: one picture, that moves only while something changes."""
    await d.clear(); b = {'dialLook': 'bold'}; volume[0] = 65
    def save(name, cs):
        im = Image.new('RGB', (400 * len(cs), 200))
        for i, c in enumerate(cs):
            v = d.dials.get(c, {}).get('items', {}).get('canvas', {}).get('value')
            check(f'{c} has the Bold look', v and d.dials[c]['layout'] == 'layouts/bold.json')
            if v: im.paste(Image.open(io.BytesIO(base64.b64decode(v.split(',', 1)[1]))).convert('RGB').resize((400, 200)), (400 * i, 0))
        im.save(SHOTS / (name + '.png'))
    all_ = [('v', 'volume', {}), ('vs', 'volume', {'volumeOf': 'spotify'}), ('p', 'playlists', {}), ('pl', 'player', {}), ('ly', 'lyrics', {'lines': 'three', 'align': 'center', 'turn': 'auto'}), ('q', 'queue', {}), ('se', 'search', {}), ('dv', 'device', {}), ('co', 'collection', {})]
    for i, (c, a, st) in enumerate(all_): await d.add(c, a, i, 0, st | b, 'layouts/volume.json')
    cs = [c for c, _, _ in all_]; await asyncio.sleep(4); save('bold-1', cs)
    since = time.time(); await asyncio.sleep(3)
    still = {c: sum(m['event'] == 'setFeedback' and m.get('context') == c and m['t'] >= since for m in d.sent) for c in cs}; check('nothing keeps drawing', max(still.values()) <= 24, still)
    for c in cs: await d.turn(c, 2)
    await asyncio.sleep(.7); save('bold-2', cs); await asyncio.sleep(2)
    await d.clear(); marks = ['ring', 'badge', 'dot', 'check', 'artist', 'logo', 'off']
    for i, m in enumerate(marks): await d.add('m' + m, 'player', i, 0, {'likedMark': m, 'boldPlay': 'green' if m == 'artist' else '', 'boldLogo': 'off' if m == 'off' else 'green' if m == 'ring' else ''} | b, 'layouts/volume.json')
    await asyncio.sleep(4); save('bold-marks', ['m' + m for m in marks]); await d.clear()
    for i, (c, a, st) in enumerate(all_): await d.add(c, a, i, 0, st | b, 'layouts/volume.json')
    await d.clear()
    for i in range(2): await d.add(f'ly{i}', 'lyrics', i, 0, {'lines': 'two', 'align': 'center', 'turn': 'auto'} | b | ({'dialColor': 'less'} if i else {}), 'layouts/volume.json')
    await asyncio.sleep(3); save('bold-wide', ['ly0', 'ly1']); im = Image.open(SHOTS / 'bold-wide.png')
    check('two lyrics dials are one panel', all(sum(abs(p - q) for p, q in zip(im.getpixel((399, y)), im.getpixel((400, y)))) < 24 and max(im.getpixel((399, y))) > 25 for y in range(20, 181, 20))); await d.clear()
    for i, (c, a, st) in enumerate(all_): await d.add(c, a, i, 0, st | b, 'layouts/volume.json')
    for i, n in enumerate((True, False, 'next', 'song', 'none')): await d.add(f'n{i}', 'volume', i, 1, {'volumeOf': 'spotify', 'showNext': n} | b, 'layouts/volume.json')
    await asyncio.sleep(1.5); save('bold-above', [f'n{i}' for i in range(5)]); pic = lambda i: d.dials[f'n{i}']['items']['canvas']['value']
    check('above the volume: next song, song or nothing', pic(0) == pic(2) and pic(1) == pic(3) and len({pic(2), pic(3), pic(4)}) == 3 and d.info['n1'][2]['showNext'] == 'song')
    OFF.touch(); await asyncio.sleep(2.5)
    try: save('bold-3', cs)
    finally: OFF.unlink()


async def sonos(d):
    """Spotify plays on Sonos: it refuses the volume, so its own slider goes, per 10%."""
    await d.clear(); restricted[0] = True; volume[0] = 30 # it was much louder where it played before
    slid = lambda: [int(l.split()[-1]) for l in (LOG / 'plugin.log').read_text('utf-8', 'replace').splitlines() if 'fake: slider' in l]
    n = len(slid()); await d.add('v', 'volume', 0, 0, {'volumeOf': 'spotify', 'volumeStep': 5}, 'layouts/volume.json'); await asyncio.sleep(2)
    await d.turn('v', 1); await asyncio.sleep(1); check('the volume from before the move is never used', slid()[n:] == [], slid()[n:]); await asyncio.sleep(1.5)
    await d.turn('v', 2); await asyncio.sleep(.6); check('on Sonos the slider of Spotify goes up', slid()[n:][-1:] == [40], slid()[n:]); volume[0] = 40; await asyncio.sleep(2.2)
    k = len(slid()); await d.turn('v', 1); await asyncio.sleep(.3); check('half a step waits', len(slid()) == k); await d.turn('v', 1); await asyncio.sleep(.6); check('and adds up', slid()[k:] == [50], slid()[k:])
    await d.turn('v', -2); await asyncio.sleep(.6); check('down', slid()[-1] == 40, slid()[-3:]); await d.press('v'); await asyncio.sleep(.6); check('mute', slid()[-1] == 0); await d.press('v'); await asyncio.sleep(.6); check('and back', slid()[-1] == 40, slid()[-3:])
    # With Sonos Control beside it: straight to the speakers, with its own step.
    said, level, rest, there = [], [20], {}, {}
    def serve():
        k = ctypes.windll.kernel32; k.CreateNamedPipeW.restype = ctypes.c_void_p
        while level:
            h = k.CreateNamedPipeW(rf'\\.\pipe\StanRemote.sonos-test{os.getpid()}', 3, 0, 255, 4096, 4096, 0, None)
            k.ConnectNamedPipe(ctypes.c_void_p(h), None); b = ctypes.create_string_buffer(4096); n = ctypes.c_ulong()
            if k.ReadFile(ctypes.c_void_p(h), b, 4096, ctypes.byref(n), None) and n.value and level:
                q = json.loads(b.raw[:n.value].decode('utf-8-sig')); said.append(q); level[0] += q.get('by', 0)
                r = (json.dumps(rest if q['cmd'] == 'song' else {'volume': level[0], 'muted': False} | there) + '\n').encode(); k.WriteFile(ctypes.c_void_p(h), r, len(r), ctypes.byref(n), None); k.FlushFileBuffers(ctypes.c_void_p(h))
            k.DisconnectNamedPipe(ctypes.c_void_p(h)); k.CloseHandle(ctypes.c_void_p(h))
    threading.Thread(target=serve, daemon=True).start(); await asyncio.sleep(4); k = len(slid())
    await d.turn('v', 2); await asyncio.sleep(1); check('with Sonos Control: 2% per step on the speakers', level[0] == 24 and len(slid()) == k, (level, said[-3:]))
    await d.add('w', 'volume', 1, 0, {'volumeOf': 'spotify', 'volumeStep': 5, 'sonosStep': '1'}, 'layouts/volume.json'); await asyncio.sleep(1); await d.turn('w', -3); await asyncio.sleep(1); check('or 1%', level[0] == 21, level)
    # Paused on the speakers, which stay linked to Spotify, while the music plays on this PC.
    there.update(connect=True, playing=False); restricted[0] = False; volume[0] = 60; await asyncio.sleep(4); await d.turn('w', -2); await asyncio.sleep(1.5); check('paused on Sonos: the dial is for this PC', (level[0], volume[0]) == (21, 50), (level, volume))
    there.update(playing=True); await asyncio.sleep(9); await d.turn('w', 1); await asyncio.sleep(1); check('and for the speakers when they play', level[0] == 22, level); check('it says so', d.dials['w']['items']['below']['value'] == 'On Sonos', d.dials['w']['items']['below'])
    await d.add('pp', 'playback', 4, 0, {'command': 'playPause'}); there.update(playing=False); await d.press('pp'); await asyncio.sleep(4); await d.turn('w', 1); await asyncio.sleep(1); check('paused where you heard it last: still the speakers', (level[0], volume[0]) == (23, 50), (level, volume))
    await d.press('pp'); await asyncio.sleep(1); await d.turn('w', 1); await asyncio.sleep(1); check('it plays here: this PC at once', (level[0], volume[0]) == (23, 55), (level, volume))
    await d.press('pp'); await asyncio.sleep(4); await d.turn('w', 1); await asyncio.sleep(1); check('paused here: never the quiet speakers', (level[0], volume[0]) == (23, 60), (level, volume)); await d.press('pp'); await asyncio.sleep(1); there.clear(); restricted[0] = True
    # Back to this PC: a key without a device of its own.
    here = lambda: [m for m in moved if m[0].startswith('/me/player') and 'volume' not in m[0]]
    await d.add('pc', 'device', 2, 0, {}); await d.add('pc2', 'device', 3, 0, {'deviceId': 'here'}); await asyncio.sleep(1); d.shot('here', ['pc', 'pc2'])
    named[:] = [{'id': 'phone', 'name': 'Phone', 'type': 'Smartphone', 'is_active': False}, {'id': 'other', 'name': 'Laptop', 'type': 'Computer', 'is_active': False}, {'id': 'mypc', 'name': os.environ['COMPUTERNAME'].lower(), 'type': 'Computer', 'is_active': False}]
    moved.clear(); await d.press('pc'); await asyncio.sleep(1.5); check('back to this PC, not another computer', here() == [('/me/player', {'device_ids': ['mypc']})], here())
    rest.update(songs=['spotify:track:a', 'spotify:track:b'], ms=61000); moved.clear(); said.clear(); await d.press('pc2'); await asyncio.sleep(1.5)
    check('songs of the speakers go on at the same place', [m[0] for m in here()] == ['/me/player/play?device_id=mypc'] and here()[0][1] == {'uris': rest['songs'], 'position_ms': 61000}, here()); check('and then the speakers are quiet', [q['cmd'] for q in said if q['cmd'] in ('song', 'quiet')] == ['song', 'quiet'], said)
    rest.clear(); keep = named.pop(); named.pop(); moved.clear(); await d.press('pc'); await asyncio.sleep(3); check('it waits until Spotify sees the PC', not here(), here()); named.append(keep); await asyncio.sleep(2.5); check('and then moves', len(here()) == 1, here())
    named.pop(); t = time.time(); await d.press('pc'); await asyncio.sleep(14); check('a PC that does not come: a warning', any(m['event'] == 'showAlert' and m['context'] == 'pc' for m in d.sent[-60:])); named.clear()
    d.strip('sonos', ['v', 'w']); restricted[0] = False; volume[0] = 65; level.clear(); await d.clear()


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


async def devices(d):
    """Play on Device: a TV Spotify does not name is found on the network, connected with a code, turned on and given the music."""
    await d.clear(); await d.add('t', 'device', 0, 0, {}, 'layouts/browse.json'); await d.add('k', 'device', 1, 0, {'deviceId': 'castid', 'deviceName': 'Living room'}); await asyncio.sleep(2)
    said = lambda: [m['payload']['tv'] for m in d.sent if m['event'] == 'sendToPropertyInspector' and 'tv' in m['payload']][-1]
    text = lambda k: d.dials['t']['items'][k]['value']
    async def tell(**p): await d.ws.send(json.dumps({'event': 'sendToPlugin', 'action': P + 'device', 'context': 't', 'payload': p})); await asyncio.sleep(1.5)
    await tell(cmd='devices'); check('the page names the TV', said()['list'] == [{'id': 'tvid', 'name': 'Living room', 'connected': False}], said())
    await d.turn('t', 1); await asyncio.sleep(.5); check('the dial lists what is on the network', (text('name'), text('position')) == ('Living room', 'On your network'), text('position')); d.strip('devices', ['t'])
    await d.press('t'); await asyncio.sleep(.8); check('not connected: it says so', text('position') == 'Connect it in the settings', text('position'))
    await tell(cmd='tvConnect', id='tvid'); check('the TV shows a code', said()['stage'] == 'code', said())
    await tell(cmd='tvCode', code='00AAAA'); check('a wrong code is refused', 'not right' in said()['message'] and not said()['list'][0]['connected'], said())
    await tell(cmd='tvConnect', id='tvid'); await tell(cmd='tvCode', code=tvset.code.lower()); check('the right code connects', said()['list'][0]['connected'], (said(), tvset.log))
    vault = lambda: 'StanSpotifyTest/GoogleTV' in subprocess.run(['cmdkey', '/list'], capture_output=True, text=True, errors='replace').stdout
    files = {f.name: f.read_bytes() for f in LOG.iterdir() if f.is_file()}; check('the key is only in Credential Manager', vault() and not any(b'PRIVATE' in b for b in files.values()) and set(json.loads(files['tv.json'])[0]) == {'id', 'name', 'address', 'fingerprint'}, list(files))
    await d.restart(); await asyncio.sleep(3); await tell(cmd='devices'); check('still connected after a restart', said()['list'][0]['connected'])
    await asyncio.sleep(1); await d.turn('t', 1); await d.press('t'); t = time.time(); await asyncio.sleep(1); d.strip('devices-opening', ['t']); check('it opens Spotify', text('position') == 'Opening Spotify…', text('position'))
    n = song(); await d.add('n', 'playback', 2, 0, {'command': 'next'}); await d.press('n'); await asyncio.sleep(.7); check('the rest goes on meanwhile', song() != n)
    while text('position') != 'Playing here' and time.time() - t < 25: await asyncio.sleep(.2)
    check('the music is there', (text('name'), text('position')) == ('Living room', 'Playing here'), f'{time.time() - t:.0f} s'); check('the TV was turned on first', [x for x in tvset.log if x in ('power', 'spotify://')] == ['power', 'spotify://'], tvset.log); d.shot('devices-key')
    tvset.log.clear(); await d.press('k'); await asyncio.sleep(5); check('a key with the Chromecast number opens it too', 'spotify://' in tvset.log and 'power' not in tvset.log, tvset.log)
    # A click for this PC, a double-click for the TV.
    named[:] = [{'id': 'mypc', 'name': os.environ['COMPUTERNAME'], 'type': 'Computer', 'is_active': False}]
    await d.add('two', 'device', 5, 0, {'device2Id': 'old', 'device2Name': 'Living room', 'look': 'border'}); await asyncio.sleep(1)
    to = lambda: [m[1]['device_ids'][0] for m in moved if m[0] == '/me/player']; tvset.log.clear(); moved.clear(); await d.press('two'); await asyncio.sleep(1.5); check('click: this PC only', (to(), tvset.log) == (['mypc'], []), (to(), tvset.log))
    moved.clear(); await d.press('two'); await d.press('two'); await asyncio.sleep(1.5); d.shot('device-two', ['two']); await asyncio.sleep(4); check('double-click: the TV only', 'spotify://' in tvset.log and to() == ['tvid'], (to(), tvset.log)); named.clear()
    await tell(cmd='tvForget', id='tvid'); check('it can be disconnected', not said()['list'][0]['connected'] and not vault())


async def main():
    shutil.rmtree(SHOTS, ignore_errors=True); SHOTS.mkdir(parents=True); shutil.rmtree(LOG, ignore_errors=True)
    if 'DECK_OUT' not in os.environ: shutil.copytree(ROOT / 'sdPlugin', OUT, dirs_exist_ok=True)
    pics = OUT / 'covers'; pics.mkdir(exist_ok=True)
    for i in range(3): cover(i).save(pics / f'{i + 1}.png')
    ThreadingHTTPServer.request_queue_size = 64 # several questions at once
    web = ThreadingHTTPServer(('127.0.0.1', 0), Web); threading.Thread(target=web.serve_forever, daemon=True).start()
    if 'devices' in sys.argv[1:] or len(sys.argv) < 2: tvset.start()
    d = Deck()
    async with websockets.serve(d.on, '127.0.0.1', 0, max_size=None) as srv:
        port = d.port = srv.sockets[0].getsockname()[1]
        env = os.environ | {'STANSPOTIFY_TEST_API': f'http://127.0.0.1:{web.server_port}', 'STANSPOTIFY_TEST_COVERS': str(pics), 'STANSPOTIFY_TEST_SONOS': f'sonos-test{os.getpid()}', 'STAN_DIALSTACK_PIPE': f'StanSpotifyTestStack{port}', 'STAN_COVER_PIPE': f'StanSpotifyTestCover{port}.'}
        if tvset.port: env |= {'STANSPOTIFY_TEST_TV': str(tvset.port), 'STANSPOTIFY_TEST_TVPAIR': str(tvset.pair), 'STANSPOTIFY_TEST_NEARBY': json.dumps([{'id': 'tvid', 'name': 'Living room', 'tv': True}])}
        start = lambda: subprocess.Popen([OUT / 'bin/StanSpotify.exe', '-port', str(port), '-pluginUUID', 'x', '-registerEvent', 'registerPlugin', '-info', '{}'], env=env)
        plugin = start()
        async def restart():
            nonlocal plugin
            plugin.kill(); plugin.wait(); d.ws = None; plugin = start()
            while d.ws is None: await asyncio.sleep(.1)
            await asyncio.sleep(1)
            for c in list(d.info): await d.tell('willAppear', c)
        d.restart = restart
        try:
            while d.ws is None: await asyncio.sleep(.1)
            await asyncio.sleep(1)
            if sys.argv[1:2] == ['record']: await record(d, sys.argv[2])
            else:
                for part in (covers, keys, blocks, lines, closed, queue, facts, infos, looks, dials, bold, sonos, away, lend, devices):
                    if len(sys.argv) < 2 or part.__name__ in sys.argv[1:]: await part(d)
        finally: plugin.kill()
    log = (LOG / 'plugin.log').read_text('utf-8', 'replace') if (LOG / 'plugin.log').exists() else ''
    bad = [l for l in log.splitlines() if 'error' in l.lower() or 'picture:' in l or 'cover:' in l]
    check('no errors in the log', not bad, bad[:5]); print(len(asked), 'requests to Spotify:', {p: sum(x == p for x in asked) for p in dict.fromkeys(asked)})
    sys.exit(0 if all(checks) else 1)

if __name__ == '__main__': asyncio.run(main())
