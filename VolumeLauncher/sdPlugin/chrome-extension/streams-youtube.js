// YouTube's own player answers streams.js here, because only a script of the page itself can reach it. Volume and mute
// go through the player, so its slider is right and the next video keeps them.
(() => {
  window.__sdStreams?.abort?.(); // the extension was reloaded: this script takes over
  const mine = window.__sdStreams = new AbortController();
  document.addEventListener('sd-stream-do', e => {
    const p = document.getElementById('movie_player');
    if (!p?.setVolume || !p.isMuted) return;
    let c = {};
    try { c = JSON.parse(e.detail); } catch {}
    if (typeof c.volume === 'number') p.setVolume(Math.min(100, Math.max(0, c.volume)));
    if (c.muted === true) p.mute();
    if (c.muted === false) p.unMute();
    if (typeof c.seek === 'number') p.seekTo(c.seek, true);
    const live = !!p.getVideoData?.()?.isLive && !!p.seekToLiveHead;
    if (c.live && live) { p.seekToLiveHead(); p.playVideo(); }
    const volume = Math.round(typeof c.volume === 'number' ? c.volume : p.getVolume());
    document.dispatchEvent(new CustomEvent('sd-stream-state', { detail: JSON.stringify({ volume, muted: c.muted ?? p.isMuted(), live }) }));
  }, { signal: mine.signal });
  document.addEventListener('sd-stream-skip', e => {
    const p = document.getElementById('movie_player');
    if (e.detail === 'next') p?.nextVideo?.(); else p?.previousVideo?.();
  }, { signal: mine.signal });
})();
