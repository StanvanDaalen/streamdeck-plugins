"""Does a folder open in VS Code, in its place, and not twice? With a stand-in for VS Code that has the same titles.

    dotnet build Setup/Setup.csproj -c Release -o Setup/tests/out
    python Setup/tests/code.py

A few small windows open on a side monitor for about half a minute. Your own setups and VS Code are left alone.
"""
import ctypes as C, json, os, re, subprocess, sys, tempfile, threading, time, urllib.request
from ctypes import wintypes as W
from pathlib import Path
u = C.windll.user32; u.SetProcessDpiAwarenessContext(C.c_void_p(-4)); EXE = Path(__file__).parent / 'out/StanSetup.exe'
results = []; mons = []; tmp = Path(tempfile.mkdtemp()); END = ' - Visual Studio Code'
@C.WINFUNCTYPE(C.c_bool, W.HMONITOR, W.HDC, C.POINTER(W.RECT), W.LPARAM)
def each(h, d, r, l): mons.append((r[0].left, r[0].top, r[0].right, r[0].bottom)); return True
u.EnumDisplayMonitors(0, None, each, 0); side = min((m for m in mons if m[:2] != (0, 0)), key=lambda m: m[0]); prim = next(m for m in mons if m[:2] == (0, 0))
def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)
def rect(h): r = W.RECT(); u.GetWindowRect(h, C.byref(r)); return r.left, r.top, r.right, r.bottom

# As VS Code: "Visual Studio Code" first, the folder a moment later, and a folder that is open does not open again.
(tmp / 'code.cs').write_text(r'''using System; using System.IO; using System.Threading; using System.Windows.Forms;
static class P { [STAThread] static void Main(string[] a) {
  string dir = a[a.Length - 1]; bool mine; var m = new Mutex(true, "setup-test-" + dir.ToLower().GetHashCode(), out mine);
  File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ran.txt"), string.Join("|", a) + "\n");
  if (!mine) return;
  var f = new Form { Text = "Visual Studio Code", Width = 500, Height = 400, StartPosition = FormStartPosition.Manual, Left = 50, Top = 50 };
  var t = new System.Windows.Forms.Timer { Interval = 1500 }; t.Tick += delegate { t.Stop(); f.Text = "Welcome - " + Path.GetFileName(dir) + " - Visual Studio Code"; }; t.Start();
  var q = new System.Windows.Forms.Timer { Interval = 90000 }; q.Tick += delegate { f.Close(); }; q.Start();
  Application.Run(f); GC.KeepAlive(m); } }''')
fake = tmp / 'Code.exe'
subprocess.run([r'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe', '/nologo', '/target:winexe', f'/out:{fake}', str(tmp / 'code.cs')], check=True)
for n in ('proef-repo', 'proef-repo-2', 'proef-other'): (tmp / n).mkdir()
def windows():
    found = {}
    @C.WINFUNCTYPE(C.c_bool, W.HWND, W.LPARAM)
    def one(h, _):
        b = C.create_unicode_buffer(300); u.GetWindowTextW(h, b, 300)
        if u.IsWindowVisible(h) and b.value.endswith('Visual Studio Code') and 'proef' in b.value: found.setdefault(b.value.split(' - ')[-2], []).append(h)
        return True
    u.EnumWindows(one, 0); return found
ran = lambda: (tmp / 'ran.txt').read_text().splitlines() if (tmp / 'ran.txt').exists() else []

d = tmp / 'data'; d.mkdir(); done = threading.Event(); said = []; address = []
env = os.environ | {'STAN_SETUP_DIR': str(d), 'STAN_SETUP_ONLY': 'Code', 'STAN_SETUP_CODE': str(fake), 'STAN_SETUP_PORT': '38696', 'STAN_SETUP_CHROME': str(d / 'chrome'), 'STAN_SETUP_PLUGINS': 'test-'}
def start(*more):
    p = subprocess.Popen([EXE, '--console', *more], env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding='utf-8', errors='replace')
    def read():
        for l in p.stdout:
            if l.strip() == 'done': done.set()
            elif l.startswith('http'): address.append(l.strip())
            else: said.append(l.strip()); print('    ', l.strip())
    threading.Thread(target=read, daemon=True).start(); return p
def say(p, line): done.clear(); p.stdin.write(line + '\n'); p.stdin.flush(); t = time.time(); done.wait(60); return time.time() - t
setups = lambda: json.loads((d / 'setups.json').read_text('utf-8-sig'))
lnk = tmp / 'My repo.lnk'
subprocess.run(['powershell', '-NoProfile', '-Command', f"$l=(New-Object -ComObject WScript.Shell).CreateShortcut('{lnk}');$l.TargetPath='{fake}';$l.Arguments='\"{tmp / 'proef-repo-2'}\"';$l.Save()"], check=True)
p = start('--editor')
try:
    # The choice in the layout window: a folder, then VS Code, and back.
    say(p, f"file T|{tmp / 'proef-repo'}"); base = address[0]; urllib.request.urlopen(base + 'state?setup=').read()
    def post(kind):
        w = setups()[0]['windows'][0]; body = json.dumps({'setup': setups()[0]['id'], 'windows': [{'id': w['id'], 'on': True, 'kind': kind, 'tabs': []}]}).encode()
        return json.loads(urllib.request.urlopen(urllib.request.Request(base + 'windows', body)).read())['windows'][0]
    a = post('code'); check('the layout window sets it to VS Code', a['kind'] == 'code' and setups()[0]['windows'][0]['kind'] == 'code' and a['name'] == 'proef-repo', a)
    b = post('folder'); check('and back to Explorer, with another logo', b['kind'] == 'folder' and b['id'] == a['id'] and b['logo'] != a['logo'], b)
    post('code')
    say(p, f'file T|{lnk}'); k = setups()[0]['windows'][1]; check('a shortcut to VS Code with a folder is that folder', k['kind'] == 'code' and k['folder'].endswith('proef-repo-2'), k)
    p.kill(); p.wait()
    s = setups(); Y = (150, 800)
    for w, y in zip(s[0]['windows'], Y):
        w['place'].update(part='', x=side[0] - prim[0] + 80, y=side[1] - prim[1] + y, w=700, h=500, monitorW=prim[2], monitorH=prim[3]); w['place'].pop('area', None); w.pop('spot', None)
    (d / 'setups.json').write_text(json.dumps(s), 'utf-8')
    subprocess.Popen([fake, str(tmp / 'proef-other')]); time.sleep(2.5); other = windows()['proef-other'][0]; was = rect(other)
    at = lambda n, y: (h := windows().get(n)) and len(h) == 1 and abs(rect(h[0])[0] - side[0] - 80) < 15 and abs(rect(h[0])[1] - side[1] - y) < 15
    p = start(); said.clear(); t = say(p, 'apply T'); print(f'     {t:.1f} s')
    check('both folders open, each in its own place', at('proef-repo', Y[0]) and at('proef-repo-2', Y[1]), {n: [rect(h) for h in v] for n, v in windows().items()})
    check('another folder that is open stays where it is', rect(other) == was, rect(other)); check('always in a window of its own', all(r.startswith('--new-window|') for r in ran()[1:]), ran())
    n = len(ran()); say(p, 'apply T'); check('pressed again: nothing starts', len(ran()) == n, ran()); check('no warnings', not said, said)
    # After a restart of Stream Deck it has to recognize them by their title.
    p.kill(); p.wait(); u.SetWindowPos(windows()['proef-repo'][0], 0, side[0] + 300, side[1] + 900, 400, 300, 0x14)
    p = start(); say(p, 'apply T'); check('open already: goes to its place, does not start', at('proef-repo', Y[0]) and len(ran()) == n, ran())
    for v in windows().values():
        for h in v: u.PostMessageW(h, 0x10, 0, 0)
    time.sleep(1); (tmp / 'proef-repo').rename(tmp / 'moved'); said.clear(); say(p, 'apply T'); check('a folder that is gone says so', any('is gone' in x for x in said), said)
finally:
    p.kill()
    for v in windows().values():
        for h in v: u.PostMessageW(h, 0x10, 0, 0)
print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
