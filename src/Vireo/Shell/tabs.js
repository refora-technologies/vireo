// The tab strip: the window sends the tabs as they are; the strip shows them and says what was done with them. A tab is
// selected as the button goes down (as in other browsers), closes with its x or a middle click, and can be dragged along
// the strip to a new place, or out of it into a window of its own.

import { send, $, el } from './bridge.js';
import { soon, follow } from './layout.js';

const strip = $('#tabs');
const items = new Map(); // id -> element
let newTab;
let tabs = [];

function make(t) {
  const fav = el('span', { class: 'fav' });
  const title = el('span', { class: 'title' });
  const badge = el('button', { class: 'badge-icon', tabindex: '-1', hidden: true });
  const x = el('button', { class: 'x', tabindex: '-1', 'aria-label': 'Close tab', text: '' });
  const e = el('div', { class: 'tab entering', role: 'tab', 'data-id': t.id }, fav, title, badge, x);
  widths.observe(e);
  e.addEventListener('pointerdown', ev => down(ev, e));
  e.addEventListener('auxclick', ev => { if (ev.button === 1) { ev.preventDefault(); send('tab', { a: 'close', id: e.dataset.id }); } });
  e.addEventListener('mousedown', ev => { if (ev.button === 1) ev.preventDefault(); }); // no autoscroll circle
  e.addEventListener('contextmenu', ev => { ev.preventDefault(); send('tab', { a: 'menu', id: e.dataset.id, x: ev.clientX, y: ev.clientY }); });
  // Closes on release over the button (pressed on it first), as other browsers do. Not on "click": a window that is not in
  // front comes forward between the press and the release, and that first click was lost (two clicks to close).
  let xDown = false;
  const closeTab = () => { if (xDown) { xDown = false; send('tab', { a: 'close', id: e.dataset.id }); } };
  x.addEventListener('pointerdown', ev => { ev.stopPropagation(); if (ev.button === 0) xDown = true; });
  x.addEventListener('pointerup', ev => { ev.stopPropagation(); if (ev.button === 0) closeTab(); });
  x.addEventListener('pointerleave', () => { xDown = false; });
  x.addEventListener('click', ev => { ev.stopPropagation(); if (ev.detail === 0) { xDown = true; closeTab(); } }); // the keyboard
  badge.addEventListener('pointerdown', ev => ev.stopPropagation());
  badge.addEventListener('click', ev => { const k = badge.dataset.kind; if (!k || k === 'pinned') return; ev.stopPropagation(); send('tab', { a: k === 'capture' ? 'capture' : 'mute', id: e.dataset.id }); });
  requestAnimationFrame(() => requestAnimationFrame(() => e.classList.remove('entering')));
  return e;
}

function fill(e, t) {
  e.classList.toggle('active', !!t.active);
  e.classList.toggle('pinned', !!t.pinned);
  e.classList.toggle('asleep', !!t.asleep);
  e.setAttribute('aria-selected', t.active ? 'true' : 'false');
  e.title = t.title || '';
  const title = e.querySelector('.title');
  if (title.textContent !== (t.title || '')) title.textContent = t.title || '';
  const fav = e.querySelector('.fav');
  const key = `${t.icon || ''}|${t.loading ? 1 : 0}|${t.crashed ? 1 : 0}`;
  if (fav.dataset.key !== key) {
    fav.dataset.key = key;
    fav.replaceChildren(
      t.crashed ? el('span', { class: 'globe', text: '' })
        : t.icon ? el('img', { src: t.icon, alt: '', onerror() { this.replaceWith(el('span', { class: 'globe', text: '' })); } })
        : el('span', { class: 'globe', text: '' }),
      t.loading ? el('span', { class: 'spin' }) : '');
  }
  const badge = e.querySelector('.badge-icon');
  const b = t.badge || {};
  const kind = b.k || '';
  const was = badge.hidden ? '' : badge.textContent;
  badge.hidden = !b.g;
  badge.dataset.kind = kind;
  badge.className = 'badge-icon' + (kind === 'capture' ? ' capture' : '') + (kind === 'pinned' ? ' still' : '');
  badge.textContent = b.g || '';
  if (b.tip) badge.dataset.tipText = b.tip; else delete badge.dataset.tipText;
  // A mark appearing (or changing) lands like a droplet.
  if (b.g && was !== b.g && !document.documentElement.classList.contains('reduced'))
    badge.animate([{ transform: 'scale(.6)', opacity: 0 }, { transform: 'scale(1.04)', opacity: 1, offset: .7 }, { transform: 'none' }], { duration: 300, easing: 'cubic-bezier(.2,.8,.2,1)' });
  if (b.tip) badge.setAttribute('aria-label', b.tip); else badge.removeAttribute('aria-label');
}

/** The window's tabs, as they are now. */
export function show(list) {
  tabs = list;
  if (!newTab) {
    newTab = el('button', { class: 'icon', id: 'newtab', 'aria-label': 'New tab', 'data-tip': 'newtab', onclick: () => send('cmd', { id: 'newtab' }) });
    strip.append(newTab);
    relayout();
  }
  const seen = new Set();
  let before = newTab.parentElement === strip ? newTab : null; // "+" stands outside the row while it scrolls
  for (let i = list.length - 1; i >= 0; i--) {
    const t = list[i];
    seen.add(t.id);
    let e = items.get(t.id);
    if (!e) { e = make(t); items.set(t.id, e); }
    fill(e, t);
    // (A new tab is not in the row yet: its "next" is nothing, the same as the row's end when "+" stands outside it.)
    if ((e.parentElement !== strip || e.nextSibling !== before) && !e.classList.contains('dragging')) strip.insertBefore(e, before);
    before = e;
  }
  for (const [id, e] of items) if (!seen.has(id)) { items.delete(id); e.remove(); }
  crowd();
  keepInView();
  follow(300);
}

// ---- More tabs than room: the row scrolls ----

const FADE = 28;

/** The ends fade where tabs are hidden past them (not the "+" button, which stays solid at the end). */
function fades() {
  const over = strip.scrollWidth - strip.clientWidth;
  const crowded = !vertical() && over > 0.5;
  strip.style.setProperty('--fade-l', crowded && strip.scrollLeft > 0.5 ? `${FADE}px` : '0px');
  strip.style.setProperty('--fade-r', crowded && strip.scrollLeft < over - 0.5 ? `${FADE}px` : '0px');
  strip.style.setProperty('--end', '0px');
}

/** The shown tab comes fully into view, clear of the fades (as the old strip glided to it). */
function keepInView() {
  if (vertical()) return;
  const active = [...items.values()].find(e => e.classList.contains('active'));
  if (!active) { fades(); return; }
  const end = strip.clientWidth;
  const left = active.offsetLeft - strip.scrollLeft, right = left + active.offsetWidth;
  let by = 0;
  if (left < FADE) by = left - FADE;
  else if (right > end - FADE) by = right - (end - FADE);
  if (Math.abs(by) > 0.5) glideBy(by);
  fades();
}

// ---- Gliding along the row: frame by frame towards where it is going; quick wheel turns add up (each notch moves the
// goal, the glide never starts again from a stop), and it settles in about 200 ms. ----

let glide = null; // { pos, to, last }

function glideBy(px) { glideTo((glide ? glide.to : strip.scrollLeft) + px); }

function glideTo(x) {
  const to = Math.max(0, Math.min(Math.max(0, strip.scrollWidth - strip.clientWidth), x));
  if (document.documentElement.classList.contains('reduced')) { glide = null; strip.scrollLeft = to; return; }
  if (glide) { glide.to = to; return; }
  glide = { pos: strip.scrollLeft, to, last: performance.now() };
  requestAnimationFrame(glideStep);
}

function glideStep(now) {
  if (!glide) return;
  const dt = Math.min(64, Math.max(0, now - glide.last));
  glide.last = now;
  const left = glide.to - glide.pos;
  if (Math.abs(left) < 0.5) { strip.scrollLeft = glide.to; glide = null; return; }
  glide.pos += left * (1 - Math.exp(-dt / 65));
  strip.scrollLeft = glide.pos;
  requestAnimationFrame(glideStep);
}

// The wheel over the strip moves the row along (up and down as well as sideways): one notch, about one tab.
strip.addEventListener('wheel', ev => {
  if (vertical() || strip.scrollWidth <= strip.clientWidth) return;
  ev.preventDefault();
  const d = Math.abs(ev.deltaX) > Math.abs(ev.deltaY) ? ev.deltaX : ev.deltaY;
  glideBy(d * (ev.deltaMode === 1 ? 40 : 1) * 1.2);
}, { passive: false });
// Scrolled: the fades follow, and the window learns where the tabs now are (it routes clicks by them).
strip.addEventListener('scroll', () => { fades(); soon(); }, { passive: true });

const vertical = () => document.documentElement.classList.contains('tabs-side');

/** The strip moved (top, bottom, beside the page): the tabs take that place's shape. */
export function relayout() {
  if (newTab) {
    const side = vertical();
    newTab.className = side ? 'newtab-row' : 'icon';
    newTab.replaceChildren(el('span', { class: 'glyph', text: '' }), side ? el('span', { class: 'label', text: 'New tab' }) : '');
  }
  crowd();
}

/** Many tabs: each gets narrower; very narrow ones show only their icon (and the shown one its close button). */
function crowd() {
  if (vertical()) {
    strip.classList.remove('crowded', 'plus-out');
    if (newTab && newTab.parentElement !== strip) strip.append(newTab);
    for (const e of items.values()) { e.style.minWidth = ''; e.classList.remove('mid', 'tiny'); }
    return;
  }
  const room = strip.clientWidth - (newTab?.offsetWidth ?? 36) - 12;
  const free = tabs.filter(t => !t.pinned).length;
  const pinned = tabs.length - free;
  const each = free ? (room - pinned * 44) / free : 240;
  strip.classList.toggle('crowded', each < 120);
  // Crowded, the row scrolls: "+" stands just past it, outside it, so no tab ever passes under it (it has no background of
  // its own to hide them: the strip can be see-through). Room enough again: back at the end of the tabs.
  const out = each < 120;
  if (newTab) {
    // (Also when the strip itself moved, to its place on top again or below the page: "+" goes with it, never left behind.)
    if (out && strip.nextElementSibling !== newTab) strip.after(newTab);
    else if (!out && newTab.parentElement !== strip) strip.append(newTab);
  }
  strip.classList.toggle('plus-out', out);
  // Never narrower than 120 px: past that the row scrolls (as the old strip did), it does not squeeze tabs to their icons.
  for (const e of items.values()) e.style.minWidth = '';
  fades();
}
new ResizeObserver(() => { crowd(); keepInView(); }).observe(strip);

// What a tab shows follows its own width, as before: 150 px and wider, its close button always; narrower, only on the shown
// tab and the one under the pointer; under 42 px, only its icon.
const widths = new ResizeObserver(list => {
  if (vertical()) return;
  for (const r of list) {
    const w = r.borderBoxSize?.[0]?.inlineSize ?? r.target.offsetWidth;
    r.target.classList.toggle('mid', w < 150);
    r.target.classList.toggle('tiny', w < 42);
  }
  // A tab growing in (a new one, at the end of a full row) or out: the shown one is kept in view as the row's length changes.
  if (!drag) keepInView();
});

// ---- Dragging a tab along the strip, or out of it ----

let drag = null;

function down(ev, e) {
  if (ev.button !== 0) return;
  send('tab', { a: 'activate', id: e.dataset.id });
  e.setPointerCapture(ev.pointerId);
  drag = { e, id: e.dataset.id, x0: ev.clientX, y0: ev.clientY, moved: false, pointer: ev.pointerId };
  e.addEventListener('pointermove', move);
  e.addEventListener('pointerup', up);
  e.addEventListener('pointercancel', up);
}

function move(ev) {
  if (!drag) return;
  const v = vertical();
  const dx = ev.clientX - drag.x0, dy = ev.clientY - drag.y0;
  if (!drag.moved && Math.abs(dx) < 5 && Math.abs(dy) < 5) return;
  // Pulled well away from the strip: the tab leaves for a window of its own (the window takes it from here).
  if (Math.abs(v ? dx : dy) > 40 && tabs.length > 1) {
    const d = drag;
    end();
    send('tab', { a: 'detach', id: d.id, sx: ev.screenX, sy: ev.screenY, ox: d.x0 - d.e.getBoundingClientRect().left });
    return;
  }
  drag.moved = true;
  const e = drag.e;
  e.classList.add('dragging');
  e.style.transform = v ? `translateY(${dy}px)` : `translateX(${dx}px)`;
  // Its place among the others follows the pointer.
  const box = e.getBoundingClientRect();
  const mid = v ? box.top + box.height / 2 : box.left + box.width / 2;
  const others = [...strip.querySelectorAll('.tab')].filter(t => t !== e);
  let index = others.findIndex(t => { const r = t.getBoundingClientRect(); return v ? mid < r.top + r.height / 2 : mid < r.left + r.width / 2; });
  if (index < 0) index = others.length;
  drag.index = index;
}

function up() {
  if (!drag) return;
  const d = drag;
  end();
  if (d.moved && d.index != null) send('tab', { a: 'move', id: d.id, index: d.index });
}

function end() {
  const e = drag?.e;
  if (e) {
    e.classList.remove('dragging');
    e.style.transform = '';
    e.removeEventListener('pointermove', move);
    e.removeEventListener('pointerup', up);
    e.removeEventListener('pointercancel', up);
    try { e.releasePointerCapture(drag.pointer); } catch { }
  }
  drag = null;
  soon();
}
