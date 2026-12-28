"""Does a window really end up in its place, also when the app is slow or moves it back? Real windows, a setup of its own.

    dotnet build Setup/Setup.csproj -c Release -o Setup/tests/out
    python Setup/tests/windows.py

Small windows appear on a side monitor for about half a minute. Your own setups and windows are left alone.
"""
import ctypes as C, json, os, subprocess, sys, tempfile, threading, time, tkinter as tk
from ctypes import wintypes as W
from pathlib import Path
u = C.windll.user32; u.SetProcessDpiAwarenessContext(C.c_void_p(-4)); EXE = Path(__file__).parent / 'out/StanSetup.exe'
DIR = Path(tempfile.mkdtemp()); TAG = 'Setup test window'; results = []
mons = []
@C.WINFUNCTYPE(C.c_bool, W.HMONITOR, W.HDC, C.POINTER(W.RECT), W.LPARAM)
def each(h, d, r, l): mons.append((r[0].left, r[0].top, r[0].right, r[0].bottom)); return True
u.EnumDisplayMonitors(0, None, each, 0); side = min((m for m in mons if m[:2] != (0, 0)), key=lambda m: m[0])
HOME = (side[0] + 60, side[1] + 300, 900, 500)
root = tk.Tk(); root.configure(bg='#111'); root.title(TAG); root.update(); h = u.GetAncestor(root.winfo_id(), 2)

def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)
def rect(): r = W.RECT(); u.GetWindowRect(h, C.byref(r)); return r.left, r.top, r.right - r.left, r.bottom - r.top
def put(x, y, w, hh): u.SetWindowPos(h, 0, x, y, w, hh, 0x14)
def near(a, b=HOME): return max(abs(i - j) for i, j in zip(a, b)) <= 2
def pump(s, each=None):
    end = time.time() + s
    while time.time() < end:
        root.update(); time.sleep(.01)
        if each: each()

env = os.environ | {'STAN_SETUP_DIR': str(DIR), 'STAN_SETUP_ONLY': os.environ.get('ONLY') or Path(sys.executable).stem, 'STAN_SETUP_PORT': '38699', 'STAN_SETUP_CHROME': str(DIR / 'chrome'), 'STAN_SETUP_PLUGINS': 'test-'}
p = subprocess.Popen([EXE, '--console'], env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding='utf-8'); done = threading.Event()
def read():
    for l in p.stdout:
        if l.strip() == 'done': done.set()
        else: print('    ', l.strip())
threading.Thread(target=read, daemon=True).start()
def say(line, each=None):
    done.clear(); p.stdin.write(line + '\n'); p.stdin.flush(); t = time.time()
    while not done.is_set() and time.time() - t < 25: pump(.02, each)
    if each: each()
    return time.time() - t
limits = lambda: json.loads((DIR / 'limits.json').read_text('utf-8-sig')) if (DIR / 'limits.json').exists() else {}
maxed = lambda: [k for a in limits().values() for k in a.values() if k['Found']['MaxW']]
log = lambda: (DIR / 'plugin.log').read_text('utf-8', 'replace') if (DIR / 'plugin.log').exists() else ''
try:
    put(*HOME); pump(.3); say('save T'); check('saved one window', (DIR / 'setups.json').read_text('utf-8-sig').count(TAG) >= 1, (DIR / 'setups.json').read_text('utf-8-sig')[:600])
    put(side[0] + 200, side[1] + 900, 400, 300); s = say('apply T'); check('goes to its place', near(rect()), rect()); print(f'     {s:.1f} s')

    # As Clipper did: busy for a moment, so it goes back to its own width; later it takes any size.
    pump(8.5); put(side[0] + 200, side[1] + 900, 400, 300); until = time.time() + 1.2
    def busy():
        if time.time() < until and rect()[2] > 500: put(*rect()[:2], 500, 500)
    say('apply T', busy); pump(3, busy); check('a busy app still gets its full width', near(rect()), rect()); check('and is not remembered as too small', not maxed(), limits())

    # An app that goes back to its own last place seconds after it was put right.
    pump(6); put(side[0] + 200, side[1] + 900, 400, 300); say('apply T'); pump(2); put(side[0] + 100, side[1] + 1000, 500, 400); pump(2.5)
    check('one that moves by itself is put back', near(rect()), rect()); check('and that is in the log', 'had moved, put back' in log())
    u.ShowWindow(h, 6); pump(2); check('one you minimize stays minimized', u.IsIconic(h)); u.ShowWindow(h, 9); pump(.3)

    # Really cannot get that wide: it does not fight on, and stands at its corner.
    n = log().count('had moved'); fixed = lambda: rect()[2] > 500 and put(*rect()[:2], 500, rect()[3])
    put(side[0] + 200, side[1] + 900, 400, 300); s = say('apply T', fixed); pump(5, fixed); r = rect(); print(f'     {s:.1f} s, {r}')
    check('one that stays small ends calmly', r[2] == 500 and side[0] <= r[0] and r[0] + 500 <= HOME[0] + HOME[2] + 2 and log().count('had moved') - n <= 4, (r, log()[-600:]))
    put(side[0] + 200, side[1] + 900, 400, 300); pump(.3); say('apply T'); pump(1); check('and gets its full width as soon as it can', near(rect()), rect())
finally: p.kill(); root.destroy()
print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
