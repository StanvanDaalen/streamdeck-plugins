// Passes the videos in the open tabs on to the Stream Deck plugin on this PC, and its play/pause, jumps and skips back to
// that one tab. Only connects while there is a video; nothing leaves this PC.
const PLUGIN = '127.0.0.1:38619/';
const streams = new Map(); // "tab:frame" -> what plays there
let ws = null, ping = null, retry = null, looking = false;

const send = m => { if (ws?.readyState === WebSocket.OPEN) ws.send(JSON.stringify(m)); };

// Chrome lists every WebSocket that finds nobody as an error of this extension, and no code can catch that. A plain
// request that fails is not listed, so that one looks first whether the plugin runs (it answers 403).
async function connect() {
  if (ws || looking || !streams.size) return;
  clearTimeout(retry);
  looking = true;
  const there = await fetch('http://' + PLUGIN, { cache: 'no-store', signal: AbortSignal.timeout(5000) }).then(() => true, () => false);
  looking = false;
  if (!there) { retry = setTimeout(connect, 3000); return; } // Stream Deck or the plugin is not running, or restarting
  if (!streams.size) return;
  const s = ws = new WebSocket('ws://' + PLUGIN);
  s.onopen = () => {
    for (const [key, stream] of streams) send({ key, stream });
    clearInterval(ping);
    ping = setInterval(() => send({ ping: 1 }), 20000); // also keeps this service worker awake
  };
  s.onmessage = e => {
    const { key, ...command } = JSON.parse(e.data);
    const [tab, frame] = key.split(':').map(Number);
    chrome.tabs.sendMessage(tab, command, { frameId: frame }).catch(() => drop(key));
  };
  s.onclose = () => {
    if (ws !== s) return;
    ws = null;
    clearInterval(ping);
    retry = setTimeout(connect, 3000);
  };
}

function drop(key) {
  if (!streams.delete(key)) return;
  send({ key, stream: null });
  if (!streams.size) setTimeout(() => { if (!streams.size) ws?.close(); }, 5000);
}
const dropTab = tab => { for (const key of [...streams.keys()]) if (key.startsWith(tab + ':')) drop(key); };

chrome.runtime.onMessage.addListener((m, sender) => {
  if (!sender.tab || !('stream' in m)) return;
  const key = `${sender.tab.id}:${sender.frameId}`;
  if (!m.stream) { drop(key); return; }
  m.stream.page ||= sender.tab.title || ''; // a player in a frame: the tab has the title to find it by
  m.stream.url = sender.tab.url || ''; // for Continue Watching
  streams.set(key, m.stream);
  if (ws) send({ key, stream: m.stream }); else connect();
});

chrome.tabs.onRemoved.addListener(dropTab);
chrome.tabs.onUpdated.addListener((tab, change) => { if (change.discarded) dropTab(tab); });

// This worker started again: every tab tells once more what it plays.
(async () => { for (const t of await chrome.tabs.query({})) chrome.tabs.sendMessage(t.id, { report: 1 }).catch(() => {}); })();

// Tabs that were open already when the extension was loaded or reloaded get the new scripts without a reload of the page.
chrome.runtime.onInstalled.addListener(async () => {
  for (const entry of chrome.runtime.getManifest().content_scripts.filter(s => s.js[0] !== 'nowplaying.js'))
    for (const t of await chrome.tabs.query({ url: entry.matches }))
      chrome.scripting.executeScript({ target: { tabId: t.id, allFrames: !!entry.all_frames }, files: entry.js }).catch(() => {});
});

importScripts('renew.js');
renewWhen(() => ![...streams.values()].some(s => s.playing));
