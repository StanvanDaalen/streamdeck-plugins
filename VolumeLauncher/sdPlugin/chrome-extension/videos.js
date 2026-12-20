// Tells the Stream Deck plugin which video is open in this page and whether it plays. Chrome passes only one video on to
// Windows, and not always the one that plays; with this the dial shows and controls the right one.
(() => {
  if (self.streamDeckVideos) return;
  self.streamDeckVideos = true;
  const YOUTUBE = /(^|\.)youtube(-nocookie)?\.com$/.test(location.hostname);
  // Their video counts its own time, not the episode's; and Netflix refuses a jump from outside its player.
  const OWN_TIME = /(^|\.)disneyplus\.com$/.test(location.hostname), NO_SEEK = /(^|\.)netflix\.com$/.test(location.hostname);
  const clean = s => (s || '').replace(/\s+/g, ' ').trim();

  let current = null;
  let used = 0, stopped = 0; // when you last started or clicked this video, and when it last played
  let playing = false;
  let sent = '', sentAt = 0;

  function pick() {
    if (YOUTUBE) {
      // The player itself, never the previews on the home page. Off the watch page only the mini player counts.
      const v = document.querySelector('#movie_player video');
      return v && (v.currentSrc || v.src) && (/^\/(watch|live|embed)\b/.test(location.pathname) || !v.paused) ? v : null;
    }
    const area = v => { const r = v.getBoundingClientRect(); return r.width * r.height; };
    const all = [...document.querySelectorAll('video')].filter(v => v.readyState > 0 && !v.loop);
    if (current && all.includes(current) && (!current.paused || all.every(v => v.paused))) return current;
    // Trailers and adverts are short; once the page has a video, whatever plays there belongs to it.
    const real = all.filter(v => current || v.duration > 60);
    return real.sort((a, b) => a.paused - b.paused || area(b) - area(a))[0] || null;
  }

  function describe(v) {
    const m = navigator.mediaSession?.metadata;
    let title = clean(m?.title) || clean(document.title);
    if (YOUTUBE && !m?.title) title = title.replace(/^\(\d+\)\s*/, '').replace(/\s*- YouTube$/, '');
    const id = YOUTUBE ? new URLSearchParams(location.search).get('v') || (location.pathname.match(/^\/(?:live|embed)\/([\w-]{11})/) || [])[1] || '' : '';
    const art = m?.artwork?.length ? m.artwork[m.artwork.length - 1].src : '';
    return {
      host: location.hostname, title, artist: clean(m?.artist), album: clean(m?.album), id, art: /^https:/.test(art) ? art : '',
      page: window === window.top ? clean(document.title) : '', playing, muted: v.muted || v.volume === 0, used, stopped,
      duration: !OWN_TIME && Number.isFinite(v.duration) ? Math.round(v.duration) : 0, rate: v.paused ? 0 : v.playbackRate, canSeek: !NO_SEEK && !OWN_TIME,
      live: v.duration === Infinity || (YOUTUBE && !!document.querySelector('#movie_player .ytp-live')),
    };
  }

  const alive = () => { try { return !!chrome.runtime?.id; } catch { return false; } };

  function report(force) {
    if (!alive()) { clearInterval(timer); return; } // the extension was reloaded: its new script took over
    const v = pick(), now = Date.now(), was = playing;
    playing = !!v && !v.paused && !v.ended;
    // The next episode or an advert starts by itself: only after a real pause it is you who started it.
    if (playing && !was && now - stopped > 15000) used = now;
    if (v && !playing && (was || (!stopped && v.played.length))) stopped = now;
    current = v;
    const stream = v ? describe(v) : null, json = JSON.stringify(stream);
    if (!force && json === sent && (!stream || now - sentAt < 15000)) return; // now and then also without news
    if (!stream && !sent) return;
    sent = stream ? json : ''; sentAt = now;
    if (stream) stream.position = OWN_TIME ? 0 : v.currentTime; // runs on by itself, so no news
    try { chrome.runtime.sendMessage({ stream }).catch(() => {}); } catch {}
  }

  for (const type of ['play', 'playing', 'pause', 'ended', 'volumechange', 'loadedmetadata', 'emptied', 'seeked', 'ratechange'])
    document.addEventListener(type, e => report(e.target === current && (type === 'seeked' || type === 'playing')), true);
  for (const type of ['pointerdown', 'keydown'])
    addEventListener(type, e => { if (e.isTrusted && Date.now() - used > 2000) { used = Date.now(); report(); } }, true);
  addEventListener('pagehide', () => { try { chrome.runtime.sendMessage({ stream: null }).catch(() => {}); } catch {} sent = ''; });
  addEventListener('pageshow', e => { if (e.persisted) report(true); });

  chrome.runtime.onMessage.addListener(m => {
    if (m.report) { report(true); return; }
    const v = current;
    if (!v) return;
    if (m.seek !== undefined) v.currentTime = m.seek;
    if (m.skip && !YOUTUBE) document.dispatchEvent(new CustomEvent('sd-video-skip', { detail: m.skip })); // nowplaying.js
    else if (m.skip === 'next') document.querySelector('#movie_player .ytp-next-button')?.click();
    else if (m.skip) v.currentTime = 0;
    if (m.play === true) v.play().catch(() => {});
    if (m.play === false) v.pause();
    report();
  });

  const timer = setInterval(report, 1000);
  report();
})();
