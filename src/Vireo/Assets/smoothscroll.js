// Vireo's smooth scrolling, the way Zen's feels: each turn of the mouse wheel glides to where it is going and settles softly,
// in the page and in any box inside it that scrolls. Vireo sets the style below ("zen", "quick" or "off").
// It steps aside whenever something else should decide: a site that handles the wheel itself (maps, editors, games call
// preventDefault, which is checked after the page has seen the event), Ctrl+wheel (zoom), a touchpad (it already scrolls
// smoothly, pixel by pixel), a box that snaps to places (carousels, a feed of short videos: a glide in small steps would be
// snapped back each time, so the browser's own snapping scroll moves it), and "reduce motion" in Windows. A box that keeps
// the wheel to itself (overscroll-behavior) does so here too: at its end the page behind it does not move.
(() => {
  if (window.__vireoSmooth) return;
  // Two smoothing steps, one after the other: the first (rise) lets the speed build up over a few frames, the second (tau)
  // slows it to a stop. With one step the glide started at full speed: a kick on every notch, and a wheel turned steadily
  // pulsed (its speed rose and fell by half between notches; now under a fifth for Soft).
  const STYLES = {
    zen:   { rise: 45, tau: 110, step: 1.0 },  // soft: a long, calm glide
    quick: { rise: 35, tau: 70,  step: 1.0 },  // shorter, still smooth
  };
  let style = '__VIREO_SMOOTH__';
  const reduce = matchMedia('(prefers-reduced-motion: reduce)');
  const runs = new Map(); // element → { px, py (where it is), mx, my (the first step), tx, ty (where it goes), sx, sy, last }
  let frame = 0;
  let padUntil = 0;       // a touchpad is being used (its small, fast steps): leave it to the browser for a moment

  const se = () => document.scrollingElement || document.documentElement;
  /**
   * Whether the body is a box that scrolls by itself. Usually it is not: its overflow is handed to the page. But when the
   * html element has an overflow of its own (html, body { height: 100%; overflow-x: hidden }, as many sites have it), the body
   * keeps its own and, at the window's height, it is the body that scrolls while the page never moves.
   */
  const bodyIsBox = () => {
    const b = document.body;
    if (!b || b === se()) return false;
    const h = styleOf(document.documentElement);
    return h.overflowX !== 'visible' || h.overflowY !== 'visible';
  };
  const maxY = (el) => Math.max(0, el.scrollHeight - el.clientHeight);
  const maxX = (el) => Math.max(0, el.scrollWidth - el.clientWidth);
  const scrollsY = (v) => v === 'auto' || v === 'scroll' || v === 'overlay';

  // Computed styles, kept for the length of one wheel gesture (a style read can force the page to lay itself out).
  let styles = new WeakMap(), stylesAt = 0;
  const styleOf = (el) => {
    const now = performance.now();
    if (now - stylesAt > 400) { styles = new WeakMap(); }
    stylesAt = now;
    let cs = styles.get(el);
    if (!cs) {
      const c = getComputedStyle(el);
      cs = { overflowX: c.overflowX, overflowY: c.overflowY, overflow: c.overflow, snap: c.scrollSnapType, keepX: c.overscrollBehaviorX, keepY: c.overscrollBehaviorY };
      styles.set(el, cs);
    }
    return cs;
  };
  /** The nearest box that can still move this way (else the page), or null when nothing can: the browser decides then. */
  function target(start, dx, dy) {
    let el = start && start.nodeType === 1 ? start : start && start.parentElement;
    while (el && el !== se() && el !== document.documentElement) {
      if (el === document.body && !bodyIsBox()) { el = el.parentElement; continue; } // the page: below
      const cs = styleOf(el);
      const run = runs.get(el);
      const y = run ? run.ty : el.scrollTop, x = run ? run.tx : el.scrollLeft;
      const canY = dy && scrollsY(cs.overflowY) && maxY(el) > 1, canX = dx && scrollsY(cs.overflowX) && maxX(el) > 1;
      if (canY || canX) {
        if (cs.snap && cs.snap !== 'none') return null; // it snaps: the browser scrolls it
        if (canY && (dy < 0 ? y > 0.5 : y < maxY(el) - 0.5)) return el;
        if (canX && (dx < 0 ? x > 0.5 : x < maxX(el) - 0.5)) return el;
        if ((canY && cs.keepY !== 'auto') || (canX && cs.keepX !== 'auto')) return null; // at its end, and it keeps the wheel
      }
      el = el.parentElement || (el.getRootNode && el.getRootNode().host) || null;
    }
    const doc = se();
    const cs = getComputedStyle(document.body || doc);
    if (cs.overflow === 'hidden' && getComputedStyle(doc).overflow === 'hidden') return null; // the page is locked (a dialog is open)
    const snap = styleOf(doc).snap;
    if (snap && snap !== 'none') return null; // the whole page snaps from screen to screen: the browser scrolls it
    const run = runs.get(doc);
    const y = run ? run.ty : doc.scrollTop, x = run ? run.tx : doc.scrollLeft;
    if (dy && (dy < 0 ? y > 0.5 : y < maxY(doc) - 0.5)) return doc;
    if (dx && (dx < 0 ? x > 0.5 : x < maxX(doc) - 0.5)) return doc;
    return null;
  }

  /** A mouse wheel turns in whole notches (wheelDelta in steps of 120); a touchpad streams many small, uneven steps. */
  function fromWheel(e, now) {
    if (e.deltaMode === 1 || e.deltaMode === 2) return true;
    const w = e.wheelDeltaY || e.wheelDeltaX || 0;
    const notch = w !== 0 && w % 120 === 0;
    if (!notch || (Math.abs(e.deltaY) < 30 && Math.abs(e.deltaX) < 30)) { padUntil = now + 220; return false; }
    return now > padUntil;
  }

  // A page that is busy (its own scripts hold it for long stretches, as on heavy sites with ads) cannot glide evenly: the glide
  // is drawn by the page, and its frames come late, so it moves in jumps. The browser's own scrolling (it glides too, a shorter
  // glide) runs beside the page and stays even. So while a page is busy the wheel is left to the browser, and the listener
  // becomes passive, so the browser does not even wait for the page before it scrolls. When the page is calm again the glide
  // comes back, from the next turn of the wheel.
  let frameMs = 16.7;      // the screen's frame time, as seen in glides (the shortest frame)
  let busyUntil = 0;       // the browser scrolls until then
  let passive = false;
  let probing = false;
  let lateSeen = 0;        // late glide frames so far (for Vireo's own checks)
  const BUSY_FOR = 4000;
  const markBusy = (now) => { busyUntil = Math.max(busyUntil, now + BUSY_FOR); };
  // Long tasks while a page loads are what loading is (nearly every page has them): only those after it has settled count.
  // During the load, a glide that falls behind is still seen (late frames, in tick).
  let settledAt = Infinity;
  const settle = () => { settledAt = performance.now() + 1000; };
  if (document.readyState === 'complete') settle(); else addEventListener('load', settle, { once: true });
  try {
    new PerformanceObserver(() => { const now = performance.now(); if (now > settledAt) markBusy(now); }).observe({ type: 'longtask' });
  } catch { /* older engine */ }
  let timer = 0;
  const listen = (asPassive) => {
    if (asPassive === passive) return;
    removeEventListener('wheel', onWheel, { passive });
    passive = asPassive;
    addEventListener('wheel', onWheel, { passive });
    if (passive) later();
  };
  /** Frames late enough to see: two frames missed at 60 Hz, three at higher rates. */
  const isLate = (dt) => dt > Math.max(1.8 * frameMs, 22);
  /** While the browser scrolls: once the busy time is over, a look at the page's frames, so the glide is back for the next turn. */
  function later() {
    clearTimeout(timer);
    timer = setTimeout(() => { timer = 0; if (passive && STYLES[style]) probe(); }, Math.max(0, busyUntil - performance.now()) + 50);
  }
  /** A short look (24 frames) at the page's frames: calm again, the glide comes back; still late, the browser goes on scrolling. */
  function probe() {
    if (probing) return;
    probing = true;
    let last = 0;
    const gaps = [];
    const f = () => {
      const t = performance.now(); // when the frame really ran
      if (last) gaps.push(t - last);
      last = t;
      if (gaps.length < 24) { requestAnimationFrame(f); return; }
      probing = false;
      frameMs = Math.min(frameMs, Math.max(4, Math.min(...gaps)));
      const now = performance.now();
      if (!STYLES[style]) return;
      if (gaps.some(isLate)) { markBusy(now); later(); }
      else if (now >= busyUntil) listen(false);
      else later();
    };
    requestAnimationFrame(f);
  }

  // A wheel event the browser has already scrolled for (not cancelable: it did not wait for the page) is left alone: a glide
  // on top of it would move the page twice. The browser does that within one turn of the wheel the page did not take at its
  // start, and has been seen doing it for every turn on a page that had been open a while (as if it had lost track of this
  // listener: a fresh load of the page was fine). So the listener is also put in again, in case that is what happened.
  let relisten = 0;
  const onWheel = (e) => {
    const p = STYLES[style];
    if (!p || reduce.matches || e.defaultPrevented || e.ctrlKey || e.metaKey) return;
    const now = performance.now();
    if (passive) { if (now >= busyUntil) probe(); return; }
    if (!e.cancelable) {
      if (e.isTrusted && now > relisten) {
        relisten = now + 1000;
        setTimeout(() => { removeEventListener('wheel', onWheel, { passive }); addEventListener('wheel', onWheel, { passive }); }, 0);
      }
      return;
    }
    if (!fromWheel(e, now)) return;
    // A new turn on a busy page (one with long tasks): the browser scrolls it (a glide already under way finishes first).
    if (now < busyUntil && runs.size === 0) { listen(true); return; }
    let dx = e.deltaX, dy = e.deltaY;
    if (e.deltaMode === 1) { dx *= 40; dy *= 40; }
    else if (e.deltaMode === 2) { dx *= innerWidth; dy *= innerHeight; }
    if (e.shiftKey && !dx) { dx = dy; dy = 0; }
    const el = target(e.target, dx, dy);
    if (!el) return;
    e.preventDefault();
    let run = runs.get(el);
    if (!run) {
      const x = el.scrollLeft, y = el.scrollTop;
      run = { px: x, py: y, mx: x, my: y, tx: x, ty: y, sx: x, sy: y, last: now, late: 0 };
      runs.set(el, run);
    }
    run.tx = Math.min(maxX(el), Math.max(0, run.tx + dx * p.step));
    run.ty = Math.min(maxY(el), Math.max(0, run.ty + dy * p.step));
    if (!frame) frame = requestAnimationFrame(tick);
  };
  // Off: the listener never holds the browser back (it only waits to be told a style).
  passive = !STYLES[style];
  addEventListener('wheel', onWheel, { passive });

  function tick(now) {
    frame = 0;
    const p = STYLES[style];
    for (const [el, run] of runs) {
      // Where it is, read at the start of the frame (the page is laid out then: a read after the move below would make the
      // page lay itself out again, every frame). Off from where the last frame put it: something else moved it meanwhile
      // (the scrollbar dragged, the page jumped to an anchor, a key), or it stopped short (the page got shorter, or its end).
      // Either way the glide ends where it is.
      if (!p || !el.isConnected) { runs.delete(el); continue; }
      const sx = el.scrollLeft, sy = el.scrollTop;
      if (Math.abs(sy - run.sy) > 3 || Math.abs(sx - run.sx) > 3) { runs.delete(el); continue; }
      const raw = now - run.last;
      // Late: by the clock when this frame really ran (the frame's own time can be from before the page let it run).
      const at = performance.now(), ran = at - (run.at || at);
      run.at = at;
      if (raw >= 1 && raw < frameMs) frameMs = Math.max(4, raw);
      if (isLate(Math.max(raw, ran))) { lateSeen++; if (++run.late >= 3) markBusy(now); } // this page cannot keep up: the next turn goes to the browser
      const dt = Math.min(64, Math.max(1, raw));
      run.last = now;
      const k1 = 1 - Math.exp(-dt / p.rise), k2 = 1 - Math.exp(-dt / p.tau);
      run.mx += (run.tx - run.mx) * k1;
      run.my += (run.ty - run.my) * k1;
      run.px += (run.mx - run.px) * k2;
      run.py += (run.my - run.py) * k2;
      // The last pixel is not crept over a frame at a time: it is there.
      if (Math.abs(run.tx - run.px) < 1 && Math.abs(run.tx - run.mx) < 1) run.px = run.mx = run.tx;
      if (Math.abs(run.ty - run.py) < 1 && Math.abs(run.ty - run.my) < 1) run.py = run.my = run.ty;
      el.scrollTo({ left: run.px, top: run.py, behavior: 'instant' });
      run.sx = run.px; run.sy = run.py;
      if (run.px === run.tx && run.py === run.ty) runs.delete(el);
    }
    if (runs.size) frame = requestAnimationFrame(tick);
    // A glide that could not keep up has ended: from now on the browser scrolls, until the page is seen calm again (probe).
    else if (now < busyUntil) listen(true);
  }

  window.__vireoSmooth = {
    set(s) {
      style = s;
      if (!STYLES[s]) { runs.clear(); clearTimeout(timer); listen(true); }
      else if (passive && performance.now() >= busyUntil) listen(false);
    },
    /** For Vireo's own checks: who scrolls the next turn ("glide" or "browser"). */
    get who() { return !STYLES[style] || passive || performance.now() < busyUntil ? 'browser' : 'glide'; },
    get why() { return `passive ${passive}, busy for ${Math.round(busyUntil - performance.now())} ms, frame ${frameMs.toFixed(1)} ms, late ${lateSeen}`; },
  };
})();
