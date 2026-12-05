// Find in page: a small bar at the page's top right (Ctrl+F). The window finds; the bar says what to look for and shows the
// count. As the old bar: Surface2, a Line2 edge, 8 px corners, 36 px tall, 4 px inside on the right; the words in 13 px
// (190 px wide, 12 px in from the left, the caret in the accent); the count in 11.5 px mono Text3 (Danger for none), at
// least 42 px; then Previous, Next and Close as 28 px icon buttons. It sits 56 px in from the page's right and 20 px down,
// and grows out of its top right corner.

import { send, on, $, el } from './bridge.js';
import { soon, follow } from './layout.js';

let bar = null;
let box = null;
let count = null;

function place() {
  if (!bar) return;
  const page = $('#page').getBoundingClientRect();
  bar.style.top = `${page.top + 20}px`;
  bar.style.left = `${page.right - 56 - bar.offsetWidth}px`;
}

function button(glyph, label, a) {
  return el('button', { class: 'fbtn', text: glyph, 'aria-label': label, 'data-tip-text': label, 'data-tip': 'find', onclick: () => { send('find', { a }); box.focus(); } });
}

function build() {
  box = el('input', { id: 'find-box', type: 'text', spellcheck: 'false', autocomplete: 'off', 'aria-label': 'Find in page' });
  count = el('span', { id: 'find-count', role: 'status', 'aria-live': 'polite' });
  bar = el('div', { id: 'find', 'data-over': '', role: 'search', 'aria-label': 'Find in page' },
    box, count,
    button('\uE70E', 'Previous (Shift+Enter)', 'prev'),
    button('\uE70D', 'Next (Enter)', 'next'),
    button('\uE711', 'Close (Esc)', 'close'));
  box.addEventListener('input', () => send('find', { a: 'type', text: box.value }));
  box.addEventListener('keydown', ev => {
    if (ev.key === 'Escape') { ev.preventDefault(); send('find', { a: 'close' }); }
    else if (ev.key === 'Enter') { ev.preventDefault(); send('find', { a: ev.shiftKey ? 'prev' : 'next' }); }
  });
  document.body.append(bar);
}

/** Opens (or, open already, selects what is typed): { text } is the last search, kept as other browsers keep it. */
on('find', d => {
  if (d.open === false) {
    if (!bar) return;
    const b = bar;
    bar = null;
    b.remove();
    soon();
    return;
  }
  const fresh = !bar;
  if (fresh) {
    build();
    box.value = d.text || '';
  }
  place();
  if (fresh && !document.documentElement.classList.contains('reduced')) {
    bar.style.transformOrigin = '100% 0';
    bar.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 120, easing: 'cubic-bezier(.215,.61,.355,1)' });
    bar.animate([{ transform: 'scale(.96)', easing: 'cubic-bezier(.2,.8,.2,1)' }, { transform: 'scale(1.01)', offset: .6, easing: 'cubic-bezier(.4,0,.2,1)' }, { transform: 'none' }], { duration: 260 });
  }
  box.focus();
  box.select();
  follow(280);
});

/** What was found: "3 of 12", "No matches" (in Danger), or nothing while the box is empty. */
on('find-count', d => {
  if (!count) return;
  count.textContent = d.text || '';
  count.classList.toggle('none', !!d.none);
});

/** The window types into it (the self-test). */
on('find-type', d => { if (box) { box.value = d.text || ''; box.dispatchEvent(new Event('input')); } });

new ResizeObserver(() => { place(); soon(); }).observe($('#page'));
