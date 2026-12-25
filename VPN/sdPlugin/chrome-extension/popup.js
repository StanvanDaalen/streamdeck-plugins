const $ = id => document.getElementById(id);

async function show() {
  const s = await chrome.runtime.sendMessage({}).catch(() => null);
  if (!s) return;
  $('state').textContent = !s.plugin ? 'Stream Deck is not connected.' : s.blocked ? 'The NordVPN extension is connected and goes first. Disconnect in it to use this one.'
    : s.on ? `VPN on: ${s.country}` : 'VPN off. Turn it on with your Stream Deck.';
  $('state').className = s.on ? 'on' : s.blocked || !s.plugin ? 'warn' : '';
  $('off').disabled = !s.on;
}

chrome.storage.local.get('direct').then(s => { $('direct').value = (s.direct || []).join('\n'); });
$('save').onclick = async () => {
  const direct = [...new Set($('direct').value.split(/[\s,]+/).map(x => x.trim().toLowerCase().replace(/^https?:\/\//, '').replace(/^(\*\.|www\.)/, '').replace(/[/:].*$/, ''))
    .filter(x => /^[a-z0-9-]+(\.[a-z0-9-]+)+$/.test(x)))];
  await chrome.storage.local.set({ direct });
  $('direct').value = direct.join('\n');
  $('saved').textContent = 'Saved';
  setTimeout(() => $('saved').textContent = '', 2000);
};
$('off').onclick = async () => { await chrome.runtime.sendMessage({ off: 1 }); show(); };
show(); setInterval(show, 2000);
