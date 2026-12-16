// The side tab list (tabs on the left or right): a search over the tabs and "+" at its top; its own thin scroll mark and soft
// fades at the ends; its inner edge dragged to size it (double-click folds it); folded to icons, resting the pointer on it
// opens it over the page for a moment (the page does not move); at its foot how many tabs there are and how many sleep,
// Recently closed and All tabs.

import { send, $ } from './bridge.js';
import { filter as filterTabs } from './tabs.js';
import { pause, report, soon } from './layout.js';

const root = document.documentElement;
const side = $('#side-tabs');
const list = $('#side-list');
const q = $('#side-q');
const isSide = () => root.classList.contains('tabs-side');
const folded = () => root.classList.contains('compact');

// ---- Width ----

/** The width Vireo keeps for the list (all windows share it). */
export function width(px) {
  if (!px || root.classList.contains('side-sizing')) return;
  root.style.setProperty('--side-w', `${Math.max(200, Math.min(380, px))}px`);
}

{
  const grip = side.querySelector('.side-grip');
  grip.addEventListener('pointerdown', e => {
    if (e.button !== 0) return;
    e.preventDefault();
    grip.setPointerCapture(e.pointerId);
    const x0 = e.clientX, w0 = side.getBoundingClientRect().width, right = root.classList.contains('tabs-right');
    let w = w0;
    root.classList.add('side-sizing');
    const move = ev => {
      w = Math.max(200, Math.min(380, w0 + (right ? x0 - ev.clientX : ev.clientX - x0)));
      root.style.setProperty('--side-w', `${w}px`);
      soon();
    };
    const up = () => {
      grip.removeEventListener('pointermove', move);
      root.classList.remove('side-sizing');
      if (Math.round(w) !== Math.round(w0)) send('cmd', { id: 'side-width', w: Math.round(w) });
      soon();
    };
    grip.addEventListener('pointermove', move);
    grip.addEventListener('pointerup', up, { once: true });
    grip.addEventListener('pointercancel', up, { once: true });
  });
  grip.addEventListener('dblclick', () => send('cmd', { id: 'collapse-tabs' }));
}

// ---- Search ----

function search() {
  const words = q.value.trim().toLowerCase();
  filterTabs(words);
  root.classList.toggle('side-searching', !!words);
  mark();
}
q.addEventListener('input', search);
q.addEventListener('keydown', e => {
  if (e.key === 'Escape') { e.preventDefault(); q.value = ''; search(); q.blur(); send('cmd', { id: 'focus-page' }); }
  if (e.key === 'Enter') {
    const hit = filterTabs(q.value.trim().toLowerCase());
    if (hit) { send('tab', { a: 'activate', id: hit }); q.value = ''; search(); }
  }
});

// ---- Folding and opening ----
// The list's place in the layout changes once. What is seen moving is only drawn: the list is uncovered or covered from its
// inner edge (and slid, on the right), and the window slides the page beside it at its old size, in step. When the movement
// is over the page takes its new place, and is laid out, once.

const RAIL = 56, OPEN_MS = 220, CLOSE_MS = 170, EASE = [.23, 1, .32, 1];
const foot = side.querySelector('.side-foot');
const strip = $('#tabs');
const onRight = () => root.classList.contains('tabs-right');
const still = () => root.classList.contains('reduced') || matchMedia('(prefers-reduced-motion: reduce)').matches;
const hiddenPart = () => (parseFloat(getComputedStyle(root).getPropertyValue('--side-w')) || 248) - RAIL;
/** All of it seen: over the page its shadow too (it falls past the inner edge). */
const allSeen = over => over && !onRight() ? -60 : 0;

let railed = false; // folded, or on its way there
let turn = null;    // what moves now: { from, to, anims, timer, done, page }

/** How the list looks with k px of its inner side covered. */
function look(k, over) {
  if (onRight()) return { transform: `translateX(${k}px)`, clipPath: `inset(0px ${k}px 0px ${over ? -60 : 0}px round 0px)` };
  return { clipPath: `inset(0px ${k}px 0px 0px round ${over ? '0px 12px 12px 0px' : '0px'})` };
}

/** How much is covered at this moment (a movement turned round goes on from there). */
function covered() {
  const p = turn.anims[0].effect.getComputedTiming().progress ?? 1;
  return turn.from + (turn.to - turn.from) * p;
}

function run(from, to, { over = false, ms = OPEN_MS, page = false, done }) {
  const all = hiddenPart();
  const nudge = k => ({ transform: `translateX(${(4 * Math.max(0, Math.min(1, k / all))).toFixed(2)}px)` }); // a rail's icons stand 4 px further in
  const timing = { duration: ms, easing: `cubic-bezier(${EASE.join(',')})`, fill: 'both' };
  const anims = [side.animate([look(from, over), look(to, over)], timing), strip.animate([nudge(from), nudge(to)], timing)];
  const mine = turn = { from, to, anims, done, page };
  const end = () => { if (turn === mine) settle(); };
  anims[0].finished.then(end, () => {});
  mine.timer = setTimeout(end, ms + 120); // a window that draws nothing (minimized) ends it too
}

/** Takes the movement off; its end (done) comes when it ran out, not when another takes over. */
function settle(finish = true) {
  if (!turn) return;
  const t = turn;
  turn = null;
  clearTimeout(t.timer);
  if (finish) t.done?.();
  for (const a of t.anims) a.cancel();
  if (finish && t.page) pause(false);
}

function dropPeek() {
  closing = false;
  root.classList.remove('side-peek');
  side.removeAttribute('data-over');
  if (q.value && folded()) { q.value = ''; search(); } // the rail shows every tab again
}

const footIn = () => { if (!still()) foot.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 160, easing: 'ease-out' }); };

/** The page's place once the list has d px less (or more) beside it. */
function pageWith(d) {
  const r = $('#page').getBoundingClientRect();
  return onRight() ? [r.left, r.top, r.width + d, r.height] : [r.left - d, r.top, r.width + d, r.height];
}

/** Folds the list to a rail of icons, or opens it; moves: show the movement (the person asked for it, the list stays where it is). */
export function setFolded(on, moves) {
  if (!moves) { settle(); dropPeek(); railed = on; root.classList.toggle('compact', on); return; }
  if (on === railed) return;
  railed = on;
  clearTimeout(peekTimer);
  if (still() || !side.offsetWidth) { settle(); dropPeek(); root.classList.toggle('compact', on); soon(); return; } // (not on screen: nothing to see move)
  const all = hiddenPart();
  const tell = page => send('fold', { page, dpr: devicePixelRatio, ms: OPEN_MS, ease: EASE });
  if (!on && root.classList.contains('side-peek')) {
    // Open over the page already: it stays as it is while the page moves out from under it, then takes its own room.
    const from = turn ? covered() : allSeen(true);
    settle(false);
    closing = false;
    pause(true);
    tell(pageWith(-all));
    run(from, allSeen(true), { over: true, page: true, done: () => { root.classList.remove('compact'); dropPeek(); } });
    return;
  }
  if (turn && root.classList.contains('side-peek')) settle(); // it was taking its room: that ends first
  const from = turn ? covered() : on ? 0 : all;
  settle(false);
  pause(true);
  root.classList.remove('compact'); // it moves as the open list, both ways
  if (on) {
    tell(pageWith(all));
    run(from, all, { page: true, done: () => { root.classList.add('compact'); footIn(); } });
  } else {
    tell(pageWith(0));
    run(from, 0, { page: true });
  }
}
// The window resized meanwhile: the movement ends at once, where it was going.
addEventListener('resize', () => settle());

// ---- Folded: resting on the rail opens it over the page ----

let peekTimer = 0, leaveTimer = 0, inside = false, closing = false;
const peeking = () => root.classList.contains('side-peek');

function peek(on) {
  if (turn?.page || (on ? peeking() && !closing : !peeking() || closing)) return;
  const all = hiddenPart();
  const from = turn ? covered() : on ? all : allSeen(true);
  settle(false);
  closing = !on;
  if (on) {
    root.classList.add('side-peek');
    side.setAttribute('data-over', ''); // over the page: the window lets it have the pointer
    report();
  }
  const done = () => { if (!on) { dropPeek(); footIn(); } report(); };
  if (still()) { done(); return; }
  run(from, on ? allSeen(true) : all, { over: true, ms: on ? OPEN_MS : CLOSE_MS, done });
}

/** Being used with the keyboard (the search box, a row walked to with Tab). Not a button that was only clicked: that keeps the
 *  focus long after the pointer has gone, and the list stayed open for good. */
const inUse = () => document.hasFocus() && !!side.querySelector(':focus-visible');

function left() {
  inside = false;
  clearTimeout(peekTimer);
  if (!peeking()) return;
  clearTimeout(leaveTimer);
  leaveTimer = setTimeout(() => { if (!inside && !inUse()) peek(false); }, 180);
}
side.addEventListener('pointerenter', () => {
  inside = true;
  clearTimeout(leaveTimer);
  clearTimeout(peekTimer);
  if (!isSide() || !railed) return;
  if (closing) peek(true); // back before it had gone
  else if (!peeking()) peekTimer = setTimeout(() => { if (inside && railed && isSide()) peek(true); }, 220);
});
side.addEventListener('pointerleave', left);
// The pointer seen anywhere else, or gone from the window's interface (onto the page): it has left, whatever was missed.
document.addEventListener('pointermove', e => { if (inside && peeking() && !side.contains(e.target)) left(); }, { passive: true });
root.addEventListener('pointerleave', () => { if (inside) left(); });
side.addEventListener('focusout', () => setTimeout(() => { if (peeking() && !inside && !inUse()) peek(false); }, 0));
addEventListener('blur', () => setTimeout(() => { if (peeking() && !inside) peek(false); }, 0));

/** The list's place changed (folded, opened, moved). */
export function arranged() {
  if (!isSide() || !railed) clearTimeout(peekTimer);
  if (!isSide() && q.value) { q.value = ''; search(); }
  mark();
}

// ---- The scroll mark and the fades ----

const thumb = side.querySelector('.side-thumb');
let hideThumb = 0;
function mark() {
  const h = list.clientHeight, sh = list.scrollHeight;
  const scrolls = sh > h + 2;
  thumb.hidden = !scrolls;
  list.classList.toggle('fade-top', scrolls && list.scrollTop > 4);
  list.classList.toggle('fade-bottom', scrolls && list.scrollTop < sh - h - 4);
  if (!scrolls) return;
  const size = Math.max(28, h * h / sh);
  thumb.style.height = `${size}px`;
  thumb.style.top = `${list.offsetTop + (h - size) * (list.scrollTop / (sh - h))}px`;
}
list.addEventListener('scroll', () => {
  mark();
  side.classList.add('scrolling');
  clearTimeout(hideThumb);
  hideThumb = setTimeout(() => side.classList.remove('scrolling'), 900);
}, { passive: true });
new ResizeObserver(mark).observe(list);
new MutationObserver(() => requestAnimationFrame(mark)).observe(list, { childList: true, subtree: true });

// ---- The foot: how many tabs, how many asleep ----

/** The tabs as they are now (for the count at the foot). */
export function update(tabs) {
  const asleep = tabs.filter(t => t.asleep && !t.active).length;
  const count = $('#side-count');
  const text = `${tabs.length === 1 ? '1 tab' : `${tabs.length} tabs`}${asleep ? ` · ${asleep} asleep` : ''}`;
  if (count.textContent !== text) count.textContent = text;
  if (q.value) search();
  requestAnimationFrame(mark);
}
