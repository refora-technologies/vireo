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

  // A wheel event the browser has already scrolled for (not cancelable: it did not wait for the page) is left alone: a glide
  // on top of it would move the page twice. The browser does that within one turn of the wheel the page did not take at its
  // start, and has been seen doing it for every turn on a page that had been open a while (as if it had lost track of this
  // listener: a fresh load of the page was fine). So the listener is also put in again, in case that is what happened.
  let relisten = 0;
  const onWheel = (e) => {
    const p = STYLES[style];
    if (!p || reduce.matches || e.defaultPrevented || e.ctrlKey || e.metaKey) return;
    const now = performance.now();
    if (!e.cancelable) {
      if (e.isTrusted && now > relisten) {
        relisten = now + 1000;
        setTimeout(() => { removeEventListener('wheel', onWheel, { passive: false }); addEventListener('wheel', onWheel, { passive: false }); }, 0);
      }
      return;
    }
    if (!fromWheel(e, now)) return;
    let dx = e.deltaX, dy = e.deltaY;
    if (e.deltaMode === 1) { dx *= 40; dy *= 40; }
    else if (e.deltaMode === 2) { dx *= innerWidth; dy *= innerHeight; }
    if (e.shiftKey && !dx) { dx = dy; dy = 0; }
    const el = target(e.target, dx, dy);
    if (!el) return;
    e.preventDefault();
    let run = runs.get(el);
    if (!run) {
      run = { px: el.scrollLeft, py: el.scrollTop, mx: el.scrollLeft, my: el.scrollTop, tx: el.scrollLeft, ty: el.scrollTop, sx: el.scrollLeft, sy: el.scrollTop, last: now };
      runs.set(el, run);
    }
    run.tx = Math.min(maxX(el), Math.max(0, run.tx + dx * p.step));
    run.ty = Math.min(maxY(el), Math.max(0, run.ty + dy * p.step));
    if (!frame) frame = requestAnimationFrame(tick);
  };
  addEventListener('wheel', onWheel, { passive: false });

  function tick(now) {
    frame = 0;
    const p = STYLES[style];
    for (const [el, run] of runs) {
      // Something else moved it meanwhile (the scrollbar dragged, the page jumped to an anchor, a key): that wins.
      if (!p || !el.isConnected || Math.abs(el.scrollTop - run.sy) > 3 || Math.abs(el.scrollLeft - run.sx) > 3) { runs.delete(el); continue; }
      const dt = Math.min(64, Math.max(1, now - run.last));
      run.last = now;
      const k1 = 1 - Math.exp(-dt / p.rise), k2 = 1 - Math.exp(-dt / p.tau);
      run.mx += (run.tx - run.mx) * k1;
      run.my += (run.ty - run.my) * k1;
      run.px += (run.mx - run.px) * k2;
      run.py += (run.my - run.py) * k2;
      if (Math.abs(run.tx - run.px) < 0.5 && Math.abs(run.tx - run.mx) < 0.5) run.px = run.mx = run.tx;
      if (Math.abs(run.ty - run.py) < 0.5 && Math.abs(run.ty - run.my) < 0.5) run.py = run.my = run.ty;
      el.scrollTo({ left: run.px, top: run.py, behavior: 'instant' });
      run.sx = el.scrollLeft; run.sy = el.scrollTop;
      // Stopped short (the page got shorter, or its end): the glide ends where it is.
      if (Math.abs(run.sy - run.py) > 2) run.ty = run.my = run.py = run.sy;
      if (Math.abs(run.sx - run.px) > 2) run.tx = run.mx = run.px = run.sx;
      if (run.px === run.tx && run.py === run.ty) runs.delete(el);
    }
    if (runs.size) frame = requestAnimationFrame(tick);
  }

  window.__vireoSmooth = { set(s) { style = s; if (!STYLES[s]) runs.clear(); } };
})();
