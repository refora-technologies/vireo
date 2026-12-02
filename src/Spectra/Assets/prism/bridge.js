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
  };

  // The header moves the widget: Spectra drags the window (the way Windows drags a title bar).
  document.addEventListener('mousedown', (e) => {
    if (e.button !== 0 || !host) return;
    const head = e.target.closest && e.target.closest('.head');
    if (!head || e.target.closest('button:not(.profile), .avatar, input')) return;
    host.postMessage({ name: 'drag' });
  });
})();
