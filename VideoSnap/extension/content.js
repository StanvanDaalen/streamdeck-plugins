// Reports when a video goes fullscreen, and puts the page's video in fullscreen for the extension's button.
if (!self.sideVideoStart) {
  const SELECTORS = [
    '.ytp-fullscreen-button', '[data-uia="control-fullscreen-enter"]', '.atvwebplayersdk-fullscreen-button', // YouTube, Netflix, Prime Video
    '[data-testid="player-ux-fullscreen-button"]', 'toggle-fullscreen >>> button', '.fullscreen-icon',       // HBO Max, Disney+
    '.controls-fullscreen-btn', '.btn-fullscreen', '.vjs-fullscreen-control', '.bmpui-ui-fullscreentogglebutton', // Paramount+, Video.js, F1 TV and Viaplay
  ];
  const TEXT = /^(enter )?full\s?-?screen|^volledig scherm|^schermvullend/i;

  // Also inside shadow roots (Disney+). "a >>> b": b inside the shadow root of a.
  const deepAll = (selector, root = document, out = []) => {
    const [host, ...rest] = selector.split(' >>> ');
    if (rest.length) {
      for (const el of deepAll(host, root)) deepAll(rest.join(' >>> '), el.shadowRoot || el, out);
      return out;
    }
    out.push(...root.querySelectorAll(selector));
    for (const el of root.querySelectorAll('*')) if (el.shadowRoot) deepAll(selector, el.shadowRoot, out);
    return out;
  };
  const area = el => { const r = el.getBoundingClientRect(); return r.width * r.height; };
  const usable = el => !el.disabled && el.getAttribute('aria-disabled') !== 'true';
  const label = el => (el.getAttribute('aria-label') || el.title || '').trim();

  // Looking inside every shadow root is slow on large pages, so only where a player is known to have one.
  const find = s => /disneyplus/.test(location.host) ? deepAll(s) : s.includes('>>>') ? [] : [...document.querySelectorAll(s)];
  const button = () => {
    for (const s of SELECTORS) { const el = find(s).find(usable); if (el) return el; }
    return find('button, [role="button"]').find(el => el !== mine && usable(el) && area(el) > 0 && TEXT.test(label(el)));
  };
  // The player: the largest box around the video that is still about its size, so the site's controls come along.
  const playerBox = video => {
    const r = video.getBoundingClientRect();
    let box = video;
    for (let el = video.parentElement; el && el !== document.body && el !== document.documentElement; el = el.parentElement) {
      const b = el.getBoundingClientRect();
      if (b.width > r.width * 1.15 + 40 || b.height > r.height * 1.15 + 40) break;
      box = el;
    }
    return box;
  };
  const entered = () => new Promise(resolve => {
    if (document.fullscreenElement) return resolve(true);
    const done = () => { clearTimeout(t); document.removeEventListener('fullscreenchange', done); resolve(!!document.fullscreenElement); };
    const t = setTimeout(done, 400);
    document.addEventListener('fullscreenchange', done);
  });

  /** 'on', 'none' (no video here) or 'refused' (the page wants a key or click of its own first). */
  self.sideVideoStart = async () => {
    if (document.fullscreenElement) return 'on';
    const video = deepAll('video').filter(v => area(v) > 20000).sort((a, b) => a.paused - b.paused || area(b) - area(a))[0];
    const target = video ? playerBox(video) : deepAll('iframe').filter(f => area(f) > 60000).sort((a, b) => area(b) - area(a))[0];
    if (!target) return 'none';
    if (!navigator.userActivation.isActive) return 'refused';
    const site = video && button();
    if (site) { site.click(); if (await entered()) return 'on'; }
    try { await target.requestFullscreen(); return 'on'; } catch { return 'refused'; }
  };

  // ---------- the button in the player, right before the site's own fullscreen button ----------
  // A screen with the video on the left part; lines, like the icons of most players.
  const ICON = '<svg viewBox="0 0 24 24" width="24" height="24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linejoin="round" style="display:block;margin:auto;flex:none;pointer-events:none">'
    + '<rect x="2" y="4.5" width="20" height="15" rx="1.5"/><path d="M16 4.5v15"/><path d="M7.2 9v6l4.6-3z" fill="currentColor" stroke-width="1"/></svg>';
  const trusted = self.trustedTypes?.createPolicy?.('side-video', { createHTML: s => s }); // some sites allow HTML from a policy only
  let mine = null, beside = null, lastSite = null;

  // As large as the icon of the site's own button, and as far from its neighbours: players change both with their size.
  function fit() {
    const site = beside && (beside === lastSite || beside.contains(lastSite)) ? lastSite : null;
    if (!site || !mine.isConnected || site.classList.contains('ytp-button')) return;
    const size = site.getBoundingClientRect();
    if (size.width < 10 || size.height < 10) return; // hidden now
    const w = Math.max(size.width, 32), h = Math.max(size.height, 32);
    const own = Math.max(0, ...[...site.querySelectorAll('svg, img')].map(e => { const r = e.getBoundingClientRect(); return Math.min(r.width, r.height); }));
    const icon = Math.round(Math.min(Math.max(own || Math.min(w, h) * .7, 20), w, h));
    const set = (el, name, value) => { if (el.style[name] !== value) el.style[name] = value; };
    set(mine, 'width', w + 'px'); set(mine, 'height', h + 'px');
    for (const name of ['width', 'height']) set(mine.firstElementChild, name, icon + 'px');
    // Some buttons bring room of their own along, which then counts twice before ours.
    const before = mine.previousElementSibling, r = mine.getBoundingClientRect(), p = before?.getBoundingClientRect();
    if (!p?.width || Math.abs(p.y + p.height / 2 - r.y - r.height / 2) > 8) return;
    const now = parseFloat(mine.style.marginLeft) || 0, after = beside.getBoundingClientRect().left - r.right;
    const extra = r.left - p.right - now - after; // how much further it is to the one before than to the one after
    const margin = after >= 8 && extra > 2 && extra <= 48 ? -Math.round(extra) : 0;
    if (Math.abs(margin - now) > 1) mine.style.marginLeft = margin + 'px';
  }

  // No: there is no room for another video on this monitor.
  self.sideVideoShake = () => {
    if (!mine?.isConnected) return;
    mine.animate([0, -5, 5, -4, 4, -2, 0].map(x => ({ transform: `translateX(${x}px)` })), { duration: 420, easing: 'ease-in-out' });
    mine.animate([{ color: '#ff4d4d' }, { color: '#ff4d4d', offset: .75 }, {}], { duration: 900 });
    mine.title = 'Geen plek voor nog een video op dit scherm';
    setTimeout(() => { mine.title = 'Video naast een ander venster (Video Snap)'; }, 4000);
  };

  const tell = m => { if (chrome.runtime?.id) chrome.runtime.sendMessage(m).catch(() => {}); };

  function addButton() {
    if (!chrome.runtime?.id) { mine?.remove(); return; } // the extension was updated: the new one brings its own button
    if (mine?.isConnected && beside?.isConnected) return fit();
    if (![...document.querySelectorAll('video')].some(v => area(v) > 20000) && !/disneyplus/.test(location.host)) return;
    const site = button();
    if (!site || site === mine) return;
    mine?.remove();
    // A button in a box of its own: ours goes before that box, so both stay in the row of buttons. A box with a place of
    // its own in the player is the row itself.
    let at = site;
    while (at.parentElement?.children.length === 1 && area(at.parentElement) <= area(site) * 1.6
      && !/absolute|fixed/.test(getComputedStyle(at.parentElement).position)) at = at.parentElement;
    if (!at.parentNode) return;
    const size = site.getBoundingClientRect(), youtube = site.classList.contains('ytp-button');
    mine = document.createElement('button');
    mine.type = 'button';
    mine.className = youtube ? 'ytp-button side-video-button' : 'side-video-button';
    mine.title = 'Video naast een ander venster (Video Snap)';
    mine.setAttribute('aria-label', 'Video Snap');
    mine.innerHTML = trusted ? trusted.createHTML(ICON) : ICON;
    Object.assign(mine.style, youtube ? { display: 'inline-flex', alignItems: 'center', justifyContent: 'center' } : {
      display: 'inline-flex', alignItems: 'center', justifyContent: 'center', flex: 'none', padding: '0', margin: '0', border: '0', background: 'none',
      color: 'inherit', cursor: 'pointer', width: Math.max(size.width, 32) + 'px', height: Math.max(size.height, 32) + 'px', pointerEvents: 'auto',
    });
    if (!youtube) mine.style.color = '#fff';
    // The player itself reacts to clicks (pause) and double clicks (fullscreen): these are only for the button.
    for (const type of ['pointerdown', 'pointerup', 'mousedown', 'mouseup', 'dblclick']) mine.addEventListener(type, e => e.stopPropagation());
    mine.addEventListener('pointerenter', () => { if (!document.fullscreenElement) tell({ warm: true }); });
    mine.addEventListener('click', async e => {
      e.preventDefault();
      e.stopPropagation();
      mine.blur(); // so the space bar keeps pausing the video
      if (document.fullscreenElement) { chrome.runtime.sendMessage({ button: 'toggle' }); return; }
      if ((await chrome.runtime.sendMessage({ button: 'start' }).catch(() => null))?.full) return self.sideVideoShake();
      await self.sideVideoStart();
    });
    beside = at;
    lastSite = site;
    at.parentNode.insertBefore(mine, at);
    fit();
  }

  if (window === window.top) {
    // Players build their controls late and again for every video.
    let waiting = 0;
    const soon = () => { waiting ||= setTimeout(() => { waiting = 0; if (!document.hidden) addButton(); }, 200); };
    new MutationObserver(soon).observe(document, { childList: true, subtree: true });
    for (const type of ['resize', 'fullscreenchange']) addEventListener(type, soon, true);
    setInterval(soon, 1500); // a player inside a shadow root gives no mutations here
  }

  // The key the helper presses (Ctrl+Alt+Shift+F24). Its code is empty, since it comes from a program.
  addEventListener('keydown', e => {
    if (e.key !== 'F24' || !(e.ctrlKey && e.altKey && e.shiftKey) || !e.isTrusted) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    self.sideVideoStart();
  }, true);

  // The video goes to one side of the fullscreen page: the rest of the page becomes a border of a box around it. The
  // window itself stays as it is, so nothing flickers. Which box works differs per site (YouTube makes the whole page
  // fullscreen), so they are tried from the outside in, and the result is measured.
  let pinned = null, pinning = 0;
  const full = () => { let el = document.fullscreenElement; while (el?.shadowRoot?.fullscreenElement) el = el.shadowRoot.fullscreenElement; return el; };
  const pause = ms => new Promise(r => setTimeout(r, ms));
  const unpin = () => {
    if (!pinned) return;
    for (const name of pinned.names) pinned.el.style.removeProperty(name);
    pinned = null;
    dispatchEvent(new Event('resize')); // players with a size of their own calculate it again
  };
  // The page is clearly wider than 16:9 (left or right), clearly taller (top or bottom), or neither.
  const shape = () => { const r = innerWidth / innerHeight; return r >= 1.9 ? 'side' : r <= 1.37 ? 'tall' : ''; };
  const inPlace = (video, side) => {
    const r = video.getBoundingClientRect();
    const tall = /top|bottom|middle/.test(side);
    const [start, length, page, part] = tall ? [r.y + video.clientTop, video.clientHeight, innerHeight, innerWidth * 9 / 16]
      : [r.x + video.clientLeft, video.clientWidth, innerWidth, innerHeight * 16 / 9];
    return Math.abs(start + length / 2 - (side === 'top-bar' ? page / 6 + (page / 3 - part) / 2 : side === 'middle-bar' ? page / 2 + (page / 3 - part) / 2 : side === 'middle' ? page / 2 : side === 'middle-top' ? part * 1.5 : side === 'middle-bottom' ? page - part * 1.5 : /left|top/.test(side) ? part / 2 : page - part / 2)) < 4 && length <= part + 4 && length > part / 3;
  };
  /** Whether the video is on that side now; null when there is no room beside it on this page. */
  const pin = async sides => {
    const side = sides?.[shape()] || '';
    const turn = ++pinning, el = full(), tried = self.sideVideoTried = [side, innerWidth + 'x' + innerHeight, el?.tagName];
    if (sides && !side) return null;
    if (pinned && pinned.side === side && pinned.el.isConnected && pinned.video.isConnected && inPlace(pinned.video, side)) return true;
    unpin();
    if (!side || !el) return false;
    const video = el.matches('video, iframe') ? el : deepAll('video, iframe', el.shadowRoot || el).sort((a, b) => area(b) - area(a))[0];
    if (!video) return false;
    const boxes = [];
    for (let e = video; e; e = e === el ? null : e.parentElement || e.getRootNode().host) {
      const r = e.getBoundingClientRect();
      if (e !== document.documentElement && e !== document.body && r.width > innerWidth * .95 && r.height > innerHeight * .95) boxes.unshift(e);
    }
    const tall = /top|bottom|middle/.test(side), part = tall ? '100vw * 9 / 16' : '100vh * 16 / 9', rest = tall ? `100vh - ${part}` : `100vw - ${part}`;
    // The middle one of three; or of two, right below the one at the top, or right above the one at the bottom.
    const bar = `(100vh - 3 * (${part})) / 3`; // with three above each other, there is a strip above each one
    const borders = { 'top-bar': { top: bar, bottom: `${rest} - ${bar}` }, 'middle-bar': { top: `${part} + 2 * ${bar}`, bottom: `${rest} - (${part}) - 2 * ${bar}` }, left: { right: rest }, right: { left: rest }, top: { bottom: rest }, bottom: { top: rest },
      middle: { top: `(${rest}) / 2`, bottom: `(${rest}) / 2` }, 'middle-top': { top: part, bottom: `${rest} - ${part}` }, 'middle-bottom': { top: `${rest} - ${part}`, bottom: part } }[side];
    for (const box of boxes) {
      for (const at in borders) box.style.setProperty('border-' + at, `max(0px, ${borders[at]}) solid #000`, 'important');
      box.style.setProperty('box-sizing', 'border-box', 'important');
      pinned = { el: box, names: [...Object.keys(borders).map(at => 'border-' + at), 'box-sizing'], video, side, sides };
      dispatchEvent(new Event('resize'));
      tried.push(box.tagName + '#' + box.id);
      for (let i = 0, good = 0; i < 6; i++) {
        good = inPlace(video, side) ? good + 1 : 0;
        if (good === 2) return true; // still there a moment later: some players put their own sizes back
        await pause(20);
        if (turn !== pinning) { tried.push('stopped'); return null; } // the other side was asked meanwhile
      }
      unpin();
    }
    return false;
  };
  // Where the video is in the page now.
  const whereIsIt = async settle => {
    if (settle) for (let i = 0; i < 3; i++) await new Promise(r => requestAnimationFrame(r));
    const el = deepAll('video').filter(v => area(v) > 20000).sort((a, b) => a.paused - b.paused || area(b) - area(a))[0]
      || deepAll('iframe').filter(f => area(f) > 60000).sort((a, b) => area(b) - area(a))[0];
    if (!el || settle && document.fullscreenElement) return null;
    const r = el.getBoundingClientRect();
    return { x: r.x, y: r.y, w: r.width, h: r.height, dpr: devicePixelRatio, iw: innerWidth, ih: innerHeight };
  };
  // The page's own ways out of fullscreen: its button, F, and a double click. Esc is for the helper.
  const leaving = () => { if (document.fullscreenElement && pinned) tell({ leaving: true }); };
  addEventListener('pointerdown', e => { if (lastSite && e.composedPath().includes(lastSite)) leaving(); }, true);
  addEventListener('mousedown', e => { if (e.detail === 2 && e.target.closest?.('video, .html5-video-container')) leaving(); }, true);
  addEventListener('keydown', e => { if (e.key === 'f' && !e.repeat && !(e.ctrlKey || e.altKey || e.metaKey) && !e.target.closest?.('input, textarea, [contenteditable]')) leaving(); }, true);

  chrome.runtime.onMessage.addListener((m, _, answer) => {
    if (m.where) { whereIsIt(m.settle).then(answer); return true; }
    if (!('pin' in m)) return;
    pin(m.pin).then(answer);
    return true;
  });
  // A player that builds itself again for the next episode loses it.
  setInterval(async () => {
    if (!pinned || !document.fullscreenElement || (pinned.el.isConnected && pinned.video.isConnected && inPlace(pinned.video, pinned.side))) return;
    const fits = await pin(pinned.sides);
    if (fits !== null) chrome.runtime.sendMessage({ fits }).catch(() => {});
  }, 1000);

  // Only the page itself: a video in a frame makes its frame element fullscreen here too.
  // Where Chrome's window is now goes along, since Chrome can return to a smaller one afterwards.
  let on = false, place = null;
  const remember = () => { if (!document.fullscreenElement) place = { left: screenX, top: screenY, width: outerWidth, height: outerHeight }; };
  for (const type of ['pointerdown', 'keydown']) addEventListener(type, remember, true);
  document.addEventListener('fullscreenchange', () => {
    const el = document.fullscreenElement;
    if (!el) { pinning++; unpin(); }
    const video = !!el && (el.matches('video, iframe') || deepAll('video, iframe', el.shadowRoot || el).length > 0);
    if (video === on) return;
    on = video;
    chrome.runtime.sendMessage({ fullscreen: on, place }).catch(() => {});
  });
}
