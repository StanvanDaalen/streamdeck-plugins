"""Leaving fullscreen after the main display changed: a real window, without touching the displays.

    dotnet build Monitor/Monitor.csproj -c Release -o Monitor/out
    python Monitor/tests/fullscreen.py

A small window goes to fullscreen on a side display and leaves it with the numbers from before the switch, as Chrome does.
Monitor has to bring it back to that display. Shows a dark window for a few seconds.
"""
import ctypes as C, os, subprocess, sys, tempfile, time, tkinter as tk
from ctypes import wintypes as W
from pathlib import Path
u = C.windll.user32; u.SetProcessDpiAwarenessContext(C.c_void_p(-4))
EXE = Path(__file__).resolve().parents[1] / 'out/Monitor.exe'
mons = []
@C.WINFUNCTYPE(C.c_bool, W.HMONITOR, W.HDC, C.POINTER(W.RECT), W.LPARAM)
def each(h, d, r, l): mons.append((r[0].left, r[0].top, r[0].right, r[0].bottom)); return True
u.EnumDisplayMonitors(0, None, each, 0)
main = next(m for m in mons if m[:2] == (0, 0)); side = min((m for m in mons if m != main), key=lambda m: m[0])
root = tk.Tk(); root.configure(bg='#111'); root.title('Monitor test'); root.update(); h = u.GetAncestor(root.winfo_id(), 2)
CAPTION, results = 0x00CF0000, []

def pump(s):
    end = time.time() + s
    while time.time() < end: root.update(); time.sleep(.02)
def rect(): r = W.RECT(); u.GetWindowRect(h, C.byref(r)); return r.left, r.top, r.right - r.left, r.bottom - r.top
def put(x, y, w, hh): u.SetWindowPos(h, 0, x, y, w, hh, 0x14 | 0x20)
def style(on): s = u.GetWindowLongW(h, -16); u.SetWindowLongW(h, -16, s | CAPTION if on else s & ~CAPTION)
def on(m): x, y, w, hh = rect(); return m[0] <= x + w // 2 < m[2] and m[1] <= y + hh // 2 < m[3]
def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)

home = (side[0] + 200, side[1] + 300, 600, 400)
for name, dx, dy, zoom in (('a normal window', side[0] - main[2] // 2, 0, False), ('up and to the side', side[0] - 900, -200, False), ('a maximized window', side[0] - main[2] // 2, 0, True), ('nothing changed', 0, 0, False)):
    u.ShowWindow(h, 4); style(True); put(*home); pump(.2); style(False); put(side[0], side[1], side[2] - side[0], side[3] - side[1]); pump(.3)
    p = subprocess.Popen([EXE, '--follow', f'{h},{dx},{dy},4'], env=os.environ | {'STAN_MONITOR_TEST': tempfile.mkdtemp()}); pump(1.5)
    check(name + ': in fullscreen it is left alone', rect() == (side[0], side[1], side[2] - side[0], side[3] - side[1]), rect())
    style(True); put(home[0] - dx, home[1] - dy, 600, 400)
    if zoom: u.ShowWindow(h, 3)
    if dx: check(name + ': jumps away by itself', not on(side), rect())
    pump(1.3); check(name + ': back on its own display', on(side) and (zoom and u.IsZoomed(h) or not zoom and max(abs(a - b) for a, b in zip(rect(), home)) <= 1), (rect(), home)); p.wait(10)
root.destroy(); print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
