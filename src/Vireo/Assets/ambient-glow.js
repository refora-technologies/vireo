// YouTube's ambient glow (the colour of the video around the player), made strong, smooth and boundless (YouTube only;
// turning Ambient mode off in YouTube still turns it off).
//
// YouTube paints the glow into two small canvases (about 110 x 75) stretched over a box a little larger than the player and
// crossfaded as the video plays. Vireo keeps YouTube's colours and timing and changes how far and how smoothly they spread:
//
// - Reach: the glow goes a set distance beyond the player's edges, in screen pixels (a fifth of the window's width, 220 to
//   440 px), not in proportion to the player: a big player on a big screen would otherwise wash the whole page. The canvases
//   are enlarged just enough to have that room, so the glow never stops at the edge of YouTube's box.
// - Fade: full strength at the player's edge, then a long eased fade to nothing (no edge anywhere).
// - Smooth: blurred by about 36 screen pixels, so the stretched little picture shows no steps; and a fine grain in the fade
//   (each glow pixel let through at 95 to 100%, at random) breaks up the last shade-steps, as designers dither a gradient.
//   It is part of the glow's mask, so it only ever thins the glow where there is glow.
// - Strength: colour, not light (the "vireo-ambient" style in MainWindow.Media.cs saturates the glow and lifts it a little).
(() => {
  if (!/(^|\.)youtube\.com$/.test(location.hostname)) return;

  let grain = '';
  const makeGrain = () => {
    const t = document.createElement('canvas');
    t.width = t.height = 128;
    const g = t.getContext('2d');
    const img = g.createImageData(128, 128);
    for (let i = 0; i < img.data.length; i += 4) {
      img.data[i + 3] = 255 - Math.round(Math.random() * Math.random() * 13); // mostly near opaque, now and then a little less
    }
    g.putImageData(img, 0, 0);
    return `url(${t.toDataURL('image/png')})`;
  };

  // A smooth fade (smoothstep), as gradient stops from full at the player's edge to nothing at the reach.
  const FADE = [0, .08, .18, .3, .42, .55, .68, .8, .9, .97, 1].map(t => [t, 1 - t * t * (3 - 2 * t)]);
  const stops = (edge, reach, size) => {
    // Along one axis of the canvas (local pixels): nothing beyond the reach, full over the player, the fade between.
    const a = [], b = [];
    for (const [t, o] of FADE) {
      a.push(`rgba(0,0,0,${o.toFixed(3)}) ${(edge - reach * t).toFixed(1)}px`);
      b.push(`rgba(0,0,0,${o.toFixed(3)}) ${(size - edge + reach * t).toFixed(1)}px`);
    }
    return a.reverse().join(',') + ',' + b.join(',');
  };

  let last = '';
  const fit = () => {
    const host = document.getElementById('cinematics');
    if (!host) return;
    if (window.__vireoGlowOff) { // the self-test's look at YouTube's own glow
      for (const c of host.querySelectorAll('canvas')) if (c.dataset.vireoGlow) {
        delete c.dataset.vireoGlow;
        for (const p of ['transform', 'filter', 'mask-image', '-webkit-mask-image', 'mask-size', '-webkit-mask-size', 'mask-repeat', '-webkit-mask-repeat', 'mask-composite', '-webkit-mask-composite', 'transform-origin']) c.style.removeProperty(p);
      }
      return;
    }
    const player = host.getBoundingClientRect();
    if (player.width < 50 || player.height < 50) return;
    const reach = Math.round(Math.min(440, Math.max(220, innerWidth * 0.2)));
    grain ||= makeGrain();
    for (const c of host.querySelectorAll('canvas')) {
      const lw = c.offsetWidth, lh = c.offsetHeight;
      if (lw < 2 || lh < 2) continue;
      // Its size on screen before Vireo's enlarging (YouTube scales the box it sits in).
      const box = (c.parentElement || c).getBoundingClientRect();
      if (box.width < 2 || box.height < 2) continue;
      const k = Math.max(1, (player.width + 2 * reach + 24) / box.width, (player.height + 2 * reach + 24) / box.height);
      const sx = box.width / lw * k, sy = box.height / lh * k; // local pixels to screen pixels
      // The player's edges in the canvas's own pixels (the canvas is centred on the player).
      const ex = (box.width * k - player.width) / 2 / sx, ey = (box.height * k - player.height) / 2 / sy;
      const key = `${lw}x${lh} ${k.toFixed(3)} ${ex.toFixed(1)} ${ey.toFixed(1)} ${reach}`;
      if (c.dataset.vireoGlow === key && c.style.transform) continue; // (unless YouTube replaced its style)
      c.dataset.vireoGlow = key;
      const h = `linear-gradient(to right,${stops(ex, reach / sx, lw)})`;
      const v = `linear-gradient(to bottom,${stops(ey, reach / sy, lh)})`;
      const s = c.style;
      s.transformOrigin = '50% 50%';
      s.transform = `scale(${k.toFixed(4)})`;
      s.filter = `blur(${(36 / Math.min(sx, sy)).toFixed(2)}px)`;
      s.webkitMaskImage = s.maskImage = `${grain},${h},${v}`;
      s.webkitMaskSize = s.maskSize = '128px 128px,100% 100%,100% 100%';
      s.webkitMaskRepeat = s.maskRepeat = 'repeat,no-repeat,no-repeat';
      s.webkitMaskComposite = 'source-in';
      s.maskComposite = 'intersect';
      last = key;
    }
  };

  const start = () => {
    fit();
    const ro = new ResizeObserver(() => fit());
    let watched = null;
    // YouTube is a single-page site: the player (and its glow) comes and goes, and changes size with theatre mode.
    setInterval(() => {
      const host = document.getElementById('cinematics');
      if (host && host !== watched) { ro.disconnect(); ro.observe(host); watched = host; }
      fit();
    }, 1000);
    addEventListener('resize', fit, { passive: true });
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true }); else start();
  window.__vireoGlowFit = () => last; // for the self-test: the last fit made
})();
