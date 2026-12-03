// Gives pages the same message channel as desktop Vireo's engine (window.chrome.webview), on top of Android's
// (window.vireoHost), so Vireo's own pages and page scripts are the same files on both. Runs first in every frame.
(() => {
  const host = window.vireoHost;
  if (!host || (window.chrome && window.chrome.webview)) return;
  const listeners = new Set();
  host.onmessage = (e) => {
    let data;
    try { data = JSON.parse(e.data); } catch (_) { return; }
    const event = { data };
    for (const l of listeners) { try { l(event); } catch (_) { } }
  };
  const webview = Object.freeze({
    postMessage: (m) => { try { host.postMessage(JSON.stringify(m)); } catch (_) { } },
    addEventListener: (type, l) => { if (type === 'message' && typeof l === 'function') listeners.add(l); },
    removeEventListener: (type, l) => { if (type === 'message') listeners.delete(l); },
  });
  // A Vireo page says once that its content is on screen (after the next two frames), so the app can show it only then.
  let told = false;
  window.vireoDrawn = () => {
    if (told) return;
    told = true;
    requestAnimationFrame(() => requestAnimationFrame(() => webview.postMessage({ t: 'drawn' })));
  };
  try {
    if (!window.chrome) Object.defineProperty(window, 'chrome', { value: {}, configurable: true });
    Object.defineProperty(window.chrome, 'webview', { value: webview, configurable: false });
  } catch (_) { }
})();
