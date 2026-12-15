// Vireo's Settings page. Vireo sends the look ('settings-theme') and the sections with their rows ('settings': parts drawn
// by ui/kit.js, the same parts as the side panels); a part that is used goes back as 'settings-use' { n, v }. The page
// itself does what the WPF page did: the section list with its gliding marker, the search over the rows, the cards
// flowing in as they come into view, the section remembered, Ctrl+F to the search box, and the Shortcuts rows.

import { send, on, $, $$, el } from './ui/bridge.js';
import { render, icons, custom, showList } from './ui/kit.js';

const root = document.documentElement;
const reduced = () => root.classList.contains('reduced');
const act = (n, v) => send('settings-use', { n, v });

let sections = [];   // [{ name, glyph, head, wrap, nav }]
let current = null;  // the section being read (its marker)
let seen = new WeakSet();
let opening = true;

// ---- The look ----

on('settings-theme', d => {
  for (const [k, v] of Object.entries(d.vars || {})) {
    if (/^--[A-Za-z0-9]+$/.test(k) && /^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$/.test(v)) root.style.setProperty(k, v);
  }
  root.classList.toggle('light', !!d.light);
  if ('black' in d) root.classList.toggle('black', !!d.black);
  root.classList.toggle('reduced', !!d.reduced);
  root.dataset.themed = '';
});

// ---- The sections ----

on('settings', d => {
  for (const [k, v] of Object.entries(d.icons || {})) icons.set(k, v);
  const top = scrollY;
  const focused = document.activeElement?.dataset?.id;
  const body = $('#body'), list = $('#sections');
  body.replaceChildren();
  list.replaceChildren();
  sections = (d.sections || []).map(s => {
    const head = el('div', { class: 'st-head st-flow', text: s.name, role: 'heading', 'aria-level': '2' });
    const wrap = el('section', { class: 'st-section', 'aria-label': s.name }, head, ...(s.cards || []).map(c => render(c, act)));
    const nav = el('button', { class: 'st-nav', onclick: () => go(s.name) }, el('span', { class: 'glyph', text: s.glyph || '' }), el('span', { text: s.name }));
    body.append(wrap);
    list.append(nav);
    return { name: s.name, head, wrap, nav };
  });
  if (d.overview) sections.unshift(overview(d.overview, body, list));
  if (d.search != null) $('#q').value = d.search;
  filter();
  if (d.first) {
    current = null;
    seen = new WeakSet();
    opening = true;
    const at = sections.find(s => s.name === d.section);
    if (at && !at.overview && !$('#q').value) scrollTo(0, Math.max(0, headTop(at) - 36));
    else scrollTo(0, 0);
  } else {
    scrollTo(0, top);
    // Drawn again in place (a setting changed what rows say): what was already seen does not flow in again.
    for (const e of $$('.st-flow, #body .k-card')) if (e.getBoundingClientRect().top <= innerHeight) seen.add(e);
    if (focused) document.querySelector(`[data-id="${CSS.escape(focused)}"]`)?.focus({ preventScroll: true });
  }
  requestAnimationFrame(() => {
    mark();
    flowIntoView();
    bar();
    send('settings-drawn');
  });
});

/** One part drawn again (the Shortcuts, Vireo's own card): the rest stays as it is. */
on('settings-slot', d => {
  for (const [k, v] of Object.entries(d.icons || {})) icons.set(k, v);
  const slot = document.querySelector(`[data-slot="${CSS.escape(d.name)}"]`);
  if (!slot) return;
  const top = scrollY;
  slot.replaceChildren(...[d.node].filter(Boolean).map(x => render(x, act)));
  for (const c of slot.querySelectorAll('.k-card')) seen.add(c); // already in view: not flowed in again
  filter();
  scrollTo(0, top);
  bar();
});

on('settings-find', () => { $('#q').focus(); $('#q').select(); });

/**
 * The Overview, first in the list and at the top of the column: one line on what Vireo did this week, then one card per
 * section with how it is set now; a card opens its section. It steps aside while searching.
 */
function overview(o, body, list) {
  const name = 'Overview';
  const head = el('div', { class: 'st-head st-flow ov-lead', text: 'Everything Vireo can do, and how it is set now.', role: 'heading', 'aria-level': '2' });
  const sum = o.summary ? el('div', { class: 'ov-sum st-flow' }, el('span', { class: 'glyph', text: '\uEA18', 'aria-hidden': 'true' }), el('span', { text: o.summary })) : null;
  const grid = el('div', { class: 'ov-grid' }, ...(o.cards || []).map(c => el('button', { class: 'ov-c st-flow', onclick: () => go(c.name), 'aria-label': `${c.name}: ${(c.chips || []).join(', ')}` },
    el('span', { class: 'ov-h' }, el('span', { class: 'glyph', text: c.glyph || '', 'aria-hidden': 'true' }), el('span', { text: c.name })),
    (c.chips || []).length ? el('span', { class: 'ov-chips' }, ...c.chips.map(t => el('i', { text: t }))) : null,
    el('small', { class: c.warn ? 'warn' : '' }, c.warn ? el('span', { class: 'glyph', text: '\uE7BA', 'aria-hidden': 'true' }) : null, el('span', { text: c.warn || c.sub || '' })))));
  const wrap = el('section', { class: 'st-section st-overview', 'aria-label': name }, head, sum, grid);
  const nav = el('button', { class: 'st-nav', onclick: () => go(name) }, el('span', { class: 'glyph', text: '\uF0E2' }), el('span', { text: name }));
  body.prepend(wrap);
  list.prepend(nav);
  return { name, head, wrap, nav, overview: true };
}

/** Where a section's heading is on the page (its words, under its 24 px margin). */
const headTop = s => s.overview ? 0 : s.head.getBoundingClientRect().top + scrollY;

/** A section from the list: the search is cleared, its heading comes to the top, and it is remembered. */
function go(name) {
  const q = $('#q');
  if (q.value) { q.value = ''; filter(); }
  const s = sections.find(x => x.name === name);
  if (!s) return;
  scrollTo(0, s.overview ? 0 : Math.max(0, headTop(s) - 36));
  send('settings-section', { name });
}

// ---- Search: rows whose words match stay, the rest (and a section left empty) step aside ----

function filter() {
  const q = $('#q').value.trim().toLowerCase();
  let any = false;
  for (const s of sections) {
    if (s.overview) { s.head.hidden = s.wrap.hidden = !!q; continue; } // only without a search
    const named = s.name.toLowerCase().includes(q);
    let shown = false;
    for (const card of s.wrap.querySelectorAll('.k-card')) {
      let inCard = false;
      for (const row of card.children) {
        const match = !q || named || row.textContent.toLowerCase().includes(q);
        row.hidden = !match;
        inCard ||= match;
      }
      card.hidden = !inCard;
      shown ||= inCard;
    }
    s.head.hidden = !shown;
    s.wrap.hidden = !shown;
    any ||= shown;
  }
  $('#nothing').hidden = any;
}
$('#q').addEventListener('input', () => { filter(); mark(); flowIntoView(); bar(); });

// The search box's edge swells in like the address bar's while typing, and ebbs away after.
function meniscus(focused) {
  const f = $('#find');
  const edge = getComputedStyle(root).getPropertyValue('--TextColor').trim() || '#EEF3F1';
  const clear = `color-mix(in srgb, ${edge} 0%, transparent)`;
  f.getAnimations().forEach(a => a.cancel());
  if (reduced()) { f.style.borderColor = focused ? edge : 'transparent'; return; }
  const from = getComputedStyle(f).borderColor;
  f.style.borderColor = focused ? edge : 'transparent';
  if (focused) f.animate([{ borderColor: clear, easing: 'cubic-bezier(.2,.8,.2,1)' }, { borderColor: `color-mix(in srgb, ${edge} 45%, transparent)`, offset: 90 / 260, easing: 'cubic-bezier(.3,0,.2,1)' }, { borderColor: edge }], { duration: 260 });
  else f.animate([{ borderColor: from }, { borderColor: clear }], { duration: 180, easing: 'cubic-bezier(.215,.61,.355,1)' });
}
$('#q').addEventListener('focus', () => meniscus(true));
$('#q').addEventListener('blur', () => meniscus(false));

// ---- The marker: one soft fill behind the section being read, gliding to the next ----

function mark() {
  let now = null;
  const visible = sections.filter(s => !s.head.hidden);
  for (const s of visible) {
    const y = s.head.getBoundingClientRect().top - 28; // from the column's top, as the old page measured it
    if (now === null || y <= 48) now = s;
  }
  // At the very end the last section is the one being read, even when its heading cannot reach the top.
  const most = document.documentElement.scrollHeight - innerHeight;
  if (most > 0 && scrollY >= most - 1 && visible.length) now = visible[visible.length - 1];
  if (now === current) return;
  const first = current === null;
  current = now;
  const g = $('#glider');
  const from = parseFloat(getComputedStyle(g).translate.split(' ')[1] ?? '0') || 0; // where it is now, mid-glide or not
  g.getAnimations().forEach(a => a.cancel());
  if (!now) { g.style.opacity = '0'; return; }
  const to = now.nav.offsetTop;
  if (first || reduced() || parseFloat(getComputedStyle(g).opacity) < 0.01) {
    g.style.translate = `0 ${to}px`;
    g.style.opacity = '1';
    if (!reduced()) g.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 200 });
    return;
  }
  const distance = Math.abs(to - from);
  const ms = Math.min(380, Math.max(220, 220 + distance * 0.25)); // a longer way takes a little longer
  g.style.translate = `0 ${to}px`;
  g.animate([{ translate: `0 ${from}px` }, { translate: `0 ${to}px` }], { duration: ms, easing: 'cubic-bezier(.645,.045,.355,1)' });
  // The wake: up to 12% taller mid-way (more for a longer move), back to its shape as it arrives.
  const stretch = 1 + Math.min(0.12, distance / 1200);
  g.animate([{ scale: '1 1', easing: 'cubic-bezier(.4,0,.6,1)' }, { scale: `1 ${stretch}`, offset: 0.45, easing: 'cubic-bezier(.4,0,.2,1)' }, { scale: '1 1' }], { duration: ms });
}

// ---- Flow: a card rises 8 px and fades in the first time it comes into view ----

function flowIntoView() {
  if (reduced()) return;
  const arriving = [];
  for (const e of $$('.st-flow, #body .k-card')) {
    if (seen.has(e) || e.hidden || !e.offsetParent) continue;
    const r = e.getBoundingClientRect();
    if (r.bottom < 0) { seen.add(e); continue; } // already above: it was passed by a jump
    if (r.top > innerHeight) continue;
    seen.add(e);
    arriving.push(e);
  }
  if (!arriving.length) return;
  const step = opening ? 26 : 30;
  opening = false;
  arriving.forEach((e, n) => {
    const begin = Math.min(240, n * step), total = begin + 340;
    const spline = 'cubic-bezier(.2,.8,.2,1)';
    e.animate([{ opacity: 0, offset: 0 }, { opacity: 0, offset: begin / total, easing: spline }, { opacity: 1, offset: (begin + 340 * 0.8) / total }, { opacity: 1 }], { duration: total });
    e.animate([{ translate: '0 8px', offset: 0 }, { translate: '0 8px', offset: begin / total, easing: spline }, { translate: '0 0' }], { duration: total });
  });
}

addEventListener('scroll', () => { mark(); flowIntoView(); bar(); }, { passive: true });
addEventListener('resize', () => { mark(); flowIntoView(); bar(); });

// Ctrl+F: the search box (Vireo sends it too, when the keys come to the window first).
addEventListener('keydown', e => {
  if (e.ctrlKey && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'f') { e.preventDefault(); $('#q').focus(); $('#q').select(); }
});

// ---- The scrollbar ----

function bar() {
  const b = $('#bar'), t = $('#thumb');
  const total = document.documentElement.scrollHeight, view = innerHeight;
  b.classList.toggle('none', total <= view + 1);
  if (total <= view + 1) return;
  const h = Math.max(24, view * view / total);
  t.style.height = `${h}px`;
  t.style.top = `${(view - h) * (scrollY / (total - view))}px`;
}
{
  const b = $('#bar'), t = $('#thumb');
  let grab = null;
  t.addEventListener('pointerdown', e => {
    e.preventDefault();
    t.setPointerCapture(e.pointerId);
    grab = { y: e.clientY, top: scrollY };
    b.classList.add('dragging');
  });
  t.addEventListener('pointermove', e => {
    if (!grab) return;
    const total = document.documentElement.scrollHeight, view = innerHeight;
    const h = t.offsetHeight;
    scrollTo(0, grab.top + (e.clientY - grab.y) * (total - view) / Math.max(1, view - h));
  });
  const drop = () => { grab = null; b.classList.remove('dragging'); };
  t.addEventListener('pointerup', drop);
  t.addEventListener('pointercancel', drop);
}

// ---- Tooltips (the old dark ones): under the pointer after a moment ----

{
  const tip = $('#tip');
  let timer = 0, owner = null;
  const hide = () => { clearTimeout(timer); tip.classList.remove('on'); owner = null; };
  addEventListener('pointerover', e => {
    const t = e.target.closest?.('[data-tip-text]');
    if (t === owner) return;
    hide();
    if (!t) return;
    owner = t;
    const x = e.clientX, y = e.clientY;
    timer = setTimeout(() => {
      tip.textContent = t.dataset.tipText;
      tip.style.left = '0px';
      tip.style.top = '0px';
      tip.classList.add('on');
      const w = tip.offsetWidth, h = tip.offsetHeight;
      tip.style.left = `${Math.max(4, Math.min(x, innerWidth - w - 4))}px`;
      tip.style.top = `${y + 20 + h > innerHeight - 4 ? y - h - 4 : y + 20}px`;
    }, 400);
  });
  addEventListener('pointerdown', hide, true);
  addEventListener('scroll', hide, { passive: true });
  addEventListener('keydown', hide, true);
}

// ---- Shortcuts: a command's row, its keys, and waiting for new ones ----

let waiting = null; // { cmd, chip, note }

/** A key as a small plate; a button when it can be changed. */
function keyChip(text, fixed) {
  return el('button', { class: 'st-key' + (fixed ? ' fixed' : ''), text, 'aria-label': text, tabindex: fixed ? '-1' : null,
    'data-tip-text': fixed ? null : 'Click, then press the new keys. Right-click to remove.' });
}

custom.keychip = n => keyChip(n.text || '', true);

custom.shortcut = (n, use) => {
  const note = el('div', { class: 'st-short-line st-short-note', text: n.note || '', hidden: !n.note });
  const keys = el('div', { class: 'st-keys' });
  const row = el('div', { class: 'st-short', 'data-cmd': n.cmd },
    el('div', { class: 'st-short-words' }, el('div', { class: 'st-short-name', text: n.name || '' }),
      n.global ? el('div', { class: 'st-short-line', text: n.global }) : null, note),
    keys);
  const mine = n.keys || [];
  if (!mine.length) keys.append(el('span', { class: 'st-none', text: 'None' }));
  for (const k of mine) {
    const chip = keyChip(k, false);
    chip.dataset.keys = k;
    chip.addEventListener('click', ev => { ev.stopPropagation(); capture(n, use, chip, note, k); });
    chip.addEventListener('contextmenu', ev => {
      ev.preventDefault();
      ev.stopPropagation();
      showList(['Change', 'Remove'], -1, { left: ev.clientX, top: ev.clientY, bottom: ev.clientY }, i => {
        if (i === 0) capture(n, use, chip, note, k);
        else use(n.id, { a: 'remove', was: k });
      });
    });
    keys.append(chip);
  }
  if (mine.length < 4) {
    const add = el('button', { class: 'icon st-add', text: '', 'aria-label': `Add keys for ${n.name}`, 'data-tip-text': 'Add keys' });
    add.addEventListener('click', ev => {
      ev.stopPropagation();
      // A new plate, waiting for its keys, in place of the + (which comes back after).
      const chip = keyChip('', false);
      add.before(chip);
      add.hidden = true;
      capture(n, use, chip, note, null);
    });
    keys.append(add);
  }
  if (n.reset) keys.append(el('button', { class: 'icon reset', text: '', 'aria-label': `Reset ${n.name}`, 'data-tip-text': n.reset,
    onclick: ev => { ev.stopPropagation(); use(n.id, { a: 'reset' }); } }));
  return row;
};

/** A key clicked: it waits for the new keys, pressed as they are to be used; Vireo judges each one. */
function capture(n, use, chip, note, was) {
  if (waiting) return;
  waiting = { cmd: n.cmd, chip, note };
  note.hidden = true;
  chip.textContent = 'Press keys';
  chip.classList.add('waiting');
  chip.removeAttribute('data-tip-text');
  use(n.id, { a: 'capture', was });
  chip.focus({ preventScroll: true });
  const onKey = ev => {
    ev.preventDefault();
    ev.stopPropagation();
    if (ev.repeat) return;
    send('settings-key', { vk: ev.keyCode, ctrl: ev.ctrlKey, alt: ev.altKey, shift: ev.shiftKey, win: ev.metaKey });
  };
  const onLost = () => { stop(); send('settings-capture-end'); };
  const stop = () => {
    chip.removeEventListener('keydown', onKey);
    chip.removeEventListener('blur', onLost);
    if (waiting?.chip === chip) waiting = null;
  };
  waiting.stop = stop;
  chip.addEventListener('keydown', onKey);
  chip.addEventListener('blur', onLost);
}

/** While a key waits: what is held so far ("Ctrl+Shift+"), or why keys were refused. */
on('settings-capture', d => {
  if (!waiting || waiting.cmd !== d.cmd) return;
  if (d.label != null) waiting.chip.textContent = d.label;
  if (d.note) { waiting.note.textContent = d.note; waiting.note.hidden = false; }
});

// The rows are drawn again once the keys are judged: whatever waited is over.
const redrawn = new MutationObserver(() => { if (waiting && !waiting.chip.isConnected) waiting.stop(); });
redrawn.observe(document.getElementById('body'), { childList: true, subtree: true });

send('settings-hello');
