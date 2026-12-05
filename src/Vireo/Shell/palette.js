// Ctrl+K: one box for open tabs, bookmarks, history and Vireo's commands. The window searches (off its thread) and sends
// the list; the box draws it, moves the choice with the arrows and says what was chosen.
//
// The old box, measure for measure: 640 px wide, 16 px under the page's top and centred over it; Surface1, a Line2 edge,
// 14 px corners and a deep soft shadow. A 56 px field (a 20 px magnifier 16 px in, the words 44 px in at 16 px), a 1 px
// rule, then the list 8 px in from the sides: group names in 12 px Text2 (10 px in; 6 px above the first, 12 above the
// rest, 4 below), rows 36 px tall with 8 px corners, a 32 px column for the icon (16 px) or glyph (18 px, Text2), the title
// in 14 px (SemiBold when chosen, on Surface3) and a note on the right in 12 px mono Text2.
//
// The one-time note ("Press Ctrl+K") is the notices' opposite colour: 280 px, 14 12 inside, 12 px corners, 160 px in from
// the page's left and 12 down; it drops 6 px into place.

import { send, on, $, el } from './bridge.js';
import { soon, follow } from './layout.js';

const reduced = () => document.documentElement.classList.contains('reduced');
let box = null;   // { card, input, list, items, pick }
let hint = null;

function place() {
  const page = $('#page').getBoundingClientRect();
  if (box) {
    box.card.style.left = `${page.left + Math.max(0, (page.width - 640) / 2)}px`;
    box.card.style.top = `${page.top + 16}px`;
  }
  if (hint) {
    hint.style.left = `${page.left + 160}px`;
    hint.style.top = `${page.top + 12}px`;
  }
}

function draw() {
  if (!box) return;
  const rows = [];
  let group = null;
  box.items.forEach((it, i) => {
    if (it.group !== group) {
      group = it.group;
      rows.push(el('div', { class: 'p-group' + (rows.length === 0 ? ' first' : ''), text: group }));
    }
    const row = el('div', { class: 'p-row' + (i === box.pick ? ' picked' : ''), role: 'option', 'aria-selected': String(i === box.pick) },
      el('span', { class: 'p-mark' }, it.icon ? el('img', { src: it.icon, alt: '' }) : el('span', { class: 'glyph', text: it.glyph || '' })),
      el('span', { class: 'p-title', text: it.title || '' }),
      it.note ? el('span', { class: 'p-note', text: it.note }) : null);
    row.addEventListener('click', () => go(i));
    rows.push(row);
  });
  if (box.items.length === 0 && box.input.value.trim()) rows.push(el('div', { class: 'p-empty', text: 'Nothing found. Enter searches the web.' }));
  box.list.replaceChildren(...rows);
  box.list.querySelector('.picked')?.scrollIntoView({ block: 'nearest' });
  soon();
}

function go(i) {
  if (!box) return;
  const text = box.input.value;
  close(false);
  send('palette', { a: 'go', index: i, text });
}

function open() {
  if (box) return;
  hideHint();
  const input = el('input', { class: 'p-input', type: 'text', spellcheck: 'false', autocomplete: 'off', placeholder: 'Tabs, bookmarks, history and commands', 'aria-label': 'Search tabs, bookmarks, history and commands' });
  const list = el('div', { class: 'p-list', role: 'listbox' });
  const card = el('div', { id: 'palette', class: 'card', 'data-over': '', role: 'dialog', 'aria-label': 'Search everything' },
    el('div', { class: 'p-field' }, el('span', { class: 'p-glass', text: '\uE721' }), input),
    el('div', { class: 'p-rule' }),
    list);
  box = { card, input, list, items: [], pick: 0 };
  document.body.append(card);
  place();
  input.addEventListener('input', () => send('palette', { a: 'type', text: input.value.trim() }));
  input.addEventListener('keydown', ev => {
    const n = box?.items.length || 0;
    if (ev.key === 'Escape') { ev.preventDefault(); close(true); }
    else if (ev.key === 'ArrowDown' && n) { ev.preventDefault(); box.pick = (box.pick + 1) % n; draw(); }
    else if (ev.key === 'ArrowUp' && n) { ev.preventDefault(); box.pick = (box.pick - 1 + n) % n; draw(); }
    else if (ev.key === 'Enter') { ev.preventDefault(); go(box.pick < n ? box.pick : -1); }
  });
  if (!reduced()) {
    card.style.transformOrigin = '50% 0';
    card.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 140, easing: 'cubic-bezier(.215,.61,.355,1)' });
    card.animate([{ transform: 'scale(.97)' }, { transform: 'none' }], { duration: 220, easing: 'cubic-bezier(.215,.61,.355,1)' });
  }
  input.focus();
  send('palette', { a: 'type', text: '' });
  follow(240);
}

function close(tell) {
  if (!box) return;
  box.card.remove();
  box = null;
  if (tell) send('palette', { a: 'closed' });
  soon();
}

on('palette', d => { if (d.open === false) close(false); else open(); });

/** The list for what was typed (sent only for the words still in the box). */
on('palette-list', d => {
  if (!box || (d.q ?? '') !== box.input.value.trim()) return;
  box.items = d.items || [];
  box.pick = 0;
  draw();
});

/** The self-test types into it. */
on('palette-type', d => { if (box) { box.input.value = d.text || ''; box.input.dispatchEvent(new Event('input')); } });

// ---- The one-time note ----

function hideHint() {
  if (!hint) return;
  hint.remove();
  hint = null;
  soon();
}

on('palette-hint', d => {
  if (d.hide) { hideHint(); return; }
  hideHint();
  hint = el('div', { id: 'palette-hint', 'data-over': '', role: 'note', 'aria-label': `Press ${d.key}: one box for your tabs, bookmarks, history and commands.` },
    el('div', { class: 'h-title', text: `Press ${d.key}` }),
    el('div', { class: 'h-text', text: 'One box for your tabs, bookmarks, history and commands.' }));
  hint.addEventListener('click', () => { hideHint(); send('palette', { a: 'hint-gone' }); });
  document.body.append(hint);
  place();
  if (!reduced()) {
    hint.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 220, easing: 'linear' });
    hint.animate([{ transform: 'translateY(-6px)' }, { transform: 'none' }], { duration: 430, easing: 'cubic-bezier(.23,1,.32,1)' });
  }
  follow(440);
});

addEventListener('pointerdown', ev => {
  if (box && !ev.target.closest('#palette')) close(true);
}, true);
new ResizeObserver(() => { place(); soon(); }).observe($('#page'));
