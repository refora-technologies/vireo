// Tells Vireo while this page (or frame) is using the microphone, the camera or the screen, so the tab and the app window can
// show it and the person can stop it. The page engine has no "in use" event of its own, so the streams a page gets from
// getUserMedia / getDisplayMedia are followed until every track of them has ended.
(() => {
  if (window.__vireoCapture) return;
  window.__vireoCapture = true;
  const wv = window.chrome && window.chrome.webview;
  // The engine does not pass on the top page's messages for some sites (Google Meet's), so the top page also tells Vireo
  // through a second way: a hook Vireo adds through the engine (__vireoTell), there once the page is loading.
  const top = window === window.top;
  const tell = (m) => {
    try { if (wv) wv.postMessage(m); } catch (e) { }
    try { if (top && typeof window.__vireoTell === 'function') window.__vireoTell(JSON.stringify(m)); } catch (e) { }
  };
  // A page's own picture-in-picture window (Document Picture-in-Picture: Meet's call while you present) reaches Vireo as a
  // blank new window; this says it is that one, and the size asked for, so it opens as a small window on top, not a tab.
  const pip = window.DocumentPictureInPicture && window.DocumentPictureInPicture.prototype;
  if (top && pip && typeof pip.requestWindow === 'function') {
    const request = pip.requestWindow;
    pip.requestWindow = function (o) {
      tell({ t: 'docpip', w: (o && +o.width) || 0, h: (o && +o.height) || 0 });
      return request.apply(this, arguments);
    };
  }
  if (!wv || !window.MediaStreamTrack || !navigator.mediaDevices) return;
  const live = new Map(); // track -> 'a' | 'v' | 's'
  let last = 'false|false|false';
  const report = () => {
    let a = false, v = false, s = false;
    for (const [t, k] of live) {
      if (t.readyState !== 'live') { live.delete(t); continue; }
      if (k === 's') s = true; else if (k === 'a') a = true; else v = true;
    }
    const key = a + '|' + v + '|' + s;
    if (key === last) return;
    last = key;
    tell({ t: 'cap', a, v, s });
  };
  const follow = (stream, screen) => {
    try {
      for (const t of stream.getTracks()) {
        live.set(t, screen ? 's' : t.kind === 'audio' ? 'a' : 'v');
        t.addEventListener('ended', report);
      }
    } catch (e) { }
    report();
    return stream;
  };
  const wrap = (owner, name, screen) => {
    const original = owner && owner[name];
    if (typeof original !== 'function') return;
    owner[name] = function (...args) { return original.apply(this, args).then((s) => follow(s, screen)); };
  };
  wrap(MediaDevices.prototype, 'getUserMedia', false);
  wrap(MediaDevices.prototype, 'getDisplayMedia', true);
  const stop = MediaStreamTrack.prototype.stop;
  MediaStreamTrack.prototype.stop = function () { const r = stop.apply(this, arguments); setTimeout(report, 0); return r; };
  const clone = MediaStreamTrack.prototype.clone;
  MediaStreamTrack.prototype.clone = function () {
    const c = clone.apply(this, arguments);
    if (live.has(this)) { live.set(c, live.get(this)); c.addEventListener('ended', report); }
    return c;
  };
  // A track can also end without an event (the device unplugged, the page dropping it): checked now and then while any is live.
  setInterval(() => { if (live.size) report(); }, 2000);
  // "Stop" in Vireo: every track this page holds ends, as if the page had stopped them itself.
  wv.addEventListener('message', (e) => {
    if (!e.data || e.data.t !== 'cap-stop') return;
    for (const t of live.keys()) { try { stop.call(t); t.dispatchEvent(new Event('ended')); } catch (x) { } }
    report();
  });
  addEventListener('pagehide', () => { live.clear(); report(); });
})();
