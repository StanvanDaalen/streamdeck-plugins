// Sends Chrome through the VPN Control plugin on this PC, which goes on to the NordVPN server. The plugin does the login,
// so this works next to the NordVPN extension. Nothing of the pages you open is read.
const PLUGIN = '127.0.0.1:38622/', RELAY = '127.0.0.1:38623';
const PATIENCE = 15000; // a restart of the Stream Deck software takes about this long

const get = async () => ({ direct: [], vpn: null, ...await chrome.storage.local.get(['direct', 'vpn']) });

// ---------- the connection ----------

function pac(direct) {
  return `function FindProxyForURL(url, host) {
  host = host.toLowerCase();
  if (isPlainHostName(host) || shExpMatch(host, "127.*") || shExpMatch(host, "10.*") || shExpMatch(host, "192.168.*") || shExpMatch(host, "*.local") || host === "[::1]") return "DIRECT";
  if (/^172\\.(1[6-9]|2\\d|3[01])\\.\\d+\\.\\d+$/.test(host)) return "DIRECT";
  var direct = ${JSON.stringify(direct)};
  for (var i = 0; i < direct.length; i++) if (host === direct[i] || dnsDomainIs(host, "." + direct[i])) return "DIRECT";
  return "PROXY ${RELAY}";
}`;
}

async function apply(vpn) {
  if (vpn) await chrome.proxy.settings.set({ scope: 'regular', value: { mode: 'pac_script', pacScript: { data: pac((await get()).direct), mandatory: true } } });
  else await chrome.proxy.settings.clear({ scope: 'regular' });
  await chrome.storage.local.set({ vpn });
  await badge();
}

async function status() {
  const { vpn, direct } = await get();
  const { levelOfControl: control } = await chrome.proxy.settings.get({});
  return {
    on: !!vpn && control === 'controlled_by_this_extension', country: vpn?.country || '',
    blocked: control === 'controlled_by_other_extensions' || control === 'not_controllable', version: chrome.runtime.getManifest().version,
    direct: direct.slice(0, 500), // for the VPN Site key
  };
}

// The country on the icon, always from the real state: Chrome keeps the connection when it closes, but not this text.
// One after the other, so that an older state never comes last.
let drawing = Promise.resolve();
const badge = () => (drawing = drawing.then(async () => {
  const s = await status();
  await chrome.action.setBadgeBackgroundColor({ color: '#2FA866' });
  await chrome.action.setBadgeText({ text: s.on ? s.country : '' });
}).catch(() => {}));

// One site with or without VPN, as the switch in the menu does it.
async function site(host, through) {
  if (!/^[a-z0-9-]+(\.[a-z0-9-]+)+$/.test(host)) throw new Error('Unknown site');
  const { direct } = await get(), covers = d => host === d || host.endsWith('.' + d);
  await chrome.storage.local.set({ direct: through ? direct.filter(d => !covers(d)) : [...new Set([...direct, host])].sort() });
}

async function command(m) {
  if (m.cmd === 'off') return apply(null);
  if (m.cmd === 'direct') return site(m.host, m.through);
  if (m.cmd === 'reload') { setTimeout(() => chrome.runtime.reload(), 200); return; }
  if (m.cmd !== 'on' || !/^[A-Z]{2}$/.test(m.country)) throw new Error('Unknown command');
  if ((await status()).blocked) throw new Error('NordVPN is on');
  await apply({ country: m.country });
}

// ---------- the plugin ----------

let ws = null, ping = null, retry = null, looking = false, lost = Date.now();
const send = m => { if (ws?.readyState === WebSocket.OPEN) ws.send(JSON.stringify(m)); };
const tell = async () => { badge(); const s = await status(); send({ status: s }); toMenus({ status: { ...s, plugin: ws?.readyState === WebSocket.OPEN } }); };

// The menu: what it asks goes to the plugin, and what the plugin shows comes back.
const menus = new Set();
const toMenus = m => { for (const p of menus) try { p.postMessage(m); } catch { menus.delete(p); } };

// One after the other: a quick second press never crosses the first.
let line = Promise.resolve();
const inLine = work => (line = line.catch(() => {}).then(work));

async function link() {
  // Stream Deck is closed: back to the normal connection, or no page would open any more. The plugin turns it on again.
  if (lost && Date.now() - lost > PATIENCE) inLine(async () => { if (lost && (await get()).vpn) await apply(null); });
  if (ws || looking) return;
  clearTimeout(retry);
  // Chrome lists every WebSocket that finds nobody as an error of this extension, and no code can catch that. A plain
  // request that fails is not listed, so that one looks first whether the plugin runs (it answers 403).
  looking = true;
  const there = await fetch('http://' + PLUGIN, { cache: 'no-store', signal: AbortSignal.timeout(5000) }).then(() => true, () => false);
  looking = false;
  if (!there) { retry = setTimeout(link, 4000); return; }
  const s = ws = new WebSocket('ws://' + PLUGIN);
  s.onopen = () => {
    lost = 0;
    tell();
    if (menus.size) send({ ask: { cmd: 'open' } });
    clearInterval(ping);
    ping = setInterval(() => send({ ping: 1 }), 20000); // also keeps this worker awake
  };
  s.onmessage = e => {
    const m = JSON.parse(e.data);
    if (!m.cmd) return toMenus(m);
    inLine(async () => {
      let answer = { ok: true };
      try { await command(m); } catch (x) { answer = { ok: false, error: String(x?.message || x) }; }
      await tell();
      send({ n: m.n, ...answer });
    });
  };
  s.onclose = () => { if (ws === s) { ws = null; lost ||= Date.now(); clearInterval(ping); retry = setTimeout(link, 4000); tell(); } };
}

chrome.alarms.create('link', { periodInMinutes: 0.5 }); // wakes this worker when Chrome put it to sleep
chrome.alarms.onAlarm.addListener(link);
chrome.runtime.onStartup.addListener(() => { badge(); link(); });
chrome.runtime.onInstalled.addListener(async () => {
  await chrome.storage.local.remove(['user', 'pass']); // version 1 kept the login here
  badge();
  link();
});
chrome.proxy.settings.onChange.addListener(tell);
chrome.storage.onChanged.addListener(async (c, area) => {
  if (area !== 'local' || !c.direct) return;
  if ((await status()).on) inLine(async () => apply((await get()).vpn));
  tell();
});
chrome.runtime.onConnect.addListener(p => {
  if (p.sender?.id !== chrome.runtime.id) return;
  menus.add(p);
  p.onDisconnect.addListener(() => { menus.delete(p); if (!menus.size) send({ ask: { cmd: 'close' } }); });
  p.onMessage.addListener(m => {
    // Off also works without the plugin.
    if (m.cmd === 'off' && ws?.readyState !== WebSocket.OPEN) inLine(() => apply(null)).then(tell);
    else send({ ask: m });
  });
  tell();
  if (ws?.readyState === WebSocket.OPEN) send({ ask: { cmd: 'open' } }); else link();
});
badge();
link();
