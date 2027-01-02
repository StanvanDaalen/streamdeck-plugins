"""A made up Stream Deck with made up displays, to test Monitor without touching the desk.

    dotnet build Monitor/Monitor.csproj -c Release -o Monitor/out
    python Monitor/tests/deck.py [old.exe]        (needs: pip install websockets)

With old.exe (an earlier version built with the made up displays of Screens.cs) it also compares every picture and
switch of the Monitor Input key with that version. Parts run at the same time, each with its own plugin and displays.
"""
import asyncio, base64, json, os, shutil, subprocess, sys, tempfile
from pathlib import Path
import websockets

ROOT = Path(__file__).resolve().parents[1]
# As it is installed: the program in bin, beside the manifest and the layouts.
PLUGIN = Path(tempfile.mkdtemp(prefix='monitor-plugin-'))
shutil.copytree(ROOT / 'sdPlugin', PLUGIN, dirs_exist_ok=True); shutil.copytree(ROOT / 'out', PLUGIN / 'bin')
EXE = PLUGIN / 'bin/Monitor.exe'
OLD = Path(sys.argv[1]) if len(sys.argv) > 1 else None
MAIN, TOP, LEFT, RIGHT, EDGE = (rf'\\?\DISPLAY#{t}#{u}#{{e6f07b5f}}' for t, u in (('AAA0001', 'a1'), ('AAA0002', 'a2'), ('AAA0003', 'a3'), ('AAA0003', 'a4'), ('AAA0005', 'a5')))
results = []


def displays():
    def s(key, d, model, x, y, light, hdr, primary=False, inputs=(15, 17, 18)):
        return dict(key=key, display=d, model=model, x=x, y=y, brightness=light, hdr=hdr, primary=primary, inputs=list(inputs), input=15)
    return {'night': False, 'screens': [s(EDGE, 5, 'STRIP14', 726, 2160, 65, None), s(RIGHT, 6, 'SIDE25', 3840, 19, 65, None), s(LEFT, 1, 'SIDE25', -1080, 1, 65, None),
                                        s(TOP, 2, 'WIDE34', 216, -1440, 65, False), s(MAIN, 3, 'MAIN4K', 0, 0, 70, False, True)]}


class Deck:
    """One plugin with its own Stream Deck, displays and pipes."""
    def __init__(self, name, exe=EXE, state=None, files=None):
        self.name, self.exe, self.dir, self.out = name, exe, Path(tempfile.mkdtemp(prefix='monitor-test-')), []
        (self.dir / 'screens.json').write_text(json.dumps(state or displays()))
        for f, text in (files or {}).items(): (self.dir / f).write_text(text)

    async def __aenter__(self):
        link = asyncio.get_running_loop().create_future()
        async def serve(ws):
            link.set_result(ws)
            try:
                async for m in ws: self.out.append(json.loads(m))
            except websockets.ConnectionClosed: pass  # stopped at the end of a part
        self.server = await websockets.serve(serve, '127.0.0.1', 0, max_size=None)
        self.pipe = f'MonTest{os.getpid()}{self.name}'
        env = {**os.environ, 'STAN_MONITOR_TEST': str(self.dir), 'STAN_COVER_PIPE': self.pipe + 'Cover.', 'STAN_DIALSTACK_PIPE': self.pipe + 'Stack'}
        self.p = subprocess.Popen([str(self.exe), '-port', str(self.server.sockets[0].getsockname()[1]), '-pluginUUID', 'x', '-registerEvent', 'reg', '-info', json.dumps({'devices': [{'id': 'D', 'type': 13}]})]  # a + XL: the wide rim, as in --preview
            , env=env)
        self.ws = await asyncio.wait_for(link, 15)
        await asyncio.sleep(.8)
        return self

    async def __aexit__(self, *_):
        self.p.kill(); self.server.close()

    def check(self, what, good, more=''):
        results.append(bool(good)); print(('ok   ' if good else 'FAIL ') + f'[{self.name}] {what}', '' if good else more, flush=True)

    async def send(self, ev, ctx, action, payload=None, wait=.15):
        await self.ws.send(json.dumps({'event': ev, 'context': ctx, 'action': 'com.stan.monitor.' + action, 'device': 'D', 'payload': payload if payload is not None else {}}))
        await asyncio.sleep(wait)

    async def appear(self, ctx, action, settings=None, col=0, row=0, wait=.3):
        await self.send('willAppear', ctx, action, {'settings': settings if settings is not None else {}, 'coordinates': {'column': col, 'row': row}, 'controller': 'Encoder' if action == 'screen' else 'Keypad'}, wait)

    async def press(self, ctx, action, held=.05, wait=.6):
        down, up = ('dialDown', 'dialUp') if action == 'screen' else ('keyDown', 'keyUp')
        await self.send(down, ctx, action, wait=held); await self.send(up, ctx, action, wait=wait)

    def pics(self, ctx): return [m['payload'].get('image') or m['payload'].get('canvas') for m in self.out if m['event'] in ('setImage', 'setFeedback') and m['context'] == ctx]
    def pic(self, ctx): return (self.pics(ctx) or [None])[-1]
    def alerts(self, ctx): return sum(m['event'] == 'showAlert' and m['context'] == ctx for m in self.out)
    def saved(self, ctx): return [m['payload'] for m in self.out if m['event'] == 'setSettings' and m['context'] == ctx]
    def panel(self): return [m['payload'] for m in self.out if m['event'] == 'sendToPropertyInspector'][-1]
    def calls(self): f = self.dir / 'calls.log'; return f.read_text().split('\n')[:-1] if f.exists() else []
    def lights(self): # last level each display got, from calls.log
        now = {3: 70, 2: 65, 1: 65, 6: 65, 5: 65}
        for c in self.calls():
            if c.startswith('brightness'): _, d, v = c.split(); now[int(d)] = int(v)
        return now
    def log(self): return (self.dir / 'plugin.log').read_text(encoding='utf-8', errors='replace')


SIDE = {'monitor': MAIN, 'enabled': [15, 17], 'devices': {'15': 'pc', '17': 'ps5'}, 'names': {'15': 'PC', '17': 'PS5'}, 'pcInput': 15}
_drawn = None


def look(name):
    """A picture of --preview, to know what a key shows."""
    global _drawn
    if _drawn is None:
        _drawn = Path(tempfile.mkdtemp()); subprocess.run([str(EXE), '--preview', str(_drawn)], check=True)
    return 'data:image/png;base64,' + base64.b64encode((_drawn / 'screens' / (name + '.png')).read_bytes()).decode()


async def side():
    async with Deck('side') as d:
        await d.appear('L', 'side', SIDE, 1, 2); await d.appear('R', 'side', {}, 2, 2, 1.2)
        d.check('left is PC and filled, right is PS5 and dim', d.pic('L') == look('border-pc-on') and d.pic('R') == look('border-ps5-off'))
        await d.press('R', 'side')
        d.check('right goes to the PS5, set up only on the left', d.calls() == ['input 3 17'], d.calls())
        await asyncio.sleep(1)  # the light slides there
        d.check('the filled side moves', d.pic('L') == look('border-pc-off') and d.pic('R') == look('border-ps5-on'))
        await d.press('R', 'side'); d.check('pressing what is on does nothing', len(d.calls()) == 1 and not d.alerts('R'), d.calls())
        await d.press('L', 'side'); d.check('left goes back to the PC', d.calls()[-1] == 'input 3 15')
        await d.send('didReceiveSettings', 'L', 'side', {'settings': {**SIDE, 'block': 'on'}}, .3)
        d.check('one of two wants one block: both keep a whole border', d.pic('L') == look('border-pc-on') and d.pic('R') == look('border-ps5-off'))
        await d.send('didReceiveSettings', 'R', 'side', {'settings': {'block': 'on'}}, .3)
        d.check('both want it: one border around both', d.pic('L') == look('block-pc-on') and d.pic('R') == look('block-ps5-off'))
        await d.send('didReceiveSettings', 'L', 'side', {'settings': {**SIDE, 'block': 'on', 'blockShows': 'switch'}}, .3)
        d.check('one of two wants a switch: both stay filled', d.pic('L') == look('block-pc-on') and d.pic('R') == look('block-ps5-off'))
        await d.send('didReceiveSettings', 'R', 'side', {'settings': {'block': 'on', 'blockShows': 'switch'}}, .3)
        d.check('both want it: one switch over both', d.pic('L') == look('switch-pc-on') and d.pic('R') == look('switch-ps5-off'))
        n = len(d.pics('R')); await d.press('R', 'side', wait=1.3)
        d.check('the knob slides to the PS5', d.pic('L') == look('switch-pc-off') and d.pic('R') == look('switch-ps5-on') and len(d.pics('R')) - n > 5, len(d.pics('R')) - n)
        await d.press('L', 'side', wait=1.3); d.check('and back', d.pic('L') == look('switch-pc-on') and d.pic('R') == look('switch-ps5-off'))
        await d.send('willDisappear', 'R', 'side', wait=.3)
        d.check('without the other key the border is whole', d.pic('L') == look('border-pc-on'))
        await d.appear('R2', 'side', {**SIDE, 'look': 'icon'}, 2, 2, .4)
        d.check('a look changes only its own key', d.pic('R2') == look('icon-ps5-off') and d.pic('L') == look('border-pc-on'))
        await d.appear('S', 'side', {**SIDE, 'side': 'second', 'look': 'color', 'color': '#7a1f5c'}, 7, 0, .3)
        d.check('a side of its own, with a color', d.pic('S') == look('color-ps5-off'))
        await d.appear('A', 'side', {**SIDE, 'monitor': TOP, 'enabled': [15]}, 5, 1); await d.appear('B', 'side', {**SIDE, 'monitor': TOP, 'enabled': [15]}, 6, 1, .4)
        n = len(d.calls()); await d.press('B', 'side')
        d.check('without a second device: a warning, no switch', d.alerts('B') == 1 and len(d.calls()) == n)
        # The Setup plugin and the other key see the same monitor.
        await d.appear('I', 'input', {**SIDE, 'defaults': 2}, 0, 0); await d.press('I', 'input', wait=.8)
        d.check('Monitor Input switches: these keys follow', d.calls()[-1] == 'input 3 17' and d.pic('L') == look('border-pc-off'), d.calls())
        d.check('keep awake counts these keys too', 'keep awake: on' in d.log())
        await d.send('sendToPlugin', 'L', 'side', {}, .3); p = d.panel()
        d.check('settings panel', p['side'] == 'auto' and p['block'] == 'on' and p['look'] == 'border' and len(p['inputs']) == 3, p)
        (d.dir / 'gone-3').write_text(''); await asyncio.sleep(5.4)
        d.check('monitor gone: both sides dim', d.pic('L') == look('border-pc-off') and d.pic('S') == look('color-ps5-off'))


async def order():
    async with Deck('order') as d:
        # Opening a page can bring the right key first; four in a row are two pairs.
        await d.appear('r', 'side', SIDE, 4, 0, 0); await d.appear('l', 'side', SIDE, 3, 0, 1.2)
        d.check('right key first: still left PC, right PS5', d.pic('l') == look('border-pc-on') and d.pic('r') == look('border-ps5-off'))
        await d.appear('l2', 'side', SIDE, 5, 0, 0); await d.appear('r2', 'side', SIDE, 6, 0, 1.2)
        d.check('two pairs in a row', d.pic('l2') == look('border-pc-on') and d.pic('r2') == look('border-ps5-off'))
        await d.appear('other', 'side', SIDE, 4, 1, .4)
        d.check('the row below is apart', d.pic('other') == look('border-pc-on'))


async def switches():
    async with Deck('hdr+night') as d:
        await d.appear('H', 'hdr', col=0); await d.appear('N', 'night', col=1); await d.appear('T', 'hdr', {'screen': TOP, 'look': 'icon'}, 2); await d.appear('X', 'hdr', {'screen': LEFT}, 3)
        d.check('both off: dim', d.pic('H') == look('border-hdr-off') and d.pic('N') == look('border-night-off'))
        await d.press('H', 'hdr', wait=0); await asyncio.sleep(.1)
        d.check('HDR shows at once what it goes to', d.pic('H') == look('border-hdr-on'))
        await d.press('H', 'hdr', wait=1.6)
        d.check('HDR on for the two displays that have it, once', sorted(d.calls()) == ['hdr 2 on', 'hdr 3 on'], d.calls())
        d.check('the key of one display follows, in its own look', d.pic('T') == look('icon-hdr-on'))
        await d.press('T', 'hdr', wait=1.2); d.check('one display off, the other stays', d.calls()[2:] == ['hdr 2 off'] and d.pic('H') == look('border-hdr-on'), d.calls())
        await d.press('H', 'hdr', wait=1.2); d.check('off when one of them is on', d.calls()[3:] == ['hdr 3 off'] and d.pic('H') == look('border-hdr-off'), d.calls())
        await d.press('X', 'hdr'); d.check('a display without HDR: a warning', d.alerts('X') == 1 and len(d.calls()) == 4)
        await d.press('N', 'night'); d.check('Night light on', d.calls()[-1] == 'night on' and d.pic('N') == look('border-night-on'))
        await d.press('N', 'night'); d.check('Night light off', d.calls()[-1] == 'night off' and d.pic('N') == look('border-night-off'))
        await d.send('didReceiveSettings', 'N', 'night', {'settings': {'look': 'color', 'color': '#f2d16b'}})
        d.check('a light color of your own', d.pic('N') == look('color-light-night-off') and d.pic('H') == look('border-hdr-off'))


async def broken():
    s = displays(); s['night'] = None
    for x in s['screens']: x['stuck'] = True
    s['screens'][0]['brightness'] = None
    async with Deck('stuck', state=s) as d:
        await d.appear('H', 'hdr'); await d.appear('N', 'night', col=1); await d.appear('D', 'screen'); await d.appear('E', 'screen', {'screen': EDGE}, 1, wait=.6)
        await d.press('H', 'hdr', wait=1.5); d.check('HDR refused: a warning and off again', d.alerts('H') == 1 and d.pic('H') == look('border-hdr-off'))
        await d.press('N', 'night'); d.check('no Night light: a warning', d.alerts('N') == 1)
        await d.send('dialRotate', 'E', 'screen', {'ticks': 2, 'pressed': False}); await d.press('E', 'screen', .6); d.check('a display without brightness: nothing happens', not d.calls(), d.calls())
        before = d.pic('D'); await d.send('dialRotate', 'D', 'screen', {'ticks': 2, 'pressed': False}, 3.2)
        d.check('displays refuse: the dial goes back to the real level', d.pic('D') == before and d.p.poll() is None)
        await d.appear('L', 'side', SIDE); await d.press('L', 'side')
        await d.appear('R', 'side', {}, 1, wait=.4); await d.press('R', 'side'); d.check('monitor refuses the input: the key you pressed warns', d.alerts('R') == 1 and d.alerts('L') == 0)


async def dial():
    async with Deck('dial') as d:
        await d.appear('D', 'screen', wait=.8)
        d.check('starts with the average of all', d.pic('D') is not None and d.calls() == [])
        await d.send('dialRotate', 'D', 'screen', {'ticks': 1, 'pressed': False}, .4)
        d.check('a step goes to 70%, with the difference kept', d.lights() == {3: 74, 2: 69, 1: 69, 6: 69, 5: 69}, d.lights())
        n = len(d.pics('D'))
        for _ in range(30): await d.send('dialRotate', 'D', 'screen', {'ticks': 1, 'pressed': False}, .015)
        await asyncio.sleep(.5)
        d.check('turning on to the end', set(d.lights().values()) == {100}, d.lights())
        d.check('at most about ten pictures a second', len(d.pics('D')) - n <= 12, len(d.pics('D')) - n)
        for _ in range(3): await d.send('dialRotate', 'D', 'screen', {'ticks': -4, 'pressed': False}, .1)
        await asyncio.sleep(.4); d.check('back down: the same difference again', d.lights()[3] - d.lights()[1] == 5 and d.lights()[3] == 49, d.lights())
        # choose a display
        await d.send('dialDown', 'D', 'screen', wait=.05); await d.send('dialRotate', 'D', 'screen', {'ticks': 1, 'pressed': True}, .05); await d.send('dialUp', 'D', 'screen', wait=.7)
        d.check('press and turn chooses the main display, without a click', d.saved('D')[-1]['screen'] == MAIN and not any('hdr' in c for c in d.calls()), d.saved('D'))
        await d.send('dialRotate', 'D', 'screen', {'ticks': 2, 'pressed': False}, .4)
        d.check('then only that one changes', d.lights()[3] == 55 and d.lights()[1] == 44, d.lights())
        names = []
        for _ in range(5): await d.send('touchTap', 'D', 'screen', {'hold': False}, .1); names.append(d.saved('D')[-1]['screen'])
        d.check('tap goes along all of them: left, top, edge, right, all', names == [LEFT, TOP, EDGE, RIGHT, 'all'], names)
        # presses
        await d.press('D', 'screen', wait=1.4); d.check('click: HDR on both', sorted(c for c in d.calls() if 'hdr' in c) == ['hdr 2 on', 'hdr 3 on'])
        await d.press('D', 'screen', wait=.05); await d.press('D', 'screen', wait=.6)
        l = d.lights(); d.check('double-click: fixed brightness, no HDR', round(sum(l.values()) / 5) == 70 and sum('hdr' in c for c in d.calls()) == 2, l)
        before = d.lights()
        await d.press('D', 'screen', .6, .5); d.check('hold: evening, all at 25% and Night light', set(d.lights().values()) == {25} and d.calls().count('night on') == 1, d.lights())
        d.check('what to go back to is on disk', len(json.loads((d.dir / 'evening.json').read_text())['Screens']) == 5)
        await d.press('D', 'screen', .6, .5); d.check('hold again: everything back', d.lights() == before and d.calls()[-6:].count('night off') == 1, (before, d.lights()))
        # panel
        await d.send('sendToPlugin', 'D', 'screen', {'rename': LEFT, 'name': 'Left'}, .3); p = d.panel()
        d.check('settings panel with names', [s['label'] for s in p['screens']] == ['MAIN4K', 'Left', 'WIDE34', 'STRIP14', 'SIDE25 right'], [s['label'] for s in p['screens']])
        await d.send('sendToPlugin', 'D', 'screen', {'skip': [EDGE, RIGHT]}, .2); k = d.lights(); await d.send('dialRotate', 'D', 'screen', {'ticks': -2, 'pressed': False}, .4)
        d.check('displays that are not ticked stay as they are', d.lights()[5] == k[5] and d.lights()[6] == k[6] and d.lights()[3] < k[3], d.lights())
        await d.send('sendToPlugin', 'D', 'screen', {'reset': 'all'}, .2); d.check('reset', d.saved('D')[-1] == {}, d.saved('D')[-1])
        await d.appear('K', 'screen', {'screen': TOP, 'lock': True}, 1, wait=.3); t = d.lights()[2]
        await d.send('dialDown', 'K', 'screen', wait=.05); await d.send('dialRotate', 'K', 'screen', {'ticks': 1, 'pressed': True}, .05); await d.send('dialUp', 'K', 'screen', wait=.4)
        d.check('locked: press and turn is 1% on that display', d.lights()[2] == t + 1 and not d.saved('K'), (t, d.lights()))


async def brands():
    """Monitors of other brands: one that needs seconds to say nothing, one that takes a brightness but does not tell it."""
    s = displays(); s['screens'][2]['slow'] = 1500; s['screens'][2]['mute'] = True
    s['screens'][1]['mute'] = True; s['screens'][0]['brightness'] = 20
    async with Deck('brands', state=s) as d:
        await d.appear('D', 'screen', wait=2.5)
        n = len(d.calls()); await d.send('dialRotate', 'D', 'screen', {'ticks': 1, 'pressed': False}, .3)
        first = [c for c in d.calls()[n:] if c.startswith('brightness')]
        d.check('turning works at once, also those that tell nothing', len(first) == 5, d.calls())
        for _ in range(12): await d.send('dialRotate', 'D', 'screen', {'ticks': 2, 'pressed': False}, .05)
        await asyncio.sleep(.4); d.check('the darkest one also gets to 100%', set(d.lights().values()) == {100}, d.lights())
        late = 0
        for _ in range(24):
            n = len(d.calls()); await d.send('dialRotate', 'D', 'screen', {'ticks': -1 if _ % 2 == 0 else 1, 'pressed': False}, .5)
            late += len(d.calls()) == n
        d.check('it keeps up for 12 seconds', late == 0, late)
        d.check('and the slow one is asked for its inputs once', d.calls().count('asked 1') == 1, d.calls().count('asked 1'))
    async with Deck('missed') as d:
        await d.appear('D', 'screen', wait=.8); (d.dir / 'missed').write_text('')
        await d.appear('E', 'screen', col=1, wait=.8); await d.send('dialRotate', 'D', 'screen', {'ticks': 1, 'pressed': False}, .4)
        d.check('a missed answer changes nothing', d.lights() == {3: 74, 2: 69, 1: 69, 6: 69, 5: 69}, d.lights())


async def restart():
    was = {'Night': True, 'Screens': {MAIN: 80, LEFT: 60}}
    s = displays(); s['night'] = True
    async with Deck('restart', state=s, files={'evening.json': json.dumps(was)}) as d:
        await d.appear('D', 'screen', wait=.8); await d.press('D', 'screen', .6, .5)
        d.check('evening from before a restart goes back', d.lights()[3] == 80 and d.lights()[1] == 60 and d.calls().count('night off') == 1, d.calls())
    async with Deck('garbage', files={'evening.json': '{"Screens":null', 'monitors.json': 'x', 'detached.json': '7'}) as d:
        await d.appear('D', 'screen', wait=.8); d.check('broken files do not stop it', d.pic('D') and d.p.poll() is None)


async def lent():
    async with Deck('lent') as d:
        await d.appear('D', 'screen', wait=.8)
        got = []
        class P(asyncio.Protocol):
            def data_received(self, data): got.extend(json.loads(x) for x in data.split(b'\n') if x.strip())
        t, _ = await asyncio.get_running_loop().create_pipe_connection(P, r'\\.\pipe' + '\\' + d.pipe + 'Cover.com.stan.monitor')
        say = lambda m: t.write((json.dumps(m) + '\n').encode())
        say({'cmd': 'dials', 'device': 'D'}); await asyncio.sleep(.2); say({'cmd': 'cover', 'contexts': ['D']}); await asyncio.sleep(.2)
        d.check('its dial can be borrowed', got and got[0]['dials'] == [{'context': 'D', 'column': 0}], got)
        n = len(d.pics('D')); await d.send('dialRotate', 'D', 'screen', {'ticks': 1, 'pressed': False}, .3)
        d.check('while lent it does not turn or draw', not d.calls() and len(d.pics('D')) == n)
        t.close(); await asyncio.sleep(.5); layouts = [m['payload']['layout'] for m in d.out if m['event'] == 'setFeedbackLayout']
        d.check('and it comes back in its own layout', layouts[-1] == 'layouts/screen.json' and len(d.pics('D')) > n, layouts)
        await d.send('dialRotate', 'D', 'screen', {'ticks': 1, 'pressed': False}, .4); d.check('turning works again', len(d.calls()) == 5, d.calls())


BAD = [{}, {'monitor': ''}, {'monitor': 7}, {'monitor': 'gone'}, {'monitor': MAIN}, {'monitor': MAIN, 'enabled': []}, {'monitor': MAIN, 'enabled': ['x', None, 17]}, {'monitor': MAIN, 'enabled': 'no', 'names': 3, 'devices': [1], 'icons': {'15': 5}},
       {'monitor': MAIN, 'enabled': [15, 17], 'names': {'15': 4}, 'style': 9}, {'look': 5, 'color': 'red', 'side': [], 'block': 1}, {'screen': 3, 'skip': 'a', 'step': 'many', 'normal': -4, 'evening': None, 'lock': 'yes', 'click': {}, 'warm': 0},
       {'screen': 'gone', 'skip': [None, 4, MAIN, TOP, LEFT, RIGHT, EDGE], 'color': '#zzzzzz', 'look': 'color'}]


async def bad():
    async with Deck('bad settings') as d:
        for a in ('input', 'side', 'hdr', 'night', 'screen'):
            for i, s in enumerate(BAD):
                await d.appear(f'{a}{i}', a, s, i % 8, 0, .01)
            await d.send('willAppear', a + 'n', a, {'settings': None}, .01); await d.send('willAppear', a + 'm', a, {}, .01); await d.send('willAppear', a + 't', a, {'settings': 'text', 'isInMultiAction': True}, .01)
        await asyncio.sleep(1)
        for a in ('input', 'side', 'hdr', 'night', 'screen'):
            for i in range(len(BAD)):
                await d.press(f'{a}{i}', a, .01, .01)
                if a == 'screen': await d.send('dialRotate', f'{a}{i}', a, {'ticks': 1, 'pressed': i % 2 == 0}, .01); await d.send('dialRotate', f'{a}{i}', a, {'ticks': 'x'}, .01); await d.send('touchTap', f'{a}{i}', a, {}, .01)
                await d.send('sendToPlugin', f'{a}{i}', a, {}, .01)
        await asyncio.sleep(6)
        d.check('empty, half and wrong settings: it goes on', d.p.poll() is None)
        missing = [f'{a}{i}' for a in ('input', 'side', 'hdr', 'night', 'screen') for i in range(len(BAD)) if not d.pics(f'{a}{i}')]
        d.check('and every key and dial has a picture', not missing, missing)
        errors = [x for x in d.log().split('\n') if 'error:' in x or 'render' in x]; d.check('without errors in the log', not errors, errors[:4])


async def same():
    """The Monitor Input key: the same pictures and switches as the old version, for old, half and wrong settings."""
    old_keys = [{}, {'monitor': MAIN}, {'monitor': MAIN, 'enabled': [15, 17]}, {'monitor': MAIN, 'enabled': [15, 17], 'previous': 'long', 'showText': False}, {**SIDE, 'defaults': 2, 'style': 'glow', 'showText': False},
                {**SIDE, 'defaults': 2}, {**SIDE, 'style': 'icon'}, {**SIDE, 'style': 'basic', 'click': 'second', 'doubleClick': 'pc', 'hold': 'none'}, {**SIDE, 'style': 'tile', 'defaults': 2, 'click': 'pc'}, {**SIDE, 'monitor': 'gone'},
                {'monitor': EDGE, 'enabled': [15, 17, 18], 'names': {'17': 'Xbox', '18': 'Laptop'}}, {'monitor': LEFT, 'monitorName': 'Links', 'enabled': [15, 18]}, {'style': 'odd', 'monitor': TOP}]
    async def run(exe, name):
        async with Deck(name, exe) as d:
            shown = []
            for i, s in enumerate(old_keys): await d.appear(f'k{i}', 'input', s, i % 8, 0, .1)
            await asyncio.sleep(.5)
            for i in range(len(old_keys)):
                await d.press(f'k{i}', 'input', wait=.5); shown.append(d.pic(f'k{i}'))
                await d.press(f'k{i}', 'input', wait=.05); await d.press(f'k{i}', 'input', wait=.5); shown.append(d.pic(f'k{i}'))
                await d.press(f'k{i}', 'input', .6, .2); shown.append(d.pic(f'k{i}'))
            panels = []
            for i in range(len(old_keys)): await d.send('sendToPlugin', f'k{i}', 'input', {}, .1); panels.append({k: v for k, v in d.panel().items() if k not in ('side', 'look', 'color', 'block', 'blockShows')})
            return shown, d.calls(), [d.saved(f'k{i}') for i in range(len(old_keys))], [d.alerts(f'k{i}') for i in range(len(old_keys))], panels, d
    (a, ac, asv, aa, ap, d), (b, bc, bs, ba, bp, _) = await asyncio.gather(run(EXE, 'same-new'), run(OLD, 'same-old'))
    d.check(f'Monitor Input: {len(a)} pictures equal to the old version', a == b and None not in a, [i for i, (x, y) in enumerate(zip(a, b)) if x != y])
    d.check(f'Monitor Input: the same {len(ac)} switches', ac == bc and len(ac) > 10, (ac, bc))
    d.check('Monitor Input: the same saved settings, warnings and panel', asv == bs and aa == ba and ap == bp, (aa, ba))


def night_light():
    """The registry value, on a copy: not on Windows itself. Checked by a small program inside the plugin."""
    r = subprocess.run([str(EXE), '--night-check', str(Path(tempfile.gettempdir()) / f'night{os.getpid()}.txt')])
    text = (Path(tempfile.gettempdir()) / f'night{os.getpid()}.txt').read_text()
    results.append(r.returncode == 0); print('ok  ' if r.returncode == 0 else 'FAIL', '[night value]', text)


async def main():
    look('border-pc-on')
    night_light()
    parts = [side(), order(), switches(), broken(), dial(), brands(), restart(), lent(), bad()] + ([same()] if OLD else [])
    for r in await asyncio.gather(*parts, return_exceptions=True):
        if isinstance(r, BaseException): results.append(False); print('FAIL', repr(r))
    print(f'{sum(results)}/{len(results)}'); sys.exit(sum(results) != len(results))

asyncio.run(main())
