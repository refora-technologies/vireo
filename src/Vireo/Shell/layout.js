// Tells the window where the interface's parts are, whenever they move: where the page goes (#page), what lies over the page
// (menus, suggestions, dialogs: [data-over]), the areas that drag the window ([data-hit=caption]), the clickable things in
// those, and the window buttons (Windows needs them for snap layouts). The window routes the mouse by it and places the page.

import { send, $, $$ } from './bridge.js';

const box = e => { const r = e.getBoundingClientRect(); return [r.left, r.top, r.width, r.height]; };
const shown = e => e.offsetParent !== null || getComputedStyle(e).position === 'fixed';
const interactiveIn = '[data-hit=caption] :is(button, [role=tab], input, a, [data-interactive])';

let last = '';
let queued = false;
let paused = false;

/** While the side list folds or opens, the window keeps the page as it is (it slides it along at its old size): nothing is
 *  reported until the movement is over, then once, so the page is laid out once and not at every frame. */
export function pause(on) {
  if (paused === on) return;
  paused = on;
  if (!on) { last = ''; report(); } // always said, even when all is back where it was: the window waits for it
}

/** The layout as it is now, sent if it changed. */
export function report() {
  queued = false;
  if (paused) return;
  const page = $('#page');
  const over = $$('[data-over]').filter(e => shown(e) && e.getClientRects().length).map(box).filter(r => r[2] > 0 && r[3] > 0);
  const modal = $$('[data-modal]').some(shown);
  const caption = $$('[data-hit=caption]').filter(shown).map(box);
  // A tab scrolled past either end of the strip only counts where it can be seen (never over the window buttons).
  const strip = $('#tabs');
  const sr = strip ? strip.getBoundingClientRect() : null;
  const clip = (e, r) => {
    if (!sr || !strip.contains(e)) return r;
    const l = Math.max(r[0], sr.left), t = Math.max(r[1], sr.top), rr = Math.min(r[0] + r[2], sr.right), b = Math.min(r[1] + r[3], sr.bottom);
    return [l, t, Math.max(0, rr - l), Math.max(0, b - t)];
  };
  const interactive = $$(interactiveIn).filter(e => shown(e) && !e.closest('[data-hit=min],[data-hit=max],[data-hit=close]'))
    .map(e => clip(e, box(e))).filter(r => r[2] > 0 && r[3] > 0);
  const btn = id => { const e = $(`[data-hit=${id}]`); return e && shown(e) ? box(e) : [0, 0, 0, 0]; };
  const drawer = $('#drawer');
  const m = { page: page ? box(page) : [0, 0, 0, 0], drawer: drawer && drawer.offsetWidth > 0 ? box(drawer) : [0, 0, 0, 0], bar: $('#bar') ? box($('#bar')) : [0, 0, 0, 0], tabs: $('#tabs') && shown($('#tabs')) ? box($('#tabs')) : [0, 0, 0, 0], over, caption, interactive, min: btn('min'), max: btn('max'), close: btn('close'), modal, radius: page ? parseFloat(getComputedStyle(page).borderTopLeftRadius) || 0 : 0, dpr: devicePixelRatio };
  const json = JSON.stringify(m);
  if (json === last) return;
  last = json;
  send('layout', m);
}

/** Asks for a report at the next frame (many changes in one frame make one report). */
export function soon() {
  if (queued) return;
  queued = true;
  requestAnimationFrame(report);
}

/** While something moves (a menu sliding in, the bar coming down), reports every frame until it settles. */
export function follow(ms = 400) {
  const until = performance.now() + ms;
  const tick = () => { report(); if (performance.now() < until) requestAnimationFrame(tick); };
  requestAnimationFrame(tick);
}

new ResizeObserver(soon).observe(document.documentElement);
for (const id of ['#bar', '#page', '#tabs', '#body']) { const e = $(id); if (e) new ResizeObserver(soon).observe(e); }
new MutationObserver(soon).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ['hidden', 'class', 'data-over', 'style'] });
addEventListener('transitionend', soon, true);
matchMedia(`(resolution: ${devicePixelRatio}dppx)`).addEventListener?.('change', soon);
