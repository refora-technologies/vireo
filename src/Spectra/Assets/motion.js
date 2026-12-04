// Spectra's shared "water" motion for its built-in pages (start page, welcome, reader, Page Grabber). The ripple itself is
// prism/ripple.js; this file adds the rest of the water language, so no page copies it:
//
//   flow     lists and grids come in one after another, 20–30 ms apart, rising 6–8 px (the whole stagger capped at ~250 ms)
//   meniscus a field's focus edge swells in softly, like the rim of water against glass   (class "m-mn" on the field)
//   fill     a progress bar rises like liquid with a faint sheen passing over it         (class "m-fill" on the bar)
//   caustic  one very faint, slow drift of light on a large empty page (13 s, once; it then rests), paused while hidden
//   settle   a popover opens with surface tension: from 96%, a fade, a hair past full size; it closes quicker
//
// Rules it keeps: only transform and opacity move; nothing takes the mouse or the focus; everything is off when Windows
// shows fewer animations (prefers-reduced-motion), where states simply change. The styles go in through one <style>
// element (allowed by the reader's style-src 'unsafe-inline'); flow runs through the Web Animations API.
(() => {
  const EASE = 'cubic-bezier(.2,.8,.2,1)';
  const reduced = matchMedia('(prefers-reduced-motion: reduce)');

  const css = `
  :root { --m-ease: ${EASE}; --m-settle: cubic-bezier(.22,1.08,.36,1); --m-edge: currentColor; }
  /* meniscus: a soft second edge outside the field's own focus line, swelling in from a hair smaller */
  .m-mn { position: relative; }
  .m-mn::after { content: ""; position: absolute; inset: -4px; border-radius: calc(var(--m-r, 12px) + 4px); pointer-events: none;
    box-shadow: 0 0 0 1px color-mix(in srgb, var(--m-edge) 16%, transparent), 0 0 14px color-mix(in srgb, var(--m-edge) 9%, transparent);
    opacity: 0; transform: scale(.985); transition: opacity 180ms var(--m-ease), transform 180ms var(--m-ease); }
  .m-mn:focus-within::after { opacity: 1; transform: none; transition: opacity 280ms var(--m-ease), transform 360ms var(--m-settle); }
  /* liquid fill: the bar rises from its start; a faint sheen passes over it now and then */
  .m-fill { transform-origin: 0 50%; position: relative; overflow: hidden; }
  .m-fill.m-rise { animation: m-rise 620ms var(--m-ease) both; animation-delay: var(--m-d, 0ms); }
  @keyframes m-rise { from { transform: scaleX(0); } }
  .m-fill::after { content: ""; position: absolute; inset: 0; pointer-events: none; transform: translateX(-100%);
    background: linear-gradient(90deg, transparent, color-mix(in srgb, #fff 45%, transparent), transparent);
    animation: m-sheen 3.6s var(--m-ease) 900ms 2; } /* twice, then still: an endless sheen kept the page drawing ~15% of a core at rest */
  :root.light .m-fill::after { background: linear-gradient(90deg, transparent, rgba(255,255,255,.7), transparent); }
  @keyframes m-sheen { 0% { transform: translateX(-100%); } 45%, 100% { transform: translateX(100%); } }
  /* caustic: two pale pools of light drifting very slowly over the page's empty space */
  html.m-has-caustic body { background: transparent; } /* the page's colour stays on the root, under the shimmer */
  .m-caustic { position: fixed; inset: -10%; z-index: -1; pointer-events: none; overflow: hidden; }
  .m-caustic::before { content: ""; position: absolute; inset: 0; will-change: transform, opacity;
    background: radial-gradient(34% 24% at 30% 30%, rgba(255,255,255,.035), transparent 70%),
                radial-gradient(28% 22% at 70% 64%, rgba(255,255,255,.028), transparent 70%);
    animation: m-caustic 13s ease-in-out 1 forwards; } /* one slow drift, then it rests where it ended: endless, it kept the page drawing every frame (~20% of a core) */
  :root.light .m-caustic::before { background: radial-gradient(34% 24% at 30% 30%, rgba(0,0,0,.022), transparent 70%),
                radial-gradient(28% 22% at 70% 64%, rgba(0,0,0,.018), transparent 70%); }
  @keyframes m-caustic { 0% { transform: translate(-3%, -2%) rotate(0deg) scale(1); opacity: .6; } 50% { opacity: 1; }
    100% { transform: translate(3%, 2.5%) rotate(6deg) scale(1.08); opacity: .7; } }
  .at-rest .m-caustic::before, .m-hidden .m-caustic::before, .at-rest .m-fill::after, .m-hidden .m-fill::after { animation-play-state: paused; }
  /* surface tension for a popover that is shown with a class ("open") rather than display */
  .m-pop { visibility: hidden; opacity: 0; transform: scale(.96) translateY(-4px); pointer-events: none;
    transition: opacity 140ms cubic-bezier(.4,0,1,1), transform 160ms cubic-bezier(.4,0,1,1), visibility 0s linear 160ms; }
  .m-pop.open { visibility: visible; opacity: 1; transform: none; pointer-events: auto;
    transition: opacity 200ms var(--m-ease), transform 320ms var(--m-settle), visibility 0s; }
  /* liquid hover for plain buttons on these pages */
  .m-liquid { transition: background-color 160ms var(--m-ease), color 160ms var(--m-ease), border-color 160ms var(--m-ease), box-shadow 160ms var(--m-ease); }
  @media (prefers-reduced-motion: reduce) {
    .m-mn::after, .m-mn:focus-within::after, .m-pop, .m-pop.open, .m-liquid { transition: none; }
    .m-fill.m-rise, .m-fill::after, .m-caustic::before { animation: none; }
    .m-fill::after { display: none; }
  }`;
  const style = document.createElement('style');
  style.id = 'spectra-motion';
  style.textContent = css;
  (document.head || document.documentElement).appendChild(style);

  // Slow background motion rests while the page is hidden.
  const rest = () => document.documentElement.classList.toggle('m-hidden', document.visibilityState === 'hidden');
  document.addEventListener('visibilitychange', rest);
  rest();

  /**
   * Flow: the elements come in one after another. Options: step (ms between items), cap (largest delay), drift (px),
   * duration, delay (before the first). Returns how many moved (0 with reduced motion).
   */
  function flow(items, o = {}) {
    if (reduced.matches) return 0;
    const step = o.step ?? 26, cap = o.cap ?? 250, drift = o.drift ?? 7, dur = o.duration ?? 380, delay = o.delay ?? 0;
    let n = 0;
    for (const el of items) {
      if (!el || !el.animate || el.hidden || !el.getClientRects().length) continue;
      el.animate([{ opacity: 0, transform: `translateY(${drift}px)` }, { opacity: 1, transform: 'none' }],
        { duration: dur, delay: delay + Math.min(cap, n * step), easing: EASE, fill: 'backwards' });
      n++;
    }
    return n;
  }

  /** The children of a container flow in (see flow). */
  const flowChildren = (el, o) => el ? flow([...el.children], o) : 0;

  /** Bars (class m-fill) rise like liquid; d = stagger between them, base = wait before the first (e.g. until its row is in). */
  function fill(bars, d = 40, base = 0) {
    let i = 0;
    for (const b of bars) { b.style.setProperty('--m-d', (base + i++ * d) + 'ms'); b.classList.remove('m-rise'); void b.offsetWidth; b.classList.add('m-rise'); }
  }

  /** One faint caustic layer behind the page (only one per page). */
  function caustic() {
    if (document.querySelector('.m-caustic')) return;
    const c = document.createElement('div');
    c.className = 'm-caustic';
    c.setAttribute('aria-hidden', 'true');
    document.documentElement.classList.add('m-has-caustic');
    document.body.prepend(c);
  }

  window.SpectraMotion = { flow, flowChildren, fill, caustic, EASE };
})();
