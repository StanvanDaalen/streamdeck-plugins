"""The dial in the real Hold Dial Stack, with the made up GitHub of deck.py. Build both first:

    dotnet build PullRequests/PullRequests.csproj -c Release -o PullRequests/out
    dotnet build DialStack/DialStack.csproj -c Release -o DialStack/out
    python PullRequests/tests/stack.py
"""
import asyncio, base64, io, json, os, shutil, subprocess, tempfile
import websockets
from PIL import Image
from deck import D, PORT, ROOT, TOKEN, Hub, check, checks, forget

DATA = ROOT / 'out/stackdata'; os.environ.update(STAN_PULLREQUESTS_DIR=str(DATA), STAN_PULLREQUESTS_API=f'http://127.0.0.1:{PORT}')
S = 'com.stan.dialstack.stack'


def opened(): return [l.split('would open ')[1] for l in (DATA / 'plugin.log').read_text('utf-8').splitlines() if 'would open' in l]


async def main():
    forget(); shutil.rmtree(DATA, ignore_errors=True); DATA.mkdir(parents=True)
    pipe = f'PullStackTest{os.getpid()}'
    env = {**os.environ, 'STAN_DIALSTACK_PIPE': pipe, 'STAN_COVER_PIPE': pipe + 'Cover.', 'STAN_DIALSTACK_PLUGINS': tempfile.mkdtemp(), 'STAN_DIALSTACK_DATA': tempfile.mkdtemp()}
    links, sent = {}, {'stack': [], 'pull': []}
    async def start(name, exe):
        ready = asyncio.Event()
        async def serve(ws):
            links[name] = ws; ready.set()
            async for m in ws: sent[name].append(json.loads(m))
        server = await websockets.serve(serve, '127.0.0.1', 0, max_size=None)
        p = subprocess.Popen([str(exe), '-port', str(server.sockets[0].getsockname()[1]), '-pluginUUID', 'x', '-registerEvent', 'reg', '-info', '{}'], env=env)
        await asyncio.wait_for(ready.wait(), 15); return p
    async def send(to, ev, context, action, wait=.3, **payload):
        await links[to].send(json.dumps({'event': ev, 'context': context, 'action': action, 'device': 'D', 'payload': payload})); await asyncio.sleep(wait)
    stack = lambda ev, wait=.3, **p: send('stack', ev, 'dial1', S, wait, **p)
    async def press(hold=.05): await stack('dialDown', hold); await stack('dialUp')
    def last(ev, key=None): return next((m['payload'] for m in reversed(sent['stack']) if m['event'] == ev and (key is None or key in m['payload'])), None)
    ps = [await start('stack', ROOT.parent / 'DialStack/out/StanDialStack.exe')]
    try:
        ps.append(await start('pull', ROOT / 'out/StanPullRequests.exe'))
        await asyncio.sleep(3)
        # The same dial twice, and one outside the stack where the token and the repositories are filled in.
        children = [{'id': i, 'action': D, 'settings': {}} for i in 'ab']
        await stack('willAppear', 1, controller='Encoder', coordinates={'column': 0, 'row': 0}, settings={'current': 0, 'children': children})
        check('it is drawn in its own layout', (last('setFeedbackLayout') or {}).get('layout') == 'bin/children/com.stan.pullrequests/layouts/canvas.json', last('setFeedbackLayout'))
        await send('pull', 'willAppear', 'loose', D, settings={})
        await send('pull', 'sendToPlugin', 'loose', D, cmd='token', token=TOKEN)
        before = (last('setFeedback', 'canvas') or {}).get('canvas')
        await send('pull', 'sendToPlugin', 'loose', D, 1.5, cmd='save', repos='acme/web | WEB | dev, test', org='acme', devTeam='developers', testTeam='testers', ticket='ABC')
        now = last('setFeedback', 'canvas')
        check('what you fill in outside the stack arrives in it', now and now['canvas'] != before)
        check('the stack icon is on', (last('setFeedback', 'stackIcon') or {}).get('stackIcon', {}).get('enabled') is True)
        im = Image.open(io.BytesIO(base64.b64decode(now['canvas']['value'].split(',', 1)[1]))).convert('RGBA')
        check('nothing is under that icon', im.crop((332, 14, 384, 50)).getextrema()[3][1] == 0)
        im.save(ROOT / 'out/stacked.png')
        await press(); check('click opens the pull request', opened()[-1].endswith('/42'), opened())
        await stack('dialRotate', ticks=2, pressed=False); await press(); check('turn chooses another', opened()[-1].endswith('/35'), opened())
        n = len(Hub.asked); await stack('touchTap', 1, hold=False); check('tap reads again', len(Hub.asked) > n)
        n = len(opened()); await press(.8)
        check('hold goes to the next dial', (last('setSettings') or {}).get('current') == 1, last('setSettings')); check('and opens nothing', len(opened()) == n, opened())
        await press(); check('the next dial has its own choice', opened()[-1].endswith('/42'), opened())
        await press(.8); await press(); check('back at the first one its choice is still there', opened()[-1].endswith('/35'), opened())
        # The counter only makes room for the icon of the stack when that is there.
        def corner(): return Image.open(io.BytesIO(base64.b64decode(last('setFeedback', 'canvas')['canvas']['value'].split(',', 1)[1]))).convert('RGBA').crop((332, 14, 384, 50)).getextrema()[3][1] > 0
        await stack('propertyInspectorDidAppear')
        await stack('sendToPlugin', cmd='showIcon', value='off'); check('without the icon the counter is in the corner', corner())
        await stack('sendToPlugin', cmd='showIcon', value='on'); check('with the icon it makes room', not corner())
        await stack('sendToPlugin', cmd='remove', id='b'); check('one dial has no icon: the corner again', corner())
        check('no errors in the log', 'error:' not in (DATA / 'plugin.log').read_text('utf-8'))
    finally:
        for p in ps: p.kill()
        forget()
    print(f'{sum(checks)} of {len(checks)} ok')

if __name__ == '__main__': asyncio.run(asyncio.wait_for(main(), 60))
