// Passes the videos in the open tabs on to the Stream Deck plugin on this PC, and its volume, mute and play/pause back
// to that one tab. Only connects while there is a video; nothing leaves this PC.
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
    if (command.show) { show(key, tab); return; }
    chrome.tabs.sendMessage(tab, command, { frameId: frame }).catch(() => drop(key));
  };
  s.onclose = () => {
    if (ws !== s) return;
    ws = null;
    clearInterval(ping);
    retry = setTimeout(connect, 3000); // Stream Deck or the plugin is restarting
  };
}

// Brings this one tab and its window to the front, and tells the plugin which window that is.
async function show(key, id) {
  try {
    const tab = await chrome.tabs.update(id, { active: true });
    await chrome.windows.update(tab.windowId, { focused: true });
    await new Promise(r => setTimeout(r, 150)); // the window's title follows the tab
    send({ key, shown: (await chrome.tabs.get(id)).title || '' });
  } catch { drop(key); }
}

function drop(key) {
  if (!streams.delete(key)) return;
  send({ key, stream: null });
  if (!streams.size) setTimeout(() => { if (!streams.size) ws?.close(); }, 5000);
}

chrome.runtime.onMessage.addListener((m, sender) => {
  if (!sender.tab || !('stream' in m)) return;
  const key = `${sender.tab.id}:${sender.frameId}`;
  if (!m.stream) { drop(key); return; }
  streams.set(key, m.stream);
  if (ws) send({ key, stream: m.stream }); else connect();
});

chrome.tabs.onRemoved.addListener(tab => { for (const key of [...streams.keys()]) if (key.startsWith(tab + ':')) drop(key); });

// This worker started again: every tab tells once more what it plays.
const askAll = async () => { for (const t of await chrome.tabs.query({})) chrome.tabs.sendMessage(t.id, { report: 1 }).catch(() => {}); };
askAll();

// Tabs that were open already when the extension was loaded or reloaded get the scripts without a reload of the page.
chrome.runtime.onInstalled.addListener(async () => {
  for (const entry of chrome.runtime.getManifest().content_scripts.filter(s => s.js[0] !== 'nowplaying.js'))
    for (const t of await chrome.tabs.query({ url: entry.matches }))
      chrome.scripting.executeScript({ target: { tabId: t.id, allFrames: true }, files: entry.js, world: entry.world || 'ISOLATED' }).catch(() => {});
});
