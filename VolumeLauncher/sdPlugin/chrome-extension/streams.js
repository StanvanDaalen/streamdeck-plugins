// Stream Deck streams: tells the plugin which video plays in this page and gives that one video its own volume and
// mute. Windows has one volume for the whole browser; this works per video. Runs beside the page's own scripts;
// YouTube's volume goes through its own player (streams-youtube.js), so its volume slider stays right.
(() => {
  const YOUTUBE = /(^|\.)youtube(-nocookie)?\.com$/.test(location.hostname);
  const RACES = /(^|\.)(f1tv\.formula1\.com|motogp\.com|fiawec\.(tv|com))$/.test(location.hostname);
  // Their video counts its own time, not the episode's; and Netflix refuses a jump from outside its player.
  const OWN_TIME = /(^|\.)disneyplus\.com$/.test(location.hostname), NO_SEEK = /(^|\.)netflix\.com$/.test(location.hostname);
  const clean = s => (s || '').replace(/\s+/g, ' ').trim();

  let current = null;  // the video shown on the Stream Deck
  let wanted = null;   // what the Stream Deck or you chose last: a new video element (after an advert) gets it too
  let blocked = false; // Chrome refused sound: the page was never clicked
  let refused = null;  // waits to see whether Chrome does
  let sent = '', sentAt = 0;

  const watchPage = () => /^\/(watch|live|embed)\b/.test(location.pathname);

  function pick() {
    if (YOUTUBE) {
      // The player itself, never the previews on the home page. Off the watch page only the mini player counts.
      const v = document.querySelector('#movie_player video');
      return v && (v.currentSrc || v.src) && (watchPage() || !v.paused) ? v : null;
    }
    const area = v => { const r = v.getBoundingClientRect(); return r.width * r.height; };
    const all = [...document.querySelectorAll('video')].filter(v => v.readyState > 0 && !v.loop);
    if (current && all.includes(current) && (!current.paused || all.every(v => v.paused))) return current;
    // Trailers and adverts are short; once the page has a stream, whatever plays there belongs to it.
    const real = all.filter(v => current || v.duration > 60);
    return real.sort((a, b) => (b.paused ? 0 : 1) - (a.paused ? 0 : 1) || area(b) - area(a))[0] || null;
  }

  // ---------- volume ----------
  function player(cmd) { // YouTube's own player; null when it does not answer
    let answer = null;
    const on = e => { try { answer = JSON.parse(e.detail); } catch {} };
    document.addEventListener('sd-stream-state', on, { once: true });
    document.dispatchEvent(new CustomEvent('sd-stream-do', { detail: JSON.stringify(cmd) }));
    document.removeEventListener('sd-stream-state', on);
    return answer;
  }

  const level = v => (YOUTUBE && player({})) || { volume: Math.round(v.volume * 100), muted: v.muted, live: v.duration === Infinity };

  function setLevel(v, { volume, muted }) {
    if (YOUTUBE && player({ volume, muted })) return;
    if (volume !== undefined) v.volume = Math.min(1, Math.max(0, volume / 100));
    if (muted !== undefined) v.muted = muted;
  }

  function set(v, cmd) {
    const playing = !v.paused;
    wanted = { ...level(v), ...cmd };
    setLevel(v, cmd);
    if (cmd.muted !== false) { if (cmd.muted) blocked = false; return; }
    blocked = false;
    // Chrome pauses a video that gets sound on a page nobody ever clicked: then it plays on without sound.
    clearTimeout(refused);
    if (playing) refused = setTimeout(() => {
      if (!v.paused || navigator.userActivation?.hasBeenActive) return;
      blocked = true;
      wanted.muted = true;
      setLevel(v, { muted: true });
      v.play().catch(() => {});
      report();
    }, 300);
  }

  // ---------- what plays ----------
  function describe(v) {
    const m = navigator.mediaSession?.metadata;
    let title = clean(m?.title) || clean(document.title);
    if (YOUTUBE && !m?.title) title = title.replace(/^\(\d+\)\s*/, '').replace(/\s*- YouTube$/, '');
    const q = new URLSearchParams(location.search).get('v');
    const id = YOUTUBE ? q || (location.pathname.match(/^\/(?:live|embed)\/([\w-]{11})/) || [])[1] || '' : '';
    const art = m?.artwork?.length ? m.artwork[m.artwork.length - 1].src : '';
    const { volume, muted, live } = level(v);
    return {
      host: location.hostname, title, artist: clean(m?.artist), album: clean(m?.album), id,
      art: /^https:/.test(art) ? art : '',
      playing: !v.paused && !v.ended, volume, muted: muted || volume === 0, blocked,
      duration: !OWN_TIME && Number.isFinite(v.duration) ? Math.round(v.duration) : 0, rate: v.paused ? 0 : v.playbackRate, canSeek: !NO_SEEK,
      canLive: live, live: live || RACES || (YOUTUBE && !!document.querySelector('#movie_player .ytp-live')),
    };
  }

  const alive = () => { try { return !!chrome.runtime?.id; } catch { return false; } };

  function report(force) {
    if (!alive()) { clearInterval(timer); return; } // the extension was reloaded: its new script took over
    const v = pick();
    if (v && v !== current) {
      if (wanted && !YOUTUBE) setLevel(v, wanted);
    }
    current = v;
    const stream = v ? describe(v) : null, json = JSON.stringify(stream), now = Date.now();
    // Now and then also without news: the plugin drops a stream it no longer hears.
    if (!force && json === sent && (!stream || now - sentAt < 15000)) return;
    if (!stream && !sent) return;
    sent = json; sentAt = now;
    if (stream) stream.position = OWN_TIME ? 0 : v.currentTime; // runs on by itself, so no news
    try { chrome.runtime.sendMessage({ stream }).catch(() => {}); } catch {}
  }

  for (const e of ['play', 'playing', 'pause', 'ended', 'volumechange', 'loadedmetadata', 'emptied', 'seeked', 'ratechange'])
    document.addEventListener(e, ev => {
      if (e === 'volumechange' && wanted && ev.target === current) wanted = level(current); // changed in the page
      report(ev.target === current && (e === 'seeked' || e === 'playing'));
    }, true);
  addEventListener('pagehide', () => { try { chrome.runtime.sendMessage({ stream: null }).catch(() => {}); } catch {} sent = ''; });
  addEventListener('pageshow', e => { if (e.persisted) report(true); });

  chrome.runtime.onMessage.addListener(m => {
    if (m.report) { report(true); return; }
    const v = current;
    if (!v) return;
    if (m.volume !== undefined || m.muted !== undefined) {
      const cmd = {};
      if (m.volume !== undefined) cmd.volume = m.volume;
      if (m.muted !== undefined) cmd.muted = m.muted;
      set(v, cmd);
    }
    // Only for what is live now: at the end of a replay you would see how the race ended.
    if (m.live && !(YOUTUBE && player({ live: true })) && v.duration === Infinity && v.seekable.length) {
      v.currentTime = Math.max(v.seekable.start(0), v.seekable.end(v.seekable.length - 1) - 4);
      v.play().catch(() => {});
    }
    if (m.seek !== undefined && !(YOUTUBE && player({ seek: m.seek }))) v.currentTime = m.seek;
    if (m.skip) document.dispatchEvent(new CustomEvent('sd-stream-skip', { detail: m.skip })); // the page's own next or previous
    if (m.play === true) v.play().catch(() => {});
    if (m.play === false) { clearTimeout(refused); v.pause(); }
    report();
  });

  const timer = setInterval(report, 1000);
  report();
})();
