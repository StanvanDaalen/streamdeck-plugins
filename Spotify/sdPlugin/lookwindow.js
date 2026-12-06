// A copy of VolumeLauncher/sdPlugin/lookwindow.js; keep the two in step. Here pi.html passes a send() that saves settings.
// The Look window, shared by the App Volume (pi.html) and System Volume (system.html) settings.
// The settings panel shows "Open look editor…"; the window (look.html) shows the options
// from `schema` with previews the plugin draws, and only Apply sends the changes to the dial.
const LookWindow = (() => {
  let cfg = null, last = {}, previews;
  const open = () => window.lookWindow && !window.lookWindow.closed;
  const draftOf = p => Object.fromEntries(cfg.keys.map(k => [k, p[k] ?? '']));

  window.lookApi = {
    state: () => ({ settings: draftOf(last), schema: cfg.schema, previews }),
    preview: draft => cfg.send({ lookPreview: draft }),
    /** scope: '' (this dial only), 'page', 'profile' or 'everywhere': where else the size goes. */
    apply: (draft, scope) => {
      const changes = {};
      for (const k of cfg.keys) if (k !== 'size' && draft[k] !== undefined && draft[k] !== last[k]) changes[k] = draft[k];
      if (draft.size && (draft.size !== last.size || scope)) { changes.size = draft.size; changes.sizeAt = String(Date.now()); }
      if (Object.keys(changes).length) cfg.send(changes);
      // "Same look on": the size and the rest of the look tried here go to the other dials there.
      if (scope && draft.size) cfg.send({ sizeAll: draft.size, sizeScope: scope, look: draft });
    },
  };

  return {
    /** send: posts to the plugin; button: Open look editor…; keys: the settings it edits; schema: the window's options. */
    setup(c) {
      cfg = c;
      c.button.addEventListener('click', () => {
        if (open()) { window.lookWindow.focus(); return; }
        previews = undefined;
        window.lookWindow = window.open('look.html', 'look', 'width=900,height=640');
      });
    },
    /** Call with every settings payload: the window starts from these and refreshes. */
    settings(p) {
      if (!cfg) return;
      last = p;
      // One line next to the button (an element with id lookSummary): what the dial shows now, e.g. "Picture · Panel · Color ring: Game color".
      const sum = document.getElementById('lookSummary');
      if (sum) sum.textContent = cfg.schema.flatMap(g => g.rows)
        .filter(r => (r.type === 'seg' || r.type === 'color') && (!r.show || r.show(p)))
        .map(r => {
          const v = p[r.key], o = r.options.find(([x]) => x === String(v));
          const text = o ? o[1] : typeof v === 'string' && v.startsWith('#') ? v.toUpperCase() : null;
          return text && (r.type === 'color' ? r.label + ': ' + text : text);
        }).filter(Boolean).join(' · ');
      if (open() && window.lookWindow.refresh) window.lookWindow.refresh();
    },
    /** Call with the plugin's lookPreviews answer. */
    previews(list) {
      previews = list;
      if (open() && window.lookWindow.refresh) window.lookWindow.refresh();
    },
  };
})();
