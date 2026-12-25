// Passes the videos in the open tabs on to the Stream Deck plugin on this PC, and its play/pause, jumps and skips back to
// that one tab. Only connects while there is a video; nothing leaves this PC.
const PLUGIN = 'ws://127.0.0.1:38619/';
const streams = new Map(); // "tab:frame" -> what plays there
let ws = null, ping = null, retry = null;

const send = m => { if (ws?.readyState === WebSocket.OPEN) ws.send(JSON.stringify(m)); };

function connect() {
  if (ws || !streams.size) return;
  clearTimeout(retry);
  const s = ws = new WebSocket(PLUGIN);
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
    retry = setTimeout(connect, 3000); // Stream Deck or the plugin is restarting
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
