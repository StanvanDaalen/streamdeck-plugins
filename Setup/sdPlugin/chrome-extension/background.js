// Tells the Setup plugin on this PC which tabs each Chrome window has, and opens saved ones again. It never closes a tab
// of yours. Nothing leaves this PC.
const PLUGIN = 'ws://127.0.0.1:38621/';
let ws = null, ping = null;

const plain = url => (url || '').replace(/#.*$/, '').replace(/\/$/, '');
const isBlank = t => /^(chrome:\/\/(newtab|new-tab-page)\/?|about:blank)?$/.test(t.pendingUrl || t.url || '');

async function connect() {
  if (ws) return;
  const s = ws = new WebSocket(PLUGIN);
  s.onopen = async () => {
    // An id of this profile, so the plugin knows which one it talks to.
    let { id } = await chrome.storage.local.get('id');
    if (!id) await chrome.storage.local.set({ id: id = crypto.randomUUID() });
    s.send(JSON.stringify({ hello: id, version: chrome.runtime.getManifest().version }));
    clearInterval(ping);
    ping = setInterval(() => s.readyState === WebSocket.OPEN && s.send('{"ping":1}'), 20000); // keeps this worker awake
  };
  s.onmessage = async e => {
    const m = JSON.parse(e.data);
    let answer;
    try { answer = { result: await commands[m.cmd](m) }; } catch (x) { answer = { error: String(x?.message || x) }; }
    if (s.readyState === WebSocket.OPEN) s.send(JSON.stringify({ n: m.n, ...answer }));
  };
  s.onclose = () => { if (ws === s) { ws = null; clearInterval(ping); setTimeout(connect, 5000); } };
}

const commands = {
  async list() {
    const groups = new Map((await chrome.tabGroups.query({})).map(g => [g.id, g]));
    return (await chrome.windows.getAll({ populate: true, windowTypes: ['normal'] })).filter(w => !w.incognito).map(w => ({
      id: w.id, left: w.left, top: w.top, width: w.width, height: w.height, state: w.state,
      tabs: w.tabs.map(t => ({
        url: t.pendingUrl || t.url || '', title: t.title || '', pinned: t.pinned, active: t.active, muted: !!t.mutedInfo?.muted,
        group: t.groupId ?? -1, groupTitle: groups.get(t.groupId)?.title || '', groupColor: groups.get(t.groupId)?.color || '',
        ...(/^https:.{1,300}$/.test(t.favIconUrl || '') && { icon: t.favIconUrl }),
      })),
    }));
  },

  // A new window with these tabs.
  async open({ tabs }) {
    const w = await chrome.windows.create({ focused: false });
    await fill(w.id, tabs);
    return w.id;
  },

  // The saved tabs that are not in this window (any more) are added to it.
  async fill({ window, tabs }) { await fill(window, tabs); return window; },

  // The plugin was updated, and this extension with it: start again with the new files.
  async reload() { setTimeout(() => chrome.runtime.reload(), 200); return true; },
};

const isExtensions = t => /^chrome:\/\/extensions\b/.test(t.pendingUrl || t.url || '');

// The setup's tabs go first, in their order; pinned tabs stay before the others, as Chrome wants. The page with
// extensions goes last.
async function arrange(windowId, ids) {
  const all = await chrome.tabs.query({ windowId }), mine = ids.map(id => all.find(t => t.id === id)).filter(t => t && !isExtensions(t));
  const pinned = all.filter(t => t.pinned).length;
  const wanted = [...mine.filter(t => t.pinned).map((t, i) => [t, i]), ...mine.filter(t => !t.pinned).map((t, i) => [t, pinned + i])];
  if (wanted.some(([t, i]) => t.index !== i))
    for (const [t, index] of wanted) await chrome.tabs.move(t.id, { index }).catch(e => console.warn('not moved:', e));
  const last = all.filter(t => isExtensions(t) && !t.pinned);
  if (last.some((t, i) => t.index !== all.length - last.length + i))
    for (const t of last) await chrome.tabs.move(t.id, { index: -1 }).catch(() => {});
}

async function fill(windowId, saved) {
  const open = await chrome.tabs.query({ windowId });
  const blanks = open.filter(isBlank), left = open.filter(t => !isBlank(t));
  const got = [], added = [];
  for (const s of saved) {
    const i = left.findIndex(t => plain(t.pendingUrl || t.url) === plain(s.url));
    if (i >= 0) { got.push([s, left.splice(i, 1)[0]]); continue; }
    if (s.from) {
      // It is open in another window that has only tabs of this setup: that one comes here.
      const t = (await chrome.tabs.query({ windowId: s.from }).catch(() => [])).find(t => plain(t.pendingUrl || t.url) === plain(s.url));
      const moved = t && await chrome.tabs.move(t.id, { windowId, index: -1 }).catch(() => null);
      if (moved) { got.push([s, moved]); continue; }
    }
    if (isBlank(s) && blanks.length) { got.push([s, blanks.shift()]); continue; }
    try {
      const t = await chrome.tabs.create({ windowId, url: isBlank(s) ? undefined : s.url, active: false, pinned: s.pinned });
      if (s.muted) await chrome.tabs.update(t.id, { muted: true });
      got.push([s, t]);
      added.push(t.id);
    } catch (e) { console.warn('not opened:', s.url, e); } // a page Chrome does not let an extension open
  }
  await arrange(windowId, got.map(([, t]) => t.id));
  // Groups: new tabs join the group their neighbours are in, else a new group is made.
  for (const g of new Set(saved.filter(s => s.group >= 0).map(s => s.group))) {
    const mine = got.filter(([s]) => s.group === g);
    // A tab that was moved on its own has left its group.
    const before = new Map(mine.map(([, t]) => [t.id, t.groupId ?? -1]));
    for (const m of mine) m[1] = await chrome.tabs.get(m[1].id);
    const fresh = mine.filter(([, t]) => t.groupId < 0 && (added.includes(t.id) || before.get(t.id) >= 0)).map(([, t]) => t.id);
    if (!fresh.length) continue;
    const there = mine.map(([, t]) => t.groupId ?? -1).find(x => x >= 0);
    try {
      const id = await chrome.tabs.group(there >= 0 ? { groupId: there, tabIds: fresh } : { tabIds: fresh, createProperties: { windowId } });
      const { groupTitle, groupColor } = mine[0][0];
      if (!(there >= 0)) await chrome.tabGroups.update(id, { title: groupTitle || '', ...(groupColor && { color: groupColor }) });
    } catch (e) { console.warn('group:', e); }
  }
  const front = got.find(([s]) => s.active);
  if (front) await chrome.tabs.update(front[1].id, { active: true });
  // The empty tab a new window starts with.
  if (added.length && blanks.length) await chrome.tabs.remove(blanks.map(t => t.id)).catch(() => {});
}

chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
chrome.alarms.create('connect', { periodInMinutes: 0.5 }); // Stream Deck was started later
chrome.alarms.onAlarm.addListener(connect);
connect();
