"""Does a minimized window open where it should, and stay open when you open it? Real windows, a setup of its own.

    dotnet build Setup/Setup.csproj -c Release -o Setup/tests/out
    python Setup/tests/minimized.py

Small windows appear on a side monitor for about half a minute. Not together with windows.py: both have windows of Python. Your own setups and windows are left alone.
"""
import ctypes as C, json, os, subprocess, sys, tempfile, threading, time, tkinter as tk
from ctypes import wintypes as W
from pathlib import Path
u = C.windll.user32; u.SetProcessDpiAwarenessContext(C.c_void_p(-4)); EXE = Path(__file__).parent / 'out/StanSetup.exe'
DIR = Path(tempfile.mkdtemp()); TAG = 'Setup test minimized'; results = []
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

env = os.environ | {'STAN_SETUP_DIR': str(DIR), 'STAN_SETUP_ONLY': os.environ.get('ONLY') or Path(sys.executable).stem, 'STAN_SETUP_PORT': '38698', 'STAN_SETUP_CHROME': str(DIR / 'chrome'), 'STAN_SETUP_PLUGINS': 'test-'}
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
def click(): # Alt, with a key that does nothing so no menu opens: the plugin sees that you did something
    for k, f in ((0x12, 0), (0xE8, 0), (0xE8, 2), (0x12, 2)):
        u.keybd_event(k, 0, f, 0)
        if k == 0xE8 and not f: time.sleep(.08)
def setup(area):
    f = DIR / 'setups.json'; s = json.loads(f.read_text('utf-8-sig')); w = s[0]['windows'][0]; s[0]['pick'] = True
    w['spot'] = dict(w['place'], state='min', part='free', area=area); f.write_text(json.dumps(s), 'utf-8')
def start():
    global p
    p.kill(); p.wait(); p = subprocess.Popen([EXE, '--console'], env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding='utf-8'); threading.Thread(target=read, daemon=True).start()
wide, high = side[2] - side[0], side[3] - side[1]
def at(a): r = rect(); return abs(r[0] - side[0] - a[0] * wide) < 20 and abs(r[1] - side[1] - a[1] * high) < 60 and abs(r[2] - (a[2] - a[0]) * wide) < 30 and abs(r[3] - (a[3] - a[1]) * high) < 60
try:
    put(*HOME); pump(.3); say('save T')
    A, B = [.1, .1, .7, .5], [.2, .4, .9, .8]
    setup(A); start(); say('apply T'); check('it is minimized', u.IsIconic(h))
    click(); u.ShowWindow(h, 9); pump(3); check('you open it at once: it stays open', not u.IsIconic(h)); check('in the place and size of the setup', at(A), rect())
    put(side[0] + 200, side[1] + 900, 400, 300); u.ShowWindow(h, 6); pump(.3); say('apply T'); click(); u.ShowWindow(h, 9); pump(3)
    check('minimized already: it opens in its place too, and stays open', not u.IsIconic(h) and at(A), rect())
    setup(B); start(); say('apply T'); u.ShowWindow(h, 9); pump(2.5); check('an app that opens by itself is minimized once more', u.IsIconic(h))
    u.ShowWindow(h, 9); pump(3); check('but not again and again', not u.IsIconic(h)); check('and has its new place', at(B), rect())
finally: p.kill(); root.destroy()
print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
