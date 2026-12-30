// Reports when a video goes fullscreen, and puts the page's video in fullscreen for the extension's button.
if (!self.sideVideoStart) {
  const SELECTORS = [
    '.ytp-fullscreen-button', '[data-uia="control-fullscreen-enter"]', '[data-uia="control-fullscreen-exit"]', '.atvwebplayersdk-fullscreen-button', // YouTube, Netflix, Prime Video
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
  // The icons of Netflix are 18 of 24 high, with lines of 2.
  const NETFLIX_ICON = ICON.replace('stroke-width="1.6"', 'stroke-width="2"').replace('y="4.5" width="20" height="15" rx="1.5"', 'y="4" width="20" height="16" rx="1"').replace('M16 4.5v15', 'M16 4v16');
  const trusted = self.trustedTypes?.createPolicy?.('side-video', { createHTML: s => s }); // some sites allow HTML from a policy only
  let mine = null, beside = null, lastSite = null;

  // The place without the growing under the mouse: many players make a button larger then, and ours must not follow that.
  const still = el => {
    const r = el.getBoundingClientRect(), w = el.offsetWidth || r.width, h = el.offsetHeight || r.height, x = r.x + (r.width - w) / 2, y = r.y + (r.height - h) / 2;
    return r.width ? new DOMRect(x, y, w, h) : r;
  };
  // As large as the icon of the site's own button, and as far from its neighbours: players change both with their size.
  function fit() {
    // Netflix puts another button in the same box when the video goes fullscreen or back.
    if (beside && !lastSite?.isConnected) lastSite = beside.querySelector('button') || lastSite;
    const site = beside && (beside === lastSite || beside.contains(lastSite)) ? lastSite : null;
    if (!site || !mine.isConnected || site.classList.contains('ytp-button')) return;
    const size = still(site);
    if (size.width < 10 || size.height < 10) return; // hidden now
    const w = Math.max(size.width, 32), h = Math.max(size.height, 32);
    const own = Math.max(0, ...[...site.querySelectorAll('svg, img')].map(e => { const c = getComputedStyle(e); return Math.min(parseFloat(c.width), parseFloat(c.height)) || 0; }));
    const icon = Math.round(Math.min(Math.max(own || Math.min(w, h) * (/netflix/.test(location.host) ? 1 : .7), 20), w, h));
    const set = (el, name, value) => { if (el.style[name] !== value) el.style[name] = value; };
    set(mine, 'width', w + 'px'); set(mine, 'height', h + 'px');
    for (const name of ['width', 'height']) set(mine.firstElementChild, name, icon + 'px');
    // At the height of the site's own button: that one can have a margin that ours does not have (HBO Max).
    const mid = still(mine), off = size.top + size.height / 2 - mid.top - mid.height / 2;
    if (Math.abs(off) > .5 && Math.abs(off) <= h / 2) Object.assign(mine.style, { position: 'relative', top: (parseFloat(mine.style.top) || 0) + off + 'px' });
    // Netflix has an empty box between every two buttons, and none around ours: the same room on both sides of it. Zoom to
    // Fill stands before or after such a box, with extra room of its own.
    const row = [...mine.parentElement.children], gap = /netflix/.test(location.host) && row.find(el => !el.childElementCount && el.offsetWidth);
    if (gap) {
      // All buttons as far apart: Netflix has two such boxes after each other between its groups, Zoom to Fill a margin.
      for (const el of row) {
        if (el === mine || el === beside) continue;
        const before = el.previousElementSibling;
        if (!el.childElementCount) { if (before && !before.childElementCount) el.style.setProperty('display', 'none', 'important'); }
        else if (parseFloat(getComputedStyle(el).marginRight) > 0) el.style.setProperty('margin-right', '0', 'important');
      }
      const room = gap.offsetWidth, prev = row.slice(0, row.indexOf(mine)).reverse().find(el => el.childElementCount && el.offsetWidth);
      const left = prev ? still(mine).left - (parseFloat(mine.style.marginLeft) || 0) - still(prev).right : room;
      set(mine, 'marginRight', Math.round(room + Math.max(0, beside.offsetWidth - size.width)) + 'px');
      set(mine, 'marginLeft', (Math.abs(left - room) <= 80 ? Math.round(room - left) : 0) + 'px');
      return;
    }
    // Some buttons bring room of their own along, which then counts twice before ours.
    const before = mine.previousElementSibling, r = still(mine), p = before && still(before);
    if (!p?.width || Math.abs(p.y + p.height / 2 - r.y - r.height / 2) > 8) return;
    const now = parseFloat(mine.style.marginLeft) || 0, after = still(beside).left - r.right;
    const extra = r.left - p.right - now - after; // how much further it is to the one before than to the one after
    const margin = after >= 8 && extra > 2 && extra <= 48 ? -Math.round(extra) : 0;
    if (Math.abs(margin - now) > 1) mine.style.marginLeft = margin + 'px';
  }

  // Zoom to Fill also puts a button in controls that are not shown (HBO Max has a second, invisible set). It looks at the
  // place of the mouse only, so that one took the mouse and the clicks from ours. It is away as long as it can't be seen.
  const ghosts = new Set();
  function layGhosts() {
    const seen = el => el.checkVisibility({ visibilityProperty: true, opacityProperty: true });
    for (const el of ghosts) if (!el.isConnected || seen(el.parentElement)) { el.style.removeProperty('display'); ghosts.delete(el); }
    const m = mine.getBoundingClientRect();
    if (!m.width) return;
    for (const el of document.querySelectorAll('.ztf-button, .ztf-stretch-button')) {
      const r = el.getBoundingClientRect();
      if (el.parentElement === mine.parentElement || !r.width || r.right <= m.left || r.left >= m.right || r.bottom <= m.top || r.top >= m.bottom || seen(el.parentElement)) continue;
      el.style.setProperty('display', 'none', 'important');
      ghosts.add(el);
    }
  }

  // No: there is no room for another video on this monitor.
  self.sideVideoShake = () => {
    if (!mine?.isConnected) return;
    mine.animate([0, -5, 5, -4, 4, -2, 0].map(x => ({ transform: `translateX(${x}px)` })), { duration: 420, easing: 'ease-in-out' });
    mine.animate([{ color: '#ff4d4d' }, { color: '#ff4d4d', offset: .75 }, {}], { duration: 900 });
    mine.title = 'Geen plek voor nog een video op dit scherm';
    setTimeout(() => { mine.title = 'Video naast een ander venster (Video Snap)'; }, 4000);
  };

  // After an update of the extension this script is cut off from it, also halfway: then there is nobody to tell.
  const ask = async m => { try { return chrome.runtime?.id ? await chrome.runtime.sendMessage(m) : null; } catch { return null; } };
  const tell = m => { ask(m); };

  // Under the mouse ours grows as much as the buttons of the site do: known for Netflix, elsewhere seen from a button next to
  // ours the first time the mouse is on it. YouTube and HBO Max do it with their own classes.
  const ownHover = el => el.classList.contains('ytp-button') || /hbomax/.test(location.host);
  let grow = /netflix/.test(location.host) ? 1.3 : 1.15;
  const rows = new WeakSet();
  const learned = 'grow:' + location.host;
  function watchHover(row) {
    if (/netflix/.test(location.host) || rows.has(row)) return;
    rows.add(row);
    try { chrome.storage.local.get(learned).then(o => { if (o[learned]) grow = o[learned]; }, () => {}); } catch { }
    row.addEventListener('pointerover', e => {
      const el = e.target.closest?.('button, [role="button"]'), icon = el?.querySelector('svg, img');
      if (!icon || el === mine || el.contains(e.relatedTarget) || /ztf/.test(el.className)) return;
      const from = icon.getBoundingClientRect().width;
      setTimeout(() => {
        if (!chrome.runtime?.id || !from || !el.isConnected || !el.matches(':hover')) return;
        const seen = Math.round(icon.getBoundingClientRect().width / from * 100) / 100;
        if (seen < 1 || seen > 1.6 || seen === grow) return;
        grow = seen;
        try { chrome.storage.local.set({ [learned]: seen }).catch(() => {}); } catch { }
      }, 450);
    });
  }

  function addButton() {
    if (!chrome.runtime?.id) { mine?.remove(); return; } // the extension was updated: the new one brings its own button
    if (mine?.isConnected && beside?.isConnected) { fit(); layGhosts(); return; }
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
    const size = still(site), youtube = site.classList.contains('ytp-button');
    mine = document.createElement('button');
    mine.type = 'button';
    mine.className = youtube ? 'ytp-button side-video-button' : 'side-video-button';
    // HBO Max: the classes of its own button, so ours lights up and grows under the mouse in the same way.
    if (/hbomax/.test(location.host)) mine.classList.add(...site.classList);
    mine.title = 'Video naast een ander venster (Video Snap)';
    mine.setAttribute('aria-label', 'Video Snap');
    const icon = /netflix/.test(location.host) ? NETFLIX_ICON : ICON;
    mine.innerHTML = trusted ? trusted.createHTML(icon) : icon;
    Object.assign(mine.style, youtube ? { display: 'inline-flex', alignItems: 'center', justifyContent: 'center' } : {
      display: 'inline-flex', alignItems: 'center', justifyContent: 'center', flex: 'none', padding: '0', margin: '0', border: '0', background: 'none',
      color: 'inherit', cursor: 'pointer', width: Math.max(size.width, 32) + 'px', height: Math.max(size.height, 32) + 'px', pointerEvents: 'auto',
    });
    if (!youtube) mine.style.color = '#fff';
    // The player itself reacts to clicks (pause) and double clicks (fullscreen): these are only for the button.
    for (const type of ['pointerdown', 'pointerup', 'mousedown', 'mouseup', 'dblclick']) mine.addEventListener(type, e => e.stopPropagation());
    if (!ownHover(mine)) {
      const picture = mine.firstElementChild;
      picture.style.transition = 'transform .15s';
      mine.addEventListener('pointerenter', () => { picture.style.transform = `scale(${grow})`; });
      mine.addEventListener('pointerleave', () => { picture.style.transform = ''; });
      watchHover(at.parentNode);
    }
    mine.addEventListener('pointerenter', () => { if (!document.fullscreenElement) tell({ warm: true }); });
    mine.addEventListener('click', async e => {
      e.preventDefault();
      e.stopPropagation();
      mine.blur(); // so the space bar keeps pausing the video
      if (document.fullscreenElement) { tell({ button: 'toggle' }); return; }
      if ((await ask({ button: 'start' }))?.full) return self.sideVideoShake();
      await self.sideVideoStart();
    });
    beside = at;
    lastSite = site;
    at.parentNode.insertBefore(mine, at);
    fit();
    layGhosts();
  }

  if (window === window.top) {
    // Players build their controls late and again for every video.
    let waiting = 0;
    const soon = () => { waiting ||= setTimeout(() => { waiting = 0; if (!document.hidden) addButton(); }, 200); };
    new MutationObserver(soon).observe(document, { childList: true, subtree: true });
    for (const type of ['resize', 'fullscreenchange']) addEventListener(type, soon, true);
    setInterval(soon, 1500); // a player inside a shadow root gives no mutations here
  }

  // The keys a program presses for us; their code is empty. The helper: Ctrl+Alt+Shift+F24, the video goes fullscreen.
  // The Stream Deck plugin: Ctrl+Shift+F24, picture-in-picture or fullscreen, whichever that key asked for just before.
  addEventListener('keydown', e => {
    if (!chrome.runtime?.id) return; // the extension was updated: the key is for the new one, which is in this page too
    if (e.key !== 'F24' || !e.isTrusted || !(e.ctrlKey && e.shiftKey)) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    // Once for each press on the Stream Deck, and not when the key comes much later. With Alt too: plugin 1.1.1 and older.
    if (Date.now() - floatAsked < 3000) { floatAsked = 0; float(); }
    else if (Date.now() - fullAsked < 3000) { fullAsked = 0; goFull(); }
    else if (e.altKey) self.sideVideoStart();
  }, true);

  // ---------- the keys of the Stream Deck: see deck.js ----------
  const YOUTUBE = /(^|\.)youtube\.com$/.test(location.hostname);
  let shown = null, used = 0, deckTold = '', deckAt = 0, floatAsked = 0, floatClosed = 0, fullAsked = 0;

  // The video you watch: not a preview, trailer or advert, unless the page's own video was there already.
  function watching() {
    const own = document.pictureInPictureElement;
    if (own?.matches('video')) return own;
    if (YOUTUBE) {
      const v = document.querySelector('#movie_player video');
      return v && (v.currentSrc || v.src) && (/^\/(watch|live)\b/.test(location.pathname) || !v.paused) ? v : null;
    }
    const all = find('video').filter(v => v.readyState > 0 && !v.loop && area(v) > 20000);
    if (all.includes(shown) && (!shown.paused || all.every(v => v.paused))) return shown;
    return all.filter(v => shown || v.duration > 60).sort((a, b) => a.paused - b.paused || area(b) - area(a))[0] || null;
  }
  // Zoom to Fill enlarges the video itself.
  const zoomed = v => parseFloat(getComputedStyle(v).scale) > 1.005;

  // Zoom to Fill does not know every service (SkyShowtime, Viaplay, Videoland): there the video is enlarged here, in the
  // same way. On for the next episode too, and only while the video has the whole page.
  const KNOWN = /youtube|netflix|hbomax|(^|\.)max\.com|disneyplus|primevideo|amazon|paramountplus/.test(location.hostname);
  let fillOn = false, filled = null, opened = [], ztf = null;
  function bars(v) {
    const w = v.offsetWidth, h = v.offsetHeight;
    if (pinned || !v.videoWidth || w < innerWidth * .9 && h < innerHeight * .9) return 1;
    const whole = /cover|fill/.test(getComputedStyle(v).objectFit), k = Math.min(w / v.videoWidth, h / v.videoHeight);
    const scale = Math.max(innerWidth / (whole ? w : v.videoWidth * k), innerHeight / (whole ? h : v.videoHeight * k));
    return scale > 1.01 && scale < 2.1 ? scale : 1; // more than that leaves too little of the picture: a monitor on its side
  }
  function fill(v) {
    const scale = fillOn && v ? bars(v) : 1;
    if (filled && (filled !== v || scale === 1)) { filled.style.removeProperty('scale'); filled = null; for (const el of opened.splice(0)) el.style.removeProperty('overflow'); }
    if (scale === 1) return;
    const text = scale.toFixed(4);
    if (filled === v && v.style.getPropertyValue('scale') === text) return;
    v.style.setProperty('transition', 'scale .25s ease-out');
    v.style.setProperty('scale', text, 'important');
    filled = v;
    // A box around the picture, smaller than the page, would cut off what now sticks out.
    for (let el = v.parentElement; el && el !== document.body && el !== document.documentElement; el = el.parentElement)
      if (!opened.includes(el) && getComputedStyle(el).overflow !== 'visible' && (el.offsetWidth < innerWidth - 2 || el.offsetHeight < innerHeight - 2)) {
        el.style.setProperty('overflow', 'visible', 'important');
        opened.push(el);
      }
  }

  // The video already has the shape of this monitor, so there is nothing to put beside it.
  const same = v => {
    const monitor = screen.width / screen.height, near = shape => Math.abs(monitor / shape - 1) < .04;
    return near(16 / 9) || !!v?.videoWidth && near(v.videoWidth / v.videoHeight);
  };

  async function goFull() {
    tell({ deck: { came: true } });
    const result = await self.sideVideoStart();
    deckReport();
    tell({ deck: { result: result === 'on' ? 'ok' : result === 'none' ? 'no video' : result } });
  }

  function deckReport(force) {
    if (!chrome.runtime?.id) return;
    const v = shown = watching();
    if (fillOn || filled) fill(v);
    if (v && !used) used = v.paused ? 1 : Date.now();
    const state = v && { playing: !v.paused && !v.ended, used, pip: !!document.pictureInPictureElement, zoom: zoomed(v), full: !!document.fullscreenElement, same: same(v) };
    const json = JSON.stringify(state);
    if (!force && json === deckTold && (!v || Date.now() - deckAt < 15000)) return; // now and then also without news: the extension may have slept
    if (!v && !deckTold) return;
    deckTold = v ? json : ''; deckAt = Date.now();
    tell({ deck: { state } });
  }

  async function float() {
    const v = watching();
    let result = 'no video';
    tell({ deck: { came: true } });
    if (v) try {
      v.disablePictureInPicture = false; // some services switch it off
      v.removeAttribute('disablepictureinpicture');
      await v.requestPictureInPicture();
      deckReport();
      await new Promise(r => setTimeout(r, 500)); // some services close it at once
      result = document.pictureInPictureElement === v ? 'ok' : 'the small window closed at once';
    } catch (e) { result = `${e.name}: ${e.message}`; }
    deckReport();
    tell({ deck: { result } });
    // For the log: whether the small window stays.
    const at = Date.now();
    if (result === 'ok') setTimeout(() => floatClosed < at && tell({ deck: { note: `pip: ${location.hostname}, after 1 s ${document.pictureInPictureElement === v ? 'open' : 'closed again'}` } }), 1000);
  }

  // The button that Zoom to Fill has in the player. Some players only have their buttons while the mouse moves.
  async function zoom() {
    const v = watching();
    if (!v) return 'no video';
    const was = zoomed(v);
    const changed = async () => {
      for (let i = 0; i < 20 && zoomed(v) === was; i++) await new Promise(r => setTimeout(r, 50));
      deckReport();
      return zoomed(v) === was ? `nothing to fill: ${location.hostname}, page ${innerWidth}x${innerHeight}, video ${v.offsetWidth}x${v.offsetHeight} of ${v.videoWidth}x${v.videoHeight}${was ? ', enlarged already' : ''}` : 'ok';
    };
    if (filled) { fillOn = false; fill(v); return changed(); }
    let el = null;
    for (let i = 0; KNOWN && i < 15 && !(el = find('.ztf-button').pop()); i++) {
      if (i % 5 === 0) {
        const r = v.getBoundingClientRect();
        v.dispatchEvent(new MouseEvent('mousemove', { bubbles: true, composed: true, clientX: r.x + r.width / 2 + i, clientY: r.y + r.height / 2 }));
      }
      await new Promise(r => setTimeout(r, 100));
    }
    // Its button can be gone with the controls; the last one still works then.
    if (!el && was) el = ztf;
    if (el) { ztf = el; fillOn = false; el.click(); return changed(); }
    fillOn = true;
    fill(v);
    if (!filled) fillOn = false;
    return changed();
  }

  if (window === window.top) {
    chrome.runtime.onMessage.addListener((m, _, answer) => {
      if (m.deck === 'report') deckReport(true);
      else if (m.deck === 'zoom') { zoom().then(answer); return true; }
      else if (m.deck === 'unfloat') { floatClosed = Date.now(); document.exitPictureInPicture().then(() => 'ok', e => `${e.name}: ${e.message}`).then(r => { deckReport(); answer(r); }); return true; }
      else if (m.deck === 'float') {
        floatAsked = Date.now();
        if (document.activeElement?.matches('iframe')) document.activeElement.blur(); // the key has to come here
        answer(true);
      } else if (m.deck === 'full') {
        fullAsked = Date.now();
        if (document.activeElement?.matches('iframe')) document.activeElement.blur();
        answer(true);
      }
    });
    for (const type of ['play', 'playing', 'pause', 'ended', 'loadedmetadata', 'emptied', 'enterpictureinpicture', 'leavepictureinpicture', 'fullscreenchange'])
      document.addEventListener(type, e => { if (type === 'play' && e.target === shown) used = Date.now(); deckReport(); }, true);
    for (const type of ['pointerdown', 'keydown'])
      addEventListener(type, e => { if (e.isTrusted && e.key !== 'F24' && Date.now() - used > 2000) { used = Date.now(); deckReport(); } }, true);
    addEventListener('pagehide', () => { if (deckTold) tell({ deck: { state: null } }); deckTold = ''; });
    addEventListener('pageshow', e => { if (e.persisted) deckReport(true); });
    setInterval(deckReport, 1000);
  }

  // ---------- the controls below the video, with three above each other: instead of the player's own, over the picture ----------
  // They look and work like YouTube's. On YouTube itself the menu is the real one.
  const svg = path => `<svg viewBox="0 0 24 24" width="22" height="22" fill="currentColor">${path}</svg>`;
  const SPEAKER = '<path d="M3 9v6h4l5 5V4L7 9H3z"/>', STROKE = 'fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"';
  const ICONS = {
    play: svg('<path d="M7 4.5v15l12.5-7.5z"/>'), pause: svg('<path d="M6 5h4.2v14H6zM13.8 5H18v14h-4.2z"/>'), next: svg('<path d="M5 5v14l10.5-7zM16.5 5H19v14h-2.5z"/>'),
    sound: svg(SPEAKER + `<path d="M15 8.6a4.6 4.6 0 0 1 0 6.8M17.6 5.8a8.4 8.4 0 0 1 0 12.4" ${STROKE}/>`), muted: svg(SPEAKER + `<path d="M15.5 9.5l5 5M20.5 9.5l-5 5" ${STROKE}/>`),
    text: svg('<path fill-rule="evenodd" d="M4 4.5h16A1.5 1.5 0 0 1 21.500 6v12a1.500 1.500 0 0 1-1.500 1.500H4A1.500 1.500 0 0 1 2.500 18V6A1.500 1.500 0 0 1 4 4.500zM5.500 11v2h3v-2zm5 0v2h8v-2zm-5 4v2h8v-2zm10 0v2h3v-2z"/>'),
    more: svg('<path fill-rule="evenodd" d="M19.4 13a7.600 7.600 0 0 0 0-2l2.100-1.600a.5.5 0 0 0 .1-.6l-2-3.500a.5.5 0 0 0-.6-.2l-2.500 1a7.300 7.300 0 0 0-1.700-1l-.4-2.700a.5.5 0 0 0-.5-.4h-4a.5.5 0 0 0-.5.400l-.4 2.700a7.700 7.700 0 0 0-1.700 1l-2.500-1a.5.5 0 0 0-.6.2l-2 3.500a.5.5 0 0 0 .1.600L4.600 11a7.600 7.600 0 0 0 0 2l-2.100 1.600a.5.5 0 0 0-.1.600l2 3.500c.1.200.4.300.6.200l2.500-1c.5.400 1.100.7 1.700 1l.4 2.700c0 .2.200.4.5.4h4c.3 0 .5-.2.5-.4l.4-2.700a7.300 7.300 0 0 0 1.700-1l2.500 1c.2.100.5 0 .6-.2l2-3.500a.5.5 0 0 0-.1-.6zM12 15.500a3.500 3.500 0 1 1 0-7 3.500 3.500 0 0 1 0 7z"/>'),
    only: svg(`<path d="M4 15v-2a8 8 0 0 1 16 0v2" ${STROKE}/><rect x="3" y="14" width="4.500" height="6.500" rx="1.500"/><rect x="16.500" y="14" width="4.500" height="6.500" rx="1.500"/>`),
    snap: ICON,
  };
  const CSS = `:host{all:initial}*{box-sizing:border-box}
    .bar{position:relative;width:100%;height:100%;background:#000;color:#fff;font:500 13px Roboto,"Segoe UI",Arial,sans-serif;user-select:none;opacity:0;transition:opacity .25s}.bar.open{opacity:1;transition-duration:.12s}
    .row{position:absolute;inset:4px 8px 0;display:flex;align-items:center}
    .small .row{inset:3px 8px 0}.small svg{width:13px;height:13px}.small .time,.small .chapter{font-size:10.5px;line-height:1}.small button.text::after{height:1.5px;bottom:0}.small .auto span{transform:scale(.6)}
    button{all:unset;position:relative;display:flex;align-items:center;justify-content:center;height:100%;min-width:38px;box-sizing:border-box;cursor:pointer;opacity:.9;transition:opacity .12s,transform .12s}
    button:hover{opacity:1}button:active{transform:scale(.88)}
    button.text::after{content:"";position:absolute;left:50%;bottom:1px;width:0;height:2.5px;border-radius:2px;background:#f03;transition:.15s}button.text.on::after{left:9px;width:20px}
    button.more svg{transition:transform .2s}button.more.on svg{transform:rotate(30deg)}
    .time{padding:0 6px;font-variant-numeric:tabular-nums;white-space:nowrap;color:#ddd}.time.live::before{content:"";display:inline-block;width:7px;height:7px;margin:0 6px 1px 0;border-radius:50%;background:#f03}
    .chapter{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:#ddd}
    .line{position:relative;cursor:pointer;touch-action:none}
    .long{position:absolute;left:0;right:0;top:0;height:9px;z-index:1}
    .long i,.long b,.long u{position:absolute;left:0;top:0;height:3px;transition:height .1s}.long i{width:100%;background:#4d4d4d}.long u{background:#8a8a8a}.long b{background:#f03}
    .long:hover i,.long:hover b,.long:hover u,.long.drag i,.long.drag b,.long.drag u{height:5px}
    .long s{position:absolute;top:0;width:2px;height:5px;margin-left:-1px;background:#000}
    .long em{position:absolute;top:-3px;width:12px;height:12px;margin-left:-6px;border-radius:50%;background:#f03;transform:scale(0);transition:transform .1s}.long:hover em,.long.drag em{transform:none}
    .volume{width:0;height:100%;overflow:hidden;transition:width .2s cubic-bezier(.4,0,.2,1)}.sound:hover+.volume,.volume:hover,.volume.drag{width:64px}
    .volume i,.volume b{position:absolute;left:6px;top:50%;height:3px;margin-top:-1.5px;width:52px;background:#666;border-radius:2px}.volume b{background:#fff;width:0}
    .volume em{position:absolute;left:6px;top:50%;width:12px;height:12px;margin:-6px 0 0 -6px;border-radius:50%;background:#fff}
    .auto{min-width:46px}.auto span{position:relative;width:30px;height:12px;border-radius:6px;background:#666;transition:.15s}.auto span::after{content:"";position:absolute;left:0;top:-2px;width:16px;height:16px;border-radius:50%;background:#bbb;transition:.15s}
    .auto.on span::after{left:14px;background:#fff}
    .pop{all:unset;box-sizing:border-box;position:fixed;background:rgba(28,28,28,.95);color:#eee;font:500 13px Roboto,"Segoe UI",Arial,sans-serif;border-radius:12px;user-select:none}
    .pop:not(:popover-open){display:none}
    .bubble{padding:4px 8px;border-radius:4px;pointer-events:none;transform:translateX(-50%);font-variant-numeric:tabular-nums}
    .menu{padding:8px 0;width:270px;max-height:420px;overflow-y:auto;animation:up .16s ease-out;scrollbar-width:thin;scrollbar-color:#717171 transparent}@keyframes up{from{opacity:0;transform:translateY(8px)}}
    .menu div{display:flex;align-items:center;height:40px;padding:0 14px;cursor:pointer;gap:10px}.menu div:hover{background:rgba(255,255,255,.1)}.menu div span{margin-left:auto;color:#aaa;font-weight:400}.menu .head{border-bottom:1px solid #444;margin-bottom:6px}.menu p{width:16px;margin:0}
    [hidden]{display:none!important}`;
  const clock = s => { s = Math.max(0, Math.floor(s || 0)); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60; return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(s % 60).padStart(2, '0'); };
  const SUBTITLES = ['.ytp-subtitles-button', '[data-uia="control-audio-subtitle"]', '.atvwebplayersdk-subtitleandaudiomenu-button', '[data-testid="player-ux-text-track-button"]', '.vjs-subs-caps-button button'];
  const SETTINGS = ['.ytp-settings-button', '.bmpui-ui-settingstogglebutton', '.vjs-quality-selector button'];
  const NEXT = ['.ytp-next-button', '[data-uia="control-next"]', '.atvwebplayersdk-nexttitle-button'];
  const SUBTITLE = /subtitle|ondertitel|caption/i, FOLLOWING = /^(next|volgende)/i;
  const OWN = '.ytp-chrome-bottom, .ytp-gradient-bottom, .ytp-chrome-top, .ytp-gradient-top, .ytp-overlay-bottom-right, .ytp-fullscreen-grid'; // the player's own, over the picture
  const LATE = /netflix|primevideo|amazon|hbomax|disneyplus/; // their buttons are only there after the mouse moved
  let bar = null, tabMuted = false;

  const siteButton = (selectors, text) => {
    for (const s of selectors) { const el = find(s).find(usable); if (el) return el; }
    return text && find('button, [role="button"]').find(el => el !== mine && usable(el) && text.test(label(el)));
  };
  const captions = v => [...v?.textTracks || []].filter(t => /subtitles|captions/.test(t.kind));

  function showBar(video, top, height) {
    if (bar?.video === video && bar.host.isConnected) { bar.place(top, height); return; }
    hideBar();
    const v = video.matches('video') ? video : null; // a video in a frame of another site is out of reach
    const host = document.createElement('div'), root = host.attachShadow({ mode: 'open' }), sheet = new CSSStyleSheet();
    sheet.replaceSync(CSS);
    root.adoptedStyleSheets = [sheet];
    host.className = 'side-video-controls';
    host.popover = 'manual'; // lies over the fullscreen element
    Object.assign(host.style, { position: 'fixed', inset: 'auto', left: '0', width: '100vw', maxWidth: 'none', maxHeight: 'none', margin: '0', padding: '0', border: '0', background: '#000', overflow: 'visible', transition: 'top .18s cubic-bezier(.2,0,0,1), height .18s cubic-bezier(.2,0,0,1)' });
    const make = (tag, name, parent, title) => { const el = document.createElement(tag); el.className = name; if (title) el.title = title; parent?.append(el); return el; };
    const box = make('div', 'bar'), row = make('div', 'row');
    // Black, until the mouse is on it. With the taskbar there is little room: then it also grows, over the edge of the picture.
    let at = [top, height], open = false, closing = 0;
    const lay = () => { const h = open ? Math.max(34, at[1]) : at[1]; host.style.top = at[0] + at[1] - h + 'px'; host.style.height = h + 'px'; box.classList.toggle('small', h < 26); box.classList.toggle('open', open); };
    host.addEventListener('pointerenter', () => { clearTimeout(closing); open = true; lay(); });
    const shut = () => { clearTimeout(closing); closing = setTimeout(() => { if (root.querySelector('.drag, .menu:popover-open, .more.on')) return shut(); open = false; lay(); }, 350); };
    host.addEventListener('pointerleave', shut);
    lay();
    const icon = (el, name) => { if (el.dataset.icon !== name) { el.dataset.icon = name; el.innerHTML = trusted ? trusted.createHTML(ICONS[name]) : ICONS[name]; } };
    const press = (name, title, what) => { const el = make('button', name, row, title); if (ICONS[name]) icon(el, name); el.onclick = what; return el; };
    // Drags along a line: 0 to 1. done: the mouse was let go.
    const line = (name, parent, inside, set) => {
      const el = make('div', 'line ' + name, parent);
      const at = e => { const r = el.getBoundingClientRect(); return Math.min(1, Math.max(0, (e.clientX - r.left - inside) / (r.width - 2 * inside))); };
      el.onpointerdown = e => { if (e.button) return; el.setPointerCapture(e.pointerId); el.classList.add('drag'); set(at(e), false); };
      el.addEventListener('pointermove', e => { if (el.classList.contains('drag')) set(at(e), false); });
      el.onpointerup = e => { if (!el.classList.contains('drag')) return; el.classList.remove('drag'); set(at(e), true); };
      el.onpointercancel = () => el.classList.remove('drag');
      return Object.assign(el, { at });
    };
    const pop = name => { const el = make('div', 'pop ' + name, box); el.popover = 'manual'; return el; };
    const live = () => !v || !isFinite(v.duration);

    // The long line on top: what was played, what is loaded, and the chapters.
    let wish = null;
    const seek = line('long', box, 0, (k, done) => {
      wish = k * v.duration;
      if (done) {
        if (/netflix/.test(location.host)) tell({ seek: wish }); else v.currentTime = wish; // Netflix stops when the page itself moves it
        setTimeout(() => { wish = null; update(); }, 250);
      }
      update();
    });
    make('i', '', seek);
    const loaded = make('u', '', seek), played = make('b', '', seek), marks = make('span', '', seek), dot = make('em', '', seek), bubble = pop('bubble');
    seek.addEventListener('pointermove', e => {
      const k = seek.at(e);
      bubble.textContent = clock(k * v.duration);
      Object.assign(bubble.style, { left: Math.min(innerWidth - 40, Math.max(40, k * innerWidth)) + 'px', top: host.getBoundingClientRect().top - 30 + 'px' });
      if (!bubble.matches(':popover-open')) bubble.showPopover();
    });
    seek.addEventListener('pointerleave', () => { if (bubble.matches(':popover-open')) bubble.hidePopover(); });

    box.append(row);
    const play = press('play', 'Afspelen of pauzeren', () => { if (v.paused) v.play().catch(() => {}); else v.pause(); });
    const next = press('next', 'Volgende', () => siteButton(NEXT, FOLLOWING)?.click());
    const sound = press('sound', 'Geluid aan of uit', () => { if (!tabMuted && v?.muted) v.muted = false; else tell({ sound: true }); });
    const volume = line('volume', row, 6, (k, done) => { v.volume = k; if (k) v.muted = false; if (done && k && tabMuted) tell({ sound: true }); update(); });
    make('i', '', volume);
    const loud = make('b', '', volume), knob = make('em', '', volume);
    const time = make('span', 'time', row), chapter = make('span', 'chapter', row);
    const auto = press('auto', 'Automatisch afspelen', () => { find('.ytp-autonav-toggle, [data-tooltip-target-id="ytp-autonav-toggle-button"]')[0]?.click(); setTimeout(search, 150); });
    make('span', '', auto);
    press('only', 'Alleen deze video horen', () => tell({ only: true }));
    const text = press('text', 'Ondertiteling', async () => {
      if (LATE.test(location.host)) {
        v.dispatchEvent(new MouseEvent('mousemove', { bubbles: true, clientX: innerWidth / 2, clientY: v.getBoundingClientRect().top + 60 }));
        await pause(150);
      }
      const site = siteButton(SUBTITLES, SUBTITLE);
      if (site) site.click(); else subtitle(captions(v).some(t => t.mode === 'showing') ? null : captions(v).find(t => t.language?.startsWith('nl')) || captions(v)[0]);
      setTimeout(search, 150);
    });
    const subtitle = track => { for (const t of captions(v)) t.mode = t === track ? 'showing' : 'disabled'; search(); };

    // The menu: YouTube's own, or one that looks like it.
    const menu = pop('menu');
    const closeMenu = () => { if (menu.matches(':popover-open')) menu.hidePopover(); more.classList.remove('on'); };
    const list = (head, items) => {
      menu.replaceChildren();
      if (head) { const el = make('div', 'head', menu); el.textContent = '‹  ' + head; el.onclick = main; }
      for (const [name, value, what, chosen] of items) {
        const el = make('div', '', menu);
        if (head) make('p', '', el).textContent = chosen ? '✓' : '';
        el.append(name);
        if (value) make('span', '', el).textContent = value + '  ›';
        el.onclick = what;
      }
      menu.style.animation = 'none'; void menu.offsetWidth; menu.style.animation = '';
    };
    const rate = r => r === 1 ? 'Normaal' : String(r).replace('.', ',');
    function main() {
      const all = captions(v), on = all.find(t => t.mode === 'showing'), site = siteButton(SUBTITLES, SUBTITLE), quality = siteButton(SETTINGS);
      list('', [
        ...live() ? [] : [['Afspeelsnelheid', rate(v.playbackRate), () => list('Afspeelsnelheid', [.25, .5, .75, 1, 1.25, 1.5, 1.75, 2].map(r => [rate(r), '', () => { v.playbackRate = r; closeMenu(); update(); }, r === v.playbackRate]))]],
        ...all.length ? [['Ondertiteling', on ? on.label || on.language : 'Uit', () => list('Ondertiteling', [['Uit', '', () => { subtitle(null); closeMenu(); }, !on], ...all.map(t => [t.label || t.language || 'Aan', '', () => { subtitle(t); closeMenu(); }, t === on])])]]
          : site || LATE.test(location.host) ? [['Ondertiteling en audio', '', () => { closeMenu(); text.click(); }]] : [],
        ...quality ? [['Kwaliteit en meer', '', () => { closeMenu(); quality.click(); }]] : [],
      ]);
    }
    const more = press('more', 'Instellingen', () => {
      const site = find('.ytp-settings-button')[0];
      if (site) { site.click(); setTimeout(search, 100); return; }
      if (menu.matches(':popover-open')) { closeMenu(); return; }
      main();
      Object.assign(menu.style, { right: '12px', bottom: innerHeight - host.getBoundingClientRect().top + 8 + 'px' });
      menu.showPopover();
      more.classList.add('on');
    });
    press('snap', 'Uit Video Snap', () => tell({ exit: true }));

    const styled = new Map(), style = (el, name, value) => { if (!styled.has(el)) styled.set(el, []); if (styled.get(el).includes(name)) return; styled.get(el).push(name); el.style.setProperty(name, value, 'important'); };
    function update() {
      if (bar?.host !== host) return;
      icon(sound, tabMuted || v?.muted || v?.volume === 0 ? 'muted' : 'sound');
      for (const el of [play, time, volume, more]) el.hidden = !v;
      seek.hidden = live();
      if (!v) return;
      icon(play, v.paused ? 'play' : 'pause');
      const now = wish ?? v.currentTime, words = live() ? 'LIVE' : clock(now) + ' / ' + clock(v.duration);
      if (time.textContent !== words) time.textContent = words;
      time.classList.toggle('live', live());
      const k = tabMuted || v.muted ? 0 : v.volume;
      loud.style.width = k * 52 + 'px'; knob.style.marginLeft = k * 52 - 6 + 'px';
      if (live()) return;
      played.style.width = dot.style.left = now / v.duration * 100 + '%';
      let end = 0;
      for (let i = 0; i < v.buffered.length; i++) if (v.buffered.start(i) <= v.currentTime + 1) end = Math.max(end, v.buffered.end(i));
      loaded.style.width = Math.min(1, end / v.duration) * 100 + '%';
    }
    // What has to be looked for in the page: less often.
    let chapters = '';
    function search() {
      if (bar?.host !== host) return;
      next.hidden = !siteButton(NEXT, FOLLOWING);
      text.hidden = !v || !LATE.test(location.host) && !captions(v).length && !siteButton(SUBTITLES, SUBTITLE);
      text.classList.toggle('on', captions(v).some(t => t.mode === 'showing') || find('.ytp-subtitles-button')[0]?.getAttribute('aria-pressed') === 'true');
      const site = find('.ytp-autonav-toggle-button')[0];
      auto.hidden = !site || !site.getClientRects().length;
      auto.classList.toggle('on', site?.getAttribute('aria-checked') === 'true');
      if (find('.ytp-settings-button')[0]) more.classList.toggle('on', find('.ytp-settings-button')[0].getAttribute('aria-expanded') === 'true');
      const name = find('.ytp-chapter-title-content')[0]?.textContent || '';
      chapter.textContent = name && '•  ' + name;
      const parts = find('.ytp-chapter-hover-container').map(el => el.offsetWidth), all = parts.reduce((a, b) => a + b, 0);
      if (all && parts.join() !== chapters) {
        chapters = parts.join();
        marks.replaceChildren();
        let sum = 0;
        for (const part of parts.slice(0, -1)) { sum += part; make('s', '', marks).style.left = sum / all * 100 + '%'; }
      }
      for (const el of find(OWN)) { style(el, 'opacity', '0'); style(el, 'pointer-events', 'none'); }
      for (const el of find('.ytp-settings-menu')) style(el, 'bottom', '10px');
    }
    // Not for the player below it, and the keys stay with the video.
    for (const type of ['pointerdown', 'pointerup', 'mousedown', 'mouseup', 'click', 'dblclick', 'mousemove', 'wheel', 'contextmenu']) host.addEventListener(type, e => { e.stopPropagation(); if (type === 'mousedown') e.preventDefault(); });
    const away = e => { if (!e.composedPath().includes(host)) closeMenu(); };
    addEventListener('pointerdown', away, true);
    const events = ['play', 'pause', 'volumechange', 'ratechange', 'seeked', 'durationchange', 'progress'];
    for (const type of events) v?.addEventListener(type, update);
    const timers = [setInterval(update, 250), setInterval(search, 1000)];
    root.append(box);
    document.documentElement.append(host);
    host.showPopover();
    bar = { host, video, update, place(top, height) { at = [top, height]; lay(); }, end() {
      clearTimeout(closing);
      timers.forEach(clearInterval);
      removeEventListener('pointerdown', away, true);
      for (const type of events) v?.removeEventListener(type, update);
      for (const [el, names] of styled) for (const name of names) el.style.removeProperty(name);
      host.remove();
    } };
    update();
    search();
  }
  function hideBar() { const b = bar; bar = null; b?.end(); }

  // The video goes to one side of the fullscreen page: the rest of the page becomes a border of a box around it. The
  // window itself stays as it is, so nothing flickers. Which box works differs per site (YouTube makes the whole page
  // fullscreen), so they are tried from the outside in, and the result is measured.
  let pinned = null, pinning = 0;
  const right = {};
  const full = () => { let el = document.fullscreenElement; while (el?.shadowRoot?.fullscreenElement) el = el.shadowRoot.fullscreenElement; return el; };
  const pause = ms => new Promise(r => setTimeout(r, ms));
  const unpin = () => {
    hideBar();
    if (!pinned) return;
    for (const name of pinned.names) pinned.el.style.removeProperty(name);
    pinned = null;
    dispatchEvent(new Event('resize')); // players with a size of their own calculate it again
  };
  // The page is clearly wider than 16:9 (left or right), clearly taller (top or bottom), or neither.
  const shape = () => { const r = innerWidth / innerHeight; return r >= 1.9 ? 'side' : r <= 1.37 ? 'tall' : ''; };
  // "left-w2200": not the full height, but this wide, since the app beside it needs the rest.
  // "middle-at640-c32": the place, how far from the top, and how high the controls below it are, in dots of the monitor.
  const parse = side => { const [, base, at, bar, wide] = /^([a-z]+(?:-top|-bottom)?)(?:-at(\d+))?(?:-c(\d+))?(?:-w(\d+))?$/.exec(side) || [, side]; return { base, at: at ? at / devicePixelRatio : null, bar: bar ? bar / devicePixelRatio : 0, wide: wide ? wide / devicePixelRatio : 0 }; };
  const inPlace = (video, side) => {
    const r = video.getBoundingClientRect();
    const tall = /top|bottom|middle/.test(side), { base, at, wide } = parse(side);
    const [start, length, page, part] = tall ? [r.y + video.clientTop, video.clientHeight, innerHeight, innerWidth * 9 / 16]
      : [r.x + video.clientLeft, video.clientWidth, innerWidth, wide || innerHeight * 16 / 9];
    return Math.abs(start + length / 2 - (at !== null ? at + part / 2 : base === 'middle' ? page / 2 : base === 'middle-top' ? part * 1.5 : base === 'middle-bottom' ? page - part * 1.5 : /left|top/.test(base) ? part / 2 : page - part / 2)) < 4 && length <= part + 4 && length > part / 3;
  };
  /** Whether the video is on that side now; null when there is no room beside it on this page. */
  const pin = async sides => {
    const side = sides?.[shape()] || '';
    const turn = ++pinning, el = full(), tried = self.sideVideoTried = [side, innerWidth + 'x' + innerHeight, el?.tagName];
    if (sides && !side) return null;
    if (side && (fillOn || filled)) { fillOn = false; fill(null); } // on one side there are no bars, and its size is measured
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
    // The one that was right the last time first: each wrong one takes a tenth of a second.
    const name = b => b.tagName + '#' + b.id, way = shape(), good = boxes.findIndex(b => name(b) === (right[way] || (way === 'tall' ? 'DIV#full-bleed-container' : '')));
    if (good > 0) boxes.unshift(...boxes.splice(good, 1));
    const { base, at, bar, wide } = parse(side);
    const tall = /top|bottom|middle/.test(side), part = tall ? '100vw * 9 / 16' : wide ? wide + 'px' : '100vh * 16 / 9', rest = tall ? `100vh - ${part}` : `100vw - ${part}`;
    // The middle one of three; or of two, right below the one at the top, or right above the one at the bottom.
    const borders = { left: { right: rest }, right: { left: rest }, top: { bottom: rest }, bottom: { top: rest },
      middle: { top: `(${rest}) / 2`, bottom: `(${rest}) / 2` }, 'middle-top': { top: part, bottom: `${rest} - ${part}` }, 'middle-bottom': { top: `${rest} - ${part}`, bottom: part } }[base];
    if (at !== null) Object.assign(borders, { top: at + 'px', bottom: `${rest} - ${at}px` });
    const controls = () => { if (bar) showBar(video, (at || 0) + Math.round(innerWidth * devicePixelRatio * 9 / 16) / devicePixelRatio, bar); else hideBar(); };
    for (const box of boxes) {
      for (const edge in borders) box.style.setProperty('border-' + edge, `max(0px, ${borders[edge]}) solid #000`, 'important');
      box.style.setProperty('box-sizing', 'border-box', 'important');
      pinned = { el: box, names: [...Object.keys(borders).map(at => 'border-' + at), 'box-sizing'], video, side, sides };
      dispatchEvent(new Event('resize'));
      tried.push(box.tagName + '#' + box.id);
      for (let i = 0, good = 0; i < 6; i++) {
        good = inPlace(video, side) ? good + 1 : 0;
        if (good === 2) { right[way] = name(box); controls(); return true; } // still there a moment later: some players put their own sizes back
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
    if ('muted' in m) { tabMuted = m.muted; bar?.update(); return; }
    if (!('pin' in m)) return;
    pin(m.pin).then(answer);
    return true;
  });
  // A player that builds itself again for the next episode loses it.
  setInterval(async () => {
    if (!pinned || !document.fullscreenElement || (pinned.el.isConnected && pinned.video.isConnected && inPlace(pinned.video, pinned.side))) return;
    const fits = await pin(pinned.sides);
    if (fits !== null) tell({ fits });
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
    tell({ fullscreen: on, place });
  });
}
