"""A real Chrome window (a profile of its own) in fullscreen on a side display, that Windows tries to put back on the main display.

    dotnet build Monitor/Monitor.csproj -c Release -o Monitor/out
    python Monitor/tests/chrome.py            (needs: pip install websockets)

Chrome is maximized while in fullscreen, with a spot to restore to on the main display: that made it jump there and back.
"""
import asyncio, ctypes as C, json, os, subprocess, sys, tempfile, time, urllib.request, websockets
from ctypes import wintypes as W
from pathlib import Path
u = C.windll.user32; u.SetProcessDpiAwarenessContext(C.c_void_p(-4)); EXE = Path(__file__).resolve().parents[1] / 'out/Monitor.exe'
class WP(C.Structure): _fields_ = [('n', W.UINT), ('f', W.UINT), ('s', W.UINT), ('a', W.POINT), ('b', W.POINT), ('r', W.RECT)]
mons = []; results = []
@C.WINFUNCTYPE(C.c_bool, W.HMONITOR, W.HDC, C.POINTER(W.RECT), W.LPARAM)
def each(h, d, r, l): mons.append((r[0].left, r[0].top, r[0].right, r[0].bottom)); return True
u.EnumDisplayMonitors(0, None, each, 0); main = next(m for m in mons if m[:2] == (0, 0)); side = min((m for m in mons if m != main), key=lambda m: m[0])
def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)
def rect(h): r = W.RECT(); u.GetWindowRect(h, C.byref(r)); return r.left, r.top, r.right, r.bottom
def place(h): p = WP(); p.n = C.sizeof(p); u.GetWindowPlacement(h, C.byref(p)); return p
def spot(h): r = place(h).r; return r.left, r.top, r.right, r.bottom
def on(b, m): return m[0] <= (b[0] + b[2]) // 2 < m[2] and m[1] <= (b[1] + b[3]) // 2 < m[3]
async def go():
    path = next(p for p in (os.environ[k] + r'\Google\Chrome\Application\chrome.exe' for k in ('ProgramFiles', 'ProgramFiles(x86)', 'LOCALAPPDATA')) if os.path.exists(p))
    data = tempfile.mkdtemp(); p = subprocess.Popen([path, f'--user-data-dir={data}', '--remote-debugging-port=9377', '--no-first-run', '--no-default-browser-check', f'--window-position={side[0] + 100},{side[1] + 300}', '--window-size=700,500', '--app=data:text/html,<title>Monitor chrome test</title><body style=background:%23111>'])
    try:
        for _ in range(50):
            await asyncio.sleep(.2); h = u.FindWindowW(None, 'Monitor chrome test')
            if h: break
        v = json.load(urllib.request.urlopen('http://127.0.0.1:9377/json')); page = next(x for x in v if x['type'] == 'page')
        async with websockets.connect(page['webSocketDebuggerUrl']) as ws:
            n = 0
            async def cmd(m, **a):
                nonlocal n; n += 1; await ws.send(json.dumps({'id': n, 'method': m, 'params': a}))
                while (r := json.loads(await ws.recv())).get('id') != n: pass
                return r.get('result')
            wid = (await cmd('Browser.getWindowForTarget'))['windowId']; await cmd('Browser.setWindowBounds', windowId=wid, bounds={'windowState': 'maximized'}); await asyncio.sleep(.6)
            await cmd('Browser.setWindowBounds', windowId=wid, bounds={'windowState': 'fullscreen'}); await asyncio.sleep(1)
            q = place(h); q.r = W.RECT(600, 300, 1500, 1200); q.s = 3; q.f = 0; u.SetWindowPlacement(h, C.byref(q)); u.SetWindowPos(h, 0, side[0], side[1], side[2] - side[0], side[3] - side[1], 0x14); await asyncio.sleep(.8)
            check('the start: fullscreen on the side, its spot on the main display', rect(h) == side and u.IsZoomed(h) and on(spot(h), main), (rect(h), side, bool(u.IsZoomed(h)), spot(h)))
            k = subprocess.Popen([EXE, '--keep', str(W.DWORD(p.pid).value) if False else str(pid(h))], stdout=subprocess.PIPE, env=os.environ | {'STAN_MONITOR_TEST': tempfile.mkdtemp()}); k.stdout.readline()
            check('before the switch its spot is on its own display, nothing visible changed', on(spot(h), side) and rect(h) == side, (spot(h), rect(h)))
            seen = set(); t = time.time(); told = 0
            while time.time() - t < 4:
                if time.time() - t > told: told += 1; u.PostMessageW(h, 0x7E, 32, main[2] | main[3] << 16); u.PostMessageW(h, 0x1A, 0x2F, 0)
                seen.add(rect(h)); await asyncio.sleep(.03)
            check('it never leaves its display', seen == {side}, seen)
            u.SetWindowPos(h, 0, 0, 0, main[2], main[3], 0x14); t = time.time()
            while rect(h) != side and time.time() - t < 3: await asyncio.sleep(.01)
            took = time.time() - t; await asyncio.sleep(1); check(f'shoved to the main display: back in fullscreen, in {took:.2f} s', rect(h) == side and took < .4, (rect(h), took)); k.wait(15)
            # Just before a change it already has the numbers from after it: same size, still fullscreen, on no display.
            to = max((m for m in mons if m != main), key=lambda m: m[0]); ahead = side[0] - to[0], side[1] - to[1], side[2] - to[0], side[3] - to[1]
            k = subprocess.Popen([EXE, '--keep', f'{pid(h)};{to[0]},{to[1]}'], stdout=subprocess.PIPE, env=os.environ | {'STAN_MONITOR_TEST': tempfile.mkdtemp()}); k.stdout.readline()
            check('ready ahead of the change, with the numbers from after it', rect(h) == ahead, (rect(h), ahead)); await asyncio.sleep(1); check('no change after all: back', rect(h) == side, rect(h)); k.wait(15)
            await cmd('Browser.setWindowBounds', windowId=wid, bounds={'windowState': 'normal'}); await asyncio.sleep(1); check('leaving fullscreen works, on its own display', on(rect(h), side) and rect(h) != side, rect(h))
            await cmd('Browser.close')
    finally:
        try: p.wait(5)
        except Exception: p.kill()
def pid(h): d = W.DWORD(); u.GetWindowThreadProcessId(h, C.byref(d)); return d.value
asyncio.run(go()); print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
