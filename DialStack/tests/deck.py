"""A made up Stream Deck, plugin and borrower, to test Hold Dial Stack beside the installed one.

    dotnet build DialStack/DialStack.csproj -c Release -o DialStack/out
    python DialStack/tests/deck.py        (needs: pip install websockets)
"""
import asyncio, json, os, subprocess, sys, tempfile
from pathlib import Path
import websockets

EXE = Path(__file__).resolve().parents[1] / 'out/StanDialStack.exe'
T = f'StackTest{os.getpid()}'
ok = []


def check(name, good, more=''):
    ok.append(bool(good)); print(('ok   ' if good else 'FAIL ') + name, '' if good else more)


async def pipe(name, got):
    class P(asyncio.Protocol):
        buf = b''
        def data_received(self, data):
            self.buf += data
            *lines, self.buf = self.buf.split(b'\n')
            got.extend(json.loads(x) for x in lines if x.strip())
    for _ in range(50):
        try: t, _p = await asyncio.get_running_loop().create_pipe_connection(P, r'\\.\pipe' + '\\' + name); break
        except FileNotFoundError: await asyncio.sleep(.1)
    return lambda m: t.write((json.dumps(m) + '\n').encode()), t


async def main():
    deck, link = [], asyncio.get_running_loop().create_future()
    async def serve(ws):
        link.set_result(ws)
        async for m in ws: deck.append(json.loads(m))
    server = await websockets.serve(serve, '127.0.0.1', 0)
    port = server.sockets[0].getsockname()[1]
    env = {**os.environ, 'STAN_COVER_PIPE': T + 'Cover.', 'STAN_DIALSTACK_PIPE': T, 'STAN_DIALSTACK_PLUGINS': tempfile.mkdtemp()}
    p = subprocess.Popen([str(EXE), '-port', str(port), '-pluginUUID', 'x', '-registerEvent', 'reg', '-info', '{}'], env=env)
    try:
        ws = await asyncio.wait_for(link, 10)
        child = []; say, _ = await pipe(T, child)
        async def send(ev, payload=None, **k): await ws.send(json.dumps({'event': ev, 'context': 'dial1', 'action': 'com.stan.dialstack.stack', 'device': 'D', 'payload': payload or {}, **k})); await asyncio.sleep(.2)
        say({'event': 'hello', 'plugin': 'com.stan.hue'})
        kinds = [('a', 'com.stan.hue.dial'), ('b', 'com.stan.hue.color'), ('c', 'com.stan.hue.white'), ('d', 'com.stan.spotify.playlists'), ('e', 'com.stan.spotify.volume'),
                 ('f', 'com.stan.gamevolume.watch'), ('g', 'com.stan.sonos.dial'), ('h', 'com.stan.spotify.player'), ('i', 'com.stan.scarlett.switch')]
        settings = {'current': 0, 'children': [{'id': i, 'action': a, 'settings': {'n': i}} for i, a in kinds]}
        await send('willAppear', {'controller': 'Encoder', 'coordinates': {'column': 2, 'row': 0}, 'settings': settings})
        await asyncio.sleep(.5)
        ids = {m['action']: m['context'] for m in child if m['event'] == 'willAppear'}
        check('old and new Hue dials reach their plugin', set(ids) == {'com.stan.hue.dial', 'com.stan.hue.color', 'com.stan.hue.white'}, ids)
        say({'event': 'setFeedback', 'context': ids['com.stan.hue.dial'], 'payload': {'title': 'one'}}); await asyncio.sleep(.3)
        layout = lambda: [m['payload']['layout'] for m in deck if m['event'] == 'setFeedbackLayout'][-1]
        check('the dial is drawn in its own layout', layout() == 'bin/children/com.stan.hue/layouts/player.json', layout())

        # Lent: the borrower draws and gets the events, the stack keeps quiet.
        got = []; tell, t = await pipe(T + 'Cover.com.stan.dialstack', got)
        tell({'cmd': 'dials', 'device': 'D'}); await asyncio.sleep(.3)
        check('its dial can be borrowed', got and got[0].get('dials') == [{'context': 'dial1', 'column': 2}], got)
        tell({'cmd': 'cover', 'contexts': ['dial1']}); tell({'cmd': 'show', 'context': 'dial1', 'image': 'PIC'}); await asyncio.sleep(.3)
        check('the borrower draws on it', layout() == '$A0' and deck[-1]['payload'].get('full-canvas') == 'PIC', deck[-1])
        n, before = len(deck), len(child)
        say({'event': 'setFeedback', 'context': ids['com.stan.hue.dial'], 'payload': {'title': 'two'}}); await asyncio.sleep(.3)
        check('the stack does not draw over it', len(deck) == n, deck[n:])
        await send('dialRotate', {'ticks': 1}); await send('dialDown'); await asyncio.sleep(.7); await send('dialUp')
        check('turning, pressing and holding go to the borrower only', len(child) == before and [m['event'] for m in got[1:]] == ['dialRotate', 'dialDown', 'dialUp'], (child[before:], got[1:]))
        t.close(); await asyncio.sleep(.5)
        back = [m for m in deck[n:] if m['event'] == 'setFeedback']
        check('it comes back with what was drawn meanwhile', layout().endswith('com.stan.hue/layouts/player.json') and back and back[-1]['payload'].get('title') == 'two', deck[n:])
        check('the hold did not go to the next dial', not any(m['event'] == 'setSettings' for m in deck))

        # As before.
        await send('dialRotate', {'ticks': 3}); check('turning goes to the dial again', child[-1]['event'] == 'dialRotate', child[-1])
        for i, a in kinds[1:]:
            await send('dialDown'); await asyncio.sleep(.6); await send('dialUp')
            now = [m for m in deck if m['event'] == 'setSettings'][-1]['payload']
            if now['children'][now['current']]['action'] != a: check('hold goes to ' + a, False, now['current']); break
        else: check('hold goes to every next dial', True)
        check('settings of every dial are kept', now['children'] == settings['children'], now['children'])
        check('a name for a dial whose plugin is not there', deck[-1]['payload'].get('second') == 'Plugin not running' or any(m.get('payload', {}).get('title') == 'Scarlett Switch' for m in deck[-4:]), deck[-3:])
        for bad in ({}, {'children': None}, {'children': [{}, {'id': 'x'}, {'id': 'y', 'action': 'gone.dial'}], 'current': 9}): await send('willAppear', {'controller': 'Encoder', 'coordinates': {'column': 2}, 'settings': bad})
        check('empty and broken settings do not stop it', p.poll() is None)
        root = EXE.parent / 'children'
        files = [(a, f) for a, f in (('com.stan.hue', 'slider'), ('com.stan.spotify', 'playlists'), ('com.stan.spotify', 'volume'), ('com.stan.gamevolume', 'watch'), ('com.stan.sonos', 'player')) if 'stackIcon' not in (root / a / 'layouts' / (f + '.json')).read_text(encoding='utf-8-sig')]
        check('new layouts have the stack icon', not files, files)
    finally:
        p.kill()
    print(f'{sum(ok)}/{len(ok)}'); sys.exit(sum(ok) != len(ok))

asyncio.run(main())
