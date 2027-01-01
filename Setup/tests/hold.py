"""Does holding the Be Right Back key lock the PC, and only then? A Stream Deck and a plugin that are not real; nothing is muted and nothing locks.

    dotnet build Setup/Setup.csproj -c Release -o Setup/tests/out
    python Setup/tests/hold.py        (needs: pip install websockets)
"""
import asyncio, json, os, subprocess, sys, tempfile, threading, _winapi
from pathlib import Path
import websockets
EXE = Path(__file__).parent / 'out/StanSetup.exe'; DIR = Path(tempfile.mkdtemp()); results = []; asked = []

def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)

def plugin():
    """Better Spotify, slow: a second and a half before it answers."""
    import time
    while True:
        h = _winapi.CreateNamedPipe(r'\\.\pipe\StanRemote.test-spotify', 3, 0, 1, 4096, 4096, 0, 0)
        try: _winapi.ConnectNamedPipe(h)
        except OSError: pass
        try:
            q = json.loads(_winapi.ReadFile(h, 4096)[0]); time.sleep(1.5); asked.append(q['cmd'])
            _winapi.WriteFile(h, b'{"undo":{"x":1}}\n' if q['cmd'] == 'away' else b'{}\n'); time.sleep(.1)
        except OSError: pass
        _winapi.CloseHandle(h)
threading.Thread(target=plugin, daemon=True).start()

def log(): return [l[20:].split(',')[0].strip() for f in DIR.glob('*.log') for l in f.read_text('utf-8').splitlines()]

async def deck(ws):
    await ws.recv(); asyncio.create_task(drain(ws))
    async def send(event, **settings):
        await ws.send(json.dumps({'event': event, 'action': 'com.stan.setup.brb', 'context': 'key', 'device': 'd', 'payload': {'settings': {'motion': 'peek'} | settings, 'coordinates': {'column': 0, 'row': 0}, 'controller': 'Keypad'}}))
    async def press(hold, wait=2.6):
        n = len(log()); await send('keyDown'); await asyncio.sleep(hold); await send('keyUp'); await asyncio.sleep(wait); return log()[n:]
    try:
        await send('willAppear')
        for what, hold, want in [('a press goes away', .1, ['away: ok']), ('a press comes back', .1, ['back: ok']),
                                 ('holding goes away, then locks', .8, ['away: ok', 'lock']), ('holding while away only locks', .8, ['lock']),
                                 ('a press comes back after that', .1, ['back: ok'])]:
            got = await press(hold); check(what, got == want, got)
        await send('didReceiveSettings', lock=False)
        got = await press(.8); check('turned off: holding only goes away', got == ['away: ok'], got)
        got = await press(.8); check('turned off: holding comes back', got == ['back: ok'], got)
        await send('didReceiveSettings'); n = len(log()); await send('keyDown'); await asyncio.sleep(.2); await send('willDisappear'); await asyncio.sleep(2.6)
        check('the page closes under your finger: no lock', log()[n:] == ['away: ok'], log()[n:])
    finally: over.set()

async def drain(ws):
    try:
        async for _ in ws: pass
    except websockets.ConnectionClosed: pass

async def main():
    global over
    over = asyncio.Event()
    async with websockets.serve(deck, '127.0.0.1', 0, max_size=None) as s:
        port = s.sockets[0].getsockname()[1]
        env = os.environ | {'STAN_SETUP_DIR': str(DIR), 'STAN_SETUP_PORT': '38698', 'STAN_SETUP_CHROME': str(DIR / 'chrome'), 'STAN_SETUP_PLUGINS': 'test-'}
        p = subprocess.Popen([EXE, '-port', str(port), '-pluginUUID', 'u', '-registerEvent', 'registerPlugin', '-info', '{}'], env=env)
        try: await asyncio.wait_for(over.wait(), 50)
        finally: p.kill()
asyncio.run(main())
sys.exit(0 if results and all(results) else 1)
