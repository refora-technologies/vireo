// Now playing in Apps: seven players, picked in Settings or Apps' options (F, glass, by default); nowplaying.css says how
// each looks. What plays comes from Vireo every 2 seconds
// (PrismWidget.PushNowPlaying): the page's title, picture, where it is, previous and next. The Island's bars come from
// Vireo's own sound: 24 band levels about 30 times a second (Services/SoundMeter.cs), never the sound itself.
(() => {
  const api = window.prism;
  if (!api) return;
  const reduced = () => matchMedia('(prefers-reduced-motion: reduce)').matches;

  // A real spring as a CSS curve (the card opening): 0.4 s to settle, a hair of bounce.
  function spring(visual, bounce) {
    const zeta = 1 - bounce, w0 = 2 * Math.PI / visual, wd = w0 * Math.sqrt(Math.max(1e-6, 1 - zeta * zeta));
    const x = (t) => 1 - Math.exp(-zeta * w0 * t) * (Math.cos(wd * t) + zeta * w0 / wd * Math.sin(wd * t));
    let end = visual; while (end < 3 && Math.abs(1 - x(end)) > .0015) end += .01;
    const pts = []; for (let i = 0; i <= 60; i++) pts.push(+x(end * i / 60).toFixed(4));
    pts[60] = 1;
    return [`linear(${pts.join(', ')})`, Math.round(end * 1000) + 'ms'];
  }

  const svg = (d, vb = '0 0 24 24') => `<svg viewBox="${vb}">${d}</svg>`;
  // The prototype's icons (design/prototype/players.html), each player with its own set.
  const I = {
    play: svg('<path d="M8 5.5v13l10.5-6.5z"/>'),
    pause: svg('<rect x="6.5" y="5" width="3.8" height="14" rx="1.2"/><rect x="13.7" y="5" width="3.8" height="14" rx="1.2"/>'),
    prevS: svg('<rect x="5" y="6" width="2.2" height="12" rx="1"/><path d="M19 6.5v11L9 12z"/>'),
    nextS: svg('<rect x="16.8" y="6" width="2.2" height="12" rx="1"/><path d="M5 6.5v11L15 12z"/>'),
    prev: svg('<rect x="5" y="5.5" width="2.4" height="13" rx="1"/><path d="M19 6.6v10.8a1 1 0 0 1-1.5.86L9.3 13a1.2 1.2 0 0 1 0-2l8.2-5.2a1 1 0 0 1 1.5.8z"/>'),
    next: svg('<rect x="16.6" y="5.5" width="2.4" height="13" rx="1"/><path d="M5 6.6v10.8a1 1 0 0 0 1.5.86L14.7 13a1.2 1.2 0 0 0 0-2L6.5 5.8A1 1 0 0 0 5 6.6z"/>'),
    prevO: '<svg viewBox="0 0 24 24" stroke-linejoin="miter"><path d="M6.5 5v14"/><path d="M18 5.8v12.4L8.8 12z"/></svg>',
    nextO: '<svg viewBox="0 0 24 24" stroke-linejoin="miter"><path d="M17.5 5v14"/><path d="M6 5.8v12.4L15.2 12z"/></svg>',
    pauseSq: svg('<rect x="14.2" y="13" width="3.8" height="14"/><rect x="22" y="13" width="3.8" height="14"/>', '0 0 40 40'),
    playC: svg('<path d="M15.5 12.5v15L27.5 20z"/>', '0 0 40 40'),
    pauseR: svg('<rect x="6" y="4.5" width="4.4" height="15" rx="1.6"/><rect x="13.6" y="4.5" width="4.4" height="15" rx="1.6"/>'),
    prevT: svg('<rect x="5" y="5" width="1.6" height="14" rx=".6"/><path d="M19 5.4v13.2L8.4 12z"/>'),
    nextT: svg('<rect x="17.4" y="5" width="1.6" height="14" rx=".6"/><path d="M5 5.4v13.2L15.6 12z"/>'),
    prevB: svg('<rect x="5" y="5" width="3" height="14" rx=".8"/><path d="M19 5v14L8.5 12z"/>'),
    nextB: svg('<rect x="16" y="5" width="3" height="14" rx=".8"/><path d="M5 5v14L15.5 12z"/>'),
    playB: svg('<path d="M6.5 3.8v16.4L20 12z"/>'),
    pauseB: svg('<rect x="6" y="4.5" width="4" height="15" rx=".8"/><rect x="14" y="4.5" width="4" height="15" rx=".8"/>'),
    note: svg('<path d="M10 4v10.6A3.5 3.5 0 1 0 12 18V8h5V4z"/>'),
    lyric: '<svg viewBox="0 0 24 24" style="fill:none;stroke:currentColor;stroke-width:2;stroke-linecap:round"><path d="M4 6h10M4 11h7M4 16h5"/><circle cx="17" cy="16" r="2.5"/><path d="M19.5 16V7l2-1"/></svg>',
    muted: '<svg viewBox="0 0 24 24" style="fill:none;stroke:currentColor;stroke-width:2;stroke-linecap:round;stroke-linejoin:round"><path d="M11 5 6.5 9H3v6h3.5L11 19z"/><path d="m16 9.5 5 5M21 9.5l-5 5"/></svg>',
  };
  const ico = (play, pause) => `<span class="ico npx-ico">${play.replace('<svg', '<svg class="i-play"')}${pause.replace('<svg', '<svg class="i-pause"')}</span>`;
  const bars = (n, o = '', cls = '') => `<canvas class="bars ${cls}" data-viz data-n="${n}" ${o} aria-hidden="true" style="width:${Math.round(n * 4.6)}px"></canvas>`;
  const PREV = (cls, icon) => `<button class="${cls}" data-prev title="Previous" aria-label="Previous">${icon}</button>`;
  const NEXT = (cls, icon) => `<button class="${cls}" data-next title="Next" aria-label="Next">${icon}</button>`;
  const PP = (cls, inner) => `<button class="${cls}" data-pp title="Play" aria-label="Play">${inner}</button>`;
  const MUTE = `<button class="npx-mute" title="Muted: turn the sound back on" aria-label="Turn the sound back on">${I.muted}</button>`;

  // The seven players: their names (Settings says the same, Services/NowPlayingStyles.cs) and their cards.
  const STYLES = {
    A: { name: 'Black island', about: 'A small black island that opens into a dark card: the cover, a glow of its colour, bars.', html: `<div class="npx-in"><img class="cover cv" data-art alt=""><div class="tx"><b class="ellip" data-t data-new></b><span class="ellip" data-a></span></div>${bars(5, 'data-solid', 'eq')}${MUTE}
        <div class="sk" data-timeline><span data-cur></span><div class="bar" data-seek><i></i></div><span data-left></span></div>
        <div class="ctl">${PREV('', I.prevS)}${PP('', ico(I.play, I.pause))}${NEXT('', I.nextS)}</div></div>` },
    F: { name: 'Glass', about: "A photo card in milky glass over the picture's own colours, with round glass buttons.", html: '<img class="npx-wash" data-wash alt="">' +
      '<div class="npx-frame npx-rim"><div class="npx-photo"><img class="npx-site" data-site alt="" hidden><img class="npx-pic" data-art alt=""></div></div>' +
      `<div class="npx-in"><div class="npx-ttl" data-t data-new></div>${MUTE}` +
      '<div class="npx-bar" data-seek><i></i></div>' +
      '<div class="npx-times" data-timeline><span class="cur" data-cur></span><span class="left" data-left></span></div>' +
      `<div class="npx-ctl">${PREV('npx-glass s p', I.prev)}${PP('npx-glass b pp', ico(I.play, I.pause))}${NEXT('npx-glass s n', I.next)}</div></div>` },
    C: { name: 'Cover', about: 'The picture fills the card, with a film grain, a round play button and a hairline seek line.', html: `<img class="cover bgimg" data-art alt=""><div class="npx-in">${bars(5, 'data-white data-thin', 'mark')}${MUTE}
        <div class="tx"><b class="ellip" data-t data-new></b><span class="ellip" data-a></span></div>
        ${PP('pp press', ico(I.playC, I.pauseSq))}
        <div class="crow">${PREV('ib', I.prevO)}<div class="hl" data-seek><span class="af"></span><span class="tk"></span></div>${NEXT('ib', I.nextO)}</div></div>` },
    D: { name: 'Tall photo', about: 'A tall photo card with soft corners, a wave of bars and a frosted Pause button. The largest.', html: `<div class="sq"><img class="cover bgimg" data-art alt=""></div><div class="npx-in">${bars(20, 'data-white data-alt', 'mark')}${MUTE}
        <div class="meta"><div class="tx"><span class="ellip" data-a></span><b class="ellip" data-t data-new></b></div></div>
        <div class="bar" data-seek><i></i></div><div class="times" data-timeline><span data-cur0></span><span data-dur></span></div>
        <div class="ctl">${PREV('ib', I.prevS)}${PP('pause press', `<span class="ico npx-ico">${I.pauseR.replace('<svg', '<svg class="i-pause"')}${I.play.replace('<svg', '<svg class="i-play"')}</span><span data-lbl>Play</span>`)}${NEXT('ib', I.nextS)}</div></div>` },
    E: { name: 'Blue glass', about: 'Blue-grey glass over the blurred cover: the cover large on the left, the album under the artist.', html: `<img class="cover blur" data-art alt=""><div class="npx-in"><img class="cover" data-art alt=""><div class="rt"><div class="lab">${bars(7, 'data-white data-thin')}Now Listening</div><b data-t data-new></b><span class="ar ellip" data-a></span><span class="al ellip" data-al></span>
        <div class="ebar" data-seek><i></i><b2></b2></div><div class="etimes" data-timeline><span data-cur></span><span data-dur></span></div>
        <div class="ctl">${PREV('ib', I.prevT)}${PP('pp press', ico(I.play, I.pauseR))}${NEXT('ib', I.nextT)}</div></div>${MUTE}</div>` },
    I: { name: 'Light', about: 'A clean light panel: the cover, a bold title and three joined white buttons.', html: `<div class="npx-in"><img class="cover" data-art alt=""><div class="rt"><b class="ellip" data-t data-new></b><span class="ar ellip" data-a></span>
        <div class="ibar" data-seek><i></i><b2></b2></div><div class="itimes" data-timeline><span data-cur></span><span data-dur></span></div>
        <div class="iseg">${PREV('', I.prevB)}${PP('', ico(I.playB, I.pauseB))}${NEXT('', I.nextB)}</div></div>${MUTE}</div>` },
    B: { name: 'Keys', about: "Raised keys that press in, and the sound's wave as the seek line.", html: `<div class="npx-in"><div class="colm">${NEXT('key sm', I.nextS)}${PP('key light big', ico(I.play, I.pause))}${PREV('key sm', I.prevS)}</div>
        <div class="pane"><div class="tp"><div class="tx"><b class="ellip" data-t data-new></b><span class="ellip" data-a></span></div><img class="cover" data-art alt=""></div>
        <div class="lyw">${I.lyric}<div class="ly"><div class="lyl" data-lyl></div></div></div>
        <div class="wv" data-timeline><span data-cur></span><div class="wave" data-seek data-wave><span class="ph"></span></div><span data-dur></span></div></div>${MUTE}</div>` },
  };
  // The two ways it shows (Services/NowPlayingStyles.cs, Looks).
  const LOOKS = {
    island: 'A small pill above your apps while something plays; rest the pointer on it and it opens into the player.',
    open: 'The player always sits above your apps, and the apps move down to make room.',
  };
  window.vireoNowPlayingStyles = Object.fromEntries(Object.entries(STYLES).map(([k, v]) => [k, v.name]));

  document.addEventListener('DOMContentLoaded', () => {
    const search = document.querySelector('.search');
    if (!search) return;
    const [sp, spm] = spring(.4, .1);
    const box = document.createElement('div');
    box.className = 'npx s-F';
    box.id = 'npx';
    box.hidden = true;
    box.style.setProperty('--npx-spring', sp);
    box.style.setProperty('--npx-spring-ms', spm);
    box.setAttribute('role', 'group');
    box.innerHTML = '<div class="npx-halo"></div><div class="npx-pill"><span class="pa"></span><span class="pt"></span><canvas aria-hidden="true"></canvas></div><div class="npx-card"></div>';
    search.after(box);
    const $ = (s) => box.querySelector(s);
    const pill = $('.npx-pill'), pa = $('.pa'), pt = $('.pt'), canvas = $('.npx-pill canvas'), card = $('.npx-card');
    // The card's parts, found again whenever the style changes.
    let K = {};
    const all = (s) => [...card.querySelectorAll(s)];
    let style = 'A', last = null;
    function build(k) {
      style = STYLES[k] ? k : 'A';
      box.classList.forEach((c) => { if (c.startsWith('s-')) box.classList.remove(c); });
      box.classList.add('s-' + style);
      card.innerHTML = STYLES[style].html;
      K = {
        t: all('[data-t]'), a: all('[data-a]'), al: all('[data-al]'), art: all('[data-art]'), wash: all('[data-wash]'), site: card.querySelector('[data-site]'),
        pp: card.querySelector('[data-pp]'), prev: card.querySelector('[data-prev]'), next: card.querySelector('[data-next]'), mute: card.querySelector('.npx-mute'),
        seek: card.querySelector('[data-seek]'), cur: all('[data-cur]'), cur0: all('[data-cur0]'), left: all('[data-left]'), dur: all('[data-dur]'),
        lbl: card.querySelector('[data-lbl]'), lyl: card.querySelector('[data-lyl]'), wave: card.querySelector('[data-wave]'),
        viz: all('[data-viz]').map((c) => ({ c, n: +c.dataset.n, white: c.hasAttribute('data-white'), thin: c.hasAttribute('data-thin'), solid: c.hasAttribute('data-solid'),
          alt: c.hasAttribute('data-alt'), x: new Float32Array(+c.dataset.n).fill(.12), v: new Float32Array(+c.dataset.n) })),
      };
      wire();
      hzFor = null; lastKey = ''; lastTitle = '';
      if (last) show(last);
    }

    // ---- which version: the Island (a pill that opens) or Always open ----
    let look = 'island';
    const cardH = () => card.offsetHeight || 238;
    const refit = () => { const q = document.getElementById('q'); if (q) q.dispatchEvent(new Event('input')); };
    // The Island opens over the apps: the window is always tall enough for the open card under the pill.
    window.vireoNeedHeight = () => (!box.hidden && look === 'island' ? box.offsetTop + cardH() + 12 : 0);
    const useLook = (v) => {
      const was = look;
      look = v === 'open' ? 'open' : 'island';
      box.classList.toggle('open-look', look === 'open');
      box.tabIndex = look === 'island' ? 0 : -1;
      if (look === 'open') { setOpen(false, true); still(); }
      document.querySelectorAll('#segNp button').forEach((b) => b.classList.toggle('on', b.dataset.v === look));
      const la = document.getElementById('npLookAbout'); if (la) la.textContent = LOOKS[look];
      placeNpThumb();
      if (was !== look) refit();
      run();
    };
    const useStyle = (k) => {
      k = STYLES[k] ? k : 'A';
      document.querySelectorAll('#npStyles button').forEach((b) => { const on = b.dataset.s === k; b.classList.toggle('on', on); b.setAttribute('aria-checked', String(on)); });
      const sa = document.getElementById('npStyleAbout'); if (sa) sa.textContent = STYLES[k].about;
      if (k === style && card.childElementCount) return;
      build(k);
      still();
      refit();
      run();
    };
    function still() { box.classList.add('still'); requestAnimationFrame(() => requestAnimationFrame(() => box.classList.remove('still'))); }

    // ---- the Island opening and closing: after the pointer rests 150 ms; 300 ms after it leaves ----
    let open = false, want = null, timer = 0;
    function setOpen(on, now) {
      if (look !== 'island') on = false;
      if (on === want && !now) return;
      want = on;
      clearTimeout(timer);
      const go = () => {
        stopRehearsal();
        if (on === open) return;
        open = on;
        cool(); // (still being made ready: it opens from the pill all the same)
        box.classList.remove('still');
        box.classList.toggle('on', on);
        tickTimes();
        run();
      };
      if (on && !now) warm(); // not ready yet: the rest before it opens is the time for it
      if (now) go(); else timer = setTimeout(go, on ? 150 : 300);
    }

    // ---- the card made ready before it is first seen ----
    // Behind the pill the card is fully transparent, and the engine draws nothing of what cannot be seen: the first opening
    // had to decode the picture, draw every letter and button, and set up the blur, the glow and the bars in its first
    // frames, and it stuttered; later ones found it all done. So it is drawn once beforehand, at 1% (not seen), for a few
    // frames, whenever its look or its picture is new; the styles keep it as layers of its own after that (will-change).
    let warmFor = '', warmRun = 0, warmTimer = 0;
    const frames = (n) => new Promise((done) => { const step = () => (n-- > 0 ? requestAnimationFrame(step) : done()); step(); });
    async function warm() {
      clearTimeout(warmTimer);
      const ready = () => look === 'island' && !open && !box.hidden && document.visibilityState === 'visible';
      if (!ready()) return;
      const pics = [...K.art, ...K.wash].filter((im) => im.getAttribute('src'));
      const key = [style, ...pics.map((im) => im.src)].join('|');
      if (key === warmFor) return;
      warmFor = key;
      const mine = ++warmRun;
      const given = () => { if (mine === warmRun && ready()) return false; if (!open && warmFor === key) warmFor = ''; return true; }; // (opened meanwhile: that made it ready)
      // The picture decoded (a slow one is not waited for longer than this: the rest is made ready without it).
      await Promise.race([Promise.all(pics.map((im) => im.decode().catch(() => {}))), new Promise((r) => setTimeout(r, 1500))]);
      if (given()) return;
      box.classList.add('still', 'warm', 'warm-blur');
      for (const z of K.viz) draw(z, false, 0);
      await frames(2); // as it looks on its way in (blurred)...
      if (given()) return;
      box.classList.remove('warm-blur');
      await frames(2); // ...and arrived
      if (given()) return;
      cool();
      still();
      setTimeout(rehearse, 300);
    }

    // ---- the motion rehearsed once, unseen ----
    // Drawing the card once is not all: the first openings and closings after Vireo starts still stalled (about 200 ms
    // each, three times) while the graphics engine set up the shape's motion, the fading blur and the glow for the first
    // time; after that they never did. So the real opening and closing run twice beforehand with the card at 1% (not seen,
    // not clickable) and the pill as it is. A hover meanwhile ends it at once and opens for real.
    let rehearsed = false, rehearsing = 0;
    const pause = (ms) => new Promise((r) => setTimeout(r, ms));
    async function rehearse() {
      if (rehearsed || document.documentElement.dataset.noRehearse || reduced() || look !== 'island' || open || want === true || box.hidden || document.visibilityState !== 'visible') return;
      rehearsed = true;
      const mine = ++rehearsing;
      const going = () => mine === rehearsing && !open && want !== true && document.visibilityState === 'visible';
      box.classList.remove('still');
      box.classList.add('rehearse');
      for (let i = 0; i < 2 && going(); i++) {
        box.classList.add('on');
        await pause(520);
        if (!going()) break;
        box.classList.remove('on');
        await pause(420);
      }
      if (mine === rehearsing) stopRehearsal();
    }
    /** Ends a rehearsal at once, without any of it being seen to move. */
    function stopRehearsal() {
      if (!box.classList.contains('rehearse')) return;
      rehearsing++;
      box.classList.add('still');
      if (!open) box.classList.remove('on');
      box.classList.remove('rehearse');
      void card.offsetWidth;
      still();
    }
    /** Takes the preparing off at once, without any of it being seen to move. */
    function cool() {
      warmRun++;
      if (!box.classList.contains('warm')) return;
      box.classList.add('still');
      box.classList.remove('warm', 'warm-blur');
      void card.offsetWidth; // the card is behind the pill again before anything else happens
    }
    /** Soon, when nothing else is going on. */
    function warmSoon() { clearTimeout(warmTimer); warmTimer = setTimeout(() => (window.requestIdleCallback ? requestIdleCallback(warm, { timeout: 400 }) : warm()), 120); }
    box.addEventListener('pointerenter', () => setOpen(true));
    box.addEventListener('pointerleave', () => setOpen(false));
    box.addEventListener('focusin', () => setOpen(true, true));
    box.addEventListener('focusout', (e) => { if (!box.contains(e.relatedTarget)) setOpen(false, true); });
    box.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && open) { e.stopPropagation(); e.preventDefault(); setOpen(false, true); }
      else if ((e.key === 'Enter' || e.key === ' ') && e.target === box) { e.preventDefault(); api.mediaShow(); }
    });

    // ---- what the buttons do ----
    // The card itself: what plays comes in front (its tab, or its app's window). Right-click: mute or unmute.
    card.addEventListener('click', (e) => { if (!e.target.closest('button, [data-seek]')) api.mediaShow(); });
    pill.addEventListener('click', () => api.mediaShow());
    box.addEventListener('contextmenu', (e) => { e.preventDefault(); api.mediaMute(); });
    const own = (b, fn) => b && b.addEventListener('click', (e) => { e.stopPropagation(); if (!b.disabled) fn(); });

    // ---- where it is: told every 2 seconds, carried on between by its own speed ----
    let pos = null, posTimer = 0, dragging = false;
    const mm = (s) => { s = Math.max(0, Math.floor(s)); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = String(s % 60).padStart(2, '0'); return h ? `${h}:${String(m).padStart(2, '0')}:${x}` : `${m}:${x}`; };
    const mm0 = (s) => { s = Math.max(0, Math.floor(s)); return String(Math.floor(s / 60)).padStart(2, '0') + ':' + String(s % 60).padStart(2, '0'); };
    const now = () => (pos ? Math.min(pos.dur, pos.cur + (pos.rate ? (performance.now() - pos.at) / 1000 * pos.rate : 0)) : 0);
    function paintAt(t) {
      if (!pos || !K.seek) return;
      const f = Math.min(1, Math.max(0, t / pos.dur));
      K.seek.style.setProperty('--f', (f * 100).toFixed(2) + '%');
      K.seek.setAttribute('aria-valuenow', String(Math.round(t)));
      K.seek.setAttribute('aria-valuetext', `${mm(t)} of ${mm(pos.dur)}`);
      K.cur.forEach((e) => { e.textContent = mm(t); });
      K.cur0.forEach((e) => { e.textContent = mm0(t); });
      K.left.forEach((e) => { e.textContent = '-' + mm(pos.dur - t); });
      K.dur.forEach((e) => { e.textContent = mm(pos.dur); });
      if (K.wave) { const is = K.wave.querySelectorAll('i'), n = Math.round(f * is.length); is.forEach((x, i) => x.classList.toggle('p', i < n)); K.wave.querySelector('.ph').style.left = (f * 100).toFixed(2) + '%'; }
    }
    function tickTimes() { if (pos && !dragging) paintAt(now()); }
    const cardShown = () => !box.hidden && (look === 'open' || open) && document.visibilityState === 'visible';
    function keepTime() {
      clearInterval(posTimer);
      if (pos && pos.rate && cardShown()) posTimer = setInterval(tickTimes, 250);
    }

    // The card's buttons and seek line, wired each time the card is made.
    function wire() {
      own(K.pp, () => { box.classList.toggle('playing'); api.mediaToggle(); }); // the icon answers at once; Vireo confirms
      own(K.prev, () => api.mediaPrev());
      own(K.next, () => api.mediaNext());
      own(K.mute, () => api.mediaMute());
      const bar = K.seek;
      if (!bar) return;
      bar.setAttribute('role', 'slider');
      bar.setAttribute('aria-label', 'Where it is');
      // Seeking: press and drag along the line; letting go moves the page there.
      const at = (e) => { const r = bar.getBoundingClientRect(); return Math.min(1, Math.max(0, (e.clientX - r.left) / r.width)); };
      bar.addEventListener('pointerdown', (e) => {
        if (!pos || e.button !== 0) return;
        e.stopPropagation();
        dragging = true;
        bar.setPointerCapture(e.pointerId);
        bar.classList.add('drag');
        paintAt(at(e) * pos.dur);
      });
      bar.addEventListener('pointermove', (e) => { if (dragging) paintAt(at(e) * pos.dur); });
      bar.addEventListener('pointerup', (e) => {
        if (!dragging) return;
        dragging = false;
        bar.classList.remove('drag');
        const f = at(e);
        pos = { ...pos, cur: f * pos.dur, at: performance.now() };
        api.mediaSeek(f);
        tickTimes();
      });
      bar.addEventListener('pointercancel', () => { dragging = false; bar.classList.remove('drag'); tickTimes(); });
      bar.addEventListener('click', (e) => e.stopPropagation());
      bar.addEventListener('keydown', (e) => {
        if (!pos || (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight')) return;
        e.preventDefault();
        const t = Math.min(pos.dur, Math.max(0, now() + (e.key === 'ArrowRight' ? 10 : -10)));
        pos = { ...pos, cur: t, at: performance.now() };
        api.mediaSeek(t / pos.dur);
        tickTimes();
      });
    }

    // ---- the picture's colours: a light pastel (F's veil, the pill), a deeper glow (A), a dark ink (C's pause) ----
    const DEFAULT = { hz: '170 182 206', glow: '120 150 200', ink: '#1d2433', vz1: '#9fd8ff', vz2: '#ffe2b0' };
    let hzFor = null;
    function hsl(r, g, b) {
      r /= 255; g /= 255; b /= 255;
      const mx = Math.max(r, g, b), mn = Math.min(r, g, b), l = (mx + mn) / 2, d = mx - mn;
      let h = 0, s = 0;
      if (d) {
        s = d / (1 - Math.abs(2 * l - 1));
        h = mx === r ? ((g - b) / d) % 6 : mx === g ? (b - r) / d + 2 : (r - g) / d + 4;
        h *= 60; if (h < 0) h += 360;
      }
      return [h, s, l];
    }
    function rgb(h, s, L) {
      const c = (1 - Math.abs(2 * L - 1)) * s, x = c * (1 - Math.abs((h / 60) % 2 - 1)), m = L - c / 2;
      const [a, b, cc] = h < 60 ? [c, x, 0] : h < 120 ? [x, c, 0] : h < 180 ? [0, c, x] : h < 240 ? [0, x, c] : h < 300 ? [x, 0, c] : [c, 0, x];
      return [Math.round((a + m) * 255), Math.round((b + m) * 255), Math.round((cc + m) * 255)];
    }
    function colours(r, g, b) {
      const [h, s] = hsl(r, g, b);
      const sp = (x) => x.join(' '), hex = (x) => '#' + x.map((v) => v.toString(16).padStart(2, '0')).join('');
      return {
        hz: sp(rgb(h, Math.min(.45, Math.max(.2, s)), .72)),
        glow: sp(rgb(h, Math.min(.85, Math.max(.45, s * 1.2)), .55)),
        ink: hex(rgb(h, Math.min(.6, Math.max(.25, s)), .16)),
        vz1: hex(rgb(h, Math.min(.9, Math.max(.55, s * 1.3)), .7)),
        vz2: hex(rgb((h + 40) % 360, .85, .82)),
      };
    }
    function setColours(c) { for (const [k, v] of Object.entries(c)) box.style.setProperty('--' + k, v); }
    function colourFrom(srcs) {
      const key = srcs.join('|');
      if (key === hzFor) return;
      hzFor = key;
      setColours(DEFAULT);
      const tryOne = (i) => {
        if (i >= srcs.length || hzFor !== key) return;
        const probe = new Image();
        probe.crossOrigin = 'anonymous';
        probe.onload = () => {
          if (hzFor !== key) return;
          try {
            const c = document.createElement('canvas'); c.width = c.height = 12;
            const g = c.getContext('2d'); g.drawImage(probe, 0, 0, 12, 12);
            const px = g.getImageData(0, 0, 12, 12).data;
            let r = 0, gg = 0, b = 0, n = 0;
            for (let k = 0; k < px.length; k += 4) { if (px[k + 3] < 40) continue; r += px[k]; gg += px[k + 1]; b += px[k + 2]; n++; }
            if (!n) return tryOne(i + 1);
            setColours(colours(r / n, gg / n, b / n));
          } catch { tryOne(i + 1); } // the picture's site does not allow reading it
        };
        probe.onerror = () => tryOne(i + 1);
        probe.src = srcs[i];
      };
      tryOne(0);
    }

    // ---- the bars: Vireo's own sound, 24 bands, each against its own recent loudest ----
    const NB = 24;
    const band = new Float32Array(NB), ceil = new Float32Array(NB).fill(-40), slow = new Float32Array(NB).fill(-120);
    const pillViz = { c: canvas, n: 5, white: true, x: new Float32Array(5).fill(.12), v: new Float32Array(5) };
    let levelsAt = 0, playing = false, muted = false, raf = 0;
    api.onLevels?.((db) => {
      if (!Array.isArray(db) || db.length !== NB) return;
      levelsAt = performance.now();
      for (let b = 0; b < NB; b++) {
        const v = +db[b];
        ceil[b] = Math.max(v, ceil[b] - .04 * 2, -60); // its own loudest, slowly forgotten (levels come at 30 a second)
        slow[b] = slow[b] < -100 ? v : slow[b] + (v - slow[b]) * .08; // its usual level over about half a second
        const floor = ceil[b] - 30;
        const level = Math.min(1, Math.max(0, (v - floor) / (ceil[b] - floor))) ** 1.3;
        // How loud against the band's usual: beats and changes lift the bars, not only loudness (a steady song still moves them).
        const lift = Math.min(1, Math.max(0, .45 + (v - slow[b]) / 9));
        band[b] = .5 * level + .5 * lift;
      }
    });
    const cssVar = (n) => getComputedStyle(box).getPropertyValue(n).trim();
    function draw(z, live, t) {
      const { c, n } = z, dpr = devicePixelRatio || 1, W = c.clientWidth, H = c.clientHeight;
      if (!W || !H) return;
      if (c.width !== Math.round(W * dpr)) { c.width = Math.round(W * dpr); c.height = Math.round(H * dpr); }
      const g = c.getContext('2d');
      g.setTransform(dpr, 0, 0, dpr, 0, 0); g.clearRect(0, 0, W, H);
      const gr = z.thin ? 1.9 : z.alt ? .78 : z.solid ? 1 : .62, w = W / (n + (n - 1) * gr), gap = w * gr;
      const cv = (v) => getComputedStyle(z.host || box).getPropertyValue(v).trim();
      if (z.white) g.fillStyle = '#fff';
      else if (z.solid) g.fillStyle = `rgb(${cv('--glow').replace(/ /g, ',')})`;
      else { const grad = g.createLinearGradient(0, 0, W, 0); grad.addColorStop(0, cv('--vz1') || '#9fd8ff'); grad.addColorStop(1, cv('--vz2') || '#ffe2b0'); g.fillStyle = grad; }
      for (let i = 0; i < n; i++) {
        // Every player's bars rise in the middle and stay small at the ends: a soft bell over the row. The middle bars take
        // the low and middle of the sound (where most of it is), the ends the highs; the two halves take neighbouring bands,
        // so the row moves rather than mirroring itself.
        const mid = (n - 1) / 2, d = n > 1 ? Math.abs(i - mid) / mid : 0;
        const bell = .26 + .74 * Math.cos(d * Math.PI / 2) ** 1.3;
        const b0 = Math.min(NB - 2, Math.floor(d * (NB - 1) * .86) + (i > mid ? 1 : 0)), b1 = Math.min(NB - 1, b0 + Math.max(1, Math.round(NB / Math.max(2, n))));
        let e = 0; for (let b = b0; b <= b1; b++) e = Math.max(e, band[b]);
        // D's mark keeps its uneven wave, inside the same bell. Paused: low, slow breathing, still in the bell.
        const rough = z.alt ? .55 + .45 * Math.abs(Math.sin(i * 2.17 + 1.3) * Math.cos(i * .71)) : 1;
        const target = live ? bell * rough * (.16 + .84 * e) : bell * rough * (.2 + .06 * (1 + Math.sin(t * 1.6 + i * .8)));
        const stiff = target > z.x[i] ? .32 : .12; // a small spring: quick up, softer down
        z.v[i] = (z.v[i] + (target - z.x[i]) * stiff) * .62; z.x[i] = Math.max(.06, Math.min(1.05, z.x[i] + z.v[i]));
        const h = Math.max(w, z.x[i] * H);
        g.globalAlpha = z.alt ? (i % 3 === 1 ? .62 : .95) : live ? .6 + .4 * Math.min(1, z.x[i] * 1.4) : .6;
        g.beginPath(); g.roundRect(i * (w + gap), (H - h) / 2, w, h, w / 2); g.fill();
      }
      g.globalAlpha = 1;
    }
    const pillShown = () => !box.hidden && look === 'island' && !open && document.visibilityState === 'visible';
    const cardBars = () => cardShown() && K.viz && K.viz.length > 0 && !muted;
    function frame(ts) {
      raf = 0;
      const p = pillShown(), c = cardBars();
      if (!p && !c) return;
      const live = playing && !muted && performance.now() - levelsAt < 400, t = ts / 1000;
      pillViz.white = style === 'F';
      if (p) draw(pillViz, live, t);
      if (c) for (const z of K.viz) draw(z, live, t);
      if (reduced() && !(playing && !muted)) return; // still bars, drawn once
      raf = requestAnimationFrame(frame);
    }
    function run() {
      keepTime();
      if ((pillShown() || cardBars()) && !raf) raf = requestAnimationFrame(frame);
    }
    document.addEventListener('visibilitychange', () => { run(); if (document.visibilityState === 'visible') warmSoon(); else { stopRehearsal(); cool(); warmFor = ''; } }); // hidden, the engine lets its drawings go

    // ---- what plays ----
    const clean = (t, host) => String(t || '').replace(/^\(\d+\)\s*/, '').replace(/\s+[-|·]\s+(YouTube|YouTube Music|Spotify|SoundCloud)$/i, '').trim() || host;
    // B's wave: the song's own shape, from its title, so the same song always looks the same.
    function waveFor(title, wave = K.wave) {
      if (!wave) return;
      let s = 7; for (const ch of title) s = (s * 31 + ch.charCodeAt(0)) % 233280;
      const r = () => (s = (s * 9301 + 49297) % 233280) / 233280;
      wave.querySelectorAll('i').forEach((i) => i.remove());
      const ph = wave.querySelector('.ph');
      for (let i = 0; i < 50; i++) { const el = document.createElement('i'); el.style.height = (22 + 78 * Math.pow(r(), .8)).toFixed(0) + '%'; wave.insertBefore(el, ph); }
    }
    let lastKey = '', lastTitle = '';
    function show(d) {
      const key = JSON.stringify(d);
      if (key === lastKey) return;
      lastKey = key;
      const p = d.page || {};
      const host = String(d.host || '').replace(/^www\./, '');
      const title = p.t || clean(d.title, host);
      const by = p.a || host;
      const picture = p.art || '';
      playing = !!d.playing; muted = !!d.muted;
      box.classList.toggle('playing', playing);
      box.classList.toggle('muted', muted);
      if (K.pp) { K.pp.title = playing ? 'Pause' : 'Play'; K.pp.setAttribute('aria-label', K.pp.title); }
      if (K.lbl) K.lbl.textContent = playing ? 'Pause' : 'Play';
      // The picture (and F's backdrop made of it). None: the site's icon, large and soft (F), or the picture's colour.
      const pics = [...K.art, ...K.wash];
      for (const im of pics) {
        if (picture) { if (im.getAttribute('src') !== picture) im.src = picture; }
        else im.removeAttribute('src');
        im.onerror = () => { pics.forEach((x) => x.removeAttribute('src')); if (K.site) K.site.hidden = !d.icon; };
      }
      if (K.site) { K.site.hidden = !!picture || !d.icon; if (d.icon && K.site.getAttribute('src') !== d.icon) K.site.src = d.icon; }
      colourFrom([picture, d.icon].filter(Boolean));
      const changed = title !== lastTitle;
      if (lastTitle && changed) card.querySelectorAll('[data-new]').forEach((e) => { e.classList.remove('new'); void e.offsetWidth; e.classList.add('new'); });
      if (changed) waveFor(title);
      lastTitle = title;
      K.t.forEach((e) => { e.textContent = title; e.title = [title, p.a].filter(Boolean).join(' · '); });
      K.a.forEach((e) => { e.textContent = by; });
      K.al.forEach((e) => { e.textContent = p.al || (p.a ? host : ''); });
      if (K.lyl) {
        // B's lines: what the page says about it (no words to sing along to), the first one bright.
        const lines = [p.al, d.app || host].filter(Boolean);
        K.lyl.innerHTML = lines.map((l, i) => `<div class="${i ? '' : 'now'}"></div>`).join('');
        [...K.lyl.children].forEach((el, i) => { el.textContent = lines[i]; });
        K.lyl.style.transform = 'none'; // the first line at the top, level with the note
      }
      const where = d.app ? `in ${d.app}` : 'in its tab';
      card.title = `Show it ${where} (right-click: ${muted ? 'unmute' : 'mute'})`;
      if (K.prev) { K.prev.disabled = !p.prev; K.prev.title = p.prev ? 'Previous' : 'Previous (this page has none)'; }
      if (K.next) { K.next.disabled = !p.next; K.next.title = p.next ? 'Next' : 'Next (this page has none)'; }
      // The pill: the picture (or the site's icon, or a note), the title.
      const thumb = picture || d.icon || '';
      if (pa.dataset.src !== thumb) {
        pa.dataset.src = thumb;
        pa.classList.toggle('ic', !picture && !!d.icon);
        pa.innerHTML = thumb ? '<img alt="">' : I.note;
        if (thumb) { const im = pa.querySelector('img'); im.src = thumb; im.onerror = () => { pa.innerHTML = I.note; }; }
      }
      pt.textContent = title;
      pill.title = `${title}${p.a ? ' · ' + p.a : ''}${playing ? '' : ' (paused)'}${muted ? ' (muted)' : ''}`;
      box.setAttribute('aria-label', `Now playing: ${title}${p.a ? ', ' + p.a : ''}${playing ? '' : ', paused'}${muted ? ', muted' : ''}`);
      if (!dragging) pos = p.dur > 0 ? { cur: p.cur || 0, dur: p.dur, rate: playing ? (p.rate || 1) : 0, at: performance.now() } : null;
      box.classList.toggle('nodur', !pos);
      if (K.seek) {
        K.seek.tabIndex = pos ? 0 : -1;
        if (pos) { K.seek.setAttribute('aria-valuemin', '0'); K.seek.setAttribute('aria-valuemax', String(Math.round(pos.dur))); }
      }
      tickTimes();
      run();
      warmSoon();
    }
    api.onNowPlaying((d) => {
      const was = !box.hidden;
      box.hidden = !d;
      last = d || null;
      if (!d) {
        lastKey = '';
        stopRehearsal(); cool(); warmFor = '';
        open = false; want = null; clearTimeout(timer); box.classList.remove('on');
        pos = null; keepTime();
        if (was) refit();
        return;
      }
      show(d);
      if (!was) { still(); refit(); }
    });

    // ---- Apps' options: a "Now playing" section with the player's style and how it shows (the same settings as in Vireo's
    // Settings, Look) ----
    const minis = []; // the tiles' bar canvases (see mini)
    let sampleArt = '';
    const sec = document.getElementById('secNp');
    if (sec) {
      const pick = document.createElement('div');
      pick.className = 'np-styles';
      pick.id = 'npStyles';
      pick.setAttribute('role', 'radiogroup');
      pick.setAttribute('aria-label', 'Player style');
      pick.innerHTML = Object.entries(STYLES).map(([k, v]) => `<button role="radio" aria-checked="false" data-s="${k}" title="${v.name}: ${v.about.replace(/"/g, '&quot;')}"><span class="np-thumb" aria-hidden="true"></span><em>${v.name}</em></button>`).join('');
      sec.append(pick);
      pick.querySelectorAll('button').forEach((b) => b.querySelector('.np-thumb').append(mini(b.dataset.s)));
      new ResizeObserver(() => paintMinis()).observe(pick); // the window made narrower or wider: the tiles fit again
      const about = document.createElement('p');
      about.className = 'np-about';
      about.id = 'npStyleAbout';
      about.setAttribute('aria-live', 'polite');
      sec.append(about);
      pick.querySelectorAll('button').forEach((b) => b.addEventListener('click', (e) => { e.stopPropagation(); useStyle(b.dataset.s); api.savePrefs({ nowPlayingStyle: style }); }));
      const row = document.createElement('div');
      row.className = 'row';
      row.title = 'Island: a small pill that opens into the player when you rest the pointer on it. Always open: the player always sits above your apps.';
      row.innerHTML = '<span>Shows as</span><div class="seg" id="segNp"><i class="thumb"></i><button class="wide" data-v="island">Island</button><button class="wide" data-v="open">Always open</button></div>';
      sec.append(row);
      const lookAbout = document.createElement('p');
      lookAbout.className = 'np-about';
      lookAbout.id = 'npLookAbout';
      sec.append(lookAbout);
      row.querySelectorAll('button').forEach((b) => b.addEventListener('click', () => { useLook(b.dataset.v); api.savePrefs({ nowPlayingLook: look }); }));
      document.getElementById('btnPrefs')?.addEventListener('click', () => requestAnimationFrame(() => { placeNpThumb(); paintMinis(); }));
      document.addEventListener('vireo:prefs-shown', () => { placeNpThumb(); paintMinis(); }); // drawn ahead (widget.js, warmPrefs)
    }
    // A tile's picture is the real player, as it looks in Apps (356 px wide), playing a sample song, made small: what
    // you see in the tile is what you get. Not live and not clickable.
    function mini(k) {
      if (!sampleArt) {
        const c = document.createElement('canvas'); c.width = c.height = 120; const g = c.getContext('2d');
        const gr = g.createLinearGradient(0, 0, 120, 120); gr.addColorStop(0, '#e0915c'); gr.addColorStop(.55, '#9a5a6e'); gr.addColorStop(1, '#2b5f6e');
        g.fillStyle = gr; g.fillRect(0, 0, 120, 120);
        g.fillStyle = 'rgba(255,255,255,.85)'; g.beginPath(); g.arc(84, 34, 12, 0, 7); g.fill();
        g.fillStyle = 'rgba(20,30,40,.55)'; g.beginPath(); g.moveTo(0, 120); g.lineTo(46, 70); g.lineTo(78, 96); g.lineTo(120, 62); g.lineTo(120, 120); g.fill();
        sampleArt = c.toDataURL();
      }
      const m = document.createElement('div');
      m.className = `npx s-${k} open-look still playing npx-mini`;
      m.inert = true;
      m.innerHTML = `<div class="npx-card">${STYLES[k].html}</div>`;
      for (const [v, val] of Object.entries(colours(150, 100, 100))) m.style.setProperty('--' + v, val);
      const q = (sel, f) => m.querySelectorAll(sel).forEach(f);
      q('[data-t]', (e) => { e.textContent = 'Evening Tide'; });
      q('[data-a]', (e) => { e.textContent = 'Harbour Lights'; });
      q('[data-al]', (e) => { e.textContent = 'Low Water'; });
      q('[data-art], [data-wash]', (e) => { e.src = sampleArt; });
      q('[data-cur]', (e) => { e.textContent = '1:04'; });
      q('[data-cur0]', (e) => { e.textContent = '01:04'; });
      q('[data-left]', (e) => { e.textContent = '-2:29'; });
      q('[data-dur]', (e) => { e.textContent = '3:33'; });
      q('[data-lbl]', (e) => { e.textContent = 'Pause'; });
      q('[data-seek]', (e) => e.style.setProperty('--f', '30%'));
      q('[data-lyl]', (e) => { e.innerHTML = '<div class="now">Low Water</div><div>music.example</div>'; });
      waveFor('Evening Tide', m.querySelector('[data-wave]'));
      m.querySelectorAll('[data-viz]').forEach((c) => minis.push({ c, host: m, n: +c.dataset.n, white: c.hasAttribute('data-white'), thin: c.hasAttribute('data-thin'),
        solid: c.hasAttribute('data-solid'), alt: c.hasAttribute('data-alt'), x: new Float32Array(+c.dataset.n).fill(.12), v: new Float32Array(+c.dataset.n) }));
      return m;
    }
    // The tiles' bars are drawn once the options page shows (a hidden canvas has no size): still bars in their bell.
    function paintMinis() {
      document.querySelectorAll('.np-thumb').forEach((t) => {
        const m = t.firstElementChild, tw = t.clientWidth, th = t.clientHeight, h = m?.querySelector('.npx-card')?.offsetHeight;
        if (!m || !tw || !h) return;
        const sc = Math.min((tw - 8) / 356, (th - 8) / h);
        m.style.transform = `translate(${((tw - 356 * sc) / 2).toFixed(1)}px, ${((th - h * sc) / 2).toFixed(1)}px) scale(${sc.toFixed(4)})`;
      });
      for (const z of minis) for (let i = 0; i < 40; i++) draw(z, false, 0);
    }
    function placeNpThumb() {
      const seg = document.getElementById('segNp');
      const on = seg?.querySelector('button.on'), th = seg?.querySelector('.thumb');
      if (!on || !th || !on.offsetWidth) return;
      th.style.width = on.offsetWidth + 'px';
      th.style.transform = `translateX(${on.offsetLeft}px)`;
    }
    build('A');
    useStyle('A');
    useLook(look); // the defaults show at once; Vireo's settings follow
    const apply = (p) => { if (!p) return; if (p.nowPlayingStyle) useStyle(p.nowPlayingStyle); if (p.nowPlayingLook) useLook(p.nowPlayingLook); };
    api.getPrefs().then(apply);
    api.onPrefsUpdated?.(apply);
  });
})();
