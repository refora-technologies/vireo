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
    onHiding: on('hiding'),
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
    // Profiles: Apps shows one profile's apps at a time.
    getProfiles: () => call('getProfiles'),
    showProfile: (id) => call('showProfile', id),
    openProfileBrowser: (id) => call('openProfileBrowser', id),
    addProfile: () => call('addProfile'),
    onProfiles: on('profiles'),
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
      /* Now playing (design/v130-now-playing.png, A): the playing page's picture fills the card under a dark shade and a
         glass edge; the site's icon and name (small moving bars while it plays), where it plays ("This tab" or the app's
         name), the title and artist, a large round pause, and previous / the wavy line of where it is / next. Without a
         picture the card is glass tinted by the site's colour. Clicking it brings what plays in front. */
      .np { position: relative; margin: 2px 12px 8px; height: 148px; border-radius: 18px; overflow: hidden; cursor: pointer;
        background: rgba(255,255,255,.065); box-shadow: 0 8px 24px rgba(0,0,0,.4); animation: npIn .32s var(--out, ease-out); }
      .np[hidden] { display: none; }
      @keyframes npIn { from { opacity: 0; transform: translateY(-4px); } }
      .np-art { position: absolute; inset: 0; }
      .np-pic { width: 100%; height: 100%; object-fit: cover; display: block; transform: scale(1.02); transition: transform .4s var(--flow, ease-out); }
      .np:hover .np-pic { transform: scale(1.05); }
      .np-art.plain { background: radial-gradient(90% 130% at 12% 20%, var(--wash, rgba(87,214,166,.28)), transparent 70%); }
      .np-art.plain .np-pic { display: none; }
      .np::before { content: ""; position: absolute; inset: 0; z-index: 1; pointer-events: none;
        background: linear-gradient(90deg, rgba(8,12,11,.86) 0%, rgba(8,12,11,.55) 55%, rgba(8,12,11,.25) 100%), linear-gradient(0deg, rgba(8,12,11,.6), transparent 60%); }
      .np.plain-card::before { background: linear-gradient(0deg, rgba(8,12,11,.35), transparent 70%); }
      .np::after { content: ""; position: absolute; inset: 0; z-index: 3; border-radius: inherit; pointer-events: none;
        box-shadow: inset 0 0 0 1px rgba(255,255,255,.16), inset 0 1px 0 rgba(255,255,255,.22); }
      .np-head { position: absolute; z-index: 2; left: 14px; right: 14px; top: 12px; display: flex; align-items: center; gap: 8px; min-width: 0; }
      .np-badge { width: 20px; height: 20px; border-radius: 6px; object-fit: contain; flex: none; }
      .np-badge[hidden], .np-glyph[hidden] { display: none; }
      .np-glyph { width: 20px; height: 20px; fill: #e8eaed; flex: none; }
      .np-src { display: flex; align-items: center; gap: 6px; min-width: 0; font-size: 12px; font-weight: 600; color: #f1f3f4; white-space: nowrap; overflow: hidden; }
      .np-src .dot { width: 3px; height: 3px; border-radius: 50%; background: rgba(232,234,237,.5); flex: none; }
      .np-src .st { font-weight: 400; color: #d7dedb; }
      .np-site { overflow: hidden; text-overflow: ellipsis; }
      .np-eq { display: inline-flex; gap: 2px; align-items: flex-end; height: 10px; flex: none; }
      .np-eq[hidden] { display: none; }
      .np-eq i { width: 2px; height: 10px; border-radius: 1px; background: #57d6a6; display: block; transform-origin: 50% 100%; animation: npEq .9s ease-in-out infinite alternate; }
      .np-eq i:nth-child(1) { animation-delay: -.45s; } .np-eq i:nth-child(2) { animation-duration: .7s; } .np-eq i:nth-child(3) { animation-delay: -.2s; animation-duration: 1.1s; }
      @keyframes npEq { from { transform: scaleY(.3); } to { transform: scaleY(1); } }
      .np-where { margin-left: auto; flex: none; height: 22px; padding: 0 9px 0 7px; border-radius: 11px; border: 0; display: flex; align-items: center; gap: 6px;
        font-family: inherit; font-size: 11.5px; font-weight: 500; color: #f1f3f4; cursor: pointer; background: rgba(255,255,255,.16); backdrop-filter: blur(8px);
        box-shadow: inset 0 0 0 1px rgba(255,255,255,.18); max-width: 46%; transition: background-color .15s var(--flow, ease-out); }
      .np-where:hover { background: rgba(255,255,255,.26); }
      .np-where svg { width: 12px; height: 12px; fill: none; stroke: currentColor; stroke-width: 1.6; flex: none; }
      .np-where span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
      .np-meta { position: absolute; z-index: 2; left: 14px; right: 76px; top: 56px; min-width: 0; }
      .np-n { font-weight: 600; font-size: 15px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; color: #f1f3f4; text-shadow: 0 1px 6px rgba(0,0,0,.5); }
      .np-a { margin-top: 2px; font-size: 12.5px; color: #d7dedb; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
      .np-a:empty { display: none; }
      /* The title settles in when the song changes (the card itself surfaced with npIn). */
      .np-n.sp-new { animation: npName .34s var(--flow, ease-out); }
      @keyframes npName { from { opacity: 0; transform: translateY(4px); } }
      .np-btn { width: 30px; height: 30px; border-radius: 50%; border: 0; padding: 0; background: none; color: #f1f3f4; display: grid; place-items: center; flex: none;
        cursor: pointer; transition: background-color .15s var(--flow, ease-out), transform .15s var(--flow, ease-out); }
      .np-btn:hover { background: rgba(255,255,255,.14); }
      .np-btn:active { transform: scale(.92); }
      .np-btn:disabled { opacity: .4; cursor: default; background: none; transform: none; }
      .np-btn svg { width: 15px; height: 15px; fill: currentColor; stroke: none; }
      .np-pp { position: absolute; z-index: 2; right: 14px; top: 52px; width: 48px; height: 48px; background: #f1f3f4; color: #111317; box-shadow: 0 4px 14px rgba(0,0,0,.45); }
      .np-pp:hover { background: #fff; }
      .np-pp svg { width: 19px; height: 19px; }
      .np-ctl { position: absolute; z-index: 2; left: 8px; right: 8px; bottom: 9px; display: flex; align-items: center; gap: 6px; }
      /* Where it is: the part played is a gentle wave (still when paused), the rest a thin line, a knob between. */
      .np-bar { position: relative; flex: 1; height: 20px; --p: 0%; }
      .np-bar[hidden] { display: block; visibility: hidden; }
      .np-bar::before { content: ""; position: absolute; left: 0; right: 0; top: 9px; height: 2.4px; border-radius: 2px; background: rgba(238,243,241,.32); }
      .np-wave { position: absolute; left: 0; top: 3px; height: 14px; width: var(--p); overflow: hidden; transition: width .5s linear;
        background: url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='20' height='14'%3E%3Cpath d='M0 7 Q5 2 10 7 T20 7' stroke='%23eef3f1' stroke-width='2.4' fill='none'/%3E%3C/svg%3E") 0 0 / 20px 14px repeat-x;
        animation: npWave 1.2s linear infinite; }
      .np.still .np-wave { animation: none; background: linear-gradient(#eef3f1, #eef3f1) 0 5.8px / 100% 2.4px no-repeat; }
      @keyframes npWave { to { background-position: 20px 0; } }
      .np-knob { position: absolute; top: 4px; left: var(--p); width: 12px; height: 12px; margin-left: -6px; border-radius: 50%; background: #eef3f1;
        box-shadow: 0 1px 4px rgba(0,0,0,.4); transition: left .5s linear; }
      @media (prefers-reduced-motion: reduce) { .np, .np-n.sp-new { animation: none; } .np-eq i, .np-wave { animation: none; } .np-wave, .np-knob, .np-pic { transition: none; } }
      /* The Island (his pick from the prototype, 2026-12-14): a small black pill while something plays (its picture, title and
         artist, moving bars); resting the pointer on it (150 ms; passing over does nothing) opens it into the card above, in
         place and over the apps, so the window keeps its size. It closes 300 ms after the pointer leaves, or on Escape. */
      .isl { position: relative; z-index: 6; height: 40px; margin: 2px 12px 8px; outline: none; animation: npIn .32s var(--out, ease-out); }
      .isl[hidden] { display: none; }
      .isl .pill { margin: 0 auto; width: fit-content; max-width: 100%; height: 40px; border-radius: 20px; background: #000; color: #fff; display: flex; align-items: center;
        gap: 10px; padding: 0 14px 0 6px; box-sizing: border-box; cursor: pointer; box-shadow: 0 6px 18px -6px rgba(0,0,0,.6), inset 0 0 0 1px rgba(255,255,255,.08);
        transition: opacity .16s ease-out; }
      .isl .pa { width: 28px; height: 28px; border-radius: 50%; overflow: hidden; flex: none; background: rgba(255,255,255,.12); display: grid; place-items: center; }
      .isl .pa img { width: 100%; height: 100%; object-fit: cover; display: block; }
      .isl .pa.ic img { width: 16px; height: 16px; border-radius: 3px; object-fit: contain; }
      .isl .pa svg { width: 15px; height: 15px; fill: #e8eaed; }
      .isl .pt { font-size: 12.5px; font-weight: 500; max-width: 210px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; -webkit-mask: linear-gradient(90deg, #000 85%, transparent); mask: linear-gradient(90deg, #000 85%, transparent); }
      .isl .wave { display: flex; gap: 2px; align-items: center; height: 16px; flex: none; }
      .isl .wave i { width: 2.5px; border-radius: 2px; background: #57d6a6; animation: npEq 1s ease-in-out infinite alternate; }
      .isl .pill.paused .wave i { animation: none; opacity: .4; background: #fff; }
      .isl > .np { position: absolute; left: 0; right: 0; top: 0; margin: 0; animation: none; box-shadow: 0 18px 40px -12px rgba(0,0,0,.8);
        clip-path: inset(0 var(--cx, 40%) var(--cy, 108px) var(--cx, 40%) round 20px); opacity: 0; pointer-events: none;
        transition: clip-path .2s cubic-bezier(.4,0,.2,1), opacity .12s ease-in .08s; }
      .isl.up > .np { top: auto; bottom: 0; clip-path: inset(var(--cy, 108px) var(--cx, 40%) 0 var(--cx, 40%) round 20px); }
      .isl > .np > :not(.np-art) { opacity: 0; transition: opacity .12s ease-out; }
      .isl.on .pill { opacity: 0; }
      .isl.on > .np { clip-path: inset(0 0 0 0 round 18px); opacity: 1; pointer-events: auto; transition: clip-path .26s cubic-bezier(.23,1,.32,1), opacity .06s linear; }
      .isl.on > .np > :not(.np-art) { opacity: 1; transition: opacity .2s ease-out .08s; }
      .isl.still > .np, .isl.still > .np * { transition: none !important; }
      /* Open, it is the Ambient look: the picture blurred behind, the cover small on the left. */
      .isl .np-art .np-pic, .isl .np:hover .np-pic { filter: blur(26px) saturate(1.5); transform: scale(1.4); }
      .isl .np:not(.plain-card)::before { background: linear-gradient(rgba(0,0,0,.2), rgba(0,0,0,.55)); }
      .np-thumb { position: absolute; z-index: 2; left: 14px; top: 44px; width: 56px; height: 56px; border-radius: 12px; overflow: hidden; display: none;
        box-shadow: 0 10px 24px -6px rgba(0,0,0,.65), inset 0 0 0 1px rgba(255,255,255,.1); }
      .np-thumb img { width: 100%; height: 100%; object-fit: cover; display: block; }
      .isl .np:not(.plain-card) .np-thumb { display: block; }
      .isl .np:not(.plain-card) .np-meta { left: 82px; top: 52px; }
      .isl:focus-visible .pill { outline: 2px solid #57d6a6; outline-offset: 2px; }
      @media (prefers-reduced-motion: reduce) { .isl { animation: none; } .isl > .np, .isl.on > .np, .isl.up > .np { clip-path: none !important; transition: opacity .15s !important; } .isl .wave i { animation: none; } }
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
    // The pin as a row in the options too: under 340 px wide the header keeps only Options, Minimize and Close (the
    // name needs the room), and the pin is found here.
    const top = document.getElementById('swTop');
    if (top && top.closest('.row')) {
      const row = document.createElement('div');
      row.className = 'row';
      row.title = 'Apps stays open beside the browser instead of going when you click back into it.';
      row.innerHTML = '<span>Keep open with the browser</span><button class="sw" id="swKeepBoth"><i></i></button>';
      top.closest('.row').before(row);
      const sw = row.querySelector('.sw');
      const pin = document.getElementById('btnKeepBoth');
      const read = () => call('getKeepBoth').then((on) => { sw.classList.toggle('on', !!on); pin?.classList.toggle('on', !!on); });
      read();
      document.getElementById('btnPrefs')?.addEventListener('click', read);
      sw.addEventListener('click', () => call('setKeepBoth', !sw.classList.contains('on')).then(read));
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
    np.className = 'np'; // shown whenever the Island is (inside it, opened by resting on the pill)
    const icon = (d) => `<svg viewBox="0 0 24 24">${d}</svg>`;
    const prevIcon = icon('<rect x="5" y="6" width="2.2" height="12" rx="1"/><path d="M19 6.5v11L9 12z"/>');
    const nextIcon = icon('<rect x="16.8" y="6" width="2.2" height="12" rx="1"/><path d="M5 6.5v11L15 12z"/>');
    const pause = icon('<rect x="6.5" y="5" width="3.8" height="14" rx="1.2"/><rect x="13.7" y="5" width="3.8" height="14" rx="1.2"/>');
    const play = icon('<path d="M8 5.5v13l10.5-6.5z"/>');
    const tabIcon = '<svg viewBox="0 0 16 16"><rect x="2" y="3.5" width="12" height="9" rx="1.8"/><path d="M2 6.5h12"/></svg>';
    np.innerHTML =
      '<div class="np-art"><img class="np-pic" alt=""></div><div class="np-thumb"><img alt=""></div>' +
      '<div class="np-head"><img class="np-badge" alt=""><svg class="np-glyph" viewBox="0 0 24 24" hidden><path d="M10 4v10.6A3.5 3.5 0 1 0 12 18V8h5V4z"/></svg>' +
      '<div class="np-src"><span class="np-site"></span><span class="np-eq"><i></i><i></i><i></i></span></div>' +
      `<button class="np-where" title="Show it">${tabIcon}<span>This tab</span></button></div>` +
      '<div class="np-meta"><div class="np-n"></div><div class="np-a"></div></div>' +
      `<button class="np-btn np-pp" title="Pause">${pause}</button>` +
      `<div class="np-ctl"><button class="np-btn np-prev" title="Previous">${prevIcon}</button>` +
      '<div class="np-bar" hidden><div class="np-wave"></div><div class="np-knob"></div></div>' +
      `<button class="np-btn np-next" title="Next">${nextIcon}</button></div>`;
    np.title = 'Show it (right-click: mute)';
    const isl = document.createElement('div');
    isl.className = 'isl'; isl.hidden = true; isl.tabIndex = 0;
    isl.setAttribute('role', 'group');
    isl.innerHTML = '<div class="pill" title="Show it (right-click: mute)"><span class="pa"></span><span class="pt"></span><span class="wave">'
      + [8, 14, 10, 16, 7, 12].map((h, i) => `<i style="height:${h}px;animation-delay:-${(i * .17).toFixed(2)}s"></i>`).join('') + '</span></div>';
    isl.append(np);
    if (search) search.after(isl);
    const pill = isl.querySelector('.pill'), pa = isl.querySelector('.pa'), pt = isl.querySelector('.pt');
    // Opening and closing: once the pointer has rested 150 ms; 300 ms after it leaves. Moving over its own parts does not
    // start the wait again.
    let islOpen = false, islWant = null, islTimer = 0;
    const measure = () => {
      const W = isl.offsetWidth, H = np.offsetHeight || 148, pw = pill.offsetWidth;
      // Not enough room under it in the window: it opens upward instead.
      const below = window.innerHeight - isl.getBoundingClientRect().top;
      isl.classList.toggle('up', below < H + 8 && isl.getBoundingClientRect().bottom > H);
      np.style.setProperty('--cx', Math.max(0, (W - pw) / 2) + 'px');
      np.style.setProperty('--cy', Math.max(0, H - 40) + 'px');
    };
    const islSet = (on, now) => {
      if (on === islWant && !now) return;
      islWant = on;
      clearTimeout(islTimer);
      const go = () => {
        if (on === islOpen) return;
        islOpen = on;
        isl.classList.remove('still');
        measure();
        void isl.offsetWidth;
        isl.classList.toggle('on', on);
      };
      if (now) go(); else islTimer = setTimeout(go, on ? 150 : 300);
    };
    isl.addEventListener('pointerenter', () => islSet(true));
    isl.addEventListener('pointerleave', () => islSet(false));
    isl.addEventListener('focusin', () => islSet(true, true));
    isl.addEventListener('focusout', (e) => { if (!isl.contains(e.relatedTarget)) islSet(false, true); });
    isl.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && islOpen) { e.stopPropagation(); e.preventDefault(); islSet(false, true); }
      else if ((e.key === 'Enter' || e.key === ' ') && e.target === isl) { e.preventDefault(); call('mediaShow'); }
    });
    pill.addEventListener('click', () => call('mediaShow'));
    pill.addEventListener('contextmenu', (e) => { e.preventDefault(); call('mediaMute'); });
    window.addEventListener('resize', () => { if (islOpen) measure(); });
    const $np = (s) => np.querySelector(s);
    const art = $np('.np-art'), pic = $np('.np-pic'), badge = $np('.np-badge'), glyph = $np('.np-glyph');
    const site = $np('.np-site'), eq = $np('.np-eq'), name = $np('.np-n'), artist = $np('.np-a'), where = $np('.np-where span');
    const pp = $np('.np-pp'), prev = $np('.np-prev'), next = $np('.np-next'), bar = $np('.np-bar');
    // The card (or its "This tab" chip): the tab comes in front in the browser, or the app's window does.
    np.addEventListener('click', () => call('mediaShow'));
    const own = (b, what) => b.addEventListener('click', (e) => { e.stopPropagation(); call(what); });
    own(pp, 'mediaToggle');
    own(prev, 'mediaPrev');
    own(next, 'mediaNext');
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
      bar.style.setProperty('--p', `${(t / pos.dur * 100).toFixed(2)}%`);
    };
    const tick = () => {
      clearInterval(posTimer);
      if (pos && pos.rate && pos.dur && !isl.hidden && document.visibilityState === 'visible') posTimer = setInterval(showPos, 500);
    };
    document.addEventListener('visibilitychange', tick);

    const clean = (t, host) => String(t || '').replace(/^\(\d+\)\s*/, '').replace(/\s+[-|·]\s+(YouTube|YouTube Music|Spotify|SoundCloud)$/i, '').trim() || host;
    let lastSong = '', lastKey = '';
    window.prism.onNowPlaying((d) => {
      const key = d ? JSON.stringify(d) : '';
      if (key === lastKey) return;
      const was = !isl.hidden;
      lastKey = key;
      isl.hidden = !d;
      if (!d) { islOpen = false; islWant = null; clearTimeout(islTimer); isl.classList.remove('on'); }
      if (d) {
        const p = d.page || {};
        const host = String(d.host || '').replace(/^www\./, '');
        // The picture, with the site's logo on its corner; or the site's own icon (a note when it has none).
        const picture = p.art || '';
        if (picture) { if (pic.getAttribute('src') !== picture) pic.src = picture; art.classList.remove('plain'); }
        else { pic.removeAttribute('src'); art.classList.add('plain'); }
        np.classList.toggle('plain-card', art.classList.contains('plain'));
        const th = $np('.np-thumb img');
        if (picture) { if (th.getAttribute('src') !== picture) th.src = picture; } else th.removeAttribute('src');
        pic.onerror = () => { art.classList.add('plain'); np.classList.add('plain-card'); };
        if (d.icon) { if (badge.getAttribute('src') !== d.icon) badge.src = d.icon; badge.hidden = false; } else badge.hidden = true;
        glyph.hidden = !!d.icon;
        where.textContent = d.app || 'This tab';
        $np('.np-where').title = d.app ? `Show ${d.app}` : 'Show the tab';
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
        np.classList.toggle('still', !d.playing);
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
        // The pill: the picture (or the site's icon, or a note), the title and artist, bars that move while it plays.
        const thumb = picture || d.icon || '';
        if (pa.dataset.src !== thumb) {
          pa.dataset.src = thumb;
          pa.classList.toggle('ic', !picture && !!d.icon);
          pa.innerHTML = thumb ? '<img alt="">' : '<svg viewBox="0 0 24 24"><path d="M10 4v10.6A3.5 3.5 0 1 0 12 18V8h5V4z"/></svg>';
          if (thumb) { const im = pa.querySelector('img'); im.src = thumb; im.onerror = () => { im.remove(); }; }
        }
        pt.textContent = p.a ? `${title} \u00b7 ${p.a}` : title;
        isl.setAttribute('aria-label', `Now playing: ${pt.textContent}${d.playing ? '' : ', paused'}`);
        pill.classList.toggle('paused', !d.playing || !!d.muted);
        if (!was) { isl.classList.add('still'); }
        else if (islOpen) requestAnimationFrame(measure);
        pos = p.dur > 0 ? { cur: p.cur || 0, dur: p.dur, rate: d.playing ? (p.rate || 1) : 0, at: performance.now() } : null;
        bar.hidden = !pos;
        showPos();
      }
      tick();
      // The widget fits itself to what it shows (widget.js does that on the search box's input).
      if (was !== !isl.hidden) { const q = document.getElementById('q'); if (q) q.dispatchEvent(new Event('input')); }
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
