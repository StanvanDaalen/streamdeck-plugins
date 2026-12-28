"""A made up Stream Deck and a made up GitHub, to test the plugin without your own token or settings.

    dotnet build PullRequests/PullRequests.csproj -c Release -o PullRequests/out
    python PullRequests/tests/deck.py        (needs: pip install websockets pillow)

Pictures go to PullRequests/out/shots; the checks are printed.
"""
import asyncio, base64, io, json, os, shutil, subprocess, threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import websockets
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
SHOTS, DATA = ROOT / 'out/shots', ROOT / 'out/testdata'
D, K = 'com.stan.pullrequests.dial', 'com.stan.pullrequests.key'
TOKEN = 'made-up-token'
checks, shots = [], []


def check(name, ok, more=''):
    checks.append(bool(ok)); print(('ok   ' if ok else 'FAIL ') + name, '' if ok else more)


def pull(n, title, ref='x', body='', draft=False):
    return {'number': n, 'title': title, 'html_url': f'https://github.com/acme/web/pull/{n}', 'draft': draft, 'user': {'login': 'me'}, 'head': {'ref': ref}, 'body': body}


def review(who, state): return {'user': {'login': who}, 'state': state}


class Hub:
    status, teams, asked, fresh, tokens = 200, True, [], 0, set()
    web = [pull(42, 'ABC-123 Log in with a passkey'), pull(38, 'Faster search', 'feature/abc_118-search'), pull(35, 'Dark mode', body='See ABC-107'), pull(33, 'Update the packages of the build server'), pull(30, 'Try-out', draft=True)]
    tests = [pull(31, 'Checkout test'), pull(28, 'Login test')]
    reviews = {42: [review('Tess', 'APPROVED'), review('dave', 'APPROVED')], 38: [review('dave', 'APPROVED')],
               35: [review('tess', 'APPROVED'), review('tess', 'COMMENTED'), review('dave', 'APPROVED'), review('dora', 'CHANGES_REQUESTED')],
               33: [review('dave', 'APPROVED'), review('dave', 'DISMISSED'), review('stranger', 'APPROVED')], 31: [review('tess', 'CHANGES_REQUESTED'), review('tess', 'APPROVED')], 28: []}


class Web(BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'
    def log_message(self, *a): pass
    def do_GET(self):
        path, _, query = self.path.partition('?')
        Hub.asked.append(path); Hub.tokens.add(self.headers.get('Authorization'))
        links, body = {}, None
        if Hub.status != 200: return self.answer(Hub.status, {'message': 'no'})
        if path == '/repos/acme/web/pulls':  # two pages
            two = 'page=2' in query; body = Hub.web[2:] if two else Hub.web[:2]
            if not two: links = {'Link': f'<http://127.0.0.1:{PORT}{path}?state=open&per_page=100&page=2>; rel="next"'}
        elif path == '/repos/acme/tests/pulls': return self.answer(301, {}, {'Location': f'http://127.0.0.1:{PORT}/repositories/7/pulls'})
        elif path == '/repositories/7/pulls': body = Hub.tests
        elif path.endswith('/reviews'): body = Hub.reviews.get(int(path.split('/')[5]), [])
        elif path.startswith('/orgs/') and Hub.teams: body = [{'login': 'Tess'}] if 'testers' in path else [{'login': 'Dave'}, {'login': 'dora'}]
        if body is None: return self.answer(404, {'message': 'Not Found'})
        tag = '"%x"' % (hash(json.dumps(body)) & 0xffffffff)
        if self.headers.get('If-None-Match') == tag: return self.answer(304, None, links)
        Hub.fresh += 1
        self.answer(200, body, {'ETag': tag, **links})
    def answer(self, code, body, headers={}):
        data = b'' if body is None else json.dumps(body).encode()
        self.send_response(code)
        for k, v in headers.items(): self.send_header(k, v)
        self.send_header('Content-Length', str(len(data))); self.end_headers(); self.wfile.write(data)


ThreadingHTTPServer.request_queue_size = 50
ThreadingHTTPServer.handle_error = lambda *a: None  # the plugin was stopped
server = ThreadingHTTPServer(('127.0.0.1', 0), Web); PORT = server.server_port
threading.Thread(target=server.serve_forever, daemon=True).start()


class Deck:
    def __init__(self, ws): self.ws, self.images, self.pi, self.saved = ws, {}, {}, {}
    async def listen(self):
        try:
            async for raw in self.ws:
                m = json.loads(raw); c, p = m.get('context'), m.get('payload') or {}
                if m['event'] == 'setImage': self.images[c] = p['image']
                if m['event'] == 'setFeedback' and 'canvas' in p: self.images[c] = p['canvas']['value']
                if m['event'] == 'sendToPropertyInspector': self.pi = p
                if m['event'] == 'setSettings': self.saved[c] = p
        except websockets.ConnectionClosed: pass
    async def send(self, event, context=None, action=None, **payload):
        await self.ws.send(json.dumps({'event': event, 'context': context, 'action': action, 'payload': payload}))
    async def appear(self, context, action, **settings): await self.send('willAppear', context, action, settings=settings)
    async def pi_says(self, **p): await self.send('sendToPlugin', 'dial', D, **p); await asyncio.sleep(1.2)
    async def turn(self, n): await self.send('dialRotate', 'dial', D, ticks=n, pressed=False); await asyncio.sleep(.3)
    async def press(self, context='dial', hold=0):
        kind = 'key' if context.startswith('key') else 'dial'
        await self.send(kind + 'Down', context); await asyncio.sleep(hold or .05); await self.send(kind + 'Up', context); await asyncio.sleep(.3)
    def shot(self, name, *contexts):
        for c in contexts:
            im = Image.open(io.BytesIO(base64.b64decode(self.images[c].split(',', 1)[1]))).convert('RGBA'); shots.append((f'{name} {c}', im))


def log(): return (DATA / 'plugin.log').read_text('utf-8') if (DATA / 'plugin.log').exists() else ''
def opened(): return [l.split('would open ')[1] for l in log().splitlines() if 'would open' in l]


async def run(ws):
    d = Deck(ws); asyncio.create_task(d.listen())
    await d.appear('dial', D); await d.appear('full', D, size='full', sizeAt='9999999999999'); await d.appear('key', K); await d.appear('key2', K, style='count')
    await asyncio.sleep(1.5)
    d.shot('no token', 'dial', 'key'); check('nothing is asked without a token', not Hub.asked, Hub.asked)
    await d.send('propertyInspectorDidAppear', 'dial', D); await asyncio.sleep(.3)
    check('settings know there is no token', d.pi.get('token') is False, d.pi)
    await d.pi_says(cmd='token', token=f'  {TOKEN} ')
    check('then it asks for a repository', d.pi.get('token') is True and 'data' in d.pi, d.pi); d.shot('no repo', 'dial', 'key')
    await d.pi_says(cmd='save', repos='acme/web | WEB | nobody'); check('a wrong team is told', d.pi.get('wrong') == 'Unknown team nobody', d.pi)
    await d.pi_says(cmd='save', repos='acme/web | WEB | dev, test\nhttps://github.com/acme/tests | Tests | test', org='acme', devTeam='developers', testTeam='testers', ticket='ABC')
    await asyncio.sleep(1)
    check('connected', d.pi.get('ok') is True, d.pi); d.shot('list', 'dial', 'full', 'key', 'key2')
    check('only this token was sent', Hub.tokens == {f'Bearer {TOKEN}'}, Hub.tokens)
    check('the token is in no file', all(TOKEN not in f.read_text('utf-8') for f in DATA.iterdir()) and TOKEN not in json.dumps(d.pi))
    check('drafts are not read', '/repos/acme/web/pulls/30/reviews' not in Hub.asked)
    await d.press(); check('click opens the newest', opened()[-1:] == ['https://github.com/acme/web/pull/42'], opened())
    await d.turn(1); await d.turn(1); d.shot('third', 'dial'); await d.press(); check('turned: the third', opened()[-1].endswith('/35'), opened())
    Hub.web.insert(0, pull(45, 'Brand new')); n, fresh = len(Hub.asked), Hub.fresh
    await d.send('touchTap', 'dial', D, hold=False); await asyncio.sleep(1)
    check('a tap reads again', len(Hub.asked) > n); check('what did not change is not sent again', Hub.fresh - fresh <= 3, Hub.fresh - fresh)
    await d.press(); check('the chosen one stays chosen', opened()[-1].endswith('/35'), opened())
    await d.turn(50); d.shot('last', 'dial', 'full'); await d.turn(-3); d.shot('next repo below', 'dial', 'full'); await d.turn(-50); await d.press(); check('stops at both ends', opened()[-1].endswith('/45'), opened())
    await d.press('key'); check('the key opens the list', opened()[-1] == 'https://github.com/pulls?q=is%3Aopen%20is%3Apr%20org%3Aacme', opened())
    n = len(Hub.asked); await d.press('key', .8); await asyncio.sleep(.7); check('holding the key reads again', len(Hub.asked) > n)
    Hub.status = 502; await d.send('touchTap', 'dial', D, hold=False); await asyncio.sleep(1); d.shot('stale', 'dial', 'key'); n = len(opened()); await d.press(); check('without GitHub the list stays', len(opened()) == n + 1)
    Hub.status = 401; await d.send('touchTap', 'dial', D, hold=False); await asyncio.sleep(1); d.shot('token', 'dial', 'key'); check('a refused token is told', d.pi.get('wrong') == 'Token not valid', d.pi)
    Hub.status = 200; Hub.teams = False; await d.pi_says(cmd='save', drafts='on'); await asyncio.sleep(1); d.shot('no teams', 'dial', 'full')
    await d.turn(-50); await d.turn(5); await d.press(); check('drafts when you want them', opened()[-1].endswith('/30'), opened())
    keep = Hub.web, Hub.tests; Hub.web, Hub.tests = [], []; await d.send('touchTap', 'dial', D, hold=False); await asyncio.sleep(1); d.shot('empty', 'dial', 'key', 'key2'); Hub.web, Hub.tests = keep
    await d.send('touchTap', 'dial', D, hold=False); await asyncio.sleep(1)
    for look in ('plain', 'icon', 'color'): await d.appear('key' + look, K, look=look, color='#f2d15c')
    await asyncio.sleep(.5); d.shot('look', 'keyplain', 'keyicon', 'keycolor')
    Hub.web = [pull(78, 'Clean up the kitchen'), pull(77, 'Xyz 11 water the plants'), pull(76, 'XYZ-12 Feed the cat'), pull(75, 'XYZ-13 - Paint the fence'),
               pull(74, 'XYZ 14 Wash the car'), pull(73, 'XYZ-15: Bake bread'), pull(72, '[xyz - 16] Sweep the floor'), pull(71, 'xyz#7'), pull(70, 'AXYZ-5 not a ticket')]
    Hub.reviews = {}; Hub.tests = []; Hub.teams = True; await d.pi_says(cmd='save', ticket='', repos='acme/web | WEB | dev, test')
    await d.turn(-50); d.shot('tickets', 'dial', 'full'); await d.turn(5)
    off = dict.fromkeys(('showNumber', 'showTicket', 'showReviews', 'showOwner', 'showRepository', 'showCount'), 'off')
    for name, s in {'title too': {'showTitle': 'on'}, 'no number': {'showNumber': 'off'}, 'title only': {**off, 'showTitle': 'on'}, 'all off': off, 'only repository': {'showOwner': 'off'}}.items():
        await d.appear('see ' + name, D, **s); await asyncio.sleep(.3); d.shot('', 'see ' + name)
    check('each choice looks different', len({d.images[c] for c in d.images if c.startswith('see ')}) == 5)
    for c in [c for c in d.images if c.startswith('see ')]: await d.send('willDisappear', c)
    seen = subprocess.run([str(ROOT / 'out/StanPullRequests.exe'), '--check', 'acme/web'], capture_output=True, text=True, encoding='utf-8', env={**os.environ, 'STAN_PULLREQUESTS_DIR': str(DATA), 'STAN_PULLREQUESTS_API': f'http://127.0.0.1:{PORT}'}).stdout
    check('every way to write a ticket', [l.split()[3] for l in seen.splitlines()[1:8]] == ['XYZ-11', 'XYZ-12', 'XYZ-13', 'XYZ-14', 'XYZ-15', 'XYZ-16', 'XYZ-7'] and 'Waiting  AXYZ' in seen, seen)
    await d.appear('odd', K, look=5, style=None, hold=[]); await asyncio.sleep(.4); check('odd settings do no harm', 'odd' in d.images)
    for c in ('dial', 'full', 'key', 'key2', 'keyplain', 'keyicon', 'keycolor', 'odd'): await d.send('willDisappear', c)
    await asyncio.sleep(.3); n = len(Hub.asked); await d.pi_says(cmd='x'); await asyncio.sleep(1.5); check('out of sight nothing is asked', len(Hub.asked) == n)
    await d.appear('dial', D); await d.send('propertyInspectorDidAppear', 'dial', D); await d.pi_says(cmd='forget'); check('logged out', d.pi.get('token') is False, d.pi)
    check('no errors in the log', 'error:' not in log(), log())


def forget(): subprocess.run(['cmdkey', '/delete:LegacyGeneric:target=StanPullRequestsTest/github'], capture_output=True)


async def main():
    forget()
    shutil.rmtree(DATA, ignore_errors=True); shutil.rmtree(SHOTS, ignore_errors=True); SHOTS.mkdir(parents=True); DATA.mkdir(parents=True)
    done = asyncio.Event()
    async def deck(ws):
        await ws.recv()
        try: await run(ws)
        except Exception as e: check('ran to the end', False, repr(e))
        finally: done.set()
    async with websockets.serve(deck, '127.0.0.1', 0, max_size=None) as s:
        env = {**os.environ, 'STAN_PULLREQUESTS_DIR': str(DATA), 'STAN_PULLREQUESTS_API': f'http://127.0.0.1:{PORT}', 'STAN_DIALSTACK_PIPE': 'StanDialStackTest'}
        p = subprocess.Popen([ROOT / 'out/StanPullRequests.exe', '-port', str(s.sockets[0].getsockname()[1]), '-pluginUUID', 'x', '-registerEvent', 'registerPlugin', '-info', '{}'], env=env)
        try: await asyncio.wait_for(done.wait(), 90)
        finally: p.kill(); forget()
    cell = 420; sheet = Image.new('RGB', (cell * 4, 235 * -(-len(shots) // 4)), '#26262b'); draw = ImageDraw.Draw(sheet)
    for i, (name, im) in enumerate(shots):
        x, y = i % 4 * cell + 8, i // 4 * 235 + 24; draw.text((x, y - 18), name, fill='white')
        if im.width == 400: sheet.paste('#000', (x, y, x + 400, y + 200)); sheet.paste('#1b1b20', (x + 12, y + 16, x + 388, y + 184))
        sheet.paste(im, (x, y), im)
    sheet.save(SHOTS / 'sheet.png'); print(f'{sum(checks)} of {len(checks)} ok')

if __name__ == '__main__': asyncio.run(main())
