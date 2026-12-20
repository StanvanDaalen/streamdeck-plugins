// The dial's "Side Video" gesture. Side Video is a separate Chrome extension that puts a fullscreen video on one side of
// an ultrawide monitor, with a button of its own in the player. The dial presses Ctrl+Alt+Shift+V in the video's window
// and this presses that button. A key press counts as using the page, so Chrome allows fullscreen.
(() => {
  if (window !== window.top) return;
  // The last one: after an update of Side Video, a page that was open keeps the old button, which does nothing any
  // more, and the new one comes right before the player's fullscreen button. Looking inside every shadow root is slow on
  // large pages, so only where the player has one.
  const findAll = (selector, root = document, out = []) => {
    out.push(...root.querySelectorAll(selector));
    if (location.host.endsWith('disneyplus.com'))
      for (const host of root.querySelectorAll('*')) if (host.shadowRoot) findAll(selector, host.shadowRoot, out);
    return out;
  };
  const last = selector => findAll(selector).pop();

  window.addEventListener('keydown', async e => {
    if (!e.isTrusted || e.repeat || !(e.ctrlKey && e.altKey && e.shiftKey) || e.code !== 'KeyV') return;
    e.preventDefault();
    e.stopImmediatePropagation();
    let button = last('.side-video-button');
    // Some players only have their buttons while the mouse moves; Side Video then adds its own a moment later.
    for (let i = 0; i < 15 && !button; i++) {
      const video = findAll('video').sort((a, b) => b.clientWidth - a.clientWidth)[0];
      if (video && i % 5 === 0) {
        const r = video.getBoundingClientRect();
        video.dispatchEvent(new MouseEvent('mousemove', { bubbles: true, composed: true, clientX: r.x + r.width / 2 + i, clientY: r.y + r.height / 2 }));
      }
      await new Promise(r => setTimeout(r, 100));
      button = last('.side-video-button');
    }
    button?.click();
  }, true);
})();
