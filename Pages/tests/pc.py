"""A made up Stream Deck for the PC Key: does it draw, move at a press, and choose between click, double-click and hold?
Nothing is pressed for real: the keys in this test do not exist, so the plugin only says what it would have done.

    python Pages/tests/pc.py <folder with the built plugin> [folder for a picture]        (needs: pip install websockets)
"""
import asyncio, base64, glob, json, os, subprocess, sys
import websockets

LOG = os.environ['APPDATA'] + '/StanPages/plugin.log'


async def main():
    pictures, alerts, ready = {}, [], asyncio.Event(); sock = None

    async def on(ws):
        nonlocal sock
        sock = ws
        async for t in ws:
            m = json.loads(t)
            if m['event'] == 'setImage': pictures.setdefault(m['context'], []).append(m['payload']['image'])
            if m['event'] == 'showAlert': alerts.append(m['context'])
            ready.set()

    async def tell(event, does, settings): await sock.send(json.dumps({'event': event, 'context': does, 'device': 'd', 'action': 'com.stan.pages.pc', 'payload': {'settings': {'does': does, **settings}, 'coordinates': {'column': 0, 'row': 0}}}))
    def said(): return [x.split('pc key: ')[1].split(':')[0].split(' ')[-1] for x in open(LOG, encoding='utf-8').read()[start:].splitlines() if 'pc key: ' in x]

    good = True
    def check(what, got, want):
        nonlocal good
        good &= got == want; print('ok  ' if got == want else 'FAIL', what, got)

    async with websockets.serve(on, '127.0.0.1', 0, max_size=None) as srv:
        exe = [f for f in glob.glob(sys.argv[1] + '/*.exe') if 'createdump' not in f][0]
        plugin = subprocess.Popen([exe, '-port', str(srv.sockets[0].getsockname()[1]), '-pluginUUID', 'x', '-registerEvent', 'registerPlugin', '-info', '{}'])
        try:
            await asyncio.wait_for(ready.wait(), 20)
            for does in ('lock', 'screenshot', 'text', 'clipboard', 'downloads', 'tasks', 'desktop'):
                await tell('willAppear', does, {}); await asyncio.sleep(.3); n = len(pictures.get(does, []))
                # a key that does not exist: it moves, but nothing happens on this PC
                await tell('keyDown', does, {'keys': 'None1'}); await tell('keyUp', does, {'keys': 'None1'}); await asyncio.sleep(1.2)
                check(f'{does}: drawn, moves at a press', (n > 0, len(pictures[does]) - n > 5), (True, True))
                if len(sys.argv) > 2: open(f'{sys.argv[2]}/pc-{does}.png', 'wb').write(base64.b64decode(pictures[does][-1].split(',')[1]))
            s = {'keys': 'Click1', 'keys2': 'Double1', 'keysHold': 'Hold1'}
            async def press(times, held):
                global start
                start = len(open(LOG, encoding='utf-8').read())
                for _ in range(times): await tell('keyDown', 'lock', s); await asyncio.sleep(held); await tell('keyUp', 'lock', s); await asyncio.sleep(.05)
                await asyncio.sleep(.6); return said()
            check('one click', await press(1, .05), ['Click1']); check('double-click', await press(2, .05), ['Double1']); check('hold', await press(1, .7), ['Hold1']); check('click again', await press(1, .05), ['Click1'])
        finally: plugin.kill()
    for text, want in (('Ctrl+Shift+T', '11 10 54'), ('Win+Shift+S', '5B 10 53'), ('Ctrl+Alt+F9', '11 12 78'), ('Ctrl+Alt+PrtSc', '11 12 2C'), ('Foo', 'unknown')):
        check(text, subprocess.run([exe, '--keys', text], capture_output=True, text=True).stdout.strip(), want)
    sys.exit(0 if good else 1)

asyncio.run(main())
