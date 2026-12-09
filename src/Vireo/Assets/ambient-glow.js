// YouTube's ambient glow (the colour of the video around the player), made strong, smooth and boundless (YouTube only;
// turning Ambient mode off in YouTube still turns it off).
//
// YouTube paints the glow into two small canvases (about 110 x 75) stretched over a box a little larger than the player and
// crossfaded as the video plays. Vireo keeps YouTube's colours and timing and changes how far and how smoothly they spread:
//
// - Reach: the glow goes a set distance beyond the player's edges, in screen pixels (a fifth of the window's width, 220 to
//   440 px), not in proportion to the player: a big player on a big screen would otherwise wash the whole page. The canvases
//   are enlarged just enough to have that room, so the glow never stops at the edge of YouTube's box.
// - Fade: YouTube's own. Its picture already fades softly to nothing at its edges; Vireo only makes it larger. (A fade mask
//   of Vireo's own, tried before, drew fine streaks across the page in the dark part of the fade: there is none.)
// - Smooth: the colours are made stronger first and blurred after (filter order on the canvas), so the blur turns the
//   stronger colours' steps into an even fade; the other way round (blur, then stronger) widened every one-shade step of the
//   small picture into two or three, seen as lines across the page. No grain: only colour, fading.
// - Strength: "vireo-ambient" in MainWindow.Media.cs sets the colour lift (--vireo-glow-colour); this script applies it.
(() => {
  if (!/(^|\.)youtube\.com$/.test(location.hostname)) return;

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
      const s = c.style;
      s.transformOrigin = '50% 50%';
      s.transform = `scale(${k.toFixed(4)})`;
      // Stronger first, then blurred (see the top): the blur is wide enough (in screen pixels) to melt the small picture's own
      // pixels, which are stretched to about 27 screen pixels each.
      const texel = Math.max(box.width * k / c.width, box.height * k / c.height);
      s.filter = `var(--vireo-glow-colour, brightness(1)) blur(${(Math.max(40, texel * 1.6) / Math.min(sx, sy)).toFixed(2)}px)`;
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
