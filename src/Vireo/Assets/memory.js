// Vireo's page memory (Prism's session store, made smarter). In the top frame of every page: tells Vireo how far down the
// page you are and where the page's main video is (every 2 seconds when it changed, and as the page is left), so a tab comes
// back where it was after a restart, and a video you reopen later carries on. Vireo answers with "mem-restore" once, after
// the page has loaded, and only for the same address. Nothing leaves the computer; private windows never get this script.
(() => {
  if (window.top !== window || !window.chrome || !chrome.webview) return;
  if (!/^https?:|^file:/.test(location.protocol)) return;
  const post = (m) => { try { chrome.webview.postMessage(m); } catch (e) { } };

  // The page's main video: the largest one that has a length (a live stream has none worth keeping).
  const mainVideo = () => {
    let best = null, area = 0;
    for (const v of document.querySelectorAll('video')) {
      const r = v.getBoundingClientRect(), a = r.width * r.height;
      if (a > area && isFinite(v.duration) && v.duration > 0) { best = v; area = a; }
    }
    return best;
  };
  const scroller = () => document.scrollingElement || document.documentElement;
  const where = () => {
    const v = mainVideo();
    return {
      t: 'mem', u: location.href,
      y: Math.round(window.scrollY || scroller().scrollTop || 0),
      h: Math.round(scroller().scrollHeight || 0),
      v: v ? Math.round(v.currentTime * 10) / 10 : 0,
      d: v ? Math.round(v.duration) : 0,
      p: !!(v && !v.paused && !v.ended),
    };
  };

  let last = '';
  const report = (force) => {
    if (!document.documentElement) return;
    const m = where();
    const key = m.u + '|' + m.y + '|' + Math.floor(m.v) + '|' + m.p;
    if (!force && key === last) return;
    last = key;
    post(m);
  };
  // A video's place is noted as it plays (at most every 5 seconds), and when it pauses, seeks or ends. Media events do not
  // bubble, so they are heard on the way down (capture). No timer runs in pages that do nothing.
  let lastTick = 0;
  document.addEventListener('timeupdate', () => { const t = Date.now(); if (t - lastTick > 5000) { lastTick = t; report(false); } }, true);
  for (const ev of ['pause', 'seeked', 'ended', 'play']) document.addEventListener(ev, () => report(false), true);
  // A scroll is noted once it settles (also in a tab you scroll and leave at once).
  let settle = 0;
  addEventListener('scroll', () => { clearTimeout(settle); settle = setTimeout(() => report(false), 1200); }, { passive: true });
  addEventListener('pagehide', () => report(true));
  document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'hidden') report(true); });

  // Same page: the same address apart from the part after #; a YouTube video is the same video whatever else is in the address.
  const same = (u) => {
    try {
      const a = new URL(u), b = new URL(location.href);
      if (a.origin !== b.origin) return false;
      const va = a.searchParams.get('v'), vb = b.searchParams.get('v');
      if (/(^|\.)youtube\.com$/.test(b.hostname) && va && vb) return va === vb;
      return a.pathname === b.pathname && a.search === b.search;
    } catch (e) { return false; }
  };

  let restored = '';
  chrome.webview.addEventListener('message', (e) => {
    const m = e.data;
    if (!m || m.t !== 'mem-restore' || restored === m.u || !same(m.u)) return;
    restored = m.u;
    const until = Date.now() + 10000;
    let touched = false;
    for (const ev of ['wheel', 'keydown', 'touchstart', 'mousedown']) addEventListener(ev, () => { touched = true; }, { once: true, capture: true, passive: true });

    // The scroll: tried again while the page grows (long pages load their content bit by bit), until it holds or you scroll yourself.
    if (m.y > 0) {
      const tryScroll = () => {
        if (touched || Date.now() > until) return;
        if (Math.abs((window.scrollY || 0) - m.y) > 4) window.scrollTo({ top: m.y, behavior: 'instant' });
        if (Math.abs((window.scrollY || 0) - m.y) > 4) setTimeout(tryScroll, 300);
      };
      tryScroll();
    }

    // The video: to the time it had reached; it plays only if it was playing (the engine may refuse to start it: that is fine).
    if (m.v > 1) {
      const seek = () => {
        if (Date.now() > until + 10000) return;
        const v = mainVideo();
        if (!same(m.u)) return; // the page moved on meanwhile
        if (!v || v.readyState < 1) { setTimeout(seek, 400); return; }
        if (m.v < v.duration - 3 && Math.abs(v.currentTime - m.v) > 2 && (m.force || v.currentTime < 5)) v.currentTime = m.v;
        if (m.p) { const p = v.play(); if (p && p.catch) p.catch(() => { }); }
        else if (!v.paused && m.hold) v.pause();
      };
      seek();
    }
  });
})();
