const $ = id => document.getElementById(id);

async function show() {
  const s = await chrome.runtime.sendMessage({}).catch(() => null);
  if (!s) return;
  const text = s.blocked ? 'Another extension controls the connection. Turn off the NordVPN extension.'
    : s.on ? `VPN on: ${s.country}` : !s.login ? 'Fill in your NordVPN login below.' : 'VPN off';
  $('state').textContent = text + (s.plugin ? '' : ' Stream Deck is not connected.');
  $('state').className = s.on ? 'on' : s.blocked || !s.login || !s.plugin ? 'warn' : '';
  $('off').disabled = !s.on;
}

chrome.storage.local.get(['user', 'pass', 'direct']).then(s => {
  $('user').value = s.user || ''; $('pass').value = s.pass || ''; $('direct').value = (s.direct || []).join('\n');
});
$('save').onclick = async () => {
  const direct = [...new Set($('direct').value.split(/[\s,]+/).map(x => x.trim().toLowerCase().replace(/^https?:\/\//, '').replace(/^(\*\.|www\.)/, '').replace(/[/:].*$/, ''))
    .filter(x => /^[a-z0-9-]+(\.[a-z0-9-]+)+$/.test(x)))];
  await chrome.storage.local.set({ user: $('user').value.trim(), pass: $('pass').value.trim(), direct });
  $('direct').value = direct.join('\n');
  $('saved').textContent = 'Saved'; setTimeout(() => $('saved').textContent = '', 2000);
  show();
};
$('off').onclick = async () => { await chrome.runtime.sendMessage({ off: 1 }); show(); };
show(); setInterval(show, 2000);
