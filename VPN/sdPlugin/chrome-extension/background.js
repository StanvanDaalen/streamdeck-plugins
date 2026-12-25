// Puts Chrome behind the NordVPN server the Stream Deck plugin chose (an HTTPS proxy on port 89), and takes it away again.
// The login stays in this browser; the plugin never sees it. Pages are not read: the access to all sites is only there
// because Chrome asks an extension for a proxy's login per request.
const PLUGIN = 'ws://127.0.0.1:38622/';
const SERVER = /^[a-z0-9-]+\.proxy\.nordvpn\.com$/, PORT = 89;
const CHECK = 'https://api.nordvpn.com/v1/helpers/ips/insights';

const get = async () => ({ user: '', pass: '', direct: [], vpn: null, ...await chrome.storage.local.get(['user', 'pass', 'direct', 'vpn']) });

// ---------- the proxy ----------

function pac(host, direct) {
  return `function FindProxyForURL(url, host) {
  host = host.toLowerCase();
  if (isPlainHostName(host) || shExpMatch(host, "127.*") || shExpMatch(host, "10.*") || shExpMatch(host, "192.168.*") || shExpMatch(host, "*.local") || host === "[::1]") return "DIRECT";
  if (/^172\\.(1[6-9]|2\\d|3[01])\\./.test(host)) return "DIRECT";
  var direct = ${JSON.stringify(direct)};
  for (var i = 0; i < direct.length; i++) if (host === direct[i] || dnsDomainIs(host, "." + direct[i])) return "DIRECT";
  return "HTTPS ${host}:${PORT}";
}`;
}

async function apply(vpn) {
  if (vpn) await chrome.proxy.settings.set({ scope: 'regular', value: { mode: 'pac_script', pacScript: { data: pac(vpn.host, (await get()).direct), mandatory: true } } });
  else await chrome.proxy.settings.clear({ scope: 'regular' });
  await chrome.storage.local.set({ vpn });
  await chrome.action.setBadgeBackgroundColor({ color: '#2FA866' });
  await chrome.action.setBadgeText({ text: vpn?.country || '' });
}

async function status() {
  const { user, pass, vpn } = await get();
  const { levelOfControl: control } = await chrome.proxy.settings.get({});
  return { on: !!vpn && control === 'controlled_by_this_extension', country: vpn?.country || '', login: !!(user && pass), blocked: control === 'controlled_by_other_extensions' || control === 'not_controllable' };
}

let refused = false;

async function connect({ host, country }) {
  if (!SERVER.test(host) || !/^[A-Z]{2}$/.test(country)) throw new Error('Unknown server');
  const s = await status(), before = s.on ? (await get()).vpn : null;
  if (!s.login) throw new Error('Log in first');
  if (s.blocked) throw new Error('Other VPN is on');
  refused = false;
  await apply({ host, country });
  try {
    const r = await fetch(CHECK, { cache: 'no-store', signal: AbortSignal.timeout(12000) });
    if (!r.ok) throw new Error('HTTP ' + r.status);
    if (!(await r.json()).protected) throw new Error('not protected');
  } catch (e) {
    await apply(before); // never leaves Chrome behind a server that does not answer
    console.warn('connect', host, e);
    throw new Error(refused ? 'Login refused' : 'No connection');
  }
}

// One try per request: with a wrong login Chrome would keep asking.
const asked = new Set();
chrome.webRequest.onAuthRequired.addListener((d, answer) => {
  if (!d.isProxy || !SERVER.test(d.challenger.host) || d.challenger.port !== PORT) { answer({}); return; }
  if (asked.has(d.requestId)) { refused = true; answer({ cancel: true }); return; }
  asked.add(d.requestId);
  get().then(({ user, pass }) => answer(user && pass ? { authCredentials: { username: user, password: pass } } : { cancel: true }));
}, { urls: ['<all_urls>'] }, ['asyncBlocking']);
const done = d => asked.delete(d.requestId);
chrome.webRequest.onCompleted.addListener(done, { urls: ['<all_urls>'] });
chrome.webRequest.onErrorOccurred.addListener(done, { urls: ['<all_urls>'] });

// ---------- the plugin ----------

let ws = null, ping = null;
const send = m => { if (ws?.readyState === WebSocket.OPEN) ws.send(JSON.stringify(m)); };
const tell = async () => send({ status: await status() });

// One after the other: a quick second press never crosses the first.
let line = Promise.resolve();
const inLine = work => (line = line.catch(() => {}).then(work));

function link() {
  if (ws) return;
  const s = ws = new WebSocket(PLUGIN);
  s.onopen = () => {
    tell();
    clearInterval(ping);
    ping = setInterval(() => send({ ping: 1 }), 20000); // also keeps this worker awake
  };
  s.onmessage = e => {
    const m = JSON.parse(e.data);
    inLine(async () => {
      let answer = { ok: true };
      try {
        if (m.cmd === 'connect') await connect(m); else if (m.cmd === 'off') await apply(null); else throw new Error('Unknown command');
      } catch (x) { answer = { ok: false, error: String(x?.message || x) }; }
      await tell();
      send({ n: m.n, ...answer });
    });
  };
  s.onclose = () => { if (ws === s) { ws = null; clearInterval(ping); setTimeout(link, 5000); } };
}

chrome.alarms.create('link', { periodInMinutes: 0.5 }); // wakes this worker when Chrome put it to sleep
chrome.alarms.onAlarm.addListener(link);
chrome.runtime.onStartup.addListener(link);
chrome.runtime.onInstalled.addListener(link);
chrome.proxy.settings.onChange.addListener(tell);
chrome.storage.onChanged.addListener(async (c, area) => {
  if (area !== 'local') return;
  if (c.direct && (await status()).on) await apply((await get()).vpn);
  if (c.user || c.pass) tell();
});
chrome.runtime.onMessage.addListener((m, sender, answer) => {
  if (sender.id !== chrome.runtime.id) return;
  if (m.off) inLine(() => apply(null)).then(async () => { await tell(); answer(true); });
  else status().then(s => answer({ ...s, plugin: ws?.readyState === WebSocket.OPEN }));
  return true;
});
link();
