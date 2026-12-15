// Menus: the main menu, a tab's menu, the back and forward lists, and any other list of choices the window asks for. The
// window sends what is in it (MainWindow.ShellMenus.cs); the menu sends back what was picked (or that it closed).
// Keyboard: arrows, Enter, Esc, and right or left for a submenu.
//
// The look is the old menu's, measure for measure: a 300 px card (12 px corners, Surface1, a Line2 edge, a soft shadow),
// 5 px inside; rows of 13 px text with 7 px above and below and 10 at the sides, an 18 px glyph in a 20 px column 12 px
// from the text, the key on the right in 12 px mono; 1 px rules 5 px from their neighbours. It opens from its top right
// corner (from 96%, a hair past full size, settled) and the rows flow in under it.

import { send, on, $, el } from './bridge.js';
import { soon, follow } from './layout.js';

let open = null; // { id, card, subs }

// The Apps mark (the toolbar's and the tray's): four tiles, one in the accent.
const MARK_APPS = '<svg class="mark apps-mark" viewBox="0 0 18 18" aria-hidden="true"><rect x="1" y="1" width="7" height="7" rx="2"/><rect class="hot" x="10" y="1" width="7" height="7" rx="2"/><rect x="1" y="10" width="7" height="7" rx="2"/><rect x="10" y="10" width="7" height="7" rx="2"/></svg>';

const reduced = () => document.documentElement.classList.contains('reduced');
const tipped = (e, text) => { if (text) { e.dataset.tipText = text; e.dataset.tip = 'menu-row'; } return e; };

function pick(m, id, keep) {
  send('menu', { menu: m.id, item: id, keep: !!keep });
  if (!keep) close(true);
}

function glyph(it) {
  if (it.img === 'mark:apps') { const s = el('span', { class: 'ic' }); s.innerHTML = MARK_APPS; return s; }
  if (it.img) return el('img', { class: 'ic img', src: it.img, alt: '' });
  // A profile: its initial on a dot of its colour.
  if (it.kind === 'profile' || it.kind === 'profile-head') return el('span', { class: 'ic avatar', text: it.icon || '', style: `background:${it.value || 'var(--Surface3Color)'}` });
  return el('span', { class: 'ic', text: it.checked ? '' : it.icon || '' });
}

function item(m, it, depth) {
  if (it.sep) return el('div', { class: 'rule', role: 'separator' });
  switch (it.kind) {
    case 'icons': {
      // The page's own moves, as a row of icons (40 px tall, sharing the width).
      return el('div', { class: 'icons', role: 'group', 'aria-label': 'Page' }, ...(it.sub || []).map(b => tipped(el('button', {
        class: 'ibtn' + (b.accent ? ' accent' : ''), text: b.icon || '', disabled: b.disabled || null, 'aria-label': b.hint || b.id,
        onclick: ev => { ev.stopPropagation(); pick(m, b.id); },
      }), b.hint)));
    }
    case 'zoom': {
      const [out, reset, zin, full] = it.sub || [];
      const btn = (b, extra) => tipped(el('button', { class: 'zbtn' + (extra || ''), text: b?.icon || '', 'aria-label': b?.hint || '', onclick: ev => { ev.stopPropagation(); pick(m, b.id, b.id !== 'fullscreen'); } }), b?.hint);
      const value = tipped(el('span', { class: 'zvalue', text: it.value || '100%', 'data-zoom': '', role: 'button', 'aria-label': reset?.hint || 'Reset zoom',
        onclick: ev => { ev.stopPropagation(); pick(m, reset.id, true); } }), reset?.hint);
      return el('div', { class: 'zoom', role: 'group', 'aria-label': 'Zoom' },
        el('span', { class: 'ic', text: it.icon || '' }), el('span', { class: 'zlabel', text: it.label || 'Zoom' }),
        btn(out), value, btn(zin), btn(full, ' wide'));
    }
    case 'install':
      // Installing the site: set apart in a soft accent card with Apps' icon.
      return hovers(el('div', { class: 'item install', role: 'menuitem', tabindex: '-1', 'data-id': it.id, onclick: () => pick(m, it.id) },
        el('div', { class: 'well' }, glyph(it), el('div', { class: 'lines' }, el('span', { class: 'title', text: it.label || '' }), it.hint ? el('span', { class: 'sub', text: it.hint }) : null))), depth);
    case 'caption':
      return el('div', { class: 'mcap', role: 'presentation', text: it.label || '' });
    case 'caption-strong':
      return el('div', { class: 'mcap strong', role: 'presentation', text: it.label || '' });
    case 'profile-head':
      // Whose browser this is, in one sentence.
      return el('div', { class: 'profile-head', role: 'presentation' }, glyph(it),
        el('div', { class: 'lines' }, el('span', { class: 'title', text: it.label || '' }), it.hint ? el('span', { class: 'sub', text: it.hint }) : null));
    case 'tabs': {
      // The tabs: how many sleep and the memory they use, the grid of all of them, and Sleep other tabs.
      const row = hovers(tipped(el('div', { class: 'item grow', role: 'menuitem', tabindex: '-1', 'data-id': it.id, onclick: () => pick(m, it.id) },
        glyph(it), el('span', { class: 'label' }, el('span', { text: it.label || '' }), it.value ? el('small', { text: it.value }) : null)), it.hint), depth);
      return el('div', { class: 'tabsrow' }, row, it.button ? tipped(el('button', { class: 'sleep-now', text: '\uE708', 'aria-label': it.button, onclick: ev => { ev.stopPropagation(); pick(m, `${it.id}:button`, true); } }), `${it.button}: puts the tabs you are not looking at to sleep`) : null);
    }
  }
  const row = el('div', {
    class: 'item' + (it.kind === 'update' ? ' update' : '') + (it.accent ? ' accent' : '') + (it.disabled ? ' disabled' : '') + (it.kind === 'quiet-disabled' ? ' quiet' : '') + (it.kind === 'danger' ? ' danger' : ''),
    role: it.checked != null ? 'menuitemcheckbox' : 'menuitem', 'aria-checked': it.checked != null ? String(!!it.checked) : null,
    'aria-disabled': it.disabled ? 'true' : null, tabindex: '-1', 'data-id': it.id ?? '',
  },
    glyph(it),
    it.sub ? el('span', { class: 'ic end', text: '' }) : null,
    it.key ? el('span', { class: 'key' + (it.kind === 'key-accent' ? ' accent' : it.kind === 'key-quiet' ? ' quiet' : ''), text: it.key }) : null,
    el('span', { class: 'label' }, el('span', { text: it.label || '' }), it.hint && it.kind !== 'tip-only' && !it.sub ? el('small', { text: it.hint }) : null));
  if (it.kind === 'profile') row.classList.add('profile');
  if (it.kind === 'check-keep') {
    // A choice inside the menu (it stays open): ticks on and off here, and the window is told.
    row.classList.add('check');
    row.addEventListener('click', ev => {
      ev.stopPropagation();
      const on = row.getAttribute('aria-checked') !== 'true';
      row.setAttribute('aria-checked', String(on));
      row.querySelector('.ic').textContent = on ? '' : '';
      pick(m, it.id, true);
    });
    hovers(row, depth);
    return row;
  }
  if (it.kind === 'hint-end') row.classList.add('hint-end');
  if (it.kind === 'tip-only' && it.hint) tipped(row, it.hint);
  if (it.sub) {
    row.addEventListener('click', () => openSub(m, row, it, depth));
    row.addEventListener('pointerenter', () => { select(row); clearTimeout(row._t); row._t = setTimeout(() => openSub(m, row, it, depth), 250); });
    // Its submenu open, it stays lit (the way to what is shown); otherwise the highlight leaves with the pointer.
    row.addEventListener('pointerleave', () => { clearTimeout(row._t); if (!open?.subs[depth]) row.classList.remove('sel'); });
  } else if (!it.disabled && it.kind !== 'check-keep') {
    row.addEventListener('click', () => pick(m, it.id));
    hovers(row, depth);
  }
  return row;
}

/** Lit only while the pointer is on it (arrow keys light a row the same way, until the pointer moves onto another). */
function hovers(row, depth) {
  row.addEventListener('pointerenter', () => { closeSub(depth); select(row); });
  row.addEventListener('pointerleave', () => row.classList.remove('sel'));
  return row;
}

function build(m, items, depth) {
  const card = el('div', { class: 'card menu', role: 'menu', 'data-over': '', tabindex: '-1', 'aria-label': m.label || 'Menu' },
    el('div', { class: 'rows' }, ...items.map(it => item(m, it, depth))));
  if (m.width && depth === 0) card.style.width = `${m.width}px`;
  if (m.context) card.classList.add('context');
  return card;
}

function place(card, x, y, alignRight) {
  card.style.visibility = 'hidden';
  $('#layer').append(card);
  // It stays where it hangs (under its button, as the old menu did) and scrolls rather than run off the window's bottom; only
  // with less than 240 px left below does it move up to fit.
  card.style.maxHeight = `${Math.max(240, innerHeight - Math.max(6, y) - 6)}px`;
  const w = card.offsetWidth, h = card.offsetHeight, W = innerWidth, H = innerHeight;
  let left = alignRight ? x - w : x, top = y;
  left = Math.max(6, Math.min(left, W - w - 6));
  if (top + h > H - 6) top = Math.max(6, H - h - 6);
  Object.assign(card.style, { left: `${left}px`, top: `${top}px`, visibility: '' });
  moreCue(card);
}

/**
 * A menu taller than the window: a soft fade with a small arrow sits on its bottom edge while rows are hidden below
 * (Settings and Quit are last), and goes once the end is reached. Arrow keys scroll the lit row into view.
 */
function moreCue(card) {
  if (card.scrollHeight <= card.clientHeight + 1) return;
  const cue = el('div', { class: 'more-cue', 'aria-hidden': 'true' }, el('span', { class: 'glyph', text: '' }));
  card.append(cue);
  const update = () => cue.classList.toggle('gone', card.scrollTop + card.clientHeight >= card.scrollHeight - 2);
  card.addEventListener('scroll', update, { passive: true });
  cue.addEventListener('pointerdown', e => { e.preventDefault(); card.scrollBy({ top: card.clientHeight * .6, behavior: reduced() ? 'auto' : 'smooth' }); });
  update();
}

/** Surface tension: from 96% with a fade, a hair past full size, and it settles; the rows follow it in. */
function settle(card, origin) {
  if (reduced()) return;
  card.style.transformOrigin = origin;
  card.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 150, easing: 'cubic-bezier(.215,.61,.355,1)' });
  card.animate([
    { transform: 'scale(.96)', easing: 'cubic-bezier(.2,.8,.2,1)' },
    { transform: 'scale(1.01)', offset: .6, easing: 'cubic-bezier(.4,0,.2,1)' },
    { transform: 'none' }], { duration: 300 });
  // Flow: 18 ms apart, rising 6 px, the whole stagger capped at 200 ms.
  [...card.querySelector('.rows').children].forEach((row, i) => {
    const delay = 30 + Math.min(200, i * 18);
    row.animate([{ opacity: 0, offset: 0 }, { opacity: 0, offset: delay / (delay + 280) }, { opacity: 1, offset: (delay + 224) / (delay + 280) }, { opacity: 1 }],
      { duration: delay + 280, easing: 'linear' });
    row.animate([{ transform: 'translateY(6px)', offset: 0 }, { transform: 'translateY(6px)', offset: delay / (delay + 280), easing: 'cubic-bezier(.2,.8,.2,1)' }, { transform: 'none' }],
      { duration: delay + 280 });
  });
}

/** Opens a menu the window describes: { id, x, y, alignRight, width, items: [...] }. */
on('menu', m => {
  close(true);
  // Hung from one of the interface's own buttons (at): x and y are then from its left and its bottom.
  const at = m.at && $(m.at)?.getBoundingClientRect();
  if (at) m = { ...m, x: (m.alignRight ? at.right : at.left) + (m.x ?? 0), y: at.bottom + (m.y ?? 0) };
  const card = build(m, m.items || [], 0);
  open = { id: m.id, card, subs: [] };
  place(card, m.x ?? 0, m.y ?? 0, !!m.alignRight);
  settle(card, m.alignRight || (m.x ?? 0) > innerWidth / 2 ? '100% 0' : '0 0');
  card.focus({ preventScroll: true });
  // A menu that answers a question lights its likely answer at once (Enter takes it).
  if (m.select != null) { const r = card.querySelectorAll('.item:not(.disabled)')[m.select]; if (r) select(r); }
  follow(320);
});

/** The window closes the menu (the page was clicked, the window lost the keyboard). */
on('menu-close', () => close(true));

/** The zoom value changed while the menu is open: the figure ticks to it (from below when it grows, above when it shrinks). */
on('menu-zoom', d => {
  const v = open?.card.querySelector('[data-zoom]');
  if (!v || v.textContent === d.value) return;
  const grew = parseInt(d.value, 10) > parseInt(v.textContent, 10);
  v.textContent = d.value;
  if (!reduced()) v.animate([{ opacity: 0, transform: `translateY(${grew ? 5 : -5}px)` }, { opacity: 1, transform: 'none' }], { duration: 220, easing: 'cubic-bezier(.2,.8,.2,1)' });
});

function openSub(m, row, it, depth) {
  if (open?.subs[depth]?._for === row) return;
  closeSub(depth);
  select(row);
  const sub = build(m, it.sub, depth + 1);
  sub._for = row;
  const r = row.getBoundingClientRect();
  place(sub, r.left - 4, r.top - 6, true);
  // Opens to the left of the main menu (it sits at the window's right), as the old list did.
  const left = r.left - sub.offsetWidth - 4;
  sub.style.left = `${left > 6 ? left : r.right + 4}px`;
  settle(sub, '100% 0');
  open.subs[depth] = sub;
  soon();
}

function closeSub(depth) {
  if (!open) return;
  for (let i = open.subs.length - 1; i >= depth; i--) { open.subs[i]?.remove(); open.subs.length = i; }
  soon();
}

function select(row) {
  const card = row.closest('.menu');
  for (const r of card.querySelectorAll('.item.sel')) r.classList.remove('sel');
  row.classList.add('sel');
}

export function close(quiet) {
  if (!open) return;
  const was = open;
  open = null;
  for (const s of was.subs) s?.remove();
  was.card.remove();
  if (!quiet) send('menu', { menu: was.id, closed: true });
  soon();
}

export const isOpen = () => !!open;

// A click anywhere outside a menu closes it (the window closes it for clicks on the page: 'menu-close').
addEventListener('pointerdown', ev => {
  if (!open || ev.target.closest('.menu')) return;
  // A click on the menu's own button is the button's to answer (it closes the menu, and does not open it again).
  if (ev.target.closest('#menu, #profile')) { close(true); return; }
  close();
}, true);
addEventListener('keydown', ev => {
  if (!open) return;
  const cards = [open.card, ...open.subs].filter(Boolean);
  const card = cards[cards.length - 1];
  const rows = [...card.querySelectorAll('.item:not(.disabled)')];
  let i = rows.findIndex(r => r.classList.contains('sel'));
  if (ev.key === 'Escape') { ev.preventDefault(); if (open.subs.length) closeSub(open.subs.length - 1); else close(); }
  else if (ev.key === 'ArrowDown') { ev.preventDefault(); const r = rows[(i + 1) % rows.length]; select(r); r.scrollIntoView({ block: 'nearest' }); }
  else if (ev.key === 'ArrowUp') { ev.preventDefault(); const r = rows[(i - 1 + rows.length) % rows.length]; select(r); r.scrollIntoView({ block: 'nearest' }); }
  else if (ev.key === 'Enter' || ev.key === ' ' || ev.key === 'ArrowRight') { if (i >= 0 && (ev.key !== 'ArrowRight' || rows[i].querySelector('.end'))) { ev.preventDefault(); rows[i].click(); } }
  else if (ev.key === 'ArrowLeft' && open.subs.length) { ev.preventDefault(); closeSub(open.subs.length - 1); }
  // A row that shows a single key ("2") is picked by that key.
  else if (ev.key.length === 1 && !ev.ctrlKey && !ev.altKey && !ev.metaKey) {
    const row = rows.find(r => r.querySelector('.key')?.textContent === ev.key);
    if (row) { ev.preventDefault(); row.click(); }
  }
}, true);
