// Vireo's parts, drawn from what the window describes (Ui.cs): the same pieces, names and measures as the WPF kit they
// replace (UiKit.cs, Themes/Theme.xaml). render(node, act) makes one; act(id, value) tells the window a control was used.

import { el } from './bridge.js';

/** What the kit tells whoever draws it: the interface reports its hit areas again when a short list opens or closes. */
export const hooks = { changed: () => {} };
const soon = () => hooks.changed();

const px = v => (typeof v === 'number' ? `${v}px` : v);
// The window's colour names, as in the native parts: "Accent" is the teal for words and glyphs (dark enough to read in
// the light look); fills ask for "AccentFill".
const colour = name => (name ? (name === 'Accent' ? 'var(--AccentTextColor)' : name === 'AccentFill' ? 'var(--AccentFillColor, var(--AccentColor))' : `var(--${name}Color)`) : null);
const reduced = () => document.documentElement.classList.contains('reduced');

/** What any part may carry: margin (m) and padding (p) as [top, right, bottom, left], how its kids line up across
 *  (align) and along (justify), where it sits in its parent (self), a size (w, h), a height it never passes (maxh), and
 *  wrapping (wrap). */
function box(e, n) {
  if (n.m) e.style.margin = n.m.map(px).join(' ');
  if (n.p) e.style.padding = n.p.map(px).join(' ');
  if (n.align) e.style.alignItems = n.align;
  if (n.self) e.style.alignSelf = n.self;
  if (n.maxh) { e.style.maxHeight = px(n.maxh); e.style.overflow = 'hidden'; }
  if (n.wrap) e.style.flexWrap = 'wrap';
  if (n.justify) e.style.justifyContent = n.justify;
  if (n.w) { e.style.width = px(n.w); e.style.flex = 'none'; }
  if (n.maxw) e.style.maxWidth = px(n.maxw);
  if (n.hover) e.title = n.hover;
  if (n.h) e.style.height = px(n.h);
  if (n.key) e.dataset.key = n.key;
  if (n.fs) e.style.fontSize = px(n.fs);
  if (n.radius && n.k !== 'frame') e.style.borderRadius = px(n.radius);
  if (n.class) e.classList.add(...n.class.split(' '));
  if (n.clamp) { e.style.display = '-webkit-box'; e.style.webkitBoxOrient = 'vertical'; e.style.webkitLineClamp = String(n.clamp); e.style.overflow = 'hidden'; }
  return e;
}

/** Text: size, weight, colour, mono, wrapped unless told, line height, cut with … when told. */
function text(n) {
  const e = el('div', { class: 'k-text' + (n.nowrap ? ' nowrap' : '') + (n.trim ? ' trim' : ''), text: n.text ?? '' });
  e.style.font = `${n.weight || 400} ${n.size || 13}px${n.lh ? `/${n.lh}px` : ''} var(${n.mono ? '--mono' : '--ui'})`;
  if (n.color) e.style.color = colour(n.color);
  if (n.tabular) e.style.fontVariantNumeric = 'tabular-nums';
  return e;
}

/** One 4 px bar: the first part (teal), then the second (the same teal, lighter), 1 px apart, rounded at its ends. */
function split(n) {
  const a = Math.max(n.a || 0, 0.0001), b = Math.max(n.b || 0, 0.0001);
  const bar = el('div', { class: 'k-split', style: n.dim ? 'opacity:.3' : null },
    el('span', { class: 'k-split-a', style: `flex:${a} 1 0;margin-right:${n.b > 0 ? 1 : 0}px;border-radius:${n.b > 0 ? '2px 0 0 2px' : '2px'}` }),
    el('span', { class: 'k-split-b', style: `flex:${b} 1 0;margin-left:${n.a > 0 ? 1 : 0}px` }));
  return bar;
}

/** A blocked address with its share of the total behind it: the site's own name in full (medium), the rest before it. */
function share(n) {
  return el('div', { class: 'k-share' },
    el('span', { class: 'k-share-bar' + (n.share >= 1 ? ' full' : ''), style: `width:${(n.share * 100).toFixed(3)}%;opacity:${n.light ? .2 : .14}` }),
    el('span', { class: 'k-share-words' }, n.sub ? el('span', { class: 'k-share-sub', text: n.sub }) : null, el('span', { class: 'k-share-site', text: n.site || '' })),
    el('span', { class: 'k-share-n', text: n.count || '' }));
}

function button(n, act) {
  return el('button', {
    class: `pbtn ${n.style || 'secondary'}`, text: n.text || '', disabled: n.disabled || null, 'data-id': n.id,
    'aria-label': n.hint || n.text || '', 'data-tip-text': n.hint || null, 'data-tip': n.hint ? 'kit' : null,
    onclick: ev => { ev.stopPropagation(); act(n.id, true); },
  });
}

function iconButton(n, act) {
  const b = el('button', { class: 'icon', text: n.text || '', 'aria-label': n.hint || '', 'data-tip-text': n.hint || null, 'data-tip': n.hint ? 'kit' : null,
    onclick: ev => { ev.stopPropagation(); act(n.id, true); } });
  if (n.size) Object.assign(b.style, { width: px(n.size), height: px(n.size) });
  if (n.gsize) b.style.fontSize = px(n.gsize);
  return b;
}

function switchOf(n, act) {
  const sw = el('button', { class: 'switch' + (n.on ? ' on' : ''), role: 'switch', 'aria-checked': String(!!n.on), 'aria-label': n.label || null, 'data-id': n.id, onclick: ev => {
    ev.stopPropagation();
    const v = !sw.classList.contains('on');
    sw.classList.toggle('on', v);
    sw.setAttribute('aria-checked', String(v));
    act(n.id, v);
  } }, el('span', { class: 'knob' }));
  return sw;
}

/** A short list (the old context menu's look) under a rectangle or at a point; ticked: the one to mark (-1: none). */
export function showList(options, ticked, at, pick) {
  closeList();
  const list = el('div', { class: 'k-list', role: ticked >= 0 ? 'listbox' : 'menu', 'data-over': '' },
    el('div', { class: 'rows' }, ...options.map((o, i) => el('div', {
      class: 'item', role: ticked >= 0 ? 'option' : 'menuitem', 'aria-selected': ticked >= 0 ? String(i === ticked) : null, tabindex: '-1',
      onclick: e2 => { e2.stopPropagation(); closeList(); pick(i); },
    }, el('span', { class: 'ic', text: i === ticked ? '\uE73E' : '' }), el('span', { class: 'label', text: o })))));
  (document.getElementById('layer') || document.body).append(list);
  const w = list.offsetWidth, h = list.offsetHeight;
  const left = Math.min(at.left, innerWidth - w - 6);
  let top = at.bottom + 2;
  if (top + h > innerHeight - 6) top = Math.max(6, at.top - h - 2);
  Object.assign(list.style, { left: `${Math.max(6, left)}px`, top: `${top}px` });
  if (!reduced()) list.animate([{ opacity: 0, transform: 'scale(.96)' }, { opacity: 1, transform: 'none' }], { duration: 150, easing: 'cubic-bezier(.215,.61,.355,1)' });
  openList = list;
  soon();
}

/** The current choice with a chevron; a click opens the short list under it (the old context look), the chosen one ticked. */
function choice(n, act) {
  let at = n.value || 0;
  const label = el('span', { class: 'k-choice-label', text: n.options?.[at] ?? '' });
  const b = el('button', { class: 'pbtn ghost k-choice', 'data-id': n.id, 'aria-haspopup': 'listbox' }, label, el('span', { class: 'glyph k-chev', text: '\uE70D' }));
  b.addEventListener('click', ev => {
    ev.stopPropagation();
    showList(n.options || [], at, b.getBoundingClientRect(), i => { if (i === at) return; at = i; label.textContent = n.options[i]; act(n.id, i); });
  });
  return b;
}

/** A button that opens a short list of things to do. */
function menuButton(n, act) {
  // With a glyph: an icon button (as iconbtn) that opens the list.
  const b = n.glyph
    ? el('button', { class: 'icon', text: n.glyph, 'data-id': n.id, 'aria-haspopup': 'menu', 'aria-label': n.hint || '', 'data-tip': n.hint ? 'kit' : null, 'data-tip-text': n.hint || null })
    : el('button', { class: `pbtn ${n.style || 'secondary'}`, text: n.text || '', 'data-id': n.id, 'aria-haspopup': 'menu', 'data-tip': n.hint ? 'kit' : null, 'data-tip-text': n.hint || null });
  if (n.glyph && n.size) Object.assign(b.style, { width: px(n.size), height: px(n.size) });
  if (n.glyph && n.gsize) b.style.fontSize = px(n.gsize);
  b.addEventListener('click', ev => { ev.stopPropagation(); showList(n.options || [], -1, b.getBoundingClientRect(), i => act(n.id, i)); });
  return b;
}

/** Site pictures by key, sent with what uses them. */
export const icons = new Map();

/** The Signal search field: every change goes to the window as it is typed. */
function search(n, act) {
  const i = el('input', { class: 'k-search-input', type: 'text', value: n.value ?? '', placeholder: n.placeholder || '', 'aria-label': n.placeholder || 'Search', spellcheck: 'false', 'data-id': n.id });
  i.addEventListener('input', () => act(n.id, i.value));
  const f = el('label', { class: 'k-search' }, el('span', { class: 'glyph k-search-glass', text: '\uE721' }), i);
  if (n.focus) requestAnimationFrame(() => i.focus({ preventScroll: true }));
  return f;
}

/** A page in a list: its picture, title and line, a time, a remove button on hover; click opens, right-click offers more. */
function entry(n, act) {
  const src = n.icon ? icons.get(n.icon) : null;
  const mark = el('span', { class: 'k-entry-mark' }, src ? el('img', { src, alt: '' }) : el('span', { class: 'glyph', text: '\uE774' }));
  const row = el('div', { class: 'k-entry', role: 'link', tabindex: '-1', 'data-id': n.id, 'data-tip': 'kit', 'data-tip-text': n.tip || null },
    mark,
    el('div', { class: 'k-entry-words' }, el('div', { class: 'k-entry-title', text: n.title || '' }), el('div', { class: 'k-entry-sub', text: n.sub || '' })),
    n.time ? el('span', { class: 'k-entry-time', text: n.time }) : null,
    n.remove ? el('button', { class: 'icon k-entry-x', text: '\uE711', 'aria-label': n.removeHint || 'Remove', 'data-tip': 'kit', 'data-tip-text': n.removeHint || 'Remove',
      onclick: ev => { ev.stopPropagation(); act(n.remove, true); } }) : null);
  row.addEventListener('click', () => act(n.id, true));
  row.addEventListener('keydown', ev => { if (ev.key === 'Enter') act(n.id, true); });
  if (n.menu?.length) row.addEventListener('contextmenu', ev => {
    ev.preventDefault();
    ev.stopPropagation();
    showList(n.menu, -1, { left: ev.clientX, top: ev.clientY, bottom: ev.clientY }, i => act(n.menuId, i));
  });
  return row;
}
let openList = null;
function closeList() { if (!openList) return; openList.remove(); openList = null; soon(); }
addEventListener('pointerdown', ev => { if (openList && !ev.target.closest('.k-list')) closeList(); }, true);
addEventListener('keydown', ev => { if (openList && ev.key === 'Escape') { ev.preventDefault(); closeList(); } }, true);

/** Choices in a sunken strip; each takes a share of the width by its label's length. */
function segmented(n, act) {
  let at = n.value || 0;
  const segs = (n.options || []).map((o, i) => el('button', {
    class: 'k-seg' + (i === at ? ' on' : ''), text: o, role: 'radio', 'aria-checked': String(i === at), style: `flex:${o.length + 5} 1 0`,
    onclick: ev => { ev.stopPropagation(); if (i === at) return; segs[at].classList.remove('on'); segs[at].setAttribute('aria-checked', 'false'); at = i; segs[i].classList.add('on'); segs[i].setAttribute('aria-checked', 'true'); act(n.id, i); },
  }));
  return el('div', { class: 'k-track', role: 'radiogroup', 'data-id': n.id }, ...segs);
}

/** Choices with a line each saying what they are; the picked one ringed, with a filled dot. Arrow keys move the pick. */
function picks(n, act) {
  let at = n.value || 0;
  const items = (n.options || []).map((o, i) => el('button', {
    class: 'k-pick' + (i === at ? ' on' : ''), role: 'radio', 'aria-checked': String(i === at), tabindex: i === at ? '0' : '-1',
    onclick: ev => { ev.stopPropagation(); choose(i); },
  }, el('span', { class: 'k-pick-dot', 'aria-hidden': 'true' }), el('span', { class: 'k-pick-text' }, el('span', { class: 'k-pick-t', text: o.t || '' }), el('span', { class: 'k-pick-a', text: o.a || '' }))));
  function choose(i) {
    if (i === at) return;
    items[at].classList.remove('on'); items[at].setAttribute('aria-checked', 'false'); items[at].tabIndex = -1;
    at = i; items[i].classList.add('on'); items[i].setAttribute('aria-checked', 'true'); items[i].tabIndex = 0;
    act(n.id, i);
  }
  const list = el('div', { class: 'k-picks', role: 'radiogroup', 'data-id': n.id }, ...items);
  list.addEventListener('keydown', ev => {
    const d = ev.key === 'ArrowDown' || ev.key === 'ArrowRight' ? 1 : ev.key === 'ArrowUp' || ev.key === 'ArrowLeft' ? -1 : 0;
    if (!d) return;
    ev.preventDefault();
    const i = (at + d + items.length) % items.length;
    choose(i); items[i].focus();
  });
  return list;
}

function stepper(n, act) {
  let v = n.value;
  const shown = el('span', { class: 'k-step-value', text: n.texts?.[v] ?? String(v) });
  const make = (glyph, d, name) => el('button', { class: 'icon k-step', text: glyph, 'aria-label': name, onclick: ev => {
    ev.stopPropagation();
    const next = Math.min(n.max, Math.max(n.min, v + d * n.step));
    if (next === v) return;
    v = next;
    shown.textContent = n.texts?.[v] ?? String(v);
    act(n.id, d);
  } });
  return el('div', { class: 'k-stepper', 'data-id': n.id }, make('', -1, 'Less'), shown, make('', 1, 'More'));
}

function input(n, act) {
  const i = el('input', { class: 'k-input', type: 'text', value: n.value ?? '', maxlength: n.max || 200, placeholder: n.placeholder || null, 'aria-label': n.label || n.placeholder || '', spellcheck: 'false', 'data-id': n.id });
  let sent = i.value;
  const done = () => { if (i.value === sent) return; sent = i.value; act(n.id, i.value); };
  i.addEventListener('keydown', ev => { if (ev.key === 'Enter') { ev.preventDefault(); sent = null; done(); if (n.enter) act(n.enter, i.value); } });
  i.addEventListener('blur', done);
  // Told to: it has the keyboard at once, its words selected to type over (naming something just made).
  if (n.focus) requestAnimationFrame(() => { i.focus({ preventScroll: true }); i.select(); });
  return i;
}

function swatches(n, act) {
  const row = el('div', { class: 'k-swatches', role: 'radiogroup', 'aria-label': 'Colour', 'data-id': n.id });
  for (const c of n.colors || []) {
    const dot = el('button', { class: 'k-dot' + (c === n.value ? ' on' : ''), style: `background:${c}`, role: 'radio', 'aria-checked': String(c === n.value), 'aria-label': `Colour ${c}`, 'data-tip': 'kit', 'data-tip-text': 'Colour',
      onclick: ev => { ev.stopPropagation(); for (const d of row.children) { d.classList.remove('on'); d.setAttribute('aria-checked', 'false'); } dot.classList.add('on'); dot.setAttribute('aria-checked', 'true'); act(n.id, c); } });
    row.append(dot);
  }
  return row;
}

/** A card: its rows one tone up (Surface2), 2 apart, 12 px corners at the ends and 4 inside. */
function card(n, act) {
  const kids = n.kids || [];
  return el('div', { class: 'k-card' }, ...kids.map((k, i) => {
    const top = i === 0 ? 12 : 4, bottom = i === kids.length - 1 ? 12 : 4;
    return el('div', { class: 'k-card-row', style: `border-radius:${top}px ${top}px ${bottom}px ${bottom}px;margin-top:${i ? 2 : 0}px` }, render(k, act));
  }));
}

function labelled(cls, n, act) {
  return el('div', { class: cls },
    el('div', { class: 'k-words' }, el('div', { class: 'k-label', text: n.label || '' }), n.hint ? el('div', { class: 'k-hint', text: n.hint }) : null),
    ...(n.kids || []).map(k => render(k.label || !n.label ? k : { ...k, label: n.label }, act)));
}

/** A tick box: checking fills it like a drop landing (from 30%, a hair past full, settled) and the tick appears. */
function check(n, act) {
  const box = el('span', { class: 'k-box' }, el('span', { class: 'k-drop' }), el('span', { class: 'glyph k-tick', text: '' }));
  const c = el('button', { class: 'k-check' + (n.on ? ' on' : ''), role: 'checkbox', 'aria-checked': String(!!n.on), disabled: n.disabled || null, 'data-id': n.id,
    onclick: ev => {
      ev.stopPropagation();
      const v = !c.classList.contains('on');
      c.classList.toggle('on', v);
      c.setAttribute('aria-checked', String(v));
      if (v && !reduced()) box.firstChild.animate([{ transform: 'scale(.3)' }, { transform: 'scale(1.04)', offset: .6 }, { transform: 'none' }], { duration: 260, easing: 'cubic-bezier(.2,.8,.2,1)' });
      act(n.id, v);
    } }, box, el('span', { class: 'k-check-text', text: n.text || '' }));
  return c;
}

/** A paragraph in parts: bold ones semibold, code in the mono face a point smaller. */
function rich(n) {
  const e = el('div', { class: 'k-text' }, ...(n.spans || []).map(x => {
    const s = el('span', { text: x.t || '' });
    if (x.b) s.style.fontWeight = '600';
    if (x.c) s.style.font = `${x.b ? 600 : 400} ${(n.size || 13) - 1}px var(--mono)`;
    return s;
  }));
  e.style.font = `400 ${n.size || 13}px/${n.lh || 19}px var(--ui)`;
  if (n.color) e.style.color = colour(n.color);
  return e;
}

/** Parts folded to a height, and the link that unfolds them (semibold, the accent, 10 px above). */
function fold(n, act) {
  const inner = el('div', { class: 'k-fold', style: `max-height:${n.fold}px` }, ...(n.kids || []).map(k => render(k, act)));
  const link = el('button', { class: 'k-fold-link', text: n.more || 'More', 'aria-expanded': 'false', onclick: ev => {
    ev.stopPropagation();
    const open = inner.style.maxHeight === 'none';
    inner.style.maxHeight = open ? `${n.fold}px` : 'none';
    link.textContent = open ? n.more : n.less;
    link.setAttribute('aria-expanded', String(!open));
    soon();
  } });
  return el('div', { class: 'k-stack' }, inner, link);
}

/** Parts with a module of their own (the Downloads list), by kind. */
export const custom = {};

export function render(n, act) {
  if (!n) return null;
  let e;
  switch (n.k) {
    case 'text': e = text(n); break;
    case 'glyph': e = el('span', { class: 'glyph k-glyph', text: n.text || '', style: `font-size:${n.size || 14}px;color:${colour(n.color || 'Text2')}` }); break;
    case 'stack': {
      e = el('div', { class: 'k-stack' + (n.dir === 'h' ? ' h' : '') }, ...(n.kids || []).map(k => render(k, act)));
      if (n.gap) e.style.gap = px(n.gap);
      break;
    }
    case 'cols': e = el('div', { class: 'k-cols', style: `grid-template-columns:${n.cols}` }, ...(n.kids || []).map(k => render(k, act))); break;
    case 'scroll': e = el('div', { class: 'k-scroll', 'data-list': n.list ? '' : null }, ...(n.kids || []).map(k => render(k, act))); break;
    case 'card': e = card(n, act); break;
    case 'row': e = labelled('k-row', n, act); break;
    case 'block': e = labelled('k-block', n, act); break;
    case 'rule': e = el('div', { class: 'k-rule', style: n.left ? `margin-left:${n.left}px` : null }); break;
    case 'empty': e = el('div', { class: 'sp-empty' }, el('span', { class: 'glyph sp-empty-ic', text: n.icon || '' }), el('div', { class: 'sp-empty-title', text: n.title || '' }), el('div', { class: 'sp-empty-hint', text: n.hint || '' })); break;
    case 'switch': e = switchOf(n, act); break;
    case 'slot': e = el('div', { class: 'k-slot', 'data-slot': n.name }, ...(n.kids || []).map(k => render(k, act))); break;
    case 'search': e = search(n, act); break;
    case 'menubtn': e = menuButton(n, act); break;
    case 'entry': e = entry(n, act); break;
    case 'split': e = split(n); break;
    case 'bar': e = el('div', { class: 'k-bar' }, el('span', { class: 'k-bar-fill', style: `width:${(Math.max(0, n.share) * 100).toFixed(2)}%;background:${n.tone === 'Accent' ? 'var(--AccentFillColor, var(--AccentColor))' : colour(n.tone)}` })); break;
    case 'runs': {
      e = el('div', { class: 'k-text nowrap trim' }, ...(n.runs || []).map(r => el('span', { text: r.t, style: r.c ? `color:${colour(r.c)}` : null })));
      e.style.font = `400 ${n.size || 12}px var(${n.mono ? '--mono' : '--ui'})`;
      break;
    }
    case 'thumb': {
      e = el('div', { class: 'k-thumb', style: `width:${n.tw}px;height:${n.th}px` }, el('span', { class: 'glyph k-thumb-ic', text: n.glyph || '' }));
      if (n.src) {
        const img = el('img', { alt: '', referrerpolicy: 'no-referrer' });
        img.addEventListener('error', () => img.remove());
        img.src = n.src;
        e.append(img);
      }
      break;
    }
    case 'share': e = share(n); break;
    case 'rich': e = rich(n); break;
    case 'fold': e = fold(n, act); break;
    case 'check': e = check(n, act); break;
    case 'frame': {
      e = el('div', { class: 'k-frame' }, ...(n.kids || []).map(k => render(k, act)));
      if (n.line) { e.style.borderStyle = 'solid'; e.style.borderColor = colour(n.line); e.style.borderWidth = n.edge.map(px).join(' '); }
      if (n.radius) e.style.borderRadius = px(n.radius);
      if (n.fill) e.style.background = colour(n.fill);
      break;
    }
    case 'button': e = button(n, act); break;
    case 'iconbtn': e = iconButton(n, act); break;
    case 'choice': e = choice(n, act); break;
    case 'segmented': e = segmented(n, act); break;
    case 'picks': e = picks(n, act); break;
    case 'stepper': e = stepper(n, act); break;
    case 'input': e = input(n, act); break;
    case 'swatches': e = swatches(n, act); break;
    case 'badge': e = el('span', { class: 'k-badge', text: (n.letter || '?').slice(0, 1).toUpperCase(),
      style: `width:${n.size}px;height:${n.size}px;border-radius:${n.size / 2}px;background:${n.color};font-size:${n.size * 0.45}px` }); break;
    case 'img': e = el('img', { class: 'k-img', src: n.src, alt: '', style: `width:${n.size}px;height:${n.size}px;border-radius:${n.radius || 0}px` }); break;
    case 'tile': e = el('span', { class: 'k-tile', text: (n.letter || '?').slice(0, 1).toUpperCase(),
      style: `width:${n.size}px;height:${n.size}px;border-radius:${n.size / 4}px;font-size:${n.size * 0.55}px;background:hsl(${n.hue} 45% 42%)` }); break;
    case 'typebadge': e = el('span', { class: 'k-typebadge', text: n.text || '', style: `width:${n.size}px;height:${n.size}px;color:${colour(n.color || 'Text2')};font-size:${(n.text || '').length > 3 ? 9 : 10}px` }); break;
    default:
      if (!custom[n.k]) return null;
      e = custom[n.k](n, act);
  }
  return box(e, n);
}
