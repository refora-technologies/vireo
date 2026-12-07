// All tabs (Ctrl+Shift+A, the menu): the pages in a grid over the page, the phone's header on top (the count in a rounded
// square with "Tabs", the mask for a private window, the shredder on the left, the close button on the right). Sleeping
// tabs are dimmed; a click opens a tab (its picture grows into the page), its cross closes it. Opening, the page's picture
// shrinks from the whole page into its card while the cards rise in around it. Shred runs here too (shred.js).
//
// The old WPF grid's measures (MainWindow.Overview.cs before 1.3): a 64 px head; cards 248 wide, 16 apart, as many to a
// row as fit (48 px kept at the sides), the rows centred, 8 above and 32 under; a card is a 156 px picture (12 px corners,
// Surface2, Surface3 under the pointer, a 2 px Text ring on the tab being shown) over a 40 px line (the site's icon, the
// title, a 32 px close button).

import { send, on, $, el } from './bridge.js';
import { soon } from './layout.js';
import { play as shredPlay } from './shred.js';

const W = 248, GAP = 16, PIC = 156;
const QUINT_OUT = 'cubic-bezier(.23,1,.32,1)';
const CUBIC_OUT = 'cubic-bezier(.215,.61,.355,1)';
const reduced = () => document.documentElement.classList.contains('reduced');
const SHRED_GLYPH = 'M240-520v-360h330l150 150v210h-80v-170H540v-110H320v280h-80Z M120-480h720v80H120v-80Z M260-360h60v240h-60v-240Zm150 0h60v300h-60v-300Zm150 0h60v220h-60v-220Zm150 0h60v280h-60v-280Z';

let view = null; // { root, scroll, grid, count, cards: Map(id -> {el, pic, img, tab}), shred, d }

const act = (a, more = {}) => send('overview', { a, ...more });

/** How many cards fit across: 48 px kept at the sides. */
function fit() {
  if (!view) return;
  const columns = Math.max(1, Math.floor((view.scroll.clientWidth - 48 + GAP) / (W + GAP)));
  view.grid.style.width = `${columns * (W + GAP)}px`;
}

function card(t, n, fade) {
  const img = t.picture ? el('img', { class: 'ov-img', src: t.picture, alt: '' }) : null;
  const pic = el('div', { class: 'ov-pic' + (t.active ? ' shown' : '') },
    img ?? el('div', { class: 'ov-none' }, el('span', { class: 'glyph', text: t.start ? '' : '' }), el('span', { class: 'ov-host', text: t.start ? 'New tab' : t.host || '' })));
  const mark = t.icon ? el('img', { class: 'ov-mark', src: t.icon, alt: '' }) : el('span', { class: 'glyph ov-mark globe', text: '' });
  const x = el('button', { class: 'icon ov-x', text: '', 'aria-label': 'Close tab', 'data-tip': 'ov', 'data-tip-text': 'Close tab' });
  const title = el('span', { class: 'ov-title' + (t.active ? ' shown' : ''), text: t.title || '' });
  const e = el('div', { class: 'ov-card', role: 'button', tabindex: '-1', 'data-id': t.id, 'aria-label': t.title || '', 'data-tip': 'ov', 'data-tip-text': t.title || '' },
    pic, el('div', { class: 'ov-line' }, mark, title, x));
  e.addEventListener('click', ev => { if (ev.target.closest('.ov-x') || !view || view.busy) return; act('open', { id: t.id }); });
  x.addEventListener('click', ev => {
    ev.stopPropagation();
    if (!view || view.busy) return;
    act('close', { id: t.id });
  });
  const rest = t.asleep && !t.active ? 0.55 : 1;
  e.style.opacity = String(rest);
  if (fade && !reduced()) {
    // They rise in, a few at a time.
    const delay = 80 + Math.min(n, 16) * 18;
    e.animate([{ opacity: 0 }, { opacity: rest }], { duration: 260, delay, fill: 'backwards' });
    e.animate([{ translate: '0 12px' }, { translate: '0 0' }], { duration: 320, delay, easing: CUBIC_OUT, fill: 'backwards' });
  }
  return { el: e, pic, img, tab: t, rest };
}

function head(d) {
  const count = el('span', { class: 'ov-count', text: d.count > 99 ? ':)' : String(d.count) });
  const pills = el('div', { class: 'ov-pills' },
    el('div', { class: 'ov-pill' }, count, el('span', { class: 'ov-pill-text', text: d.private ? 'Private' : 'Tabs' })),
    d.private ? null : el('button', { class: 'icon ov-mask', text: '', 'aria-label': 'New private window', 'data-tip': 'ov', 'data-tip-text': d.privateTip || 'New private window',
      onclick: () => act('private') }));
  let shred = null;
  if (!d.private) {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('viewBox', '0 -960 960 960');
    svg.setAttribute('aria-hidden', 'true');
    const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    path.setAttribute('d', SHRED_GLYPH);
    svg.append(path);
    shred = el('button', { class: 'icon ov-shred', 'aria-label': 'Shred', 'data-tip': 'ov', 'data-tip-text': 'Shred: close tabs and delete their sites\' data', onclick: () => { if (!view?.busy) act('shred'); } }, svg);
  }
  const close = el('button', { class: 'icon ov-close', text: '', 'aria-label': 'Back to the page', 'data-tip': 'ov', 'data-tip-text': 'Back to the page (Esc)', onclick: () => act('back') });
  return { head: el('div', { class: 'ov-head' }, shred, pills, close), count, shred };
}

/** Housekeeping, only when there is some: a calm pill per suggestion, each with its button. Never done by itself. */
function tidy(items) {
  if (!items?.length) return null;
  return el('div', { class: 'ov-tidy' }, ...items.map(x => el('div', { class: 'ov-tidy-pill', 'data-tip': 'ov', 'data-tip-text': x.tip || '' },
    el('span', { class: 'ov-tidy-text', text: x.text }),
    el('button', { class: 'pbtn secondary ov-tidy-btn', text: x.action, 'aria-label': x.action, onclick: ev => { ev.currentTarget.disabled = true; act('tidy', { id: x.id }); } }))));
}

function build(d, fade) {
  const h = head(d);
  const grid = el('div', { class: 'ov-grid' });
  const scroll = el('div', { class: 'ov-scroll' }, tidy(d.tidy), grid);
  const root = el('div', { class: 'ov-root', 'data-over': '', tabindex: '-1', role: 'dialog', 'aria-label': 'All tabs' }, h.head, scroll);
  const cards = new Map();
  (d.tabs || []).forEach((t, n) => { const c = card(t, n, fade); cards.set(t.id, c); grid.append(c.el); });
  const add = el('button', { class: 'ov-add', 'aria-label': 'New tab', onclick: () => act('new') }, el('span', { class: 'glyph', text: '' }), el('span', { text: 'New tab' }));
  grid.append(add);
  root.addEventListener('keydown', ev => { if (ev.key === 'Escape') { ev.preventDefault(); act('back'); } });
  return { root, scroll, grid, add, count: h.count, shred: h.shred, cards, d };
}

/** The picture flying between the page and a card: 12 px corners, the page's picture filling it from the top. */
function flyer(src, r) {
  const f = el('div', { class: 'ov-fly' });
  f.style.backgroundImage = `url("${src}")`;
  place(f, r);
  return f;
}
const place = (e, r) => Object.assign(e.style, { left: `${r.x}px`, top: `${r.y}px`, width: `${r.w}px`, height: `${r.h}px` });
const rectIn = (e, root) => { const a = e.getBoundingClientRect(), b = root.getBoundingClientRect(); return { x: a.left - b.left, y: a.top - b.top, w: a.width, h: a.height }; };
const fly = (f, from, to, ms) => f.animate([
  { left: `${from.x}px`, top: `${from.y}px`, width: `${from.w}px`, height: `${from.h}px` },
  { left: `${to.x}px`, top: `${to.y}px`, width: `${to.w}px`, height: `${to.h}px` }], { duration: ms, easing: QUINT_OUT, fill: 'forwards' }).finished;

/**
 * Opens All tabs: { tabs: [{ id, title, icon, picture, active, asleep, start, host }], count, private, tidy, shot, update }.
 * The page's picture (shot) shrinks from the whole page into its card; an update (after tidying) draws the grid again.
 */
on('overview', async d => {
  const page = $('#page');
  const update = d.update && view;
  const top = update ? view.scroll.scrollTop : 0;
  view?.root.remove();
  view = build(d, true);
  page.append(view.root);
  fit();
  if (update) { view.scroll.scrollTop = top; soon(); return; }
  view.root.focus({ preventScroll: true });
  soon();
  await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
  act('drawn');
  const active = [...view.cards.values()].find(c => c.tab.active);
  if (active) active.pic.scrollIntoView({ block: 'nearest' }); // as WPF's BringIntoView of the picture
  const how = !active ? 'no card' : !d.shot ? 'no picture' : reduced() ? 'animations off in Windows' : 'flew';
  if (how === 'flew') {
    const r = view.root.getBoundingClientRect();
    const to = rectIn(active.pic, view.root);
    active.pic.style.opacity = '0';
    const f = flyer(d.shot, { x: 0, y: 0, w: r.width, h: r.height });
    view.root.append(f);
    await fly(f, { x: 0, y: 0, w: r.width, h: r.height }, to, 380);
    active.pic.style.opacity = '';
    f.remove();
  }
  act('shown', { flight: how });
});

/** A card's picture grows from the card to the whole page; the rest steps back; then All tabs is gone. */
on('overview-zoom', async d => {
  if (!view) { act('gone'); return; }
  const v = view;
  v.busy = true;
  const c = d.id != null ? v.cards.get(d.id) : null;
  // The page shown when All tabs opened has its full-size picture from then; the others their card's.
  const src = c?.tab.active && v.d.shot ? v.d.shot : c?.tab.picture;
  if (c && src && !reduced()) {
    const r = v.root.getBoundingClientRect();
    const from = rectIn(c.pic, v.root);
    const f = flyer(src, from);
    v.root.append(f);
    c.pic.style.opacity = '0';
    for (const e of [...v.root.children].filter(x => x !== f)) e.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 200, fill: 'forwards' });
    await fly(f, from, { x: 0, y: 0, w: r.width, h: r.height }, 340);
  }
  close(v);
});

/** All tabs goes at once (a new tab, a private window, a test). */
on('overview-close', () => { if (view) close(view); });

function close(v) {
  v.root.remove();
  if (view === v) view = null;
  soon();
  act('gone');
}

/** A card closed with its cross: it fades (160 ms) and leaves; the count follows. */
on('overview-remove', d => {
  if (!view) return;
  const c = view.cards.get(d.id);
  if (d.count != null) view.count.textContent = d.count > 99 ? ':)' : String(d.count);
  if (!c) return;
  view.cards.delete(d.id);
  const done = () => { c.el.remove(); soon(); };
  if (reduced()) { done(); return; }
  c.el.animate([{ opacity: getComputedStyle(c.el).opacity }, { opacity: 0 }], { duration: 160, fill: 'forwards' }).finished.then(done, done);
});

// ---- Shred ----

/** Shreds cards: { ids, kind, speed, light, red, bg }. The cards go with the animation; Vireo is told when it is over. */
on('shred', async d => {
  if (!view) { act('shred-done', { frames: 0, worst: 0 }); return; }
  view.busy = true;
  try {
    const result = await shredPlay(view, d);
    act('shred-done', result);
  } catch (err) {
    console.error('shred', err);
    act('shred-done', { frames: 0, worst: 0 });
  }
});

/** After a shred: the shredded cards leave, the others glide into their new places, a new tab's card rises in. */
on('overview-closeup', d => {
  if (!view) return;
  const v = view;
  const before = new Map([...v.cards].filter(([id]) => !d.removed.includes(id)).map(([id, c]) => [id, c.el.getBoundingClientRect()]));
  for (const id of d.removed || []) { v.cards.get(id)?.el.remove(); v.cards.delete(id); }
  if (d.fresh && !v.cards.has(d.fresh.id)) {
    const c = card(d.fresh, 0, false);
    v.cards.set(d.fresh.id, c);
    v.grid.insertBefore(c.el, v.add);
    if (!reduced()) {
      c.el.animate([{ opacity: 0 }, { opacity: c.rest }], { duration: 260 });
      c.el.animate([{ scale: '.92' }, { scale: '1' }], { duration: 360, easing: CUBIC_OUT });
    }
  }
  for (const [id, was] of before) {
    const c = v.cards.get(id);
    if (!c) continue;
    const now = c.el.getBoundingClientRect();
    const dx = was.left - now.left, dy = was.top - now.top;
    if (Math.abs(dx) < .5 && Math.abs(dy) < .5 || reduced()) continue;
    c.el.animate([{ translate: `${dx}px ${dy}px` }, { translate: '0 0' }], { duration: 420, easing: QUINT_OUT });
  }
  if (d.count != null) v.count.textContent = d.count > 99 ? ':)' : String(d.count);
  // Suggestions about tabs that are gone go with them.
  if (d.tidy !== undefined) { v.scroll.querySelector('.ov-tidy')?.remove(); const t = tidy(d.tidy); if (t) v.scroll.prepend(t); }
  v.busy = false;
  soon();
});

/** A card's picture came (a fresh tab's page, once drawn): it fades in over the empty mark. */
on('overview-picture', d => {
  const c = view?.cards.get(d.id);
  if (!c || !d.picture) return;
  const img = el('img', { class: 'ov-img', src: d.picture, alt: '' });
  c.pic.replaceChildren(img);
  c.img = img;
  if (!reduced()) img.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 200, easing: CUBIC_OUT });
});

new ResizeObserver(() => fit()).observe(document.documentElement);

export const isOpen = () => !!view;
