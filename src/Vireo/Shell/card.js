// Cards the window describes row by row and the interface draws over the page: the page card (the shield's), and any
// other small panel of the same kind. One is open at a time; a click outside or Esc closes it. The window sends
// { id, x, y, width, rows }; the card sends back what was used on it ({ id, a, row, value }).
//
// Rows, with the old card's measures:
//  head    the site: a 32 px tile (8 px corners, Surface3) with its icon (18 px) or a glyph (16 px, Text2), 12 px from
//          its name (15 px SemiBold) over a line with a 13 px glyph and 12 px words (Warn when it warns); 16 10 16 12 around
//  rule    1 px Line, 6 px above and below
//  row     a 14 px Medium label over a 12 px note (2 px between), a switch or a button on the right (12 px off the words);
//          16 6 14 6 around, at least 40 px tall
//  choice  a menu-row (10 7 inside, 8 px corners, 5 px in from the card's sides): the 14 px label, and on the right the
//          choice in 12 px Text2 with a chevron (16 px, Text3, 4 px off); a click lists the choices beside it
//  link    a menu-row with a glyph: the way on to more (13 px)
//  The site card's own (his pick from the prototype, 2026-12-14):
//  stats   three tiles side by side (Surface2, 10 px corners): a number (18 px SemiBold) over what it counts (11.5 px)
//  hdr     a small heading (12 px SemiBold, Text3)
//  perms   what the site may use, as one grouped list: a glyph, the name, and the choice in a small pill that lists the others
//  foot    buttons at the bottom: { id, text, style } (ghost on the left, the rest on the right)

import { send, on, $, el } from './bridge.js';
import { soon, follow } from './layout.js';

let open = null; // { id, card, list }

const reduced = () => document.documentElement.classList.contains('reduced');

function control(c, use) {
  if (c.switch != null) {
    const s = el('button', { class: 'switch' + (c.switch ? ' on' : ''), role: 'switch', 'aria-checked': String(!!c.switch), 'aria-label': c.label || '' },
      el('span', { class: 'knob' }));
    s.addEventListener('click', ev => {
      ev.stopPropagation();
      const now = !s.classList.contains('on');
      s.classList.toggle('on', now);
      s.setAttribute('aria-checked', String(now));
      if (!reduced()) s.querySelector('.knob').animate([{ scale: '1 1' }, { scale: '1.28 .9', offset: .35, easing: 'cubic-bezier(.2,.8,.2,1)' }, { scale: '1 1' }], { duration: 260, easing: 'cubic-bezier(.2,.8,.2,1)' });
      use('switch', now);
    });
    return s;
  }
  if (c.button) return el('button', { class: 'secondary card-btn', text: c.button, onclick: ev => { ev.stopPropagation(); use('button'); } });
  return null;
}

function row(r, i, id) {
  const use = (a, value, rowId) => send('card', { id, a, row: rowId ?? r.id ?? String(i), value });
  switch (r.k) {
    case 'stats':
      return el('div', { class: 'c-stats' }, ...(r.items || []).map(s => el('div', { class: 'c-stat' + (s.tone ? ` ${s.tone}` : '') },
        el('b', { text: s.n ?? '' }), el('span', { text: s.label || '' }))));
    case 'hdr': return el('div', { class: 'c-hdr', text: r.text || '' });
    case 'perms':
      return el('div', { class: 'c-perms' }, ...(r.items || []).map(p => {
        const b = el('button', { class: 'c-sel', 'aria-haspopup': 'menu', 'aria-label': `${p.label}: ${p.value}` }, el('span', { text: p.value || '' }), el('span', { class: 'chev', text: '\uE70D' }));
        b.addEventListener('click', ev => { ev.stopPropagation(); choices(b, p, (a, v) => use(a, v, p.id)); });
        return el('div', { class: 'c-perm' }, el('span', { class: 'ic', text: p.glyph || '' }), el('span', { class: 'label', text: p.label || '' }), b);
      }));
    case 'foot':
      return el('div', { class: 'c-foot' }, ...(r.buttons || []).flatMap((b, n) => {
        const btn = el('button', { class: `${b.style || 'secondary'} card-btn`, text: b.text || '', onclick: ev => { ev.stopPropagation(); use('button', null, b.id); } });
        return n === 0 && (b.style === 'ghost') ? [btn, el('span', { class: 'grow' })] : [btn];
      }));
    case 'head':
      if (r.close) {
        const x = el('button', { class: 'c-x', 'aria-label': 'Close', title: 'Close', text: '\uE711', onclick: ev => { ev.stopPropagation(); close(); } });
        return el('div', { class: 'c-head' },
          el('div', { class: 'tile' }, r.icon ? el('img', { src: r.icon, alt: '' }) : el('span', { class: 'glyph', text: r.glyph || '\uE774' })),
          el('div', { class: 'words' },
            el('div', { class: 'title', text: r.title || '' }),
            el('div', { class: 'line' + (r.warn ? ' warn' : ' ok') }, el('span', { class: 'glyph', text: r.lineGlyph || '' }), el('span', { text: r.line || '' }))), x);
      }
      return el('div', { class: 'c-head' },
        el('div', { class: 'tile' }, r.icon ? el('img', { src: r.icon, alt: '' }) : el('span', { class: 'glyph', text: r.glyph || '\uE774' })),
        el('div', { class: 'words' },
          el('div', { class: 'title', text: r.title || '' }),
          el('div', { class: 'line' + (r.warn ? ' warn' : '') }, el('span', { class: 'glyph', text: r.lineGlyph || '' }), el('span', { text: r.line || '' }))));
    case 'rule': return el('div', { class: 'c-rule', role: 'separator' });
    case 'row':
      return el('div', { class: 'c-row' },
        el('div', { class: 'words' }, el('div', { class: 'label', text: r.label || '' }), el('div', { class: 'note' + (r.tone ? ` ${r.tone}` : ''), text: r.note || '' })),
        control({ ...r.control, label: r.label }, use));
    case 'choice': {
      const b = el('button', { class: 'c-choice', 'aria-haspopup': 'menu', 'aria-label': `${r.label}: ${r.value}` },
        el('span', { class: 'label', text: r.label || '' }),
        el('span', { class: 'value', text: r.value || '' }), el('span', { class: 'chev', text: '\uF00D' }));
      b.addEventListener('click', ev => { ev.stopPropagation(); choices(b, r, use); });
      return b;
    }
    case 'link':
      return el('button', { class: 'c-link', onclick: ev => { ev.stopPropagation(); use('link'); } },
        el('span', { class: 'ic', text: r.glyph || '' }), el('span', { text: r.label || '' }));
  }
  return null;
}

/** The choices of a row, as a short list beside it (the old right-click menu's look), the current one ticked. */
function choices(anchor, r, use) {
  closeList();
  const list = el('div', { class: 'card menu context c-list', role: 'menu', 'data-over': '' },
    el('div', { class: 'rows' }, ...(r.choices || []).map((c, i) => {
      const item = el('div', { class: 'item' + (c.chosen ? ' chosen' : ''), role: 'menuitemradio', 'aria-checked': String(!!c.chosen), tabindex: '-1', 'aria-label': c.chosen ? `${c.text} (current)` : c.text },
        el('span', { class: 'tick', text: '\uE73E' }), el('span', { class: 'label', text: c.text }));
      item.addEventListener('click', ev => { ev.stopPropagation(); closeList(); use('choice', i); });
      return item;
    })));
  $('#layer').append(list);
  const a = anchor.getBoundingClientRect(), w = list.offsetWidth, h = list.offsetHeight;
  let left = a.right, top = a.top;
  if (left + w > innerWidth - 6) left = Math.max(6, a.left - w);
  if (top + h > innerHeight - 6) top = Math.max(6, innerHeight - h - 6);
  Object.assign(list.style, { left: `${left}px`, top: `${top}px` });
  if (!reduced()) list.animate([{ opacity: 0, transform: 'scale(.96)' }, { opacity: 1, transform: 'none' }], { duration: 160, easing: 'cubic-bezier(.215,.61,.355,1)' });
  open.list = list;
  soon();
}

function closeList() {
  if (open?.list) { open.list.remove(); open.list = null; soon(); }
}

/** Opens a card (or, the same id open, puts the new rows into it without opening it again). */
on('card', d => {
  if (open && open.id === d.id && d.update) {
    closeList();
    open.card.querySelector('.c-rows').replaceChildren(...(d.rows || []).map((r, i) => row(r, i, d.id)).filter(Boolean));
    soon();
    return;
  }
  close(true);
  const card = el('div', { class: 'card c-card', role: 'dialog', 'aria-label': d.label || 'Card', 'data-over': '', tabindex: '-1' },
    el('div', { class: 'c-rows' }, ...(d.rows || []).map((r, i) => row(r, i, d.id)).filter(Boolean)));
  if (d.width) card.style.width = `${d.width}px`;
  card.style.visibility = 'hidden';
  $('#layer').append(card);
  // Hung from a part of the interface ({ anchor, dx, dy }: under it, dy below its bottom), or at a point.
  // (Several may be named: the first one shown, so the site card hangs from the address field, or in an app's window
  // from its shield.)
  const at = d.anchor ? [...document.querySelectorAll(d.anchor)].find(e => e.getClientRects().length > 0) : null;
  const a = at ? at.getBoundingClientRect() : null;
  const x = a ? a.left + (d.dx ?? 0) : d.x ?? 0;
  const y = a ? a.bottom + (d.dy ?? 0) : d.y ?? 0;
  card.style.maxHeight = `${Math.max(200, innerHeight - y - 12)}px`;
  const left = Math.max(6, Math.min(x, innerWidth - card.offsetWidth - 6));
  Object.assign(card.style, { left: `${left}px`, top: `${y}px`, visibility: '' });
  open = { id: d.id, card, list: null };
  // It grows out of what opened it (its top left corner): a fade over 140 ms, from 96% over 220 ms.
  if (!reduced()) {
    card.style.transformOrigin = '0 0';
    card.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 140, easing: 'cubic-bezier(.215,.61,.355,1)' });
    card.animate([{ transform: 'scale(.96)' }, { transform: 'none' }], { duration: 220, easing: 'cubic-bezier(.215,.61,.355,1)' });
  }
  card.focus({ preventScroll: true });
  follow(240);
});

on('card-close', () => close(true));

export function close(quiet) {
  if (!open) return;
  const was = open;
  open = null;
  was.list?.remove();
  was.card.remove();
  if (!quiet) send('card', { id: was.id, a: 'closed' });
  soon();
}

addEventListener('pointerdown', ev => {
  if (!open) return;
  if (open.list && !ev.target.closest('.c-list')) closeList();
  if (ev.target.closest('.c-card, .c-list')) return;
  close();
}, true);
addEventListener('keydown', ev => {
  if (!open || ev.key !== 'Escape') return;
  ev.preventDefault();
  if (open.list) closeList(); else close();
}, true);
