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
// - Cost: the blur is made on a small picture of Vireo's own (an eighth of the size on screen), a dozen times a second, and
//   the graphics card only stretches it. Blurred by the page (a filter on YouTube's canvases, as before 2026-12-16) it was
//   worked out again over more than the whole player for every frame: half of a laptop's graphics, and videos dropped frames.
// - Strength: "vireo-ambient" in MainWindow.Media.cs sets the colour lift (--vireo-glow-colour); this script applies it.
(() => {
  if (!/(^|\.)youtube\.com$/.test(location.hostname)) return;

  const SHRINK = 8; // screen pixels to one pixel of the small picture
  let last = '', how = '', glow = null, paint = null;
  const drop = host => {
    for (const c of host?.querySelectorAll('canvas[data-vireo-glow]') || []) { delete c.dataset.vireoGlow; c.style.visibility = ''; }
    glow?.remove();
    glow = paint = null;
  };
  const fit = () => {
    const host = document.getElementById('cinematics');
    if (!host) { if (glow) drop(null); return; }
    if (window.__vireoGlowOff) { drop(host); return; } // the self-test's look at YouTube's own glow
    const player = host.getBoundingClientRect();
    const theirs = [...host.querySelectorAll('canvas')].filter(c => c !== glow && c.offsetWidth > 1 && c.offsetHeight > 1);
    if (player.width < 50 || player.height < 50 || !theirs.length) return;
    const reach = Math.round(Math.min(440, Math.max(220, innerWidth * 0.2)));
    // YouTube's picture as it shows it (it scales the box its canvases sit in), enlarged just enough to reach that far.
    const box = (theirs[0].parentElement || theirs[0]).getBoundingClientRect();
    if (box.width < 2 || box.height < 2) return;
    const k = Math.max(1, (player.width + 2 * reach + 24) / box.width, (player.height + 2 * reach + 24) / box.height);
    const w = box.width * k, h = box.height * k;
    // Wide enough to melt the small picture's own pixels, which are stretched to about 27 screen pixels each.
    const blur = Math.max(40, Math.max(w / theirs[0].width, h / theirs[0].height) * 1.6);
    const pad = blur * 2.5; // room for the blur to fade out in
    const key = `${Math.round(w)}x${Math.round(h)} ${Math.round(player.width)}x${Math.round(player.height)} ${blur.toFixed(1)} ${reach}`;
    if (!glow || !glow.isConnected || glow.parentElement !== host) {
      glow?.remove();
      glow = document.createElement('canvas');
      glow.id = 'vireo-glow';
      host.prepend(glow);
      last = '';
    }
    if (key !== last) {
      // The host may itself be scaled: sizes are set in its own pixels.
      const sx = player.width / (host.offsetWidth || player.width), sy = player.height / (host.offsetHeight || player.height);
      const W = w + 2 * pad, H = h + 2 * pad;
      glow.width = Math.ceil(W / SHRINK); glow.height = Math.ceil(H / SHRINK);
      glow.style.cssText = `position:absolute;display:block;pointer-events:none;max-width:none;max-height:none;margin:0;width:${W / sx}px;height:${H / sy}px;` +
        `left:${(player.width - W) / 2 / sx}px;top:${(player.height - H) / 2 / sy}px;will-change:transform`;
      last = key;
    }
    for (const c of theirs) if (!c.dataset.vireoGlow || c.style.visibility !== 'hidden') { c.dataset.vireoGlow = '1'; c.style.visibility = 'hidden'; }
    const colour = (getComputedStyle(host).getPropertyValue('--vireo-glow-colour') || '').trim() || 'brightness(1)';
    // Stronger first, then blurred (see the top).
    const filter = `${colour} blur(${(blur / SHRINK).toFixed(2)}px)`, p = pad / SHRINK, iw = w / SHRINK, ih = h / SHRINK;
    how = filter;
    const pen = glow.getContext('2d');
    paint = () => {
      pen.clearRect(0, 0, glow.width, glow.height);
      pen.filter = filter;
      for (const c of theirs) { // YouTube crossfades from one to the other
        const o = +getComputedStyle(c).opacity;
        if (o > 0.003) { pen.globalAlpha = o; pen.drawImage(c, p, p, iw, ih); }
      }
    };
    paint();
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
    setInterval(() => { if (paint && glow?.isConnected && !document.hidden) paint(); }, 80);
    addEventListener('resize', fit, { passive: true });
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true }); else start();
  window.__vireoGlowFit = () => last && `${last} ${how}`; // for the self-test: the last fit made, and how it is drawn
})();
