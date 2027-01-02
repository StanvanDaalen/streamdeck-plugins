"""Three Setup keys as one switch: is the knob on the setup that is open, and is the slot empty when none is? A Stream Deck that is not
real, two small windows on a side monitor for about forty seconds, and setups of its own. Your own setups and windows are left alone.

    dotnet build Setup/Setup.csproj -c Release -o Setup/tests/out
    python Setup/tests/switch.py [folder for the pictures]        (needs: pip install websockets pillow)
"""
import asyncio, base64, ctypes as C, io, json, os, subprocess, sys, tempfile, time, tkinter as tk
from ctypes import wintypes as W
from pathlib import Path
import websockets
from PIL import Image
u = C.windll.user32; u.SetProcessDpiAwarenessContext(C.c_void_p(-4))
u.GetAncestor.restype = W.HWND; u.GetAncestor.argtypes = [W.HWND, W.UINT]; u.ShowWindow.argtypes = [W.HWND, C.c_int]
u.SetWindowPos.argtypes = [W.HWND, W.HWND, C.c_int, C.c_int, C.c_int, C.c_int, W.UINT]
EXE = Path(__file__).parent / 'out/StanSetup.exe'; DIR = Path(tempfile.mkdtemp()); results = []; mons = []; pics = {}; seen = []
OUT = Path(sys.argv[1]) if len(sys.argv) > 1 else None
@C.WINFUNCTYPE(C.c_bool, W.HMONITOR, W.HDC, C.POINTER(W.RECT), W.LPARAM)
def each(h, d, r, l): mons.append((r[0].left, r[0].top, r[0].right, r[0].bottom)); return True
u.EnumDisplayMonitors(0, None, each, 0); side = min((m for m in mons if m[:2] != (0, 0)), key=lambda m: m[0])
root = tk.Tk(); root.withdraw(); wins = []
for i in range(2):
    t = tk.Toplevel(root); t.configure(bg='#111'); t.title(f'Setup test window {i}'); t.update(); wins.append(t)
hw = [u.GetAncestor(t.winfo_id(), 2) for t in wins]
def put(i, dx=0): u.SetWindowPos(hw[i], 0, side[0] + 60 + 520 * i + dx, side[1] + 300, 480, 360, 0x14)
def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)
async def pump(s):
    end = time.time() + s
    while time.time() < end: root.update(); await asyncio.sleep(.01)
env = os.environ | {'STAN_SETUP_DIR': str(DIR), 'STAN_SETUP_ONLY': Path(sys.executable).stem, 'STAN_SETUP_PORT': '38697', 'STAN_SETUP_CHROME': str(DIR / 'chrome'), 'STAN_SETUP_PLUGINS': 'test-'}

def shine(img):
    """Is the knob behind the icon of this key?"""
    return sum(img.getpixel((32, 60))[:3]) / 3 > 95
def knob(): return [k for k in '012' if k in pics and shine(pics[k])]
def icon(k): return max(sum(pics[k].getpixel((x, y))[:3]) / 3 for x in range(50, 95, 2) for y in range(50, 95, 2))
def shot(name):
    if not OUT: return
    w = Image.new('RGB', (3 * 184, 144), (45, 45, 45))
    for i in range(3): w.paste(pics[str(i)], (i * 184, 0), pics[str(i)])
    OUT.mkdir(exist_ok=True, parents=True); w.save(OUT / f'{name}.png')

async def deck(ws):
    await ws.recv()
    async def drain():
        try:
            async for m in ws:
                m = json.loads(m)
                if m['event'] == 'setImage' and ',' in (m['payload'].get('image') or ''):
                    pics[m['context']] = Image.open(io.BytesIO(base64.b64decode(m['payload']['image'].split(',')[1]))).convert('RGBA'); seen.append((time.time(), m['context'], pics[m['context']]))
        except websockets.ConnectionClosed: pass
    asyncio.create_task(drain())
    ids = ['one', 'two', 'three']
    async def send(event, i):
        s = {'setup': ids[i], 'theme': 'orange', 'motion': 'border+icon', 'block': 'b', 'blockColor': '#b4bfd0', 'blockAt': f'0,0,1,1@{i},0@' + ['R', 'LR', 'L'][i], 'blockShows': 'switch'}
        await ws.send(json.dumps({'event': event, 'action': 'com.stan.setup.key', 'context': str(i), 'device': 'd', 'payload': {'settings': s, 'coordinates': {'column': i, 'row': 0}, 'controller': 'Keypad'}}))
    async def press(i, wait): await send('keyDown', i); await asyncio.sleep(.05); await send('keyUp', i); await pump(wait)
    async def until(want, s):
        end = time.time() + s
        while knob() != want and time.time() < end: await pump(.1)
        return knob() == want
    try:
        for i in range(3): await send('willAppear', i)
        await pump(1); shot('1 nothing'); check('at the start nothing is open: an empty slot', knob() == [], knob())
        check('and every icon is as bright', all(icon(k) > 240 for k in '012'), [icon(k) for k in '012'])
        await press(0, .7); shot('2 opening'); check('the knob is there while it opens', knob() == ['0'], knob())
        await pump(4); shot('3 open'); check('and stays when it is open', knob() == ['0'], knob()); check('the others are dim', icon('1') < 190 and icon('0') > 240, (icon('0'), icon('1')))
        seen.clear(); await press(1, 5); check('it goes to the next one', knob() == ['1'], knob())
        n = len([1 for t, k, p in seen if t - seen[0][0] < .6]); check('by sliding', n >= 8, n)
        await pump(8.5) # so long it puts back what an app moves by itself
        check('still open after a while', knob() == ['1'], knob())
        put(1, 90); check('you move its window: nothing is open', await until([], 4), knob()); shot('4 moved')
        put(1); check('exactly back in its place: open again', await until(['1'], 4), knob())
        u.ShowWindow(hw[1], 6); check('you minimize it: nothing is open', await until([], 4), knob()); u.ShowWindow(hw[1], 9); await until(['1'], 4)
        put(0, 50); await pump(3); check('a window of another setup does not matter', knob() == ['1'], knob())
        u.SetWindowPos(hw[1], 0, *side[:2], side[2] - side[0], side[3] - side[1], 0x14); wins[1].overrideredirect(True); wins[1].update(); h = u.GetAncestor(wins[1].winfo_id(), 2)
        u.SetWindowPos(h, 0, *side[:2], side[2] - side[0], side[3] - side[1], 0x14); await pump(3); full = knob(); wins[1].overrideredirect(False); wins[1].update(); put(1)
        check('in fullscreen it is still open', full == ['1'] or h != hw[1], full)
        await until(['1'], 4); put(1, 30); put(0); await pump(.5); await press(0, 9); check('opens the first again', knob() == ['0'], knob())
        await press(2, 4); check('a setup that puts back', knob() == ['2'], knob())
        await press(2, 4); check('put back: the one before it is open again', knob() == ['0'], knob())
        wins[0].destroy(); check('you close its window: nothing is open', await until([], 4), knob())
        for i in range(3): await send('willDisappear', i)
        await pump(.3); seen.clear()
        for i in range(3): await send('willAppear', i)
        await pump(.8); check('the page opens again without a knob that flies in', not any(shine(p) for _, _, p in seen), len(seen))
    finally: over.set()

async def main():
    global over
    over = asyncio.Event(); put(0); put(1); await pump(.4)
    p = subprocess.Popen([EXE, '--console'], env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding='utf-8')
    p.stdin.write('save T\n'); p.stdin.flush()
    while p.stdout.readline().strip() != 'done': await pump(.05)
    p.kill(); file = DIR / 'setups.json'; data = json.loads(file.read_text('utf-8-sig')); text = json.dumps(data)
    base = data if isinstance(data, list) else next(v for v in data.values() if isinstance(v, list)); key = {k.lower(): k for k in base[0]}
    mine = [w for w in base[0][key['windows']] if 'Setup test window' in json.dumps(w)]; check('two windows saved', len(mine) == 2, text[:800])
    first = [w for w in mine if 'window 0' in json.dumps(w)]; second = [w for w in mine if 'window 1' in json.dumps(w)]; made = []
    for i, n, icon_, w, back in [('one', 'AI', 'ai', first, False), ('two', 'Gaming', 'game', second, False), ('three', 'Series', 'tv', second, True)]:
        made.append(json.loads(json.dumps(base[0])) | {key['id']: i, key['name']: n, key['icon'] if 'icon' in key else 'icon': icon_, key['windows']: w, key.get('back', 'back'): back, key.get('others', 'others'): 'leave'})
    base[:] = made; file.write_text(json.dumps(data), 'utf-8')
    async with websockets.serve(deck, '127.0.0.1', 0, max_size=None) as s:
        port = s.sockets[0].getsockname()[1]
        p = subprocess.Popen([EXE, '-port', str(port), '-pluginUUID', 'u', '-registerEvent', 'registerPlugin', '-info', json.dumps({'devices': [{'id': 'd', 'type': 13}]})], env=env)
        try: await asyncio.wait_for(over.wait(), 110)
        finally: p.kill()
asyncio.run(main())
log = (DIR / 'plugin.log').read_text('utf-8', 'replace') if (DIR / 'plugin.log').exists() else ''
check('no errors', 'error' not in log, log[-800:])
print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
