// The notice at the bottom left of the page ("Saved", "Downloading", "Bookmarked"...): the window says what it is; this
// draws it, keeps it for its time (longer with buttons, and while the pointer is on it), and says what was clicked.

import { send, on, $, el } from './bridge.js';
import { soon, follow } from './layout.js';

let current = null; // { id, card, timer, left }

function place(card) {
  const page = $('#page').getBoundingClientRect();
  Object.assign(card.style, { left: `${page.left + 16}px`, top: `${page.bottom - 16 - 48}px`, maxWidth: `${Math.max(200, page.width - 32)}px` });
}

function gone(id, why) {
  if (!current || current.id !== id) return;
  const { card } = current;
  clearTimeout(current.timer);
  current = null;
  // It sinks a few px and fades, quicker than it rose.
  const reduced = document.documentElement.classList.contains('reduced');
  const done = () => { card.remove(); soon(); };
  if (reduced) done();
  else card.animate([{ opacity: 1, transform: 'none' }, { opacity: 0, transform: 'translateY(6px)' }], { duration: 200, easing: 'cubic-bezier(.55,.055,.675,.19)', fill: 'forwards' }).finished.then(done, done);
  if (why) send('toast', { a: why, id });
}

on('toast', d => {
  if (current) { current.card.remove(); clearTimeout(current.timer); current = null; }
  const root = document.documentElement;
  // Errors in a rose that reads on the card: lighter on the dark card of the light look, deeper on the light card of the dark.
  root.style.setProperty('--toast-danger', root.classList.contains('light') ? '#FF7A93' : '#B01434');
  const actions = d.actions || [];
  const card = el('div', { id: 'toast', role: 'status', 'data-over': '', class: (d.error ? 'error ' : '') + (actions.length ? 'actions ' : '') + (d.clickable ? 'clickable' : ''), 'aria-label': d.detail ? `${d.title}: ${d.detail}` : d.title },
    el('span', { class: 'mark', text: d.glyph || '' }),
    el('span', { class: 'what' }, el('span', { class: 'head', text: d.title || '' }), d.detail ? el('span', { class: 'detail', text: d.detail, title: d.detail }) : null),
    actions.length ? el('span', { class: 'rule' }) : null,
    ...actions.map((label, i) => el('button', { text: label, 'aria-label': label, onclick: ev => { ev.stopPropagation(); gone(d.id, null); send('toast', { a: 'action', id: d.id, i }); } })));
  card.addEventListener('click', () => { if (d.clickable) { gone(d.id, null); send('toast', { a: 'click', id: d.id }); } });
  document.body.append(card);
  place(card);
  current = { id: d.id, card, timer: 0 };
  const ms = (d.seconds || 3.5) * 1000;
  const start = () => { clearTimeout(current?.timer); if (current?.card === card) current.timer = setTimeout(() => gone(d.id, 'gone'), ms); };
  card.addEventListener('pointerenter', () => clearTimeout(current?.timer));
  card.addEventListener('pointerleave', start);
  start();
  // Rises like a bubble: up 12 px with a fade, a hair past its place, and settles.
  if (!root.classList.contains('reduced')) {
    card.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 187, easing: 'cubic-bezier(.215,.61,.355,1)' });
    card.animate([{ transform: 'translateY(12px)', easing: 'cubic-bezier(.2,.8,.2,1)' }, { transform: 'translateY(-1px)', offset: .65, easing: 'cubic-bezier(.4,0,.2,1)' }, { transform: 'none' }], { duration: 340 });
  }
  follow(360);
});

on('toast-hide', d => gone(d.id, null));

// The page's place moved (the window resized, a side panel opened): the notice stays at its corner.
new ResizeObserver(() => { if (current) { place(current.card); soon(); } }).observe($('#page'));
