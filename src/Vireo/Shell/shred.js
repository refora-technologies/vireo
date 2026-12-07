// How tabs go when they are shredded, the same five as on the phone (Settings, Tabs: Shred animation). Splash is the
// default: the tabs melt into one drop of liquid that turns teal, swells and bursts into droplets. The others: Ribbons,
// Into the button, Slash and Cross-cut. Each is a timeline in milliseconds drawn on three canvases over All tabs: the scene (cut off at the
// grid's edges), the liquid (blurred and cut back to a hard edge by the #goo filter, so drops join with a neck, as water
// does) and the layer over both.
//
// A line-by-line port of the WPF version (Controls/ShredMotion.cs before 1.3): the same times, sizes, curves, colours,
// and the same random numbers (.NET's seeded generator, below), so each animation plays as it did.

import { el } from './bridge.js';

// ---- .NET's seeded Random (the compatible algorithm .NET keeps for seeded generators) ----

const MBIG = 2147483647, MSEED = 161803398;
class NetRandom {
  constructor(seed) {
    const a = this.a = new Array(56).fill(0);
    const sub = seed === -2147483648 ? MBIG : Math.abs(seed);
    let mj = MSEED - sub;
    a[55] = mj;
    let mk = 1, ii = 0;
    for (let i = 1; i < 55; i++) {
      if ((ii += 21) >= 55) ii -= 55;
      a[ii] = mk;
      mk = mj - mk;
      if (mk < 0) mk += MBIG;
      mj = a[ii];
    }
    for (let k = 1; k < 5; k++)
      for (let i = 1; i < 56; i++) {
        let n = i + 30;
        if (n >= 55) n -= 55;
        a[i] = (a[i] - a[1 + n]) | 0;
        if (a[i] < 0) a[i] += MBIG;
      }
    this.inext = 0;
    this.inextp = 21;
  }
  nextDouble() {
    let i = this.inext, p = this.inextp;
    if (++i >= 56) i = 1;
    if (++p >= 56) p = 1;
    let v = (this.a[i] - this.a[p]) | 0;
    if (v === MBIG) v--;
    if (v < 0) v += MBIG;
    this.a[i] = v;
    this.inext = i;
    this.inextp = p;
    return v * (1 / MBIG);
  }
  next(n) { return Math.floor(this.nextDouble() * n); }
}

// ---- Helpers (ShredPlay's) ----

const clamp = (v, a = 0, b = 1) => Math.max(a, Math.min(b, v));
const lerp = (a, b, p) => a + (b - a) * p;
const easeOut = p => 1 - Math.pow(1 - clamp(p), 3);
const easeIn = p => { p = clamp(p); return p * p * p; };
const easeInOut = p => { p = clamp(p); return p < .5 ? 4 * p * p * p : 1 - Math.pow(-2 * p + 2, 3) / 2; };
/** Signal's springs are critically damped: progress after ms at stiffness w*w. */
const springP = (ms, w) => { if (ms <= 0) return 0; const t = ms / 1000; return 1 - (1 + w * t) * Math.exp(-w * t); };
const rgb = (r, g, b, a = 255) => ({ r, g, b, a });
const mix = (x, y, p) => rgb(Math.trunc(lerp(x.r, y.r, p)), Math.trunc(lerp(x.g, y.g, p)), Math.trunc(lerp(x.b, y.b, p)), Math.trunc(lerp(x.a, y.a, p)));
/** A colour as the canvas wants it, with its alpha times a (as WPF's brush: a byte). */
const B = (c, a = 1) => `rgba(${c.r},${c.g},${c.b},${Math.trunc(clamp(a) * c.a) / 255})`;
const WHITE = rgb(255, 255, 255), BLACK = rgb(0, 0, 0);

function line(ctx, style, width, x0, y0, x1, y1) {
  ctx.strokeStyle = style;
  ctx.lineWidth = width;
  ctx.lineCap = 'round';
  ctx.beginPath();
  ctx.moveTo(x0, y0);
  ctx.lineTo(x1, y1);
  ctx.stroke();
}
function ellipse(ctx, fill, cx, cy, rx, ry, rot = 0) {
  if (rx <= 0 || ry <= 0) return;
  ctx.fillStyle = fill;
  ctx.beginPath();
  ctx.ellipse(cx, cy, rx, ry, rot, 0, Math.PI * 2);
  ctx.fill();
}
function ring(ctx, style, width, cx, cy, r) {
  if (r <= 0) return;
  ctx.strokeStyle = style;
  ctx.lineWidth = width;
  ctx.beginPath();
  ctx.ellipse(cx, cy, r, r, 0, 0, Math.PI * 2);
  ctx.stroke();
}

/** A card drawn whole: moved, scaled about its middle, turned, faded. */
function Card(ctx, k, x, y, scale = 1, sx = 1, sy = 1, rot = 0, alpha = 1) {
  if (alpha <= 0) return;
  ctx.save();
  ctx.translate(x + k.w / 2, y + k.h / 2);
  if (rot) ctx.rotate(rot);
  ctx.scale(scale * sx, scale * sy);
  ctx.translate(-k.w / 2, -k.h / 2);
  if (alpha < 1) ctx.globalAlpha *= alpha;
  ctx.drawImage(k.img, 0, 0, k.w, k.h);
  ctx.restore();
}
/** Turns what follows about a point (and squeezes it along y); ctx.restore() undoes it. */
function Turned(ctx, cx, cy, rot, sy = 1) {
  ctx.save();
  ctx.translate(cx, cy);
  if (rot) ctx.rotate(rot);
  if (sy !== 1) ctx.scale(1, sy);
}
function drawPart(ctx, part, x, y, w, h) { ctx.drawImage(part.src, part.sx, part.sy, part.sw, part.sh, x, y, w, h); }

// ---- The plays ----

class Play {
  constructor(s) { this.S = s; this.cards = s.cards; this.end = 0; this.tail = 0; }
  get liquid() { return false; }
  scene() {}
  goo() {}
  gooAlpha() { return 1; }
  /** A second, tighter liquid (Splash's strands and droplets). */
  get liquid2() { return false; }
  goo2() {}
  over() {}
  chew() { return 0; }
}

/** Windows' animations are off: the cards just fade. */
class Fade extends Play {
  constructor(s) { super(s); this.end = this.tail = 320; }
  scene(ctx, t) { const a = 1 - clamp((t - 60) / 250); for (const k of this.cards) Card(ctx, k, k.x, k.y, 1, 1, 1, 0, a); }
}

/**
 * Cross-cut: cut lines race across each card, a bright point at each blade's tip; then it bursts from the middle out into
 * pieces that tumble (showing their plain backs) and fall out of sight. Cards go 70 ms apart.
 */
class CrossCut extends Play {
  constructor(s) {
    super(s);
    const Cols = 6, Rows = 6;
    this.s = []; this.burst = []; this.chips = [];
    this.cards.forEach((k, i) => {
      const r = new NetRandom(202 + i * 31);
      this.s[i] = 120 + i * 70;
      this.burst[i] = this.s[i] + 190;
      const cw = k.w / Cols, ch = k.h / Rows;
      const list = [];
      for (let j = 0; j < Rows; j++)
        for (let c = 0; c < Cols; c++) {
          const cx = c * cw, cy = j * ch;
          if (k.y + cy >= s.bottom) continue;
          const dx = cx + cw / 2 - k.w / 2, dy = cy + ch / 2 - k.h / 2, len = Math.max(1, Math.sqrt(dx * dx + dy * dy));
          const delay = len / 127 * 55 + r.nextDouble() * 18;
          const vx = dx / len * (.05 + r.nextDouble() * .13) + (r.nextDouble() - .5) * .03;
          const vy = dy / len * .05 - (.08 + r.nextDouble() * .2);
          const wf = (.009 + r.nextDouble() * .02) * (r.nextDouble() < .5 ? -1 : 1);
          const vr = (r.nextDouble() - .5) * .008, g = .0019 + r.nextDouble() * .0006;
          list.push({ cx, cy, img: k.part(cx, cy, cw, ch), delay, vx, vy, wf, vr, g });
        }
      this.chips[i] = list;
    });
    const last = Math.max(...this.burst);
    this.end = last + 240;
    this.tail = last + 1500;
  }

  scene(ctx, t) {
    const S = this.S, Cols = 6, Rows = 6;
    this.cards.forEach((k, i) => {
      const lt = t - this.s[i];
      const cw = k.w / Cols, ch = k.h / Rows;
      if (lt < 0) { Card(ctx, k, k.x, k.y); return; }
      if (t < this.burst[i]) {
        Card(ctx, k, k.x, k.y, 1 - .015 * Math.sin(Math.PI * lt / 190));
        const tips = [];
        const cut = B(S.bg);
        for (let n = 1; n < Cols; n++) {
          const p = easeOut(clamp((lt - n * 9) / 110));
          if (p <= 0) continue;
          const x = k.x + n * cw;
          line(ctx, cut, 1.4, x, k.y, x, k.y + k.h * p);
          if (p < 1) tips.push([x, k.y + k.h * p]);
        }
        for (let j = 1; j < Rows; j++) {
          const p = easeOut(clamp((lt - 60 - j * 9) / 110));
          if (p <= 0) continue;
          const y = k.y + j * ch;
          line(ctx, cut, 1.4, k.x, y, k.x + k.w * p, y);
          if (p < 1) tips.push([k.x + k.w * p, y]);
        }
        for (const [x, y] of tips) {
          ellipse(ctx, B(S.red, .35), x, y, 4, 4);
          ellipse(ctx, '#fff', x, y, 1.6, 1.6);
        }
        return;
      }
      const gap = .35;
      for (const p of this.chips[i]) {
        const a = t - this.burst[i] - p.delay;
        const bx = -cw / 2 + gap, by = -ch / 2 + gap, bw = cw - 2 * gap, bh = ch - 2 * gap;
        if (a <= 0) { drawPart(ctx, p.img, k.x + p.cx + gap, k.y + p.cy + gap, bw, bh); continue; }
        const tau = 420;
        const x = k.x + p.cx + p.vx * tau * (1 - Math.exp(-a / tau));
        const y = k.y + p.cy + p.vy * a + .5 * p.g * a * a;
        if (y > S.bottom + 4) continue;
        const sy = Math.cos(p.wf * a);
        Turned(ctx, x + cw / 2, y + ch / 2, p.vr * a, Math.abs(sy) < .02 ? .02 : sy);
        if (sy > 0) drawPart(ctx, p.img, bx, by, bw, bh);
        else { ctx.fillStyle = B(k.back); ctx.fillRect(bx, by, bw, bh); }
        const shade = (1 - Math.abs(sy)) * .5;
        if (shade > .03) { ctx.fillStyle = B(BLACK, Math.round(shade * 16) / 16); ctx.fillRect(bx, by, bw, bh); }
        ctx.restore();
      }
    });
  }
}

/**
 * Ribbons: a blade runs up each card opening slits; the strips let go a few ms apart and fall as paper ribbons that curl
 * and twist more the further they fall, darker where they turn away, showing their plain back where they turn over.
 */
class Ribbons extends Play {
  constructor(s) {
    super(s);
    const N = 8, Segs = 8;
    this.s = []; this.rel = []; this.strips = [];
    this.cards.forEach((k, i) => {
      const r = new NetRandom(303 + i * 17);
      this.s[i] = 120 + i * 80;
      this.rel[i] = this.s[i] + 170;
      const sw = k.w / N, sh = k.h / Segs;
      const list = [];
      for (let j = 0; j < N; j++) {
        const parts = Array.from({ length: Segs }, (_, q) => k.part(j * sw, q * sh, sw, sh));
        const st = { j, parts, delay: r.nextDouble() * 110, vx: (j - (N - 1) / 2) * .012 + (r.nextDouble() - .5) * .03, vr: (r.nextDouble() - .5) * .0007 };
        st.ph = r.nextDouble() * 6.28; st.ph2 = r.nextDouble() * 6.28; st.f = .018 + r.nextDouble() * .014; st.g = .0016 + r.nextDouble() * .0005;
        st.amp = 3 + r.nextDouble() * 5; st.tw = 1 + r.nextDouble() * .9;
        list.push(st);
        this.tail = Math.max(this.tail, this.rel[i] + st.delay + Math.sqrt(2 * Math.max(0, s.bottom + 4 - k.y) / st.g));
      }
      this.strips[i] = list;
    });
    this.end = Math.max(...this.rel) + 340;
    this.tail = Math.max(this.tail, this.end);
  }

  scene(ctx, t) {
    const S = this.S, N = 8, Segs = 8;
    this.cards.forEach((k, i) => {
      const lt = t - this.s[i];
      const sw = k.w / N, sh = k.h / Segs;
      if (lt < 0) { Card(ctx, k, k.x, k.y); return; }
      if (t < this.rel[i]) {
        const p = easeInOut(lt / 170);
        const ytip = k.y + k.h * (1 - p);
        Card(ctx, k, k.x, k.y);
        const cut = B(S.bg);
        for (let j = 1; j < N; j++) { const x = k.x + j * sw; line(ctx, cut, 1.3, x, k.y + k.h, x, ytip); }
        const blade = ctx.createLinearGradient(k.x - 6, 0, k.x + k.w + 6, 0);
        blade.addColorStop(0, 'rgba(255,255,255,0)');
        blade.addColorStop(.5, `rgba(255,255,255,${242 / 255})`);
        blade.addColorStop(1, 'rgba(255,255,255,0)');
        ctx.lineCap = 'butt';
        ctx.strokeStyle = blade;
        ctx.lineWidth = 1.5;
        ctx.beginPath(); ctx.moveTo(k.x - 6, ytip); ctx.lineTo(k.x + k.w + 6, ytip); ctx.stroke();
        return;
      }
      for (const st of this.strips[i]) {
        const a = t - this.rel[i] - st.delay;
        if (a <= 0) {
          for (let q = 0; q < Segs; q++) drawPart(ctx, st.parts[q], k.x + st.j * sw, k.y + q * sh, sw, sh + .4);
          continue;
        }
        const dy = .5 * st.g * a * a;
        if (k.y + dy > S.bottom + 4) continue;
        const curl = st.amp * clamp(a / 450);
        const twist = st.tw * clamp(a / 550);
        Turned(ctx, k.x + st.j * sw + sw / 2 + st.vx * a, k.y + dy, st.vr * a);
        for (let q = 0; q < Segs; q++) {
          const ly = q * sh + sh / 2;
          const ang = ly * st.f + st.ph + a * .011;
          const ox = curl * Math.sin(ang);
          const slope = curl * st.f * Math.cos(ang);
          const cw = Math.cos(twist * Math.sin(ly * .021 + st.ph2 + a * .008));
          const wv = Math.max(.4, (sw - .6) * Math.abs(cw));
          const bx = ox - wv / 2, by = q * sh, bh = sh + .5;
          if (cw > 0) drawPart(ctx, st.parts[q], bx, by, wv, bh);
          else { ctx.fillStyle = B(k.back); ctx.fillRect(bx, by, wv, bh); }
          const shade = (1 - Math.abs(cw)) * .38 + Math.max(0, -slope) * .06;
          if (shade > .03) { ctx.fillStyle = B(BLACK, Math.round(clamp(shade) * 16) / 16); ctx.fillRect(bx, by, wv, bh); }
        }
        ctx.restore();
      }
    });
  }
}

/**
 * Into the button: the cards fly together to the middle and stack, fanned a little; the stack squeezes once, then curves
 * into the shred button, shrinking and turning as it goes. The button turns red and chews, a ring pulses out and a few
 * shreds drop from it.
 */
class IntoButton extends Play {
  constructor(s) {
    super(s);
    const n = this.cards.length;
    this.cx = s.width / 2;
    this.cy = s.top + (s.bottom - s.top) * .47;
    this.g = []; this.rot = [];
    for (let i = 0; i < n; i++) {
      this.g[i] = 80 + i * 38;
      this.rot[i] = (i - (n - 1) / 2) * .05 + (new NetRandom(i + 9).nextDouble() - .5) * .03;
    }
    this.squeeze = 80 + (n - 1) * 38 + 330;
    this.f0 = this.squeeze + 150;
    this.a = this.f0 + 430;
    const r = new NetRandom(9);
    this.spit = Array.from({ length: 14 }, () => {
      const x = (r.nextDouble() - .5) * 16, vy = .05 + r.nextDouble() * .09, vx = (r.nextDouble() - .5) * .05, dl = r.nextDouble() * 120;
      return { x, vy, vx, dl, col: this.cards[r.next(n)].col };
    });
    this.end = this.a + 280;
    this.tail = this.a + 560;
  }

  pose(i, t) {
    const k = this.cards[i], n = this.cards.length, S = this.S;
    const p = springP(t - this.g[i], 17);
    let x = lerp(k.x + k.w / 2, this.cx, p), y = lerp(k.y + k.h / 2, this.cy, p), sc = lerp(1, .8, p), rot = lerp(0, this.rot[i], p), sy = 1, alpha = 1;
    if (t > this.squeeze && t < this.squeeze + 150) { const q = Math.sin(Math.PI * (t - this.squeeze) / 150); sy = 1 - .07 * q; sc *= 1 + .03 * q; }
    if (t > this.f0) {
      const lag = (n - 1 - i) * 14;
      const u = clamp((t - this.f0 - lag) / (this.a - this.f0 - (n - 1) * 14));
      const w = easeInOut(u);
      // The curve swings out to the side away from the button before it dives in.
      const bx = S.button.x, by = S.button.y, qx = this.cx + (bx < this.cx ? 160 : -160), qy = (this.cy + by) / 2 + 120;
      x = (1 - w) * (1 - w) * this.cx + 2 * (1 - w) * w * qx + w * w * bx;
      y = (1 - w) * (1 - w) * this.cy + 2 * (1 - w) * w * qy + w * w * by;
      sc = lerp(.8, .06, easeIn(u) * .7 + w * .3);
      rot = this.rot[i] * (1 - w) + w * .5;
      alpha = 1 - clamp((u - .82) / .18);
    }
    return { x: x - k.w / 2, y: y - k.h / 2, s: sc, rot, sy, alpha };
  }

  scene(ctx, t) {
    if (t >= this.f0) return;
    this.cards.forEach((k, i) => {
      if (t < this.g[i]) { Card(ctx, k, k.x, k.y); return; }
      const q = this.pose(i, t);
      Card(ctx, k, q.x, q.y, q.s, 1, q.sy, q.rot);
    });
  }

  over(ctx, t) {
    const S = this.S;
    if (t >= this.f0 && t < this.a + 20)
      this.cards.forEach((k, i) => { const q = this.pose(i, t); Card(ctx, k, q.x, q.y, q.s, 1, 1, q.rot, q.alpha); });
    const a = t - this.a;
    if (a <= 0 || a >= 560) return;
    const k = a / 560;
    ring(ctx, B(S.red, .55 * (1 - k)), 2, S.button.x, S.button.y, 24 + 46 * easeOut(k));
    for (const s of this.spit) {
      const st = a - s.dl;
      if (st < 0 || st > 320) continue;
      ctx.fillStyle = B(s.col, 1 - st / 320);
      ctx.fillRect(S.button.x + s.x + s.vx * st, S.button.y + 10 + s.vy * st + .0006 * st * st, 1.6, 5);
    }
  }

  chew(t) { return clamp((t - this.a + 40) / 60) * clamp((this.a + 420 - t) / 160); }
}

/**
 * Slash: one quick glowing cut per card, at a slight angle, alternating direction, 85 ms apart; the two halves slip along
 * the cut, then fall and spin apart.
 */
class Slash extends Play {
  constructor(s) {
    super(s);
    const n = this.cards.length;
    this.s = []; this.split = []; this.dir = []; this.u = []; this.n = []; this.p0 = []; this.p1 = []; this.halves = [];
    this.cards.forEach((k, i) => {
      const r = new NetRandom(404 + i * 7);
      this.s[i] = 130 + i * 85;
      this.split[i] = this.s[i] + 90;
      const th = (i % 2 === 1 ? 1 : -1) * (.28 + r.nextDouble() * .16);
      this.u[i] = { x: Math.cos(th), y: Math.sin(th) };
      this.n[i] = { x: -this.u[i].y, y: this.u[i].x };
      this.dir[i] = i % 2 === 1 ? 1 : -1;
      this.halves[i] = [Slash.half(k, this.n[i], 1, r, this.dir[i]), Slash.half(k, this.n[i], -1, r, this.dir[i])];
      const a = this.halves[i][0].a, b = this.halves[i][0].b;
      const proj = p => p.x * this.u[i].x + p.y * this.u[i].y;
      [this.p0[i], this.p1[i]] = (proj(a) - proj(b)) * this.dir[i] <= 0 ? [a, b] : [b, a];
    });
    void n;
    const last = Math.max(...this.split);
    this.end = last + 300;
    this.tail = last + 1300;
  }

  static half(k, nrm, sg, r, dir) {
    const cx = k.w / 2, cy = k.h / 2;
    const corners = [{ x: 0, y: 0 }, { x: k.w, y: 0 }, { x: k.w, y: k.h }, { x: 0, y: k.h }];
    const side = p => sg * ((p.x - cx) * nrm.x + (p.y - cy) * nrm.y);
    const poly = [], seg = [];
    for (let i = 0; i < 4; i++) {
      const a = corners[i], b = corners[(i + 1) % 4];
      const sa = side(a), sb = side(b);
      if (sa >= 0) poly.push(a);
      if (sa * sb < 0) { const t = sa / (sa - sb); const q = { x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t }; poly.push(q); seg.push(q); }
    }
    return {
      poly, a: seg[0] ?? { x: 0, y: cy }, b: seg[1] ?? { x: k.w, y: cy },
      cen: { x: poly.reduce((s, p) => s + p.x, 0) / poly.length, y: poly.reduce((s, p) => s + p.y, 0) / poly.length }, sg,
      vn: .05 + r.nextDouble() * .05, vr: (.0007 + r.nextDouble() * .0011) * sg * dir, g: .0022 + r.nextDouble() * .0004,
    };
  }

  scene(ctx, t) {
    const S = this.S;
    this.cards.forEach((k, i) => {
      const lt = t - this.s[i];
      if (lt < 0) { Card(ctx, k, k.x, k.y); return; }
      if (t < this.split[i]) {
        Card(ctx, k, k.x, k.y, 1 + .012 * Math.sin(Math.PI * lt / 90));
        const p0 = this.p0[i], p1 = this.p1[i];
        let ux = p1.x - p0.x, uy = p1.y - p0.y;
        const len = Math.hypot(ux, uy) || 1;
        ux /= len; uy /= len;
        const a = { x: p0.x - ux * 16, y: p0.y - uy * 16 }, b = { x: p1.x + ux * 16, y: p1.y + uy * 16 };
        const h = easeOut(lt / 90);
        const tl = Math.max(0, h - .55);
        const head = { x: k.x + lerp(a.x, b.x, h), y: k.y + lerp(a.y, b.y, h) }, tail = { x: k.x + lerp(a.x, b.x, tl), y: k.y + lerp(a.y, b.y, tl) };
        line(ctx, B(S.red, .3), 7, tail.x, tail.y, head.x, head.y);
        const glow = ctx.createLinearGradient(tail.x, tail.y, head.x, head.y);
        glow.addColorStop(0, 'rgba(255,255,255,0)');
        glow.addColorStop(1, '#fff');
        line(ctx, glow, 2.4, tail.x, tail.y, head.x, head.y);
        return;
      }
      const at = t - this.split[i];
      const e0 = easeOut(clamp(at / 110));
      const a2 = Math.max(0, at - 70);
      const shine = 1 - clamp(at / 240);
      for (const h of this.halves[i]) {
        const slip = e0 * 10 * h.sg * this.dir[i];
        const off = e0 * 3 + h.vn * a2;
        const dx = this.u[i].x * slip + this.n[i].x * (h.sg * off), dy = this.u[i].y * slip + this.n[i].y * (h.sg * off) + .5 * h.g * a2 * a2;
        if (k.y + dy > S.bottom + 4) continue;
        ctx.save();
        ctx.translate(k.x + h.cen.x + dx, k.y + h.cen.y + dy);
        ctx.rotate(h.vr * a2);
        ctx.translate(-h.cen.x, -h.cen.y);
        ctx.save();
        ctx.beginPath();
        h.poly.forEach((p, n) => n ? ctx.lineTo(p.x, p.y) : ctx.moveTo(p.x, p.y));
        ctx.closePath();
        ctx.clip();
        ctx.drawImage(k.img, 0, 0, k.w, k.h);
        ctx.restore();
        if (shine > 0) line(ctx, B(WHITE, shine), 1.6, h.a.x, h.a.y, h.b.x, h.b.y);
        ctx.restore();
      }
    });
  }
}

/**
 * Splash: each tab melts as it flies to the middle in its page's colour, drips hanging from its bottom edge and falling;
 * the tabs run together into one drop whose colours swirl, wobbling as each one joins. Vireo's teal spreads through it
 * from the middle like ink (the teal and flat highlight of the phone's pull to refresh). It gathers itself (a small
 * squash), swells on a spring, and its rim ripples, unevenly, as liquid does; where the ripples crest, strands stretch
 * out, thin and pinch off into droplets that fly, slow in the air, fall, wobble round and splash flat into the bottom
 * edge. The core sags as it empties and draws together into a last drop that falls after them.
 * Sizes follow the tabs (u: one unit of the design, about a CSS pixel for small cards); the splash itself is a small
 * simulation (gravity, air drag) stepped in fixed steps, so it plays the same at any frame rate.
 */
const TEAL = rgb(0x3D, 0xDB, 0xB9), SHINE = rgb(0xB4, 0xF6, 0xE5);
function seeded(seed) { let s = seed; return () => (s = (s * 16807) % 2147483647) / 2147483647; }
/** An underdamped spring from 0 to 1 (f: cycles a second, z: damping ratio): it overshoots and settles. */
function springU(ms, f, z) {
  if (ms <= 0) return 0;
  const t = ms / 1000, w = 2 * Math.PI * f, wd = w * Math.sqrt(1 - z * z);
  return 1 - Math.exp(-z * w * t) * (Math.cos(wd * t) + z * w / wd * Math.sin(wd * t));
}
const STEP = 4, DRAG = .0016;
class Splash extends Play {
  get liquid() { return true; }
  get liquid2() { return true; }

  constructor(s) {
    super(s);
    const Melt = 220, n = this.cards.length;
    const size = n > 0 ? this.cards.reduce((a, c) => a + c.w, 0) / n : 248;
    this.ru = clamp(size / 7.5, 18, 34);
    const u = this.u = this.ru / 18;
    this.cx = s.width / 2;
    this.cy = s.top + (s.bottom - s.top) * .42;
    this.g = []; this.arr = []; this.drips = [];
    for (let i = 0; i < n; i++) {
      const q = seeded(700 + i * 11);
      this.g[i] = 60 + Math.min(i, 12) * 45;
      this.arr[i] = this.g[i] + Melt * .7 + 420;
      const gi = this.g[i];
      this.drips[i] = Array.from({ length: 5 }, (_, j) => ({ t0: gi + 40 + j * 55 + q() * 30, hang: 130 + q() * 90, fx: .12 + j / 4 * .76 + (q() - .5) * .1, r: (4.2 + q() * 3.2) * u, g: (.0012 + q() * .0006) * u }));
    }
    this.last = n ? Math.max(...this.arr) : 0;
    // No still moment between the melt and the burst: the teal comes in as the last tabs arrive, and the squash, the
    // swell and the ripples follow straight on.
    this.wash = this.last - 60; this.washed = this.wash + 280;
    this.gather = this.washed - 60; this.swell = this.gather + 100;
    this.burst = this.swell + 300; this.rim = this.burst - 220;
    // The rim's ripples: several uneven waves that drift, so the bumps come up irregular.
    const qr = seeded(31);
    this.modes = [[3, .35], [5, 1], [6, .55], [8, .7], [11, .4], [13, .22]].map(([k, a]) => ({ k, a: a * (.7 + qr() * .6), ph: qr() * 6.283, dr: (qr() - .5) * .006 }));
    this.rimMax = 1;
    this.rimMax = Math.max(...Array.from({ length: 720 }, (_, i) => Math.abs(this.rimAt(i / 720 * 6.283, this.burst))));
    this.start = this.strands();
    this.sim = null;
    this.end = this.burst + 320; // (the window waits for the tail before it closes the tabs)
    // The tail: when the last drop has splashed into the edge.
    const probe = this.fresh();
    while (probe.t < 4000 && (probe.ps.some(p => !p.dead) || !probe.heart.dead)) this.step(probe);
    this.tail = this.burst + probe.t + 300;
  }

  rimAt(th, t) { let w = 0; for (const m of this.modes) w += m.a * Math.cos(m.k * th + m.ph + m.dr * (t - this.burst)); return w / this.rimMax; }

  shape(i, t) {
    const Melt = 220, k = this.cards[i], m = easeInOut(clamp((t - this.g[i]) / Melt)), p = springP(t - this.g[i] - Melt * .7, 11), q = easeOut(p), sag = 12 * this.u * m * (1 - p);
    return { m, p, x: lerp(k.x + k.w / 2, this.cx, p), y: lerp(k.y + k.h / 2 + sag / 2, this.cy, p), w: lerp(k.w * (1 - .04 * m), 2 * this.ru, q), h: lerp(k.h + sag, 2 * this.ru, q), rad: lerp(12 + 16 * m, this.ru, q) };
  }

  arrived(t) { let a = 0; for (const v of this.arr) a += easeOut(clamp((t - v + 90) / 170)); return a; }

  /** The drop before the burst: its size, its squash, and how far its rim is from round at each angle. */
  drop(t) {
    const base = this.ru * .82 * Math.sqrt(Math.min(this.arrived(t), 9));
    const ga = clamp((t - this.gather) / (this.swell - this.gather)), squash = t < this.swell ? Math.sin(Math.PI * ga) : 0;
    const r = base * (1 - .03 * squash) * (1 + .3 * springU(t - this.swell, 3.1, .42));
    const rimA = t > this.rim ? Math.min(.085, .005 * Math.exp((t - this.rim) / 64)) : 0;
    const wob = th => {
      let w = .012 * Math.sin(2 * th + t * .006);
      this.cards.forEach((_, i) => {
        if (t <= this.arr[i] - 40) return;
        const e = t - this.arr[i] + 40, amp = .065 * Math.exp(-e / 230);
        if (amp < .002) return;
        w += amp * Math.cos(e * .021) * Math.sin(2 * th + i * 1.7) + amp * .5 * Math.cos(e * .03) * Math.sin(3 * th - i);
      });
      if (t > this.swell) { const e = t - this.swell; w += .05 * Math.exp(-e / 200) * Math.cos(e * .03) * Math.cos(2 * th - Math.PI / 2); }
      if (rimA) w += rimA * this.rimAt(th, t) + .012 * Math.sin(2 * th + t * .05) * (rimA / .085);
      return w;
    };
    return { r, sx: 1 + .07 * squash, sy: 1 - .09 * squash, wob };
  }

  dropPath(ctx, d) {
    ctx.beginPath();
    for (let i = 0; i < 120; i++) {
      const th = i / 120 * Math.PI * 2, k = d.r * (1 + d.wob(th));
      const x = this.cx + Math.cos(th) * k * d.sx, y = this.cy + Math.sin(th) * k * d.sy + d.r * (1 - d.sy);
      if (i) ctx.lineTo(x, y); else ctx.moveTo(x, y);
    }
    ctx.closePath();
  }

  /**
   * The strands at the burst: only where the rim crests, so they come out uneven in number, angle and strength. Each is
   * a thick base, a thin neck and a heavier bulb; the outer beads move faster, so it stretches until the liquid can no
   * longer hold it and pinches into droplets. Each bead leaves at its own slight angle and speed and the strand bends,
   * so the drops scatter rather than stand in lines. And a spray of small drops between the strands.
   */
  strands() {
    const q = seeded(4242), u = this.u, d = this.drop(this.burst - 1), Rb = d.r * 1.04, ps = [];
    const N = 720, v = Array.from({ length: N }, (_, i) => this.rimAt(i / N * 6.283, this.burst));
    const crests = [];
    for (let i = 0; i < N; i++) if (v[i] > .22 && v[i] >= v[(i + 1) % N] && v[i] > v[(i + N - 1) % N]) crests.push({ th: i / N * 6.283, h: v[i] });
    crests.forEach((c, j) => {
      const th = c.th + (q() - .5) * .1, up = Math.max(0, -Math.sin(th));
      const pow = (.55 + .65 * c.h) * (.8 + q() * .4) * (1 - .42 * up) * u, bend = (q() - .5) * .9;
      const K = 2 + Math.min(3, Math.floor(c.h * 2 + q() * 1.6)), tip = .1 + .08 * c.h * (.8 + q() * .4);
      for (let i = 0; i < K; i++) {
        const f = i / (K - 1), dd = .84 + .44 * f;
        const r = i === 0 ? .19 : i === K - 1 ? tip : lerp(.13, .08, f) * (.75 + q() * .5);
        const a = th + bend * f * f + (q() - .5) * .5 * f, sp = (.035 + .28 * f) * pow * (.7 + q() * .6);
        ps.push({ x: this.cx + Math.cos(th) * Rb * dd, y: this.cy + Math.sin(th) * Rb * dd, vx: Math.cos(a) * sp, vy: Math.sin(a) * sp + (-.015 + .03 * f * q()) * u, r: Rb * r, ph: i + j });
      }
    });
    for (let i = 0; i < 16; i++) {
      const a = q() * 6.283, sp = (.14 + q() * .26) * u;
      ps.push({ x: this.cx + Math.cos(a) * Rb * .96, y: this.cy + Math.sin(a) * Rb * .96, vx: Math.cos(a) * sp, vy: Math.sin(a) * sp - .02 * u, r: Rb * (.035 + q() * .045), ph: i });
    }
    return { ps, Rb };
  }

  fresh() {
    return { t: 0, ps: this.start.ps.map(p => ({ ...p, dead: false })), splats: [], heart: { y: this.cy + 16 * this.u, vy: .03 * this.u, r: this.start.Rb * .3, dead: false } };
  }

  step(sim) {
    const G = .0015 * this.u, bottom = this.S.bottom;
    for (const p of sim.ps) {
      if (p.dead) continue;
      p.vy += G * STEP; p.vx *= 1 - DRAG * STEP; p.vy *= 1 - DRAG * .6 * STEP;
      p.x += p.vx * STEP; p.y += p.vy * STEP;
      if (p.y + p.r * .8 >= bottom) { p.dead = true; sim.splats.push({ x: p.x, t: sim.t, r: p.r, vx: p.vx }); }
    }
    const h = sim.heart;
    if (sim.t > 240 && !h.dead) {
      h.vy += G * .9 * STEP; h.y += h.vy * STEP;
      if (h.y + h.r * .8 >= bottom) { h.dead = true; sim.splats.push({ x: this.cx, t: sim.t, r: h.r, vx: 0 }); }
    }
    sim.t += STEP;
  }

  /** The splash as it is e ms after the burst (stepped on from the last frame). */
  at(e) {
    if (!this.sim || e < this.sim.t - STEP) this.sim = this.fresh();
    while (this.sim.t + STEP <= e) this.step(this.sim);
    return this.sim;
  }

  /** The flat highlight of the phone's pull to refresh: a small crescent and a dot, top left of a drop. */
  shine(ctx, x, y, rx, ry, alpha = 1) {
    if (rx < 3.2 * this.u || alpha <= 0) return;
    const hx = x - rx * .42, hy = y - ry * .2, a = rx * .5, b = ry * .62;
    ctx.fillStyle = B(SHINE, alpha);
    ctx.beginPath();
    ctx.moveTo(hx, hy + b * .35);
    ctx.quadraticCurveTo(hx - a * .25, hy - b * .55, hx + a * .55, hy - b * .72);
    ctx.quadraticCurveTo(hx + a * .05, hy - b * .35, hx, hy + b * .35);
    ctx.fill();
    if (rx > 6 * this.u) { ctx.beginPath(); ctx.arc(hx + a * .95, hy - b * .55, Math.max(1.1, rx * .06), 0, Math.PI * 2); ctx.fill(); }
  }

  scene(ctx, t) { this.cards.forEach((k, i) => { if (t < this.g[i]) Card(ctx, k, k.x, k.y); }); }

  // The melt and the drop, in the soft liquid.
  goo(ctx, t) {
    const S = this.S;
    this.cards.forEach((k, i) => {
      if (t < this.g[i]) return;
      const col = B(k.col);
      for (const d of this.drips[i]) {
        const a = t - d.t0;
        if (a < 0) continue;
        if (a < d.hang) {
          const s = this.shape(i, t), kk = easeOut(a / d.hang);
          const x = s.x - s.w / 2 + s.w * d.fx, y0 = s.y + s.h / 2 - 4 * this.u, y = y0 + (4 + 14 * kk) * this.u, r = d.r * (.45 + .55 * kk);
          line(ctx, col, r * 1.1, x, y0, x, y);
          ellipse(ctx, col, x, y, r, r);
          continue;
        }
        const sh = this.shape(i, d.t0 + d.hang), a2 = a - d.hang;
        const dx = sh.x - sh.w / 2 + sh.w * d.fx, dy = sh.y + sh.h / 2 + 14 * this.u + .5 * d.g * a2 * a2, dr = d.r * (1 - clamp(a2 / 1000));
        if (dy > S.bottom + 14 * this.u || dr < .6) continue;
        ellipse(ctx, col, dx, dy, dr * .9, dr * (1 + clamp(a2 / 300) * .25));
      }
      if (t > this.arr[i] + 200) return;
      const s = this.shape(i, t), inset = 3, bw = Math.max(0, s.w - 2 * inset), bh = Math.max(0, s.h - 2 * inset);
      ctx.fillStyle = col;
      ctx.beginPath();
      ctx.roundRect(s.x - s.w / 2 + inset, s.y - s.h / 2 + inset, bw, bh, Math.min(Math.max(0, s.rad - inset), bw / 2, bh / 2));
      ctx.fill();
    });
    if (t >= this.burst) return;
    const d = this.drop(t);
    if (d.r <= 1) return;
    // The colours of the tabs that joined swirl inside; teal spreads from the middle like ink, with a wavy front.
    const inn = this.cards.map((_, i) => i).filter(i => t > this.arr[i] - 90);
    ctx.fillStyle = B(this.cards[inn.length ? inn[inn.length - 1] : 0].col);
    this.dropPath(ctx, d);
    ctx.fill();
    ctx.save();
    this.dropPath(ctx, d);
    ctx.clip();
    inn.forEach((i, n) => {
      const f = easeOut(clamp((t - this.arr[i] + 90) / 220)), an = i * 1.7 + t * .0034 * (n % 2 ? 1 : -1);
      ellipse(ctx, B(this.cards[i].col), this.cx + Math.cos(an) * d.r * .42, this.cy + Math.sin(an) * d.r * .42, d.r * .52 * f, d.r * .46 * f, an);
      ellipse(ctx, B(this.cards[i].pc), this.cx - Math.cos(an * 1.3) * d.r * .3, this.cy - Math.sin(an * 1.3) * d.r * .3, d.r * .2 * f, d.r * .2 * f);
    });
    const w = clamp((t - this.wash) / (this.washed - this.wash));
    if (w > 0) {
      const front = d.r * 1.25 * easeInOut(w);
      ctx.fillStyle = B(TEAL);
      ctx.beginPath();
      for (let i = 0; i < 72; i++) {
        const th = i / 72 * Math.PI * 2, k = front * (1 + .09 * Math.sin(5 * th + t * .01) + .05 * Math.sin(8 * th - t * .013));
        const x = this.cx + Math.cos(th) * k, y = this.cy + Math.sin(th) * k;
        if (i) ctx.lineTo(x, y); else ctx.moveTo(x, y);
      }
      ctx.fill();
    }
    ctx.restore();
  }

  // The splash, in the tighter liquid: strands and small drops keep their shape and pinch off cleanly.
  goo2(ctx, t) {
    const e = t - this.burst;
    if (e < 0) return;
    const sim = this.at(e), u = this.u, Rb = this.start.Rb, bottom = this.S.bottom, teal = B(TEAL);
    // The core empties into the strands, sagging as it goes, and draws together into the last drop.
    const ck = easeInOut(clamp(e / 230)), coreR = lerp(Rb * .95, Rb * .3, ck), cy = this.cy + 16 * u * easeIn(clamp(e / 240));
    if (e < 240) {
      ctx.fillStyle = teal;
      ctx.beginPath();
      for (let i = 0; i < 96; i++) {
        const th = i / 96 * Math.PI * 2, k = coreR * (1 + .085 * (1 - ck) * this.rimAt(th, t) + .1 * ck * (1 - ck) * Math.sin(th));
        const x = this.cx + Math.cos(th) * k * (1 + .06 * ck), y = cy + Math.sin(th) * k * (1 - .04 * ck);
        if (i) ctx.lineTo(x, y); else ctx.moveTo(x, y);
      }
      ctx.fill();
    }
    const h = sim.heart;
    if (!h.dead) { const p = this.heartShape(e, cy, h); ellipse(ctx, teal, this.cx, p.y, p.rx, p.ry); }
    for (const p of sim.ps) {
      if (p.dead) continue;
      const sp = Math.hypot(p.vx, p.vy) / u, st = 1 + Math.min(.55, sp * 1.6) + .18 * Math.exp(-e / 320) * Math.cos(e * .045 + p.ph);
      ellipse(ctx, teal, p.x, p.y, p.r * st, p.r / Math.sqrt(st), Math.atan2(p.vy, p.vx));
    }
    // Splashes on the bottom edge: the drop flattens and spreads into it.
    for (const s of sim.splats) {
      const a = e - s.t;
      if (a < 0 || a > 260) continue;
      const k = clamp(a / 180), wdt = s.r * (1.1 + 2.4 * easeOut(k)), hh = s.r * 1.1 * (1 - k) + 1.4 * u * (1 - clamp((a - 180) / 80)), lean = s.vx / u;
      ctx.fillStyle = teal;
      ctx.beginPath();
      ctx.moveTo(s.x - wdt + lean * 20 * u, bottom + 2);
      ctx.quadraticCurveTo(s.x - wdt * .6, bottom - hh * 1.2, s.x + lean * 30 * u, bottom - hh * 1.35);
      ctx.quadraticCurveTo(s.x + wdt * .6, bottom - hh * 1.2, s.x + wdt + lean * 20 * u, bottom + 2);
      ctx.fill();
    }
  }

  heartShape(e, cy, h) {
    const hy = e < 240 ? cy : h.y, age = Math.max(0, e - 120), wob = .22 * Math.exp(-age / 260) * Math.cos(age * .03), sp = Math.min(.35, Math.abs(h.vy) / this.u * .9);
    const sy = 1 + wob + sp;
    return { y: hy, rx: h.r / Math.sqrt(sy), ry: h.r * sy };
  }

  over(ctx, t) {
    const S = this.S, u = this.u;
    ctx.save();
    ctx.beginPath();
    ctx.rect(0, S.top, S.width, Math.max(0, S.bottom - S.top));
    ctx.clip();
    // The tabs as they melt, over their liquid.
    this.cards.forEach((k, i) => {
      if (t < this.g[i] || t > this.arr[i]) return;
      const s = this.shape(i, t), a = 1 - clamp((s.p - .15) / .45);
      if (a <= 0) return;
      const bx = s.x - s.w / 2, by = s.y - s.h / 2, bw = Math.max(1, s.w), bh = Math.max(1, s.h);
      ctx.save();
      ctx.globalAlpha *= a;
      ctx.beginPath();
      ctx.roundRect(bx, by, bw, bh, Math.min(s.rad, bw / 2, bh / 2));
      ctx.clip();
      ctx.drawImage(k.img, bx, by, bw, bh);
      ctx.fillStyle = B(k.col, clamp(s.m * .3 + s.p * .9) * .85);
      ctx.fillRect(bx, by, bw, bh);
      ctx.restore();
    });
    if (t < this.burst) {
      const d = this.drop(t);
      if (d.r > 1) this.shine(ctx, this.cx, this.cy + d.r * (1 - d.sy), d.r * d.sx, d.r * d.sy, clamp((t - this.wash - 150) / 200));
      ctx.restore();
      return;
    }
    const e = t - this.burst, sim = this.at(e);
    const h = sim.heart;
    if (!h.dead) { const p = this.heartShape(e, this.cy + 16 * u * easeIn(clamp(e / 240)), h); this.shine(ctx, this.cx, p.y, p.rx, p.ry, clamp((e - 120) / 150)); }
    for (const p of sim.ps) {
      if (p.dead || p.r < 4.2 * u) continue;
      const st = 1 + Math.min(.55, Math.hypot(p.vx, p.vy) / u * 1.6);
      this.shine(ctx, p.x, p.y, p.r / Math.sqrt(st), p.r * Math.min(st, 1.2), clamp((e - 140) / 160));
    }
    // A speck or two jumps off the bigger splashes.
    for (const s of sim.splats) {
      const a = e - s.t;
      if (a < 0 || a > 240 || s.r <= 4 * u) continue;
      for (const side of [-1, 1]) {
        const x = s.x + side * (s.r * .9 + .07 * u * a), y = S.bottom - 3 * u - .2 * u * a + .0011 * u * a * a, r = 1.6 * u * (1 - a / 300);
        if (y < S.bottom) ellipse(ctx, B(TEAL), x, y, r, r);
      }
    }
    ctx.restore();
  }
}

export const kinds = ['splash', 'ribbons', 'button', 'slash', 'crosscut'];
function make(kind, s) {
  switch (kind) {
    case 'ribbons': return new Ribbons(s);
    case 'button': return new IntoButton(s);
    case 'slash': return new Slash(s);
    case 'crosscut': return new CrossCut(s);
    default: return new Splash(s); // 'splash', and 'bubble' from before 1.3
  }
}

// ---- The cards as pictures, and the colours taken from them ----

const hex = h => { const m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})?$/i.exec(h || ''); return m ? rgb(parseInt(m[1], 16), parseInt(m[2], 16), parseInt(m[3], 16), m[4] ? parseInt(m[4], 16) : 255) : rgb(128, 128, 128); };
const cssVar = name => getComputedStyle(document.documentElement).getPropertyValue(name).trim();

/** A card drawn as it looks (its picture, its icon and title, its cross) into a canvas of its own. */
function snapshot(c, w, h, dpr) {
  const cv = document.createElement('canvas');
  cv.width = Math.ceil(w * dpr);
  cv.height = Math.ceil(h * dpr);
  const ctx = cv.getContext('2d');
  ctx.scale(dpr, dpr);
  const shown = c.tab.active;
  const pic = c.pic.getBoundingClientRect();
  const ph = pic.height || 156;
  ctx.fillStyle = cssVar('--Surface2Color');
  ctx.beginPath(); ctx.roundRect(0, 0, w, ph, 12); ctx.fill();
  if (shown) {
    ctx.strokeStyle = cssVar('--TextColor');
    ctx.lineWidth = 2;
    ctx.beginPath(); ctx.roundRect(1, 1, w - 2, ph - 2, 11); ctx.stroke();
  }
  const inset = shown ? 2 : 0;
  if (c.img?.complete && c.img.naturalWidth) {
    // The picture fills the space from the top (cut at the sides or bottom), 10 px corners.
    const bw = w - 2 * inset, bh = ph - 2 * inset;
    const s = Math.max(bw / c.img.naturalWidth, bh / c.img.naturalHeight);
    const dw = c.img.naturalWidth * s, dh = c.img.naturalHeight * s;
    ctx.save();
    ctx.beginPath(); ctx.roundRect(inset, inset, bw, bh, 10); ctx.clip();
    ctx.drawImage(c.img, inset + (bw - dw) / 2, inset, dw, dh);
    ctx.restore();
  } else {
    const none = c.pic.querySelector('.ov-none');
    if (none) {
      ctx.textAlign = 'center';
      ctx.fillStyle = cssVar('--Text3Color');
      ctx.font = `22px ${cssVar('--icons')}`;
      ctx.fillText(none.firstChild.textContent, w / 2, ph / 2 - 2);
      ctx.fillStyle = cssVar('--Text2Color');
      ctx.font = `400 12px ${cssVar('--ui')}`;
      ctx.fillText(none.lastChild.textContent, w / 2, ph / 2 + 18, w - 32);
    }
  }
  // The line under it: the icon 4 px in, the title 8 px on, the cross at the right.
  const mid = ph + 20;
  const mark = c.el.querySelector('.ov-mark');
  if (mark instanceof HTMLImageElement && mark.complete && mark.naturalWidth) ctx.drawImage(mark, 4, mid - 8, 16, 16);
  else { ctx.fillStyle = cssVar('--Text3Color'); ctx.font = `14px ${cssVar('--icons')}`; ctx.textBaseline = 'middle'; ctx.textAlign = 'left'; ctx.fillText('', 5, mid); }
  ctx.textAlign = 'left';
  ctx.textBaseline = 'middle';
  ctx.fillStyle = cssVar('--TextColor');
  ctx.font = `${shown ? 600 : 400} 13px ${cssVar('--ui')}`;
  let title = c.tab.title || '';
  const room = w - 28 - 32;
  if (ctx.measureText(title).width > room) {
    while (title.length > 1 && ctx.measureText(title + '…').width > room) title = title.slice(0, -1);
    title += '…';
  }
  ctx.fillText(title, 28, mid);
  ctx.textAlign = 'center';
  ctx.font = `16px ${cssVar('--icons')}`;
  ctx.fillText('', w - 16, mid);
  return cv;
}

/** The card's colours: its page's (richer), its top edge's, and a plain back for pieces turned over. */
function colours(k) {
  const small = document.createElement('canvas');
  small.width = 4; small.height = 6;
  const sctx = small.getContext('2d', { willReadFrequently: true });
  sctx.imageSmoothingQuality = 'high';
  sctx.drawImage(k.img, 0, 0, 4, 6);
  const px = sctx.getImageData(0, 0, 4, 6).data;
  let r = 0, g = 0, b = 0, n = 0, tr = 0, tg = 0, tb = 0, tn = 0;
  for (let j = 0; j < 6; j++)
    for (let i = 0; i < 4; i++) {
      const o = (j * 4 + i) * 4;
      if (px[o + 3] < 128) continue;
      r += px[o]; g += px[o + 1]; b += px[o + 2]; n++;
      if (j <= 1) { tr += px[o]; tg += px[o + 1]; tb += px[o + 2]; tn++; }
    }
  if (!n) return;
  const avg = rgb(Math.trunc(r / n), Math.trunc(g / n), Math.trunc(b / n));
  const top = tn ? rgb(Math.trunc(tr / tn), Math.trunc(tg / tn), Math.trunc(tb / tn)) : avg;
  k.col = rich(avg, .5, .86);
  k.pc = rich(top, .45, .92);
  const lum = (.2126 * avg.r + .7152 * avg.g + .0722 * avg.b) / 255;
  k.back = mix(avg, lum > .5 ? rgb(0xEC, 0xEC, 0xEA) : rgb(0x2A, 0x2A, 0x2E), .6);
}

function rich(c, minV, maxV) {
  const r = c.r / 255, g = c.g / 255, b = c.b / 255, max = Math.max(r, g, b), min = Math.min(r, g, b);
  let h = 0, s = max === 0 ? 0 : (max - min) / max, v = max;
  if (max !== min) {
    const d = max - min;
    h = max === r ? (g - b) / d + (g < b ? 6 : 0) : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
    h /= 6;
  }
  s = Math.min(1, s * 1.3 + .12);
  v = clamp(v, minV, maxV);
  const k = Math.trunc(h * 6), f = h * 6 - k;
  const p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
  const [rr, gg, bb] = [[v, t, p], [q, v, p], [p, v, t], [p, q, v], [t, p, v], [v, p, q]][((k % 6) + 6) % 6];
  return rgb(Math.trunc(rr * 255), Math.trunc(gg * 255), Math.trunc(bb * 255));
}

function shredCard(c, x, y, w, h, dpr) {
  const img = snapshot(c, w, h, dpr);
  const k = {
    img, x, y, w, h, col: rgb(128, 128, 128), pc: rgb(128, 128, 128), back: rgb(0xD3, 0xD3, 0xD3),
    /** A part of the picture, by its place on the card (whole pixels, as the WPF version cut it). */
    part(px, py, pw, ph) {
      const s = img.width / Math.max(1, w);
      const sx = clamp(Math.trunc(px * s), 0, img.width - 1), sy = clamp(Math.trunc(py * s), 0, img.height - 1);
      const sw = clamp(Math.ceil(pw * s), 1, img.width - sx), sh = clamp(Math.ceil(ph * s), 1, img.height - sy);
      return { src: img, sx, sy, sw, sh };
    },
  };
  try { colours(k); } catch { /* grey it is */ }
  return k;
}

// ---- Playing ----

/**
 * Plays a shred over All tabs: { ids, kind, speed, light, red, bg }. The cards go; resolves with how many frames were drawn
 * and the longest wait between two of them once the last bits have gone.
 */
export async function play(v, d) {
  const root = v.root;
  const rr = root.getBoundingClientRect();
  const sr = v.scroll.getBoundingClientRect();
  const top = sr.top - rr.top, bottom = top + sr.height;
  const dpr = devicePixelRatio || 1;
  await document.fonts.ready;
  const cards = [];
  for (const id of d.ids || []) {
    const c = v.cards.get(id);
    if (!c) continue;
    const r = c.el.getBoundingClientRect();
    const x = r.left - rr.left, y = r.top - rr.top;
    if (r.width < 1 || y + r.height < top || y > bottom) continue;
    c.el.getAnimations().forEach(a => a.finish());
    cards.push(shredCard(c, x, y, r.width, r.height, dpr));
  }
  for (const id of d.ids || []) {
    const c = v.cards.get(id);
    if (!c) continue;
    c.el.style.opacity = '0';
    c.el.removeAttribute('data-tip-text'); // a card's name must not hang in the air while it is shredded
    c.el.removeAttribute('data-tip');
  }
  const sb = v.shred?.getBoundingClientRect();
  const button = sb && sb.width > 0 ? { x: sb.left - rr.left + sb.width / 2, y: sb.top - rr.top + sb.height / 2 } : { x: 48, y: 32 };
  const scene = { cards, width: rr.width, top, bottom, button, light: !!d.light, bg: hex(d.bg), red: hex(d.red) };
  const reducedNow = document.documentElement.classList.contains('reduced');
  let p;
  try { p = reducedNow || !cards.length ? new Fade(scene) : make(d.kind, scene); } catch (err) { console.error(err); p = new Fade(scene); }

  // Three layers: the scene and the liquid cut off at the grid's edges, the layer over both not.
  const layer = cls => {
    const cv = el('canvas', { class: 'ov-canvas ' + cls });
    cv.width = Math.ceil(rr.width * dpr);
    cv.height = Math.ceil(rr.height * dpr);
    return cv;
  };
  const sceneCv = layer('scene'), gooCv = p.liquid ? layer('goo') : null, goo2Cv = p.liquid2 ? layer('goo2') : null, overCv = layer('over');
  const stage = el('div', { class: 'ov-stage' }, sceneCv, gooCv, goo2Cv, overCv);
  root.append(stage);
  const ctxOf = cv => cv?.getContext('2d');
  const sc = ctxOf(sceneCv), gc = ctxOf(gooCv), g2 = ctxOf(goo2Cv), oc = ctxOf(overCv);
  const clipped = (ctx, draw) => {
    ctx.save();
    ctx.beginPath();
    ctx.rect(0, top, rr.width, Math.max(0, bottom - top));
    ctx.clip();
    draw();
    ctx.restore();
  };
  const speed = d.speed || 1;
  let frames = 0, worst = 0, last = 0;
  const chew = (amount, t) => {
    const b = v.shred;
    if (!b) return;
    if (amount <= .01) { b.style.background = ''; b.style.rotate = ''; return; }
    const red = scene.red;
    b.style.background = `rgba(${red.r},${red.g},${red.b},${Math.trunc(Math.min(1, amount) * 230) / 255})`;
    b.style.rotate = `${amount * 7 * Math.sin(t * .06)}deg`;
  };
  await new Promise(done => {
    const start = performance.now();
    const tick = now => {
      const ms = now - start;
      if (frames > 0) worst = Math.max(worst, ms - last);
      last = ms;
      frames++;
      const t = ms * speed;
      for (const ctx of [sc, gc, g2, oc]) {
        if (!ctx) continue;
        ctx.setTransform(1, 0, 0, 1, 0, 0);
        ctx.clearRect(0, 0, ctx.canvas.width, ctx.canvas.height);
        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      }
      clipped(sc, () => p.scene(sc, t));
      if (gc) { clipped(gc, () => p.goo(gc, t)); gooCv.style.opacity = String(p.gooAlpha(t)); }
      if (g2) clipped(g2, () => p.goo2(g2, t));
      p.over(oc, t);
      chew(p.chew(t), t);
      if (t >= p.tail) { stage.remove(); chew(0, 0); done(); return; }
      requestAnimationFrame(tick);
    };
    requestAnimationFrame(tick);
  });
  return { frames, worst };
}
