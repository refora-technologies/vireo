// A browser window's interface (and an installed app's, which is the same window with less in it). The window sends its
// look, its state, its tabs and the shown page's state; this puts them on screen and tells the window what was done.

import { send, on, $, $$, el } from './bridge.js';
import { report, soon, follow } from './layout.js';
import * as tabs from './tabs.js';
import * as sideList from './side.js';
import * as toolbar from './toolbar.js';
import * as menu from './menu.js';
import './toast.js';
import './zoomnote.js';
import './find.js';
import './card.js';
import './palette.js';
import './panel.js';
import './downloads.js';
import './overview.js';

const root = document.documentElement;
const bar = $('#bar');
const strip = $('#tabs');
let win = { side: 'top' };

// ---- The look: the palette's colours, light or dark, Mica, reduced motion, a private window ----

on('theme', d => {
  for (const [k, v] of Object.entries(d.vars || {})) {
    // Only the palette's own names and plain colours: nothing the window sends can reach anything else.
    if (/^--[A-Za-z0-9]+$/.test(k) && /^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$/.test(v)) root.style.setProperty(k, v);
  }
  root.classList.toggle('light', !!d.light);
  root.classList.toggle('mica', !!d.mica);
  root.classList.toggle('reduced', !!d.reduced);
  soon();
});

// ---- The window: maximized or not, in front or not, full screen, where the tabs sit, an app's window ----

on('window', d => {
  win = { ...win, ...d };
  root.classList.toggle('maximized', !!win.maximized);
  root.classList.toggle('inactive', win.active === false);
  root.classList.toggle('private', !!win.private);
  root.classList.toggle('app', !!win.app);
  const max = $('#max');
  max.textContent = win.fullscreen ? '' : win.maximized ? '' : '';
  max.setAttribute('aria-label', win.fullscreen ? 'Exit full screen' : win.maximized ? 'Restore' : 'Maximize');
  arrange(win.app ? 'app' : win.side || 'top', !!win.compact);
  sideList.width(win.sideWidth);
  sideList.arranged();
  $('#bookmarks-bar').hidden = !win.bookmarksBar || !!win.app;
  fullscreen(win.fullscreen || '', !!win.barHidden);
  soon();
});

/** The tab strip goes where the person chose: on top (its own row), below the page, or beside it. */
function arrange(side, compact) {
  const was = root.dataset.side;
  const same = was === side;
  if (!same) sideList.setFolded(false, false); // it goes somewhere else: whatever moved there has ended
  root.classList.remove('tabs-top', 'tabs-bottom', 'tabs-left', 'tabs-right', 'tabs-side', 'tabs-app');
  root.classList.add(`tabs-${side}`);
  if (side === 'left' || side === 'right') root.classList.add('tabs-side');
  root.dataset.side = side;
  const row = $('#tabrow'), toolbarEl = $('#toolbar'), captions = $('#captions');
  // Only what is not there yet is moved (moved again, the row is laid out again and the address box loses the keyboard).
  const put = (parent, node, before = null) => { if (node.parentElement !== parent || node.nextSibling !== before) parent.insertBefore(node, before); };
  // With tabs on top the toolbar has its own row; anywhere else it moves up into the row with the window buttons.
  if (side === 'top') {
    put(row, strip, captions);
    put(bar, toolbarEl, $('#bookmarks-bar'));
  } else {
    put(row, toolbarEl, captions);
    if (side === 'bottom') put($('#bottom-tabs'), strip);
    else if (side === 'left' || side === 'right') put($('#side-list'), strip);
    else put($('#bottom-tabs'), strip); // an app's window shows no tabs (the strip waits, hidden)
  }
  strip.setAttribute('aria-orientation', side === 'left' || side === 'right' ? 'vertical' : 'horizontal');
  $('#bottom-tabs').hidden = side !== 'bottom';
  $('#side-tabs').hidden = !(side === 'left' || side === 'right');
  sideList.setFolded(compact && (side === 'left' || side === 'right'), same);
  $('#side-title').hidden = compact;
  $('#collapse').setAttribute('aria-label', compact ? 'Expand the tab panel' : 'Collapse the tab panel');
  if (was && was !== side && !root.classList.contains('reduced')) {
    // The moved parts fade in where they now are, as before.
    for (const e of [strip, toolbarEl]) e.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 260, easing: 'cubic-bezier(.215,.61,.355,1)' });
    if (side === 'left' || side === 'right')
      $('#side-tabs').animate([{ transform: `translateX(${side === 'left' ? -24 : 24}px)` }, { transform: 'none' }], { duration: 300, easing: 'cubic-bezier(.215,.61,.355,1)' });
  }
  tabs.relayout();
  follow(320);
}

// ---- The window buttons: Windows owns them (snap layouts open from Maximize), and the window acts on them; the pointer
// over them is passed on here, so they light up and press like any other button. ----
// In full screen there is no frame for Windows to own: the buttons in the bar that comes down are the interface's own.
for (const id of ['min', 'max', 'close']) $('#' + id).addEventListener('click', () => { if (root.classList.contains('fullscreen')) send('cmd', { id: `window-${id}` }); });

// ---- Full screen: the page fills the screen; at the top edge only a round X comes, which leaves it ----

let reveal = false;
let hideTimer = 0;
let pillTimer = 0;

function fullscreen(kind, barHidden) {
  const hidden = !!kind || barHidden;
  root.classList.toggle('fullscreen', !!kind);
  if (root.classList.contains('page-fullscreen') !== (kind === 'page')) setReveal(false, true);
  root.classList.toggle('page-fullscreen', kind === 'page');
  if (root.classList.contains('bar-hidden') !== hidden) {
    root.classList.toggle('bar-hidden', hidden);
    if (!hidden) setReveal(false, true);
  }
  // Going full screen shows the way out for a moment, as other browsers do.
  if (kind && root.dataset.full !== kind) { root.dataset.full = kind; pill(true); clearTimeout(pillTimer); pillTimer = setTimeout(() => { if (!reveal) pill(false); }, 2600); }
  if (!kind) { delete root.dataset.full; clearTimeout(pillTimer); pill(false); }
  follow(400);
}

/** Shows or hides what comes down from the top edge while the bar is hidden: in full screen (F11 or a page's own) only the
 *  round X that leaves it; with the auto-hiding bar, the whole bar, Close included. */
function setReveal(on, quiet) {
  clearTimeout(hideTimer);
  if (reveal === on) return;
  reveal = on;
  if (root.classList.contains('fullscreen')) pill(on);
  else {
    // The auto-hiding bar (not full screen) pushes the page down: the page goes down with it whole, its size unchanged
    // (its bottom passes the window's edge), and comes back up with it the same way. The page is never resized.
    const push = !root.classList.contains('fullscreen');
    root.style.setProperty('--bar-h', `${bar.offsetHeight}px`);
    if (on) {
      root.classList.add('bar-shown');
      bar.setAttribute('data-over', '');
      if (push) {
        const ms = tellPush(true);
        pushing = true;
        // The bar has arrived when its own slide ends (not a button's or a tab's inside it), or when its time is up.
        const settle = () => {
          clearTimeout(arriveTimer);
          bar.removeEventListener('transitionend', arrived);
          if (reveal && pushing) { root.classList.add('bar-pushed'); bar.removeAttribute('data-over'); soon(); }
        };
        const arrived = ev => { if (ev.target === bar && ev.propertyName === 'transform') settle(); };
        if (!ms) settle();
        else { bar.addEventListener('transitionend', arrived); arriveTimer = setTimeout(settle, ms + 60); }
      }
    } else {
      // Down: the page gives the room back with the bar. Still coming: the page goes back up from wherever it got to.
      if (root.classList.contains('bar-pushed')) tellPush(false);
      else if (pushing) tellPush(false, true);
      pushing = false;
      clearTimeout(arriveTimer);
      root.classList.remove('bar-pushed');
      bar.setAttribute('data-over', '');
      requestAnimationFrame(() => { if (!reveal) { root.classList.remove('bar-shown'); } });
      const gone = () => { if (!reveal) { bar.removeAttribute('data-over'); soon(); } };
      bar.addEventListener('transitionend', gone, { once: true });
      setTimeout(gone, 500);
    }
  }
  if (!quiet) send('reveal', { on });
  follow(400);
}

/** The page moves with the bar (the window moves its layer on the compositor, in step with the bar's own slide), so it is
 *  never under the bar; it keeps its size throughout. */
function tellPush(down, cancel) {
  const css = getComputedStyle(root);
  const reduced = root.classList.contains('reduced') || matchMedia('(prefers-reduced-motion: reduce)').matches;
  const ms = reduced ? 0 : parseFloat(css.getPropertyValue(down ? '--bar-slide' : '--bar-fold')) * 1000 || 0;
  const ease = (css.getPropertyValue(down ? '--out' : '--fold').match(/[\d.]+/g) || (down ? [.215, .61, .355, 1] : [.4, 0, 1, 1])).map(Number);
  send('push', { down, cancel: !!cancel, dy: bar.offsetHeight, ms, ease });
  return ms;
}
let pushing = false, arriveTimer = 0;

function pill(on) {
  const p = $('#exit-full');
  if (on) {
    p.hidden = false;
    requestAnimationFrame(() => requestAnimationFrame(() => p.classList.add('on')));
  } else if (!p.hidden) {
    p.classList.remove('on');
    const done = () => { if (!p.classList.contains('on')) p.hidden = true; soon(); };
    p.addEventListener('transitionend', done, { once: true });
    setTimeout(done, 400);
  }
  follow(400);
}
$('#exit-full').addEventListener('click', () => send('cmd', { id: 'exit-fullscreen' }));

/** The window saw the pointer reach the top edge (or Ctrl+L, or a menu key) while the bar is hidden. */
on('reveal', d => {
  if (!root.classList.contains('bar-hidden')) return;
  // In use (typing in the address box, a menu open): it stays. The window sees where the pointer really is, so whether the
  // pointer is over the bar is its call; and the box counts only while this page has the keyboard (the box stays the
  // focused element after a click in the page, which takes the keyboard). A "no" is said back, so both agree it is down.
  if (!d.on && inUse()) { send('reveal', { on: true }); return; }
  setReveal(!!d.on);
});
const inUse = () => menu.isOpen() || (document.hasFocus() && document.activeElement === $('#address'));

// The bar is folded by the window, which sees the pointer everywhere: over the bar's top strip (which drags the window, so
// Windows keeps the pointer there to itself) this page never sees it, and folding on its own would fold the bar under a
// pointer resting at the top, which the window would then bring back, again and again. Only the "Exit full screen" pill of
// a page's own full screen (which the window does not watch) goes back up here, a moment after the pointer leaves it.
const busy = () => menu.isOpen() || document.activeElement === $('#address') || bar.matches(':hover') || $('#exit-full').matches(':hover');
for (const e of [$('#exit-full')]) {
  e.addEventListener('pointerleave', () => {
    if (!reveal) return;
    clearTimeout(hideTimer);
    // The window decides sooner (it sees where the pointer is heading); this is the fallback.
    hideTimer = setTimeout(function check() { if (busy()) hideTimer = setTimeout(check, 300); else setReveal(false); }, 600);
  });
  e.addEventListener('pointerenter', () => clearTimeout(hideTimer));
}
$('#address').addEventListener('focus', () => { if (root.classList.contains('bar-hidden') && !root.classList.contains('page-fullscreen')) setReveal(true); });

// ---- Tabs, the toolbar, bookmarks, extensions ----

on('tabs', d => { tabs.show(d.list || [], d.groups || []); sideList.update(d.list || []); });
on('toolbar', d => toolbar.show(d));

on('bookmarks', d => {
  const host = $('#bookmarks-bar');
  host.replaceChildren(...(d.items || []).map(b => {
    const e = el('button', { class: 'mark' + (b.folder ? ' folder' : ''), 'data-tip-text': b.url || b.title || '', 'data-tip': 'mark', 'data-id': b.id },
      b.folder ? el('span', { class: 'glyph', text: '' })
        : b.icon ? el('img', { src: b.icon, alt: '', onerror() { this.replaceWith(el('span', { class: 'glyph', text: '' })); } })
        : el('span', { class: 'glyph', text: '' }),
      b.title ? el('span', { class: 'name', text: b.title }) : null);
    const where = ev => { const r = e.getBoundingClientRect(); return { x: r.left, y: r.bottom, ctrl: ev.ctrlKey, shift: ev.shiftKey }; };
    e.addEventListener('click', ev => send('bookmark', { a: b.folder ? 'folder' : 'open', id: b.id, ...where(ev) }));
    e.addEventListener('auxclick', ev => { if (ev.button === 1) { ev.preventDefault(); send('bookmark', { a: 'open', id: b.id, newTab: true }); } });
    e.addEventListener('mousedown', ev => { if (ev.button === 1) ev.preventDefault(); });
    e.addEventListener('contextmenu', ev => { ev.preventDefault(); send('bookmark', { a: 'menu', id: b.id, x: ev.clientX, y: ev.clientY }); });
    return e;
  }));
  soon();
});

on('extensions', d => {
  $('#extensions').replaceChildren(...(d.items || []).map(x => {
    const b = el('button', { class: 'icon', 'aria-label': x.title || 'Extension', 'data-tip-text': x.title || '', 'data-tip': 'ext' },
      x.icon ? el('img', { src: x.icon, alt: '' }) : el('span', { class: 'tile', text: x.letter || '?', style: `background: hsl(${x.hue | 0} 45% 42%)` }),
      x.badge ? el('span', { class: 'badge', text: String(x.badge).slice(0, 4) }) : null);
    b.addEventListener('click', () => { const r = b.getBoundingClientRect(); send('extension', { a: 'open', id: x.id, x: r.left, y: r.bottom, w: r.width }); });
    b.addEventListener('contextmenu', ev => { ev.preventDefault(); send('extension', { a: 'menu', id: x.id, x: ev.clientX, y: ev.clientY }); });
    return b;
  }));
  soon();
});

// ---- Editing in the address box: the window keeps the clipboard (the interface cannot reach it) ----

on('edit', d => {
  const a = $('#address');
  a.focus();
  if (d.a === 'insert' || d.a === 'delete') {
    const text = d.a === 'insert' ? String(d.text ?? '').replace(/[\r\n]+/g, ' ') : '';
    a.setRangeText(text, a.selectionStart, a.selectionEnd, 'end');
    a.dispatchEvent(new Event('input'));
  } else if (d.a === 'select-all') a.select();
});
// Esc that nothing in the interface used (no menu, card, box or bar open) is the window's: it closes what Vireo still
// draws itself over the page (All tabs, a side panel), or stops a loading page.
addEventListener('keydown', ev => {
  if (ev.key === 'Escape' && !ev.defaultPrevented && !ev.repeat) send('key', { k: 'Escape' });
});
// Nothing else in the interface has a context menu of its own.
addEventListener('contextmenu', ev => ev.preventDefault());
// Files and links dropped on the interface go to the window (which opens them), never to the interface itself.
addEventListener('dragover', ev => ev.preventDefault());
addEventListener('drop', ev => ev.preventDefault());

// ---- Tooltips: after a short rest on a button; the window sends the words and the keys ----

let tips = {};
let tipFor = null;
let tipTimer = 0;
const tip = $('#tip');
on('drawer', d => {
  const w = Number(d?.width);
  if (Number.isFinite(w) && w > 0) root.style.setProperty('--drawer-w', `${Math.round(w)}px`);
  root.classList.toggle('drawer-open', !!d?.open);
  report();
});

on('tips', d => { tips = d || {}; });
document.addEventListener('pointerover', ev => {
  const t = ev.target.closest?.('[data-tip]');
  if (t === tipFor) return;
  hideTip();
  tipFor = t;
  if (t) tipTimer = setTimeout(() => showTip(t), tip.classList.contains('was') ? 80 : 550);
});
document.addEventListener('pointerdown', () => hideTip(true), true);
addEventListener('blur', () => hideTip(true));

function showTip(t) {
  if (!t.isConnected || (menu.isOpen() && !t.closest('.menu'))) return;
  const info = t.dataset.tipText ? { label: t.dataset.tipText } : tips[t.dataset.tip] || {};
  const label = info.label || t.getAttribute('aria-label') || '';
  if (!label) return;
  tip.replaceChildren(document.createTextNode(label), info.key ? el('kbd', { text: info.key }) : '');
  tip.hidden = false;
  tip.setAttribute('data-over', '');
  const r = t.getBoundingClientRect(), w = tip.offsetWidth, h = tip.offsetHeight;
  let x = r.left + r.width / 2 - w / 2, y = r.bottom + 6;
  if (y + h > innerHeight - 4) y = r.top - h - 6;
  x = Math.max(4, Math.min(x, innerWidth - w - 4));
  Object.assign(tip.style, { left: `${x}px`, top: `${y}px` });
  requestAnimationFrame(() => tip.classList.add('on', 'was'));
  soon();
}

function hideTip(forget) {
  clearTimeout(tipTimer);
  tipFor = null;
  if (forget) tip.classList.remove('was');
  if (tip.hidden) return;
  tip.classList.remove('on');
  tip.hidden = true;
  tip.removeAttribute('data-over');
  setTimeout(() => { if (!tipFor) tip.classList.remove('was'); }, 600);
  soon();
}

// ---- Ready: the window shows itself once the interface has drawn ----

document.fonts.ready.then(() => {
  requestAnimationFrame(() => {
    report();
    send('ready', { dpr: devicePixelRatio });
  });
});
