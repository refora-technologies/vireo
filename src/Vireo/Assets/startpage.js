// The start page's look and Customize (his pick from the prototype, 2026-12-14): a picture Vireo draws that follows the time
// of day (Ridge, Glow, Contours), a plain background or your own picture, dimmed as you like; the clock and date, a greeting,
// the search box, shortcuts (your sites or the ones you visit most); then the page's own sections as they always looked
// (Jump back in, Suggested for now, Continue where you left off, Recent downloads, the week's line), in the order you choose,
// each hidden from the page or from Customize; Now playing at the bottom left. The page's own parts are moved in, not copied:
// its own script keeps filling them. Vireo keeps the choices (Settings.StartPage); a private window shows the page as it is.
(() => {
  const wv = window.chrome && window.chrome.webview;
  const post = m => wv && wv.postMessage(m);
  const $ = id => document.getElementById(id);
  const esc = s => String(s ?? '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const reduced = () => matchMedia('(prefers-reduced-motion: reduce)').matches;

  const DEF = { bg: 'ridge', follow: true, time: 'evening', dim: 10, clock: true, h24: true, greet: true, search: true, shortcuts: true, from: 'own', play: true,
    secs: [['jump', true], ['suggest', true], ['cont', true], ['dl', false], ['week', true]] };
  let L = null;           // the look, as Vireo keeps it
  let picture = '';       // your own picture (a data URI), when there is one
  let hasPicture = false;
  let most = [], dl = [], np = null;
  const SEC = {
    jump: ['Jump back in', 'Your other tabs, as pictures', 'history', 'jumpBox'],
    suggest: ['Suggested for now', 'What you usually open at this time', 'spark', 'suggBox'],
    cont: ['Continue where you left off', 'Videos and reading you did not finish', 'resume', 'contBox'],
    dl: ['Recent downloads', 'Files you saved today', 'download', ''],
    week: ['Blocked this week', 'One line; click it for the whole week', 'shield', 'week'],
  };

  // ---- Small icons (one stroke family) ----
  const I = {
    sliders: '<path d="M4 7h9M17 7h3M4 17h3M11 17h9"/><circle cx="15" cy="7" r="2"/><circle cx="9" cy="17" r="2"/>',
    x: '<path d="M6 6l12 12M18 6L6 18"/>',
    eyeoff: '<path d="M3 3l18 18M10.6 5.1A9.7 9.7 0 0 1 12 5c5 0 9 4.5 10 7a12 12 0 0 1-3 4.2M6.6 6.6C4.4 8 2.8 10.1 2 12c1 2.5 5 7 10 7 1.7 0 3.3-.5 4.7-1.3M9.9 9.9a3 3 0 0 0 4.2 4.2"/>',
    grip: '<circle cx="9" cy="6" r="1.2"/><circle cx="15" cy="6" r="1.2"/><circle cx="9" cy="12" r="1.2"/><circle cx="15" cy="12" r="1.2"/><circle cx="9" cy="18" r="1.2"/><circle cx="15" cy="18" r="1.2"/>',
    history: '<path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5M12 7v5l3 2"/>',
    download: '<path d="M12 4v11M7 10l5 5 5-5M5 20h14"/>', music: '<path d="M9 18V5l11-2v13"/><circle cx="6" cy="18" r="3"/><circle cx="17" cy="16" r="3"/>',
    shield: '<path d="M12 3l8 3v6c0 4.5-3.4 8-8 9-4.6-1-8-4.5-8-9V6z"/><path d="M9 12l2 2 4-4"/>',
    clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>', hand: '<path d="M7 11V6a1.5 1.5 0 0 1 3 0v4M10 10V4.5a1.5 1.5 0 0 1 3 0V10M13 10V5.5a1.5 1.5 0 0 1 3 0V12M16 9.5a1.5 1.5 0 0 1 3 0V14a7 7 0 0 1-7 7h-.5a7 7 0 0 1-5.6-2.8L3.5 15a1.6 1.6 0 0 1 2.5-2L7 14"/>',
    grid: '<rect x="4" y="4" width="6" height="6" rx="1.5"/><rect x="14" y="4" width="6" height="6" rx="1.5"/><rect x="4" y="14" width="6" height="6" rx="1.5"/><rect x="14" y="14" width="6" height="6" rx="1.5"/>',
    search: '<circle cx="11" cy="11" r="6.5"/><path d="M20 20l-4.2-4.2"/>',
    play: '<path d="M8 5.5v13l10.5-6.5z" fill="currentColor" stroke="none"/>', pause: '<rect x="7" y="5" width="3.5" height="14" rx="1" fill="currentColor" stroke="none"/><rect x="13.5" y="5" width="3.5" height="14" rx="1" fill="currentColor" stroke="none"/>',
    folder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>', image: '<rect x="3" y="4" width="18" height="16" rx="2"/><circle cx="9" cy="10" r="2"/><path d="M21 16l-5-5-9 9"/>',
    spark: '<path d="M12 3v4M12 17v4M3 12h4M17 12h4M6.3 6.3l2.5 2.5M15.2 15.2l2.5 2.5M6.3 17.7l2.5-2.5M15.2 8.8l2.5-2.5"/>',
    resume: '<circle cx="12" cy="12" r="9"/><path d="M10 8.5v7l5.5-3.5z" fill="currentColor"/>', reset: '<path d="M4 12a8 8 0 1 0 2.4-5.7L4 8.5"/><path d="M4 4v4.5h4.5"/>',
    globe: '<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c2.5 2.6 3.8 5.6 3.8 9s-1.3 6.4-3.8 9c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3z"/>',
  };
  const ic = (n, cls = '') => `<svg class="i ${cls}" viewBox="0 0 24 24" aria-hidden="true">${I[n]}</svg>`;

  // ---- The pictures, drawn here (no photos to licence) ----
  const TIMES = { morning: 'Morning', day: 'Day', evening: 'Evening', night: 'Night' };
  const nowTime = () => { const h = new Date().getHours(); return h >= 5 && h < 9 ? 'morning' : h >= 9 && h < 17 ? 'day' : h >= 17 && h < 20 ? 'evening' : 'night'; };
  const timeOf = () => L.follow ? nowTime() : L.time;
  function rng(seed) { let s = seed >>> 0; return () => (s = (Math.imul(s, 1664525) + 1013904223) >>> 0) / 4294967296; }
  function noise1(seed) { const r = rng(seed), v = Array.from({ length: 512 }, r); return x => { const i = Math.floor(x), f = x - i, u = f * f * (3 - 2 * f), a = v[i & 511], b = v[(i + 1) & 511]; return a + (b - a) * u; }; }
  function noise2(seed) {
    const r = rng(seed), v = Array.from({ length: 4096 }, r), h = (x, y) => v[((x & 63) * 64 + (y & 63)) & 4095];
    return (x, y) => { const xi = Math.floor(x), yi = Math.floor(y), xf = x - xi, yf = y - yi, u = xf * xf * (3 - 2 * xf), w = yf * yf * (3 - 2 * yf);
      const a = h(xi, yi), b = h(xi + 1, yi), c = h(xi, yi + 1), d = h(xi + 1, yi + 1); return a + (b - a) * u + (c - a) * w + (a - b - c + d) * u * w; };
  }
  const hex = c => [1, 3, 5].map(i => parseInt(c.slice(i, i + 2), 16));
  const mix = (a, b, t) => { const x = hex(a), y = hex(b); return '#' + x.map((v, i) => Math.round(v + (y[i] - v) * t).toString(16).padStart(2, '0')).join(''); };
  const RIDGE = {
    morning: { sky: ['#27325C', '#6C6EA6', '#D99A9C', '#F6CFA8'], far: '#A68FB0', near: '#1B1F33', haze: '#F2C4A8', sun: [1150, 585, 44, '#FFE7C4'], glow: '#FFC9A4', birds: 1 },
    day: { sky: ['#2A66A8', '#5F98CF', '#A9CDE6', '#DCEBF1'], far: '#9DBAD0', near: '#17302E', haze: '#D3E6EE', sun: [1240, 210, 38, '#FFF8E6'], glow: '#FFFFFF', birds: 1 },
    evening: { sky: ['#17132F', '#40265A', '#A2486C', '#EB8462', '#F8C07C'], far: '#9A5576', near: '#120C1F', haze: '#F0A070', sun: [540, 600, 58, '#FFD9A6'], glow: '#FFB27A', birds: 1 },
    night: { sky: ['#03050C', '#081128', '#13234A', '#243A66'], far: '#243A62', near: '#04060C', haze: '#2C4677', moon: [1210, 200, 26, '#EEF1FA'], glow: '#9FB5FF', stars: 1 },
  };
  const cache = new Map();
  function ridge(time, small) {
    const k = 'r' + time + small;
    if (cache.has(k)) return cache.get(k);
    const p = RIDGE[time], W = 1600, H = 1000, N = small ? 5 : 7, step = small ? 24 : 6;
    let defs = `<linearGradient id="sky${k}" x1="0" y1="0" x2="0" y2="1">${p.sky.map((c, i) => `<stop offset="${(i / (p.sky.length - 1)) * 0.62}" stop-color="${c}"/>`).join('')}</linearGradient>
      <radialGradient id="gl${k}"><stop offset="0" stop-color="${p.glow}" stop-opacity=".55"/><stop offset=".35" stop-color="${p.glow}" stop-opacity=".18"/><stop offset="1" stop-color="${p.glow}" stop-opacity="0"/></radialGradient>`;
    let body = `<rect width="${W}" height="${H}" fill="url(#sky${k})"/>`;
    if (p.stars) { const r = rng(7); for (let i = 0; i < (small ? 40 : 170); i++) { const y = r() * r() * 560; body += `<circle cx="${(r() * W).toFixed(1)}" cy="${y.toFixed(1)}" r="${(0.4 + r() * 1.1).toFixed(2)}" fill="#fff" opacity="${(0.25 + r() * 0.65 * (1 - y / 700)).toFixed(2)}"/>`; } }
    const orb = p.sun || p.moon;
    if (p.moon) defs += `<mask id="mo${k}"><circle cx="${orb[0]}" cy="${orb[1]}" r="${orb[2]}" fill="#fff"/><circle cx="${orb[0] + orb[2] * 0.42}" cy="${orb[1] - orb[2] * 0.3}" r="${orb[2] * 0.86}" fill="#000"/></mask>`;
    body += `<circle cx="${orb[0]}" cy="${orb[1]}" r="${orb[2] * (p.moon ? 7 : 9)}" fill="url(#gl${k})" opacity="${p.moon ? 0.45 : 1}"/><circle cx="${orb[0]}" cy="${orb[1]}" r="${orb[2]}" fill="${orb[3]}" ${p.moon ? `mask="url(#mo${k})"` : ''}/>`;
    for (let i = 0; i < N; i++) {
      const t = i / (N - 1), n = noise1(31 + i * 17), base = 470 + Math.pow(t, 1.15) * 400, amp = 46 + t * 120, fr = 1 / (300 - t * 150);
      let d = `M0 ${H}`;
      const ys = [];
      for (let x = 0; x <= W + step; x += step) {
        let s = 0, a = 1, f = fr, tot = 0;
        for (let o = 0; o < 4; o++) { const v = n(x * f + o * 13.7); s += a * (i < 3 ? 1 - Math.abs(v * 2 - 1) : v); tot += a; a *= 0.48; f *= 2.2; }
        const y = base - amp * (s / tot); ys.push([x, y]);
        d += ` L${x} ${y.toFixed(1)}`;
      }
      d += ` L${W + step} ${H} Z`;
      // The two nearest ridges carry small firs: they give the picture its scale.
      if (i >= N - 2 && !small) {
        const r = rng(91 + i);
        for (const [x, y] of ys) {
          if (r() > (i === N - 1 ? 0.5 : 0.32)) continue;
          const h = (i === N - 1 ? 22 : 11) + r() * (i === N - 1 ? 30 : 14), w = h * (0.2 + r() * 0.06), yy = y + 3;
          d += ` M${(x - w).toFixed(1)} ${yy.toFixed(1)} L${x.toFixed(1)} ${(yy - h).toFixed(1)} L${(x + w).toFixed(1)} ${yy.toFixed(1)} Z`;
        }
      }
      const col = mix(p.far, p.near, Math.pow(t, 0.75)), low = mix(col, p.haze, 0.42 * (1 - t * 0.7));
      defs += `<linearGradient id="l${k}${i}" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="${col}"/><stop offset="${0.32 + t * 0.1}" stop-color="${low}"/><stop offset="1" stop-color="${low}"/></linearGradient>`;
      body += `<path d="${d}" fill="url(#l${k}${i})"/>`;
      if (i === 1 && p.birds && !small) body += `<g fill="none" stroke="${mix(p.near, p.far, 0.3)}" stroke-width="2.2" stroke-linecap="round" opacity=".7">${[[1236, 452, 1], [1266, 440, 0.8], [1290, 462, 0.7], [1218, 470, 0.6]].map(([x, y, s]) => `<path transform="translate(${x} ${y}) scale(${s})" d="M-9 0q4.5-6 9 0q4.5-6 9 0"/>`).join('')}</g>`;
    }
    const svg = `<svg viewBox="0 0 ${W} ${H}" preserveAspectRatio="xMidYMax slice" xmlns="http://www.w3.org/2000/svg"><defs>${defs}</defs>${body}</svg>`;
    cache.set(k, svg);
    return svg;
  }
  const GLOW = {
    morning: ['#1A1D38', '#F29C78', '#8C7DD6', '#F6D3A2', '#5A9FC8'], day: ['#0E2944', '#3B8ED1', '#7DD1C6', '#C3E2F2', '#2E5C9E'],
    evening: ['#160E25', '#FF7A59', '#B0407A', '#6A3FA0', '#FFB36B'], night: ['#05070F', '#1C3C7A', '#1F8F7E', '#4A2A7A', '#0E5869'],
  };
  const glow = time => { const c = GLOW[time]; return `<div class="glow" style="background:${c[0]}">${c.slice(1).map((x, i) => `<i style="--c:${x};--n:${i}"></i>`).join('')}</div>`; };
  const LINES = {
    morning: { bg: ['#2A2F3E', '#191C27'], ln: '#F2C9A0', ink: 'light' }, day: { bg: ['#EEF3EF', '#DCE6E0'], ln: '#1F5C4C', ink: 'dark' },
    evening: { bg: ['#2A1530', '#140A18'], ln: '#F0A27A', ink: 'light' }, night: { bg: ['#0C1C19', '#040908'], ln: '#3DDBB9', ink: 'light' },
  };
  function lines(time, small) {
    const k = 'c' + time + small;
    if (cache.has(k)) return cache.get(k);
    const p = LINES[time], W = 1600, H = 1000, cs = small ? 40 : 14, cols = Math.ceil(W / cs), rows = Math.ceil(H / cs), n = noise2(5);
    const f = (x, y) => { let s = 0, a = 1, q = 1 / 330, tot = 0; for (let o = 0; o < 4; o++) { s += a * n(x * q + o * 9.1, y * q + o * 3.3); tot += a; a *= 0.5; q *= 2.05; } return s / tot; };
    const g = []; for (let j = 0; j <= rows; j++) { g[j] = []; for (let i = 0; i <= cols; i++) g[j][i] = f(i * cs, j * cs); }
    const levels = small ? 10 : 22;
    let paths = '';
    for (let l = 1; l < levels; l++) {
      const th = 0.18 + (l / levels) * 0.64; let d = '';
      for (let j = 0; j < rows; j++) for (let i = 0; i < cols; i++) {
        const a = g[j][i], b = g[j][i + 1], c = g[j + 1][i + 1], e = g[j + 1][i];
        const idx = (a > th) * 8 + (b > th) * 4 + (c > th) * 2 + (e > th);
        if (idx === 0 || idx === 15) continue;
        const x = i * cs, y = j * cs, lp = (u, v) => (th - u) / (v - u);
        const T = [x + cs * lp(a, b), y], R = [x + cs, y + cs * lp(b, c)], B = [x + cs * lp(e, c), y + cs], Lf = [x, y + cs * lp(a, e)];
        const segs = { 1: [Lf, B], 2: [B, R], 3: [Lf, R], 4: [T, R], 5: [Lf, T, B, R], 6: [T, B], 7: [Lf, T], 8: [Lf, T], 9: [T, B], 10: [T, R, Lf, B], 11: [T, R], 12: [Lf, R], 13: [B, R], 14: [Lf, B] }[idx];
        for (let s = 0; s < segs.length; s += 2) d += `M${segs[s][0].toFixed(1)} ${segs[s][1].toFixed(1)}L${segs[s + 1][0].toFixed(1)} ${segs[s + 1][1].toFixed(1)}`;
      }
      const major = l % 4 === 0;
      paths += `<path d="${d}" stroke-width="${major ? 1.4 : 0.8}" opacity="${major ? 0.55 : 0.22}"/>`;
    }
    const svg = `<svg viewBox="0 0 ${W} ${H}" preserveAspectRatio="xMidYMid slice" xmlns="http://www.w3.org/2000/svg"><defs><radialGradient id="cb${k}" cx=".35" cy=".3" r="1"><stop offset="0" stop-color="${p.bg[0]}"/><stop offset="1" stop-color="${p.bg[1]}"/></radialGradient></defs>
      <rect width="${W}" height="${H}" fill="url(#cb${k})"/><g fill="none" stroke="${p.ln}" stroke-linecap="round">${paths}</g></svg>`;
    cache.set(k, svg);
    return svg;
  }
  const BGS = [['ridge', 'Ridge'], ['glow', 'Glow'], ['lines', 'Contours'], ['plain', 'Plain'], ['picture', 'Your picture']];
  function sceneHtml(bg, time, small) {
    if (bg === 'ridge') return ridge(time, small);
    if (bg === 'glow') return glow(time);
    if (bg === 'lines') return lines(time, small);
    if (bg === 'picture') return picture ? `<img src="${picture}" alt="">` : '';
    return '<div class="plainbg"></div>';
  }
  const inkOf = (bg, time) => bg === 'plain' || (bg === 'picture' && !picture) ? 'theme' : bg === 'lines' ? LINES[time].ink : 'light';
  const credit = (bg, time) => bg === 'picture' ? (picture ? 'Your picture' : '') : bg === 'plain' ? '' : `${{ ridge: 'Ridge', glow: 'Glow', lines: 'Contours' }[bg]}, ${TIMES[time].toLowerCase()} · drawn by Vireo`;

  // ---- Building the layout: the page's own parts are moved into it ----
  let sp = null;
  function build() {
    document.documentElement.classList.add('sp-on');
    sp = document.createElement('div');
    sp.id = 'sp';
    sp.innerHTML = `<div class="sp-scene" aria-hidden="true"></div><div class="sp-dim" aria-hidden="true"></div><div class="sp-scrim" aria-hidden="true"></div>
      <div class="sp-wrap"><main class="sp-main"><div class="sp-clock"><time></time><div class="sp-date"></div></div>
        <div class="sp-search-slot"></div><div class="sp-new-slot"></div>
        <div class="sp-short"><nav class="sites sp-most" aria-label="Sites you visit most" hidden></nav></div>
        <div class="sp-secs">${Object.keys(SEC).map(k => `<section class="sp-sec" data-sec="${k}"><button class="sp-hide" data-hide="${k}" title="Hide ${SEC[k][0]} (Customize brings it back)" aria-label="Hide ${SEC[k][0]}">${ic('eyeoff')}</button></section>`).join('')}</div>
      </main></div>
      <div class="sp-np sp-glass" hidden></div>
      <div class="sp-foot"><span class="sp-credit"></span><button class="sp-glass sp-cz" data-a="cz" aria-haspopup="dialog">${ic('sliders')}<span>Customize</span></button></div>
      <aside class="sp-panel" hidden role="dialog" aria-label="Customize the start page"></aside>
      <input type="file" accept="image/jpeg,image/png,image/webp" hidden class="sp-pick">`;
    document.body.append(sp);
    // The page's own search (with its Download mode), its What's new card, its sites, and its sections.
    const sbox = document.querySelector('.sbox');
    if (sbox) sp.querySelector('.sp-search-slot').replaceWith(sbox);
    const wn = $('whatsNew');
    if (wn) sp.querySelector('.sp-new-slot').replaceWith(wn);
    const sites = $('sites');
    if (sites) sp.querySelector('.sp-short').prepend(sites);
    for (const [k, v] of Object.entries(SEC)) {
      const box = v[3] ? $(v[3]) : Object.assign(document.createElement('div'), { id: 'sp-dlbox' });
      if (!box) continue;
      box.classList.add('sp-box');
      sp.querySelector(`.sp-sec[data-sec="${k}"]`).prepend(box);
    }
    wire();
  }

  function paint() {
    if (!sp || !L) return;
    const time = timeOf(), ink = inkOf(L.bg, time);
    sp.className = `ink-${ink} bg-${L.bg}`;
    document.documentElement.dataset.ink = ink;
    const key = L.bg + time + (L.bg === 'picture' ? picture.length + picture.slice(-32) : '');
    const scene = sp.querySelector('.sp-scene');
    if (scene.dataset.k !== key) {
      // The new picture fades in over the old one.
      const old = scene.firstElementChild;
      const layer = document.createElement('div');
      layer.className = 'sp-layer';
      layer.innerHTML = sceneHtml(L.bg, time, false);
      scene.append(layer);
      if (old && scene.dataset.k && !reduced()) layer.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 420, easing: 'ease-out' }).finished.then(() => old.remove(), () => old.remove());
      else old?.remove();
      scene.dataset.k = key;
    }
    sp.querySelector('.sp-dim').style.opacity = ink === 'theme' ? 0 : L.dim / 100;
    // Clock, date and greeting.
    const now = new Date(), h = now.getHours();
    const clock = sp.querySelector('.sp-clock');
    clock.hidden = !L.clock && !L.greet;
    clock.querySelector('time').hidden = !L.clock;
    clock.querySelector('time').textContent = L.h24 ? now.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })
      : now.toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit' }).replace(/\s?[AP]M/, '');
    const greet = h < 5 ? 'Good night' : h < 12 ? 'Good morning' : h < 18 ? 'Good afternoon' : 'Good evening';
    const date = now.toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long' });
    const dateEl = clock.querySelector('.sp-date');
    const words = [L.clock ? date : '', L.greet ? greet : ''].filter(Boolean).join(' · ');
    if (dateEl.textContent !== words) dateEl.textContent = words;
    dateEl.classList.toggle('alone', !L.clock);
    const sbox = document.querySelector('.sbox');
    if (sbox) sbox.hidden = !L.search;
    // Shortcuts: your sites (the page's own tiles, with Add, Change and Remove), or the ones you visit most.
    const own = $('sites'), mostNav = sp.querySelector('.sp-most');
    if (own) own.hidden = !L.shortcuts || L.from !== 'own';
    mostNav.hidden = !L.shortcuts || L.from !== 'most';
    if (!mostNav.hidden) {
      const html = most.length ? most.map(s => `<a class="site" href="${esc(s.url)}" title="${esc(s.title)}"><div class="tile">${s.icon ? `<img src="${esc(s.icon)}" alt="">` : ic('globe')}</div><span>${esc(s.title)}</span></a>`).join('')
        : '<div class="sp-none">The sites you visit most show here once you have browsed a little.</div>';
      if (mostNav.dataset.h !== html) { mostNav.innerHTML = html; mostNav.dataset.h = html; }
    }
    // The sections, in the order chosen; one switched off is not drawn.
    const secs = sp.querySelector('.sp-secs');
    L.secs.forEach(([k, on], i) => {
      const el = secs.querySelector(`.sp-sec[data-sec="${k}"]`);
      if (!el) return;
      el.classList.toggle('off', !on);
      if (secs.children[i] !== el) secs.insertBefore(el, secs.children[i] || null);
    });
    const dlBox = $('sp-dlbox');
    if (dlBox) {
      const html = dl.length ? `<div class="hd">Recent downloads<button data-a="dlall">All downloads</button></div><div class="cont" style="--c:${Math.min(2, dl.length)}">${dl.map(i =>
        `<div class="ci sp-dli" role="button" tabindex="0" data-dl="${esc(i.id)}" title="Open ${esc(i.name)}"><span class="ico">${i.icon ? `<img src="${esc(i.icon)}" alt="">` : ic('download')}</span><span class="tx"><b>${esc(i.name)}</b><small>${esc(i.meta)}</small></span>`
        + `<span class="sp-dla"><button data-dla="folder" title="Show in folder" aria-label="Show in folder">${ic('folder')}</button><button data-dla="hide" title="Take off this list (the file stays)" aria-label="Take off this list">${ic('x')}</button></span></div>`).join('')}</div>` : '';
      if (dlBox.dataset.h !== html) { dlBox.innerHTML = html; dlBox.dataset.h = html; }
    }
    // Now playing, at the bottom left.
    const card = sp.querySelector('.sp-np');
    card.hidden = !L.play || !np;
    if (np) {
      // The song's own picture (as the page tells the system), with its colours glowing behind the card; the site's icon
      // only when the page gives no picture.
      const art = np.art || '', cssUrl = s => `url("${s.replace(/["\\\n\r]/g, c => encodeURIComponent(c))}")`;
      const by = [np.artist, np.site].filter(Boolean).join(' · ');
      const html = (art ? `<span class="sp-npg" style="--art:${esc(cssUrl(art))}" aria-hidden="true"></span>` : '')
        + `<span class="sp-npi${art ? ' art' : ''}">${art ? `<img src="${esc(art)}" alt="" referrerpolicy="no-referrer">` : np.icon ? `<img class="ico" src="${esc(np.icon)}" alt="">` : ic('music')}</span>`
        + `<button class="sp-npt" data-np="show" title="Go to its tab"><b>${esc(np.title)}</b><small>${np.playing ? '<span class="sp-eq" aria-hidden="true"><i></i><i></i><i></i></span>' : ''}<span>${esc(by)}</span></small></button>`
        + `<button class="sp-npb" data-np="toggle" title="${np.playing ? 'Pause' : 'Play'}" aria-label="${np.playing ? 'Pause' : 'Play'}">${ic(np.playing ? 'pause' : 'play')}</button>`;
      if (card.dataset.h !== html) { card.innerHTML = html; card.dataset.h = html; }
    }
    const c = credit(L.bg, time);
    const cr = sp.querySelector('.sp-credit');
    if (cr.textContent !== c) cr.textContent = c;
    const panel = sp.querySelector('.sp-panel');
    if (!panel.hidden) panelDraw(panel);
  }

  // ---- Customize: a sheet on the right, in Vireo's own colours; the page changes behind it as you go ----
  const sw = (k, on, label) => `<button class="sw ${on ? 'on' : ''}" role="switch" aria-checked="${on}" data-sw="${k}" aria-label="${esc(label)}"><i></i></button>`;
  const seg = (k, val, opts, label) => `<div class="seg" role="radiogroup" aria-label="${esc(label)}">${opts.map(([v, l]) => `<button role="radio" aria-checked="${v === val}" class="${v === val ? 'on' : ''}" data-seg="${k}" data-v="${v}">${l}</button>`).join('')}</div>`;
  function panelDraw(panel) {
    const time = timeOf();
    const thumbs = BGS.map(([k, l]) => {
      const none = k === 'picture' && !picture;
      return `<button class="bgt ${L.bg === k ? 'on' : ''}" data-bg="${k}" aria-pressed="${L.bg === k}"><span class="pv ${none ? 'none' : ''}">${none ? ic('image') : sceneHtml(k, time, true)}</span><span>${k === 'picture' && picture ? 'Your picture' : l}</span></button>`;
    }).join('');
    const row = (k, icon, t, sub, extra = '') => `<div class="pr"><span class="pi">${ic(icon)}</span><span class="pt"><b>${t}</b>${sub ? `<small>${sub}</small>` : ''}</span>${sw(k, L[k], t)}</div>${extra}`;
    const html = `<header><b>Customize</b><button class="ib" data-a="czclose" aria-label="Close">${ic('x')}</button></header>
      <div class="scroll">
      <h3>Background</h3><div class="bgs">${thumbs}</div>
      ${L.bg === 'picture' ? `<div class="pr"><span class="pt"><b>Your picture</b><small>Kept on this computer only</small></span><button class="ln" data-a="pickagain">Choose another</button></div>` : ''}
      ${L.bg === 'plain' ? '' : `${L.bg === 'picture' ? '' : `<div class="pr"><span class="pt"><b>Follow the time of day</b><small>${L.follow ? `Now: ${TIMES[nowTime()].toLowerCase()}. It changes by itself.` : 'Always the one chosen below'}</small></span>${sw('follow', L.follow, 'Follow the time of day')}</div>
      ${L.follow ? '' : seg('time', L.time, Object.entries(TIMES), 'Time of day')}`}
      <div class="pr"><span class="pt"><b>Dim the picture</b><small>For easier reading</small></span><span class="rng"><input type="range" min="0" max="60" step="5" data-range="dim" aria-label="Dim the picture"><output aria-hidden="true"></output></span></div>`}
      <h3>On the page</h3>
      ${row('clock', 'clock', 'Clock and date', '', L.clock ? `<div class="sub">${seg('h24', String(L.h24), [['true', '24-hour'], ['false', '12-hour']], 'Clock')}</div>` : '')}
      ${row('greet', 'hand', 'Greeting', 'Good morning, good evening')}
      ${row('search', 'search', 'Search box', 'The address bar works too')}
      ${row('shortcuts', 'grid', 'Shortcuts', L.from === 'own' ? 'Sites you chose' : 'Sites you visit most', L.shortcuts ? `<div class="sub">${seg('from', L.from, [['own', 'My sites'], ['most', 'Most visited']], 'Shortcuts')}</div>` : '')}
      ${row('play', 'music', 'Now playing', 'Bottom left, with its play button')}
      <h3>Sections<small>Drag to change the order</small></h3>
      <div class="cards">${L.secs.map(([k, v]) => `<div class="pr card-r ${v ? '' : 'off'}" data-k="${k}"><button class="grip" data-grip="${k}" aria-label="Move ${SEC[k][0]} (arrow keys)">${ic('grip')}</button><span class="pi">${ic(SEC[k][2])}</span><span class="pt"><b>${SEC[k][0]}</b><small>${SEC[k][1]}</small></span>${sw('sec:' + k, v, SEC[k][0])}</div>`).join('')}</div>
      </div><footer><button class="ln" data-a="reset">${ic('reset')}Reset to default</button><span class="grow"></span><button class="done" data-a="czclose">Done</button></footer>`;
    if (panel.dataset.h === html) { dimShow(panel); return; }
    const sc = panel.querySelector('.scroll')?.scrollTop || 0;
    const focused = document.activeElement && panel.contains(document.activeElement) ? keyOf(document.activeElement) : null;
    panel.innerHTML = html;
    panel.dataset.h = html;
    panel.querySelector('.scroll').scrollTop = sc;
    if (focused) panel.querySelector(focused)?.focus({ preventScroll: true });
    dimShow(panel);
  }
  // The dim slider shows the amount kept; never touched while it is held (the page refreshes every second, and redrawing
  // the slider under the pointer used to drop it, or put the old amount back).
  let sliding = false;
  function dimShow(panel, force = false) {
    const r = panel.querySelector('[data-range="dim"]');
    if (!r || (sliding && !force)) return;
    if (+r.value !== L.dim) r.value = L.dim;
    r.style.setProperty('--p', (L.dim / 60 * 100).toFixed(1) + '%');
    const o = r.parentElement.querySelector('output');
    if (o) o.textContent = L.dim + '%';
  }
  const keyOf = e => { for (const a of ['data-sw', 'data-seg', 'data-bg', 'data-grip', 'data-range', 'data-a']) if (e.hasAttribute(a)) return `[${a}="${CSS.escape(e.getAttribute(a))}"]${a === 'data-seg' ? `[data-v="${CSS.escape(e.dataset.v)}"]` : ''}`; return null; };

  function openPanel(on) {
    const panel = sp.querySelector('.sp-panel');
    document.documentElement.classList.toggle('sp-cz-open', !!on);
    if (on) {
      panel.hidden = false;
      panelDraw(panel);
      panel.classList.remove('out');
      requestAnimationFrame(() => panel.classList.add('shown'));
      panel.querySelector('[data-a="czclose"]')?.focus({ preventScroll: true });
    } else if (!panel.hidden) {
      panel.classList.remove('shown');
      panel.classList.add('out');
      setTimeout(() => { if (panel.classList.contains('out')) panel.hidden = true; }, 170);
      sp.querySelector('.sp-cz').focus({ preventScroll: true });
    }
  }

  /** A choice made: shown at once, and kept by Vireo (which tells every start page). */
  function set(k, v) {
    L = { ...L, [k]: v };
    paint();
    post({ t: 'start-look', look: L });
  }
  function move(k, by) {
    const secs = L.secs.map(x => [...x]);
    const i = secs.findIndex(([x]) => x === k), j = Math.max(0, Math.min(secs.length - 1, i + by));
    if (i === j || i < 0) return;
    const [c] = secs.splice(i, 1);
    secs.splice(j, 0, c);
    set('secs', secs);
  }
  function toggleSection(k, on) { set('secs', L.secs.map(([x, v]) => [x, x === k ? on : v])); }

  /** Your own picture: made at most 2560 wide and turned into a JPEG here, then kept by Vireo in the profile's folder. */
  function usePicture(file) {
    if (!file || !/^image\//.test(file.type)) return;
    const url = URL.createObjectURL(file);
    const img = new Image();
    img.onload = () => {
      const scale = Math.min(1, 2560 / Math.max(img.naturalWidth, img.naturalHeight));
      const c = document.createElement('canvas');
      c.width = Math.max(1, Math.round(img.naturalWidth * scale));
      c.height = Math.max(1, Math.round(img.naturalHeight * scale));
      c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
      URL.revokeObjectURL(url);
      let data = c.toDataURL('image/jpeg', 0.86);
      if (data.length > 5_000_000) data = c.toDataURL('image/jpeg', 0.7);
      picture = data;
      hasPicture = true;
      L = { ...L, bg: 'picture' };
      paint();
      post({ t: 'start-picture', data });
    };
    img.onerror = () => URL.revokeObjectURL(url);
    img.src = url;
  }

  // ---- What clicks do ----
  function wire() {
    sp.addEventListener('click', e => {
      const el = e.target.closest('button, a, [data-dl]');
      if (!el || !sp.contains(el)) {
        if (!e.target.closest('.sp-panel')) openPanel(false);
        return;
      }
      const d = el.dataset;
      if (d.a === 'cz') return openPanel(sp.querySelector('.sp-panel').hidden);
      if (d.a === 'czclose') return openPanel(false);
      if (d.a === 'reset') { L = structuredClone(DEF); paint(); post({ t: 'start-reset' }); return; }
      if (d.a === 'pickagain') return sp.querySelector('.sp-pick').click();
      if (d.a === 'dlall') return post({ t: 'home-dl', a: 'all' });
      if (d.hide) { toggleSection(d.hide, false); return; }
      if (d.dla) { e.stopPropagation(); return post({ t: 'home-dl', a: d.dla, id: el.closest('[data-dl]').dataset.dl }); }
      if (d.dl) return post({ t: 'home-dl', a: 'open', id: d.dl });
      if (d.np) return post({ t: 'home-np', a: d.np });
      if (d.bg) { if (d.bg === 'picture' && !picture) return sp.querySelector('.sp-pick').click(); return set('bg', d.bg); }
      if (d.sw) { if (d.sw.startsWith('sec:')) return toggleSection(d.sw.slice(4), !L.secs.find(([k]) => k === d.sw.slice(4))?.[1]); return set(d.sw, !L[d.sw]); }
      if (d.seg) return set(d.seg, d.seg === 'h24' ? d.v === 'true' : d.v);
    });
    sp.addEventListener('keydown', e => {
      const row = e.target.closest?.('[data-dl]');
      if (row && e.target === row && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); post({ t: 'home-dl', a: 'open', id: row.dataset.dl }); }
    });
    // The dim slider: the picture follows while it moves; kept when let go.
    sp.addEventListener('pointerdown', e => { if (e.target.dataset?.range === 'dim') sliding = true; });
    const letGo = () => { if (!sliding) return; sliding = false; post({ t: 'start-look', look: L }); };
    addEventListener('pointerup', letGo);
    addEventListener('pointercancel', letGo);
    sp.addEventListener('input', e => {
      if (e.target.dataset.range !== 'dim') return;
      L = { ...L, dim: +e.target.value };
      sp.querySelector('.sp-dim').style.opacity = L.dim / 100;
      dimShow(sp.querySelector('.sp-panel'), true);
    });
    sp.addEventListener('change', e => {
      if (e.target.dataset.range === 'dim' && !sliding) post({ t: 'start-look', look: L }); // keys: kept at once
      if (e.target.classList.contains('sp-pick')) { usePicture(e.target.files?.[0]); e.target.value = ''; }
    });
    document.addEventListener('keydown', e => {
      if (e.key === 'Escape' && !sp.querySelector('.sp-panel').hidden) { e.preventDefault(); openPanel(false); }
      const g = e.target.closest?.('[data-grip]');
      if (g && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) { e.preventDefault(); move(g.dataset.grip, e.key === 'ArrowUp' ? -1 : 1); requestAnimationFrame(() => sp.querySelector(`[data-grip="${g.dataset.grip}"]`)?.focus()); }
    });
    // Dragging a section's row in Customize: the others make way; the page follows once it is let go.
    sp.addEventListener('pointerdown', e => {
      const g = e.target.closest('[data-grip]');
      if (!g || e.button !== 0) return;
      e.preventDefault();
      const rowEl = g.closest('.card-r'), list = rowEl.parentElement, k = g.dataset.grip;
      const y0 = e.clientY, rows = [...list.children], h = rowEl.offsetHeight + 4, from = rows.indexOf(rowEl);
      rowEl.classList.add('drag');
      list.classList.add('dragging');
      g.setPointerCapture(e.pointerId);
      let to = from;
      const mv = ev => {
        const dy = ev.clientY - y0;
        rowEl.style.transform = `translateY(${dy}px)`;
        to = Math.max(0, Math.min(rows.length - 1, from + Math.round(dy / h)));
        rows.forEach((r, i) => { if (r === rowEl) return; const s = from < to && i > from && i <= to ? -h : from > to && i < from && i >= to ? h : 0; r.style.transform = s ? `translateY(${s}px)` : ''; });
      };
      const up = () => {
        g.removeEventListener('pointermove', mv);
        rows.forEach(r => r.style.transform = '');
        rowEl.classList.remove('drag');
        list.classList.remove('dragging');
        if (to !== from) move(k, to - from);
      };
      g.addEventListener('pointermove', mv);
      g.addEventListener('pointerup', up, { once: true });
      g.addEventListener('pointercancel', up, { once: true });
    });
  }

  // The clock moves on, and the picture follows the time of day, even while nothing else changes.
  setInterval(() => { if (sp) paint(); }, 15000);

  window.StartLayout = {
    /** What Vireo sent (its "start" part): the look, the sites visited most, today's downloads, what plays, your picture. */
    render(start) {
      if (!start) return;
      if (start.same) { paint(); return; }
      if (start.look) {
        // While a choice is on its way (the slider held, a row dragged), what Vireo kept a moment ago does not undo it.
        const dragging = sp?.querySelector('.cards.dragging');
        if (!dragging) L = { ...DEF, ...start.look, ...(sliding ? { dim: L.dim } : {}) };
        hasPicture = !!start.look.hasPicture;
        if (!hasPicture) picture = '';
      }
      if (typeof start.picture === 'string') picture = start.picture;
      most = start.most || [];
      dl = start.dl || [];
      np = start.np || null;
      if (!sp) build();
      paint();
    },
  };
})();
