// The side tab list (tabs on the left or right): a search over the tabs and "+" at its top; its own thin scroll mark and soft
// fades at the ends; its inner edge dragged to size it (double-click folds it); folded to icons, resting the pointer on it
// opens it over the page for a moment (the page does not move); at its foot how many tabs there are and how many sleep,
// Recently closed and All tabs.

import { send, $ } from './bridge.js';
import { filter as filterTabs } from './tabs.js';
import { soon } from './layout.js';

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

// ---- Folded: resting on the rail opens it over the page ----

let peekTimer = 0, leaveTimer = 0;
function peek(on) {
  root.classList.toggle('side-peek', on);
  if (on) side.setAttribute('data-over', ''); else side.removeAttribute('data-over'); // over the page: the window lets it have the pointer
  soon();
}
side.addEventListener('pointerenter', () => {
  clearTimeout(leaveTimer);
  if (isSide() && folded() && !root.classList.contains('side-peek')) peekTimer = setTimeout(() => peek(true), 400);
});
side.addEventListener('pointerleave', () => {
  clearTimeout(peekTimer);
  if (!root.classList.contains('side-peek')) return;
  leaveTimer = setTimeout(() => { if (!side.contains(document.activeElement) || document.activeElement === document.body) peek(false); }, 300);
});
side.addEventListener('focusout', () => {
  if (!root.classList.contains('side-peek')) return;
  setTimeout(() => { if (!side.contains(document.activeElement) && !side.matches(':hover')) peek(false); }, 0);
});

/** The list's place changed (folded, opened, moved): no peek is left over. */
export function arranged() {
  if (!isSide() || !folded()) { clearTimeout(peekTimer); if (root.classList.contains('side-peek')) peek(false); }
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
