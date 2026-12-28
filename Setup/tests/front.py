"""Does a window of a setup come in front when windows of other apps are over it? Real windows, a setup of its own.

    dotnet build Setup/Setup.csproj -c Release -o Setup/tests/out
    python Setup/tests/front.py

Dark windows appear on a side monitor for about half a minute. Your own setups are left alone.
"""
import ctypes as C, os, subprocess, sys, tempfile, threading, time, tkinter as tk
from ctypes import wintypes as W
from pathlib import Path
u = C.windll.user32; u.SetProcessDpiAwarenessContext(C.c_void_p(-4))
u.GetAncestor.restype = u.WindowFromPoint.restype = u.GetForegroundWindow.restype = W.HWND
u.GetAncestor.argtypes = [W.HWND, W.UINT]; u.WindowFromPoint.argtypes = [W.POINT]
u.ShowWindow.argtypes = [W.HWND, C.c_int]; u.SetWindowPos.argtypes = [W.HWND, W.HWND, C.c_int, C.c_int, C.c_int, C.c_int, W.UINT]
TAG = 'Setup test window'; mons = []
@C.WINFUNCTYPE(C.c_bool, W.HMONITOR, W.HDC, C.POINTER(W.RECT), W.LPARAM)
def each(h, d, r, l): mons.append((r[0].left, r[0].top, r[0].right, r[0].bottom)); return True
u.EnumDisplayMonitors(0, None, each, 0); side = min((m for m in mons if m[:2] != (0, 0)), key=lambda m: m[0])
HOME = (side[0] + 60, side[1] + 300, 900, 500); MID = W.POINT(HOME[0] + 450, HOME[1] + 250)
top = lambda t: u.GetAncestor(t.winfo_id(), 2)

if '--cover' in sys.argv:
    # Another app: kinds of windows over the one of the setup, the last one in front.
    kinds = sys.argv[sys.argv.index('--cover') + 1].split(','); root = tk.Tk(); root.withdraw(); wins = []
    for k in kinds:
        t = tk.Toplevel(root); t.configure(bg='#223'); t.title('Cover ' + k); t.update()
        if k == 'full':
            t.overrideredirect(True); t.update(); u.SetWindowPos(top(t), 0, side[0], side[1], side[2] - side[0], side[3] - side[1], 0x40)
        else:
            u.SetWindowPos(top(t), 0, side[0] + 30, side[1] + 250, 980, 650, 0x40)
            if k == 'max': t.update(); u.ShowWindow(top(t), 3)
        for z in (-1, -2): u.SetWindowPos(top(t), z, 0, 0, 0, 0, 0x13)
        t.update(); wins.append(t)
    def again(n):
        # An app that comes in front once more by itself.
        u.SetWindowPos(top(wins[-1]), -1, 0, 0, 0, 0, 0x13); u.SetWindowPos(top(wins[-1]), -2, 0, 0, 0, 0, 0x13)
    def listen():
        for l in sys.stdin: root.after(int(l), again, 0)
    threading.Thread(target=listen, daemon=True).start(); root.mainloop(); sys.exit()

results = []; DIR = Path(tempfile.mkdtemp())
def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)
root = tk.Tk(); root.configure(bg='#111'); root.title(TAG); root.update(); h = top(root)
def pump(s):
    end = time.time() + s
    while time.time() < end: root.update(); time.sleep(.01)
def front():
    x = u.GetAncestor(u.WindowFromPoint(MID), 2); b = C.create_unicode_buffer(99); u.GetWindowTextW(W.HWND(x), b, 99); return b.value
env = os.environ | {'STAN_SETUP_DIR': str(DIR), 'STAN_SETUP_ONLY': 'python', 'STAN_SETUP_PORT': '38698', 'STAN_SETUP_CHROME': str(DIR / 'chrome'), 'STAN_SETUP_PLUGINS': 'test-'}
p = subprocess.Popen([Path(__file__).parent / 'out/StanSetup.exe', '--console'], env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding='utf-8'); done = threading.Event()
def read():
    for l in p.stdout:
        if l.strip() == 'done': done.set()
        else: print('    ', l.strip())
threading.Thread(target=read, daemon=True).start()
def say(line):
    done.clear(); p.stdin.write(line + '\n'); p.stdin.flush(); t = time.time()
    while not done.is_set() and time.time() - t < 25: pump(.02)
def case(what, kinds, want=TAG, raises=None, wait=.6):
    cover = subprocess.Popen([Path(sys.executable).with_name('pythonw.exe'), __file__, '--cover', kinds], stdin=subprocess.PIPE, text=True)
    try:
        pump(1.5)
        if not front().startswith('Cover'): check(what + ' (the test itself: nothing covers the window)', False, front()); return
        if raises: cover.stdin.write(f'{raises}\n'); cover.stdin.flush()
        say('apply T'); pump(wait); check(what, front().startswith(want), 'in front: ' + front())
    finally: cover.kill(); pump(3.5) # until Setup no longer looks after the last press
try:
    u.SetWindowPos(h, 0, *HOME, 0x14); pump(.3); say('save T')
    case('comes in front of two other apps', 'normal,normal')
    case('comes in front when a fullscreen window is behind those apps', 'full,max,max')
    case('comes in front again after an app that opens late', 'normal,normal', raises=1500, wait=2.5)
    case('stays behind a game or video in fullscreen', 'normal,full', want='Cover full')
finally: p.kill(); root.destroy()
print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
