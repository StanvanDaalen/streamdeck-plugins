"""Does an update leave existing keys and dials alone? Runs an older version and this one side by side in a made up Stream Deck,
with the same settings (also empty, half filled in and broken), and compares every picture, setting and request.

    dotnet build Spotify/Spotify.csproj -c Release -p:TestDeck=true -o Spotify/tests/out/bin
    python Spotify/tests/update.py [commit of the older version, default 5600c7f = 2.1.1]
"""
import io, json, os, shutil, subprocess, sys, tarfile, tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
OLD = sys.argv[1] if len(sys.argv) > 1 else '5600c7f'
WORK = Path(tempfile.gettempdir()) / f'StanSpotifyOld-{OLD}'


def change(file, *pairs):
    p = WORK / 'Spotify' / file; s = p.read_text('utf-8-sig')
    for a, b in pairs:
        assert s.count(a) == 1, (file, a[:70], s.count(a)); s = s.replace(a, b)
    p.write_text(s, 'utf-8')


def build_old():
    """The older version with a made up Spotify, like FakeSpotify.cs does for this one. Nothing else in it changes."""
    shutil.rmtree(WORK, ignore_errors=True); WORK.mkdir()
    tar = subprocess.run(['git', 'archive', OLD, 'Spotify', 'VolumeLauncher/src', 'DialStack/shared', 'Setup/shared', *(['VPN/shared'] if subprocess.run(['git', 'cat-file', '-e', OLD + ':VPN/shared'], cwd=REPO, capture_output=True).returncode == 0 else [])], cwd=REPO, check=True, capture_output=True).stdout
    tarfile.open(fileobj=io.BytesIO(tar)).extractall(WORK, filter='data')
    if (WORK / 'Spotify/tests/FakeSpotify.cs').exists(): return finish('-p:TestDeck=true')  # it can be tested as it is
    here = REPO / 'Spotify'; now = lambda f: (here / f).read_text('utf-8-sig')
    folder = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanSpotify"'
    for f in ('src/DuckLeftover.cs', 'src/LikedIndex.cs', 'src/SpotifyApi.cs', 'src/Program.cs'): change(f, (folder, 'Path.GetTempPath(), "StanSpotifyTest"'))
    change('src/SpotifyApi.cs', ('    private const string Api = "https://api.spotify.com/v1";', '    private static readonly string Api = Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_API")!;'),
           ('        if (_refresh == null || _clientId == null) return null;\n', '        if (_refresh == "test") return "test";\n        if (_refresh == null || _clientId == null) return null;\n'),
           ('    public SpotifyApi()\n    {\n', '    public SpotifyApi()\n    {\n        if (true) { _refresh = _clientId = "test"; _userId = "me"; Name = "Test"; return; }\n'))
    change('src/Lyrics.cs', ('"https://lrclib.net/api/" + path', 'Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_API") + "/lyrics/" + path'))
    p = WORK / 'Spotify/src/SpotifyMedia.cs'; s = p.read_text('utf-8-sig')
    a, b = s.index('    public async Task RefreshAsync()'), s.index('    private static async Task<(string?'); s = s[:a] + s[b:]
    a, b = s.index('    public async Task PlayPause()'), s.index('/// <summary>Spotify\'s own volume in the Windows mixer'); s = s[:a] + '}\n\n' + s[b:]
    s = s.replace('internal sealed class SpotifyMedia\n', 'internal sealed partial class SpotifyMedia\n').replace('    public static bool IsRunning => Process.GetProcessesByName("Spotify").Length > 0;\n', '')
    p.write_text(s, 'utf-8')
    fake = now('tests/FakeSpotify.cs').split('internal static class TestPaint')[0]
    fake = fake.replace('var crop = Middle(src);', 'var crop = new Rectangle(0, 0, src.Width, src.Height);').replace('(_backdrop, _backdropDim, _keyCover, _cover) = (Backdrop(src, crop, 150), Backdrop(src, crop, 215), Square(src, crop), new CoverArt(key, Whole(src, crop)));', '(_backdrop, _backdropDim, _keyCover) = (Backdrop(src, crop, 150), Backdrop(src, crop, 215), Square(src, crop));')
    fake = fake.replace('Wanted(new MediaState(', '(new MediaState(').replace(', DateTime.UtcNow, _cover)', ', DateTime.UtcNow)')
    import re; fake = re.sub(r'\s*Want\([^;]*\);', '', fake)
    (WORK / 'Spotify/src/FakeSpotify.cs').write_text(fake, 'utf-8')
    finish()


def finish(*more):
    r = subprocess.run(['dotnet', 'build', *more, str(WORK / 'Spotify/Spotify.csproj'), '-c', 'Release', '-o', str(WORK / 'deck/bin'), '-v', 'q', '--nologo'], capture_output=True, text=True)
    if r.returncode: sys.exit('the older version does not build:\n' + '\n'.join(sorted({l for l in r.stdout.splitlines() if ' error ' in l})[:8]))
    shutil.copytree(WORK / 'Spotify/sdPlugin', WORK / 'deck', dirs_exist_ok=True)


def record(name, out):
    tmp = WORK / f'tmp-{name}'; tmp.mkdir(exist_ok=True)
    return subprocess.Popen([sys.executable, str(REPO / 'Spotify/tests/deck.py'), 'record', str(WORK / f'{name}.json')], stdout=subprocess.PIPE, text=True,
                            env=os.environ | {'TMP': str(tmp), 'TEMP': str(tmp), 'DECK_OUT': str(out), 'STANSPOTIFY_TEST_PAUSED': '1'})


if __name__ == '__main__':
    build_old()
    runs = [record('old', WORK / 'deck'), record('new', REPO / 'Spotify/tests/out')]
    logs = [r.communicate(timeout=170)[0] for r in runs]
    print(*('  ' + l for l in ''.join(logs).splitlines() if not l.startswith('ok')), sep='\n')
    old, new = (json.loads((WORK / f'{n}.json').read_text('utf-8')) for n in ('old', 'new'))
    bad = 0
    for c in old:
        for step in old[c]:
            for what in old[c][step]:
                a, b = old[c][step][what], new[c][step][what]
                if a == b: continue
                if what == 'dial' and a and b and a['layout'] == b['layout']:
                    items = {k: (str(a['items'].get(k))[:90], str(b['items'].get(k))[:90]) for k in a['items'] | b['items'] if a['items'].get(k) != b['items'].get(k)}
                    a, b = 'items', items
                bad += 1; print('FAIL', c, '|', step, '|', what, '|', str(a)[:200], '->', str(b)[:400])
    print(f'{len(old)} keys and dials with settings from {OLD}: {bad} differences'); sys.exit(1 if bad or any(r.returncode for r in runs) else 0)
