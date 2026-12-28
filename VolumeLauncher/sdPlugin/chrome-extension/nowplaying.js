// Stream Deck Now Playing: many streaming sites tell Windows nothing useful ("Netflix", or only the page title).
// This reads what is playing from the page and hands it to the browser's media session, which passes it on to
// Windows: the episode (title) and series (artist) with a still, or for motorsport the event and session (the
// plugin adds the country's flag). A site that already reports a proper title is left alone. The Stream Deck plugin tidies the
// text further (splitting "Series S1:E3 Episode", "Spanish Grand Prix - Race", …).
(() => {
  const host = location.hostname;
  const MOTORSPORT = /(^|\.)(f1tv\.formula1\.com|motogp\.com|fiawec\.(tv|com))$/.test(host);

  let ours = null;  // the metadata this script set last
  let shown = '';

  const clean = s => (s || '').replace(/\s+/g, ' ').trim();
  const usable = s => { s = clean(s); return s.length > 1 && s.length < 140 ? s : ''; };

  // ---------- Netflix: its own player data (it reports nothing itself) ----------
  const netflixCache = new Map();
  const firstUrl = list => Array.isArray(list) && list.length ? (list[0].url || null) : null;

  function netflixDescribe(video, id) {
    if (!video) return null;
    if (video.type === 'show' && Array.isArray(video.seasons)) {
      const current = String(video.currentEpisode || id);
      for (const season of video.seasons)
        for (const ep of season.episodes || [])
          if (String(ep.id) === current || String(ep.episodeId) === current || String(ep.id) === String(id))
            return {
              title: ep.title || `Episode ${ep.seq}`, artist: video.title || '', album: `S${season.seq}:E${ep.seq}`,
              picture: firstUrl(ep.stills) || firstUrl(ep.thumbs) || firstUrl(video.artwork) || firstUrl(video.boxart),
            };
    }
    return { title: video.title || '', artist: '', album: '', picture: firstUrl(video.artwork) || firstUrl(video.storyart) || firstUrl(video.boxart) };
  }

  async function netflix() {
    const id = (location.pathname.match(/^\/watch\/(\d+)/) || [])[1];
    if (!id) return null;
    try {
      const all = netflix_state();
      const entry = all && (all[id] || Object.values(all).find(m => m && m._metadata && m._metadata.video));
      const info = netflixDescribe(entry && entry._metadata && entry._metadata.video, id);
      if (info && info.title) return info;
    } catch {}
    if (!netflixCache.has(id)) {
      netflixCache.set(id, null);
      // "release" is the current path; the build id was the path in older Netflix versions (it now answers 502).
      const paths = ['release'];
      try { const b = window.netflix.reactContext.models.serverDefs.data.BUILD_IDENTIFIER; if (b) paths.push(b); } catch {}
      for (const path of paths) {
        try {
          const r = await fetch(`/nq/website/memberapi/${path}/metadata?movieid=${id}`, { credentials: 'include' });
          if (r.ok) { netflixCache.set(id, (await r.json()).video || null); break; }
        } catch {}
      }
    }
    const info = netflixDescribe(netflixCache.get(id), id);
    if (info && info.title) return info;
    const el = document.querySelector('[data-uia="video-title"]');
    if (!el) return null;
    const h4 = el.querySelector('h4');
    const spans = [...el.querySelectorAll('span')].map(s => clean(s.textContent)).filter(Boolean);
    return h4 ? { title: spans.join(' '), artist: clean(h4.textContent) } : { title: clean(el.textContent), artist: '' };
  }
  function netflix_state() {
    try { return window.netflix.appContext.state.playerApp.getState().videoPlayer.videoMetadata; } catch { return null; }
  }

  // ---------- Known player overlays: [title (series/show), subtitle (episode)] ----------
  const OVERLAYS = [
    ['.atvwebplayersdk-title-text', '.atvwebplayersdk-subtitle-text'],                       // Prime Video
    ['[data-testid="player-ux-asset-title"]', '[data-testid="player-ux-asset-subtitle"]'],   // HBO Max
    ['.title-field', '.subtitle-field'],                                                     // Disney+
    ['[data-testid*="title" i]:not([data-testid*="subtitle" i])', '[data-testid*="subtitle" i]'],
  ];

  // Player menus and badges whose names contain "title" but name no video: the captions menu ("Subtitles CC"),
  // audio tracks, Prime Video's "Entitled" badge.
  const BADGE = /^(subtitles?|ondertiteling|ondertitels|dovenondertiteling|geen selectie|op tv|films & series|instellingen|untertitel|sous-titres|entitled)\b/i;
  // A menu's text is often its name and its choice in one: "OndertitelingUit", "Audio Nederlands", "CC: Off". It is
  // one when every word in it belongs to such a menu; "Audio Nightmares" is a title. In step with MenuText in StreamingServices.cs.
  const MENU = new Set('audio audiospoor audiosporen audiotrack audiotracks audiodescription audiodescriptie audiodeskription tonspur tonspuren subtitle subtitles subtitling caption captions cc ondertitel ondertitels ondertiteling dovenondertiteling untertitel untertitelung sous titres subtitulos legendas legenda sottotitoli undertexter undertekster undertekst tekstitys tekstitykset titulky napisy feliratok felirat subtitrare subtitrari titlovi podnapisi altyazi altyazilar субтитри субтитры υποτιτλοι'.split(' '));
  const MENU_TOO = new Set('taal talen language languages sprache sprachen langue langues idioma idiomas lingua lingue sprak sprog instellingen instelling settings setting einstellungen parametres ajustes impostazioni opties options'.split(' ')); // only a menu with a choice behind it
  const CHOICE = new Set('uit aan off on aus an ein desactive desactives active actives desactivado desactivados activado activados desativado desativadas no non si geen none aucun aucune keine kein ninguno nessuno brak zadne av pa til fra pois wylaczone vypnuto ki be auto automatisch automatic default standaard standard selecteren selectie kies select choose and en und et y e i og och ja a de la for voor original origineel originele originalversion vo vf vost sdh ad hi stereo surround dolby digital atmos forced full tekst text track tracks spoor sporen spur beschrijving description descriptie gesproken spoken hearing impaired slechthorenden doven slechtzienden'.split(' '));
  const plainWords = s => s.replace(/(\p{Ll})(?=\p{Lu})/gu, '$1 ').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replace(/ł/g, 'l').split(/[^\p{L}]+/u).filter(Boolean);
  let languages = null; // the names of languages, in the languages of the services
  function language(word) {
    if (!languages) {
      languages = new Set();
      const codes = 'nl en de fr es it pt sv da nb no fi pl cs sk hu ro bg hr sr sl bs sq mk el tr uk ru ar he hi ja ko zh ca eu gl et lv lt is id th vi'.split(' ');
      for (const said of new Set([...codes, document.documentElement.lang || 'en'])) {
        try {
          const names = new Intl.DisplayNames([said], { type: 'language' });
          for (const code of codes) plainWords(names.of(code)).forEach(w => languages.add(w));
        } catch {}
      }
    }
    return languages.has(word);
  }
  function menuText(text) {
    if (BADGE.test(text)) return true;
    const words = plainWords(text);
    if (!words.some(w => MENU.has(w)) && !(words.length > 1 && MENU_TOO.has(words[0]))) return false;
    return words.length <= 12 && words.every(w => MENU.has(w) || MENU_TOO.has(w) || CHOICE.has(w) || language(w));
  }

  // The element itself: something to press or choose from, or inside a box for captions, audio or settings.
  const PRESSED = 'button, select, option, [role^="menu"], [role="listbox"], [role="option"], [role^="radio"], [role="switch"], [role="tab"], [role="tablist"], [aria-haspopup]';
  const MENU_BOX = /subtitles|captions?|timed-?text|(audio|language|sub-?title)s?[\s_-]*(and|menu|settings?|tracks?|options?|list|picker|selector|select|button|toggle|panel)|settings?[\s_-]*(menu|panel|list|item)/i;
  const names = el => `${typeof el.className === 'string' ? el.className : ''} ${el.getAttribute('data-testid') || ''} ${el.getAttribute('data-uia') || ''}`;
  function inMenu(el) {
    if (el.closest(PRESSED)) return true;
    // Up to the box that also holds the video: that one is the player.
    for (let e = el; e && e !== document.body && !e.querySelector('video'); e = e.parentElement) if (MENU_BOX.test(names(e))) return true;
    // A name with its choice below or beside it, whatever the language: "Ondertiteling" + "Uit".
    return el.children.length > 0 && menuText(clean(el.firstElementChild.textContent));
  }
  const titleText = el => { const t = usable(el?.textContent); return t && !menuText(t) ? t : ''; };

  // Prime Video empties or removes its overlay while the controls are hidden, which happens when the window loses
  // focus (clicking on another monitor). The title read from it stays right for the rest of this page.
  let overlaySeen = null; // { page, info }

  function fromOverlay() {
    for (const [t, s] of OVERLAYS) {
      // The last pair goes by a word in the name, which menus have too: past those to the first other one, which has to
      // stand near the title when there was a menu before it.
      const byWord = t.includes('*');
      const first = (selector, near) => {
        const all = [...document.querySelectorAll(selector)];
        const el = byWord ? all.find(e => !inMenu(e) && !menuText(clean(e.textContent))) : all[0];
        if (!near || !el || el === all[0]) return el;
        let box = near;
        for (let i = 0; i < 3 && box.parentElement && !box.parentElement.querySelector('video'); i++) box = box.parentElement;
        return box.contains(el) ? el : null;
      };
      const titleEl = first(t);
      const title = titleText(titleEl);
      if (!title) continue;
      const sub = titleText(first(s, titleEl));
      const info = sub && sub !== title ? { title: sub, artist: title } : { title, artist: '' };
      overlaySeen = { page: location.href, info };
      return info;
    }
    return overlaySeen && overlaySeen.page === location.href ? overlaySeen.info : null;
  }

  // Elements named like a title near the playing video (works for players not listed above).
  function nearVideo(video) {
    let root = video;
    for (let i = 0; i < 8 && root.parentElement && root.parentElement !== document.body; i++) root = root.parentElement;
    // "title" as a word in the name ("player-title", not "entitled"); menus for captions and audio do not count.
    const menu = /subtitles|captions?|timedtext|(^|[^a-z])(cc|menu|audio)([^a-z]|$)/i;
    const all = [...root.querySelectorAll('*')].filter(el => el.children.length <= 3 && !el.closest('button, nav, header, [role="menu"], [role="dialog"], [role="navigation"]')
      && titleText(el) && !menu.test(names(el)) && !inMenu(el));
    const sub = all.find(el => /(^|[^a-z])(sub-?title|episode|secondary)/i.test(names(el)));
    const title = all.find(el => /(^|[^a-z])title/i.test(names(el)) && !/sub-?title/i.test(names(el)));
    if (!title) return null;
    const t = titleText(title), s = sub && sub !== title ? titleText(sub) : '';
    return s && s !== t ? { title: s, artist: t } : { title: t, artist: '' };
  }

  // ---------- Odido: live TV names channel and programme in one line, "1 NPO 1 | NOS WK-kwalificatie Voetbal" ----------
  let odidoSeen = null; // { page, info }: the line is only in the player while its controls show
  function odido() {
    const line = /^\d{1,4}\s+(.+?)\s*\|\s*(.+)$/;
    const found = [...document.querySelectorAll('div, span, p, h1, h2, h3, h4')]
      .filter(el => el.children.length <= 3 && !el.closest('nav, header'))
      .map(el => clean(el.textContent)).filter(t => t.length < 120 && line.test(t))
      .sort((a, b) => a.length - b.length)[0];
    if (found) {
      const [, channel, programme] = found.match(line);
      odidoSeen = { page: location.href, info: { title: clean(programme), artist: clean(channel) } };
    }
    return odidoSeen && odidoSeen.page === location.href ? odidoSeen.info : null;
  }

  // ---------- Ziggo GO: a Flutter app that paints its text, so the page holds none until its accessibility mode is
  // on. Then the programme bar names "ESPN 2 UHD, VriendenLoterij Eredivisie, AZ - PSV, Beschikbaar voor
  // Terugkijken, NU, 20:00 - 21:55" (the programme on now has "NU"). ----------
  let ziggoSeen = null; // { page, info }: the bar is only there while the controls show
  function ziggo() {
    const placeholder = document.querySelector('flt-semantics-placeholder');
    if (placeholder && !document.querySelector('flt-semantics')) placeholder.click();
    // Newer Flutter puts the label in the node's text, older in aria-label; a parent holds its children's text too,
    // so the shortest one that names the programme on now is its own.
    const labels = [...document.querySelectorAll('flt-semantics, [aria-label]')]
      .map(el => clean(el.getAttribute('aria-label') || el.textContent).replace(/\s*Dubbelklik.*$/i, ''))
      .filter(l => /,\s*NU\s*,/.test(l)).sort((a, b) => a.length - b.length);
    const now = labels[0];
    if (now) {
      const parts = now.split(/\s*,\s*/);
      const end = parts.findIndex((p, i) => i >= 2 && /^(beschikbaar|terugkijken|nu$|vandaag|morgen|gisteren|\d{1,2}:\d{2})/i.test(p));
      const channel = parts[0], programme = parts[1] || '', episode = parts.slice(2, end > 2 ? end : 2).join(', ');
      // "AZ - PSV" goes on top (the plugin finds the clubs in it), the competition below; else programme over channel.
      const info = episode ? { title: episode, artist: programme } : { title: programme, artist: channel };
      // The channel and when this programme began ("20:00 - 21:55"): a match that runs over keeps the screen after the
      // guide already moved on to the next programme, and the plugin finds it from this.
      const slot = parts.map(p => p.match(/^(\d{1,2}:\d{2})\s*-\s*\d{1,2}:\d{2}$/)).find(Boolean);
      if (slot) info.album = `guide:${channel}|${slot[1]}`;
      if (info.title) ziggoSeen = { page: location.href, info };
    }
    return ziggoSeen && ziggoSeen.page === location.href ? ziggoSeen.info : null;
  }

  // ---------- Disney+: its player is built from web components (shadow DOM) and only holds its title bar and
  // timeline while the controls show. The video itself has an endless length (so Chrome would report it as live) and
  // its own clock, so the timeline's "18:53 of 44:21" is remembered as an offset to the video's clock. ----------
  let disneySeen = null;   // { page, title, artist, offset, length }
  let disneyRevealAt = 0;

  // Every element matching, also inside open shadow roots. "title-bug >>> span": a span inside a title-bug's own shadow
  // root (a plain "title-bug span" never crosses into it).
  function deepAll(selector, root = document, out = []) {
    const [host, ...rest] = selector.split(' >>> ');
    if (rest.length) {
      for (const el of deepAll(host, root)) deepAll(rest.join(' >>> '), el.shadowRoot || el, out);
      return out;
    }
    out.push(...root.querySelectorAll(selector));
    for (const el of root.querySelectorAll('*')) if (el.shadowRoot) deepAll(selector, el.shadowRoot, out);
    return out;
  }

  function disney(video) {
    if (!/\/(play|video)\//.test(location.pathname)) return null;
    if (!disneySeen || disneySeen.page !== location.pathname) disneySeen = { page: location.pathname };
    // Title bar: "Bones" and "S3: Afl. 6 Stagiaire in de verbrandingsoven"; a film has one line.
    // Only the title bar's own spans: its back button's tooltip ("TERUG") sits in a shadow root of its own.
    const lines = deepAll('title-bug').flatMap(h => [...(h.shadowRoot || h).querySelectorAll('span')])
      .map(e => clean(e.textContent)).filter(Boolean);
    if (lines.length) {
      disneySeen.artist = lines.length > 1 ? lines[0] : '';
      disneySeen.title = lines.length > 1 ? lines.slice(1).join(' ') : lines[0];
    }
    const bar = [...deepAll('.progress-bar__seekable-range'), ...deepAll('progress-bar >>> [aria-valuemax]')]
      .find(e => Number(e.getAttribute('aria-valuemax')) > 0);
    if (bar && video) {
      const now = Number(bar.getAttribute('aria-valuenow')), length = Number(bar.getAttribute('aria-valuemax'));
      if (isFinite(now) && length > 0) { disneySeen.offset = now - video.currentTime; disneySeen.length = length; }
    }
    // No timeline yet: bring the controls up for a moment (now and then, never in a hidden tab).
    if (disneySeen.offset == null && video && !document.hidden && Date.now() - disneyRevealAt > 20000) {
      disneyRevealAt = Date.now();
      revealControls(video);
    }
    // The title bar only comes with real use of the mouse (or a pause); until then the page title names the series
    // or film ("Bones | Disney+"), which still gets the timeline right.
    const title = disneySeen.title || usable(document.title);
    if (!title) return null;
    const info = { title, artist: disneySeen.title ? disneySeen.artist || '' : '', picture: null };
    if (disneySeen.offset != null && video) {
      info.length = disneySeen.length;
      info.position = Math.min(Math.max(video.currentTime + disneySeen.offset, 0), disneySeen.length);
    }
    return info;
  }

  // ---------- HBO Max: tells Windows the names in the language of the account ("De jongen die bleef leven"), without the
  // season and episode. The page itself (a React app) also holds the original names and the numbers of the video in the
  // address, so those are read from there. ----------
  const HBO = /(^|\.)(hbomax|max)\.com$/.test(host);
  let hboSeen = null; // { id, info }: the page may drop the data later, the names stay right for this video
  let hboLooked = { id: '', times: 0 };

  function hbo() {
    const id = (location.pathname.match(/\/video\/watch\/([\w-]+)/) || [])[1];
    if (!id) return null;
    if (hboSeen?.id === id) return hboSeen.info;
    // Not there: looked for again while the page loads, then only now and then.
    if (hboLooked.id !== id) hboLooked = { id, times: 0 };
    if (++hboLooked.times > 20 && hboLooked.times % 15) return null;
    const video = hboVideo(id);
    if (!video) return null;
    const plain = s => clean(String(s || '').replace(/[\u2066-\u2069]/g, '')); // marks for the text's direction
    const name = plain(video.originalName) || plain(video.name);
    if (!name) return null;
    const series = plain(video.show?.originalName) || plain(video.show?.name);
    const code = video.seasonNumber > 0 && video.episodeNumber > 0 ? `S${video.seasonNumber}:E${video.episodeNumber} ` : '';
    // A trailer already has the series in its own name.
    hboSeen = { id, info: { title: code + name, artist: name.startsWith(series) ? '' : series, picture: null } };
    return hboSeen.info;
  }

  // The video with this id in what React keeps for the page.
  function hboVideo(id) {
    const root = document.getElementById('app-root') || document.body;
    const key = Object.keys(root).find(k => k.startsWith('__reactContainer'));
    if (!key) return null;
    const seen = new WeakSet();
    let left = 100000; // never keeps the page busy
    const search = (o, depth) => {
      if (!o || typeof o !== 'object' || depth < 0 || left <= 0 || seen.has(o) || o instanceof Node || o === window) return null;
      seen.add(o);
      left--;
      try {
        if (o.id === id && o.originalName) return o;
        for (const k of Object.keys(o).slice(0, 200)) {
          if (k === 'return' || k === '_owner' || k === 'stateNode' || k === 'alternate') continue;
          const found = search(o[k], depth - 1);
          if (found) return found;
        }
      } catch {}
      return null;
    };
    const fibers = [root[key]];
    for (let n = 0; fibers.length && n < 20000 && left > 0; n++) {
      const fiber = fibers.pop();
      if (!fiber) continue;
      let found = search(fiber.memoizedProps, 5);
      for (let s = fiber.memoizedState, i = 0; !found && s && typeof s === 'object' && i < 40; s = s.next, i++) found = search(s.memoizedState, 7);
      if (found) return found;
      fibers.push(fiber.sibling, fiber.child);
    }
    return null;
  }

  // ---------- SkyShowtime (and Peacock and NOW, which have the same player): the title over the picture comes and goes
  // with the controls. The player keeps all about the video in the address beside it: series, season, episode and name.
  const SKY = /(^|\.)(skyshowtime|peacocktv|nowtv)\.com$/.test(host);
  let skySeen = null; // { id, info }

  function sky() {
    const id = (location.pathname.match(/\/playback\/vod\/[^/]+\/([\w-]+)/) || [])[1];
    if (!id) return null;
    if (skySeen?.id === id && skySeen.info.title) return skySeen.info;
    const box = document.querySelector('[data-testid="pff-metadata"], .playback-metadata__container');
    if (!box) return null;
    const info = skyAsset(box, id.toLowerCase()) || skyShown(box);
    if (info) skySeen = { id, info };
    return info;
  }

  const skyInfo = (series, season, episode, name) => {
    const code = season > 0 && episode > 0 ? `S${season}:E${episode}` : '';
    return series && (code || name) ? { title: clean(`${code} ${name === series ? '' : name}`), artist: series, picture: null } : name || series ? { title: name || series, artist: '', picture: null } : null;
  };

  // From what React keeps for the player.
  function skyAsset(box, id) {
    const key = Object.keys(box).find(k => k.startsWith('__reactFiber'));
    for (let fiber = key && box[key], i = 0; fiber && i < 60; fiber = fiber.return, i++) {
      const props = fiber.memoizedProps;
      const a = (props?.value?.assetData || props?.assetData)?.attributes;
      if (!a || String(a.programmeUuid || '').toLowerCase() !== id) continue; // not the video before this one
      const series = usable(a.seriesName);
      return skyInfo(series, Number(a.seasonNumber), Number(a.episodeNumber), usable(a.episodeName) || usable(a.title) || (series ? '' : usable(a.titleLong)));
    }
    return null;
  }

  // From the text over the picture: the series, and "S1 E3: Name" or "S1 E3" with the name after it.
  function skyShown(box) {
    const lines = [...box.querySelectorAll('*')].filter(el => !el.childElementCount && !inMenu(el)).map(titleText).filter(Boolean);
    const at = lines.findIndex(t => /^[ST]\s*\d{1,3}\s*[:.,]?\s*E\s*\d{1,4}\b/i.test(t));
    if (at < 1) return null; // a film, or no episode: the page's title will do
    const [, season, episode, name] = lines[at].match(/^[ST]\s*(\d{1,3})\s*[:.,]?\s*E\s*(\d{1,4})\s*[:.\-–]?\s*(.*)$/i);
    return skyInfo(lines[0], Number(season), Number(episode), name);
  }

  // ---------- MotoGP: its video player names the feed, e.g. "MOTUL GRAND PRIX OF VALENCIA_MotoGP_SPR" ----------
  const MOTOGP_SESSIONS = {
    SPR: 'Sprint', RAC: 'Race', Q1: 'Qualifying 1', Q2: 'Qualifying 2', Q: 'Qualifying', WUP: 'Warm Up',
    FP1: 'Practice 1', FP2: 'Practice 2', FP3: 'Practice 3', P1: 'Practice 1', P2: 'Practice 2', PR: 'Practice',
  };
  const titleCase = s => s.toLowerCase().replace(/(^|[\s-])\p{L}/gu, c => c.toUpperCase());

  // Placeholders the player sometimes shows instead of a name ("undefined" on the Race Centre's live stream).
  const junk = s => !s || /^(undefined|null|nan|untitled)$/i.test(s);

  // The race centre's own page: the event from its address (".../event/valencia/...") and the session that is on
  // from its schedule ("MotoGP™ · Grand Prix · live"), or else the player's heading ("Grand Prix").
  function motogpPage() {
    const slug = (location.pathname.match(/\/event\/([a-z0-9-]+)\//i) || [])[1];
    if (!slug) return null;
    const event = `${titleCase(slug.replace(/-/g, ' '))} GP`;
    let cls = '', name = '';
    for (const btn of document.querySelectorAll('.race-centre-schedule__session-btn')) {
      if (!/^live$/i.test(clean(btn.querySelector('.race-centre-schedule__schedule-status-text')?.textContent))) continue;
      cls = clean(btn.querySelector('.race-centre-schedule__schedule-category')?.textContent).replace(/™/g, '');
      name = clean(btn.querySelector('.race-centre-schedule__schedule-name')?.textContent);
      break;
    }
    if (junk(name)) name = clean(document.querySelector('.video-player__title')?.textContent);
    if (junk(name)) name = '';
    // MotoGP calls its main race "Grand Prix"; on the dial that is the Race.
    if (/^grand\s+prix$/i.test(name)) name = 'Race';
    let session = name;
    if (session && cls && !/^motogp$/i.test(cls)) session = `${cls} ${session}`; // Moto2 and Moto3 keep their class
    return { title: session ? `${event} - ${session}` : event, artist: '', exact: true };
  }

  function motogp() {
    const feed = clean(document.querySelector('.vjs-controlbar-top-title')?.textContent);
    // The race centre's live player shows "undefined" (or a name without its parts): read the page instead.
    if (junk(feed) || !feed.includes('_')) { const page = motogpPage(); if (page || junk(feed)) return page; }
    const [eventPart, cls = '', code = ''] = feed.split('_').map(clean);
    // Sponsors come before "Grand Prix": "MOTUL GRAND PRIX OF VALENCIA" -> "Valencia GP".
    const m = eventPart.match(/grand\s+prix\s+(?:of\s+)?(?:the\s+)?(.+)$/i) || eventPart.match(/^(.+?)\s+(?:grand\s+prix|gp)\b/i);
    const event = m ? `${titleCase(m[1])} GP` : titleCase(eventPart);
    let session = MOTOGP_SESSIONS[code.toUpperCase()] || (code ? titleCase(code) : '');
    if (cls && !/^motogp$/i.test(cls)) session = clean(`${cls} ${session}`); // Moto2 and Moto3 keep their class
    return { title: session ? `${event} - ${session}` : event, artist: '', exact: true };
  }

  // ---------- TikTok: tells Windows nothing, so Chrome passes on the tab's title ("Collection PC by …", "For You").
  // Every video in a feed or collection sits in its own box with its caption and maker; the box of the video that
  // plays gives the caption (title) and the maker's @name (artist), with "TikTok" as album so the plugin knows the service.
  const TIKTOK = /(^|\.)tiktok\.com$/.test(host);
  const tiktokVideo = () => {
    const all = [...document.querySelectorAll('video')];
    // TikTok loads the next video ahead (paused, a split second in): the one that plays is the one you watch.
    return all.find(v => !v.paused && v.currentTime > 0) || all.find(v => !v.paused) || all.find(v => v.currentTime > 0);
  };
  const DESC = '[data-e2e="video-desc"], [data-e2e="browse-video-desc"], [data-e2e$="-video-desc"]';
  const AUTHOR = '[data-e2e="video-author-uniqueid"], [data-e2e="browse-username"], [data-e2e$="author-uniqueid"], [data-e2e$="-username"]';

  function tiktok(video) {
    // The nearest box around the video that holds a caption, but no other video (so never the next video's caption).
    let box = null;
    for (let el = video.parentElement, i = 0; el && el !== document.body && i < 14; el = el.parentElement, i++) {
      if (el.querySelectorAll('video').length > 1) break;
      if (el.querySelector(DESC) || el.querySelector('a[href^="/@"]')) { box = el; if (el.querySelector(DESC)) break; }
    }
    // A video's own page (also the big player that opens from a collection): one video, its caption anywhere on the page.
    const page = location.pathname.match(/^\/@([^/]+)\/(?:video|photo)\/\d+/);
    const scope = box || (page ? document : null);
    if (!scope) return null;
    const descEl = scope.querySelector(DESC) || (page ? document.querySelector(DESC) : null);
    // The caption without its hashtags and mentions, unless that leaves nothing.
    const full = clean(descEl?.textContent);
    const caption = clean(full.replace(/(^|\s)[#@][^\s#@]+/g, ' ')) || full;
    let maker = clean(scope.querySelector(AUTHOR)?.textContent);
    if (!maker) {
      const link = [...scope.querySelectorAll('a[href^="/@"]')].map(a => a.getAttribute('href').match(/^\/@([^/?#]+)/)?.[1]).find(Boolean);
      // The address only when the video has no box of its own: scrolling on a video's page keeps its address.
      maker = (box ? link : '') || (page ? decodeURIComponent(page[1]) : '') || '';
    }
    maker = maker.replace(/^@/, '');
    if (!caption && !maker) return null;
    // The video's cover: its poster, else the first picture in its box that is not someone's avatar.
    const cover = video.poster || [...(box || document).querySelectorAll('img')].map(i => i.src).find(s => s && !/avt|avatar/i.test(s)) || null;
    return {
      title: (caption.length < 140 ? caption : caption.slice(0, 137).trim() + '…') || (maker ? `@${maker}` : 'TikTok'),
      artist: caption && maker ? `@${maker}` : '',
      album: 'TikTok',
      picture: cover,
    };
  }

  // Schema.org data some sites put in the page (TV episode, movie, sports event).
  function fromJsonLd() {
    for (const script of document.querySelectorAll('script[type="application/ld+json"]')) {
      try {
        for (const d of [].concat(JSON.parse(script.textContent))) {
          const type = String(d['@type'] || '');
          if (/Episode/.test(type)) {
            const series = d.partOfSeries?.name || d.partOfTVSeries?.name || '';
            const season = d.partOfSeason?.seasonNumber, ep = d.episodeNumber;
            return { title: d.name || '', artist: series, album: season && ep ? `S${season}:E${ep}` : '', picture: [].concat(d.image || [])[0]?.url || [].concat(d.image || [])[0] || null };
          }
          if (/Movie|SportsEvent|BroadcastEvent|VideoObject/.test(type) && d.name)
            return { title: d.name, artist: '', picture: [].concat(d.image || d.thumbnailUrl || [])[0]?.url || [].concat(d.image || d.thumbnailUrl || [])[0] || null };
        }
      } catch {}
    }
    return null;
  }

  const meta = name => document.querySelector(`meta[property="${name}"],meta[name="${name}"]`)?.content || '';

  // The site's own report is fine when it names more than the site itself.
  function siteReportsEnough() {
    const m = navigator.mediaSession?.metadata;
    if (!m || m === ours) return false;
    const title = clean(m.title);
    // Not a title at all (left behind by an older version of this script: "Subtitles Cc" / "Entitled").
    if (menuText(title) || menuText(clean(m.artist))) return false;
    const siteName = clean(meta('og:site_name')) || host.replace(/^www\./, '').split('.')[0];
    return title.length > 1 && !new RegExp(`^${siteName.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`, 'i').test(title)
      && title.toLowerCase() !== host && (clean(m.artist).length > 0 || m.artwork.length > 0);
  }

  async function describe(video) {
    // Netflix: only while watching (its home page plays trailers too).
    if (host.endsWith('netflix.com')) return location.pathname.startsWith('/watch') ? netflix() : null;
    if (host.endsWith('motogp.com')) { const feed = motogp(); if (feed) return feed; }
    if (host.endsWith('ziggogo.tv')) { const live = ziggo(); if (live) return { ...live, picture: null }; }
    if (host.endsWith('odido.nl')) { const live = odido(); if (live) return { ...live, picture: null }; }
    if (host.endsWith('disneyplus.com')) { const seen = disney(video); if (seen) return seen; }
    if (HBO) { const seen = hbo(); if (seen) return seen; }
    if (SKY) { const seen = sky(); if (seen) return seen; }
    if (TIKTOK) return tiktok(video); // never the page's title: that names the collection or feed, not the video
    // F1 TV: the page title names race and session ("F1 TV | GP Qatar 2026 - Vrije training 3"); the player's
    // overlay holds menus ("Instellingen", audio languages) that are no title at all.
    if (host === 'f1tv.formula1.com') {
      const t = clean(document.title.replace(/^\s*F1\s*TV\s*[|\-–]\s*/i, ''));
      if (t && !/^F1\s*TV$/i.test(t)) return { title: t, artist: '', exact: true };
    }
    const found = fromOverlay() || nearVideo(video) || fromJsonLd();
    const title = found?.title || usable(meta('og:title')) || usable(document.title);
    if (!title) return null;
    return {
      title,
      artist: found?.artist || '',
      album: found?.album || '',
      picture: found?.picture || meta('og:image') || null,
    };
  }

  async function update() {
    if (!('mediaSession' in navigator)) return;
    const video = TIKTOK ? tiktokVideo() : [...document.querySelectorAll('video')].find(v => v.currentTime > 0 || !v.paused);
    if (!video) { shown = ''; return; }
    // Other sites keep their own report when it is good enough; motorsport is always combined (see below).
    // Ziggo GO reports only its own name ("Ziggo GO"), with its logo: never enough.
    // Disney+ reports "Bones | Disney+" with a video of endless length: never enough either.
    // HBO Max reports translated names without the episode's number: only enough when its page tells no more.
    if (!MOTORSPORT && !(HBO && hbo()) && !(SKY && sky()) && !host.endsWith('ziggogo.tv') && !host.endsWith('disneyplus.com') && siteReportsEnough()) return;
    const info = await describe(video);
    if (!info) return;
    if (MOTORSPORT && !info.exact) {
      // The plugin turns the text into the event (top), the session (below) and the country's flag; here the
      // page's titles are combined so both parts are in it, e.g. "Spanish Grand Prix" + "Race".
      const own = navigator.mediaSession.metadata && navigator.mediaSession.metadata !== ours ? clean(navigator.mediaSession.metadata.title) : '';
      info.title = [...new Set([info.artist, info.title, own, usable(document.title)].filter(s => s && !junk(s)))].join(' - ');
      info.artist = '';
      info.album = '';
    }
    // The real timeline, where the video's own has no end (Disney+): Chrome passes it on to Windows instead.
    if (info.length > 0) {
      try { navigator.mediaSession.setPositionState({ duration: info.length, position: info.position, playbackRate: video.playbackRate || 1 }); } catch {}
    }
    delete info.length; delete info.position;
    const key = JSON.stringify(info);
    if (key === shown && navigator.mediaSession.metadata === ours) return;
    shown = key;
    ours = new MediaMetadata({
      title: info.title,
      artist: info.artist || '',
      album: info.album || '',
      artwork: info.picture ? [{ src: info.picture }] : [],
    });
    navigator.mediaSession.metadata = ours;
  }

  // ---------- Next / previous: most of these sites ignore the media keys, so press their own buttons ----------
  // "Next" (the dial's double click) skips the intro, recap or credits when the site offers that, and otherwise goes
  // to the next episode. "Previous" starts the episode over. Sites name their buttons differently, so known
  // selectors come first and the button's text or label is the fallback.
  const SKIP_SELECTORS = [
    '[data-uia="player-skip-intro"]', '[data-uia="player-skip-recap"]', '[data-uia="player-skip-preplay"]', // Netflix
    '.atvwebplayersdk-skipelement-button',                                                                 // Prime Video
    '[data-testid="player-ux-skip-button"]',                                                               // HBO Max
    '.skip__button', '[data-testid="skip-intro-button"]', 'skip-overlay >>> button',                           // Disney+
    '.skip-button',                                                                                        // Paramount+ and others
  ];
  const NEXT_SELECTORS = [
    '[data-uia="next-episode-seamless-button"]', '[data-uia="next-episode-seamless-button-draining"]', '[data-uia="control-next"]', // Netflix
    '.atvwebplayersdk-nextupcard-button', '.atvwebplayersdk-nexttitle-button',                             // Prime Video
    '[data-testid="player-ux-up-next-button"]', '[data-testid="player-ux-next-episode-button"]',           // HBO Max
    '[data-testid="up-next-play-button"]', '[data-testid="next-episode-button"]', 'play-next >>> button',      // Disney+
    '.controls-bottom-btn.btn-next',                                                                       // Paramount+
  ];
  const SKIP_TEXT = /skip|overslaan|überspringen|passer/i;
  const NOT_SKIP = /\d+\s*(s|sec|seconds?|seconden|sekunden)\b|forward|backward|rewind|vooruit|terug|zurück/i;
  const NEXT_TEXT = /next episode|volgende aflevering|nächste folge|épisode suivant|play next|next up/i;

  const label = el => clean(el.getAttribute('aria-label') || el.textContent || el.getAttribute('title') || '');
  // Usable: on screen and not switched off. Paramount+ keeps a disabled, see-through "Skip" button in its player
  // all the time, so disabled and fully transparent buttons do not count.
  const visible = el => {
    const r = el.getBoundingClientRect();
    if (r.width <= 0 || r.height <= 0 || el.disabled || el.getAttribute('aria-disabled') === 'true') return false;
    if (/(^|[\s_-])disabled\b/i.test(typeof el.className === 'string' ? el.className : '')) return false;
    const css = getComputedStyle(el);
    return css.visibility !== 'hidden' && parseFloat(css.opacity) > 0.05;
  };

  function findButton(selectors, text, not) {
    for (const s of selectors) {
      const el = deepAll(s).find(visible);
      if (el) return el;
    }
    return deepAll('button, [role="button"]')
      .find(el => visible(el) && text.test(label(el)) && !(not && not.test(label(el)))) || null;
  }

  // Player controls only exist while the mouse moves over the video; a fake move brings them up.
  function revealControls(video) {
    const r = video.getBoundingClientRect();
    const init = { bubbles: true, composed: true, clientX: r.left + r.width / 2, clientY: r.top + r.height / 2 };
    const targets = [];
    for (let el = video; el && el !== document.body; el = el.parentElement) targets.push(el);
    targets.push(...deepAll('pointer-actions')); // Disney+ listens there
    for (const el of targets) {
      el.dispatchEvent(new PointerEvent('pointermove', init));
      el.dispatchEvent(new MouseEvent('mousemove', init));
    }
  }

  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const playing = () => [...document.querySelectorAll('video')].find(v => v.currentTime > 0 || !v.paused);

  // Netflix without a visible button: the next episode from its own episode list.
  function netflixNextId() {
    const id = (location.pathname.match(/^\/watch\/(\d+)/) || [])[1];
    if (!id) return null;
    let video = null;
    try { video = Object.values(netflix_state() || {}).find(m => m?._metadata?.video?.seasons)?._metadata.video; } catch {}
    video = video || netflixCache.get(id);
    if (!video || !Array.isArray(video.seasons)) return null;
    const episodes = video.seasons.flatMap(s => s.episodes || []);
    const current = String(video.currentEpisode || id);
    const i = episodes.findIndex(ep => String(ep.id) === current || String(ep.episodeId) === current);
    const next = i >= 0 ? episodes[i + 1] : null;
    return next ? String(next.id || next.episodeId) : null;
  }

  function netflixPlayer() {
    try {
      const vp = window.netflix.appContext.state.playerApp.getAPI().videoPlayer;
      return vp.getVideoPlayerBySessionId(vp.getAllPlayerSessionIds()[0]);
    } catch { return null; }
  }

  // TikTok: next and previous are the next and previous video, with its own arrows (feed and big player).
  function tiktokStep(forward) {
    const sel = forward
      ? '[data-e2e="feed-navigation-next"], [data-e2e="arrow-right"], [data-e2e="browse-arrow-right"]'
      : '[data-e2e="feed-navigation-prev"], [data-e2e="arrow-left"], [data-e2e="browse-arrow-left"]';
    const el = [...document.querySelectorAll(sel)].find(visible);
    if (el) { el.click(); return true; }
    const key = forward ? 'ArrowDown' : 'ArrowUp';
    document.dispatchEvent(new KeyboardEvent('keydown', { key, code: key, bubbles: true }));
    return true;
  }

  let busy = false;
  async function next() {
    if (TIKTOK) { tiktokStep(true); return; }
    if (busy) return;
    busy = true;
    try {
      const video = playing();
      let el = findButton(SKIP_SELECTORS, SKIP_TEXT, NOT_SKIP) || findButton(NEXT_SELECTORS, NEXT_TEXT);
      if (!el && video) {
        revealControls(video);
        await sleep(350);
        el = findButton(SKIP_SELECTORS, SKIP_TEXT, NOT_SKIP) || findButton(NEXT_SELECTORS, NEXT_TEXT);
      }
      if (el) { el.click(); return; }
      if (host.endsWith('netflix.com')) {
        const id = netflixNextId();
        if (id) location.assign(`/watch/${id}`);
      }
    } finally { busy = false; }
  }

  function previous() {
    if (TIKTOK) { tiktokStep(false); return; }
    const video = playing();
    if (!video) return;
    const nf = host.endsWith('netflix.com') && netflixPlayer();
    if (nf) nf.seek(0); // Netflix refuses a direct change of the video's time
    else video.currentTime = 0;
  }

  // ---------- Back to the big player ----------
  // Paramount+ (and some others) shrink the video into a mini player with "Jump to Video" once you look elsewhere.
  // Whatever the dial does (play, fullscreen, bringing the window or tab back), the video should be big again.
  const RETURN_SELECTORS = ['.pause-panel-return-button', '.mini-player-jump-to-video'];
  const RETURN_TEXT = /^(click to )?(return|jump|back|go back) to (the )?video$|^terug naar (de )?video$/i;

  function returnToVideo() {
    if (document.hidden) return;
    let el = null;
    for (const s of RETURN_SELECTORS) el = el || [...document.querySelectorAll(s)].find(visible);
    el = el || [...document.querySelectorAll('button, [role="button"], a, div, span')]
      .find(e => e.children.length <= 3 && RETURN_TEXT.test(clean(e.innerText || e.getAttribute('aria-label') || '')) && visible(e));
    if (el) el.click();
  }
  const returnSoon = () => { returnToVideo(); setTimeout(returnToVideo, 400); };

  if (!MOTORSPORT) {
    document.addEventListener('visibilitychange', returnSoon);
    window.addEventListener('focus', returnSoon);
    document.addEventListener('fullscreenchange', returnSoon);
    document.addEventListener('play', returnSoon, true); // media events do not bubble, so listen while capturing
  }

  // ---------- Sound on when a stream starts muted ----------
  // F1 TV, MotoGP and others start their player muted. Chrome only tells Windows (and so the dial) about video that
  // plays with sound, so a muted stream stays invisible. Once per video, in its first seconds, the sound goes on;
  // muting it yourself later stays as it is. Should Chrome refuse sound (the video pauses), it goes back to muted.
  const unmuted = new WeakMap(); // video -> the source it was handled for

  function soundOn() {
    if (!MOTORSPORT) return; // only the race sites; elsewhere a muted video is often a trailer on a home page
    for (const video of document.querySelectorAll('video')) {
      if (video.paused || video.currentTime <= 0 || video.currentTime > 15) continue;
      const src = video.currentSrc || video.src || 'stream';
      if (unmuted.get(video) === src) continue;
      unmuted.set(video, src);
      if (!video.muted && video.volume > 0) continue;
      video.muted = false;
      if (video.volume === 0) video.volume = 1;
      setTimeout(() => {
        if (video.paused) { video.muted = true; video.play().catch(() => {}); } // Chrome did not allow sound
      }, 500);
    }
  }

  // ---------- The Stream Deck's own keys ----------
  // Chrome tells Windows nothing about muted video, so for a stream that started muted the dial presses one of these
  // keys in its window instead: Ctrl+Alt+Shift+M = sound on/off, Ctrl+Alt+Shift+K = pause/play. A key press counts
  // as using the page, so Chrome allows the sound.
  const mainVideo = () => playing() || [...document.querySelectorAll('video')]
    .sort((a, b) => b.clientWidth * b.clientHeight - a.clientWidth * a.clientHeight)[0];

  // ---------- Fullscreen (Ctrl+Alt+Shift+F) ----------
  // Sites differ in their fullscreen key (F, double click, only a button), so the dial's Fullscreen presses this key and
  // the site's own fullscreen button is pressed here: the site then shows its full player (titles, controls). Without
  // such a button, the video's player box goes fullscreen itself. Buttons in a player's shadow DOM (Disney+) count too.
  const FULLSCREEN_SELECTORS = [
    '.ytp-fullscreen-button',                                     // YouTube
    '[data-uia="control-fullscreen-enter"]',                      // Netflix
    '.atvwebplayersdk-fullscreen-button',                         // Prime Video
    '[data-testid="player-ux-fullscreen-button"]',                // HBO Max
    'toggle-fullscreen >>> button', '.fullscreen-icon',               // Disney+
    '.controls-fullscreen-btn', '.btn-fullscreen',                // Paramount+ and others
    '.vjs-fullscreen-control',                                    // Video.js (MotoGP, WEC, …)
    '.bmpui-ui-fullscreentogglebutton',                           // Bitmovin (F1 TV, Viaplay, …)
  ];
  const FULLSCREEN_TEXT = /^(enter )?full\s?-?screen|^volledig scherm|^schermvullend|^vollbild|^plein [ée]cran|^pantalla completa/i;
  const NOT_FULLSCREEN = /exit|leave|sluit|verlaat|afsluiten|beenden|quitter|salir/i;

  // A known player's button also counts while its controls are faded out (still in the page, just see-through).
  const present = el => el.isConnected && !el.disabled && el.getAttribute('aria-disabled') !== 'true';

  function fullscreenButton() {
    for (const s of FULLSCREEN_SELECTORS) {
      const el = deepAll(s).find(present);
      if (el) return el;
    }
    return deepAll('button, [role="button"]')
      .find(el => visible(el) && FULLSCREEN_TEXT.test(label(el)) && !NOT_FULLSCREEN.test(label(el))) || null;
  }

  // The video's player: the largest box around the video that is still about the video's size.
  function playerBox(video) {
    const r = video.getBoundingClientRect();
    let box = video;
    for (let el = video.parentElement; el && el !== document.body && el !== document.documentElement; el = el.parentElement) {
      const b = el.getBoundingClientRect();
      if (b.width > r.width * 1.15 + 40 || b.height > r.height * 1.15 + 40) break;
      box = el;
    }
    return box;
  }

  async function toggleFullscreen() {
    if (document.fullscreenElement) { document.exitFullscreen().catch(() => {}); return; }
    const video = mainVideo();
    let el = fullscreenButton();
    // Players that remove their controls while hidden (Disney+): bring them up and take the button as soon as it is there.
    if (!el && video) {
      revealControls(video);
      for (let i = 0; i < 8 && !el; i++) { await sleep(50); el = fullscreenButton(); }
    }
    if (el) {
      const entered = new Promise(resolve => {
        document.addEventListener('fullscreenchange', resolve, { once: true });
        setTimeout(resolve, 900); // some players take a while; asking again too soon would turn it off
      });
      el.click();
      await entered;
      if (document.fullscreenElement) return;
    }
    if (video) playerBox(video).requestFullscreen().catch(() => {});
  }

  // Letting go of these keys is not for the site either: a player that listens to that would switch once more.
  window.addEventListener('keyup', e => {
    if (e.ctrlKey && e.altKey && e.shiftKey && ['KeyF', 'KeyM', 'KeyK'].includes(e.code)) { e.preventDefault(); e.stopImmediatePropagation(); }
  }, true);

  window.addEventListener('keydown', e => {
    if (!(e.ctrlKey && e.altKey && e.shiftKey) || e.code !== 'KeyF' || window !== window.top) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    toggleFullscreen().catch(() => {});
  }, true);

  window.addEventListener('keydown', e => {
    if (!(e.ctrlKey && e.altKey && e.shiftKey) || (e.code !== 'KeyM' && e.code !== 'KeyK')) return;
    const video = mainVideo();
    if (!video) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    if (e.code === 'KeyM') {
      const on = video.muted || video.volume === 0;
      video.muted = !on;
      if (on && video.volume === 0) video.volume = 1;
      if (on && video.paused) video.play().catch(() => {});
    } else if (video.paused) video.play().catch(() => {});
    else video.pause();
  }, true);

  function claimButtons() {
    if (MOTORSPORT || !('mediaSession' in navigator)) return; // live races have no next episode
    try {
      navigator.mediaSession.setActionHandler('nexttrack', () => { returnSoon(); next().catch(() => {}); });
      navigator.mediaSession.setActionHandler('previoustrack', () => { returnSoon(); previous(); });
      // Disney+: a jump on the dial's timeline is in the episode's time, the video counts its own. The video only holds
      // the part around where you are (Disney+ loads a new part for a bigger jump), so a jump outside it is left out.
      if (host.endsWith('disneyplus.com'))
        navigator.mediaSession.setActionHandler('seekto', d => {
          const video = mainVideo();
          if (!video || disneySeen?.offset == null || disneySeen.page !== location.pathname) return;
          const to = d.seekTime - disneySeen.offset;
          for (let i = 0; i < video.seekable.length; i++)
            if (to >= video.seekable.start(i) && to <= video.seekable.end(i)) { video.currentTime = to; return; }
        });
    } catch {}
  }

  // Next and previous from the Stream Deck for the video of this page, also when Chrome gives its buttons to another one.
  document.addEventListener('sd-video-skip', e => {
    if (MOTORSPORT) return;
    returnSoon();
    const jump = /^jump:(-?\d+)$/.exec(e.detail);
    if (jump) { const p = netflixPlayer(); if (p) p.seek(Math.max(0, p.getCurrentTime() + jump[1] * 1000)); return; }
    if (e.detail === 'next') next().catch(() => {}); else previous();
  });

  // These sites change pages without reloading (and play the next episode by themselves), so check now and then.
  // The buttons are claimed again each time, because a site may set its own (empty) handlers later.
  // A playing video never needs the "return to the video" panel (Paramount+ shows an advert over a paused video and
  // keeps it up after playing again), so it is clicked away whenever the video plays.
  setInterval(() => {
    claimButtons();
    if (!MOTORSPORT && playing() && !playing().paused) returnToVideo();
    soundOn();
    update().catch(() => {});
  }, 1000);
  document.documentElement.dataset.streamDeckNowPlaying = '1.13.1'; // to check which version runs in a tab
})();
