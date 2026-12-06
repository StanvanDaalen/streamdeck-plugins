// Settings panel (pi.html) of F1 Race Control: one page for every key and dial, showing only what applies to it.
let ws, uuid, actionId = '', kind = '', hueToggled = false, isDial = false, dialSettings = {};
const STORE = 'f1Section-';
const $ = id => document.getElementById(id);
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const send = payload => ws && ws.readyState === 1 &&
  ws.send(JSON.stringify({ event: 'sendToPlugin', context: uuid, action: actionId, payload }));

// What each key does, in the (i) of Controls: one line per action ("Press", "Hold"…) and what the key shows.
const ctl = (what, text) => `<div><span>${what}</span><span>${text}</span></div>`;
const shows = text => ctl('Shows', text);
const HELP = {
  close:
    ctl('Press, no session', 'F1 Party opens on its calendar, to pick a race or another session.') +
    ctl('Press, a session open', 'Ends the session. With F1 Party: the streams, MultiViewer and Ultimate F1 Viewer close, the desktop, lights and taskbar go back (as set in F1 Party under Settings → Close); the party stays, and as the host you end it for everyone. Without F1 Party: the plugin closes F1, the same as holding Race or Quali.') +
    shows('<b>…</b> while closing.'),
  replay:
    ctl('Press', 'The main stream 10 seconds back, to see something again. Your onboards follow, and as the F1 Party host the whole party does.') +
    shows('Grey while there is no stream.'),
  hide:
    ctl('Press', 'F1 on its own desktop: over to your first desktop (where F1 Party is), press again to go back. Otherwise: minimizes the F1 windows and mutes everything; press again to bring it all back.') +
    ctl('Hold 1 s', 'Refreshes only the streams that are stuck (loading circle, frozen or broken), in their own place and with their own sound, and starts streams that went missing again where they were. Then the onboards sync to the main stream and the best of the rest is picked again. While F1 is hidden or on another desktop, nothing new is started.') +
    shows('<b>…</b> while refreshing. <b>HIDE</b> with an arrow down while you see F1, <b>SHOW</b> in grey with an arrow up while it is out of sight.'),
  refresh:
    ctl('Press', 'Refreshes only the streams that are stuck (loading circle, frozen or broken), in their own place and with their own sound, and starts streams that went missing again where they were. The same as holding Hide.') +
    shows('<b>…</b> while refreshing.'),
  invite:
    ctl('Press', 'Sends the F1 Party invite to Discord. Not in a party yet: it starts one first.') +
    shows('A tick when the invite went out.'),
  back:
    ctl('Press', 'Back to the profile you came from.') +
    shows('Part of the F1 Race Control profile; take it off if you don’t need it.'),
  profile:
    ctl('Press', 'Opens the F1 Race Control profile on this Stream Deck. The first time, Stream Deck asks to install it.') +
    shows('Put this key on your own main page.'),
  start:
    ctl('Press', 'Start together in F1 Party: the five start lights for the whole party, then everyone plays at the same moment. Not in a party yet: it starts one first. Only the host can start.') +
    shows('The five lights come on one by one during the countdown.'),
  mode:
    ctl('Press', 'Starts F1: its own desktop, MultiViewer and Ultimate F1 Viewer in place, the flags and the layout. Already running? Nothing happens.') +
    ctl('Double-press', 'Hides F1 (windows minimized, streams muted). Again to bring it back.') +
    ctl('Hold 1 s', 'Closes F1: lights back to normal, apps closed (as set below), back to desktop 1.') +
    shows('<b>…</b> while busy and <b>HID</b> while hidden.'),
  session:
    ctl('Press', 'A session on track? Opens it with its own layout (practice, qualifying or race). Otherwise the next page: weather, wind, chance of rain (live only), leader, fastest lap (race) and safety cars or red flags (when there were any). Back to the first page after 30 seconds.') +
    shows('The time remaining (qualifying, practice) or laps (race). With nothing on track, the next session with a countdown. Follows replays too.'),
  flags:
    ctl('Press', 'Flags on the lights on or off.') +
    ctl('Turn', 'Flag brightness.') +
    ctl('Click', 'Flags on or off.') +
    ctl('Tap', 'Tests all colors.') +
    shows('Your Hue lights show the track status: yellow, Safety Car/VSC (orange), red and the chequered flag; then green briefly and back to your own lighting.'),
  zone:
    ctl('Turn', 'Chooses which lights show the flags: the rooms and zones of your Hue bridge.') +
    shows('The bar shows where you are in that list. Without Hue: "Not set up".'),
  volume:
    ctl('Turn', 'Louder or quieter.') +
    ctl('Click / Tap', 'Mute on or off.') +
    shows('The volume of the main screen in MultiViewer.'),
  latency:
    ctl('Turn', 'Shifts the stream by one step.') +
    ctl('Click', 'Go live (in a replay: back to 0s), or pause, as set below.') +
    ctl('Tap', 'The other one of those two.') +
    shows('How far behind live you are, or how far a replay is shifted: <b>0s</b>, <b>-40s</b> (behind), <b>+3s</b> (ahead). A new live stream starts at your start delay.'),
  live:
    ctl('Press', 'Drops the delay and goes live. In a replay: back to before you shifted.') +
    shows('<b>YOU\'RE LIVE</b>, how far behind you are (such as <b>-40s</b>) or <b>REPLAY</b>.'),
  sync:
    ctl('Press', 'Not in a party: starts an F1 Party. In one: sync. As a guest you jump to the host; as the host your streams and those of everyone else sync to your main screen.') +
    ctl('Double-press', 'Copies the party code.') +
    ctl('Triple-press', 'Sends the invite to Discord.') +
    ctl('Hold 1 s', 'Leaves the party (as the host: ends it).') +
    ctl('F1 Party', 'Works with the F1 Party app (it opens by itself). Set up Discord invites in F1 Party once. Without F1 Party, a press syncs your streams to the main screen.') +
    shows('In an F1 Party: how many watch (green: all in sync, amber: someone is not yet, red: no connection) and the party code.'),
  pause:
    ctl('Press', 'Pause or play. In an F1 Party: see Pause everyone.') +
    shows('Time spent paused counts as delay behind live.'),
  race:
    ctl('Press', 'Opens your race setup: the MultiViewer setup (onboards, F1 LIVE, timing), then the Ultimate F1 Viewer layout on top (flag bars, battle mode).') +
    ctl('Hold 1 s', 'Closes F1.') +
    ctl('F1 Party', 'When installed, F1 Party opens it the way its Open with says (a party you host switches along).') +
    shows('For the live race, or the replay open in MultiViewer. Starts F1 Mode first when it isn\'t running.'),
  quali:
    ctl('Press', 'Opens your qualifying setup: the MultiViewer setup (onboards, F1 LIVE, timing), then the Ultimate F1 Viewer layout on top (flag bars).') +
    ctl('Hold 1 s', 'Closes F1.') +
    ctl('F1 Party', 'When installed, F1 Party opens it the way its Open with says (a party you host switches along).') +
    shows('For the live qualifying, or the replay open in MultiViewer. Starts F1 Mode first when it isn\'t running.'),
  fullscreen:
    ctl('Press', 'The main MultiViewer screen fullscreen, or back.') +
    shows('<b>ON</b> while it is fullscreen.'),
};

// Reset to defaults: which settings each part holds, per key. The settings are shared by all F1 keys.
const PART_KEYS = {
  mode: { general: ['ModeDesktop', 'ModeLayout', 'TaskbarMode', 'ModeFlagsOn'], controls: ['CloseMultiViewer', 'CloseUf1', 'CloseDesktop'] },
  latency: { general: ['BaseLatency'], controls: ['LatencyStep', 'LatencyPush'] },
  flags: { general: ['FlagsEnabled', 'ShowYellow', 'ShowSafetyCar', 'VscPulse', 'ShowRed', 'ShowChequered', 'GreenSeconds'] },
  volume: { controls: ['VolumeStep'] },
  live: { controls: ['LiveSyncAll'] },
  pause: { controls: ['PauseAll', 'PauseParty'] },
  race: { general: ['RaceMvSetup', 'RaceLayout', 'OpenLatestReplay', 'LayoutCloseCurrent', 'StartFromBeginning', 'FitLiveTiming', 'BattleEnabled', 'BattleRight', 'BattleLive', 'RestEnabled', 'RestLive', 'TopTeams'] },
  quali: { general: ['QualiMvSetup', 'QualiLayout', 'OpenLatestReplay', 'LayoutCloseCurrent', 'StartFromBeginning', 'FitLiveTiming', 'RestEnabled', 'RestLive', 'TopTeams'] },
};
const PART_NAMES = { general: 'General', controls: 'Controls', all: 'All' };
const RESET_QUESTIONS = {
  general: 'Reset General to the suggested settings? These settings are shared by all F1 keys.',
  controls: 'Reset Controls to the suggested settings? These settings are shared by all F1 keys.',
  all: 'Reset all settings on this key to the suggested defaults? They are shared by all F1 keys. The Hue pairing and window positions stay.',
};
const resetKeys = what => { const parts = PART_KEYS[kind] || {}; return what === 'all' ? Object.values(parts).flat() : parts[what] || []; };
function buildReset() {
  const parts = Object.keys(PART_KEYS[kind] || {});
  const list = parts.length > 1 ? [...parts, 'all'] : parts;
  // Each section gets its own Reset at the bottom; Reset all sits at the very bottom.
  document.querySelectorAll('.sectionReset').forEach(x => x.remove());
  const bottom = [];
  for (const w of list) {
    const sec = w === 'all' ? null : $('sec' + PART_NAMES[w]);
    const btn = `<button class="reset" data-what="${w}" title="${w === 'all' ? 'Every setting of this key' : 'The settings under ' + PART_NAMES[w]}, for all F1 keys">Reset ${PART_NAMES[w].toLowerCase()}</button>`;
    if (sec && !sec.classList.contains('hide')) sec.insertAdjacentHTML('beforeend', `<div class="sectionReset">${btn}</div>`);
    else bottom.push(btn);
  }
  const tip = '<div><span>Per section</span><span>Each section has its own Reset button at the bottom</span></div><div><span>Shared</span><span>These settings are shared by all F1 keys</span></div>';
  $('resetRow').innerHTML = bottom.join('') + `<span class="info" tabindex="0">i<span class="tip">${tip}</span></span>`;
  if (!bottom.length) $('secDefaults').classList.add('hide');
  for (const b of document.querySelectorAll('button.reset'))
    b.addEventListener('click', () => askReset(resetWhat === b.dataset.what ? null : b.dataset.what));
}

function connectElgatoStreamDeckSocket(port, inUuid, registerEvent, info, actionInfo) {
  uuid = inUuid;
  try {
    const a = JSON.parse(actionInfo);
    actionId = a.action;
    isDial = a.payload?.controller === 'Encoder';
    dialSettings = a.payload?.settings || {};
  } catch {}
  kind = actionId.split('.').pop();
  $('help').innerHTML = HELP[kind] || '';
  document.querySelectorAll('.box').forEach(b => b.classList.toggle('hide', !b.dataset.for.split(' ').includes(kind)));
  // Size is for the dial's screen only (Flags is a key too), and is this dial's own setting.
  if (!isDial) { $('sizeRow').classList.add('hide'); $('sizeScopeRow').classList.add('hide'); if (kind !== 'back') $('secLook').classList.add('hide'); }
  showSize();
  document.querySelectorAll('.race-only').forEach(b => b.classList.toggle('hide', kind !== 'race'));
  buildReset();
  // The first section that shows has no line above it. A key without Controls settings has no Controls section:
  // what the key does then sits in the (i) of the first section that shows, or as plain lines without any section.
  const visible = [...document.querySelectorAll('details.section')].filter(d => !d.classList.contains('hide'));
  if (visible.length) {
    visible[0].classList.add('first');
    if ($('secControls').classList.contains('hide')) visible[0].querySelector('.sumTitle').append($('helpInfo'));
  } else if (HELP[kind]) {
    $('plainHelp').innerHTML = HELP[kind];
    $('plainHelp').classList.remove('hide');
  }
  // Few settings on this key: nothing to fold, every section stays open as a plain heading.
  const settings = visible.filter(d => d.id !== 'secDefaults')
    .flatMap(d => [...d.querySelectorAll('input, select, button')]).filter(el => !el.closest('.hide'));
  if (settings.length <= 6) visible.forEach(d => { d.classList.add('flat'); d.open = true; });
  ws = new WebSocket('ws://127.0.0.1:' + port);
  ws.onopen = () => { ws.send(JSON.stringify({ event: registerEvent, uuid })); send({}); };
  ws.onmessage = e => {
    const m = JSON.parse(e.data);
    if (m.event === 'sendToPropertyInspector') apply(m.payload);
    if (m.event === 'didReceiveSettings') { dialSettings = m.payload?.settings || {}; showSize(); }
    if (m.event === 'sendToPropertyInspector' && m.payload?.dialSize) { dialSize = m.payload.dialSize; showSize(); }
  };
}

function nameOf(p, id) { const l = (p.layouts || []).find(x => x.id === id); return l ? l.name : id; }

function apply(p) {
  const s = p.settings || {};
  const row = (cls, name, what) => `<div class="st"><span class="dot ${cls}"></span><span class="name">${name}</span><span class="what">${what}</span></div>`;
  $('status').innerHTML =
    row(p.mvReady ? 'ok' : p.mvOnline ? 'mid' : 'bad', 'MultiViewer',
        p.mvReady ? 'connected' : p.mvOnline ? 'open, but not started by F1 Mode: setups cannot be opened' : 'not open') +
    row(p.uf1Ready ? 'ok' : p.uf1Running ? 'mid' : 'bad', 'Ultimate F1 Viewer',
        p.uf1Ready ? 'connected' : p.uf1Running ? 'running without connection, restarted by F1 Mode, Race or Quali' : 'not open');
  const both = p.mvReady && p.uf1Ready;
  $('appsSummary').textContent = '· ' + (both ? 'connected' : p.mvReady || p.uf1Ready ? 'partly connected' : 'not open');
  $('appsSummary').classList.toggle('ok', !!both);

  $('zone').innerHTML = (p.zones || []).map(z => `<option>${esc(z)}</option>`).join('');
  $('bridge').textContent = p.paired ? 'Paired (' + (s.BridgeIp || '') + ')' : 'Not paired';
  $('bridge').classList.toggle('ok', !!p.paired);
  $('hueSummary').textContent = '· ' + (p.paired ? 'paired' : 'not paired');
  $('hueSummary').classList.toggle('ok', !!p.paired);
  // Opens by itself while the bridge still needs pairing, and on the Flag lights dial (its only setting).
  if (!hueToggled && !$('secHue').classList.contains('flat')) $('secHue').open = !p.paired || kind === 'zone';
  $('pair').textContent = p.paired ? 'Pair again' : 'Pair bridge';
  const msg = p.status || '';
  const isSave = /saved as layout|Saving failed/.test(msg), isPlaces = /Positions saved|No F1 windows/.test(msg);
  $('pairStatus').textContent = msg;
  $('pairStatus').classList.toggle('hide', !msg || isSave || isPlaces);
  if (isSave) { $('saveStatus').textContent = msg; $('saveStatus').classList.remove('hide'); }
  if (isPlaces) { $('placesStatus').textContent = msg; $('placesStatus').classList.remove('hide'); }
  $('placeMv').textContent = p.placeMv || '–';
  $('placeUf1').textContent = p.placeUf1 || '–';
  $('latencyPush').querySelectorAll('button').forEach(b => b.classList.toggle('on', b.value === (s.LatencyPush || 'live')));
  $('latencyTouch').textContent = s.LatencyPush === 'pause' ? 'Go live' : 'Pause / play';

  // Race/Quali: any of the viewer's layouts can be chosen.
  if (kind === 'race' || kind === 'quali') {
    const key = kind === 'race' ? 'RaceLayout' : 'QualiLayout';
    const found = kind === 'race' ? p.raceFound : p.qualiFound;
    $('layout').dataset.key = key;
    $('layout').innerHTML = `<option value="">Automatic (by name${found ? ': ' + esc(nameOf(p, found)) : ''})</option>` +
      (p.layouts || []).map(l => `<option value="${esc(l.id)}">${esc(l.name)} – ${l.windows} windows</option>`).join('');
    const mvKey = kind === 'race' ? 'RaceMvSetup' : 'QualiMvSetup';
    const mvFound = kind === 'race' ? p.raceSetupFound : p.qualiSetupFound;
    $('mvSetup').dataset.key = mvKey;
    $('mvSetup').innerHTML = `<option value="">Automatic (by name${mvFound ? ': ' + esc(mvFound) : ''})</option>` +
      (p.mvSetups || []).map(m => `<option value="${esc(m.name)}">${esc(m.name)} – ${m.players} players, ${m.windows - m.players} timing windows</option>`).join('');
  }

  document.querySelectorAll('[data-key]').forEach(el => {
    const k = el.dataset.key;
    if (!(k in s) || document.activeElement === el) return;
    if (el.type === 'checkbox') el.checked = !!s[k];
    else el.value = s[k] == null ? '' : Array.isArray(s[k]) ? s[k].join(', ') : String(s[k]);
  });
}

document.addEventListener('change', e => {
  const el = e.target, k = el.dataset && el.dataset.key;
  if (!k) return;
  send({ [k]: el.type === 'checkbox' ? el.checked : el.value });
});
$('latencyPush').querySelectorAll('button').forEach(b => b.addEventListener('click', () => send({ LatencyPush: b.value })));
// Look → Size: stored with this dial (Stream Deck's own per-action settings); Panel unless set to Full.
// The plugin tells which size the dial has now: its own choice, or the one set with Same size on.
let dialSize = 'panel';
function showSize() { $('size').querySelectorAll('button').forEach(b => b.classList.toggle('on', b.value === dialSize)); }
$('sizeAll').addEventListener('click', () => { send({ sizeAll: dialSize, sizeScope: $('sizeScope').value }); const b = $('sizeAll'); b.textContent = 'Applied'; setTimeout(() => b.textContent = 'Apply', 1500); });
$('size').querySelectorAll('button').forEach(b => b.addEventListener('click', () => {
  dialSize = b.value;
  dialSettings = { ...dialSettings, size: b.value, sizeAt: String(Date.now()) };
  showSize();
  if (ws && ws.readyState === 1) ws.send(JSON.stringify({ event: 'setSettings', context: uuid, payload: dialSettings }));
}));
$('pair').addEventListener('click', () => send({ pair: true }));
$('savePlaces').addEventListener('click', () => send({ SavePlaces: true }));
$('saveLayout').addEventListener('click', () => send({ saveLayout: true }));
$('test').addEventListener('click', () => send({ test: true }));
$('secHue').querySelector('summary').addEventListener('click', () => { hueToggled = true; });

// Info icons: hover shows the tip, a click keeps it open until you click elsewhere.
document.addEventListener('click', e => {
  const icon = e.target.closest('.info');
  document.querySelectorAll('.info.open').forEach(i => { if (i !== icon) i.classList.remove('open'); });
  if (icon) { e.preventDefault(); if (!e.target.closest('.tip')) icon.classList.toggle('open'); }
});

// Reset per part, after a Reset / Cancel question. The plugin puts those settings back to its defaults.
let resetWhat = null;
function askReset(what) {
  resetWhat = what;
  document.querySelectorAll('button.reset').forEach(x => x.classList.toggle('on', x.dataset.what === what));
  $('resetQuestion').textContent = (what && RESET_QUESTIONS[what]) || '';
  const at = what && document.querySelector(`button.reset[data-what="${what}"]`);
  if (at) at.parentElement.after($('resetConfirm'));
  $('resetConfirm').classList.toggle('hide', !what);
}
$('resetNo').addEventListener('click', () => askReset(null));
$('resetYes').addEventListener('click', () => { const w = resetWhat; askReset(null); if (w) send({ reset: resetKeys(w) }); });

// Open and closed sections are remembered on this computer (Philips Hue opens by itself when it needs pairing).
for (const d of document.querySelectorAll('details.section[id]')) {
  d.querySelector('summary').addEventListener('click', e => { if (d.classList.contains('flat')) e.preventDefault(); });
  if (d.id === 'secHue') continue;
  const saved = localStorage.getItem(STORE + d.id);
  if (saved !== null) d.open = saved === '1';
  d.addEventListener('toggle', () => { if (d.classList.contains('flat')) return; try { localStorage.setItem(STORE + d.id, d.open ? '1' : '0'); } catch { } });
}
