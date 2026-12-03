// The Prism widget's engine inside Spectra. The widget (widget.js, unchanged from Prism) talks to window.prism as it did in
// Electron; here each call is a message to Spectra (PrismWidget.cs), and Spectra's answers and news come back the same way.
(() => {
  const host = window.chrome && window.chrome.webview;
  let next = 1;
  const waiting = new Map();
  const listeners = {};

  function call(name, ...args) {
    if (!host) return Promise.resolve(null);
    const id = next++;
    return new Promise((resolve) => {
      waiting.set(id, resolve);
      host.postMessage({ id, name, args });
    });
  }
  const on = (event) => (fn) => { (listeners[event] = listeners[event] || []).push(fn); };

  if (host) {
    host.addEventListener('message', (e) => {
      const m = e.data || {};
      if (m.id && waiting.has(m.id)) { waiting.get(m.id)(m.result); waiting.delete(m.id); return; }
      if (m.event) (listeners[m.event] || []).forEach((fn) => { try { fn(m.data); } catch { /* one listener's fault */ } });
    });
  }

  window.prism = {
    getPrefs: () => call('getPrefs'),
    savePrefs: (patch) => call('savePrefs', patch),
    launchApp: (app) => call('launchApp', app),
    closeApp: (id) => call('closeApp', id),
    getOpenApps: () => call('getOpenApps'),
    getInstalledApps: () => call('getInstalledApps'),
    installApp: (id) => call('installApp', id),
    uninstallApp: (id) => call('uninstallApp', id),
    openPrimaryBrowser: (url) => call('openPrimaryBrowser', url || ''),
    setDefaultBrowser: () => call('setDefaultBrowser'),
    setAlwaysOnTop: (on) => call('setAlwaysOnTop', !!on),
    fitWidget: (w, h) => call('fitWidget', w, h),
    minimize: () => call('minimize'),
    close: () => call('close'),
    quit: () => call('quit'),
    getLiveAccent: () => call('getLiveAccent'),
    zenAvailable: () => Promise.resolve(false),
    openInZen: (url) => call('openPrimaryBrowser', url || ''),
    onProfileUpdated: on('profile'),
    onOpenAppsChanged: on('openApps'),
    onLiveAccent: on('accent'),
    onPrefsUpdated: on('prefs'),
    toggleMini: () => call('toggleMini'),
    getKeepBoth: () => call('getKeepBoth'),
    setKeepBoth: (on) => call('setKeepBoth', !!on),
    mediaToggle: () => call('mediaToggle'),
    onNowPlaying: on('nowPlaying'),
  };

  // Spectra's own additions to the widget (Prism's page stays as it was): a "Browser" button in the header that brings the
  // browser back exactly as it was put away (Alt+M does the same), and a "Now playing" row, like Prism's mini player, while a
  // tab plays sound, with pause and play.
  document.addEventListener('DOMContentLoaded', () => {
    const style = document.createElement('style');
    style.textContent = `
      .np { display: flex; align-items: center; gap: 10px; margin: 2px 14px 6px; padding: 7px 8px 7px 12px; border-radius: 12px; background: rgba(255,255,255,.06); animation: npIn .32s var(--out, ease-out); }
      .np[hidden] { display: none; }
      @keyframes npIn { from { opacity: 0; transform: translateY(-4px); } }
      .np .np-t { flex: 1; min-width: 0; cursor: pointer; }
      .np .np-k { font-size: 11px; color: var(--muted); }
      .np .np-n { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
      .np .c svg { fill: currentColor; stroke: none; }
      #btnKeepBoth svg { transition: transform .28s var(--out, ease-out); }
      #btnKeepBoth.on { background: rgba(255,255,255,.14); color: var(--text, #fff); }
      #btnKeepBoth.on svg { transform: rotate(-35deg); }
      @media (prefers-reduced-motion: reduce) { #btnKeepBoth svg { transition: none; } }`;
    document.head.appendChild(style);
    const ctl = document.querySelector('.head .ctl');
    if (ctl) {
      const b = document.createElement('button');
      b.className = 'c'; b.id = 'btnBrowserMode'; b.title = 'Browser (Alt+M)';
      b.innerHTML = '<svg viewBox="0 0 24 24"><rect x="3.5" y="5" width="17" height="14" rx="2.5"/><path d="M3.5 9h17"/></svg>';
      b.addEventListener('click', () => call('toggleMini'));
      ctl.insertBefore(b, ctl.firstChild);
      // Pin: keep the widget open beside the browser (both at once). Unpinned, browser mode is the browser alone and the
      // widget is a quick panel that goes when you click back into the browser.
      const k = document.createElement('button');
      k.className = 'c'; k.id = 'btnKeepBoth';
      k.innerHTML = '<svg viewBox="0 0 24 24"><path d="M9 4h6l-1 6 3 3H7l3-3z"/><path d="M12 13v7"/></svg>';
      const show = (on) => { k.classList.toggle('on', !!on); k.title = on ? 'Pinned: stays open with the browser' : 'Keep open with the browser'; k.setAttribute('aria-pressed', on ? 'true' : 'false'); };
      call('getKeepBoth').then(show);
      k.addEventListener('click', () => call('setKeepBoth', !k.classList.contains('on')).then(show));
      ctl.insertBefore(k, b.nextSibling);
    }
    const search = document.querySelector('.search');
    const np = document.createElement('div');
    np.className = 'np'; np.hidden = true;
    np.innerHTML = '<div class="np-t" title="Open in the browser"><div class="np-k">Now playing</div><div class="np-n"></div></div><button class="c np-b" title="Pause"></button>';
    if (search) search.after(np);
    const pause = '<svg viewBox="0 0 24 24"><rect x="6.5" y="5" width="3.6" height="14" rx="1"/><rect x="13.9" y="5" width="3.6" height="14" rx="1"/></svg>';
    const play = '<svg viewBox="0 0 24 24"><path d="M8 5.5v13l10.5-6.5z"/></svg>';
    np.querySelector('.np-t').addEventListener('click', () => call('toggleMini'));
    np.querySelector('.np-b').addEventListener('click', () => call('mediaToggle'));
    let lastKey = '';
    window.prism.onNowPlaying((d) => {
      const key = d ? d.title + '|' + d.playing : '';
      if (key === lastKey) return;
      const was = !np.hidden;
      lastKey = key;
      np.hidden = !d;
      if (d) {
        np.querySelector('.np-n').textContent = d.title || d.host || '';
        const b = np.querySelector('.np-b');
        b.innerHTML = d.playing ? pause : play;
        b.title = d.playing ? 'Pause' : 'Play';
      }
      // The widget fits itself to what it shows (widget.js does that on the search box's input).
      if (was !== !np.hidden) { const q = document.getElementById('q'); if (q) q.dispatchEvent(new Event('input')); }
    });
  });

  // The header moves the widget: Spectra drags the window (the way Windows drags a title bar).
  document.addEventListener('mousedown', (e) => {
    if (e.button !== 0 || !host) return;
    const head = e.target.closest && e.target.closest('.head');
    if (!head || e.target.closest('button:not(.profile), .avatar, input')) return;
    host.postMessage({ name: 'drag' });
  });
})();
