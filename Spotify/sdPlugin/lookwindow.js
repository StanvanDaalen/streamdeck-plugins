// A copy of VolumeLauncher/sdPlugin/lookwindow.js; keep the two in step.
// The Look window, shared by the App Volume (pi.html) and System Volume (system.html) settings.
// The settings panel shows "Edit look"; the window (look.html) shows the options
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
    /** send: posts to the plugin; button: Edit look (gets its pencil and text here); keys: the settings it edits; schema: the window's options. */
    setup(c) {
      cfg = c;
      c.button.innerHTML = '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true" style="vertical-align:-2px;margin-right:6px"><path d="M11 2.5l2.5 2.5L6 12.5H3.5V10z M9.5 4l2.5 2.5" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round"/></svg>Edit look';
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
      if (open() && window.lookWindow.refresh) window.lookWindow.refresh();
    },
    /**
     * Pictures for icons rows and seg options (30 x 20): small pieces of the dial, drawn as they look there.
     * c: the color they have on the dial (the app's or console's).
     */
    icon: {
      play: c => `<svg viewBox="0 0 30 20"><circle cx="15" cy="10" r="8" fill="${c}"/><path d="M12.6 6.4v7.2l6.2-3.6z" fill="#000"/></svg>`,
      timeline: c => `<svg viewBox="0 0 30 20"><rect x="3" y="8.5" width="24" height="3" rx="1.5" fill="#5a5a5a"/><rect x="3" y="8.5" width="14" height="3" rx="1.5" fill="${c}"/></svg>`,
      bar: c => `<svg viewBox="0 0 30 20"><rect x="3" y="7.5" width="24" height="5" rx="2.5" fill="#5a5a5a"/><rect x="3" y="7.5" width="16" height="5" rx="2.5" fill="${c}"/></svg>`,
      spotify: (c, mark = '#2d2d2d') => `<svg viewBox="0 0 30 20"><circle cx="15" cy="10" r="8" fill="${c}"/><path d="M10.5 7.8c3-1 6.6-.8 9.1.6M11 10.4c2.6-.8 5.5-.6 7.7.5M11.6 12.9c2-.6 4.2-.4 5.8.4" stroke="${mark}" stroke-width="1.4" fill="none" stroke-linecap="round"/></svg>`,
      appLogo: c => `<svg viewBox="0 0 30 20"><rect x="8" y="3" width="14" height="14" rx="4" fill="${c}"/><path d="M13.2 7v6l5-3z" fill="#fff"/></svg>`,
      badge: c => `<svg viewBox="0 0 30 20"><rect x="7" y="2" width="16" height="16" rx="3" fill="#6a6a6a"/><circle cx="21" cy="15" r="4" fill="${c}" stroke="#2d2d2d" stroke-width="1.2"/></svg>`,
    },
    /** Call with the plugin's lookPreviews answer. */
    previews(list) {
      previews = list;
      if (open() && window.lookWindow.refresh) window.lookWindow.refresh();
    },
  };
})();
