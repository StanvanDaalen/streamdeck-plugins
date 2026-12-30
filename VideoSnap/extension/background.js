// Passes "a video went fullscreen" on to the helper, which puts Chrome's window on the 16:9 part of the monitor.
// The helper only runs while a video is fullscreen; the open port keeps this service worker awake meanwhile.
const HOST = 'nl.stan.sidevideo';
const videos = new Map(); // tab id -> { port, back, side, whole, own }. own: our button made it fullscreen. back: { id, place }, Chrome's window as it was before fullscreen
const wanted = new Map(); // tab id -> timer: where the button was clicked: also when "automatically" is off

const settings = () => chrome.storage.local.get({ auto: false, side: 'left', tall: 'top', bars: 'black', taskbar: false, shrink: false }); // tall: on a monitor on its side. bars: what comes between three videos there; taskbar: whether it also stays with three; it does with one or two. shrink: the video gets smaller for an app that is too wide
const kind = side => /top|bottom|middle/.test(side) ? 'tall' : 'side';
const video = tab => videos.get(tab) || videos.set(tab, {}).get(tab);

// Every video has a helper of its own; two on one monitor find each other.
function connect(tab) {
  const v = video(tab);
  if (v.port) return v.port;
  chrome.action.setBadgeText({ text: '' });
  chrome.action.setTitle({ title: chrome.runtime.getManifest().action.default_title });
  const p = v.port = chrome.runtime.connectNative(HOST);
  p.onMessage.addListener(m => {
    if (m.state === 'tab') { beside(Number(m.side), tab); return; } // chosen in the free space
    if (m.state === 'covered') { v.place = m.side; v.covered?.(); return; } // where the video goes
    if (m.state === 'sound') { mute(tab); return; } // the bar above a video, with three of them
    if (m.state === 'only') { only(tab); return; }
    if (m.state === 'leave') { leave(tab); return; }
    if (m.state === 'nobar') { if (v.hushed) mute(tab, false); return; }
    if (m.state === 'tabs') { sendTabs(tab, p); return; } // the choice opens again: what is there now
    v.whole = m.state === 'whole';
    if (m.state === 'side') {
      if (v.side && v.side !== m.side) sendTabs(tab, p); // the choice opens again on the other side
      v.side = m.side;
      pin(tab, { [kind(m.side)]: m.side }).then(fits => { if (fits !== null && v.port === p) say(p, { cmd: 'fits', fits }); say(p, { cmd: 'drawn' }); });
      // The next video on the same side; of two videos the first one decides.
      if ([...videos.values()].filter(x => x.port).length === 1 && !m.side.startsWith('middle')) chrome.storage.local.set({ [kind(m.side)]: m.side.split('-')[0] });
    } else pin(tab, null).then(() => { if (m.state === 'whole') say(p, { cmd: 'drawn' }); });
    if (m.state === 'off' || m.state === 'none') {
      if (v.port === p) v.port = null;
      v.side = null;
      v.stopped?.();
      if (v.hushed) quiet(tab);
      if (m.side === 'placed') v.back = null; // the window stands where the video was
      else if (m.state === 'off') putBack(v);
      // The still of the video glides to where it is in the page now; then the helper is done.
      (m.state === 'off' ? where(tab, true) : Promise.resolve()).then(video => { if (video) say(p, { cmd: 'land', video }); }).finally(() => p.disconnect());
    }
    deckNews();
  });
  p.onDisconnect.addListener(() => {
    const error = chrome.runtime.lastError?.message;
    if (v.port === p) v.port = null;
    v.stopped?.();
    deckNews();
    if (error) problem(error);
    // Without the helper there is no choice beside the video, only black: then the whole monitor again, and say why.
    if (error && v.used === p) pin(tab, null).then(() => chrome.scripting.executeScript({ target: { tabId: tab }, func: notice, args: [reason(error)] })).catch(() => {});
  });
  return p;
}

const say = (port, m) => { try { port.postMessage(m); } catch { } }; // it can be gone

// Where the video is in the page. settle: after the page has its new size.
const where = (tab, settle) => within(settle ? 450 : 120, chrome.tabs.sendMessage(tab, { where: true, settle }, { frameId: 0 }));

// Just before the page goes in or out of fullscreen: the helper lays a still of the monitor over the steps in between.
async function cover(tab) {
  const v = video(tab);
  v.place = '';
  const [at, chosen, set] = await Promise.all([where(tab), neighbours(tab), settings()]);
  if (!at) return;
  const p = connect(tab);
  await new Promise(done => {
    v.covered = done;
    setTimeout(done, 400);
    say(p, { cmd: 'cover', video: at, ...set, ...chosen.free, chosen: Object.keys(chosen.free).length > 0 });
  });
  v.covered = null;
}

// The mouse is on the button: the helper is ready by the time of the click.
function warm(tab) {
  const v = video(tab), p = connect(tab);
  clearTimeout(v.cooling);
  v.cooling = setTimeout(() => { if (v.port === p && v.used !== p) { v.port = null; p.disconnect(); } }, 8000);
}
const runs = v => v.port && v.used === v.port;

// Puts the video on a side inside the page. false: this site does not allow it, then the helper makes the window smaller.
const pin = (tab, side) => chrome.tabs.sendMessage(tab, { pin: side }, { frameId: 0 }).catch(() => false);

async function turnOn(tab) {
  const { bars, taskbar, shrink } = await settings();
  const v = video(tab);
  let was = null;
  for (let i = 0; i < 10 && v.back?.place && !(was = await before(tab)); i++) await new Promise(r => setTimeout(r, 30));
  // The place the still glides to; the same for the page, so that has to be done only once.
  const place = v.place;
  v.place = '';
  const { side, tall } = { ...await settings(), ...ownSide(was), ...(await neighbours(tab)).free, ...place && { [kind(place)]: place } };
  // Quickly out of fullscreen and back: the helper of the previous time first has to put everything back.
  if (v.port && v.used === v.port) {
    const stopped = new Promise(done => { v.stopped = done; setTimeout(done, 3000); });
    say(v.port, { cmd: 'off' });
    await stopped;
    v.stopped = null;
  }
  // null: the page does not have the size of the monitor yet.
  let fits = null;
  for (let i = 0; i < 12 && (fits = await pin(tab, place ? { [kind(place)]: place } : { side, tall })) === null; i++) await new Promise(r => setTimeout(r, 60));
  const p = v.used = connect(tab);
  say(p, { cmd: 'on', side, tall: tall.split('-')[0], bars, taskbar, shrink, fits: fits === true, was: was || await before(tab) });
  sendTabs(tab, p);
  tellSound(tab);
}

// ---------- the sound, for the bar above each of three videos ----------

const tellSound = async tab => { const t = await chrome.tabs.get(tab).catch(() => null), v = video(tab); if (!t || !runs(v)) return; say(v.port, { cmd: 'muted', muted: t.mutedInfo.muted }); chrome.tabs.sendMessage(tab, { muted: t.mutedInfo.muted }, { frameId: 0 }).catch(() => {}); };
chrome.tabs.onUpdated.addListener((tab, info) => { if (info.mutedInfo && videos.has(tab)) tellSound(tab); });

// hushed: turned off here, so also turned on again here.
async function mute(tab, muted) {
  const t = await chrome.tabs.get(tab).catch(() => null);
  if (!t) return; // the tab was closed
  muted ??= !t.mutedInfo.muted;
  video(tab).hushed = muted;
  await chrome.tabs.update(tab, { muted }).catch(() => {});
}

// You hear only this one. When that is so already: all of them again.
async function only(tab) {
  const all = [...videos].filter(([, v]) => runs(v) && v.side).map(([id]) => id), off = new Set();
  for (const id of all) if ((await chrome.tabs.get(id).catch(() => null))?.mutedInfo.muted) off.add(id);
  const already = !off.has(tab) && all.every(id => id === tab || off.has(id));
  for (const id of all) { const muted = !already && id !== tab; if (muted !== off.has(id)) await mute(id, muted); }
}

// Runs in the page: Netflix only lets its own player go to another moment.
function netflixSeek(seconds) {
  const player = window.netflix?.appContext?.state?.playerApp?.getAPI?.().videoPlayer;
  for (const id of player?.getAllPlayerSessionIds?.() || []) player.getVideoPlayerBySessionId(id)?.seek(seconds * 1000);
}

// A video without sound that leaves: paused, so its sound can be on again without you suddenly hearing it.
async function quiet(tab) {
  await chrome.scripting.executeScript({ target: { tabId: tab, allFrames: true }, func: () => document.querySelectorAll('video').forEach(v => v.pause()) }).catch(() => {});
  await mute(tab, false);
}

const leave = tab => cover(tab).then(() => chrome.scripting.executeScript({ target: { tabId: tab }, func: () => document.exitFullscreen() })).catch(() => {});

// On a monitor on its side: a window around the middle, that is not nearly as high as the monitor.
const inMiddle = (y, height) => Math.abs(y - .5) < .125 && height < .7;

// The video goes to the side where Chrome's window already was; on a monitor on its side that can be the middle too.
// In the middle of a wide one, or maximized: the side of the last time.
function ownSide(was) {
  if (!was) return {};
  const x = was[0] + was[2] / 2, y = was[1] + was[3] / 2, middle = c => Math.abs(c - .5) < .05;
  return { ...!middle(x) && { side: x < .5 ? 'left' : 'right' }, ...inMiddle(y, was[3]) ? { tall: 'middle' } : !middle(y) && { tall: y < .5 ? 'top' : 'bottom' } };
}

// Where Chrome's window was before fullscreen, as parts of the monitor: an app beside it there comes along by itself.
async function before(tab) {
  const { id, place } = videos.get(tab)?.back || {};
  const m = place && await chrome.windows.get(id).catch(() => null); // fullscreen now, so this is the monitor
  if (m?.state !== 'fullscreen') return null;
  return [(place.left - m.left) / m.width, (place.top - m.top) / m.height, place.width / m.width, place.height / m.height];
}

// The videos already on this tab's monitor. free: the side that is left; full: there is no room for another one.
async function neighbours(tab) {
  const taken = [];
  let m = null;
  const place = async id => chrome.windows.get((await chrome.tabs.get(id)).windowId).catch(() => null);
  const mine = await place(tab).catch(() => null);
  if (!mine) return { free: {}, full: false };
  const x = mine.left + mine.width / 2, y = mine.top + mine.height / 2;
  for (const [id, v] of videos) {
    if (id === tab || !v.port || !v.side) continue;
    const w = await place(id).catch(() => null);
    if (w && x > w.left && x < w.left + w.width && y > w.top && y < w.top + w.height) {
      taken.push(v.side.split('-')[0]);
      m = w;
    }
  }
  if (!m) return { free: {}, full: false };
  // How many of 16:9 fit: two beside each other, or three above each other on a monitor on its side.
  const tall = m.height > m.width, fit = Math.floor((tall ? m.height / m.width * 16 / 9 : m.width / m.height * 9 / 16) + .03);
  const places = tall ? ['top', 'bottom', 'middle'].slice(0, Math.max(2, fit)) : ['left', 'right'];
  // Fullscreen already: where its window was before that.
  const own = mine.state === 'fullscreen' ? videos.get(tab)?.back?.place : mine;
  const at = !own ? .5 : tall ? (own.top + own.height / 2 - m.top) / m.height : (own.left + own.width / 2 - m.left) / m.width;
  const wish = tall && own && places.length > 2 && inMiddle(at, own.height / m.height) ? 'middle' : Math.abs(at - .5) < .05 ? null : places[at < .5 ? 0 : 1];
  const side = wish && !taken.includes(wish) ? wish : places.find(p => !taken.includes(p));
  return { free: side ? { [tall ? 'tall' : 'side']: side } : {}, full: taken.length >= Math.min(fit, places.length) };
}

// ---------- other tabs with a video, to choose for the free space ----------

const within = (ms, promise) => Promise.race([promise.catch(() => null), new Promise(r => setTimeout(r, ms, null))]);

// Runs in the page: its video and what that shows now. Not the small, short or repeating ones of a news page.
function look() {
  const youtube = /(^|\.)youtube\.com$/.test(location.host) && location.pathname === '/watch' && new URLSearchParams(location.search).get('v');
  const size = v => { const r = v.getBoundingClientRect(); return r.width * r.height; };
  const v = [...document.querySelectorAll('video')].filter(v => size(v) > 20000 && !v.loop && v.duration > 60).sort((a, b) => size(b) - size(a))[0];
  if (!v && !youtube) return null;
  let image = '';
  if (v?.readyState >= 2 && v.videoWidth) try {
    const c = document.createElement('canvas');
    c.width = 480; c.height = Math.round(480 * v.videoHeight / v.videoWidth);
    c.getContext('2d').drawImage(v, 0, 0, c.width, c.height);
    image = c.toDataURL('image/jpeg', .75).split(',')[1];
  } catch { } // protected, or from another site
  return { image, youtube };
}

// A tab that was never looked at has no picture of its own yet.
async function poster(id) {
  const bytes = new Uint8Array(await (await fetch(`https://i.ytimg.com/vi/${encodeURIComponent(id)}/mqdefault.jpg`)).arrayBuffer());
  return btoa(Array.from(bytes, b => String.fromCharCode(b)).join(''));
}

async function sendTabs(tab, port) {
  const tabs = (await chrome.tabs.query({ url: ['http://*/*', 'https://*/*'] })).filter(t => t.id !== tab && !videos.get(t.id)?.port);
  const found = await Promise.all(tabs.map(async t => {
    const u = new URL(t.url);
    let it = t.discarded ? null : (await within(500, chrome.scripting.executeScript({ target: { tabId: t.id }, func: look })))?.[0]?.result;
    if (!it && /(^|\.)youtube\.com$/.test(u.host) && u.pathname === '/watch') it = { youtube: u.searchParams.get('v') }; // asleep, or still loading
    if (!it) return null;
    return { id: t.id, title: t.title.replace(/^\(\d+\) /, ''), image: it.image || (it.youtube && await within(400, poster(it.youtube))) || '', used: t.lastAccessed || 0 };
  }));
  try { port.postMessage({ cmd: 'tabs', tabs: found.filter(Boolean).sort((a, b) => b.used - a.used).slice(0, 8) }); } catch { } // the video stopped meanwhile
}

// The chosen tab gets a window of its own on the same monitor; the helper puts that beside the video. It stays an
// ordinary window: whether its video is snapped too is up to you, with the button in the player.
async function beside(id, first) {
  try {
    const m = await chrome.windows.get((await chrome.tabs.get(first)).windowId);
    await chrome.windows.create({ tabId: id, left: m.left + 40, top: m.top + 30, width: Math.min(m.width - 80, 1100), height: Math.min(m.height - 100, 800), focused: true });
  } catch (e) { console.warn('Video Snap:', e.message); } // closed meanwhile
}

// Chrome fits its window in the space that is free at the moment it leaves fullscreen; that was only the part beside the video.
async function putBack(v) {
  if (!v.back) return;
  const { id, place } = v.back;
  v.back = null;
  const w = await chrome.windows.get(id).catch(() => null);
  if (w?.state === 'normal' && ['left', 'top', 'width', 'height'].some(k => Math.abs(w[k] - place[k]) > 2)) chrome.windows.update(id, place).catch(() => {});
}

function problem(text) {
  console.warn('Video Snap:', text);
  chrome.action.setBadgeText({ text: '!' });
  chrome.action.setTitle({ title: 'Video Snap: ' + reason(text) });
}

const reason = error => /not found|forbidden/i.test(error) ? 'het hulpprogramma is niet geïnstalleerd. Voer het installatiebestand van Video Snap uit en probeer het opnieuw.'
  : /exited/i.test(error) ? 'het hulpprogramma is onverwacht gestopt. Probeer het opnieuw.'
  : 'het hulpprogramma kan niet starten. Misschien houdt de virusscanner of Windows het tegen.';

// Runs in the page. A popover, since that also shows above a video in fullscreen.
function notice(text) {
  document.getElementById('side-video-notice')?.remove();
  const box = document.createElement('div');
  box.id = 'side-video-notice';
  box.popover = 'manual';
  box.textContent = 'Video Snap: ' + text;
  box.style.cssText = 'position:fixed;inset:40px auto auto 50%;transform:translateX(-50%);margin:0;max-width:560px;padding:14px 20px;border:1px solid #555;border-radius:10px;background:#202020;color:#fff;font:16px/1.4 "Segoe UI",sans-serif';
  document.documentElement.append(box);
  box.showPopover();
  setTimeout(() => box.remove(), 12000);
}

chrome.runtime.onMessage.addListener((m, sender, answer) => {
  if (m.deck) { deckHeard(sender.tab.id, m.deck); return; } // for the Stream Deck: see deck.js
  const tab = sender.tab.id, v = video(tab);
  if (m.warm) { if (!v.port) warm(tab); return; }
  if (m.leaving) { if (runs(v)) say(v.port, { cmd: 'cover' }); return; }
  // The controls below the video: see content.js.
  if (m.sound) { mute(tab); return; }
  if (m.only) { only(tab); return; }
  if (m.exit) { leave(tab); return; }
  if ('seek' in m) { chrome.scripting.executeScript({ target: { tabId: tab }, world: 'MAIN', func: netflixSeek, args: [m.seek] }).catch(() => {}); return; }
  if ('fits' in m) { if (v.port) say(v.port, { cmd: 'fits', fits: m.fits }); return; }
  if (m.fullscreen) v.back = m.place && { id: sender.tab.windowId, place: m.place };
  // On a monitor with the shape of the video there is nothing to put beside it: just fullscreen, and back.
  if (m.button && !runs(v) && told.get(tab)?.same) {
    v.plain = Date.now();
    if (m.button === 'toggle') chrome.scripting.executeScript({ target: { tabId: tab }, func: () => document.exitFullscreen() }).catch(() => {});
    answer({ full: false });
    return;
  }
  if (m.button === 'start') {                    // the player's button: the fullscreen that follows is for us
    neighbours(tab).then(async ({ full }) => { if (!full) { expect(tab); if (!runs(v)) await cover(tab); } answer({ full }); });
    return true;
  }
  if (m.button === 'toggle') toggle(tab);
  else onFullscreen(tab, m.fullscreen);
});
chrome.tabs.onRemoved.addListener(tab => { videos.get(tab)?.port?.disconnect(); videos.delete(tab); });

// The same button while the video is fullscreen already.
function toggle(tab) {
  const v = video(tab);
  // Back to how it was before the button: out of fullscreen when it came from there, and otherwise the whole monitor.
  if (runs(v) && v.own && !v.whole) leave(tab);
  else if (runs(v)) say(v.port, { cmd: 'toggle' });
  else neighbours(tab).then(({ full }) => { if (full) return shake(tab); v.own = false; cover(tab).then(() => turnOn(tab)); });
}

function expect(tab) {
  clearTimeout(wanted.get(tab)); // the one of a click just before would end this one
  wanted.set(tab, setTimeout(() => wanted.delete(tab), 4000));
}

async function onFullscreen(tab, on) {
  if (!on) { if (runs(video(tab))) say(video(tab).port, { cmd: 'off' }); return; }
  const asked = video(tab).own = wanted.delete(tab);
  if (!asked && Date.now() - (video(tab).plain || 0) < 4000) return; // the Stream Deck asked for fullscreen only
  if (asked || (await settings()).auto && !(await neighbours(tab)).full) await turnOn(tab);
}

const shake = tab => chrome.scripting.executeScript({ target: { tabId: tab }, func: () => self.sideVideoShake?.() }).catch(() => {});

// The button: the video on this page goes fullscreen.
async function start(tab) {
  if ((await neighbours(tab.id)).full) return shake(tab.id);
  if (!runs(video(tab.id)) && told.get(tab.id)?.same) video(tab.id).plain = Date.now(); // see onMessage
  else {
    expect(tab.id);
    if (!runs(video(tab.id))) await cover(tab.id);
  }
  try {
    const [{ result } = {}] = await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: () => self.sideVideoStart?.() });
    // A page only goes fullscreen after a click or key on the page itself: then the helper presses a key on it.
    if (result === 'refused') say(connect(tab.id), { cmd: 'press' });
  } catch (e) { console.warn('Video Snap:', e.message); } // a page of Chrome itself
}
chrome.action.onClicked.addListener(start);

const BARS = { black: 'Alleen zwarte balken', controls: 'Zwarte balken, met bediening zodra je muis erop komt', melt: "Video's lopen in elkaar over" };

async function setBars(change) {
  await chrome.storage.local.set(change);
  const { bars, taskbar, shrink } = await settings();
  for (const v of videos.values()) if (v.port) say(v.port, { cmd: 'bars', bars, taskbar, shrink });
}

chrome.runtime.onInstalled.addListener(async () => {
  // Once: from the controls, which came by themselves, to plain black.
  const old = await chrome.storage.local.get({ bars: '', plain: false, foot: false });
  if (!old.foot) await chrome.storage.local.set({ foot: true, taskbar: false }); // the taskbar goes with the third video
  if (!old.plain) await chrome.storage.local.set({ plain: true, ...old.bars === 'controls' && { bars: 'black' } });
  const { auto, bars, taskbar, shrink } = await settings();
  await chrome.contextMenus.removeAll();
  chrome.contextMenus.create({ id: 'auto', title: 'Ook bij de gewone knop voor volledig scherm', type: 'checkbox', checked: auto, contexts: ['action'] });
  chrome.contextMenus.create({ id: 'shrink', title: 'Video kleiner maken als een app niet past', type: 'checkbox', checked: shrink, contexts: ['action'] });
  chrome.contextMenus.create({ id: 'bars', title: "Tussen drie video's boven elkaar", contexts: ['action'] });
  for (const id in BARS) chrome.contextMenus.create({ id, parentId: 'bars', title: BARS[id], type: 'radio', checked: id === bars, contexts: ['action'] });
  chrome.contextMenus.create({ id: 'taskbar', title: "Taakbalk ook weergeven bij drie video's", type: 'checkbox', checked: taskbar, contexts: ['action'] });
  // Pages that were already open get the content script too, without a reload.
  for (const tab of await chrome.tabs.query({ url: ['http://*/*', 'https://*/*'] }))
    chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ['content.js'] }).catch(() => {});
});
chrome.contextMenus.onClicked.addListener(i => { if (i.menuItemId === 'auto') chrome.storage.local.set({ auto: i.checked }); else if (i.menuItemId === 'shrink') setBars({ shrink: i.checked }); else if (i.menuItemId === 'taskbar') setBars({ taskbar: i.checked }); else if (i.menuItemId in BARS) setBars({ bars: i.menuItemId }); });

importScripts('deck.js');

importScripts('renew.js');
renewWhen(() => ![...videos.values()].some(v => v.port) && ![...told.values()].some(t => t.playing || t.pip || t.full));
