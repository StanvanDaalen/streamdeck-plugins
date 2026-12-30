"""A made up Stream Deck for the Pages plugin: does a page that opens from several others lead back to the right one?

    python Pages/tests/back.py <folder with the built plugin> [folder for a picture]        (needs: pip install websockets)
"""
import asyncio, base64, glob, json, os, subprocess, sys
import websockets

NAV = {0: '1', 1: '4', 2: '11', 3: '2', 4: '8', 5: '5', 6: '12'}
# page: (column that is lit there, what that key opens, color)
PAGES = {1: (0, '13', '#7b8495'), 8: (4, '9', '#8a35d6'), 9: (4, '8', '#8a35d6'), 11: (2, '11', '#d10a00'), 5: (5, '5', '#b98a1f')}


async def main():
    sent, pictures, ready = [], {}, asyncio.Event(); sock = None

    async def on(ws):
        nonlocal sock
        sock = ws
        async for t in ws:
            m = json.loads(t)
            if m['event'] == 'switchToProfile': sent.append(m['payload']['page'] + 1)
            if m['event'] == 'setImage': pictures[m['context']] = m['payload']['image']
            ready.set()

    async def tell(event, page, col, settings): await sock.send(json.dumps({'event': event, 'context': f'{page}-{col}', 'device': 'd', 'action': 'com.stan.pages.page', 'payload': {'settings': settings, 'coordinates': {'column': col, 'row': 3}}}))

    def keys(page):
        for c, p in NAV.items():
            s = {'page': p, 'profile': 'Main XL'}
            if page in (13, 14): s['lit'] = 'from'
            elif PAGES[page][0] == c: s |= {'lit': 'on', 'page': PAGES[page][1], 'color': PAGES[page][2], 'here': str(page)}
            yield c, s

    async def show(old, new):
        for c, s in keys(old) if old else (): await tell('willDisappear', old, c, s)
        for c, s in keys(new): await tell('willAppear', new, c, s)
        await asyncio.sleep(.6)

    async def press(page, col):
        sent.clear(); await tell('keyDown', page, col, dict(keys(page))[col]); await asyncio.sleep(.3); return sent[-1] if sent else None

    good = True
    def check(what, got, want):
        nonlocal good
        good &= got == want; print('ok  ' if got == want else 'FAIL', what, got)

    async with websockets.serve(on, '127.0.0.1', 0, max_size=None) as srv:
        exe = [f for f in glob.glob(sys.argv[1] + '/*.exe') if 'createdump' not in f][0]
        plugin = subprocess.Popen([exe, '-port', str(srv.sockets[0].getsockname()[1]), '-pluginUUID', 'x', '-registerEvent', 'registerPlugin', '-info', '{}'])
        try:
            await asyncio.wait_for(ready.wait(), 20); old = None
            for page in (1, 8, 9, 11, 5):
                await show(old, page); await show(page, 13); col = PAGES[page][0]
                if page == 8 and len(sys.argv) > 2:
                    for c in NAV: open(f'{sys.argv[2]}/nav{c}.png', 'wb').write(base64.b64decode(pictures[f'13-{c}'].split(',')[1]))
                check(f'from {page} to the lamps and back:', await press(13, col), page)
                if col: check('   the home key there goes home:', await press(13, 0), 1)
                old = 13
            await show(13, 8); await show(8, 13); await show(13, 14)
            check('from 8 to the lamps to the countries and back:', await press(14, 4), 8)
        finally: plugin.kill()
    sys.exit(0 if good else 1)

asyncio.run(main())
