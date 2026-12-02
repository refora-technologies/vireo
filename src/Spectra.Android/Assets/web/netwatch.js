// Android only: desktop Spectra sees every answer a page receives (its type, and small bodies); Android shows an app only
// the addresses. So, in the page itself, answers to the page's own fetch and XHR calls are looked at: one that is a stream
// playlist (by its type, or by starting with #EXTM3U / holding an <MPD>) is reported, with the page it came from.
// Nothing is changed and nothing is sent anywhere but to Spectra.
(() => {
  if (window.__spectraNet) return;
  window.__spectraNet = true;
  const wv = window.chrome && window.chrome.webview;
  if (!wv) return;
  const seen = new Set();
  const PLAYLIST = /mpegurl|dash\+xml|vnd\.apple|x-mpegurl/i;
  const report = (url, kind, text) => {
    if (!url || seen.has(url) || !/^https?:/i.test(url)) return;
    seen.add(url);
    const m = { t: 'net-media', url, kind, page: location.href };
    if (text && text.length < 200000) m.text = text;
    wv.postMessage(m);
  };
  const judge = (url, type, peek) => {
    if (PLAYLIST.test(type || '')) return report(url, /dash/i.test(type) ? 'dash' : 'hls');
    if (typeof peek === 'string') {
      const head = peek.slice(0, 600);
      if (head.startsWith('#EXTM3U')) return report(url, 'hls', peek);
      if (/<MPD[\s>]/.test(head)) return report(url, 'dash', peek);
    }
  };

  const origFetch = window.fetch;
  if (origFetch) {
    window.fetch = function (input, init) {
      const p = origFetch.apply(this, arguments);
      p.then(r => {
        try {
          const type = r.headers.get('content-type') || '';
          const len = Number(r.headers.get('content-length') || 0);
          if (PLAYLIST.test(type)) { judge(r.url, type); return; }
          // Small answers with no useful type (an /api/source sent as text) are looked inside, like desktop does.
          if ((!type || /text\/plain|octet-stream|application\/json/i.test(type)) && (!len || len < 200000)) {
            r.clone().text().then(t => judge(r.url, type, t)).catch(() => { });
          }
        } catch (_) { }
      }, () => { });
      return p;
    };
  }

  // A link that names its download (<a download="report.pdf">): Android does not pass the name on, so it is told here,
  // a moment before the download starts.
  document.addEventListener('click', e => {
    const a = e.target && e.target.closest && e.target.closest('a[download]');
    if (a && a.href) wv.postMessage({ t: 'dl-name', url: a.href, name: a.getAttribute('download') || '' });
  }, true);

  // Sound playing or stopped (for the "playing in the background" notification and its pause button).
  const playing = () => [...document.querySelectorAll('video,audio')].some(m => !m.paused && !m.ended && !m.muted && m.volume > 0);
  let wasPlaying = false;
  const tell = () => {
    const now = playing();
    if (now === wasPlaying) return;
    wasPlaying = now;
    wv.postMessage({ t: 'playing', on: now, title: document.title });
  };
  for (const ev of ['play', 'playing', 'pause', 'ended', 'volumechange', 'emptied']) document.addEventListener(ev, tell, true);
  wv.addEventListener('message', e => {
    const m = e.data;
    if (m && m.t === 'media-pause') document.querySelectorAll('video,audio').forEach(v => { try { v.pause(); } catch (_) { } });
    if (m && m.t === 'media-play') { const v = document.querySelector('video,audio'); if (v) v.play().catch(() => { }); }
  });

  const X = window.XMLHttpRequest && window.XMLHttpRequest.prototype;
  if (X) {
    const open = X.open, send = X.send;
    X.open = function (method, url) { this.__spectraUrl = url; return open.apply(this, arguments); };
    X.send = function () {
      this.addEventListener('load', () => {
        try {
          const url = this.responseURL || this.__spectraUrl;
          const type = this.getResponseHeader('content-type') || '';
          const text = (this.responseType === '' || this.responseType === 'text') ? this.responseText : null;
          judge(url, type, text && text.length < 200000 ? text : null);
        } catch (_) { }
      });
      return send.apply(this, arguments);
    };
  }
})();
