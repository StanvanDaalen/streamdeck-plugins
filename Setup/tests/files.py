"""Do files and shortcuts from Explorer open, and does their window go to its place? Real windows, a setup of its own.

    dotnet build Setup/Setup.csproj -c Release -o Setup/tests/out
    python Setup/tests/files.py            all of it, at the same time
    python Setup/tests/files.py shortcut   one part: shortcut, document, script or game

A few small windows open on a side monitor for about half a minute. Your own setups are left alone.
"""
import ctypes as C, json, os, subprocess, sys, tempfile, threading, time
from ctypes import wintypes as W
from pathlib import Path
u = C.windll.user32; u.SetProcessDpiAwarenessContext(C.c_void_p(-4)); EXE = Path(__file__).parent / 'out/StanSetup.exe'
results = []; mons = []; PYW = str(Path(sys.base_prefix) / 'pythonw.exe')
@C.WINFUNCTYPE(C.c_bool, W.HMONITOR, W.HDC, C.POINTER(W.RECT), W.LPARAM)
def each(h, d, r, l): mons.append((r[0].left, r[0].top, r[0].right, r[0].bottom)); return True
u.EnumDisplayMonitors(0, None, each, 0); side = min((m for m in mons if m[:2] != (0, 0)), key=lambda m: m[0])
def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)
def windows(text):
    found = []
    @C.WINFUNCTYPE(C.c_bool, W.HWND, W.LPARAM)
    def one(h, _):
        b = C.create_unicode_buffer(200); u.GetWindowTextW(h, b, 200)
        if u.IsWindowVisible(h) and text in b.value: found.append(h)
        return True
    u.EnumWindows(one, 0); return found
def rect(h): r = W.RECT(); u.GetWindowRect(h, C.byref(r)); return r.left, r.top, r.right, r.bottom
def inside(h): r = rect(h); return side[0] - 20 <= r[0] and r[2] <= side[2] + 20 and side[1] - 20 <= r[1] and r[3] <= side[3] + 20

def run(only, file, case):
    d = Path(tempfile.mkdtemp()); done = threading.Event(); said = []
    env = os.environ | {'STAN_SETUP_DIR': str(d), 'STAN_SETUP_ONLY': only, 'STAN_SETUP_PORT': str(38690 + ('shortcut', 'document', 'script', 'game').index(sys.argv[1])), 'STAN_SETUP_CHROME': str(d / 'chrome'), 'STAN_SETUP_PLUGINS': 'test-'}
    def start():
        p = subprocess.Popen([EXE, '--console'], env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding='utf-8', errors='replace')
        def read():
            for l in p.stdout:
                if l.strip() == 'done': done.set()
                else: said.append(l.strip()); print('    ', l.strip())
        threading.Thread(target=read, daemon=True).start(); return p
    def say(p, line): done.clear(); p.stdin.write(line + '\n'); p.stdin.flush(); t = time.time(); done.wait(60); return time.time() - t
    p = start(); say(p, f'file T|{file}'); p.kill(); p.wait()
    # Its place: a rectangle on the side monitor.
    f = d / 'setups.json'; s = json.loads(f.read_text('utf-8-sig')); pl = s[0]['windows'][0]['place']
    prim = next(m for m in mons if m[:2] == (0, 0))
    pl.update(part='', x=side[0] - prim[0] + 80, y=side[1] - prim[1] + 200, w=700, h=500, monitorW=prim[2] - prim[0], monitorH=prim[3] - prim[1]); pl.pop('area', None)
    f.write_text(json.dumps(s), 'utf-8'); p = start(); said.clear()
    try: case(lambda l: say(p, l), said, lambda: (d / 'plugin.log').read_text('utf-8', 'replace'))
    finally: p.kill()

if len(sys.argv) < 2:
    parts = [subprocess.Popen([sys.executable, __file__, x]) for x in ('shortcut', 'document', 'script', 'game')]
    sys.exit(max(p.wait() for p in parts))
tmp = Path(tempfile.mkdtemp()); tag = 'Setup proef'
py = tmp / 'window.py'; py.write_text("import tkinter as t,sys,ctypes\nctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))\nimport time;time.sleep(float(sys.argv[2]) if len(sys.argv)>2 else 0)\nr=t.Tk();r.title(sys.argv[1]);r.geometry('400x300+50+50');r.after(60000,r.destroy);r.mainloop()\n")
lnk = tmp / 'Other name.lnk'
subprocess.run(['powershell', '-NoProfile', '-Command', f"$l=(New-Object -ComObject WScript.Shell).CreateShortcut('{lnk}');$l.TargetPath='{PYW}';$l.Arguments='\"{py}\" \"{tag}\"';$l.Save()"], check=True)
txt = tmp / 'Setup proef tekst.txt'; txt.write_text('This is a test of the Setup plugin. It may be closed.'); out = tmp / 'ran.txt'
bat = tmp / 'script.bat'; bat.write_text(f'@echo ran>>"{out}"\n')
close = lambda text: [u.PostMessageW(h, 0x10, 0, 0) for h in windows(text)]

def shortcut(say, said, log):
    s = say('apply T'); w = windows(tag); check('a shortcut opens its window', len(w) == 1, w); check('and it goes to its place', w and inside(w[0]), w and rect(w[0])); print(f'     {s:.1f} s')
    time.sleep(1); say('apply T'); time.sleep(1); check('pressed again: not a second one', len(windows(tag)) == 1); check('no warnings', not said, said); close(tag)
def document(say, said, log):
    s = say('apply T'); w = windows(txt.stem); check('a document opens', len(w) == 1, w); check('and its window goes to its place', w and inside(w[0]), w and rect(w[0])); print(f'     {s:.1f} s')
    say('apply T'); check('pressed again: not a second one', len(windows(txt.stem)) == 1); check('no warnings', not said, said); close(txt.stem)
def script(say, said, log):
    s = say('apply T'); check('a script runs once', out.exists() and out.read_text().count('ran') == 1); check('and does not keep the key busy', s < 9, s); check('no warnings', not said, said)
def gone(say, said, log):
    bat.unlink(); say('apply T'); check('a file that is gone says so', any('is gone' in x for x in said), said)
# A game that needs 25 seconds: its link starts something else, and its icon is in the folder of the program that shows the window.
slow = 'Setup proef game'; starter = tmp / 'start.vbs'; url = tmp / 'Game.url'
starter.write_text(f'CreateObject("WScript.Shell").Run """{PYW}"" ""{py}"" ""{slow}"" 25"')
url.write_text(f'[InternetShortcut]\nURL={starter.as_uri()}\nIconFile={PYW}\nIconIndex=0\n')
def game(say, said, log):
    s = say('apply T'); check('the key does not wait for a slow game', s < 5, s); check('and the game is not there yet', not windows(slow)); t = time.time()
    while not windows(slow) and time.time() - t < 40: time.sleep(.2)
    print(f'     came after {time.time() - t:.0f} s'); time.sleep(2); w = windows(slow)
    check('a game that comes late still goes to its place', w and inside(w[0]), (w and rect(w[0]), log()))
    if w: u.SetWindowPos(w[0], 0, side[0] + 200, side[1] + 900, 400, 300, 0x14)
    time.sleep(2); check('pushed away by itself, it is put back', w and rect(w[0])[1] < side[1] + 800, w and rect(w[0]))
    say('apply T'); check('pressed again: not a second one', len(windows(slow)) == 1); check('no warnings', not said, said); close(slow)
part = sys.argv[1]
if part == 'game': run('pythonw', url, game)
if part == 'shortcut': run('pythonw', lnk, shortcut)
if part == 'document': run('Notepad', txt, document)
if part == 'script': run('none', bat, script); run('none', bat, gone)
print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
