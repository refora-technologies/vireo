// The Prism widget's engine inside Vireo. The widget (widget.js, unchanged from Prism) talks to window.prism as it did in
// Electron; here each call is a message to Vireo (PrismWidget.cs), and Vireo's answers and news come back the same way.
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
    getAccentInk: () => call('getAccentInk'),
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
    mediaMute: () => call('mediaMute'),
    onNowPlaying: on('nowPlaying'),
    onUserApps: on('userApps'),
    pinToTaskbar: () => call('pinToTaskbar'),
    addSite: (address) => call('addSite', address || ''),
  };

  // The widget opening and going (PrismWidget.Motion.cs fades the window): the page settles from a hair smaller and lower
  // as it comes, and sinks a little as it goes. Off with prefers-reduced-motion.
  const settle = (d) => {
    const b = document.body;
    if (!b || !d) return;
    b.classList.remove('sp-from', 'sp-enter', 'sp-exit');
    if (d.phase === 'reset' || matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    b.style.setProperty('--sp-ms', (d.ms || (d.phase === 'exit' ? 190 : 260)) + 'ms');
    if (d.phase === 'enter') {
      b.classList.add('sp-from');
      void b.offsetWidth; // the starting place is drawn before it moves
      b.classList.remove('sp-from');
      b.classList.add('sp-enter');
    } else if (d.phase === 'exit') b.classList.add('sp-exit');
  };
  on('motion')(settle);
  // Never left faded: shown again without an "enter" (it always comes, this is only a safety net), the page shows itself.
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState !== 'visible') return;
    setTimeout(() => { const b = document.body; if (b && b.classList.contains('sp-exit')) b.classList.remove('sp-exit'); }, 500);
  });

  // Vireo's own additions to the widget (Prism's page stays as it was): a "Browser" button in the header that brings the
  // browser back exactly as it was put away (Alt+M does the same), and a "Now playing" row, like Prism's mini player, while a
  // tab plays sound, with pause and play.
  document.addEventListener('DOMContentLoaded', () => {
    const style = document.createElement('style');
    style.textContent = `
      /* Now playing: the playing page's picture with its site's logo on the corner (or the site's icon when there is no
         picture), the site with small moving bars while it plays, the title and artist, previous / play-pause / next, and
         a thin line for where it is. A soft wash of the picture's own colour behind it. */
      .np { position: relative; margin: 2px 12px 8px; padding: 10px 10px 13px; border-radius: 14px; overflow: hidden;
        background: rgba(255,255,255,.065); border: 1px solid rgba(255,255,255,.07); display: grid; grid-template-columns: 56px minmax(0, 1fr) auto;
        gap: 12px; align-items: center; animation: npIn .32s var(--out, ease-out); transition: background-color .2s var(--flow, ease-out); }
      .np[hidden] { display: none; }
      .np:hover { background: rgba(255,255,255,.085); }
      @keyframes npIn { from { opacity: 0; transform: translateY(-4px); } }
      .np::before { content: ""; position: absolute; inset: 0; background: radial-gradient(60% 120% at 10% 50%, var(--wash, transparent), transparent); opacity: .22;
        filter: blur(24px); pointer-events: none; transition: background .4s var(--flow, ease-out); }
      .np-art { position: relative; width: 56px; height: 56px; border-radius: 10px; cursor: pointer; background: rgba(255,255,255,.08);
        box-shadow: 0 2px 8px rgba(0,0,0,.35); display: grid; place-items: center; }
      .np-art::after { content: ""; position: absolute; inset: 0; border-radius: inherit; box-shadow: inset 0 0 0 1px rgba(255,255,255,.08); pointer-events: none; }
      .np-pic { width: 100%; height: 100%; border-radius: inherit; object-fit: cover; display: block; }
      .np-art.plain .np-pic { display: none; }
      .np-badge { position: absolute; right: -5px; bottom: -5px; width: 22px; height: 22px; border-radius: 7px; background: #15171b; box-shadow: 0 0 0 2px #15171b;
        padding: 3px; box-sizing: border-box; object-fit: contain; }
      .np-art.plain .np-badge { position: static; width: 28px; height: 28px; padding: 0; background: none; box-shadow: none; border-radius: 6px; }
      .np-badge[hidden], .np-glyph[hidden] { display: none; }
      .np-glyph { width: 24px; height: 24px; fill: var(--muted); }
      .np-meta { min-width: 0; position: relative; cursor: pointer; }
      .np-src { display: flex; align-items: center; gap: 6px; font-size: 11.5px; color: var(--muted); white-space: nowrap; overflow: hidden; }
      .np-src .dot { width: 3px; height: 3px; border-radius: 50%; background: rgba(232,234,237,.38); flex: none; }
      .np-site { overflow: hidden; text-overflow: ellipsis; }
      .np-eq { display: inline-flex; gap: 2px; align-items: flex-end; height: 10px; flex: none; }
      .np-eq[hidden] { display: none; }
      .np-eq i { width: 2px; height: 10px; border-radius: 1px; background: #57d6a6; display: block; transform-origin: 50% 100%; animation: npEq .9s ease-in-out infinite alternate; }
      .np-eq i:nth-child(1) { animation-delay: -.45s; } .np-eq i:nth-child(2) { animation-duration: .7s; } .np-eq i:nth-child(3) { animation-delay: -.2s; animation-duration: 1.1s; }
      @keyframes npEq { from { transform: scaleY(.3); } to { transform: scaleY(1); } }
      .np-n { margin-top: 3px; font-weight: 600; font-size: 13.5px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; color: var(--text, #f1f3f4); }
      .np-a { margin-top: 1px; font-size: 12px; color: var(--muted); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
      .np-a:empty { display: none; }
      /* The title settles in when the song changes (the card itself surfaced with npIn). */
      .np-n.sp-new { animation: npName .34s var(--flow, ease-out); }
      @keyframes npName { from { opacity: 0; transform: translateY(4px); } }
      .np-ctl { position: relative; display: flex; align-items: center; gap: 2px; }
      .np-btn { width: 32px; height: 32px; border-radius: 50%; border: 0; padding: 0; background: none; color: var(--text, #f1f3f4); display: grid; place-items: center;
        cursor: pointer; transition: background-color .15s var(--flow, ease-out), transform .15s var(--flow, ease-out); }
      .np-btn:hover { background: rgba(255,255,255,.1); }
      .np-btn:active { transform: scale(.92); }
      .np-btn:disabled { color: var(--muted); opacity: .55; cursor: default; background: none; transform: none; }
      .np-btn svg { width: 16px; height: 16px; fill: currentColor; stroke: none; }
      .np-pp { width: 38px; height: 38px; margin: 0 2px; background: #f1f3f4; color: #111317; box-shadow: 0 2px 10px rgba(0,0,0,.35); }
      .np-pp:hover { background: #fff; }
      .np-pp svg { width: 18px; height: 18px; }
      .np-bar { position: absolute; left: 12px; right: 12px; bottom: 5px; height: 3px; border-radius: 2px; background: rgba(255,255,255,.12); overflow: hidden; }
      .np-bar[hidden] { display: none; }
      .np-bar b { display: block; height: 100%; width: 100%; border-radius: 2px; background: rgba(255,255,255,.85); transform-origin: 0 50%; transform: scaleX(0);
        transition: transform .5s linear; }
      @media (prefers-reduced-motion: reduce) { .np, .np-n.sp-new { transition: none; animation: none; } .np-eq i { animation: none; } .np-bar b { transition: none; } }
      #btnKeepBoth svg { transition: transform .28s var(--out, ease-out); }
      #btnKeepBoth.on { background: rgba(255,255,255,.14); color: var(--text, #fff); }
      #btnKeepBoth.on svg { transform: rotate(-35deg); }
      @media (prefers-reduced-motion: reduce) { #btnKeepBoth svg { transition: none; } }
      body { transform-origin: 50% 0; }
      body.sp-from { opacity: 0; transform: scale(.965) translateY(6px); transition: none; }
      body.sp-enter { transition: transform var(--sp-ms, 260ms) cubic-bezier(.2, .8, .25, 1), opacity var(--sp-ms, 260ms) cubic-bezier(.215, .61, .355, 1); }
      body.sp-exit { opacity: 0; transform: scale(.97) translateY(4px); transition: transform var(--sp-ms, 190ms) cubic-bezier(.5, 0, .75, .3), opacity var(--sp-ms, 190ms) cubic-bezier(.5, 0, .75, .3); }
      @media (prefers-reduced-motion: reduce) { body.sp-from, body.sp-exit { opacity: 1; transform: none; } body.sp-enter, body.sp-exit { transition: none; } }`;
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
    // "Save memory in mini mode": Vireo's own setting (the same switch as in Settings, Tabs and memory).
    const tray = document.getElementById('swTray');
    if (tray && tray.closest('.row')) {
      const row = document.createElement('div');
      row.className = 'row';
      row.title = "Background tabs sleep while you're in mini mode or in the tray. They reload when you open them.";
      row.innerHTML = '<span>Save memory in mini mode</span><button class="sw" id="swSaveRam"><i></i></button>';
      tray.closest('.row').after(row);
      const sw = row.querySelector('.sw');
      // Read afresh each time the options open (Settings may have changed it meanwhile).
      const read = () => call('getPrefs').then((p) => sw.classList.toggle('on', !!(p && p.saveRamInMini)));
      read();
      const opener = document.getElementById('btnPrefs');
      if (opener) opener.addEventListener('click', read);
      sw.addEventListener('click', () => {
        const on = !sw.classList.contains('on');
        sw.classList.toggle('on', on);
        call('savePrefs', { saveRamInMini: on });
      });
    }
    const search = document.querySelector('.search');
    const np = document.createElement('div');
    np.className = 'np'; np.hidden = true;
    const icon = (d) => `<svg viewBox="0 0 24 24">${d}</svg>`;
    const prevIcon = icon('<rect x="5" y="6" width="2.2" height="12" rx="1"/><path d="M19 6.5v11L9 12z"/>');
    const nextIcon = icon('<rect x="16.8" y="6" width="2.2" height="12" rx="1"/><path d="M5 6.5v11L15 12z"/>');
    const pause = icon('<rect x="6.5" y="5" width="3.8" height="14" rx="1.2"/><rect x="13.7" y="5" width="3.8" height="14" rx="1.2"/>');
    const play = icon('<path d="M8 5.5v13l10.5-6.5z"/>');
    np.innerHTML =
      '<div class="np-art" title="Open in the browser"><img class="np-pic" alt=""><img class="np-badge" alt="">' +
      '<svg class="np-glyph" viewBox="0 0 24 24" hidden><path d="M10 4v10.6A3.5 3.5 0 1 0 12 18V8h5V4z"/></svg></div>' +
      '<div class="np-meta" title="Open in the browser (right-click: mute)"><div class="np-src"><span class="np-eq"><i></i><i></i><i></i></span><span class="np-site"></span></div>' +
      '<div class="np-n"></div><div class="np-a"></div></div>' +
      `<div class="np-ctl"><button class="np-btn np-prev" title="Previous">${prevIcon}</button><button class="np-btn np-pp" title="Pause">${pause}</button>` +
      `<button class="np-btn np-next" title="Next">${nextIcon}</button></div>` +
      '<div class="np-bar" hidden><b></b></div>';
    if (search) search.after(np);
    const $np = (s) => np.querySelector(s);
    const art = $np('.np-art'), pic = $np('.np-pic'), badge = $np('.np-badge'), glyph = $np('.np-glyph');
    const site = $np('.np-site'), eq = $np('.np-eq'), name = $np('.np-n'), artist = $np('.np-a');
    const pp = $np('.np-pp'), prev = $np('.np-prev'), next = $np('.np-next'), bar = $np('.np-bar'), fill = $np('.np-bar b');
    art.addEventListener('click', () => call('toggleMini'));
    $np('.np-meta').addEventListener('click', () => call('toggleMini'));
    pp.addEventListener('click', () => call('mediaToggle'));
    prev.addEventListener('click', () => call('mediaPrev'));
    next.addEventListener('click', () => call('mediaNext'));
    // The tab's sound: muting it leaves it playing (the card says Muted).
    np.addEventListener('contextmenu', (e) => { e.preventDefault(); call('mediaMute'); });

    // The picture's own colour, for the soft wash behind the card (when the picture's site allows reading it).
    let washFor = '';
    const wash = (src) => {
      if (src === washFor) return;
      washFor = src;
      np.style.removeProperty('--wash');
      if (!src) return;
      const probe = new Image();
      probe.crossOrigin = 'anonymous';
      probe.onload = () => {
        if (washFor !== src) return;
        try {
          const c = document.createElement('canvas'); c.width = c.height = 8;
          const g = c.getContext('2d'); g.drawImage(probe, 0, 0, 8, 8);
          const px = g.getImageData(0, 0, 8, 8).data; let r = 0, gg = 0, b = 0;
          for (let i = 0; i < px.length; i += 4) { r += px[i]; gg += px[i + 1]; b += px[i + 2]; }
          const n = px.length / 4;
          np.style.setProperty('--wash', `rgb(${Math.round(r / n)}, ${Math.round(gg / n)}, ${Math.round(b / n)})`);
        } catch { /* the picture's site does not allow it: no wash */ }
      };
      probe.src = src;
    };

    // Where it is: told every 2 seconds, moved on smoothly between (by its own speed) while it plays.
    let pos = null, posTimer = 0;
    const showPos = () => {
      if (!pos || !pos.dur) return;
      const t = Math.min(pos.dur, pos.cur + (pos.rate ? (performance.now() - pos.at) / 1000 * pos.rate : 0));
      fill.style.transform = `scaleX(${(t / pos.dur).toFixed(4)})`;
    };
    const tick = () => {
      clearInterval(posTimer);
      if (pos && pos.rate && pos.dur && !np.hidden && document.visibilityState === 'visible') posTimer = setInterval(showPos, 500);
    };
    document.addEventListener('visibilitychange', tick);

    const clean = (t, host) => String(t || '').replace(/^\(\d+\)\s*/, '').replace(/\s+[-|·]\s+(YouTube|YouTube Music|Spotify|SoundCloud)$/i, '').trim() || host;
    let lastSong = '', lastKey = '';
    window.prism.onNowPlaying((d) => {
      const key = d ? JSON.stringify(d) : '';
      if (key === lastKey) return;
      const was = !np.hidden;
      lastKey = key;
      np.hidden = !d;
      if (d) {
        const p = d.page || {};
        const host = String(d.host || '').replace(/^www\./, '');
        // The picture, with the site's logo on its corner; or the site's own icon (a note when it has none).
        const picture = p.art || '';
        if (picture) { if (pic.getAttribute('src') !== picture) pic.src = picture; art.classList.remove('plain'); }
        else { pic.removeAttribute('src'); art.classList.add('plain'); }
        pic.onerror = () => { art.classList.add('plain'); badge.hidden = !d.icon; glyph.hidden = !!d.icon; };
        if (d.icon) { if (badge.getAttribute('src') !== d.icon) badge.src = d.icon; badge.hidden = false; } else badge.hidden = true;
        glyph.hidden = !(art.classList.contains('plain') && !d.icon);
        wash(picture);
        // The site, with small moving bars while it plays out loud; Paused and Muted when so.
        site.textContent = p.site || host;
        np.querySelectorAll('.np-src .dot, .np-src .st').forEach((e) => e.remove());
        for (const word of [d.playing ? '' : 'Paused', d.muted ? 'Muted' : ''].filter(Boolean)) {
          const dot = document.createElement('span'); dot.className = 'dot';
          const st = document.createElement('span'); st.className = 'st'; st.textContent = word;
          $np('.np-src').append(dot, st);
        }
        eq.hidden = !d.playing || !!d.muted;
        const title = p.t || clean(d.title, host);
        // A new song (not a pause or play) settles its title in.
        if (was && lastSong !== title) { name.classList.remove('sp-new'); void name.offsetWidth; name.classList.add('sp-new'); }
        lastSong = title;
        name.textContent = title;
        artist.textContent = p.a || '';
        pp.innerHTML = d.playing ? pause : play;
        pp.title = d.playing ? 'Pause' : 'Play';
        prev.disabled = !p.prev;
        next.disabled = !p.next;
        prev.title = p.prev ? 'Previous' : 'Previous (this page has none)';
        next.title = p.next ? 'Next' : 'Next (this page has none)';
        pos = p.dur > 0 ? { cur: p.cur || 0, dur: p.dur, rate: d.playing ? (p.rate || 1) : 0, at: performance.now() } : null;
        bar.hidden = !pos;
        showPos();
      }
      tick();
      // The widget fits itself to what it shows (widget.js does that on the search box's input).
      if (was !== !np.hidden) { const q = document.getElementById('q'); if (q) q.dispatchEvent(new Event('input')); }
    });
  });

  // The header moves the widget: Vireo drags the window (the way Windows drags a title bar).
  document.addEventListener('mousedown', (e) => {
    if (e.button !== 0 || !host) return;
    const head = e.target.closest && e.target.closest('.head');
    if (!head || e.target.closest('button:not(.profile), .avatar, input')) return;
    host.postMessage({ name: 'drag' });
  });
})();
