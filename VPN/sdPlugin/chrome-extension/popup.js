// The menu. The plugin on this PC does the work and says how things are; this shows it.
const $ = id => document.getElementById(id);
let port = null, chromeSays = null, plugin = null, countries = [], recent = '', direct = [], host = '';
const flags = {}, wanted = new Set();
const ask = m => { try { port.postMessage(m); } catch { } };
const nameOf = code => countries.find(c => c.code === code)?.name || code;

function connect() {
  port = chrome.runtime.connect();
  port.onDisconnect.addListener(() => {
    void chrome.runtime.lastError;
    if (!chromeSays) { // this menu is new, but Chrome still runs the extension from before the update
      document.body.className = 'busy'; $('name').textContent = 'New version'; $('state').textContent = 'Open chrome://restart once to finish the update'; $('power').disabled = true; $('tools').hidden = true;
    }
    setTimeout(connect, 1000);
  });
  port.onMessage.addListener(m => {
    if (m.status) { chromeSays = m.status; if (!m.status.plugin) plugin = null; }
    if (m.countries) { ({ countries } = m); wanted.clear(); fill(); }
    if (m.show) {
      plugin = m.show;
      const now = (plugin.recent || []).join();
      if (now !== recent) { recent = now; const at = $('list').scrollTop; fill(); $('list').scrollTop = at; }
    }
    if (m.flag) { flags[m.flag] = m.png; for (const e of document.querySelectorAll(`[data-flag="${m.flag}"]`)) paint(e, m.flag); }
    show();
  });
}

// ---------- flags: only those you see ----------

const watcher = new IntersectionObserver(all => { for (const x of all) if (x.isIntersecting) { watcher.unobserve(x.target); need(x.target.dataset.flag); } }, { root: $('list'), rootMargin: '150px' });
function need(code) { if (!code || flags[code] || wanted.has(code)) return; wanted.add(code); ask({ cmd: 'flag', country: code }); }
function paint(e, code) { e.dataset.flag = code; e.style.backgroundImage = flags[code] ? `url(${flags[code]})` : ''; }

// ---------- the state ----------

function left() {
  const s = Math.max(0, Math.round((plugin.until - Date.now()) / 1000));
  return s >= 3600 ? '1 hour' : `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}

function show() {
  if (!chromeSays) return;
  const on = chromeSays.on, p = plugin, busy = p?.busy || '', paused = p?.paused && !on && !busy;
  const code = busy.length === 2 ? busy : on ? chromeSays.country : p?.paused || p?.last || chromeSays.country || '';
  let look = on ? 'on' : '', text = on ? 'Connected' + (p?.server ? ` · ${p.server}` : '') : 'Not connected', power = on ? 'Disconnect' : 'Connect';
  if (!chromeSays.plugin) [look, text] = [on ? 'on' : 'bad', 'Open the Stream Deck app to use the VPN'];
  else if (busy) [look, text] = ['busy', busy === 'off' ? 'Disconnecting' : 'Connecting'];
  else if (p?.error) [look, text] = ['bad', p.error];
  else if (chromeSays.blocked) [look, text] = ['bad', 'NordVPN is on and goes first. Disconnect in its own extension.'];
  else if (p && !p.login) [look, text, power] = [p.waiting ? 'busy' : '', p.waiting ? p.text : p.text || 'Log in to NordVPN with the button', 'Log in'];
  else if (paused) [look, text, power] = ['', `Paused, back on in ${left()}`, 'Connect now'];
  document.body.className = look;
  $('name').textContent = code ? nameOf(code) : 'Stream Deck VPN';
  $('state').textContent = text;
  need(code); if ($('flag').dataset.flag !== code || flags[code] && !$('flag').style.backgroundImage) paint($('flag'), code);
  $('power').title = power; $('power').ariaLabel = power;
  $('power').disabled = !!busy || !on && (!p || chromeSays.blocked);
  $('tools').hidden = !p || !on && !paused || !!busy && !on;
  $('pause').disabled = $('other').disabled = !!busy;
  $('pause').textContent = paused ? 'Change pause' : 'Pause';
  $('other').hidden = !on;
  if ($('tools').hidden) $('times').hidden = true;
  for (const r of document.querySelectorAll('.row')) { r.classList.toggle('is', on && r.dataset.code === chromeSays.country); r.disabled = !p || !!busy || !p.login || chromeSays.blocked; }
}
setInterval(() => { if (plugin?.paused) show(); }, 1000);

$('power').onclick = () => {
  if (chromeSays.on) ask({ cmd: 'off' });
  else if (!plugin.login) ask({ cmd: 'login' });
  else ask({ cmd: 'on', country: plugin.paused || plugin.last });
};
$('pause').onclick = () => { $('times').hidden = !$('times').hidden; };
$('times').onclick = e => { if (!e.target.dataset.m) return; $('times').hidden = true; ask({ cmd: 'pause', minutes: +e.target.dataset.m }); };
$('other').onclick = () => ask({ cmd: 'on', country: chromeSays.country, other: true });

// ---------- the countries ----------

function row(c) {
  const b = document.createElement('button'), f = document.createElement('div'), n = document.createElement('span'), i = document.createElement('i');
  b.className = 'row'; b.dataset.code = c.code; f.className = 'flag'; n.textContent = c.name; i.textContent = 'Connected';
  paint(f, c.code); if (!flags[c.code]) watcher.observe(f);
  b.append(f, n, i);
  b.onclick = () => { if (!(chromeSays.on && chromeSays.country === c.code)) ask({ cmd: 'on', country: c.code }); };
  return b;
}
const plain = s => s.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
function fill() {
  const q = plain($('search').value.trim()), head = t => { const h = document.createElement('h2'); h.textContent = t; return h; };
  const last = recent.split(',').map(code => countries.find(c => c.code === code)).filter(Boolean);
  const found = countries.filter(c => plain(c.name).includes(q) || c.code.toLowerCase() === q).sort((a, b) => plain(b.name).startsWith(q) - plain(a.name).startsWith(q));
  watcher.disconnect();
  $('list').replaceChildren(...q ? found.length ? found.map(row) : [head('No country found')] : [...last.length ? [head('Last used'), ...last.map(row)] : [], head('All countries'), ...countries.map(row)]);
  $('list').scrollTop = 0;
  show();
}
$('search').oninput = fill;
$('search').onkeydown = e => { if (e.key === 'Enter') document.querySelector('.row')?.click(); };

// ---------- sites without VPN ----------

const clean = x => x.trim().toLowerCase().replace(/^https?:\/\//, '').replace(/^(\*\.|www\.)/, '').replace(/[/:].*$/, '');
const valid = x => /^[a-z0-9-]+(\.[a-z0-9-]+)+$/.test(x);
const covers = d => host === d || host.endsWith('.' + d);
async function save(list) { direct = [...new Set(list)].sort(); await chrome.storage.local.set({ direct }); sites(); }
function sites() {
  $('site').hidden = !host;
  const through = !direct.some(covers);
  $('host').textContent = host; $('hostState').textContent = through ? 'Uses the VPN' : 'Uses your normal connection'; $('use').ariaChecked = through;
  $('outs').replaceChildren(...direct.map(d => {
    const e = document.createElement('div'), n = document.createElement('span'), x = document.createElement('button');
    e.className = 'out'; n.textContent = d; x.textContent = '✕'; x.title = x.ariaLabel = `Remove ${d}`; x.onclick = () => save(direct.filter(y => y !== d));
    e.append(n, x); return e;
  }));
}
$('use').onclick = () => save(direct.some(covers) ? direct.filter(d => !covers(d)) : [...direct, host]);
$('add').onsubmit = e => { e.preventDefault(); const x = clean($('new').value); if (!valid(x)) return $('new').select(); $('new').value = ''; save([...direct, x]); };
const tab = list => { $('list').hidden = $('find').hidden = !list; $('sites').hidden = list; $('tabList').classList.toggle('is', list); $('tabSites').classList.toggle('is', !list); };
$('tabList').onclick = () => tab(true); $('tabSites').onclick = () => tab(false);

chrome.storage.onChanged.addListener((c, area) => { if (area === 'local' && c.direct) { direct = c.direct.newValue || []; sites(); } }); // the VPN Site key
chrome.storage.local.get('direct').then(s => { direct = s.direct || []; sites(); });
chrome.tabs.query({ active: true, currentWindow: true }).then(([t]) => { if (/^https?:/.test(t?.url || '')) { const h = clean(t.url); if (valid(h)) { host = h; sites(); } } });
connect();
