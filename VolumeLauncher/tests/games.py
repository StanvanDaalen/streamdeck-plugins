"""Game Picture and Game Sort against a pretended Stream Deck, with settings of their own. No game is started.
python games.py <VolumeLauncher.exe> <folder for settings and pictures>"""
import asyncio, base64, json, os, subprocess, sys
import websockets

EXE, DIR = sys.argv[1:3]
GP, GS, GK = ('com.stan.gamevolume.' + x for x in ('gamepicture', 'gamesort', 'gamekey'))
images, settings, sent, shown, bad = {}, {}, [], [], 0


def check(what, ok):
    global bad
    bad += not ok
    print('ok  ' if ok else 'FOUT', what)


async def main():
    ready = asyncio.get_running_loop().create_future()

    async def hear(ws):
        ready.set_result(ws)
        async for m in ws:  # it ends with an error when the plugin is stopped
            m = json.loads(m)
            if m['event'] == 'setImage': images[m['context']] = m['payload']['image']; sent.append(m['context']); shown.append((m['context'], m['payload']['image']))
            if m['event'] == 'setSettings': settings[m['context']] = m['payload']
            if m['event'] == 'sendToPropertyInspector': settings['pi'] = m['payload']

    async with websockets.serve(hear, '127.0.0.1', 0, max_size=None) as server:
        port = server.sockets[0].getsockname()[1]
        os.makedirs(DIR, exist_ok=True)
        p = subprocess.Popen([EXE, '-port', str(port), '-pluginUUID', 'test', '-registerEvent', 'registerPlugin', '-info', '{}'], env={**os.environ, 'GAMEVOLUME_DIR': DIR})
        try:
            ws = await asyncio.wait_for(ready, 15)

            async def say(event, ctx, action, col, row, s=None):
                await ws.send(json.dumps({'event': event, 'context': ctx, 'action': action, 'device': 'd',
                                          'payload': {'settings': s or {}, 'coordinates': {'column': col, 'row': row}, 'controller': 'Keypad', 'isInMultiAction': False}}))

            for i in range(9): await say('willAppear', f'p{i}', GP, i % 3, i // 3)
            games = json.load(open(os.path.join(DIR, 'games.json')))
            for i, g in enumerate(games): await say('willAppear', f'g{i}', GK, 3 + i % 4, i // 4, {'gameId': g, 'keyStyle': 'art', 'sorted': True})
            await say('willAppear', 's', GS, 8, 0)
            await asyncio.sleep(9)
            check('all nine keys have a picture', all(f'p{i}' in images for i in range(9)))
            check('each its own piece', len({images[f'p{i}'] for i in range(9)}) == 9)
            check('all game keys have a picture', all(f'g{i}' in images for i in range(len(games))))
            own = [images[f'g{i}'] for i in range(len(games))]
            n = len(sent); await asyncio.sleep(3)
            check(f'nothing is sent while nothing changes ({len(sent) - n})', len(sent) - n <= 2)
            # The page opens again, its keys one by one: none may show another game first.
            for c in [f'p{i}' for i in range(9)] + [f'g{i}' for i in range(len(games))]: await say('willDisappear', c, GP if c[0] == 'p' else GK, 0, 0)
            await asyncio.sleep(.3); n = len(shown)
            for i in range(9): await say('willAppear', f'p{i}', GP, i % 3, i // 3)
            for i, g in enumerate(games):
                await say('willAppear', f'g{i}', GK, 3 + i % 4, i // 4, {'gameId': g, 'keyStyle': 'art', 'sorted': True}); await asyncio.sleep(.03)
            await asyncio.sleep(2)
            twice = [f'g{i}' for i in range(len(games)) if len({v for c, v in shown[n:] if c == f'g{i}'}) != 1]
            check(f'every game is there at once {twice}', not twice)
            for order in ('last', 'most', 'name', 'own'):
                await say('keyDown', 's', GS, 8, 0); await say('keyUp', 's', GS, 8, 0)
                await asyncio.sleep(1.2)
                now = [images[f'g{i}'] for i in range(len(games))]
                # The game that is open shows its time: when a minute passes only that key gets another picture.
                new, gone = [x for x in now if x not in own], [x for x in own if x not in now]
                if len(new) == len(gone) == 1: own[own.index(gone[0])] = new[0]
                print('    ', order, [games[own.index(x)] if x in own else '?' for x in now])
                check(order + ': the same games', sorted(now) == sorted(own))
                if order == 'own': check('own order is back', now == own)
            await say('sendToPlugin', 'p4', GP, 1, 1)
            await asyncio.sleep(.5)
            check('panel knows its place', settings.get('pi', {}).get('place', {}).items() >= {'size': 3, 'column': 1, 'row': 1}.items())
            for i in range(9): open(os.path.join(DIR, f'eerst{i}.img'), 'wb').write(base64.b64decode(images[f'p{i}'].split(',')[1]))
            mine = {'infoIdle': {'1,1': {'show': 'name', 'at': 'middle'}}, 'info': {'1,1': {'show': 'name', 'at': 'middle'}}}
            before = dict(images)
            await say('didReceiveSettings', 'p4', GP, 1, 1, mine)
            await asyncio.sleep(1.2)
            check('settings go to the whole picture', all(settings.get(f'p{i}') == mine for i in range(9) if i != 4))
            check('and are on the keys', images['p4'] != before['p4'] and images['p6'] != before['p6'])
            for k, v in images.items(): open(os.path.join(DIR, k + '.img'), 'wb').write(base64.b64decode(v.split(',')[1]))
        finally:
            p.terminate()
    print('failed:', bad)


asyncio.run(main())
sys.exit(bad > 0)
