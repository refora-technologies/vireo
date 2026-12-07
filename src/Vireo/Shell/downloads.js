// The Downloads panel's body (inside the side panel, panel.js): the live speed with a minute of history, a field to paste
// a link, the tools line (Schedule, Clear finished), and the transfers grouped (Now, then by day). The window sends the
// whole list once and then only what changed ('dl'); what is done here goes back as 'dl' { a, ... }.
//
// The old panel's measures (Controls/DownloadsPanel.cs, DownloadRow.cs, SpeedGraph.cs, SegmentBar.cs, ChecksumBox.cs).

import { send, on, el } from './bridge.js';
import { soon } from './layout.js';
import { custom } from './kit.js';

const reduced = () => document.documentElement.classList.contains('reduced');
const colour = name => `var(--${name}Color)`;
let view = null; // the open panel's parts

function icon(glyph, tip, a, key) {
  return el('button', { class: 'icon dl-btn', text: glyph, 'aria-label': tip, 'data-tip': 'kit', 'data-tip-text': tip,
    onclick: ev => { ev.stopPropagation(); send('dl', { a, key }); } });
}

/** The speed: the number (34 mono) and its unit, the graph (40 tall, once something has moved), what is running. */
function speedStrip() {
  const num = el('span', { class: 'dl-num', text: '0' });
  const unit = el('span', { class: 'dl-unit', text: 'KB/s' });
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.classList.add('dl-graph');
  svg.setAttribute('preserveAspectRatio', 'none');
  svg.hidden = true;
  const note = el('div', { class: 'dl-note', text: 'Idle' });
  return { el: el('div', { class: 'dl-speed' }, el('div', { class: 'dl-big' }, num, unit), svg, note), num, unit, svg, note };
}

/** A soft line through the last minute's speeds with a fading fill under it, a dot at the newest. */
function drawGraph(svg, values) {
  const w = svg.clientWidth || 360, h = 40;
  svg.setAttribute('viewBox', `0 0 ${w} ${h}`);
  const base = `<line x1="0" y1="${h - 0.5}" x2="${w}" y2="${h - 0.5}" stroke="rgba(255,255,255,.11)" stroke-width="1"/>`;
  if (values.length < 2) { svg.innerHTML = base; return; }
  const max = Math.max(1, ...values) * 1.15;
  const pts = values.map((v, i) => [i * w / (values.length - 1), h - 3 - v / max * (h - 8)]);
  let line = `M${pts[0][0]},${pts[0][1]}`;
  for (let i = 1; i < pts.length; i++) {
    const [a, b] = [pts[i - 1], pts[i]];
    const mid = (a[0] + b[0]) / 2;
    line += ` C${mid},${a[1]} ${mid},${b[1]} ${b[0]},${b[1]}`;
  }
  const [lx, ly] = pts[pts.length - 1];
  svg.innerHTML = `<defs><linearGradient id="dlfill" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--AccentColor)" stop-opacity=".22"/><stop offset="1" stop-color="var(--AccentColor)" stop-opacity="0"/></linearGradient></defs>`
    + base + `<path d="M0,${h} L${pts[0][0]},${pts[0][1]} ${line.slice(line.indexOf('C'))} L${w},${h} Z" fill="url(#dlfill)"/>`
    + `<path d="${line}" fill="none" stroke="var(--AccentColor)" stroke-width="1.5" stroke-linejoin="round" stroke-linecap="round"/>`
    + `<circle cx="${lx}" cy="${ly}" r="2.5" fill="var(--AccentColor)"/>`;
}

/** Paste a link: one field with its button inside it (the button shows once something is typed). */
function linkField() {
  const input = el('input', { class: 'dl-input', type: 'text', placeholder: 'Paste a link to download', 'aria-label': 'Paste a link to download', spellcheck: 'false' });
  const go = el('button', { class: 'pbtn primary dl-go', text: 'Download', hidden: '' });
  const field = el('label', { class: 'dl-field' }, el('span', { class: 'glyph dl-link', text: '' }), input, go);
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

/** One transfer: the file's type, its name and percentage, the thin bar, the status in figures; its buttons on the right. */
function row(it) {
  const badge = el('span', { class: 'k-typebadge dl-badge' });
  const name = el('div', { class: 'dl-name' });
  const pct = el('span', { class: 'dl-pct' });
  const fill = el('span', { class: 'dl-fill' });
  const bar = el('div', { class: 'dl-bar' }, fill);
  const status = el('div', { class: 'dl-status' });
  const words = el('div', { class: 'dl-words' }, el('div', { class: 'dl-title' }, name, pct), bar, status);
  const buttons = el('div', { class: 'dl-buttons' });
  const r = el('div', { class: 'dl-row', 'data-key': it.key }, badge, words, buttons);
  r.addEventListener('click', ev => {
    if (r._it?.state !== 'completed' || ev.target.closest('button, .dl-check')) return;
    send('dl', { a: 'open', key: r._it.key });
  });
  r._parts = { badge, name, pct, fill, bar, status, words, buttons };
  update(r, it);
  return r;
}

function update(r, it) {
  const p = r._parts;
  const was = r._it;
  r._it = it;
  p.name.textContent = it.name;
  p.name.dataset.tip = 'kit';
  p.name.dataset.tipText = it.tip || '';
  p.name.style.color = colour(it.state === 'cancelled' ? 'Text3' : 'Text');
  if (!was || was.badge !== it.badge || was.tone !== it.tone) {
    p.badge.textContent = it.badge;
    p.badge.style.cssText = `width:36px;height:36px;color:${colour(it.tone)};font-size:${it.badge.length > 3 ? 9 : 10}px`;
  }
  p.pct.textContent = it.pct || '';
  p.pct.style.color = colour(it.state === 'downloading' ? 'Accent' : 'Text3');
  p.status.textContent = it.status || '';
  p.status.classList.toggle('failed', it.state === 'failed');
  p.bar.hidden = it.state === 'cancelled' || it.state === 'completed';
  if (it.share >= 0) {
    p.fill.style.width = `${(it.share * 100).toFixed(2)}%`;
    p.fill.style.background = it.state === 'paused' ? colour('Text3') : it.state === 'failed' ? colour('Danger') : 'var(--AccentFillColor, var(--AccentColor))';
    p.fill.hidden = it.share * p.bar.clientWidth < 0.5 && it.share < 0.002;
  } else p.fill.hidden = true;
  if (!was || was.state !== it.state) {
    p.buttons.replaceChildren(...(it.buttons || []).map(b => icon(b.glyph, b.tip, b.a, it.key)));
    if (it.state !== 'completed') p.words.querySelector('.dl-check')?.remove();
  }
}

/** Under a finished download: paste the site's checksum and the window says whether it matches (or shows the SHA-256). */
function checksum(key) {
  const input = el('input', { class: 'dl-check-input', type: 'text', placeholder: 'Paste the checksum from the site (SHA-256, SHA-1 or MD5)', 'aria-label': 'Checksum', spellcheck: 'false' });
  const go = el('button', { class: 'pbtn secondary dl-check-go', text: 'Check' });
  const said = el('div', { class: 'dl-said', hidden: '' });
  const check = () => send('dl', { a: 'check', key, text: input.value });
  go.addEventListener('click', ev => { ev.stopPropagation(); check(); });
  input.addEventListener('keydown', ev => { if (ev.key === 'Enter') { ev.preventDefault(); check(); } });
  const box = el('div', { class: 'dl-check' }, el('div', { class: 'dl-check-field' }, input, go), said);
  requestAnimationFrame(() => input.focus({ preventScroll: true }));
  return box;
}

function build() {
  const speed = speedStrip();
  const field = linkField();
  const when = el('button', { class: 'pbtn ghost dl-tool', text: 'Schedule…', 'data-tip': 'kit', 'data-tip-text': 'Start paused downloads at a time, and what the computer does once all downloads have finished',
    onclick: ev => { ev.stopPropagation(); const r = when.getBoundingClientRect(); send('dl', { a: 'when', x: r.left, y: r.bottom + 2 }); } });
  const clear = el('button', { class: 'pbtn ghost dl-tool', text: 'Clear finished', hidden: '', onclick: ev => { ev.stopPropagation(); send('dl', { a: 'clear' }); } });
  const list = el('div', { class: 'k-scroll dl-list', 'data-list': '' });
  const root = el('div', { class: 'dl' }, speed.el, field.el, el('div', { class: 'dl-tools' }, when, clear), list);
  view = { root, speed, field, when, clear, list, rows: new Map(), history: [] };
  return root;
}

/** The list in its groups, newest first in each; rows are kept, only their places change. */
function arrange(items, animateKeys) {
  const v = view;
  const keep = new Set(items.map(i => i.key));
  for (const [k, r] of v.rows) if (!keep.has(k)) v.rows.delete(k);
  const kids = [];
  let group = null;
  for (const it of items) {
    if (it.group !== group) {
      group = it.group;
      kids.push(el('div', { class: 'dl-group' + (kids.length === 0 ? ' first' : ''), text: group }));
    }
    let r = v.rows.get(it.key);
    if (r) update(r, it); else { r = row(it); v.rows.set(it.key, r); }
    kids.push(r);
  }
  if (items.length === 0) {
    kids.push(el('div', { class: 'sp-empty' }, el('span', { class: 'glyph sp-empty-ic', text: '' }), el('div', { class: 'sp-empty-title', text: 'No downloads yet' }),
      el('div', { class: 'sp-empty-hint', text: 'Files you download appear here. Big files are fetched over several connections at once, and pick up where they stopped after a break.' })));
  }
  // A checksum box stays with its row.
  v.list.replaceChildren(...kids);
  for (const k of animateKeys || []) {
    const r = v.rows.get(k);
    if (!r || reduced()) continue;
    r.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 220 });
    r.animate([{ transform: 'translateY(8px)' }, { transform: 'none' }], { duration: 280, easing: 'cubic-bezier(.215,.61,.355,1)' });
  }
}

custom.downloads = () => build();

/**
 * The window's news: { items } (the whole list, in order: rows are placed again), { changed } (rows whose figures moved),
 * { speed }, { clear }, { when }, { added } (keys that just started, to slide in), { link } (a link to offer in the field).
 */
on('dl', d => {
  const v = view;
  if (!v || !v.root.isConnected) return;
  if (d.items) {
    // Rows that went (removed from the list) fade out first (160 ms), then the list takes its new order.
    const keep = new Set(d.items.map(i => i.key));
    const going = [...v.rows].filter(([k]) => !keep.has(k)).map(([, r]) => r);
    if (going.length && !reduced()) {
      const items = d.items, added = d.added;
      Promise.all(going.map(r => r.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 160, fill: 'forwards' }).finished.catch(() => {})))
        .then(() => { if (view === v) { arrange(items, added); soon(); } });
    } else arrange(d.items, d.added);
  }
  for (const it of d.changed || []) { const r = v.rows.get(it.key); if (r) update(r, it); }
  if (d.speed) {
    const s = d.speed;
    v.speed.num.textContent = s.num;
    v.speed.unit.textContent = s.unit;
    v.speed.num.style.color = colour(s.active ? 'Text' : 'Text3');
    v.speed.note.textContent = s.note;
    v.speed.svg.hidden = !s.history.some(x => x > 1);
    if (!v.speed.svg.hidden) drawGraph(v.speed.svg, s.history);
  }
  if (d.clear != null) v.clear.hidden = !d.clear;
  if (d.when) v.when.textContent = d.when;
  if (d.link && !v.field.input.value) { v.field.input.value = d.link; v.field.go.hidden = false; }
  soon();
});

/** A checksum box opens (or closes) under a finished download; what the check found goes in it. */
on('dl-check', d => {
  const r = view?.rows.get(d.key);
  if (!r) return;
  const box = r._parts.words.querySelector('.dl-check');
  if (d.toggle) { if (box) box.remove(); else r._parts.words.append(checksum(d.key)); soon(); return; }
  if (!box) return;
  const said = box.querySelector('.dl-said');
  said.textContent = d.text || '';
  said.style.color = colour(d.tone || 'Text2');
  said.hidden = !d.text;
  box.querySelector('.dl-check-go').disabled = !!d.busy;
});

/** For tests: the downloads in the order the list shows them, top first. */
export const shownKeys = () => view ? [...view.list.querySelectorAll('.dl-row')].map(r => r.dataset.key) : [];
