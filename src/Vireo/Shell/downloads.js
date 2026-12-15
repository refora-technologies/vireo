// The Downloads panel's body (inside the side panel, panel.js). The same design as the tray window's list
// (Controls/DownloadList.cs), and the same words: both draw the rows of Downloads/DownloadView.cs.
//
// From the top: the speed of everything at once (only while something downloads: the figure, how many, when all will be
// done, the last minute), the field to paste a link, then the list: a note after a restart, Now (running, waiting, paused,
// failed), then the days. A finished file opens with a click; its folder and More show when the pointer is on it; a
// right-click (or the menu key) has everything. The window sends the whole list once and then only what changed ('dl');
// what is done here goes back as 'dl' { a, ... }.

import { send, on, el } from './bridge.js';
import { soon } from './layout.js';
import { custom } from './kit.js';

const reduced = () => document.documentElement.classList.contains('reduced');
const icons = new Map(); // an icon key (".zip", or a program's path) -> its picture, kept while the interface runs
let view = null; // the open panel's parts

const G = { pause: '', play: '', close: '', folder: '', more: '', link: '', warn: '', down: '' };

function iconButton(glyph, tip, onclick, cls = '') {
  return el('button', { class: 'icon dl-ib ' + cls, text: glyph, 'aria-label': tip, 'data-tip': 'kit', 'data-tip-text': tip,
    onclick: ev => { ev.stopPropagation(); onclick(ev); } });
}
const act = (a, key, more = {}) => send('dl', { a, key, ...more });

/** The top while something downloads: the speed, how many and when all are done; the last minute under it. */
function summary() {
  const num = el('span', { class: 'dl-num' });
  const unit = el('span', { class: 'dl-unit' });
  const count = el('div', { class: 'dl-count' });
  const done = el('div', { class: 'dl-done' });
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.classList.add('dl-graph');
  svg.setAttribute('preserveAspectRatio', 'none');
  const box = el('div', { class: 'dl-now gone', 'aria-live': 'polite' }, el('div', { class: 'dl-now-top' }, el('div', {}, num, unit), el('div', { class: 'dl-side' }, count, done)), svg);
  return { el: box, num, unit, count, done, svg, shown: false };
}

/**
 * The last minute's speed: a soft line with a fading fill. Its top is a round figure above the peak (1, 2, 2.5 or 5 times
 * ten to a power), so the line rises and falls instead of lying flat along the top.
 */
function drawGraph(svg, values) {
  const w = Math.max(100, svg.clientWidth || 340), h = 32, n = 60;
  svg.setAttribute('viewBox', `0 0 ${w} ${h}`);
  const base = `<line x1="0" y1="${h - 0.5}" x2="${w}" y2="${h - 0.5}" stroke="var(--Line2Color)" stroke-width="1"/>`;
  const vals = values.slice(-n);
  if (vals.length < 2) { svg.innerHTML = base; return; }
  const peak = Math.max(1, ...vals) * 1.25;
  const pow = 10 ** Math.floor(Math.log10(peak));
  const top = [1, 2, 2.5, 5, 10].map(m => m * pow).find(c => c >= peak);
  const pts = vals.map((v, i) => [w - (vals.length - 1 - i) * w / (n - 1), h - 2 - v / top * (h - 4)]);
  let line = `M${pts[0][0].toFixed(1)},${pts[0][1].toFixed(1)}`;
  for (let i = 1; i < pts.length; i++) {
    const [a, b] = [pts[i - 1], pts[i]];
    const mid = ((a[0] + b[0]) / 2).toFixed(1);
    line += ` C${mid},${a[1].toFixed(1)} ${mid},${b[1].toFixed(1)} ${b[0].toFixed(1)},${b[1].toFixed(1)}`;
  }
  svg.innerHTML = `<defs><linearGradient id="dlfill" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--dl-line)" stop-opacity=".18"/><stop offset="1" stop-color="var(--dl-line)" stop-opacity="0"/></linearGradient></defs>`
    + base + `<path d="${line} L${w},${h} L${pts[0][0].toFixed(1)},${h} Z" fill="url(#dlfill)"/>`
    + `<path d="${line}" fill="none" stroke="var(--dl-line)" stroke-width="1.5" stroke-linejoin="round" stroke-linecap="round"/>`;
}

/** Paste a link: one field; a Download button shows inside it once something is typed. */
function linkField() {
  const input = el('input', { class: 'dl-input', type: 'text', placeholder: 'Paste a link to download', 'aria-label': 'Paste a link to download', spellcheck: 'false' });
  const go = el('button', { class: 'pbtn primary dl-go', text: 'Download', hidden: '' });
  const field = el('label', { class: 'dl-field' }, el('span', { class: 'glyph dl-link', text: G.link }), input, go);
  const submit = () => {
    const text = input.value.trim();
    let ok = false;
    try { const u = new URL(text); ok = u.protocol === 'http:' || u.protocol === 'https:'; } catch { /* not an address */ }
    if (!ok) {
      input.classList.add('bad');
      if (!reduced()) field.animate([{ opacity: 1 }, { opacity: .4, offset: .19 }, { opacity: 1, offset: .52 }, { opacity: 1 }], { duration: 420 });
      return;
    }
    input.value = '';
    go.hidden = true;
    send('dl', { a: 'add', url: text });
  };
  input.addEventListener('input', () => { input.classList.remove('bad'); go.hidden = input.value.trim().length === 0; });
  input.addEventListener('keydown', ev => { if (ev.key === 'Enter') { ev.preventDefault(); submit(); } });
  go.addEventListener('click', ev => { ev.preventDefault(); submit(); });
  return { el: field, input, go };
}

/** A long name keeps its end ("...(signed).pdf"): the start gives way first. The whole name is in the tooltip. */
function setName(box, name) {
  if (box._name === name) return;
  box._name = name;
  let cut = name.length > 28 ? name.length - 12 : name.length;
  while (cut < name.length - 4 && name[cut] === ' ') cut++; // the end never starts with a space
  box.replaceChildren(...[el('span', { class: 'dl-nh', text: name.slice(0, cut) }), cut < name.length ? el('span', { class: 'dl-nt', text: name.slice(cut) }) : null].filter(Boolean));
}

/** The file's own icon (Windows' picture for its type, or a program's own); a plain page until it is known. */
function setIcon(img, key) {
  const src = icons.get(key);
  if (src && img.getAttribute('src') !== src) img.src = src;
  img.classList.toggle('none', !src);
}

/** One download. Its parts are made once; update() changes only what moved. */
function row(it) {
  const img = el('img', { class: 'dl-fi', alt: '', draggable: 'false' });
  const name = el('div', { class: 'dl-name' });
  const acts = el('div', { class: 'dl-acts' });
  const fill = el('i');
  const bar = el('div', { class: 'dl-bar' }, fill);
  const word = el('span', { class: 'dl-word' });
  const figures = el('span', { class: 'dl-fig' });
  const note = el('span', { class: 'dl-word dl-after' });
  const left = el('span', { class: 'dl-left' }, word, figures, note);
  const right = el('span', { class: 'dl-right' });
  const meta = el('div', { class: 'dl-meta' }, left, right);
  const tx = el('div', { class: 'dl-tx' }, el('div', { class: 'dl-l1' }, name, acts), bar, meta);
  const r = el('div', { class: 'dl-row', 'data-key': it.key, tabindex: '0', role: 'listitem' }, img, tx);
  r.addEventListener('click', ev => {
    if (ev.target.closest('button, .dl-check')) return;
    if (r._it?.kind === 'done') act('open', r._it.key);
  });
  r.addEventListener('contextmenu', ev => {
    if (ev.target.closest('.dl-check')) return;
    ev.preventDefault();
    act('context', r._it.key, { x: ev.clientX, y: ev.clientY });
  });
  r.addEventListener('keydown', ev => {
    if (ev.target !== r) return;
    const k = r._it?.kind;
    if (ev.key === 'Enter' && k === 'done') { ev.preventDefault(); act('open', r._it.key); }
    else if (ev.key === 'Delete' && !['live', 'waiting', 'paused'].includes(k)) { ev.preventDefault(); act('remove', r._it.key); }
    else if (ev.key === 'ContextMenu' || (ev.key === 'F10' && ev.shiftKey)) { ev.preventDefault(); const b = r.getBoundingClientRect(); act('context', r._it.key, { x: b.left + 56, y: b.bottom - 4 }); }
    else if (ev.key === 'ArrowDown' || ev.key === 'ArrowUp') {
      ev.preventDefault();
      const rows = [...view.list.querySelectorAll('.dl-row')];
      rows[rows.indexOf(r) + (ev.key === 'ArrowDown' ? 1 : -1)]?.focus();
    }
  });
  r._p = { img, name, acts, fill, bar, word, figures, note, right, meta, tx };
  update(r, it);
  return r;
}

function buttonsFor(it) {
  const k = it.key;
  switch (it.kind) {
    case 'live': return [iconButton(G.pause, 'Pause', () => act('pause', k)), iconButton(G.close, 'Cancel', () => act('cancel', k))];
    case 'waiting': return [iconButton(G.pause, 'Pause', () => act('pause', k)), iconButton(G.close, 'Cancel', () => act('cancel', k))];
    case 'paused': return [iconButton(G.play, 'Resume', () => act('resume', k)), iconButton(G.close, 'Cancel', () => act('cancel', k))];
    case 'failed': return [el('button', { class: 'pbtn secondary dl-tb', text: 'Try again', onclick: ev => { ev.stopPropagation(); act('retry', k); } }),
      iconButton(G.close, 'Remove from the list', () => act('remove', k))];
    case 'done': return [iconButton(G.folder, 'Show in folder', () => act('folder', k), 'hover'),
      iconButton(G.more, 'More', ev => { const b = ev.currentTarget.getBoundingClientRect(); act('context', k, { x: b.right, y: b.bottom + 2, right: true }); }, 'hover')];
    default: return [el('button', { class: 'pbtn secondary dl-tb hover', text: 'Remove', onclick: ev => { ev.stopPropagation(); act('remove', k); } })];
  }
}

function update(r, it) {
  const p = r._p;
  const was = r._it;
  r._it = it;
  r.className = `dl-row ${it.kind}`;
  setName(p.name, it.name);
  r.dataset.tip = 'kit';
  r.dataset.tipText = it.detail || it.name;
  r.setAttribute('aria-label', `${it.name}. ${[it.word, it.figures, it.note, it.right, it.reason].filter(Boolean).join(', ')}`);
  setIcon(p.img, it.icon);
  const live = ['live', 'waiting', 'paused'].includes(it.kind);
  p.bar.hidden = !live;
  if (live) p.fill.style.width = it.share >= 0 ? `${(it.share * 100).toFixed(2)}%` : '0%';
  if (it.kind === 'failed') {
    p.meta.classList.add('err');
    p.word.textContent = '';
    p.figures.replaceChildren(el('span', { class: 'glyph dl-warn', text: G.warn }), it.reason);
    p.note.textContent = '';
  } else {
    p.meta.classList.remove('err');
    p.word.textContent = it.word || '';
    p.figures.textContent = it.figures ? (it.word ? ' · ' : '') + it.figures : '';
    p.note.textContent = it.note ? ((it.word || it.figures) ? ' · ' : '') + it.note : '';
  }
  p.right.textContent = it.right || '';
  if (!was || was.kind !== it.kind) {
    p.acts.replaceChildren(...buttonsFor(it));
    if (it.kind !== 'done') p.tx.querySelector('.dl-check')?.remove();
  }
}

/** Under a finished download: paste the site's checksum and the window says whether it matches (or shows the SHA-256). */
function checksum(key) {
  const input = el('input', { class: 'dl-check-input', type: 'text', placeholder: 'Paste the checksum from the site (SHA-256, SHA-1 or MD5)', 'aria-label': 'Checksum', spellcheck: 'false' });
  const go = el('button', { class: 'pbtn secondary dl-check-go', text: 'Check' });
  const said = el('div', { class: 'dl-said', hidden: '' });
  const check = () => send('dl', { a: 'check', key, text: input.value });
  go.addEventListener('click', ev => { ev.stopPropagation(); check(); });
  input.addEventListener('keydown', ev => { ev.stopPropagation(); if (ev.key === 'Enter') { ev.preventDefault(); check(); } });
  const box = el('div', { class: 'dl-check' }, el('div', { class: 'dl-check-field' }, input, go), said);
  requestAnimationFrame(() => input.focus({ preventScroll: true }));
  return box;
}

function build() {
  const now = summary();
  const field = linkField();
  const list = el('div', { class: 'k-scroll dl-list', 'data-list': '', role: 'list', 'aria-label': 'Downloads' });
  // The list's menu sits in the panel's head, beside Close (panel.js moves it there).
  const more = iconButton(G.more, 'More for downloads', ev => { const b = ev.currentTarget.getBoundingClientRect(); send('dl', { a: 'more', x: b.right, y: b.bottom + 4 }); });
  // The way to the Downloads window (every download with its details), beside the list's menu.
  const window_ = iconButton('\uE8A7', 'Open the Downloads window (Ctrl+Shift+J)', () => send('dl', { a: 'window' }));
  const head = el('div', { 'data-head-actions': '' }, window_, more);
  const root = el('div', { class: 'dl' }, head, now.el, field.el, list);
  view = { root, now, field, list, rows: new Map(), note: null, shownOnce: false };
  return root;
}

/** The note after a restart: how many were stopped when Vireo closed, and Resume all. */
function restartNote(n) {
  return el('div', { class: 'dl-note' },
    el('div', { class: 'dl-note-words' }, el('div', { class: 'dl-note-title', text: n.title }), el('div', { class: 'dl-note-detail', text: n.detail })),
    el('button', { class: 'pbtn primary dl-resume', text: 'Resume all', onclick: () => send('dl', { a: 'resumeAll' }) }));
}

/** The list in its groups; rows are kept (only their places change), new ones and ones that moved group come in softly. */
function arrange(items, note, animateKeys) {
  const v = view;
  const keep = new Set(items.map(i => i.key));
  for (const k of [...v.rows.keys()]) if (!keep.has(k)) v.rows.delete(k);
  const moved = [];
  const kids = [];
  if (note) kids.push(restartNote(note));
  let group = null;
  for (const it of items) {
    if (it.group !== group) {
      group = it.group;
      kids.push(el('div', { class: 'dl-group', role: 'heading', 'aria-level': '3', text: group }));
    }
    let r = v.rows.get(it.key);
    if (r) { if (r._it.group !== it.group) moved.push(it.key); update(r, it); } else { r = row(it); v.rows.set(it.key, r); }
    kids.push(r);
  }
  if (items.length === 0) {
    kids.push(el('div', { class: 'dl-empty' }, el('span', { class: 'glyph dl-empty-ic', text: G.down }), el('div', { class: 'dl-empty-title', text: 'No downloads yet' }),
      el('div', { class: 'dl-empty-hint', text: 'Paste a link above, or download from any page.' })));
  }
  const focused = v.list.contains(document.activeElement) ? document.activeElement : null;
  v.list.replaceChildren(...kids);
  if (focused?.isConnected) focused.focus({ preventScroll: true });
  if (reduced() || !v.shownOnce) { v.shownOnce = true; return; }
  for (const k of [...(animateKeys || []), ...moved]) {
    const r = v.rows.get(k);
    if (!r) continue;
    r.animate([{ opacity: 0, transform: 'translateY(-8px)' }, { opacity: 1, transform: 'none' }], { duration: 420, easing: 'cubic-bezier(.23,1,.32,1)' });
  }
}

/** Shows or hides the top (only while something downloads), sliding its height. */
function showSummary(s) {
  const n = view.now;
  if (s.active) {
    n.num.textContent = s.num;
    n.unit.textContent = s.unit;
    n.count.textContent = s.count;
    n.done.textContent = s.done;
    n.done.hidden = !s.done;
  }
  if (s.active === n.shown) { if (s.active) drawGraph(n.svg, s.history || []); return; }
  n.shown = s.active;
  const box = n.el;
  if (s.active) { box.classList.remove('gone'); drawGraph(n.svg, s.history || []); }
  if (reduced() || !view.shownOnce) { box.classList.toggle('gone', !s.active); box.style.height = ''; return; }
  const full = box.scrollHeight;
  const anim = box.animate(s.active ? [{ height: '0px', opacity: 0 }, { height: `${full}px`, opacity: 1 }] : [{ height: `${full}px`, opacity: 1 }, { height: '0px', opacity: 0 }],
    { duration: 360, easing: 'cubic-bezier(.23,1,.32,1)' });
  anim.finished.then(() => { if (!n.shown) box.classList.add('gone'); soon(); }).catch(() => {});
}

custom.downloads = () => build();

/**
 * The window's news: { items, note, icons, added } (the whole list in order, the restart note, new icons, keys that just
 * started), { changed } (rows whose figures moved), { summary } (the top, once a second), { link } (a link to offer).
 */
on('dl', d => {
  const v = view;
  if (!v || !v.root.isConnected) return;
  for (const [k, src] of Object.entries(d.icons || {})) if (src) icons.set(k, src);
  if (d.items) {
    // Rows that went (removed from the list) fade out first (160 ms), then the list takes its new order.
    const keep = new Set(d.items.map(i => i.key));
    const going = [...v.rows].filter(([k]) => !keep.has(k)).map(([, r]) => r);
    if (going.length && !reduced()) {
      const { items, note, added } = d;
      Promise.all(going.map(r => r.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 160, fill: 'forwards' }).finished.catch(() => {})))
        .then(() => { if (view === v) { arrange(items, note, added); soon(); } });
    } else arrange(d.items, d.note, d.added);
  }
  for (const it of d.changed || []) { const r = v.rows.get(it.key); if (r) update(r, it); }
  if (d.summary) showSummary(d.summary);
  if (d.link && !v.field.input.value) { v.field.input.value = d.link; v.field.go.hidden = false; }
  soon();
});

/** A checksum box opens (or closes) under a finished download; what the check found goes in it. */
on('dl-check', d => {
  const r = view?.rows.get(d.key);
  if (!r) return;
  const box = r._p.tx.querySelector('.dl-check');
  if (d.toggle) { if (box) box.remove(); else r._p.tx.append(checksum(d.key)); soon(); return; }
  if (!box) return;
  const said = box.querySelector('.dl-said');
  said.textContent = d.text || '';
  said.style.color = `var(--${d.tone || 'Text2'}Color)`;
  said.hidden = !d.text;
  box.querySelector('.dl-check-go').disabled = !!d.busy;
});

/** For tests: the downloads in the order the list shows them, top first. */
export const shownKeys = () => view ? [...view.list.querySelectorAll('.dl-row')].map(r => r.dataset.key) : [];
