// The "Window" section of a settings panel: on which monitor, and where on it, an app opens.
// Shared by Volume & Launcher, Better Spotify Dial and Discord Control (copy this file; keep the copies the same).
// Usage: WindowPick.mount(element, send, { what: 'the app', cls: 'section' }); then WindowPick.apply(payload.window).
// cls: the panel's class for a folding section (Discord's panel calls it 'fold').
const WindowPick = (() => {
  const POS = [['max', 'Full screen'], ['left', 'Left half'], ['right', 'Right half'], ['top', 'Top half'], ['bottom', 'Bottom half'],
    ['tl', 'Top-left quarter'], ['tr', 'Top-right quarter'], ['bl', 'Bottom-left quarter'], ['br', 'Bottom-right quarter']];
  const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  let send = () => {}, models = {}, el;

  function mount(target, sendFn, opt = {}) {
    send = sendFn; el = target;
    const what = opt.what || 'the app';
    el.innerHTML = `
  <details class="${opt.cls || 'section'}" id="secWindow"><summary><span class="sumTitle">Window<span class="info" tabindex="0">i<span class="tip">`
      + `<div><span>Monitor</span><span>Where ${esc(what)} opens. Don't change: where it was last time.</span></div>`
      + `<div><span>Position</span><span>Full screen fills the monitor (maximized, the taskbar stays). A half or a quarter fits the window to that part.</span></div>`
      + `<div><span>When</span><span>Opening: only when it starts. Every time: also when the key brings it back from minimized.</span></div>`
      + `</span></span></span></summary>
  <div class="row"><label for="winMonitor">Monitor</label><select id="winMonitor"></select></div>
  <div class="row" id="winPosRow"><label for="winPos">Position</label><select id="winPos">${POS.map(([v, t]) => `<option value="${v}">${t}</option>`).join('')}</select></div>
  <div class="row" id="winWhenRow"><span class="lbl">When</span><div class="seg" id="winWhen"><button value="launch">Opening</button><button value="always">Every time</button></div></div>
  </details>`;
    el.querySelector('#winMonitor').addEventListener('change', e => {
      const v = e.target.value;
      send({ winMonitor: v, winMonitorName: models[v] || '' });
      show(v);
    });
    el.querySelector('#winPos').addEventListener('change', e => send({ winPos: e.target.value }));
    el.querySelectorAll('#winWhen button').forEach(b => b.addEventListener('click', () => {
      el.querySelectorAll('#winWhen button').forEach(x => x.classList.toggle('on', x === b));
      send({ winWhen: b.value });
    }));
  }

  function show(monitor) {
    el.querySelector('#winPosRow').classList.toggle('hide', !monitor);
    el.querySelector('#winWhenRow').classList.toggle('hide', !monitor);
  }

  function apply(w) {
    if (!w || !el) return;
    models = {};
    const sel = el.querySelector('#winMonitor');
    let html = `<option value="">Don't change</option><option value="main">Main display</option><option value="mouse">Where the mouse is</option>`;
    const list = w.monitors || [];
    if (list.length) html += '<optgroup label="Monitors">' + list.map(m => { models[m.id] = m.model; return `<option value="${esc(m.id)}">${esc(m.name)}</option>`; }).join('') + '</optgroup>';
    const known = !w.winMonitor || ['main', 'mouse'].includes(w.winMonitor) || list.some(m => m.id === w.winMonitor);
    if (!known) {
      // The chosen monitor is not connected now (or Windows renamed it): keep it, but say so.
      const same = list.filter(m => m.model === w.winMonitorName);
      if (same.length !== 1) html += `<option value="${esc(w.winMonitor)}">${esc(w.winMonitorName || 'Monitor')} (not connected)</option>`;
      models[w.winMonitor] = w.winMonitorName;
    }
    sel.innerHTML = html;
    const same = list.filter(m => m.model === w.winMonitorName);
    sel.value = known ? (w.winMonitor || '') : same.length === 1 ? same[0].id : w.winMonitor;
    el.querySelector('#winPos').value = w.winPos || 'max';
    el.querySelectorAll('#winWhen button').forEach(b => b.classList.toggle('on', b.value === (w.winWhen || 'launch')));
    show(w.winMonitor);
  }

  return { mount, apply };
})();
