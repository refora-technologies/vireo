// How tabs go when they are shredded, the same five as on the phone (Settings, Tabs: Shred animation). Bubble is the
// default: the tabs melt into one drop of liquid that swells into a bubble and pops. The others: Ribbons, Into the button,
// Slash and Cross-cut. Each is a timeline in milliseconds drawn on three canvases over All tabs: the scene (cut off at the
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
 * Bubble: each tab melts as it flies to the middle (corners round off, it takes its page's colour, drops run from its
 * bottom edge pulling necks of liquid behind them); the tabs run together into one drop whose colours swirl, wobbling as
 * each one joins; it thins into a clear bubble with a rainbow film, rises a little, swells once more and pops into a
 * flash ring, curling bits of film and a spray of droplets.
 */
const HUES = [rgb(0xFF, 0x5C, 0x7A), rgb(0xFF, 0xD4, 0x5A), rgb(0x3D, 0xDB, 0xB9), rgb(0x8F, 0xA3, 0xFF)];
class Bubble extends Play {
  get liquid() { return true; }

  constructor(s) {
    super(s);
    const Melt = 220;
    const n = this.cards.length;
    const size = n > 0 ? this.cards.reduce((a, c) => a + c.w, 0) / n : 248;
    this.ru = clamp(size / 7.5, 18, 34);
    this.cx = s.width / 2;
    this.cy = s.top + (s.bottom - s.top) * .45;
    this.g = []; this.arr = []; this.ph = []; this.drips = [];
    for (let i = 0; i < n; i++) {
      const q = new NetRandom(700 + i * 11);
      this.g[i] = 60 + Math.min(i, 12) * 45;
      this.arr[i] = this.g[i] + Melt * .7 + 420;
      this.ph[i] = q.nextDouble() * 6.28;
      const gi = this.g[i];
      this.drips[i] = Array.from({ length: 6 }, (_, j) => {
        const t0 = gi + 30 + j * 50 + q.nextDouble() * 30, hang = 140 + q.nextDouble() * 90, fx = .1 + j / 5 * .8 + (q.nextDouble() - .5) * .1;
        const r = 4 + q.nextDouble() * 3.5, g = .0012 + q.nextDouble() * .0007;
        return { t0, hang, fx, r, g };
      });
    }
    this.last = Math.max(...this.arr);
    this.i0 = this.last + 60;
    this.i1 = this.i0 + 300;
    this.pop = this.i1 + 170;
    this.r0 = this.ru * Math.sqrt(Math.min(n, 9));
    this.r1 = this.r0 * 1.45 + 8;
    this.ballDrips = [[this.last - 130, -.28, 7], [this.last + 10, .2, 6]];
    const r = new NetRandom(707);
    this.drops = Array.from({ length: 44 }, () => {
      const a = r.nextDouble() * 6.28, v = .16 + r.nextDouble() * .34, sz = 1.2 + r.nextDouble() * 2.8, g = .0016 + r.nextDouble() * .0008, life = 450 + r.nextDouble() * 380;
      const col = r.nextDouble() < .45 ? this.cards[r.next(n)].col : null;
      return { a, v, sz, g, life, col };
    });
    this.shards = Array.from({ length: 12 }, (_, j) => {
      const a = j / 12 * 6.28 + r.nextDouble() * .3, len = .22 + r.nextDouble() * .3, v = .1 + r.nextDouble() * .12, spin = (r.nextDouble() - .5) * .006;
      return { a, len, v, spin, hue: j % 4 };
    });
    this.end = this.pop + 320;
    this.tail = this.pop + 900;
  }

  shape(i, t) {
    const Melt = 220, Stiff = 11;
    const k = this.cards[i];
    const m = easeInOut(clamp((t - this.g[i]) / Melt));
    const p = springP(t - this.g[i] - Melt * .7, Stiff);
    const q = easeOut(p);
    const sag = 12 * m * (1 - p);
    return { m, p, x: lerp(k.x + k.w / 2, this.cx, p), y: lerp(k.y + k.h / 2 + sag / 2, this.cy, p), w: lerp(k.w * (1 - .04 * m), 2 * this.ru, q), h: lerp(k.h + sag, 2 * this.ru, q), rad: lerp(12 + 16 * m, this.ru, q) };
  }

  ballR(t) {
    let a = 0;
    for (const arr of this.arr) a += easeOut(clamp((t - arr + 90) / 170));
    let rr = this.ru * Math.sqrt(Math.min(a, 9));
    if (t > this.i0) rr = lerp(rr, this.r1, easeOut(clamp((t - this.i0) / (this.i1 - this.i0))));
    if (t > this.pop - 90) rr *= 1 + .05 * easeIn(clamp((t - this.pop + 90) / 90));
    return rr;
  }

  ballY(t) { return this.cy - 10 * easeInOut(clamp((t - this.i0) / (this.pop - this.i0))); }

  wob(th, t) {
    let w = .012 * Math.sin(2 * th + t * .006);
    for (let i = 0; i < this.cards.length; i++) {
      if (t <= this.arr[i] - 40) continue;
      const amp = .06 * Math.exp(-(t - this.arr[i] + 40) / 240);
      if (amp < .002) continue;
      w += amp * Math.sin(2 * th + this.ph[i] + t * .018) + amp * .5 * Math.sin(3 * th - this.ph[i] + t * .025);
    }
    if (t > this.i0) w += .06 * Math.exp(-(t - this.i0) / 320) * Math.sin(2 * th + t * .02);
    if (t > this.pop - 90) w += .03 * Math.sin(2 * th + 1.2) * clamp((t - this.pop + 90) / 90);
    return w;
  }

  blob(ctx, cx, cy, rr, t) {
    ctx.beginPath();
    for (let i = 0; i < 64; i++) {
      const th = i / 64 * Math.PI * 2;
      const k = rr * (1 + this.wob(th, t));
      const x = cx + Math.cos(th) * k, y = cy + Math.sin(th) * k;
      if (i) ctx.lineTo(x, y); else ctx.moveTo(x, y);
    }
    ctx.closePath();
  }

  gooAlpha(t) { return 1 - clamp((t - this.i0) / (this.i1 - this.i0)); }

  scene(ctx, t) { this.cards.forEach((k, i) => { if (t < this.g[i]) Card(ctx, k, k.x, k.y); }); }

  goo(ctx, t) {
    const S = this.S;
    this.cards.forEach((k, i) => {
      if (t < this.g[i]) return;
      const col = B(k.col);
      for (const d of this.drips[i]) {
        const a = t - d.t0;
        if (a < 0) continue;
        if (a < d.hang) {
          const s = this.shape(i, t);
          const kk = easeOut(a / d.hang);
          const x = s.x - s.w / 2 + s.w * d.fx, y0 = s.y + s.h / 2 - 4, y = y0 + 4 + 14 * kk, r = d.r * (.45 + .55 * kk);
          line(ctx, col, r * 1.1, x, y0, x, y);
          ellipse(ctx, col, x, y, r, r);
          continue;
        }
        const sh = this.shape(i, d.t0 + d.hang);
        const a2 = a - d.hang;
        const dx = sh.x - sh.w / 2 + sh.w * d.fx, dy = sh.y + sh.h / 2 + 14 + .5 * d.g * a2 * a2, dr = d.r * (1 - clamp(a2 / 1000));
        if (dy > S.bottom + 14 || dr < .6) continue;
        ellipse(ctx, col, dx, dy, dr * .9, dr * (1 + clamp(a2 / 300) * .25));
      }
      if (t > this.arr[i] + 200) return;
      const body = this.shape(i, t);
      const rad = Math.max(0, body.rad - 3), bw = Math.max(0, body.w - 6), bh = Math.max(0, body.h - 6);
      ctx.fillStyle = col;
      ctx.beginPath();
      ctx.roundRect(body.x - body.w / 2 + 3, body.y - body.h / 2 + 3, bw, bh, Math.min(rad, bw / 2, bh / 2));
      ctx.fill();
    });
    const rr = this.ballR(t);
    const cy = this.ballY(t);
    if (rr <= 1 || t >= this.pop) return;
    const inn = this.cards.map((_, i) => i).filter(i => t > this.arr[i] - 90);
    this.blob(ctx, this.cx, cy, rr, t);
    ctx.fillStyle = B(this.cards[inn.length ? inn[inn.length - 1] : 0].col);
    ctx.fill();
    ctx.save();
    ctx.clip();
    inn.forEach((i, n) => {
      const f = easeOut(clamp((t - this.arr[i] + 90) / 220));
      const an = this.ph[i] + t * .0032 * (n % 2 === 1 ? 1 : -1);
      ellipse(ctx, B(this.cards[i].col), this.cx + Math.cos(an) * rr * .42, cy + Math.sin(an) * rr * .42, rr * .5 * f, rr * .5 * f);
      ellipse(ctx, B(this.cards[i].pc), this.cx - Math.cos(an) * rr * .3, cy - Math.sin(an) * rr * .3, rr * .22 * f, rr * .22 * f);
    });
    ctx.restore();
    const last = B(this.cards[this.cards.length - 1].col);
    for (const [bt, dx, br] of this.ballDrips) {
      const a = t - bt;
      const x = this.cx + dx * rr;
      if (a < 0 && a > -160) { const kk = 1 + a / 160; ellipse(ctx, last, x, cy + rr * .82 + kk * 7, br * kk, br * kk); }
      else if (a >= 0) {
        const y = cy + rr * .82 + 7 + .5 * .0013 * a * a, r = br * (1 - clamp(a / 1100));
        if (y < S.bottom + 12) ellipse(ctx, last, x, y, r, r);
      }
    }
  }

  over(ctx, t) {
    const S = this.S;
    const rr = this.ballR(t);
    const cy = this.ballY(t);
    const thin = clamp((t - this.i0) / (this.i1 - this.i0));
    const ink = S.light ? rgb(16, 22, 20) : WHITE;
    ctx.save();
    ctx.beginPath();
    ctx.rect(0, S.top, S.width, Math.max(0, S.bottom - S.top));
    ctx.clip();

    // The tabs as they melt, over their liquid.
    this.cards.forEach((k, i) => {
      if (t < this.g[i] || t > this.arr[i]) return;
      const s = this.shape(i, t);
      const a = 1 - clamp((s.p - .15) / .45);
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

    // A glint on the liquid.
    if (rr > 8 && t < this.i1) {
      const ga = (1 - thin) * clamp(rr / this.r0);
      ellipse(ctx, B(WHITE, .75 * ga), this.cx - rr * .36 + Math.sin(t * .004) * 2, cy - rr * .42, rr * .2, rr * .1, -.6);
      ellipse(ctx, B(WHITE, .3 * ga), this.cx + rr * .4, cy + rr * .42, rr * .06, rr * .06);
    }

    // The bubble's film.
    if (t >= this.i0 && t < this.pop) {
      const dark = !S.light;
      const I = a => B(ink, a * thin);
      const box = rr * 2 * (1 + .1); // the blob's bounds, about (it wobbles a little past its radius)
      const fill = ctx.createRadialGradient(this.cx - box / 2 + .38 * box, cy - box / 2 + .35 * box, 0, this.cx, cy, .51 * box);
      fill.addColorStop(0, I(.02));
      fill.addColorStop(.7, I(.05));
      fill.addColorStop(.93, I(dark ? .16 : .1));
      fill.addColorStop(1, I(dark ? .34 : .22));
      this.blob(ctx, this.cx, cy, rr, t);
      ctx.fillStyle = fill;
      ctx.fill();
      const th = t * .002, ux = Math.cos(th) * rr, uy = Math.sin(th) * rr;
      const film = ctx.createLinearGradient(this.cx - ux, cy - uy, this.cx + ux, cy + uy);
      [...HUES, HUES[0]].forEach((h, n) => film.addColorStop(n / 4, `rgba(${h.r},${h.g},${h.b},${Math.trunc(153 * thin) / 255})`));
      ctx.save();
      ctx.globalAlpha *= .14 * thin;
      this.blob(ctx, this.cx, cy, rr * .97, t);
      ctx.fillStyle = film;
      ctx.fill();
      ctx.restore();
      this.blob(ctx, this.cx, cy, rr - 1, t);
      ctx.strokeStyle = film;
      ctx.lineWidth = 2.2;
      ctx.stroke();
      ellipse(ctx, B(WHITE, .85 * thin), this.cx - rr * .4, cy - rr * .44, rr * .18, rr * .08, -.65);
      ellipse(ctx, B(WHITE, .45 * thin), this.cx + rr * .42, cy + rr * .46, rr * .07, rr * .035, -.65);
    }

    // The pop.
    const pa = t - this.pop;
    if (pa >= 0 && pa < 900) {
      const r1 = this.r1 * 1.05;
      const pcy = this.ballY(this.pop);
      if (pa < 240) {
        const k = pa / 240;
        ring(ctx, B(ink, .55 * (1 - k)), 2 * (1 - k) + .3, this.cx, pcy, r1 * (1 + .45 * easeOut(k)));
      }
      for (const s of this.shards) {
        const k = pa / 300;
        if (k >= 1) continue;
        const rad = r1 + s.v * pa;
        const a0 = s.a + s.spin * pa;
        const a1 = a0 + s.len * (1 - k);
        ctx.strokeStyle = B(HUES[s.hue], .8 * (1 - k));
        ctx.lineWidth = Math.max(.5, 2 * (1 - k));
        ctx.lineCap = 'round';
        ctx.beginPath();
        ctx.arc(this.cx, pcy, rad, a0, a1, false);
        ctx.stroke();
      }
      const mist = S.light ? rgb(120, 150, 145) : rgb(220, 240, 236);
      for (const d of this.drops) {
        if (pa > d.life) continue;
        const k = pa / d.life;
        const rad = r1 + d.v * pa;
        const x = this.cx + Math.cos(d.a) * rad, y = pcy + Math.sin(d.a) * rad + .5 * d.g * pa * pa, sz = d.sz * (1 - k * .4);
        ellipse(ctx, d.col ? B(d.col, 1 - k) : B(mist, .85 * (1 - k)), x, y, sz, sz);
        ellipse(ctx, B(WHITE, .7 * (1 - k)), x - sz * .3, y - sz * .3, sz * .3, sz * .3);
      }
    }
    ctx.restore();
  }
}

export const kinds = ['bubble', 'ribbons', 'button', 'slash', 'crosscut'];
function make(kind, s) {
  switch (kind) {
    case 'ribbons': return new Ribbons(s);
    case 'button': return new IntoButton(s);
    case 'slash': return new Slash(s);
    case 'crosscut': return new CrossCut(s);
    default: return new Bubble(s);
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
  const sceneCv = layer('scene'), gooCv = p.liquid ? layer('goo') : null, overCv = layer('over');
  const stage = el('div', { class: 'ov-stage' }, sceneCv, gooCv, overCv);
  root.append(stage);
  const ctxOf = cv => cv?.getContext('2d');
  const sc = ctxOf(sceneCv), gc = ctxOf(gooCv), oc = ctxOf(overCv);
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
      for (const ctx of [sc, gc, oc]) {
        if (!ctx) continue;
        ctx.setTransform(1, 0, 0, 1, 0, 0);
        ctx.clearRect(0, 0, ctx.canvas.width, ctx.canvas.height);
        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      }
      clipped(sc, () => p.scene(sc, t));
      if (gc) { clipped(gc, () => p.goo(gc, t)); gooCv.style.opacity = String(p.gooAlpha(t)); }
      p.over(oc, t);
      chew(p.chew(t), t);
      if (t >= p.tail) { stage.remove(); chew(0, 0); done(); return; }
      requestAnimationFrame(tick);
    };
    requestAnimationFrame(tick);
  });
  return { frames, worst };
}
