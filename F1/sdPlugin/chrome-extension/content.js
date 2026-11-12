// Reports the main video of this page (or frame) to the plugin and carries out its commands.
(() => {
  if (window.__streamDeckRacing) return;
  window.__streamDeckRacing = true;
  const FILL = 'stream-deck-racing-fill';
  let filled = null;
  let reported = false;

  function mainVideo() {
    const all = [...document.querySelectorAll('video')].filter(v => v.readyState > 0 || v.currentSrc);
    all.sort((a, b) => b.clientWidth * b.clientHeight - a.clientWidth * a.clientHeight);
    return all[0] || null;
  }

  function seekableEnd(v) {
    const s = v.seekable;
    return s && s.length ? s.end(s.length - 1) : null;
  }

  // Live streams have no end (duration Infinity); how far behind live is the distance to the seekable end.
  function report() {
    const v = mainVideo();
    if (!v) {
      if (reported) { chrome.runtime.sendMessage({ type: 'gone' }).catch(() => {}); reported = false; }
      return;
    }
    const end = seekableEnd(v);
    const live = !isFinite(v.duration);
    reported = true;
    chrome.runtime.sendMessage({
      type: 'video',
      url: location.href,
      title: document.title,
      paused: v.paused,
      muted: v.muted,
      volume: v.volume,
      live,
      behind: live && end != null ? Math.max(0, end - v.currentTime) : null,
      fullscreen: filled === v || !!document.fullscreenElement,
    }).catch(() => {});
  }

  function fill(v, on) {
    if (!document.getElementById(FILL)) {
      const style = document.createElement('style');
      style.id = FILL;
      style.textContent = `video.${FILL}{position:fixed!important;inset:0!important;width:100vw!important;height:100vh!important;` +
        `max-width:none!important;max-height:none!important;z-index:2147483647!important;background:#000!important;object-fit:contain!important}`;
      document.documentElement.appendChild(style);
    }
    if (filled && filled !== v) filled.classList.remove(FILL);
    v.classList.toggle(FILL, on);
    filled = on ? v : null;
  }

  chrome.runtime.onMessage.addListener(cmd => {
    const v = mainVideo();
    if (!v) return;
    switch (cmd.cmd) {
      case 'play': v.play().catch(() => {}); break;
      case 'pause': v.pause(); break;
      case 'volume': v.volume = Math.min(1, Math.max(0, cmd.value)); if (v.volume > 0) v.muted = false; break;
      case 'mute': v.muted = !!cmd.value; break;
      case 'seek': v.currentTime = Math.max(0, v.currentTime + cmd.value); break;
      case 'live': { const end = seekableEnd(v); if (end != null) v.currentTime = Math.max(0, end - 1); v.play().catch(() => {}); break; }
      case 'fullscreen': fill(v, !!cmd.value); break;
    }
    setTimeout(report, 100);
  });

  setInterval(report, 1000);
  report();
})();
