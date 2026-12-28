"""Every window stays on its own display while Windows and apps shove them around after a switch: real windows, displays untouched.

    dotnet build Monitor/Monitor.csproj -c Release -o Monitor/out
    python Monitor/tests/keep.py

Shows a few dark windows on the side displays for about half a minute. Needs three displays.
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
main = next(m for m in mons if m[:2] == (0, 0)); rest = sorted((m for m in mons if m != main), key=lambda m: m[0]); left, right = rest[0], rest[-1]
u.GetWindow.restype = u.GetTopWindow.restype = W.HWND; u.GetTopWindow.argtypes = [W.HWND]; u.GetWindow.argtypes = [W.HWND, W.UINT]
CAPTION, results = 0x00CF0000, []
root = tk.Tk(); root.withdraw()
class WP(C.Structure): _fields_ = [('n', W.UINT), ('f', W.UINT), ('s', W.UINT), ('a', W.POINT), ('b', W.POINT), ('r', W.RECT)]
class Win:
    def __init__(s, name, m, x=100, y=300, w=600, h=400):
        s.t = tk.Toplevel(root); s.t.configure(bg='#111'); s.t.title('Monitor test ' + name); s.t.update(); s.h = u.GetAncestor(s.t.winfo_id(), 2); s.put(m[0] + x, m[1] + y, w, h); pump(.15); s.home = s.rect()
    def put(s, x, y, w, h): u.SetWindowPos(s.h, 0, x, y, w, h, 0x14 | 0x20)
    def rect(s): r = W.RECT(); u.GetWindowRect(s.h, C.byref(r)); return r.left, r.top, r.right - r.left, r.bottom - r.top
    def style(s, on): v = u.GetWindowLongW(s.h, -16); u.SetWindowLongW(s.h, -16, v | CAPTION if on else v & ~CAPTION)
    def full(s, m): s.style(False); s.put(m[0], m[1], m[2] - m[0], m[3] - m[1])
    def on(s, m): x, y, w, h = s.rect(); return m[0] <= x + w // 2 < m[2] and m[1] <= y + h // 2 < m[3]
    def fills(s, m): return s.rect() == (m[0], m[1], m[2] - m[0], m[3] - m[1])
    def normal(s): p = WP(); p.n = C.sizeof(p); u.GetWindowPlacement(s.h, C.byref(p)); return p.r.left, p.r.top, p.r.right - p.r.left, p.r.bottom - p.r.top
def pump(s):
    end = time.time() + s
    while time.time() < end: root.update(); time.sleep(.02)
def near(a, b): return max(abs(p - q) for p, q in zip(a, b)) <= 3
def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)
def keep(extra=''):
    d = tempfile.mkdtemp(); p = subprocess.Popen([EXE, '--keep', str(os.getpid()) + extra], stdout=subprocess.PIPE, env=os.environ | {'STAN_MONITOR_TEST': d}); p.stdout.readline(); p.log = Path(d); return p

# What Windows and the apps do after a switch: at once, and again seconds later.
a, b, c, d = Win('normal', left), Win('maximized', right), Win('fullscreen', left), Win('minimized', right)
u.ShowWindow(b.h, 3); c.full(left); u.ShowWindow(d.h, 7); pump(.4)
p = keep()
a.put(main[0] + 300, main[1] + 300, 500, 300); c.put(main[0], main[1], 900, 700); u.ShowWindow(b.h, 4); b.put(main[0] + 200, main[1] + 200, 600, 400); u.ShowWindow(b.h, 3); pump(1.6)
check('a normal window goes back to its exact spot', near(a.rect(), a.home), (a.rect(), a.home))
check('a maximized window: back and maximized', b.on(right) and u.IsZoomed(b.h), b.rect())
check('a video in fullscreen: back over its whole display', c.fills(left), c.rect())
check('minimized stays minimized', u.IsIconic(d.h))
c.put(right[0], right[1], right[2] - right[0], right[3] - right[1]); a.put(right[0] + 50, right[1] + 50, 600, 400); pump(1.4)
check('shoved again later, to another whole display: back again', c.fills(left) and near(a.rect(), a.home), (c.rect(), a.rect()))
pump(1.5); a.put(main[0] + 300, main[1] + 300, 500, 300); pump(1.2); check('and seconds later still', near(a.rect(), a.home), a.rect())
c.style(True); c.put(left[0] + 150, left[1] + 500, 600, 400); pump(1); check('you leave fullscreen meanwhile: it is not forced back', not c.fills(left) and c.on(left), c.rect())
p.wait(15); u.ShowWindow(d.h, 9); pump(.3); check('the minimized one opens on its own display', d.on(right), d.rect())
a.put(main[0] + 300, main[1] + 300, 500, 300); pump(.8); check('after that your windows are yours', a.on(main), a.rect())
for w in (a, b, c, d): w.t.destroy()

# The monitor on the left shows a console now: its windows go along to the one on the right, the others stay.
a, c, e = Win('normal', left), Win('fullscreen', left), Win('other', right, 200, 900); c.full(left); pump(.4)
p = keep(f';{left[0]},{left[1]};{right[0]},{right[1]}'); pump(2)
check('windows of the monitor with the console move along', a.on(right), a.rect()); check('a video in fullscreen too, and stays fullscreen', c.fills(right), c.rect()); check('the others stay', near(e.rect(), e.home))
a.put(*a.home); pump(1.2); check('also when something puts one back', a.on(right), a.rect()); p.wait(15)
for w in (a, c, e): w.t.destroy()

# There and back: what you did not touch returns to exactly its old spot, what you moved stays.
a, b, c, e, f = Win('comes back', left, 60, 200), Win('moved by you', left, 90, 700), Win('fullscreen', left), Win('stays', right, 200, 900), Win('stays, moved by you', right, 100, 1300)
m = Win('maximized', left, 150, 400); u.ShowWindow(m.h, 3); pump(.3); big = m.rect(); small = []
c.full(left); pump(.4)
p = subprocess.Popen([EXE, '--keep', f'{os.getpid()};{left[0]},{left[1]};{right[0]},{right[1]};back'], stdout=subprocess.PIPE, stdin=subprocess.PIPE, env=os.environ | {'STAN_MONITOR_TEST': tempfile.mkdtemp()}); p.stdout.readline()
for _ in range(60):
    pump(.03)
    if not u.IsZoomed(m.h): small.append(m.rect())
check('a maximized window goes along and fills the other display', m.on(right) and m.rect()[2] >= right[2] - right[0], m.rect()); pump(6.8); p.stdout.readline()
check('away: all on the other display', a.on(right) and b.on(right) and c.fills(right))
b.put(right[0] + 300, right[1] + 1000, 500, 350); f.put(left[0] + 200, left[1] + 1200, 600, 400); pump(.3); mine = b.rect(), f.rect()
p.stdin.write(b'go\n'); p.stdin.flush(); p.stdout.readline(); e.put(main[0] + 300, main[1] + 300, 600, 400); pump(2)
check('a maximized window went there and back, and fills the display', m.rect() == big and not small, (m.rect(), big, small))
check('back: exactly where it was', near(a.rect(), a.home) and near(e.rect(), e.home), (a.rect(), a.home, e.rect(), e.home)); check('a video in fullscreen too', c.fills(left), c.rect())
check('what you moved meanwhile stays where you put it', near(b.rect(), mine[0]) and near(f.rect(), mine[1]), (b.rect(), f.rect(), mine)); p.wait(15)
for w in (a, b, c, e, f, m): w.t.destroy()

# The same, but minimized meanwhile: nothing on top of what is on the other display.
e, a, m, c, d = Win('stays', right, 200, 900), Win('under', left, 60, 200), Win('maximized', left, 150, 400), Win('fullscreen', left), Win('was minimized', left, 200, 900)
g = Win('on top', left, 100, 250); u.ShowWindow(m.h, 3); pump(.3); big = m.rect(); spot = m.normal(); c.full(left); u.ShowWindow(d.h, 7); u.SetWindowPos(g.h, 0, 0, 0, 0, 0, 0x13); pump(.4); seen = []
def order():
    names = {a.h: 'a', m.h: 'm', c.h: 'c', g.h: 'g'}; got = []; h = u.GetTopWindow(None)
    while h: got += [names[h]] if h in names else []; h = u.GetWindow(h, 2)
    return ''.join(got)
stack = order()
p = subprocess.Popen([EXE, '--keep', f'{os.getpid()};{left[0]},{left[1]};{right[0]},{right[1]};tuck'], stdout=subprocess.PIPE, stdin=subprocess.PIPE, env=os.environ | {'STAN_MONITOR_TEST': tempfile.mkdtemp()}); p.stdout.readline()
for _ in range(80): pump(.03); seen += [w for w in (a, m, c, d, g) if not u.IsIconic(w.h)]
check('minimized: all of them, and never open on the other display', not seen and near(e.rect(), e.home), len(seen)); pump(6); p.stdout.readline()
check('they belong to the other display now', all(right[0] <= w.normal()[0] + w.normal()[2] // 2 < right[2] for w in (a, m, g)), [w.normal() for w in (a, m, g)])
u.ShowWindow(a.h, 9); pump(.4); check('one you open meanwhile opens on the other display', a.on(right), a.rect())
q = WP(); q.n = C.sizeof(q); u.GetWindowPlacement(m.h, C.byref(q)); q.r.right = q.r.left + 220; q.s = 7; u.SetWindowPlacement(m.h, C.byref(q)); pump(.1)
p.stdin.write(b'go\n'); p.stdin.flush(); p.stdout.readline(); pump(5)
check('a maximized one has its old size for when you make it smaller', near(m.normal(), spot), (m.normal(), spot))
check('back: open again, exactly where they were', near(a.rect(), a.home) and near(g.rect(), g.home) and not u.IsIconic(g.h), (a.rect(), a.home, g.rect(), g.home, u.IsIconic(g.h)))
check('maximized again', m.rect() == big and u.IsZoomed(m.h), (m.rect(), big)); check('fullscreen again', c.fills(left), (c.rect(), u.IsIconic(c.h))); check('what was minimized stays minimized', u.IsIconic(d.h))
check('on each other as before', order() == stack, (order(), stack)); p.wait(15)
root.destroy(); print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
