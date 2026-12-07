// After a zoom, a small note at the page's top right says the size, with Reset; it goes by itself (1.8 s, longer while the
// pointer is on it). As the old note: Surface1, a Line2 edge, 10 px corners, 12 6 6 6 inside, 16 px from the page's right
// and 8 px from its top; the zoom glyph, the figure in 13 px mono, and a Reset button.

import { send, on, $, el } from './bridge.js';
import { soon, follow } from './layout.js';

let note = null;
let timer = 0;

function place() {
  if (!note) return;
  const page = $('#page').getBoundingClientRect();
  note.style.top = `${page.top + 8}px`;
  note.style.left = `${page.right - 16 - note.offsetWidth}px`;
}

function hide(tell) {
  clearTimeout(timer);
  if (!note) return;
  const n = note;
  note = null;
  const done = () => { n.remove(); soon(); };
  if (document.documentElement.classList.contains('reduced')) done();
  else n.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 150, easing: 'cubic-bezier(.55,.055,.675,.19)', fill: 'forwards' }).finished.then(done, done);
  if (tell) send('zoom-note', { a: 'gone' });
}

function later() { clearTimeout(timer); timer = setTimeout(() => hide(true), 1800); }

on('zoom-note', d => {
  if (d.hide) { hide(false); return; }
  if (note) {
    note.querySelector('.zfigure').textContent = d.text;
    for (const a of note.getAnimations()) a.cancel(); // zoomed again while it was fading: it stays, fully shown
  } else {
    note = el('div', { id: 'zoom-note', 'data-over': '', role: 'status', 'aria-label': 'Zoom' },
      el('span', { class: 'zglyph', text: '\uE71E' }),
      el('span', { class: 'zfigure', text: d.text }),
      el('button', { class: 'secondary', text: 'Reset', onclick: () => send('zoom-note', { a: 'reset' }) }));
    note.addEventListener('pointerenter', () => clearTimeout(timer));
    note.addEventListener('pointerleave', later);
    document.body.append(note);
    place();
    // Surface tension out of its top-right corner (instant when reduced).
    if (!document.documentElement.classList.contains('reduced')) {
      note.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 120, easing: 'cubic-bezier(.215,.61,.355,1)' });
      note.animate([{ transform: 'scale(.96)', easing: 'cubic-bezier(.2,.8,.2,1)' }, { transform: 'scale(1.02)', offset: .62, easing: 'cubic-bezier(.4,0,.2,1)' }, { transform: 'none' }], { duration: 240 });
    }
    follow(260);
  }
  place();
  later();
});

new ResizeObserver(() => { place(); soon(); }).observe($('#page'));
