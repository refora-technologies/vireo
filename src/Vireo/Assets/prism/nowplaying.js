// Now playing in Apps (his pick F; nowplaying.css says how it looks). What plays comes from Vireo every 2 seconds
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

  const svg = (d) => `<svg viewBox="0 0 24 24">${d}</svg>`;
  const I = {
    play: svg('<path d="M8 5.5v13l10.5-6.5z"/>'),
    pause: svg('<rect x="6.5" y="5" width="3.8" height="14" rx="1.2"/><rect x="13.7" y="5" width="3.8" height="14" rx="1.2"/>'),
    prev: svg('<rect x="5" y="5.5" width="2.4" height="13" rx="1"/><path d="M19 6.6v10.8a1 1 0 0 1-1.5.86L9.3 13a1.2 1.2 0 0 1 0-2l8.2-5.2a1 1 0 0 1 1.5.8z"/>'),
    next: svg('<rect x="16.6" y="5.5" width="2.4" height="13" rx="1"/><path d="M5 6.6v10.8a1 1 0 0 0 1.5.86L14.7 13a1.2 1.2 0 0 0 0-2L6.5 5.8A1 1 0 0 0 5 6.6z"/>'),
    note: svg('<path d="M10 4v10.6A3.5 3.5 0 1 0 12 18V8h5V4z"/>'),
    muted: '<svg viewBox="0 0 24 24" style="fill:none;stroke:currentColor;stroke-width:2;stroke-linecap:round;stroke-linejoin:round"><path d="M11 5 6.5 9H3v6h3.5L11 19z"/><path d="m16 9.5 5 5M21 9.5l-5 5"/></svg>',
  };

  document.addEventListener('DOMContentLoaded', () => {
    const search = document.querySelector('.search');
    if (!search) return;
    const [sp, spm] = spring(.4, .1);
    const box = document.createElement('div');
    box.className = 'npx';
    box.id = 'npx';
    box.hidden = true;
    box.style.setProperty('--npx-spring', sp);
    box.style.setProperty('--npx-spring-ms', spm);
    box.setAttribute('role', 'group');
    box.innerHTML =
      '<div class="npx-pill"><span class="pa"></span><span class="pt"></span><canvas aria-hidden="true"></canvas></div>' +
      '<div class="npx-card"><img class="npx-wash" alt="">' +
      '<div class="npx-frame npx-rim"><div class="npx-photo"><img class="npx-site" alt="" hidden><img class="npx-pic" alt=""></div></div>' +
      '<div class="npx-in"><div class="npx-ttl"></div>' +
      `<button class="npx-mute" title="Muted: turn the sound back on" aria-label="Turn the sound back on">${I.muted}</button>` +
      '<div class="npx-bar" role="slider" aria-label="Where it is" tabindex="-1"><i></i></div>' +
      '<div class="npx-times"><span class="cur"></span><span class="left"></span></div>' +
      `<div class="npx-ctl"><button class="npx-glass s p" title="Previous" aria-label="Previous">${I.prev}</button>` +
      `<button class="npx-glass b pp" title="Play" aria-label="Play"><span class="npx-ico">${I.play.replace('<svg', '<svg class="i-play"')}${I.pause.replace('<svg', '<svg class="i-pause"')}</span></button>` +
      `<button class="npx-glass s n" title="Next" aria-label="Next">${I.next}</button></div></div></div>`;
    search.after(box);
    const $ = (s) => box.querySelector(s);
    const pill = $('.npx-pill'), pa = $('.pa'), pt = $('.pt'), canvas = $('.npx-pill canvas');
    const card = $('.npx-card'), wash = $('.npx-wash'), pic = $('.npx-pic'), siteIcon = $('.npx-site');
    const ttl = $('.npx-ttl'), bar = $('.npx-bar'), cur = $('.npx-times .cur'), left = $('.npx-times .left');
    const pp = $('.pp'), prev = $('.p'), next = $('.n'), mute = $('.npx-mute');

    // ---- which version: the Island (a pill that opens) or Always open ----
    let look = 'island';
    const CARD_H = 238;
    const refit = () => { const q = document.getElementById('q'); if (q) q.dispatchEvent(new Event('input')); };
    // The Island opens over the apps: the window is always tall enough for the open card under the pill.
    window.vireoNeedHeight = () => (!box.hidden && look === 'island' ? box.offsetTop + CARD_H + 12 : 0);
    const useLook = (v) => {
      const was = look;
      look = v === 'open' ? 'open' : 'island';
      box.classList.toggle('open-look', look === 'open');
      box.tabIndex = look === 'island' ? 0 : -1;
      if (look === 'open') { setOpen(false, true); box.classList.add('still'); requestAnimationFrame(() => box.classList.remove('still')); }
      document.querySelectorAll('#segNp button').forEach((b) => b.classList.toggle('on', b.dataset.v === look));
      placeNpThumb();
      if (was !== look) refit();
      run();
    };

    // ---- the Island opening and closing: after the pointer rests 150 ms; 300 ms after it leaves ----
    let open = false, want = null, timer = 0;
    function setOpen(on, now) {
      if (look !== 'island') on = false;
      if (on === want && !now) return;
      want = on;
      clearTimeout(timer);
      const go = () => {
        if (on === open) return;
        open = on;
        box.classList.remove('still');
        box.classList.toggle('on', on);
        tickTimes();
        run();
      };
      if (now) go(); else timer = setTimeout(go, on ? 150 : 300);
    }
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
    card.addEventListener('click', (e) => { if (!e.target.closest('button, .npx-bar')) api.mediaShow(); });
    pill.addEventListener('click', () => api.mediaShow());
    box.addEventListener('contextmenu', (e) => { e.preventDefault(); api.mediaMute(); });
    const own = (b, fn) => b.addEventListener('click', (e) => { e.stopPropagation(); if (!b.disabled) fn(); });
    own(pp, () => { box.classList.toggle('playing'); api.mediaToggle(); }); // the icon answers at once; Vireo confirms
    own(prev, () => api.mediaPrev());
    own(next, () => api.mediaNext());
    own(mute, () => api.mediaMute());

    // ---- where it is: told every 2 seconds, carried on between by its own speed ----
    let pos = null, posTimer = 0, dragging = false;
    const mm = (s) => { s = Math.max(0, Math.floor(s)); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = String(s % 60).padStart(2, '0'); return h ? `${h}:${String(m).padStart(2, '0')}:${x}` : `${m}:${x}`; };
    const now = () => (pos ? Math.min(pos.dur, pos.cur + (pos.rate ? (performance.now() - pos.at) / 1000 * pos.rate : 0)) : 0);
    function tickTimes() {
      if (!pos || dragging) return;
      const t = now();
      bar.style.setProperty('--f', (t / pos.dur * 100).toFixed(2) + '%');
      bar.setAttribute('aria-valuenow', String(Math.round(t)));
      bar.setAttribute('aria-valuetext', `${mm(t)} of ${mm(pos.dur)}`);
      cur.textContent = mm(t);
      left.textContent = '-' + mm(pos.dur - t);
    }
    const cardShown = () => !box.hidden && (look === 'open' || open) && document.visibilityState === 'visible';
    function keepTime() {
      clearInterval(posTimer);
      if (pos && pos.rate && cardShown()) posTimer = setInterval(tickTimes, 250);
    }
    // Seeking: press and drag along the line; letting go moves the page there.
    const at = (e) => { const r = bar.getBoundingClientRect(); return Math.min(1, Math.max(0, (e.clientX - r.left) / r.width)); };
    bar.addEventListener('pointerdown', (e) => {
      if (!pos || e.button !== 0) return;
      e.stopPropagation();
      dragging = true;
      bar.setPointerCapture(e.pointerId);
      bar.classList.add('drag');
      const f = at(e);
      bar.style.setProperty('--f', (f * 100).toFixed(2) + '%');
      cur.textContent = mm(f * pos.dur); left.textContent = '-' + mm(pos.dur - f * pos.dur);
    });
    bar.addEventListener('pointermove', (e) => {
      if (!dragging) return;
      const f = at(e);
      bar.style.setProperty('--f', (f * 100).toFixed(2) + '%');
      cur.textContent = mm(f * pos.dur); left.textContent = '-' + mm(pos.dur - f * pos.dur);
    });
    const letGo = (e) => {
      if (!dragging) return;
      dragging = false;
      bar.classList.remove('drag');
      const f = at(e);
      pos = { ...pos, cur: f * pos.dur, at: performance.now() };
      api.mediaSeek(f);
      tickTimes();
    };
    bar.addEventListener('pointerup', letGo);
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

    // ---- the picture's colour: the veil and the pill are a light pastel of it ----
    const DEFAULT_HZ = '170 182 206';
    let hzFor = null;
    function pastel(r, g, b) {
      r /= 255; g /= 255; b /= 255;
      const mx = Math.max(r, g, b), mn = Math.min(r, g, b), l = (mx + mn) / 2, d = mx - mn;
      let h = 0, s = 0;
      if (d) {
        s = d / (1 - Math.abs(2 * l - 1));
        h = mx === r ? ((g - b) / d) % 6 : mx === g ? (b - r) / d + 2 : (r - g) / d + 4;
        h *= 60; if (h < 0) h += 360;
      }
      s = Math.min(.45, Math.max(.2, s));
      const L = .72, c = (1 - Math.abs(2 * L - 1)) * s, x = c * (1 - Math.abs((h / 60) % 2 - 1)), m = L - c / 2;
      const [a, bb, cc] = h < 60 ? [c, x, 0] : h < 120 ? [x, c, 0] : h < 180 ? [0, c, x] : h < 240 ? [0, x, c] : h < 300 ? [x, 0, c] : [c, 0, x];
      return `${Math.round((a + m) * 255)} ${Math.round((bb + m) * 255)} ${Math.round((cc + m) * 255)}`;
    }
    function colourFrom(srcs) {
      const key = srcs.join('|');
      if (key === hzFor) return;
      hzFor = key;
      box.style.setProperty('--hz', DEFAULT_HZ);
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
            box.style.setProperty('--hz', pastel(r / n, gg / n, b / n));
          } catch { tryOne(i + 1); } // the picture's site does not allow reading it
        };
        probe.onerror = () => tryOne(i + 1);
        probe.src = srcs[i];
      };
      tryOne(0);
    }

    // ---- the Island's bars: Vireo's own sound, 24 bands, each against its own recent loudest ----
    const NB = 24, N = 5;
    const band = new Float32Array(NB), ceil = new Float32Array(NB).fill(-40);
    const bx = new Float32Array(N).fill(.12), bv = new Float32Array(N);
    let levelsAt = 0, playing = false, muted = false, raf = 0;
    api.onLevels?.((db) => {
      if (!Array.isArray(db) || db.length !== NB) return;
      levelsAt = performance.now();
      for (let b = 0; b < NB; b++) {
        const v = +db[b];
        ceil[b] = Math.max(v, ceil[b] - .04 * 2, -60); // its own loudest, slowly forgotten (levels come at 30 a second)
        const floor = ceil[b] - 38;
        band[b] = Math.min(1, Math.max(0, (v - floor) / (ceil[b] - floor))) ** 1.6;
      }
    });
    function draw(t) {
      const dpr = devicePixelRatio || 1, W = canvas.clientWidth, H = canvas.clientHeight;
      if (!W || !H) return;
      if (canvas.width !== Math.round(W * dpr)) { canvas.width = Math.round(W * dpr); canvas.height = Math.round(H * dpr); }
      const g = canvas.getContext('2d');
      g.setTransform(dpr, 0, 0, dpr, 0, 0); g.clearRect(0, 0, W, H);
      const live = playing && !muted && performance.now() - levelsAt < 400;
      const gr = .62, w = W / (N + (N - 1) * gr), gap = w * gr;
      g.fillStyle = '#fff';
      for (let i = 0; i < N; i++) {
        const k = i / (N - 1), b0 = Math.floor(k * (NB - 1) * .92), b1 = Math.min(NB - 1, b0 + Math.round(NB / N));
        let e = 0; for (let b = b0; b <= b1; b++) e = Math.max(e, band[b]);
        // Paused (or nothing to hear yet): low and slow breathing.
        const target = live ? .1 + .9 * e : .1 + .05 * (1 + Math.sin(t * 1.6 + i * .8));
        const stiff = target > bx[i] ? .32 : .12; // a small spring: quick up, softer down
        bv[i] = (bv[i] + (target - bx[i]) * stiff) * .62; bx[i] = Math.max(.06, Math.min(1.05, bx[i] + bv[i]));
        const h = Math.max(w, bx[i] * H);
        g.globalAlpha = live ? .6 + .4 * Math.min(1, bx[i] * 1.4) : .6;
        g.beginPath(); g.roundRect(i * (w + gap), (H - h) / 2, w, h, w / 2); g.fill();
      }
      g.globalAlpha = 1;
    }
    const pillShown = () => !box.hidden && look === 'island' && !open && document.visibilityState === 'visible';
    function frame(ts) {
      raf = 0;
      if (!pillShown()) return;
      draw(ts / 1000);
      if (reduced() && !(playing && !muted)) return; // still bars, drawn once
      raf = requestAnimationFrame(frame);
    }
    function run() {
      keepTime();
      if (pillShown() && !raf) raf = requestAnimationFrame(frame);
    }
    document.addEventListener('visibilitychange', run);

    // ---- what plays ----
    const clean = (t, host) => String(t || '').replace(/^\(\d+\)\s*/, '').replace(/\s+[-|·]\s+(YouTube|YouTube Music|Spotify|SoundCloud)$/i, '').trim() || host;
    let lastKey = '', lastTitle = '';
    api.onNowPlaying((d) => {
      const key = d ? JSON.stringify(d) : '';
      if (key === lastKey) return;
      lastKey = key;
      const was = !box.hidden;
      box.hidden = !d;
      if (!d) {
        open = false; want = null; clearTimeout(timer); box.classList.remove('on');
        pos = null; keepTime();
        if (was) refit();
        return;
      }
      const p = d.page || {};
      const host = String(d.host || '').replace(/^www\./, '');
      const title = p.t || clean(d.title, host);
      const picture = p.art || '';
      playing = !!d.playing; muted = !!d.muted;
      box.classList.toggle('playing', playing);
      box.classList.toggle('muted', muted);
      pp.title = playing ? 'Pause' : 'Play'; pp.setAttribute('aria-label', pp.title);
      // The picture: inset, and blurred behind as the card's own backdrop. None: the site's icon, large and soft.
      if (picture) { if (pic.getAttribute('src') !== picture) { pic.src = picture; wash.src = picture; } }
      else { pic.removeAttribute('src'); wash.removeAttribute('src'); }
      pic.onerror = () => { pic.removeAttribute('src'); wash.removeAttribute('src'); siteIcon.hidden = !d.icon; };
      siteIcon.hidden = !!picture || !d.icon;
      if (d.icon && siteIcon.getAttribute('src') !== d.icon) siteIcon.src = d.icon;
      colourFrom([picture, d.icon].filter(Boolean));
      if (was && title !== lastTitle) { ttl.classList.remove('new'); void ttl.offsetWidth; ttl.classList.add('new'); }
      lastTitle = title;
      ttl.textContent = title;
      const where = d.app ? `in ${d.app}` : 'in its tab';
      ttl.title = [title, p.a].filter(Boolean).join(' · ');
      card.title = `Show it ${where} (right-click: ${muted ? 'unmute' : 'mute'})`;
      prev.disabled = !p.prev; next.disabled = !p.next;
      prev.title = p.prev ? 'Previous' : 'Previous (this page has none)';
      next.title = p.next ? 'Next' : 'Next (this page has none)';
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
      bar.tabIndex = pos ? 0 : -1;
      if (pos) { bar.setAttribute('aria-valuemin', '0'); bar.setAttribute('aria-valuemax', String(Math.round(pos.dur))); }
      if (!was) { box.classList.add('still'); requestAnimationFrame(() => requestAnimationFrame(() => box.classList.remove('still'))); refit(); }
      tickTimes();
      run();
    });

    // ---- the choice in Apps' options (the same setting as in Settings, Apps) ----
    const top = document.getElementById('segHome')?.closest('.row');
    if (top) {
      const row = document.createElement('div');
      row.className = 'row';
      row.title = 'Island: a small pill that opens into the player when you rest the pointer on it. Always open: the player always sits above your apps.';
      row.innerHTML = '<span>Now playing</span><div class="seg" id="segNp"><i class="thumb"></i><button class="wide" data-v="island">Island</button><button class="wide" data-v="open">Always open</button></div>';
      top.after(row);
      row.querySelectorAll('button').forEach((b) => b.addEventListener('click', () => { useLook(b.dataset.v); api.savePrefs({ nowPlayingLook: look }); }));
      document.getElementById('btnPrefs')?.addEventListener('click', () => requestAnimationFrame(placeNpThumb));
    }
    function placeNpThumb() {
      const seg = document.getElementById('segNp');
      const on = seg?.querySelector('button.on'), th = seg?.querySelector('.thumb');
      if (!on || !th || !on.offsetWidth) return;
      th.style.width = on.offsetWidth + 'px';
      th.style.transform = `translateX(${on.offsetLeft}px)`;
    }
    useLook(look); // the default shows at once; Vireo's setting follows
    api.getPrefs().then((p) => useLook(p && p.nowPlayingLook));
    api.onPrefsUpdated?.((p) => { if (p && p.nowPlayingLook) useLook(p.nowPlayingLook); });
  });
})();
