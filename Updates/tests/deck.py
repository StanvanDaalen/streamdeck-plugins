"""A made up Stream Deck for the key Plugin Updates, with a list and plugins of its own.

    dotnet build Updates/Updates.csproj -c Release -o Updates/out
    python Updates/tests/deck.py        (needs: pip install websockets)
"""
import asyncio, json, os, subprocess, sys, tempfile
from pathlib import Path
import websockets

EXE = Path(__file__).resolve().parents[1] / 'out/StreamDeckPlugins.exe'
PC = Path(tempfile.mkdtemp()); PLUGINS = PC / 'Roaming/Elgato/StreamDeck/Plugins'; results = []; images = []


def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)


def text(path, what): path.parent.mkdir(parents=True, exist_ok=True); path.write_text(what, 'utf8')
def have(id, version): text(PLUGINS / f'{id}.sdPlugin/manifest.json', json.dumps({'Version': version}))
def publish(**versions):
    one = lambda i, v: {'id': f'com.stan.{i}', 'name': i, 'version': v, 'about': '', 'needs': '', 'for': 'Keys', 'guide': 'x.md', 'file': f'{i}.streamDeckPlugin', 'size': 1, 'sha256': ''}
    text(PC / 'release/plugins.json', json.dumps({'format': 1, 'groups': [{'name': 'All', 'plugins': [one(*p) for p in versions.items()]}], 'extensions': []}))


async def main():
    ready = asyncio.get_running_loop().create_future()

    async def hear(ws):
        ready.set_result((ws, json.loads(await ws.recv())))
        try:
            async for m in ws:
                m = json.loads(m)
                if m['event'] == 'setImage': images.append(m['payload']['image'])
        except websockets.ConnectionClosed: pass  # the plugin stopped

    async with websockets.serve(hear, '127.0.0.1', 0, max_size=None) as server:
        have('com.stan.a', '1.0.0.0'); have('com.stan.b', '1.0.0.0'); publish(a='1.0.0.0', b='1.0.0.0', c='5.0.0.0')
        p = subprocess.Popen([str(EXE), '-port', str(server.sockets[0].getsockname()[1]), '-pluginUUID', 'u', '-registerEvent', 'registerPlugin', '-info', '{}'], env=os.environ | {'STAN_INSTALL_TEST': str(PC)})
        try:
            ws, hello = await asyncio.wait_for(ready, 15)
            check('it registers', hello == {'event': 'registerPlugin', 'uuid': 'u'}, hello)
            say = lambda event, **more: ws.send(json.dumps({'event': event, 'context': 'k', 'action': 'com.stan.updates.key', 'device': 'd', 'payload': {}} | more))
            async def hold(): images.clear(); await say('keyDown'); await asyncio.sleep(1); await say('keyUp'); await asyncio.sleep(1.5); return images[-1] if images else None
            await say('willAppear'); await asyncio.sleep(3)
            check('a picture comes by itself', images)
            fine = await hold(); check('up to date; one that is not installed does not count', fine)
            publish(a='2.0.0.0', b='1.0.0.0'); one = await hold(); check('an update shows', one and one != fine)
            publish(a='2.0.0.0', b='1.1.0.0'); two = await hold(); check('two updates look different', two not in (None, one, fine))
            have('com.stan.a', '2.0.0.0'); have('com.stan.b', '3.0.0.0'); check('installed: the check mark is back', await hold() == fine)
            (PC / 'release/plugins.json').write_text('{ broken', 'utf8'); await hold(); check('a broken list: it goes on with the last one', p.poll() is None and images and images[-1] == fine)
            images.clear(); place = {'settings': {'block': 'x', 'blockAt': '1,0,3,1@7,0', 'blockColor': '#9aa3b2'}, 'coordinates': {'column': 7, 'row': 0}}
            await say('didReceiveSettings', payload=place); await asyncio.sleep(.7); check('in a block it has the look of the block', images and images[-1] != fine)
            middle = images[-1]; place['coordinates']['column'] = 6; await say('didReceiveSettings', payload=place); await asyncio.sleep(.7); check('moved: a rim of its own', images[-1] != middle)
            await say('willDisappear'); await say('titleParametersDidChange'); await asyncio.sleep(.3); check('still running', p.poll() is None)
            await ws.close(); await asyncio.sleep(1); check('it stops with Stream Deck', p.poll() is not None)
        finally: p.kill()
    print(sum(results), 'of', len(results), 'ok'); sys.exit(not all(results))


asyncio.run(main())
