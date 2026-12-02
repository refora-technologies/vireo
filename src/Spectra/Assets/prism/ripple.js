// Spectra's "water" touch for its web pages (the Google-apps widget, the start page, the welcome page): a soft ripple
// spreads from the exact point you press, like a drop on still water, and fades away; toggles slide like a droplet.
//
// One shared file, loaded as a plain script. Which elements ripple comes from the script tag's data-ripple attribute
// (a CSS selector), e.g. <script src="prism/ripple.js" data-ripple="button, .site"></script>.
//
// Rules it keeps: only transform and opacity animate; the ripple layer never takes the mouse (pointer-events: none) and
// never stops or cancels the press, so clicks, focus and the widget's header drag work as before; every ripple is
// removed when it has faded; nothing ripples when Windows is set to show fewer animations (prefers-reduced-motion).
// Styles are set through the CSSOM (element.style), which a page's Content-Security-Policy does not block.
(() => {
  const me = document.currentScript;
  const SELECTOR = (me && me.dataset.ripple) || 'button';
  const SWITCHES = (me && me.dataset.droplet) || '';
  const LENGTH = 620;                       // ms: spread and fade (water: 500–700 ms)
  const EASE = 'cubic-bezier(.2,.8,.2,1)';
  const reduced = matchMedia('(prefers-reduced-motion: reduce)');

  // White ~10% on dark pages, black ~7% on light ones (a page can override with --ripple).
  function tint(el) {
    const own = getComputedStyle(el).getPropertyValue('--ripple').trim();
    if (own) return own;
    const root = document.documentElement;
    const light = root.classList.contains('light') || getComputedStyle(root).colorScheme === 'light';
    return light ? 'rgba(0,0,0,.07)' : 'rgba(255,255,255,.10)';
  }

  // The clipped layer the ripples live in: the element's own rounded shape, over its content, never under the mouse.
  function layerOf(el) {
    let host = el.querySelector(':scope > .rpl-host');
    if (host) return host;
    if (getComputedStyle(el).position === 'static') el.style.position = 'relative';
    host = document.createElement('span');
    host.className = 'rpl-host';
    host.setAttribute('aria-hidden', 'true');
    Object.assign(host.style, {
      position: 'absolute', inset: '0', borderRadius: 'inherit', overflow: 'hidden',
      pointerEvents: 'none', zIndex: '2', contain: 'strict',
    });
    el.append(host);
    return host;
  }

  function splash(el, x, y) {
    const r = el.getBoundingClientRect();
    if (!r.width || !r.height) return;
    const px = x - r.left, py = y - r.top;
    // Big enough to reach the farthest corner, so the whole surface is touched by the end.
    const reach = Math.hypot(Math.max(px, r.width - px), Math.max(py, r.height - py));
    const host = layerOf(el);
    const c = tint(el);
    const drop = document.createElement('span');
    drop.className = 'rpl';
    Object.assign(drop.style, {
      position: 'absolute', left: px - reach + 'px', top: py - reach + 'px', width: reach * 2 + 'px', height: reach * 2 + 'px',
      borderRadius: '50%', pointerEvents: 'none', willChange: 'transform, opacity',
      // a soft rim, a little brighter at the crest, like light on a small wave
      background: `radial-gradient(closest-side, color-mix(in srgb, ${c} 70%, transparent), ${c} 86%, transparent)`,
      transform: 'scale(.08)',
    });
    host.append(drop);
    const done = () => { drop.remove(); if (!host.querySelector('.rpl')) host.remove(); };
    const a = drop.animate(
      [{ transform: 'scale(.08)', opacity: 1 }, { opacity: 1, offset: 0.22 }, { transform: 'scale(1)', opacity: 0 }],
      { duration: LENGTH, easing: EASE, fill: 'forwards' });
    a.onfinish = done;
    a.oncancel = done;
    setTimeout(done, LENGTH + 400); // in case the page was hidden and the animation never ran
  }

  document.addEventListener('pointerdown', (e) => {
    if (e.button !== 0 || reduced.matches || !e.target.closest) return;
    const el = e.target.closest(SELECTOR);
    if (!el || el.disabled || el.getAttribute('aria-disabled') === 'true') return;
    splash(el, e.clientX, e.clientY);
  }, { passive: true, capture: true });

  // Keyboard presses ripple from the middle, so Enter and Space feel the same as a click.
  document.addEventListener('keydown', (e) => {
    if (reduced.matches || e.repeat || (e.key !== 'Enter' && e.key !== ' ')) return;
    const el = document.activeElement && document.activeElement.closest && document.activeElement.closest(SELECTOR);
    if (!el || el.matches('input, textarea')) return;
    const r = el.getBoundingClientRect();
    splash(el, r.left + r.width / 2, r.top + r.height / 2);
  }, { passive: true });

  // Droplet toggles: when a switch the user just pressed flips, its knob stretches a little mid-way and settles round.
  // (Uses the separate CSS "scale" property, so the page's own transform transition on the knob is untouched.)
  if (SWITCHES) {
    let pressed = null, pressedAt = 0;
    document.addEventListener('pointerdown', (e) => {
      const sw = e.target.closest && e.target.closest(SWITCHES);
      if (sw) { pressed = sw; pressedAt = performance.now(); }
    }, { passive: true, capture: true });
    new MutationObserver((list) => {
      if (reduced.matches) return;
      for (const m of list) {
        const sw = m.target;
        if (sw !== pressed || performance.now() - pressedAt > 2000) continue;
        if (m.oldValue !== null && m.oldValue.split(/\s+/).includes('on') === sw.classList.contains('on')) continue;
        pressed = null;
        const knob = sw.querySelector('i');
        if (knob) knob.animate([{ scale: '1 1' }, { scale: '1.32 .86', offset: 0.38 }, { scale: '1 1' }], { duration: 380, easing: EASE });
      }
    }).observe(document.body, { subtree: true, attributes: true, attributeFilter: ['class'], attributeOldValue: true });
  }

  // Slow background motion (the widget's glow and its caustic shimmer) rests while the window is hidden.
  const rest = () => document.documentElement.classList.toggle('at-rest', document.visibilityState === 'hidden');
  document.addEventListener('visibilitychange', rest);
  rest();

  window.SpectraRipple = { splash, LENGTH };
})();
