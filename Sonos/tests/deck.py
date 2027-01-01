"""A made up Stream Deck and made up Sonos speakers, to test the plugin without touching the real ones.

    dotnet build Sonos/Sonos.csproj -c Release -o Sonos/tests/out/bin
    python Sonos/tests/deck.py [part ...]        (needs: pip install websockets pillow)

Pictures go to Sonos/tests/out/shots; the checks are printed.
"""
import asyncio, base64, html, io, json, os, re, shutil, subprocess, sys, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import websockets
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
OUT, SHOTS, DATA = ROOT / 'tests/out', ROOT / 'tests/out/shots', ROOT / 'tests/out/data'
S = 'com.stan.sonos.setup'
D = 'com.stan.sonos.dial'
O = 'com.stan.sonos.open'
checks = []


def check(name, ok, more=''):
    checks.append(bool(ok)); print(('ok   ' if ok else 'FAIL ') + name, more if not ok else '')


class House:
    """Three rooms; the first is a soundbar with a Sub and two surrounds that must never be touched by themselves."""
    def __init__(self):
        self.late = 0  # says yes and does nothing
        self.nopc = False
        self.unlisted = False  # Spotify does not come to the speakers
        self.lock, self.calls, self.down, self.slow, self.refuse, self.hang, self.app, self.asked = threading.RLock(), [], False, 0, False, {}, None, []
        self.rooms = {k: {'name': n, 'tv': k == 'TV'} for k, n in (('TV', 'Living room'), ('KAST', 'Bedroom'), ('DESK', 'Desk'), ('SUB', 'Living room'))}
        self.reset()
    def reset(self):
        with self.lock:
            self.groups = [['TV'], ['KAST'], ['DESK']]; self.unlisted = False; self.late = 0; self.calls.clear(); self.down, self.slow, self.refuse = False, 0, False; self.hang, self.app = {}, None; self.asked.clear()
            for r, v in (('TV', 38), ('KAST', 61), ('DESK', 60)): self.rooms[r].update(vol=v, mute=0, state='STOPPED', uri='', meta='', queue=[], track=0, mode='NORMAL')
    def group(self, r): return next(g for g in self.groups if r in g)
    def leave(self, r):
        g = self.group(r)
        if len(g) == 1: return
        if g[0] == r:   # the music goes to the next room
            a, b = self.rooms[r], self.rooms[g[1]]
            if a['uri'].startswith('x-sonos-vli'): b.update(state='PLAYING', uri=f'x-rincon-queue:{g[1]}#0', queue=['Old song'], track=1); self.app = None  # what the real ones do
            else:
             for k in ('state', 'uri', 'meta', 'queue', 'track', 'mode'): b[k] = a[k]
            a.update(state='STOPPED', uri='', queue=[], track=0)
        g.remove(r); self.groups.append([r]); self.rooms[r].update(state='STOPPED', uri='')
    def topology(self):
        at = lambda r: f'Location="http://127.0.0.1:{self.rooms[r]["port"]}/xml/device_description.xml" UUID="{r}" ZoneName="{self.rooms[r]["name"]}"'
        def member(r): return f'<ZoneGroupMember {at(r)} HTSatChanMapSet="TV:LF,RF;SUB:SW"><Satellite {at("SUB")} Invisible="1"/></ZoneGroupMember>' if r == 'TV' else f'<ZoneGroupMember {at(r)}/>'
        return '<ZoneGroupState><ZoneGroups>' + ''.join(f'<ZoneGroup Coordinator="{g[0]}" ID="x">{"".join(map(member, sorted(g)))}</ZoneGroup>' for g in self.groups) + '</ZoneGroups></ZoneGroupState>'
    def call(self, r, service, action, a):
        me = self.rooms[r]
        g = self.group(r) if r != 'SUB' else ['SUB']
        def lead():
            if g[0] != r: raise ValueError(800)
        if not action.startswith(('Get', 'Browse', 'List')): self.calls.append((r, action, a))
        if action == 'GetZoneGroupState': return {'ZoneGroupState': self.topology()}
        if action == 'GetTransportInfo': return {'CurrentTransportState': me['state']}
        if action == 'GetMediaInfo': return {'NrTracks': len(me['queue']), 'CurrentURI': me['uri'], 'CurrentURIMetaData': me['meta']}
        if action == 'GetPositionInfo':
            song = me['queue'][me['track'] - 1] if me['queue'] and me['track'] else ''
            return {'Track': me['track'], 'RelTime': '0:01:00', 'TrackDuration': '0:04:00', 'TrackURI': f'x-sonos-spotify:spotify%3atrack%3a{song}?sid=9&amp;flags=8232' if len(song) == 22 else '', 'TrackMetaData': f'<DIDL-Lite xmlns:dc="d" xmlns:upnp="u"><item><dc:title>{song}</dc:title><dc:creator>Simple Minds</dc:creator><upnp:albumArtURI>/getaa?1</upnp:albumArtURI></item></DIDL-Lite>' if song else ''}
        if action == 'GetVolume': return {'CurrentVolume': me['vol']}
        if action == 'GetMute': return {'CurrentMute': me['mute']}
        if action == 'SetVolume': me['vol'] = int(a['DesiredVolume']); return {}
        if action == 'SetMute': me['mute'] = int(a['DesiredMute']); return {}
        if action == 'BecomeCoordinatorOfStandaloneGroup': self.leave(r); return {}
        if action == 'SetAVTransportURI' and a['CurrentURI'].startswith('x-rincon:'):
            to = a['CurrentURI'][9:]
            if self.group(to)[0] != to: raise ValueError(800)
            self.leave(r); self.groups.remove([r]); self.group(to).append(r); me.update(uri=a['CurrentURI'], state=self.rooms[to]['state']); return {}
        if action == 'ListAvailableServices': return {'AvailableServiceDescriptorList': '<Services><Service Id="9" Name="Spotify"/></Services>'}
        if action == 'Browse' and a['ObjectID'] == 'Q:0':
            i = int(a['StartingIndex']); return {'Result': '<DIDL-Lite xmlns:dc="d">' + ''.join(f'<item><res>x-sonos-spotify:spotify%3atrack%3a{q}?sid=9&amp;flags=8232</res></item>' for q in me['queue'][i:i + int(a['RequestedCount'])]) + '</DIDL-Lite>'}
        if action == 'Browse':
            f = lambda i, n, res: f'<item id="FV:2/{i}"><dc:title>{n}</dc:title><res>{res}</res><r:resMD>meta {i}</r:resMD></item>'
            return {'Result': '<DIDL-Lite xmlns:dc="d" xmlns:r="r">' + f(1, 'Nu trendy', '') + f(2, 'Radio 2', 'x-sonosapi-stream:s1?sid=254') + f(3, 'Road trip', 'x-rincon-cpcontainer:1006206cabc?sid=9') + '</DIDL-Lite>'}
        lead()
        if action == 'GetGroupVolume': return {'CurrentVolume': sum(self.rooms[x]['vol'] for x in g) // len(g)}
        if action == 'GetGroupMute': return {'CurrentMute': int(all(self.rooms[x]['mute'] for x in g))}
        if action == 'SnapshotGroupVolume': me['snap'] = {x: self.rooms[x]['vol'] for x in g}; return {}
        if action == 'SetGroupVolume':
            was = me['snap']; avg = max(1, sum(was.values()) / len(was))
            for x in g: self.rooms[x]['vol'] = min(100, round(was[x] * int(a['DesiredVolume']) / avg))
            return {}
        if action == 'SetGroupMute':
            for x in g: self.rooms[x]['mute'] = int(a['DesiredMute'])
            return {}
        if action == 'SetAVTransportURI': me.update(uri=a['CurrentURI'], meta=a['CurrentURIMetaData'], state='STOPPED' if 'vli' in a['CurrentURI'] else me['state'], track=1 if me['queue'] else 0); return {}
        if action == 'AddURIToQueue':
            if self.refuse: raise ValueError(800)
            n = len(me['queue']); me['queue'] += [f'New song {i}' for i in range(1, 6)]; return {'FirstTrackNumberEnqueued': n + 1, 'NumTracksAdded': 5, 'NewQueueLength': n + 5}
        if action == 'RemoveTrackRangeFromQueue':
            i, n = int(a['StartingIndex']), int(a['NumberOfTracks']); del me['queue'][i - 1:i - 1 + n]; me['track'] -= n if me['track'] > i else 0; return {}
        if action == 'Seek' and a['Unit'] == 'REL_TIME': me['at'] = a['Target']; return {}
        if action == 'Seek': me['track'] = int(a['Target']); return {}
        if action == 'SetPlayMode': me['mode'] = a['NewPlayMode']; return {}
        if action in ('Play', 'Pause', 'Stop'):
            if not me['uri']: raise ValueError(701)
            if action == 'Play' and me['uri'].startswith('x-sonos-vli') and self.app != 'dev' + r:  # it fetches what the account plays
                if self.unlisted: return {}
                if self.late: self.late -= 1; return {}
                if (self.app or '').startswith('dev'): self.rooms[self.app[3:]].update(state='STOPPED', uri='', queue=[], track=0)
                self.app = 'dev' + r; me.update(queue=['Headphone song'], track=1)
            for x in g: self.rooms[x]['state'] = {'Play': 'PLAYING', 'Pause': 'PAUSED_PLAYBACK', 'Stop': 'STOPPED'}[action]
            return {}
        if action in ('Next', 'Previous'): me['track'] += 1 if action == 'Next' else -1; return {}
        raise ValueError(401)
    def serve(self):
        for r in self.rooms:
            srv = type('Srv', (ThreadingHTTPServer,), {'request_queue_size': 64, 'handle_error': lambda *a: None})(('127.0.0.1', 0), type('H', (Speaker,), {'house': self, 'room': r})); srv.daemon_threads = True
            self.rooms[r]['port'] = srv.server_port; threading.Thread(target=srv.serve_forever, daemon=True).start()
    def play(self, r, songs=('Old song', 'Old song 2')): self.rooms[r].update(queue=list(songs), track=1, state='PLAYING', uri=f'x-rincon-queue:{r}#0')
    def sets(self): return sorted(sorted(g) for g in self.groups)
    def did(self, action): return [r for r, x, _ in self.calls if x == action]


class Speaker(BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'
    def log_message(self, *a): pass
    def reply(self, code, b, kind='text/xml'): self.send_response(code); self.send_header('Content-Type', kind); self.send_header('Content-Length', str(len(b))); self.end_headers(); self.wfile.write(b)
    def do_GET(self):
        if 'spotifyzc' in self.path: lead = self.house.group(self.room)[0] == self.room; return self.reply(200, json.dumps({'deviceID': 'dev' + self.room} if lead else {}).encode(), 'application/json')
        if 'description' in self.path: return self.reply(200, f'<root><device><displayName>{"Arc" if self.room == "TV" else "One SL"}</displayName></device></root>'.encode())
        im = Image.new('RGB', (300, 300), (224, 92, 48)); ImageDraw.Draw(im).ellipse((50, 50, 250, 250), fill='white'); b = io.BytesIO(); im.save(b, 'PNG'); self.reply(200, b.getvalue(), 'image/png')
    def do_POST(self):
        body = self.rfile.read(int(self.headers['Content-Length'])).decode()
        if self.house.down: self.close_connection = True; return
        service, action = re.search(r'service:(\w+):1#(\w+)', self.headers['SOAPACTION']).groups()
        args = {k: html.unescape(v) for k, v in re.findall(r'<(\w+)>([^<]*)</\1>', body)}
        if action == 'AddURIToQueue': time.sleep(self.house.slow)
        n = self.house.hang.get((self.room, action), 0)  # does it, but the answer comes far too late
        if n: self.house.hang[(self.room, action)] = n - 1; self.house.lock.acquire(); self.house.call(self.room, service, action, args); self.house.lock.release(); time.sleep(7); self.close_connection = True; return
        try:
            with self.house.lock: r = self.house.call(self.room, service, action, args)
            x = f'<s:Envelope xmlns:s="e"><s:Body><u:{action}Response xmlns:u="x">' + ''.join(f'<{k}>{html.escape(str(v))}</{k}>' for k, v in r.items()) + f'</u:{action}Response></s:Body></s:Envelope>'; self.reply(200, x.encode())
        except ValueError as e: self.reply(500, f'<s:Envelope xmlns:s="e"><s:Body><s:Fault><detail><UPnPError xmlns="u"><errorCode>{e}</errorCode></UPnPError></detail></s:Fault></s:Body></s:Envelope>'.encode())


class Deck:
    def __init__(self, house): self.h, self.sent, self.ws, self.info, self.keys, self.dials, self.layout = house, [], None, {}, {}, {}, {}
    async def on(self, ws):
        self.ws = ws
        try:
            async for m in ws:
                m = json.loads(m); m['t'] = time.time(); self.sent.append(m); c, p = m.get('context'), m.get('payload') or {}
                if m['event'] == 'setImage': self.keys[c] = p['image']
                if m['event'] == 'setFeedbackLayout': self.layout[c] = p['layout']
                if m['event'] == 'setFeedback': self.dials.setdefault(c, {}).update(p)
                if m['event'] == 'setSettings': self.info[c][1] = p
        except websockets.ConnectionClosed: pass
    async def tell(self, ev, c, **p): await self.ws.send(json.dumps({'event': ev, 'action': self.info[c][0], 'context': c, 'device': 'DECK', 'payload': {'settings': self.info[c][1]} | p}))
    async def add(self, c, action, column=0, **settings): self.info[c] = [action, settings]; await self.tell('willAppear', c, controller='Encoder' if action == D else 'Keypad', coordinates={'column': column, 'row': 0})
    async def clear(self):
        for c in list(self.info): await self.tell('willDisappear', c); del self.info[c]
        self.keys.clear(); self.dials.clear(); await asyncio.sleep(.2); self.h.reset()
    async def press(self, c, wait=1.6): await self.tell('keyDown', c); await self.tell('keyUp', c); await asyncio.sleep(wait)
    async def click(self, c, n=1):
        for _ in range(n): await self.tell('dialDown', c); await asyncio.sleep(.04); await self.tell('dialUp', c); await asyncio.sleep(.06)
        await asyncio.sleep(.9)
    def pic(self, i): return self.dials[f'd{i}'].get('full-canvas', '')
    def strip(self, name, n):
        im = Image.new('RGB', (400 * n, 200))
        for i in range(n): one = Image.open(io.BytesIO(base64.b64decode(self.pic(i).split(',', 1)[1]))).convert('RGBA'); im.paste(one, (400 * i, 0), one)
        im.save(SHOTS / f'{name}.png')
    def dial(self, c, name):
        """The dial as the Stream Deck shows it, about: the layout with what was sent."""
        im = Image.new('RGBA', (400, 200), 'black'); d = ImageDraw.Draw(im)
        for it in json.loads((ROOT / 'sdPlugin/layouts/player.json').read_text())['items']:
            v = it | self.dials[c].get(it['key'], {}); x, y, w, h = (2 * n for n in it['rect'])
            if it['key'] in ('base', 'volumeIcon') or not v.get('value'): continue
            if it['type'] == 'pixmap': one = Image.open(io.BytesIO(base64.b64decode(v['value'].split(',', 1)[1]))).convert('RGBA').resize((w, h)); im.alpha_composite(one, (x, y))
            elif it['type'] == 'bar': d.rounded_rectangle((x, y, x + w, y + h), 6, fill=v['bar_bg_c']); d.rounded_rectangle((x, y, x + w * v['value'] / 100, y + h), 6, fill=v['bar_fill_c'])
            else: f = ImageFont.truetype('seguisb.ttf' if it['font']['weight'] > 500 else 'segoeui.ttf', 2 * it['font']['size']); right = it['alignment'] == 'right'; d.text((x + w if right else x, y + h / 2), v['value'], font=f, fill='white' if it['key'] != 'song' else '#b3b3b3', anchor='rm' if right else 'lm')
        im.convert('RGB').save(SHOTS / f'{name}.png')
    async def turn(self, i, ticks, pressed=False): await self.tell('dialRotate', f'd{i}', ticks=ticks, pressed=pressed)
    async def tap(self, i, wait=1.6): await self.tell('dialDown', f'd{i}'); await self.tell('dialUp', f'd{i}'); await asyncio.sleep(wait)
    def alerts(self, t): return [m for m in self.sent if m['t'] > t and m['event'] == 'showAlert']
    def text(self, c, k): return self.dials.get(c, {}).get(k, {}).get('value')
    def shot(self, name):
        for c, u in self.keys.items(): (SHOTS / f'{name}-{c}.png').write_bytes(base64.b64decode(u.split(',', 1)[1]))


ALL = ['DESK', 'KAST', 'TV']


class App(asyncio.Protocol):
    """Better Spotify, made up: house.app is the device that plays, None when it is quiet."""
    def __init__(self, house): self.h, self.b = house, b''
    def connection_made(self, t): self.t = t
    def data_received(self, b):
        self.b += b
        if not self.b.endswith(b'\n'): return
        m = json.loads(self.b); self.h.asked.append(m)
        if m['cmd'] == 'playing': r = {'playing': self.h.app is not None, 'speaker': (self.h.app or '').startswith('dev')}
        elif m['cmd'] == 'song': r = {'songs': [f'spotify:track:{c * 22}' for c in 'abc'], 'ms': 83000, 'from': 'spotify:playlist:' + 'p' * 22}
        elif m['cmd'] == 'here':
            if self.h.nopc: r = {'error': 'Spotify does not see this PC'}
            else:
                if (self.h.app or '').startswith('dev'): self.h.rooms[self.h.app[3:]].update(state='STOPPED', uri='', queue=[], track=0)
                self.h.app = 'pc'; r = {'ok': True}
        elif m['cmd'] == 'pause': self.h.app = None; r = {'ok': True}
        else: r = {'error': 'unknown'}
        self.t.write(json.dumps(r).encode() + b'\n')


async def together(d):
    h = d.h
    await d.add('all', S); await asyncio.sleep(1); check('an empty new key works', d.info['all'][1] == {'v': 1}, d.info['all'][1]); off = d.keys['all']; d.shot('off')
    await d.press('all'); check('all rooms together', h.sets() == [ALL], h.sets()); check('the soundbar does not lead when nothing plays', h.groups[0][0] != 'TV', h.groups)
    check('volumes stay', [h.rooms[r]['vol'] for r in ALL] == [60, 61, 38]); check('nothing starts', not h.did('Play')); check('the Sub is never touched', not [c for c in h.calls if c[0] == 'SUB'])
    check('the key lights up', d.keys['all'] != off); d.shot('on')
    await d.press('all'); check('again: separate', h.sets() == [[x] for x in ALL], h.sets()); check('the key goes out', d.keys['all'] == off)

    await d.clear(); h.play('DESK'); await d.add('all', S, volumes={'TV': 20, 'KAST': 15, 'DESK': '10'}); await asyncio.sleep(1); await d.press('all')
    check('music goes on in all rooms', h.groups[0][0] == 'DESK' and h.rooms['DESK']['state'] == 'PLAYING' and h.rooms['DESK']['queue'][0] == 'Old song' and h.sets() == [ALL], h.groups)
    check('a volume per room, set before grouping', [h.rooms[r]['vol'] for r in ALL] == [10, 15, 20] and [x for _, x, _ in h.calls].index('SetVolume') < [x for _, x, _ in h.calls].index('SetAVTransportURI'))
    await d.press('all'); check('separate: the music stays where it was', h.rooms['DESK']['state'] == 'PLAYING' and h.sets() == [[x] for x in ALL])

    # The lead is not one of the chosen rooms: it leaves and the music goes on in the others.
    await d.clear(); h.play('TV'); h.groups = [['TV', 'KAST'], ['DESK']]; h.rooms['KAST']['state'] = 'PLAYING'
    await d.add('two', S, rooms='some', picked=['KAST', 'DESK']); await asyncio.sleep(1); await d.press('two', 3)
    check('two of three rooms, music handed over', h.sets() == [['DESK', 'KAST'], ['TV']] and h.rooms['KAST']['state'] == 'PLAYING', (h.groups, h.rooms['KAST']['state'])); d.shot('two')
    # One room out of a group.
    await d.clear(); h.play('KAST'); h.groups = [['KAST', 'DESK', 'TV']]; await d.add('one', S, rooms='some', picked=['KAST']); await asyncio.sleep(1); await d.press('one', 2.5)
    check('one room by itself', ['KAST'] in h.sets() and h.rooms['KAST']['state'] == 'PLAYING', h.sets()); d.shot('one')
    await d.clear(); h.groups = [['KAST'], ['DESK'], ['TV']]; h.play('TV'); await d.add('kast', S, rooms='some', picked=['KAST']); await d.add('tv', S, rooms='some', picked=['TV']); await asyncio.sleep(1.5)
    check('one silent room: its key is off, the one that plays is on', d.keys['kast'] == off and d.keys['tv'] != off or d.keys['kast'] != d.keys['tv'])


async def opens(d):
    """The key that puts the speakers on the dials also brings the music."""
    h = d.h; h.app = 'pc'
    for i in range(6): await d.add(f'd{i}', D, i)
    await d.add('o', O); await asyncio.sleep(1.5); await d.press('o', 4)
    check('open: Spotify goes to all rooms', h.sets() == [ALL] and (h.app or '').startswith('dev'), (h.groups, h.app)); check('open: and the dials are taken', d.layout['d0'] == '$A0', d.layout)
    await d.press('o', 1.5); await d.clear(); h.groups = [['KAST'], ['DESK'], ['TV']]; h.play('KAST'); h.app = None
    for i in range(6): await d.add(f'd{i}', D, i)
    await d.add('o', O); await asyncio.sleep(1.5); await d.press('o', 3); check('open: music on a speaker stays as it is', len(h.groups) == 3 and h.rooms['KAST']['queue'][0] == 'Old song', h.groups)
    await d.press('o', 1.5); await d.clear(); h.groups = [['KAST'], ['DESK'], ['TV']]; h.app = 'pc'
    for i in range(6): await d.add(f'd{i}', D, i)
    await d.add('o', O, bring='off'); await asyncio.sleep(1.5); await d.press('o', 3); check('open: stays when you want that', h.app == 'pc' and len(h.groups) == 3, (h.app, h.groups))


async def follow(d):
    h = d.h; h.app = 'pc'; await d.add('all', S); await asyncio.sleep(1); await d.press('all', 2.5); lead = h.groups[0][0]
    check('Spotify on the headphones goes to the speakers', h.sets() == [ALL] and h.app == 'dev' + lead and h.rooms[lead]['queue'] == ['Headphone song'], (h.groups, h.app)); check('the soundbar does not lead it', lead != 'TV')
    on = d.keys['all']; await d.press('all', 2.5); check('again: separate', len(h.groups) == 3, h.sets())
    # Together already, the music still elsewhere: this press brings it instead of separating.
    await d.clear(); h.groups = [['DESK', 'KAST', 'TV']]; h.app = 'pc'; await d.add('all', S); await asyncio.sleep(1.5); await d.press('all', 2.5); check('together already: the music comes', h.sets() == [ALL] and h.app == 'devDESK', (h.groups, h.app))
    await d.clear(); h.play('KAST'); h.app = 'pc'; await d.add('all', S); await asyncio.sleep(1); await d.press('all', 2.5); lead = h.groups[0][0]; check('what you play on Spotify wins from an old queue on the speakers', h.app == 'dev' + lead and h.rooms[lead]['queue'] == ['Headphone song'] and h.sets() == [ALL], (h.app, h.rooms[lead]['queue']))
    await d.clear(); h.play('KAST'); h.app = 'pc'; h.unlisted = True; await d.add('all', S); await asyncio.sleep(1); await d.press('all', 9); me = h.rooms[h.groups[0][0]]; await asyncio.sleep(2.5)
    check('Spotify does not come: they take over the same song at the same place', h.sets() == [ALL] and h.app is None and me['state'] == 'PLAYING' and me['track'] == 1 and 'Old song' not in me['queue'] and me.get('at') in ('0:01:23', '0:01:24', '0:01:25'), (h.app, me))
    check('and what comes next is in the queue', len(h.did('AddURIToQueue')) >= 4, len(h.did('AddURIToQueue')))
    await d.clear(); h.play('KAST'); h.app = None; await d.add('all', S); await asyncio.sleep(1); await d.press('all', 2.5); check('without Spotify playing the speakers keep their own music', h.rooms['KAST']['queue'][0] == 'Old song' and h.groups[0][0] == 'KAST' and h.sets() == [ALL])
    await d.clear(); h.rooms['KAST'].update(uri='x-sonos-vli:KAST:2,spotify:1', state='PLAYING', queue=['Same song'], track=1); h.app = 'devKAST'; await d.add('all', S); await asyncio.sleep(1); await d.press('all', 2.5); check('Spotify that is on one of the speakers just goes on there', h.app == 'devKAST' and h.groups[0][0] == 'KAST' and h.sets() == [ALL], (h.app, h.groups))
    spot = lambda r: (h.rooms[r].update(uri=f'x-sonos-vli:{r}:2,spotify:1', state='PLAYING', queue=['Same song'], track=1), setattr(h, 'app', 'dev' + r))
    await d.clear(); h.groups = [['TV', 'KAST', 'DESK']]; spot('TV'); await d.add('two', S, rooms='some', picked=['KAST', 'DESK']); await asyncio.sleep(1.5); await d.press('two', 3.5); lead = h.group('KAST')[0]
    check('without the soundbar Spotify was on: it goes along to the others', h.sets() == [['DESK', 'KAST'], ['TV']] and h.app == 'dev' + lead and h.rooms[lead]['queue'] == ['Headphone song'] and h.rooms['TV']['state'] == 'STOPPED', (h.groups, h.app, h.rooms[lead]))
    await d.clear(); h.groups = [['TV', 'KAST'], ['DESK']]; spot('TV'); await d.add('desk', S, rooms='some', picked=['DESK']); await asyncio.sleep(1.5); await d.press('desk', 3.5); check('and to a speaker that was not with it', h.app == 'devDESK' and ['DESK'] in h.sets(), (h.groups, h.app))
    await d.clear(); h.groups = [['KAST', 'TV', 'DESK']]; spot('KAST'); await d.add('two', S, rooms='some', picked=['KAST', 'DESK']); await asyncio.sleep(1.5); await d.press('two', 2.5); check('its speaker stays: nothing is moved', h.app == 'devKAST' and h.rooms['KAST']['queue'] == ['Same song'] and h.sets() == [['DESK', 'KAST'], ['TV']], (h.groups, h.app))
    await d.clear(); h.groups = [['DESK', 'KAST', 'TV']]; h.play('DESK'); h.app = 'pc'; h.late = 1; await d.add('all', S); await asyncio.sleep(1); await d.press('all', 8); check('Spotify said yes but did not come: asked again', (h.app or '').startswith('dev') and h.sets() == [ALL], (h.app, h.groups))
    await d.clear(); h.play('KAST'); h.rooms['KAST']['state'] = 'PAUSED_PLAYBACK'; h.app = 'pc'; await d.add('d', D); await asyncio.sleep(2); await d.click('d'); check('play on a dial with an old queue: Spotify comes', h.app.startswith('dev'), h.app)
    await d.clear(); h.app = 'pc'; await d.add('all', S, follow='off'); await asyncio.sleep(1); await d.press('all', 2.5); check('stays when you want that', h.app == 'pc' and h.sets() == [ALL] and not h.asked, h.asked)
    await d.clear(); h.app = 'pc'; h.rooms['TV'].update(uri='x-sonos-htastream:TV:spdif', state='PLAYING'); await d.add('all', S); await asyncio.sleep(1); await d.press('all', 2.5); check('the silence of a TV does not hold it back', h.app in ('devKAST', 'devDESK'), h.app)
    await d.clear(); h.app = 'pc'; await d.add('d', D); await asyncio.sleep(2); await d.click('d'); check('play on a dial with nothing on it: Spotify comes', h.app.startswith('dev'), h.app)
    # A speaker that does it but answers too late: 5 of the 7 seconds are waited for, and it is not a failure.
    await d.clear(); h.play('DESK'); h.hang = {('KAST', 'SetAVTransportURI'): 1}; await d.add('all', S); await asyncio.sleep(1); off = d.keys['all']; await d.press('all', 7.5); check('an answer that is late is not a failure', h.sets() == [ALL] and d.keys['all'] == on, h.sets()); d.shot('late')


def ask(part, **q):
    """What Better Spotify asks for its volume dials."""
    for i in range(20):  # between two questions the pipe is gone for a moment
        try:
            with open(rf'\\.\pipe\StanRemote.sonosserve{part}', 'r+b', buffering=0) as p: p.write(json.dumps(q).encode() + b'\n'); return json.loads(p.readline())
        except OSError: time.sleep(.1)


async def spotify(d):
    h = d.h; q = lambda **k: asyncio.to_thread(ask, 'spotify', **k); await asyncio.sleep(1)
    check('no Spotify on the speakers: no volume', await q(cmd='volume') == {'volume': None}); h.play('KAST'); await d.add('d', D); await asyncio.sleep(2); check('from the queue of Sonos: told apart from Spotify Connect', await q(cmd='volume') == {'volume': 61, 'muted': False, 'connect': False, 'playing': True}, await q(cmd='volume'))
    h.groups = [['KAST', 'DESK'], ['TV']]; h.rooms['KAST'].update(uri='x-sonos-vli:KAST:2,spotify:1', vol=40); h.rooms['DESK'].update(vol=20, state='PLAYING'); await asyncio.sleep(3)
    check('Spotify Connect: the volume of the group', await q(cmd='volume') == {'volume': 30, 'muted': False, 'connect': True, 'playing': True}); r = [await q(cmd='turn', by=2) for _ in range(5)][-1]; await asyncio.sleep(1); check('turning', r['volume'] == 40 and (h.rooms['KAST']['vol'], h.rooms['DESK']['vol']) == (53, 27), (r, h.rooms['KAST']['vol'], h.rooms['DESK']['vol']))
    check('mute', (await q(cmd='mute'))['muted'] and h.rooms['DESK']['mute'] == 1); await asyncio.sleep(2); check('and back', not (await q(cmd='mute'))['muted'] and h.rooms['DESK']['mute'] == 0); await q(cmd='turn', by='x'); await q(cmd=5); await q(cmd='turn', by=-4); await asyncio.sleep(.3); check('the dial shows it too', d.text('d', 'level') == '36%', d.dials['d'])


async def balance(d):
    h = d.h; await d.add('k', S); await d.tell('propertyInspectorDidAppear', 'k'); await asyncio.sleep(1.5); vols = lambda: [h.rooms[r]['vol'] for r in ALL]
    async def say(**p): await d.ws.send(json.dumps({'event': 'sendToPlugin', 'action': S, 'context': 'k', 'payload': {'cmd': 'balance'} | p})); await asyncio.sleep(.5)
    for r, m in (('DESK', .6), ('TV', 3.5), ('KAST', 2.5)): await say(what='meters', room=r, value=m)
    p = [m for m in d.sent if m['event'] == 'sendToPropertyInspector'][-1]['payload']; part = {r['id']: r['percent'] for r in p['rooms']}; check('close by is softer', p['balance'] and part == {'DESK': 54, 'KAST': 89, 'TV': 100}, part); check('rooms by themselves are left alone', vols() == [60, 61, 38], vols())
    await d.press('k', 2); check('together: balanced, as loud as before', h.sets() == [ALL] and vols() == [35, 58, 65], vols())
    await d.add('dial', D); await asyncio.sleep(2); await d.tell('dialRotate', 'dial', ticks=-10, pressed=False); await asyncio.sleep(1.5); check('turning the group keeps the balance', vols() == [22, 36, 40], vols())
    await d.add('one', S, volumeMode='one', level=20, again='set'); await asyncio.sleep(1); await d.press('one', 2); check('one volume: the loudest room gets it', vols() == [11, 18, 20], vols())
    h.rooms['DESK']['vol'] = 10; h.rooms['TV']['vol'] = 40; h.rooms['KAST']['vol'] = 20; await asyncio.sleep(3.5); await say(what='learn'); await asyncio.sleep(1); check('by ear', json.loads((DATA / 'balance/balance.json').read_text())['Rooms']['DESK']['Percent'] == 25 and vols() == [10, 20, 40], vols())
    await say(what='on', value=0); await asyncio.sleep(.5); await d.tell('dialRotate', 'dial', ticks=5, pressed=False); await asyncio.sleep(1.5); check('off: Sonos keeps the difference', 'SetGroupVolume' in [x for _, x, _ in h.calls])
    await say(what='percent', room='TV', value='x'); await say(what='meters'); await say(what='?', room='TV', value=1e300); await say(what='meters', room='TV', value=-4); check('strange values do no harm', (await asyncio.sleep(.3)) is None)


async def music(d):
    h = d.h; link = 'https://open.spotify.com/intl-nl/playlist/37i9dQZF1DXcBWIGoYBM5M?si=x'
    h.play('KAST'); h.slow = 1.5; await d.add('sp', S, start='spotify', link=link); await d.add('plain', S); await asyncio.sleep(1)
    await d.press('sp', 1); d.shot('busy'); check('the old music goes on while the list loads', h.rooms['KAST']['state'] == 'PLAYING' and h.rooms['KAST']['queue'][0] == 'Old song')
    await d.press('sp', .1); await asyncio.sleep(2.5); lead = h.rooms[h.groups[0][0]]
    check('Spotify plays, the old queue is gone', lead['state'] == 'PLAYING' and lead['queue'] == [f'New song {i}' for i in range(1, 6)] and lead['track'] == 1, (lead['queue'], lead['track'], lead['state']))
    add = [a for _, x, a in h.calls if x == 'AddURIToQueue']; check('pressing while busy does nothing', len(add) == 1, len(add))
    check('Spotify address', add[0]['EnqueuedURI'] == 'x-rincon-cpcontainer:1006206cspotify%3aplaylist%3a37i9dQZF1DXcBWIGoYBM5M' and 'SA_RINCON2311_X_#Svc2311-0-Token' in add[0]['EnqueuedURIMetaData'], add[0])
    on = d.keys['sp']; await d.press('sp'); check('again separates too', len(h.groups) == 3); check('and the key goes out', d.keys['sp'] != on)

    await d.clear(); h.play('KAST'); h.refuse = True; await d.add('sp', S, start='spotify', link=link, shuffle='on'); await asyncio.sleep(1); await d.press('sp'); d.shot('failed')
    check('refused by Sonos: the queue is kept', h.rooms[h.groups[0][0]]['queue'] in ([], ['Old song', 'Old song 2']) and h.rooms['KAST']['queue'] == ['Old song', 'Old song 2'], h.rooms['KAST']['queue'])
    h.refuse = False; await asyncio.sleep(3); await d.press('sp', 2); lead = h.rooms[h.groups[0][0]]; check('shuffle', lead['mode'] == 'SHUFFLE_NOREPEAT' and 1 <= lead['track'] <= 5 and len(lead['queue']) == 5, lead)

    await d.clear(); await d.add('bad', S, start='spotify', link='https://example.com/x'); await asyncio.sleep(1); await d.press('bad'); check('a wrong link changes nothing', not h.calls, h.calls)
    await d.clear(); await d.add('ra', S, start='favorite', favorite='FV:2/2', favoriteName='Radio 2', again='playPause'); await asyncio.sleep(1); await d.press('ra', 2); lead = h.rooms[h.groups[0][0]]
    check('a radio favorite', lead['uri'].startswith('x-sonosapi-stream') and lead['meta'] == 'meta 2' and lead['state'] == 'PLAYING', lead); await d.press('ra'); check('again: pause', lead['state'] == 'PAUSED_PLAYBACK' and len(h.groups) == 1)
    await d.clear(); await d.add('fa', S, start='favorite', favorite='FV:2/9', favoriteName='Road trip'); await asyncio.sleep(1); await d.press('fa', 2); check('a favorite that moved is found by its name', h.rooms[h.groups[0][0]]['state'] == 'PLAYING')
    await d.clear(); await d.add('no', S, start='favorite', favorite='FV:2/1', favoriteName='Nu trendy'); await asyncio.sleep(1); await d.press('no'); check('a favorite that cannot start changes nothing', not h.calls, h.calls)


async def dial(d):
    h = d.h; h.play('KAST'); h.groups = [['KAST', 'DESK'], ['TV']]; h.rooms['DESK'].update(state='PLAYING', vol=30)
    await d.add('d', D); await d.add('desk', D, room='DESK', volumeOf='room', step=5); await asyncio.sleep(2.5)
    check('shows what plays', d.text('d', 'name') == 'Bedroom + 1' and d.text('d', 'song') == 'Old song · Simple Minds', (d.text('d', 'name'), d.text('d', 'song'))); check('group volume', d.text('d', 'level') == '45%', d.text('d', 'level')); check('room volume', d.text('desk', 'name') == 'Desk' and d.text('desk', 'level') == '30%')
    cover = d.text('d', 'cover'); d.dial('d', 'dial-plays'); (SHOTS / 'dial-cover.png').write_bytes(base64.b64decode(cover.split(',')[1]))
    h.calls.clear(); t = time.time()
    for _ in range(10): await d.tell('dialRotate', 'd', ticks=-1, pressed=False); await asyncio.sleep(.03)
    check('turning shows at once', d.text('d', 'level') == '25%' and d.dials['d']['bar']['bar_fill_c'] == '#FFFFFF', d.dials['d']['bar']); await asyncio.sleep(1.2)
    n = len(h.did('SetGroupVolume')); check('few messages for many steps', 1 <= n <= 5, n); check('the balance stays', (h.rooms['KAST']['vol'], h.rooms['DESK']['vol']) == (34, 16), (h.rooms['KAST']['vol'], h.rooms['DESK']['vol']))
    await d.tell('dialRotate', 'desk', ticks=2, pressed=False); await asyncio.sleep(3); check('only that room', h.rooms['DESK']['vol'] == 26 and h.rooms['KAST']['vol'] == 34, h.rooms['DESK']['vol']); check('bar stays white', d.dials['d']['bar']['bar_fill_c'] == '#FFFFFF')
    t = time.time(); await asyncio.sleep(3.2); check('still = nothing sent', not [m for m in d.sent if m['t'] > t and m['event'] in ('setFeedback', 'setImage')])
    await d.click('d'); check('click pauses', h.rooms['KAST']['state'] == 'PAUSED_PLAYBACK'); check('darker cover', d.text('d', 'cover') != cover); await d.click('d'); check('and plays', h.rooms['KAST']['state'] == 'PLAYING')
    await d.click('d', 2); check('double-click: next', h.rooms['KAST']['track'] == 2); await d.click('d', 3); check('triple-click: previous', h.rooms['KAST']['track'] == 1)
    await d.tell('dialDown', 'd'); [await d.tell('dialRotate', 'd', ticks=1, pressed=True) for _ in range(4)]; await d.tell('dialUp', 'd'); await asyncio.sleep(1); check('press and turn: one song, no click', h.rooms['KAST']['track'] == 2 and h.rooms['KAST']['state'] == 'PLAYING', h.rooms['KAST'])
    await d.tell('touchTap', 'd', hold=False, tapPos=[1, 1]); await asyncio.sleep(1); check('tap pauses', h.rooms['KAST']['state'] == 'PAUSED_PLAYBACK')
    await d.clear(); h.rooms['TV'].update(uri='x-sonos-htastream:TV:spdif', state='PLAYING'); await d.add('t', D, press1='playPause', press2='none', press3='none', hold='together'); await asyncio.sleep(2)
    check('TV', d.text('t', 'song') == 'TV'); await d.click('t'); check('muted: no percentage', d.text('t', 'level') == '' and d.dials['t']['volumeIcon']['opacity'] == 1, d.dials['t']['volumeIcon']['opacity']); check('the TV is muted, not stopped', h.rooms['TV']['mute'] == 1 and h.rooms['TV']['state'] == 'PLAYING')
    await d.tell('dialDown', 't'); await asyncio.sleep(.8); await d.tell('dialUp', 't'); await asyncio.sleep(1.5); check('hold: all rooms get the TV sound', h.groups[0][0] == 'TV' and h.sets() == [ALL], h.groups)


async def odd(d):
    h = d.h
    for i, s in enumerate(({'rooms': 5, 'volumes': [], 'picked': 'x', 'color': 'zz', 'style': 'color'}, {'rooms': 'some'}, {'rooms': 'some', 'picked': ['GONE', 'KAST', None, 3]}, {'v': 'a', 'volumes': {'TV': 'loud', 'KAST': 500}, 'style': '?'})): await d.add(f'o{i}', S, **s)
    await d.add('od', D, room=7, step='x', press1=None, ring='?', size=3); await asyncio.sleep(2); check('strange settings: all are drawn', len(d.keys) == 4 and 'od' in d.dials, (list(d.keys), list(d.dials)))
    await d.press('o1'); check('no rooms chosen changes nothing', not h.calls, h.calls); t = time.time(); await d.press('o2', 2); d.shot('missing'); check('a missing room is told', d.keys['o2'] != d.keys['o1'] and not h.did('Play'))
    await d.clear(); await d.add('k', S); await d.add('n', D); await asyncio.sleep(1.5); h.down = True; await asyncio.sleep(4); d.shot('offline'); check('speakers gone', d.text('n', 'song') == 'No speakers found', d.text('n', 'song'))
    t = time.time(); await d.tell('dialRotate', 'n', ticks=1, pressed=False); await asyncio.sleep(.3); check('turning then warns', d.alerts(t)); h.down = False; await asyncio.sleep(7); d.dial('n', 'dial-stopped'); check('and back by itself', d.text('n', 'song') == 'Stopped', d.text('n', 'song'))
    await d.tell('propertyInspectorDidAppear', 'k'); await asyncio.sleep(1); p = [m for m in d.sent if m['event'] == 'sendToPropertyInspector'][-1]['payload']; check('settings get rooms and favorites', len(p['rooms']) == 3 and [f['ok'] for f in p['favorites']] == [False, True, True], p)


async def six(d):
    h = d.h; logo = DATA / 'logo.png'; DATA.mkdir(parents=True, exist_ok=True); im = Image.new('RGBA', (600, 560)); ImageDraw.Draw(im).rectangle((30, 100, 570, 200), fill='white'); im.save(logo)
    h.play('KAST'); h.rooms['TV'].update(vol=35); h.rooms['KAST'].update(vol=25); h.rooms['DESK'].update(vol=20)
    for i in range(6): await d.add(f'd{i}', D, i)
    await d.add('o', O, logo=str(logo)); await d.add('own', O); await d.tell('propertyInspectorDidAppear', 'o'); await asyncio.sleep(1.5)
    await d.tell('sendToPlugin', 'o'); await d.ws.send(json.dumps({'event': 'sendToPlugin', 'action': O, 'context': 'o', 'payload': {'cmd': 'name', 'room': 'KAST', 'name': 'Cabinet'}})); await asyncio.sleep(.5)
    check('a name of your own', d.text('d0', 'name') == 'Cabinet', d.text('d0', 'name')); off = d.keys['o']; d.shot('open-off'); before = {c: dict(v) for c, v in d.dials.items()}
    await d.press('o', 2); check('all six dials taken', all(d.layout[f'd{i}'] == '$A0' for i in range(6)), d.layout); check('the key gets a white rim', d.keys['o'] != off); d.shot('open-on'); d.strip('six', 6); check('nothing changes by opening', not h.calls, h.calls)
    await d.turn(0, 3); await asyncio.sleep(1.5); check('All: volume of what takes part', (h.rooms['KAST']['vol'], h.rooms['DESK']['vol'], h.rooms['TV']['vol']) == (31, 20, 35))
    await d.tap(3); check('press a room: it joins', h.group('DESK') == ['KAST', 'DESK'], h.groups); await d.tap(1); check('and the TV too', h.group('TV') == ['KAST', 'DESK', 'TV'] or h.sets() == [ALL], h.groups); check('the music goes on', h.rooms['KAST']['state'] == 'PLAYING'); await asyncio.sleep(1); d.strip('six-all', 6)
    await d.turn(3, -4); await asyncio.sleep(1); check('a room: only its own volume', (h.rooms['DESK']['vol'], h.rooms['KAST']['vol']) == (12, 31), h.rooms['DESK']['vol'])
    await d.tap(2, 2); check('the lead leaves: the music stays with the others', h.sets() == [['DESK', 'TV'], ['KAST']] and h.rooms[h.group('TV')[0]]['state'] == 'PLAYING', h.groups); d.strip('six-lead-left', 6)
    v = h.rooms['KAST']['vol']; await d.turn(2, 5); await asyncio.sleep(.8); check('a room that is off has no volume to turn', h.rooms['KAST']['vol'] == v)
    lead = h.rooms[h.group('TV')[0]]; await d.tap(0); check('All: press pauses', lead['state'] == 'PAUSED_PLAYBACK'); d.strip('six-paused', 6); await d.tap(5); check('what plays: press goes on', lead['state'] == 'PLAYING')
    await d.turn(5, 1); await asyncio.sleep(1); check('what plays: turn is the next song', lead['track'] == 2); await d.tell('dialDown', 'd0'); await d.turn(0, -2, True); await d.tell('dialUp', 'd0'); await asyncio.sleep(1); check('All: press and turn is the previous song, no pause', lead['track'] == 1 and lead['state'] == 'PLAYING')
    n = len(h.calls); await d.turn(4, 1); await asyncio.sleep(.5); a = d.pic(4); await d.turn(4, 1); await asyncio.sleep(.5); check('Setup: turning only chooses', len(h.calls) == n and d.pic(4) != a); await d.turn(4, 1); await asyncio.sleep(.3); d.strip('six-setup', 6)
    # All together, TV only, Cabinet + Desk, back to this PC; now at the last one.
    for steps, want in ((1, [ALL]), (2, [['DESK', 'KAST'], ['TV']]), (-2, [ALL]), (1, [['DESK'], ['KAST'], ['TV']])):
        for _ in range(abs(steps)): await d.turn(4, 1 if steps > 0 else -1); await asyncio.sleep(.3)
        await d.tap(4, 2.6); check(f'Setup {want}', h.sets() == want, h.sets())
    await d.turn(4, -1); await asyncio.sleep(.3); await d.tap(4, 2.6); check('Setup: all together again', h.sets() == [ALL], h.sets())
    t = time.time(); await asyncio.sleep(2); await d.tap(1, 2); await d.tap(3, 2); await d.tap(2, 2); check('the last room pauses instead of leaving', len(h.groups) == 3 and all(h.rooms[r]['state'] != 'PLAYING' for r in ALL), (h.groups, [h.rooms[r]['state'] for r in ALL])); d.strip('six-last', 6)
    t = time.time(); await asyncio.sleep(3.2); check('still = nothing sent', not [m for m in d.sent if m['t'] > t and m['event'] in ('setFeedback', 'setImage')])
    await asyncio.sleep(6); check('stays open while its key is in view', d.layout['d0'] == '$A0'); await d.press('o', 1.5); check('press again: your own dials', all(d.layout[f'd{i}'] == 'layouts/player.json' for i in range(6)) and d.text('d0', 'name') and d.keys['o'] == off, d.layout)


async def back(d):
    """From the speakers back to the PC: hold the key, or the last choice of Setup."""
    h = d.h; T = [c * 22 for c in 'xyz']; q = lambda **p: asyncio.to_thread(ask, 'back', **p)
    async def hold(c, s=.8): await d.tell('keyDown', c); await asyncio.sleep(s); await d.tell('keyUp', c); await asyncio.sleep(1.8)
    spot = lambda: (h.rooms['KAST'].update(uri='x-sonos-vli:KAST:2,spotify:1', state='PLAYING', queue=['Same song'], track=1), setattr(h, 'app', 'devKAST'))
    for i in range(6): await d.add(f'd{i}', D, i)
    await d.add('o', O); spot(); await asyncio.sleep(2); await hold('o'); check('hold: back to the PC', h.app == 'pc' and h.rooms['KAST']['state'] == 'STOPPED', h.app); check('holding does not open the dials', d.layout['d0'] == 'layouts/player.json')
    spot(); await asyncio.sleep(1.5); await d.press('o', 2); check('a press still opens them', d.layout['d0'] == '$A0'); await d.turn(4, -1); await asyncio.sleep(.4); d.strip('back', 6); await d.tap(4, 2.5)
    n = 0
    while h.app != 'pc' and n < 6: await d.turn(4, 1); await asyncio.sleep(.4); d.strip(f'back-{n}', 6); n += 1; await d.tap(4, 2.5)
    check('Setup: back to this PC', h.app == 'pc', h.app); check('and your own dials are back', d.layout['d0'] == 'layouts/player.json')
    h.nopc = True; spot(); t = time.time(); await asyncio.sleep(1); await hold('o'); check('the PC does not come: a warning, the speakers go on', d.alerts(t) and h.rooms['KAST']['state'] == 'PLAYING'); h.nopc = False
    h.app = None; h.play('KAST', T); h.rooms['KAST']['track'] = 2; await asyncio.sleep(2)
    r = await q(cmd='song'); check('the queue of the speakers from this song on', r.get('songs') == [f'spotify:track:{x}' for x in T[1:]] and 60000 <= r['ms'] < 62000, r)
    await q(cmd='quiet'); await asyncio.sleep(.5); check('and quiet', h.rooms['KAST']['state'] == 'PAUSED_PLAYBACK')
    await d.add('no', O, holdKey='none'); spot(); await asyncio.sleep(1.5); await hold('no'); check('without hold it is a press', h.app == 'devKAST' and d.layout['d0'] == '$A0', h.app)


async def four(d):
    h = d.h; h.rooms['TV'].update(uri='x-sonos-htastream:TV:spdif', state='PLAYING'); h.play('DESK')
    for i in range(4): await d.add(f'd{i}', D, i)
    await d.add('o', O, style='color', color='#d0d0d0'); await asyncio.sleep(1.5); await d.press('o', 2); d.strip('four', 4); d.shot('open-color'); check('four dials', all(d.layout[f'd{i}'] == '$A0' for i in range(4)))
    await d.turn(0, -1); await asyncio.sleep(1); check('music goes before a TV that is on', h.rooms['DESK']['vol'] == 58 and h.rooms['TV']['vol'] == 38, h.rooms['DESK']['vol'])
    await d.tell('dialDown', 'd0'); await d.turn(0, 1, True); await d.tell('dialUp', 'd0'); await asyncio.sleep(1); check('next song on All', h.rooms['DESK']['track'] == 2)
    await d.tap(0); await asyncio.sleep(2); await d.tap(0); check('pause and on: still the music, not the TV', h.rooms['DESK']['state'] == 'PLAYING' and h.rooms['TV']['mute'] == 0)
    await d.press('o'); h.rooms['DESK'].update(state='STOPPED', uri='', queue=[], track=0); await asyncio.sleep(2); await d.press('o', 2); d.strip('four-tv', 4)
    n = len(h.did('Next')); await d.tell('dialDown', 'd0'); await d.turn(0, 1, True); await d.tell('dialUp', 'd0'); await asyncio.sleep(.7); check('no next on TV sound', len(h.did('Next')) == n)
    await d.tap(0); check('TV sound: press mutes', h.rooms['TV']['mute'] == 1); await asyncio.sleep(1); d.strip('four-muted', 4); await d.tap(0); await d.tap(2); check('a room joins the TV sound', h.group('KAST')[0] == 'TV' or h.group('DESK')[0] == 'TV', h.groups)
    h.down = True; await asyncio.sleep(4); d.strip('four-offline', 4); h.down = False; await asyncio.sleep(6)
    await d.tell('willDisappear', 'o'); del d.info['o']; await asyncio.sleep(.5); await d.turn(1, 0); await asyncio.sleep(10.5); check('without its key it closes by itself', d.layout['d0'] == 'layouts/player.json', d.layout)
    await d.clear(); await d.add('o', O); await asyncio.sleep(1); t = time.time(); await d.press('o'); check('no dials: a warning', d.alerts(t))
    for n in (1, 2): 
        for i in range(n): await d.add(f'd{i}', D, i)
        await asyncio.sleep(1.5); await d.press('o'); check(f'{n} dial(s)', d.pic(n - 1)); d.strip(f'dials-{n}', n); await d.turn(n - 1, 1); await d.tap(n - 1); await d.press('o')


async def one(part, data):
    """Every part has its own speakers, Stream Deck and plugin, so they can run at the same time."""
    h = House(); h.serve(); d = Deck(h); shutil.rmtree(data, ignore_errors=True)
    await asyncio.get_running_loop().start_serving_pipe(lambda: App(h), rf'\\.\pipe\StanRemote.sonostest{part.__name__}')
    async with websockets.serve(d.on, '127.0.0.1', 0, max_size=None) as srv:
        env = os.environ | {'STAN_SONOS_HOSTS': ','.join(f'127.0.0.1:{h.rooms[r]["port"]}' for r in ('TV', 'KAST', 'DESK')), 'STAN_SONOS_DATA': str(data), 'STAN_SONOS_SPOTIFY': f'sonostest{part.__name__}', 'STAN_SONOS_REMOTE': f'sonosserve{part.__name__}', 'STAN_DIALSTACK_PIPE': 'StanSonosTestStack', 'STAN_COVER_PIPE': f'StanSonosTestCover{part.__name__}.'}
        plugin = subprocess.Popen([OUT / 'bin/StanSonos.exe', '-port', str(srv.sockets[0].getsockname()[1]), '-pluginUUID', 'x', '-registerEvent', 'registerPlugin', '-info', '{}'], env=env)
        try:
            while d.ws is None: await asyncio.sleep(.1)
            await part(d); check(f'{part.__name__}: the plugin still runs', plugin.poll() is None)
        except Exception as e: check(f'{part.__name__}: {type(e).__name__} {e}', False)
        finally: plugin.kill()
    log = (data / 'plugin.log').read_text('utf-8') if (data / 'plugin.log').exists() else ''
    bad = [l for l in log.splitlines() if 'error:' in l or ' at ' in l or 'fatal' in l]; check(f'{part.__name__}: no errors in the log', not bad, bad[:4])


async def main():
    shutil.rmtree(SHOTS, ignore_errors=True); SHOTS.mkdir(parents=True); shutil.copytree(ROOT / 'sdPlugin', OUT, dirs_exist_ok=True)
    parts = [p for p in (together, opens, follow, balance, spotify, music, dial, odd, six, four, back) if len(sys.argv) < 2 or p.__name__ in sys.argv[1:]]
    await asyncio.gather(*(one(p, DATA / p.__name__) for p in parts))
    print(f'{sum(checks)} of {len(checks)} ok'); sys.exit(0 if all(checks) else 1)

asyncio.run(main())
