// Menus: the main menu, a tab's menu, the back and forward lists, and any other list of choices the window asks for. The
// window sends what is in it; the menu sends back what was picked (or that it closed). Keyboard: arrows, Enter, Esc, and
// right or left for a submenu.

import { send, on, $, el } from './bridge.js';
import { soon, follow } from './layout.js';

let open = null; // { id, card, sub }

function item(m, it, depth) {
  if (it.sep) return el('div', { class: 'sep', role: 'separator' });
  if (it.kind === 'zoom') {
    const b = (cmd, glyph, label) => el('button', { class: 'icon small', 'aria-label': label, text: glyph, onclick: ev => { ev.stopPropagation(); send('menu', { menu: m.id, item: cmd, keep: true }); } });
    return el('div', { class: 'item zoom', role: 'group', 'aria-label': 'Zoom' },
      el('span', { class: 'glyph ic', text: it.icon || '' }), el('span', { class: 'label', text: it.label || 'Zoom' }),
      b('zoom-out', '', 'Zoom out'), el('span', { class: 'value', text: it.value || '100%', 'data-zoom': '' }), b('zoom-in', '', 'Zoom in'),
      b('fullscreen', '', 'Full screen'));
  }
  if (it.kind === 'footer') {
    return el('div', { class: 'item footer' }, el('span', { class: 'glyph ic', text: it.icon || '' }), el('span', { class: 'label', text: it.label || '' }),
      it.button ? el('button', { class: 'pill', text: it.button, onclick: ev => { ev.stopPropagation(); send('menu', { menu: m.id, item: it.id }); close(); } }) : null);
  }
  const row = el('div', {
    class: 'item' + (it.accent ? ' accent' : '') + (it.disabled ? ' disabled' : ''), role: it.checked != null ? 'menuitemcheckbox' : 'menuitem',
    'aria-checked': it.checked != null ? String(!!it.checked) : null, 'aria-disabled': it.disabled ? 'true' : null, tabindex: '-1', 'data-id': it.id ?? '',
  },
    it.img ? el('img', { class: 'ic', src: it.img, alt: '' }) : el('span', { class: 'glyph ic', text: it.checked ? '' : it.icon || '' }),
    el('span', { class: 'label' }, el('span', { text: it.label || '' }), it.hint ? el('small', { text: it.hint }) : null),
    it.key ? el('kbd', { text: it.key }) : null,
    it.sub ? el('span', { class: 'glyph chev', text: '' }) : null);
  if (it.sub) {
    row.addEventListener('pointerenter', () => openSub(m, row, it, depth));
    row.addEventListener('click', () => openSub(m, row, it, depth));
  } else if (!it.disabled) {
    row.addEventListener('click', () => { send('menu', { menu: m.id, item: it.id }); close(); });
    row.addEventListener('pointerenter', () => { closeSub(depth); select(row); });
  }
  return row;
}

function build(m, items, depth) {
  return el('div', { class: 'card menu', role: 'menu', 'data-over': '', 'aria-label': m.label || 'Menu', style: { width: m.width ? `${m.width}px` : '' } },
    ...items.map(it => item(m, it, depth)));
}

function place(card, x, y, alignRight) {
  card.style.visibility = 'hidden';
  $('#layer').append(card);
  const w = card.offsetWidth, h = card.offsetHeight, W = innerWidth, H = innerHeight;
  let left = alignRight ? x - w : x, top = y;
  left = Math.max(6, Math.min(left, W - w - 6));
  if (top + h > H - 6) top = Math.max(6, H - h - 6);
  Object.assign(card.style, { left: `${left}px`, top: `${top}px`, visibility: '' });
  card.animate([{ opacity: 0, transform: 'translateY(-4px) scale(.98)' }, { opacity: 1, transform: 'none' }], { duration: 160, easing: 'cubic-bezier(.215,.61,.355,1)' });
}

/** Opens a menu the window describes: { id, x, y, alignRight, items: [...] }. */
on('menu', m => {
  close(true);
  const card = build(m, m.items || [], 0);
  open = { id: m.id, card, subs: [] };
  place(card, m.x ?? 0, m.y ?? 0, !!m.alignRight);
  card.focus();
  follow(250);
});

/** The window closes the menu (the page was clicked, the window lost the keyboard). */
on('menu-close', () => close(true));

/** The zoom value changed while the menu is open. */
on('menu-zoom', d => { const v = open?.card.querySelector('[data-zoom]'); if (v) v.textContent = d.value; });

function openSub(m, row, it, depth) {
  closeSub(depth);
  select(row);
  const sub = build(m, it.sub, depth + 1);
  const r = row.getBoundingClientRect();
  place(sub, r.left - 4, r.top - 6, true);
  // Opens to the left of the main menu (the main menu sits at the window's right).
  const left = r.left - sub.offsetWidth - 4;
  sub.style.left = `${left > 6 ? left : r.right + 4}px`;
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

// A click anywhere outside a menu closes it (the window is told about clicks on the page: 'menu-close').
addEventListener('pointerdown', ev => { if (open && !ev.target.closest('.menu')) close(); }, true);
addEventListener('keydown', ev => {
  if (!open) return;
  const cards = [open.card, ...open.subs].filter(Boolean);
  const card = cards[cards.length - 1];
  const rows = [...card.querySelectorAll('.item:not(.disabled):not(.zoom):not(.footer)')];
  let i = rows.findIndex(r => r.classList.contains('sel'));
  if (ev.key === 'Escape') { ev.preventDefault(); if (open.subs.length) closeSub(open.subs.length - 1); else close(); }
  else if (ev.key === 'ArrowDown') { ev.preventDefault(); select(rows[(i + 1) % rows.length]); }
  else if (ev.key === 'ArrowUp') { ev.preventDefault(); select(rows[(i - 1 + rows.length) % rows.length]); }
  else if (ev.key === 'Enter' || ev.key === ' ' || ev.key === 'ArrowRight') { if (i >= 0 && (ev.key !== 'ArrowRight' || rows[i].querySelector('.chev'))) { ev.preventDefault(); rows[i].click(); } }
  else if (ev.key === 'ArrowLeft' && open.subs.length) { ev.preventDefault(); closeSub(open.subs.length - 1); }
}, true);
