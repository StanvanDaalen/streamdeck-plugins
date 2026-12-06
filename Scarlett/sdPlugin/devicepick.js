// The icon and logo of a sound device in the settings of Scarlett Switch and System Volume: a small picture of what
// the dial shows, and a dropdown. Icon: Default / Library… / File…; logo: None / File…. No file names, so nothing
// gets cut off; hover the picture for the full path.
// The same file is in Scarlett/sdPlugin and VolumeLauncher/sdPlugin: keep them equal.
// Needs IconLib (iconlib.js) for the library.
const DevicePick = (() => {
  const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const fromLibrary = p => /sdIconPack|\\Elgato\\StreamDeck\\/i.test(p);
  const filePath = v => {
    const raw = v.replace(/^C:\\fakepath\\/, '');
    let decoded = raw;
    try { decoded = decodeURIComponent(raw); } catch {}
    return decoded.replace(/\//g, '\\');
  };
  const rows = {};

  /** The field for a settings row; kind 'icon' or 'logo'. */
  function html(id, kind) {
    const opts = kind === 'icon'
      ? '<option value="">Default</option><option value="own" hidden></option><option value="lib">Library…</option><option value="file">File…</option>'
      : '<option value="">None</option><option value="own" hidden></option><option value="file">File…</option>';
    const accept = kind === 'icon' ? 'image/png,image/jpeg,image/svg+xml,image/webp' : 'image/png,image/svg+xml,image/webp';
    return `<div class="pickimg" id="${id}"><img class="thumb" alt=""><select>${opts}</select><input type="file" accept="${accept}" hidden></div>`;
  }

  /**
   * Wires a field: pick(path) gets the chosen file ('' for Default / None); send posts to the plugin (for the library);
   * label names the icon in the library window.
   */
  function wire(id, kind, pick, send, label) {
    const box = document.getElementById(id), sel = box.querySelector('select'), file = box.querySelector('input');
    rows[id] = { kind, path: '' };
    const back = () => { sel.value = rows[id].path ? 'own' : ''; };
    sel.addEventListener('change', () => {
      const v = sel.value;
      back();
      if (v === '') pick('');
      else if (v === 'lib') IconLib.open(send, label || 'Icon', path => pick(path));
      else if (v === 'file') file.click();
    });
    file.addEventListener('change', e => { if (e.target.value) pick(filePath(e.target.value)); e.target.value = ''; });
  }

  /** Shows the current file and the picture the plugin made of it (null: nothing to show, or the file can't be read). */
  function show(id, path, thumb) {
    const r = rows[id], box = document.getElementById(id);
    if (!r || !box) return;
    r.path = path || '';
    const sel = box.querySelector('select'), own = sel.querySelector('option[value="own"]'), img = box.querySelector('img');
    own.hidden = !r.path;
    own.textContent = !r.path ? '' : r.kind === 'logo' ? (thumb ? 'Own logo' : "Can't read this file") : fromLibrary(r.path) ? 'Library icon' : 'Own file';
    sel.value = r.path ? 'own' : '';
    sel.title = img.title = r.path;
    if (thumb) img.src = thumb; else img.removeAttribute('src');
    box.classList.toggle('bad', !!r.path && !thumb && r.kind === 'logo');
  }

  return { html, wire, show, esc };
})();
