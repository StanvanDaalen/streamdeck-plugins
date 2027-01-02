"""Two Camera Setup keys as one switch: is the knob on the setup the camera is at, and is the slot empty when it looks somewhere else?
The Stream Deck and the camera are not real (fake/Device.cs), so nothing moves. Needs setups saved in Link Controller, one of them with AI tracking.

    dotnet build Camera/tests/fake/Fake.csproj -c Release -o Camera/tests/out/fake
    python Camera/tests/switch.py [folder for the pictures]        (needs: pip install websockets pillow)
"""
import asyncio, base64, glob, io, json, os, subprocess, sys, tempfile, time
from pathlib import Path
import websockets
from PIL import Image
EXE = Path(__file__).parent / 'out/fake/StanCamera.exe'; DIR = Path(tempfile.mkdtemp()); CAM = DIR / 'camera.txt'; results = []; pics = {}; seen = []
OUT = Path(sys.argv[1]) if len(sys.argv) > 1 else None
file = max(glob.glob(os.path.expanduser('~/Documents/Insta360/Webcam-desktop/**/*_preset_scene.json'), recursive=True), key=os.path.getmtime)
saved = [(str(x['id']), x['ptz_info']) for x in json.load(open(file, encoding='utf-8-sig'))['preset_scence_info']]
you = next(i for i, p in saved if p['video_mode'] == 1); desk, other = [(i, p) for i, p in saved if p['video_mode'] == 0][:2]
def check(what, good, more=''): results.append(bool(good)); print('ok  ' if good else 'FAIL', what, '' if good else more, flush=True)
def knob(): return [k for k in '01' if sum(pics[k].getpixel((32, 60))[:3]) / 3 > 55]
def has(k, c):
    """Is there something green or red on this key?"""
    n = 0
    for x in range(30, 115, 2):
        for y in range(36, 108, 2): r, g, b, _ = pics[k].getpixel((x, y)); n += g > r + 60 and g > b + 30 if c == 'green' else r > g + 90 and r > b + 90
    return n > 15
def shot(name):
    if not OUT: return
    w = Image.new('RGB', (328, 144), (45, 45, 45))
    for i in range(2): w.paste(pics[str(i)], (i * 184, 0), pics[str(i)])
    OUT.mkdir(exist_ok=True, parents=True); w.save(OUT / f'{name}.png')

async def deck(ws):
    await ws.recv()
    async def drain():
        try:
            async for m in ws:
                m = json.loads(m)
                if m['event'] == 'setImage' and 'png;base64,' in (m['payload'].get('image') or ''):
                    pics[m['context']] = Image.open(io.BytesIO(base64.b64decode(m['payload']['image'].split(',')[1]))).convert('RGBA'); seen.append(time.time())
        except websockets.ConnectionClosed: pass
    asyncio.create_task(drain())
    async def send(event, i, action='setup', **more):
        s = {'setup': [you, desk[0]][i], 'again': ['stop', 'away'][i], 'motion': ['c.cam', 'c.desk'][i], 'look': 'border', 'block': 'b', 'blockColor': '#b4bfd0', 'blockAt': f'0,0,1,1@{i},0@' + ['R', 'LR'][i], 'blockShows': 'switch'}
        await ws.send(json.dumps({'event': event, 'action': 'com.stan.camera.' + action, 'context': str(i), 'device': 'd', 'payload': {'settings': s, 'coordinates': {'column': i, 'row': 0}, 'controller': 'Keypad'}}))
    async def press(i, wait): await send('keyDown', i); await asyncio.sleep(.05); await send('keyUp', i); await asyncio.sleep(wait)
    try:
        for i in range(2): await send('willAppear', i)
        await asyncio.sleep(3); shot('1 elsewhere'); check('looking somewhere else: an empty slot', knob() == [], knob()); check('without green or red', not any(has(k, c) for k in '01' for c in ('green', 'red')))
        seen.clear(); await press(0, 2); shot('2 you'); check('you: the knob is there, green', knob() == ['0'] and has('0', 'green'), knob())
        was = CAM.read_text().split(); await press(0, 2); now = CAM.read_text().split(); shot('2b off'); check('you again: only the tracking goes off', was[3] == '1' and now[3] == '0' and now[:3] == was[:3] and knob() == [] and not has('0', 'red'), (was, now, knob()))
        await press(0, 2); check('and again: it follows you', CAM.read_text().split()[3] == '1' and knob() == ['0'] and has('0', 'green'), CAM.read_text())
        await asyncio.sleep(1.5); seen.clear(); await press(1, 2); shot('3 desk'); check('the desk: it goes there', knob() == ['1'] and has('1', 'green') and not has('0', 'green'), knob())
        n = len([t for t in seen if t - seen[0] < .6]); check('by sliding', n >= 8, n)
        await press(1, 2); shot('4 away'); check('again: looks away, red, and the knob stays', knob() == ['1'] and has('1', 'red'), knob())
        await press(1, 2); check('and back', knob() == ['1'] and has('1', 'green'), knob())
        await asyncio.sleep(4.5); CAM.write_text('100 20 100 0'); await asyncio.sleep(4); check('you aim it yourself: nothing is chosen', knob() == [] and not has('1', 'green'), knob())
        o = other[1]; CAM.write_text(f"{o['yaw'] / 10} {o['pitch'] / 10} {o['zoom']} 0"); await asyncio.sleep(3); check('a setup without a key here: nothing is chosen', knob() == [], knob())
        d = desk[1]; CAM.write_text(f"{d['yaw'] / 10} {d['pitch'] / 10} {d['zoom']} 0"); await asyncio.sleep(3); check('chosen in Link Controller: the knob is there', knob() == ['1'], knob())
        CAM.unlink(); await asyncio.sleep(3); shot('5 no camera'); check('no camera: an empty slot', knob() == [], knob())
    finally: over.set()

async def main():
    global over
    over = asyncio.Event(); CAM.write_text('100 20 100 0')
    async with websockets.serve(deck, '127.0.0.1', 0, max_size=None) as s:
        p = subprocess.Popen([EXE, '-port', str(s.sockets[0].getsockname()[1]), '-pluginUUID', 'u', '-registerEvent', 'registerPlugin', '-info', json.dumps({'devices': [{'id': 'd', 'type': 13}]})], env=os.environ | {'STAN_TEST_CAMERA': str(CAM)})
        try: await asyncio.wait_for(over.wait(), 60)
        finally: p.kill()
asyncio.run(main()); print(f'{sum(results)} of {len(results)} ok'); sys.exit(0 if all(results) else 1)
