// The keys of the Stream Deck plugin Video Snap (folder VideoSnapKeys): Video Snap, Zoom to Fill, fullscreen and
// picture-in-picture for the video you watch. Only connects while there is a video; nothing leaves this PC.
const DECK = '127.0.0.1:38624/';
const told = new Map(); // tab id -> what its page tells: { playing, used, pip, zoom, full, same }
let deck = null, deckPing = 0, deckRetry = 0, deckLooking = false, deckSent = '', busy = false;
const waiting = {}; // what an answer of the plugin or the page is waited for

const deckSay = m => { if (deck?.readyState === WebSocket.OPEN) deck.send(JSON.stringify(m)); };
const later = (name, ms) => new Promise(r => { waiting[name] = r; setTimeout(r, ms, null); });
const page = (tab, m) => chrome.tabs.sendMessage(tab, m, { frameId: 0 }).catch(() => null);
const isSnapped = tab => { const v = videos.get(tab); return !!v && !!runs(v) && !!v.side && !v.whole; };

// The one that plays; of several, or when all are paused, the one you started or clicked last.
const watched = () => [...told].sort(([, a], [, b]) => b.playing - a.playing || b.used - a.used)[0]?.[0];
const floating = () => [...told].find(([, t]) => t.pip)?.[0];

function deckNews(again) {
  const tab = watched(), t = told.get(tab);
  const state = { video: !!t, playing: !!t?.playing, used: t?.used || 0, snap: isSnapped(tab), zoom: !!t?.zoom, full: !!t?.full && !isSnapped(tab), same: !!t?.same, pip: floating() !== undefined };
  const json = JSON.stringify(state);
  if (json === deckSent && again !== true) return;
  deckSent = json;
  deckSay({ state });
}

// Chrome lists every WebSocket that finds nobody as an error of this extension. A plain request that fails is not listed,
// so that one looks first whether the plugin runs (it answers 403).
async function deckConnect() {
  if (deck || deckLooking || !told.size) return;
  clearTimeout(deckRetry);
  deckLooking = true;
  const there = await fetch('http://' + DECK, { cache: 'no-store', signal: AbortSignal.timeout(5000) }).then(() => true, () => false);
  deckLooking = false;
  if (!told.size) return;
  if (!there) { deckRetry = setTimeout(deckConnect, 3000); return; }
  const s = deck = new WebSocket('ws://' + DECK);
  s.onopen = () => {
    deckNews(true);
    clearInterval(deckPing);
    deckPing = setInterval(() => deckSay({ ping: 1 }), 20000); // also keeps this service worker awake
  };
  s.onmessage = e => {
    const m = JSON.parse(e.data);
    if ('front' in m) waiting.front?.(m.front);
    else if (m.do && !busy) {
      busy = true;
      deckDo(m.do).catch(x => x.message).then(result => { busy = false; deckSay({ done: m.do, result }); deckNews(); });
    }
  };
  s.onclose = () => {
    if (deck !== s) return;
    deck = null;
    clearInterval(deckPing);
    deckRetry = setTimeout(deckConnect, 3000);
  };
}

function deckHeard(tab, m) {
  if (m.came) { waiting.key?.(true); return; }
  if (m.note) { deckSay({ note: m.note }); return; }
  if (m.result) { waiting.page?.(m.result); return; }
  if (m.state) { told.set(tab, m.state); deckConnect(); } else deckDrop(tab);
  deckNews();
}
function deckDrop(tab) {
  if (!told.delete(tab)) return;
  deckNews();
  if (!told.size) setTimeout(() => { if (!told.size) deck?.close(); }, 5000);
}
chrome.tabs.onRemoved.addListener(deckDrop);
chrome.tabs.onUpdated.addListener((tab, change) => { if (change.discarded) deckDrop(tab); });

// Going fullscreen and picture-in-picture need a real key in the page, so its window has to be in front. An extension may
// not always bring it there; the plugin can.
async function toFront(tab) {
  const t = await chrome.tabs.update(tab, { active: true });
  await chrome.windows.update(t.windowId, { focused: true });
  const answer = later('front', 2500);
  deckSay({ front: (await chrome.tabs.get(tab)).title });
  return await answer === true;
}

const host = async tab => { try { return new URL((await chrome.tabs.get(tab)).url).hostname; } catch { return 'unknown page'; } };

// Fullscreen on the whole monitor, and back.
async function wholeScreen(tab) {
  const v = video(tab);
  if (isSnapped(tab)) { say(v.port, { cmd: 'toggle' }); return 'ok'; }
  if (told.get(tab)?.full) {
    if (runs(v)) leave(tab);
    else await chrome.scripting.executeScript({ target: { tabId: tab }, func: () => document.exitFullscreen() });
    return 'ok';
  }
  if (!await toFront(tab)) return 'not in front';
  v.plain = Date.now(); // also with "automatically" on
  if (!await page(tab, { deck: 'full' })) return `the page did not answer: ${await host(tab)}`;
  const answer = later('page', 2500), key = later('key', 1900);
  deckSay({ press: true, key: 'full' });
  const result = await answer;
  return result === 'ok' ? 'ok' : `${result || (await key ? 'fullscreen did not finish' : 'the key did not reach the page')}: ${await host(tab)}`;
}

/** 'ok', or why not. */
async function deckDo(what) {
  const tab = what === 'pip' ? floating() ?? watched() : watched();
  if (tab === undefined) return 'no video';
  if (what === 'zoom') return await page(tab, { deck: 'zoom' }) || 'no answer';
  if (what === 'pip') {
    if (told.get(tab).pip) {
      const result = await page(tab, { deck: 'unfloat' });
      if (result === 'ok') return 'ok';
      if (!result) deckDrop(tab); // that page is gone: the next press opens one again
      return `${result || 'the page did not answer when closing'}: ${await host(tab)}`;
    }
    if (!await toFront(tab)) return 'not in front';
    if (!await page(tab, { deck: 'float' })) return `the page did not answer: ${await host(tab)}`;
    const answer = later('page', 2000), key = later('key', 1900);
    deckSay({ press: true, key: 'pip' });
    const result = await answer;
    return result === 'ok' ? 'ok' : `${result || (await key ? 'opening did not finish' : 'the key did not reach the page')}: ${await host(tab)}`;
  }
  // Back, whatever it is now; otherwise beside another window when that gives the video more room, and else fullscreen.
  if (what === 'best') what = isSnapped(tab) ? 'snap' : told.get(tab).full || told.get(tab).same || (await neighbours(tab)).full ? 'full' : 'snap';
  if (what === 'full') return await wholeScreen(tab);
  if (what !== 'snap') return 'unknown';
  if (!runs(video(tab)) && told.get(tab)?.same) return await wholeScreen(tab);
  if (runs(video(tab))) { toggle(tab); return 'ok'; }
  if ((await neighbours(tab)).full) { shake(tab); return 'no room'; }
  if (!await toFront(tab)) return 'not in front';
  if (told.get(tab)?.full) toggle(tab); else await start({ id: tab });
  for (let i = 0; i < 60; i++) { if (isSnapped(tab)) return 'ok'; await new Promise(r => setTimeout(r, 50)); }
  return 'no answer';
}

// This worker started again: every tab tells once more what it has.
(async () => { for (const t of await chrome.tabs.query({ url: ['http://*/*', 'https://*/*'] })) page(t.id, { deck: 'report' }); })();
