// What a page tells the system about what it plays (the Media Session: title, artist, picture), and which of the
// system's media buttons it answers (previous, next), as Windows' own media panel shows them. The page names its handlers
// as it sets them; Vireo's "Now playing" card in the Apps popup reads them here and presses them as a media key would.
(() => {
  const ms = navigator.mediaSession;
  if (!ms || typeof ms.setActionHandler !== 'function') return;
  const key = Symbol.for('vireo.media');
  if (window[key]) return;
  const handlers = Object.create(null);
  const set = ms.setActionHandler.bind(ms);
  try {
    ms.setActionHandler = function (action, handler) {
      handlers[action] = typeof handler === 'function' ? handler : null;
      return set(action, handler);
    };
  } catch { return; }
  Object.defineProperty(window, key, {
    value: Object.freeze({
      has: (action) => !!handlers[action],
      press: (action) => { const h = handlers[action]; if (h) { try { h({ action }); } catch { /* the page's own error */ } } },
    }),
  });
})();
