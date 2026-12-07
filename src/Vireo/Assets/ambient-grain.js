// YouTube's ambient glow (the colour behind the video) is a small picture stretched large, so its colours change in steps of
// one shade; Vireo makes the glow stronger, which makes each step two shades and shows as lines across the glow. A grain too
// fine to see on its own (a shade or two either way, at the screen's own pixels) breaks the steps up, as designers dither a
// gradient. It sits in the glow's own layer and blends into it, so it is nothing where there is no glow.
(() => {
  if (!/(^|\.)youtube\.com$/.test(location.hostname)) return;
  let tile = null;
  const makeTile = () => {
    const t = document.createElement('canvas');
    t.width = t.height = 128;
    const g = t.getContext('2d');
    const img = g.createImageData(128, 128);
    for (let i = 0; i < img.data.length; i += 4) {
      const v = 128 + Math.round((Math.random() + Math.random() - 1) * 5); // about +-5, mostly near 128
      img.data[i] = img.data[i + 1] = img.data[i + 2] = v;
      img.data[i + 3] = 255;
    }
    g.putImageData(img, 0, 0);
    return t;
  };
  const paint = (grain, host) => {
    // Over the whole glow: YouTube's canvases are drawn larger than the player (scaled up), so the grain covers what they
    // cover together, not just its box.
    const h0 = host.getBoundingClientRect();
    let l = Infinity, t = Infinity, rr = -Infinity, b = -Infinity;
    for (const c of host.querySelectorAll('canvas:not(.vireo-grain)')) {
      const q = c.getBoundingClientRect();
      if (q.width < 2 || q.height < 2) continue;
      l = Math.min(l, q.left); t = Math.min(t, q.top); rr = Math.max(rr, q.right); b = Math.max(b, q.bottom);
    }
    if (!isFinite(l)) { l = h0.left; t = h0.top; rr = h0.right; b = h0.bottom; }
    Object.assign(grain.style, { left: `${l - h0.left}px`, top: `${t - h0.top}px`, width: `${rr - l}px`, height: `${b - t}px` });
    const r = { width: rr - l, height: b - t };
    const dpr = devicePixelRatio || 1;
    const w = Math.max(1, Math.round(r.width * dpr)), h = Math.max(1, Math.round(r.height * dpr));
    if (grain.width === w && grain.height === h) return;
    grain.width = w;
    grain.height = h;
    const g = grain.getContext('2d');
    tile ??= makeTile();
    g.fillStyle = g.createPattern(tile, 'repeat');
    g.fillRect(0, 0, w, h);
  };
  const place = () => {
    const host = document.getElementById('cinematics');
    if (!host) return;
    let grain = host.querySelector(':scope > canvas.vireo-grain');
    if (!grain) {
      grain = document.createElement('canvas');
      grain.className = 'vireo-grain';
      grain.setAttribute('aria-hidden', 'true');
      Object.assign(grain.style, { position: 'absolute', pointerEvents: 'none', mixBlendMode: 'overlay', zIndex: '1' });
      if (getComputedStyle(host).position === 'static') host.style.position = 'relative';
      host.append(grain);
      new ResizeObserver(() => paint(grain, host)).observe(host);
    }
    paint(grain, host);
  };
  // The glow comes and goes with YouTube's own page changes (it is a single-page site): looked for now and then.
  const start = () => { place(); setInterval(place, 2000); };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true }); else start();
})();
