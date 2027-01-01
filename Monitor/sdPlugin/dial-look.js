// A copy of VolumeLauncher/sdPlugin/dial-look.js; keep the two in step.
// The look of a dial, the same rows in the settings of every dial: Classic (the look of the plugin itself) or Bold, and for
// Bold its color and rim. Shared by all plugins with dials: this is the source, the others have a copy (keep them in step).
// It writes "dialLook", "dialColor" and "rim" itself, next to whatever the panel does with the other settings; BoldDial.cs reads them.
(() => {
  // What only says something in the Classic look. Hidden with Bold, which has one style and always fills its place.
  const CLASSIC = ['#size', '#sizeScope', '#sizeRow', '#sizeScopeRow', '#editLook', '#ring', '#ringRow', '#glowRow', '#themeRow', '#displayRow', '#nowStyle',
    '#accentPlay', '#accentTimeline', '#accentLogo', '[data-key=size]', '[data-key=ring]', '[data-key=info]', '[data-group=size]', '[data-group=ring]',
    '[data-group=gameStyle]', '[data-group=mediaStyle]', '[data-group=idleStyle]', '[data-group=systemStyle]', '.dial #look', '#secLook.dial #look', ...(/screen\.html$/.test(location.pathname) ? ['#look', '#colorRow'] : [])];
  // These are in the Look window, which has the Classic look; Bold listens to them too, so they come into the panel itself.
  const ALSO = ['[data-group=titleMode]', '#customTitle', '.dial #showAdapter'];
  const ROWS = [
    ['dialLook', 'Look', [['', 'Classic'], ['bold', 'Bold']], '<div><span>Classic</span><span>The look this dial always had</span></div><div><span>Bold</span><span>Large icon and text on a filled tile, the same on every dial</span></div>'],
    ['dialColor', 'Colors', [['', 'Full'], ['less', 'Less'], ['none', 'None']], '<div><span>Full</span><span>The whole tile in color</span></div><div><span>Less</span><span>A grey tile, with color only where it tells something</span></div><div><span>None</span><span>Grey and white</span></div>'],
    ['rim', 'Rim', [['on', 'On'], ['off', 'Off']]],
  ];
  const extra = document.currentScript.dataset.server !== undefined
    ? [['serverLogo', 'Server', [['', 'Logo and background'], ['logo', 'Logo']], null]] : document.currentScript.dataset.liked !== undefined ? [
      ['likedMark', 'Liked mark', [['ring', 'Green edge on the cover'], ['badge', 'Check on the cover'], ['dot', 'Dot on the cover'], ['check', 'Check before the artist'], ['artist', 'Artist in green'], ['logo', 'White logo turns green'], ['off', 'None']], '<div><span>Liked mark</span><span>How a song in your Liked Songs shows. Needs the Spotify login</span></div><div><span>White logo turns green</span><span>Only with the white Spotify logo below; without it, the check</span></div>'],
      ['boldLogo', 'Spotify logo', [['', 'White'], ['green', 'Green'], ['off', 'Off']]],
      ['boldPlay', 'Play button', [['', 'White'], ['green', 'Green']]]] : [];
  let ws = null, uuid = '', mine = {}, waiting = null, resets = '';

  const css = document.createElement('style');
  css.textContent = '.boldRows .seg { flex: 1; min-width: 0; display: flex; border: 1px solid #4a4a4a; border-radius: 4px; overflow: hidden; }'
    + '.boldRows .seg button { flex: 1; min-width: 0; margin: 0; border: 0; border-radius: 0; background: #3d3d3d; color: #b8b8b8; padding: 4px 6px; white-space: nowrap; }'
    + '.boldRows .seg button + button { margin: 0; border-left: 1px solid #4a4a4a; } .boldRows .seg button.on { background: #e6e6e6; color: #1e1e1e; font-weight: 600; }'
    + 'html body .row.alsoBold:not(.hide) { display: flex !important; } .onlyClassic, .boldRows .gone { display: none !important; }';
  document.head.append(css);

  const box = document.createElement('div');
  box.className = 'boldRows';
  box.innerHTML = [...ROWS, ...extra].map(([key, label, options, tip]) => `<div class="row" data-look="${key}"><span class="lbl">${label}${tip ? `<span class="info" tabindex="0">i<span class="tip">${tip}</span></span>` : ''}</span>`
    + (options.length > 4 ? `<select data-choose>${options.map(([v, text]) => `<option value="${v}">${text}</option>`).join('')}</select></div>` : `<div class="seg">${options.map(([v, text]) => `<button type="button" data-to="${v}">${text}</button>`).join('')}</div></div>`)).join('');
  box.addEventListener('click', e => {
    const b = e.target.closest('button[data-to]');
    if (!b) return;
    e.stopPropagation();
    write({ [b.closest('.row').dataset.look]: b.dataset.to });
  });

  box.addEventListener('change', e => { if (e.target.matches('select[data-choose]')) { e.stopPropagation(); write({ [e.target.closest('.row').dataset.look]: e.target.value }); } });

  // The panel says "Look" in one of these ways; else the rows get a part of their own, above the rest.
  const seen = e => e.getClientRects().length > 0;
  function place() {
    if (!ws) return;
    const known = document.getElementById('secLook');
    const head = known && seen(known) ? known.matches('h2, h4') ? known : known.querySelector('summary, h4, h2')
      : [...document.querySelectorAll('details > summary, h2, h4, h5')].find(h => seen(h) && /^Look(i|$|\s)/.test(h.textContent.trim()));
    if (head) { if (head.nextElementSibling !== box) head.after(box); }
    else if (!box.isConnected) document.body.prepend(box);
    show();
  }
  function show() {
    const bold = mine.dialLook === 'bold';
    for (const row of box.children) {
      const key = row.dataset.look, value = key === 'serverLogo' ? mine[key] === 'logo' || mine[key] === 'off' ? 'logo' : '' : key === 'rim' ? (mine.rim || mine.ring) === 'off' ? 'off' : 'on' : mine[key] || (key === 'likedMark' ? 'ring' : '');
      const gone = key !== 'dialLook' && !bold;
      if (row.classList.contains('gone') !== gone) row.classList.toggle('gone', gone);
      const pick = row.querySelector('select[data-choose]'); if (pick && pick.value !== value) pick.value = value;
      for (const b of row.querySelectorAll('button')) { const on = b.dataset.to === value; if (b.classList.contains('on') !== on) b.classList.toggle('on', on); }
    }
    for (const e of document.querySelectorAll(CLASSIC.join())) {
      if (box.contains(e)) continue;
      const row = e.closest('.row, .lookrow') || e;
      if (row.classList.contains('onlyClassic') !== bold) row.classList.toggle('onlyClassic', bold);
    }
    for (const e of document.querySelectorAll(ALSO.join())) { const row = e.closest('.row'); if (row.classList.contains('alsoBold') !== bold) row.classList.toggle('alsoBold', bold); }
  }

  // Only our own keys change; the rest is as Stream Deck has it at that moment, not as this page once got it.
  function write(change) {
    if (!ws || ws.readyState !== 1) return;
    waiting = { ...waiting, ...change };
    ws.send(JSON.stringify({ event: 'getSettings', context: uuid }));
  }
  function got(now) {
    mine = { ...now };
    if (waiting) {
      const change = waiting; waiting = null;
      for (const [k, v] of Object.entries(change)) {
        if (v) mine[k] = v; else delete mine[k];
      }
      ws.send(JSON.stringify({ event: 'setSettings', context: uuid, payload: mine }));
      try { for (const k of Object.keys(change)) if (k in mine) settings[k] = mine[k]; else delete settings[k]; } catch { } // the page's own copy, when it has one
    }
    place();
  }

  const plain = () => write({ dialLook: '', dialColor: '', rim: '', boldLogo: '', boldPlay: '' });
  // Reset of Look or All, in any panel: back to the look of the plugin itself.
  document.addEventListener('click', e => {
    const b = e.target.closest && e.target.closest('button');
    if (!b) return;
    if (b.dataset.reset && b.classList.contains('on') && /look|all/.test(b.dataset.reset)) setTimeout(plain, 150); // Discord: a second click
    else if (b.dataset.reset) resets = b.dataset.reset;
    else if (b.closest('.resetRow, [id*=reset i]') && /^(look|all|controls)$/i.test(b.textContent.trim())) resets = b.textContent.trim();
    else if (/^reset$/i.test(b.textContent.trim())) { if (/^(look|all)$/i.test(resets)) setTimeout(plain, 150); resets = ''; }
    else if (/^cancel$/i.test(b.textContent.trim())) resets = '';
  }, true);

  addEventListener('DOMContentLoaded', () => {
    const connect = window.connectElgatoStreamDeckSocket;
    window.connectElgatoStreamDeckSocket = function (port, id, event, info, action) {
      const a = JSON.parse(action), Real = window.WebSocket;
      if (a.payload?.controller !== 'Encoder') return connect.apply(this, arguments);
      // The page makes the socket; we only listen along, and send with it.
      window.WebSocket = class extends Real { constructor(...x) { super(...x); ws = this; } };
      uuid = id; mine = a.payload.settings || {};
      try { connect.apply(this, arguments); } finally { window.WebSocket = Real; }
      ws?.addEventListener('message', e => { const m = JSON.parse(e.data); if (m.event === 'didReceiveSettings') got(m.payload.settings || {}); });
      place(); setTimeout(place, 300);
      new MutationObserver(place).observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['class', 'style', 'hidden'] });
    };
  });
})();
