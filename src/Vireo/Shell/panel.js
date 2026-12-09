// The side panel (Downloads, History, Bookmarks, Extensions, Profiles, Import, Privacy, Media), docked beside the page in
// the room the interface keeps for it (#drawer). The window sends its body as parts (Ui.cs, drawn by kit.js); a part that
// is used goes back as 'panel' { id, a: 'use', n, v }.
//
// The old card's measures: a 56 px head (the title 20 px semibold, 20 px in; the close button 10 px from the right), the
// body under it with 6 px below; Surface1 with a 1 px Line on its left. In: from 48 px to the right, with a fade (280 ms,
// ease out); out the same way (200 ms, ease in). The rows of its list follow it in: 22 ms apart (at most 220), from 60 ms,
// rising 7 px over 300 ms; only the rows that can be seen (at most 16).

import { send, on, $, el } from './bridge.js';
import { soon } from './layout.js';
import { render, icons, hooks } from './kit.js';

hooks.changed = soon;

let now = null; // { id, card, body }
const reduced = () => document.documentElement.classList.contains('reduced');
const EASE_IN = 'cubic-bezier(.55,.055,.675,.19)';

function build(d) {
  const act = (n, v) => send('panel', { id: d.id, a: 'use', n, v });
  const body = el('div', { class: 'sp-body' }, ...(d.body || []).map(b => render(b, act)));
  const card = el('div', { class: 'sp-card', role: 'complementary', 'aria-label': d.title || '' },
    el('div', { class: 'sp-head' }, el('div', { class: 'sp-name', text: d.title || '' }),
      // A body's own buttons for the head ([data-head-actions], e.g. the downloads' menu) sit beside Close.
      el('div', { class: 'sp-acts' }, ...[...body.querySelectorAll('[data-head-actions]')].flatMap(h => [...h.children]),
        el('button', { class: 'icon', text: '\uE8BB', 'aria-label': 'Close', 'data-tip': 'panel-close', 'data-tip-text': 'Close (Esc)', onclick: () => send('panel', { id: d.id, a: 'close' }) }))),
    body);
  card.addEventListener('keydown', ev => {
    if (ev.key === 'Escape' && !ev.defaultPrevented) { ev.preventDefault(); send('panel', { id: d.id, a: 'close' }); }
  });
  return { card, body };
}

/** The rows that can be seen follow the card in. */
function flow(body) {
  if (reduced()) return 0;
  const list = body.querySelector('[data-list]');
  if (!list) return 0;
  const bottom = list.getBoundingClientRect().bottom;
  let n = 0;
  for (const row of list.children) {
    if (row.getBoundingClientRect().top > bottom || n === 16) break;
    const begin = 60 + Math.min(220, n * 22);
    const total = begin + 300;
    row.animate([{ opacity: 0, offset: 0 }, { opacity: 0, offset: begin / total, easing: 'cubic-bezier(.2,.8,.2,1)' }, { opacity: 1, offset: (begin + 240) / total }, { opacity: 1 }], { duration: total });
    row.animate([{ transform: 'translateY(7px)', offset: 0 }, { transform: 'translateY(7px)', offset: begin / total, easing: 'cubic-bezier(.2,.8,.2,1)' }, { transform: 'none' }], { duration: total });
    n++;
  }
  return n;
}

/**
 * Shows a panel: { id, title, body: [parts], update }. An update puts the new parts in place without moving anything (the
 * list keeps its scroll, the keyboard stays where it was); a new panel replaces the old one at once, and the first slides in.
 */
on('panel', d => {
  const drawer = $('#drawer');
  for (const [k, v] of Object.entries(d.icons || {})) icons.set(k, v);
  if (d.update && now?.id === d.id) {
    const top = now.body.querySelector('[data-list]')?.scrollTop ?? 0;
    const active = document.activeElement?.closest?.('.sp-card') ? document.activeElement : null;
    const focused = active?.dataset.id ?? null;
    // A box being typed in keeps what is in it and where the caret is: the update was made from what the window had last
    // heard, which can be a letter behind (a download finishing while the list is searched).
    const typing = active && active.tagName === 'INPUT' ? { value: active.value, start: active.selectionStart, end: active.selectionEnd } : null;
    const { card, body } = build(d);
    now.card.replaceWith(card);
    now = { id: d.id, card, body };
    const list = body.querySelector('[data-list]');
    if (list) list.scrollTop = top;
    const again = focused ? body.querySelector(`[data-id="${CSS.escape(focused)}"]`) : null;
    if (again && typing && again.tagName === 'INPUT') {
      if (again.value !== typing.value) again.value = typing.value;
      again.focus({ preventScroll: true });
      try { again.setSelectionRange(typing.start, typing.end); } catch { /* a box without a caret */ }
    } else again?.focus({ preventScroll: true });
    return;
  }
  const first = !now;
  now?.card.remove();
  const { card, body } = build(d);
  drawer.append(card);
  now = { id: d.id, card, body };
  if (first && !reduced()) card.animate([{ transform: 'translateX(48px)', opacity: 0 }, { transform: 'none', opacity: 1 }], { duration: 280, easing: 'cubic-bezier(.215,.61,.355,1)' });
  send('panel', { id: d.id, a: 'shown', flowed: flow(body) });
  soon();
});

/** One part of the open panel drawn again (the list under its search box): the rest stays as it is. */
on('panel-slot', d => {
  if (now?.id !== d.id) return;
  for (const [k, v] of Object.entries(d.icons || {})) icons.set(k, v);
  const slot = now.body.querySelector(`[data-slot="${CSS.escape(d.name)}"]`);
  if (!slot) return;
  const act = (n, v) => send('panel', { id: d.id, a: 'use', n, v });
  slot.replaceChildren(...[d.node].filter(Boolean).map(x => render(x, act)));
  soon();
});

/** Figures that moved (a download's line and bar), set in place by their keys: nothing is drawn again. */
on('panel-set', d => {
  if (now?.id !== d.id) return;
  for (const x of d.set || []) {
    const e = now.body.querySelector(`[data-key="${CSS.escape(x.key)}"]`);
    if (!e) continue;
    if (x.text != null) e.textContent = x.text;
    if (x.color) e.style.color = `var(--${x.color}Color)`;
    if (x.share != null) { const f = e.querySelector('.k-bar-fill') || e; f.style.width = `${(Math.max(0, x.share) * 100).toFixed(2)}%`; }
    if (x.tone) { const f = e.querySelector('.k-bar-fill'); if (f) f.style.background = x.tone === 'Accent' ? 'var(--AccentFillColor, var(--AccentColor))' : `var(--${x.tone}Color)`; }
    if (x.hidden != null) e.hidden = x.hidden;
  }
});

/** Closes the panel: it slides out, then the window gives its room back to the page. */
on('panel-close', d => {
  if (!now) { send('panel', { id: d?.id ?? '', a: 'gone' }); return; }
  const was = now;
  now = null;
  const done = () => { was.card.remove(); send('panel', { id: was.id, a: 'gone' }); soon(); };
  if (reduced() || d?.quick) { done(); return; }
  was.card.animate([{ transform: 'none', opacity: 1 }, { transform: 'translateX(48px)', opacity: 0 }], { duration: 200, easing: EASE_IN, fill: 'forwards' }).finished.then(done, done);
});

export const panelOpen = () => !!now;
