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
      .np { display: flex; align-items: center; gap: 10px; margin: 2px 14px 6px; padding: 7px 8px 7px 12px; border-radius: 12px; background: rgba(255,255,255,.06); animation: npIn .32s var(--out, ease-out); }
      .np[hidden] { display: none; }
      @keyframes npIn { from { opacity: 0; transform: translateY(-4px); } }
      .np { transition: background-color .2s var(--flow, ease-out); }
      .np:hover { background: rgba(255,255,255,.09); }
      .np .np-t { flex: 1; min-width: 0; cursor: pointer; }
      /* The title settles in when the song changes (the row itself surfaced with npIn). */
      .np .np-n.sp-new { animation: npName .34s var(--flow, ease-out); }
      @keyframes npName { from { opacity: 0; transform: translateY(4px); } }
      @media (prefers-reduced-motion: reduce) { .np, .np .np-n.sp-new { transition: none; animation: none; } }
      .np .np-k { font-size: 11px; color: var(--muted); }
      .np .np-n { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
      .np .c svg { fill: currentColor; stroke: none; }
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
    np.innerHTML = '<div class="np-t" title="Open in the browser"><div class="np-k">Now playing</div><div class="np-n"></div></div><button class="c np-m" title="Mute"></button><button class="c np-b" title="Pause"></button>';
    if (search) search.after(np);
    const pause = '<svg viewBox="0 0 24 24"><rect x="6.5" y="5" width="3.6" height="14" rx="1"/><rect x="13.9" y="5" width="3.6" height="14" rx="1"/></svg>';
    const play = '<svg viewBox="0 0 24 24"><path d="M8 5.5v13l10.5-6.5z"/></svg>';
    np.querySelector('.np-t').addEventListener('click', () => call('toggleMini'));
    np.querySelector('.np-b').addEventListener('click', () => call('mediaToggle'));
    // The tab's sound: muting it leaves it playing (a muted tab says so).
    const soundOn = '<svg viewBox="0 0 24 24"><path d="M4 9.5h3.5L12 5.5v13l-4.5-4H4z"/><path d="M15.5 9a4 4 0 0 1 0 6" style="fill:none;stroke:currentColor;stroke-width:1.6;stroke-linecap:round"/></svg>';
    const soundOff = '<svg viewBox="0 0 24 24"><path d="M4 9.5h3.5L12 5.5v13l-4.5-4H4z"/><path d="M15.5 9.5l5 5m0-5l-5 5" style="fill:none;stroke:currentColor;stroke-width:1.6;stroke-linecap:round"/></svg>';
    np.querySelector('.np-m').addEventListener('click', () => call('mediaMute'));
    let lastKey = '';
    window.prism.onNowPlaying((d) => {
      const key = d ? d.title + '|' + d.playing + '|' + !!d.muted : '';
      if (key === lastKey) return;
      const was = !np.hidden;
      lastKey = key;
      np.hidden = !d;
      if (d) {
        const name = np.querySelector('.np-n'), title = d.title || d.host || '';
        // A new song (not a pause or play) settles its title in.
        if (was && name.textContent !== title) { name.classList.remove('sp-new'); void name.offsetWidth; name.classList.add('sp-new'); }
        name.textContent = title;
        const b = np.querySelector('.np-b');
        b.innerHTML = d.playing ? pause : play;
        b.title = d.playing ? 'Pause' : 'Play';
        const m = np.querySelector('.np-m');
        m.innerHTML = d.muted ? soundOff : soundOn;
        m.title = d.muted ? 'Unmute' : 'Mute';
        np.querySelector('.np-k').textContent = d.muted ? 'Now playing · muted' : 'Now playing';
      }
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
