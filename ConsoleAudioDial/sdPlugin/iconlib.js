// Stream Deck's icon library (icons.html) in a pop-up, or inside the menu when pop-ups are blocked.
// Needs an element with id "libPanel" and a plugin that answers { iconLib: true } with { iconLibrary: [...] }.
const IconLib = (() => {
  let packs = null, label = '', onPick = null, win = null, source = null, timer = 0;
  const panel = () => document.getElementById('libPanel');
  function deliver() { if (source && packs) source.postMessage({ type: 'packs', packs, label }, '*'); }
  function close() {
    clearTimeout(timer);
    try { if (win) win.close(); } catch {}
    win = source = null;
    const p = panel();
    if (p) { p.innerHTML = ''; p.classList.add('hide'); }
  }
  function open(send, forLabel, pick) {
    close();
    label = forLabel; onPick = pick;
    if (!packs) send({ iconLib: true });
    try { win = window.open('icons.html', 'iconLibrary', 'width=640,height=720'); } catch { win = null; }
    // No answer from a pop-up means it was blocked: show the same page inside the menu instead.
    timer = setTimeout(() => {
      if (source) return;
      panel().innerHTML = '<iframe src="icons.html"></iframe>';
      panel().classList.remove('hide');
    }, 1500);
  }
  window.addEventListener('message', e => {
    const d = e.data || {};
    if (d.type === 'ready') { clearTimeout(timer); source = e.source; deliver(); }
    else if (d.type === 'pick') { const f = onPick; close(); if (f) f(d.path); }
    else if (d.type === 'close') close();
  });
  return { open, close, packs(p) { packs = p; deliver(); } };
})();
