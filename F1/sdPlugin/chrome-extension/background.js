// Bridge between the Stream Deck plugin (websocket on 127.0.0.1) and the video players in the tabs.
const PORT = 9336;
let ws = null;

function connect() {
  if (ws && ws.readyState <= 1) return;
  try { ws = new WebSocket(`ws://127.0.0.1:${PORT}/`); } catch { ws = null; return; }
  ws.onmessage = e => { try { handle(JSON.parse(e.data)); } catch (err) { console.warn(err); } };
  ws.onclose = () => { ws = null; setTimeout(connect, 3000); };
  ws.onerror = () => {};
}

function send(msg) {
  if (ws && ws.readyState === 1) ws.send(JSON.stringify(msg));
}

async function handle(cmd) {
  switch (cmd.cmd) {
    case 'open': {
      const url = new URL(cmd.value);
      const tabs = await chrome.tabs.query({});
      // Only a tab already on that page (not just the same site, such as a news article) is reused.
      const same = tabs.find(t => {
        try { const u = new URL(t.url); return u.host === url.host && u.pathname.startsWith(url.pathname); } catch { return false; }
      });
      if (same) {
        await chrome.tabs.update(same.id, { active: true });
        await chrome.windows.update(same.windowId, { focused: true });
      } else {
        await chrome.tabs.create({ url: cmd.value, active: true });
      }
      break;
    }
    case 'closeTab':
      await chrome.tabs.remove(cmd.tab).catch(() => {});
      break;
    case 'fullscreen': {
      const tab = await chrome.tabs.get(cmd.tab).catch(() => null);
      if (!tab) break;
      await chrome.windows.update(tab.windowId, { state: cmd.value ? 'fullscreen' : 'maximized' });
      if (cmd.value) await chrome.tabs.update(tab.id, { active: true });
      chrome.tabs.sendMessage(cmd.tab, cmd, { frameId: cmd.frame }).catch(() => {});
      break;
    }
    default:
      chrome.tabs.sendMessage(cmd.tab, cmd, { frameId: cmd.frame }).catch(() => {});
  }
}

// Video reports from the pages go straight to the plugin, with the tab and frame they came from.
chrome.runtime.onMessage.addListener((msg, sender) => {
  if (!sender.tab) return;
  connect();
  send({ ...msg, tab: sender.tab.id, frame: sender.frameId ?? 0 });
});

chrome.tabs.onRemoved.addListener(tabId => send({ type: 'tabClosed', tab: tabId }));

// The service worker sleeps when idle; the alarm wakes it to reconnect.
chrome.alarms.create('connect', { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener(() => { connect(); send({ type: 'ping' }); });
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
connect();
