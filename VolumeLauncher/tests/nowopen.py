"""The Now Open key against a pretended Stream Deck and a pretended Chrome extension. Your own windows stay where they are.
python nowopen.py <VolumeLauncher.exe> <empty folder for settings>"""
import asyncio, glob, json, os, socket, subprocess, sys, time
import websockets

EXE, DIR = sys.argv[1:3]
KEY = 'com.stan.gamevolume.nowopen'
bad = 0


def check(what, ok):
    global bad
    bad += not ok
    print('ok  ' if ok else 'FOUT', what)


def video(service, **more):
    host, url, title = {'youtube': ('www.youtube.com', 'https://www.youtube.com/watch?v=abcdefghijk', 'A Long Video'),
                        'paramount': ('www.paramountplus.com', 'https://www.paramountplus.com/shows/video/abc123/', 'Creating a Monster')}[service]
    return {'host': host, 'url': url, 'title': title, 'artist': 'FBI' if service == 'paramount' else 'Someone', 'album': '', 'page': title, 'playing': True,
            'muted': False, 'live': False, 'used': time.time() * 1000, 'stopped': 0, 'duration': 2600, 'position': 100, 'rate': 1, 'canSeek': True, **more}


def log(): return ''.join(open(f, encoding='utf-8').read() for f in glob.glob(os.path.join(DIR, '*.log')))


async def main():
    with socket.socket() as s: s.bind(('127.0.0.1', 0)); streams = s.getsockname()[1]
    ready = asyncio.get_running_loop().create_future()

    async def hear(ws):
        ready.set_result(ws)
        async for _ in ws: pass

    async with websockets.serve(hear, '127.0.0.1', 0, max_size=None) as server:
        os.makedirs(DIR, exist_ok=True)
        p = subprocess.Popen([EXE, '-port', str(server.sockets[0].getsockname()[1]), '-pluginUUID', 'test', '-registerEvent', 'registerPlugin', '-info', '{}'],
                             env={**os.environ, 'GAMEVOLUME_DIR': DIR, 'GAMEVOLUME_STREAMS_PORT': str(streams)})
        try:
            deck = await asyncio.wait_for(ready, 15)

            async def say(event): await deck.send(json.dumps({'event': event, 'context': 'n', 'action': KEY, 'device': 'd', 'payload': {
                'settings': {}, 'coordinates': {'column': 0, 'row': 0}, 'controller': 'Keypad', 'isInMultiAction': False}}))

            async def reached():
                """Whether presses get to the video; three, as your AI or game may be on the key as well."""
                await asyncio.sleep(2.5); n = len(log())
                for _ in range(3): await say('keyDown'); await say('keyUp'); await asyncio.sleep(.3)
                return 'now open: series' in log()[n:]

            await say('willAppear')
            async with websockets.connect(f'ws://127.0.0.1:{streams}/', origin='chrome-extension://test') as chrome:
                async def tab(stream): await chrome.send(json.dumps({'key': '1:0', 'stream': stream}))
                hour, now = 3600_000, time.time() * 1000
                check('nothing open: no video', not await reached())
                for service in ('youtube', 'paramount'):
                    await tab(video(service)); check(service + ' plays', await reached())
                    await tab(video(service, playing=False, stopped=now - hour)); check(service + ' paused an hour ago', await reached())
                    await tab(video(service, playing=False, stopped=now - 5 * hour)); check(service + ' paused five hours ago: gone', not await reached())
                await tab(video('youtube', playing=False)); check('never played: not there', not await reached())
                await tab(video('youtube', muted=True)); check('muted: not there', not await reached())
                await tab(video('youtube')); await tab(None); check('tab closed: gone', not await reached())
        finally:
            p.terminate()
    print('failed:', bad)


asyncio.run(main())
sys.exit(bad > 0)
