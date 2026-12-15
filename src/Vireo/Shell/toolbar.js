// The toolbar: back, forward, reload, the address box with its suggestions, and the buttons on the right. The window sends
// the state (what the page is, what it can do); the toolbar sends what was pressed or typed.

import { send, on, $, $$, el } from './bridge.js';
import { soon } from './layout.js';

const omni = $('#omnibox');
const address = $('#address');
const view = $('#address-view');
const hint = $('#hint');
let state = {};
let editing = false;   // the person is typing: the window's updates do not overwrite what they typed
let typed = '';        // what they typed (the suggestions' completion is added after it)

for (const b of $$('[data-cmd]')) {
  b.addEventListener('click', ev => {
    // A button may hang what it opens from something larger (the shield: the page card hangs under the address field).
    const r = (b.dataset.anchor ? $(b.dataset.anchor) : b).getBoundingClientRect();
    send('cmd', { id: b.dataset.cmd, x: r.left, y: r.bottom, w: r.width, ctrl: ev.ctrlKey, shift: ev.shiftKey });
  });
}
// Middle click on back, forward and reload: in a new tab, as in other browsers.
for (const id of ['back', 'forward', 'reload']) $('#' + id).addEventListener('auxclick', ev => { if (ev.button === 1) send('cmd', { id, newTab: true }); });
// Right click, or press and hold, on back or forward: the history list (as every browser does).
for (const id of ['back', 'forward']) {
  const b = $('#' + id);
  const list = () => { const r = b.getBoundingClientRect(); send('cmd', { id: id + '-list', x: r.left, y: r.bottom }); };
  let hold = 0, held = false;
  b.addEventListener('contextmenu', ev => { ev.preventDefault(); list(); });
  b.addEventListener('pointerdown', ev => { if (ev.button !== 0) return; held = false; clearTimeout(hold); hold = setTimeout(() => { held = true; list(); }, 500); });
  for (const t of ['pointerup', 'pointerleave', 'pointercancel']) b.addEventListener(t, () => clearTimeout(hold));
  // A press held open the list: letting go is not also a click.
  b.addEventListener('click', ev => { if (held) { held = false; ev.stopImmediatePropagation(); } }, true);
}

/** The toolbar as the shown tab has it. */
export function show(s) {
  state = s;
  $('#back').disabled = !s.canBack;
  $('#forward').disabled = !s.canForward;
  const reload = $('#reload');
  reload.textContent = s.loading ? '' : '';
  reload.setAttribute('aria-label', s.loading ? 'Stop' : 'Reload');
  reload.dataset.cmd = s.loading ? 'stop' : 'reload';
  $('#loadbar').classList.toggle('on', !!s.loading);
  $('#bookmark').classList.toggle('on', !!s.bookmarked);
  $('#bookmark').textContent = s.bookmarked ? '' : '';
  $('#bookmark').hidden = !!s.app;
  $('#reader').hidden = !s.reader;
  const offer = $('#install-offer');
  offer.hidden = !s.install;
  offer.dataset.cmd = s.installCmd || 'install-app';
  offer.lastElementChild.textContent = s.installLabel || 'Install app';
  const shield = $('#shield');
  shield.hidden = !s.web;
  $('#omni-icon').hidden = !!s.web || !s.icon;
  $('#omni-icon').textContent = s.icon || '';
  shield.classList.toggle('off', s.shieldOff);
  $('#shield-count').textContent = s.blocked ? String(s.blocked) : '';
  if (!editing) showAddress();
  showMedia(s.media);
  showDownloads(s.downloads);
  $('#update-dot').hidden = !s.update;
  if (s.profile) {
    const p = $('#profile-initial'), name = $('#profile-name');
    p.textContent = s.profile.initial || 'P'; p.style.background = s.profile.color || ''; p.style.color = s.profile.ink || '';
    // Two or more profiles: the window wears its profile's colour (band and tint) and its name.
    name.textContent = s.profile.name || ''; name.hidden = !s.profile.name;
    $('#profile').classList.toggle('named', !!s.profile.name);
    document.documentElement.classList.toggle('profiled', !!s.profile.band);
    document.documentElement.style.setProperty('--profile', s.profile.band || 'transparent');
    document.documentElement.style.setProperty('--profile-chip', s.profile.name ? s.profile.color : 'transparent');
  }
  const cap = $('#capture'), capWas = !cap.hidden;
  cap.hidden = !s.capture;
  if (s.capture) {
    $('#capture-glyphs').replaceChildren(...[...s.capture].map(g => el('span', { text: g })));
    cap.setAttribute('aria-label', s.tips?.capture || 'Camera or microphone in use');
    // It lands like the other pills (a droplet); it goes at once.
    if (!capWas && !document.documentElement.classList.contains('reduced'))
      cap.animate([{ transform: 'scale(.6)', opacity: 0 }, { transform: 'scale(1.04)', opacity: 1, offset: .7 }, { transform: 'none' }], { duration: 300, easing: 'cubic-bezier(.2,.8,.2,1)' });
  }
  $('#sound').hidden = !s.sound;
  if (s.sound) $('#sound').textContent = s.sound === 'muted' ? '' : '';
  $('#app-title').hidden = !s.app;
  if (s.app) $('#app-title').textContent = s.app.title || '';
  omni.hidden = !!s.app && !s.appOffSite;
  // An app's window has no address field on its own site: its shield stands before the app's name, as in the field.
  const appShield = $('#app-shield');
  appShield.hidden = !s.web || !omni.hidden;
  appShield.classList.toggle('off', s.shieldOff);
  $('#app-shield-count').textContent = s.blocked ? String(s.blocked) : '';
  // The buttons' tips as the window words them now ("Stop (Esc)", "Downloads · 2 active · 3 MB/s"...).
  const tipIds = { reload: 'reload', bookmark: 'bookmark', shield: 'shield', media: 'media', downloads: 'downloads', install: 'install-offer', sound: 'sound', capture: 'capture', profile: 'profile' };
  for (const [name, id] of Object.entries(tipIds)) {
    const e = $('#' + id), text = s.tips?.[name];
    if (!e) continue;
    if (text) { e.dataset.tipText = text; e.dataset.tip ||= name; } else delete e.dataset.tipText;
  }
  const appShieldTip = s.tips?.shield, appShieldEl = $('#app-shield');
  if (appShieldTip) { appShieldEl.dataset.tipText = appShieldTip; appShieldEl.dataset.tip ||= 'shield'; } else delete appShieldEl.dataset.tipText;
  $('#apps').hidden = $('#profile').hidden = !!s.app;
  soon();
}

function showAddress() {
  const a = state.address || {};
  address.value = a.text || '';
  // While not editing: the site's name stands out, the rest of the address steps back (a warning for a plain connection).
  if (a.parts?.length) {
    view.replaceChildren(...a.parts.map(p => el('span', { class: p.k || 'dim', text: p.t || '', title: p.tip || null })));
    view.hidden = false; address.classList.add('has-view');
  } else { view.hidden = true; address.classList.remove('has-view'); }
  hint.hidden = !!address.value;
}

function showMedia(m) {
  const b = $('#media');
  b.hidden = !m || m.hidden;
  if (!m) return;
  b.classList.toggle('found', (m.count || 0) > 0);
  $('#media-count').hidden = true; // the pill says it in words
  if (m.glyph) $('#media-icon').textContent = m.glyph;
  $('#media-text').hidden = !m.text;
  $('#media-text').textContent = m.text || '';
  $('#media-quality').hidden = !m.quality;
  $('#media-quality').textContent = m.quality || '';
  if (m.found) pop(b); // more found: it lands like a droplet
}

/** A droplet landing: from 60%, a hair past full size, settled (no bounce). */
export function pop(e) {
  if (!e || e.hidden || document.documentElement.classList.contains('reduced')) return;
  e.animate([{ transform: 'scale(.6)', opacity: 0 }, { transform: 'scale(1.04)', opacity: 1, offset: .7 }, { transform: 'none' }], { duration: 320, easing: 'cubic-bezier(.2,.8,.2,1)' });
}
on('pop', d => pop($('#' + d.id)));

function showDownloads(d) {
  const ring = $('#download-ring');
  const on = !!(d && d.active);
  const was = !ring.hidden;
  ring.hidden = !on;
  $('#downloads').classList.toggle('going', on);
  if (on) {
    // The ring grows in once, when downloads start; after that it only fills (gliding to each new amount), or spins while
    // the sizes are not known yet.
    const p = d.progress ?? -1;
    ring.classList.toggle('spin', p < 0);
    ring.querySelector('.done').style.strokeDashoffset = String(75.4 * (1 - (p < 0 ? 0.25 : Math.max(0, Math.min(1, p)))));
    if (!was) ring.animate([{ transform: 'rotate(-90deg) scale(.6)', opacity: 0 }, { transform: 'rotate(-90deg) scale(1.04)', opacity: 1, offset: .7 }, { transform: 'rotate(-90deg) scale(1)' }], { duration: 320, easing: 'cubic-bezier(.2,.8,.2,1)' });
  }
  $('#download-badge').hidden = !(d && d.badge);
  $('#download-badge').textContent = d?.badge ? String(d.badge) : '';
}

// ---- The address box ----
// The window keeps what is in it (MainWindow.Omnibox.cs): what is typed, the selection and the keys it answers (Enter,
// Escape, the arrows, Tab, Delete) go there; the text and selection it sets (a site's name finished as it is typed, the
// page's address put back) come here.

// Every change made in the box itself has a number ("v"), sent with everything the box tells the window. The window's
// answers say which change they were made from: an answer made from an older one (a site's name finished for "da" that
// arrives after Backspace) is old news and must not put the deleted letters back.
let edit = 0;
const sel = () => ({ start: address.selectionStart ?? address.value.length, end: address.selectionEnd ?? address.value.length, v: edit });
const mods = ev => ({ ctrl: ev.ctrlKey, shift: ev.shiftKey, alt: ev.altKey });
let pasting = false;

address.addEventListener('focus', () => {
  omni.classList.add('focused');
  editing = true;
  typed = address.value;
  requestAnimationFrame(() => { address.select(); send('omni', { a: 'select', ...sel() }); });
  send('omni', { a: 'focus' });
});
address.addEventListener('blur', () => {
  omni.classList.remove('focused');
  editing = false;
  closeSuggest();
  showAddress();
  send('omni', { a: 'blur' });
});
address.addEventListener('paste', () => { pasting = true; });
address.addEventListener('input', ev => {
  edit++;
  typed = address.value;
  hint.hidden = !!typed;
  hint.classList.toggle('typed', !!typed);
  const paste = pasting || ev.inputType === 'insertFromPaste' || ev.inputType === 'insertFromDrop';
  pasting = false;
  // Letters put in (typed, or an IME's), not deleted: only then may the window finish a site's name. A deletion that
  // counted as typing finished the name again after every Backspace (the last letters could not be cleared).
  const insert = !paste && (ev.inputType || 'insertText').startsWith('insert');
  send('omni', { a: 'type', text: address.value, paste, insert, ...sel() });
});
// The selection moves (clicks, Shift+arrows, Home and End): the window keeps it, for completing a site's name.
for (const type of ['keyup', 'mouseup', 'select']) address.addEventListener(type, () => { if (editing) send('omni', { a: 'select', ...sel() }); });

const windowKeys = new Set(['Enter', 'Escape', 'ArrowUp', 'ArrowDown', 'Tab', 'PageUp', 'PageDown']);
address.addEventListener('keydown', ev => {
  if (windowKeys.has(ev.key) && !(ev.key === 'Tab' && !$('#suggest:not([hidden])'))) {
    ev.preventDefault();
    send('omni', { a: 'key', key: ev.key, ...mods(ev), ...sel() });
  } else if (ev.key === 'Delete' || ev.key === 'Backspace') {
    edit++; // answers to what was there before this key are stale from now
    // Said first (deleting never brings a finished name back); the text that results follows as typing.
    send('omni', { a: 'key', key: ev.key, ...mods(ev), ...sel() });
  }
});
address.addEventListener('contextmenu', ev => {
  ev.preventDefault();
  send('omni', { a: 'menu', x: ev.clientX, y: ev.clientY, ...sel() });
});

/** The window set the text or the selection (it is not typing: nothing is sent back). */
on('omni-set', d => {
  // Made from an older state of the box while it is being edited: the box has moved on (see "edit" above).
  if (editing && d.v != null && d.v < edit) return;
  if (d.text != null && address.value !== d.text) address.value = d.text;
  if (document.activeElement === address) {
    const n = address.value.length;
    const start = Math.max(0, Math.min(n, d.start ?? n)), end = Math.max(start, Math.min(n, start + (d.length ?? 0)));
    address.setSelectionRange(start, end);
  }
  if (!editing) showAddress();
  hint.hidden = !!address.value;
});

/** Focuses the address box (Ctrl+L, F6, a new tab), with what the window has in it and selected. */
on('focus-address', d => {
  if (d?.text != null) { address.value = d.text; typed = d.text; }
  address.focus();
  const n = address.value.length;
  const start = Math.max(0, Math.min(n, d?.start ?? 0)), end = Math.max(start, Math.min(n, start + (d?.length ?? n)));
  address.setSelectionRange(start, end);
});

// ---- Suggestions under the address box (the window chooses them; Shell draws them) ----

on('suggest', d => {
  let list = $('#suggest');
  if (!d.items?.length || document.activeElement !== address) { closeSuggest(); return; }
  const opening = !list || list.hidden;
  if (!list) { list = el('div', { id: 'suggest', role: 'listbox', 'data-over': '' }); $('#layer').append(list); }
  const r = omni.getBoundingClientRect();
  // Edge to edge with the address box above it, 6 px under it.
  Object.assign(list.style, { left: `${r.left}px`, top: `${r.bottom + 6}px`, width: `${Math.max(300, r.width)}px`, boxSizing: 'border-box' });
  const typedText = d.typed || '';
  const parts = [];
  d.items.forEach((s, i) => {
    if (s.sep) parts.push(el('div', { class: 'sep' }));
    if (s.cap) parts.push(el('div', { class: 'cap', text: s.cap }));
    parts.push(suggestRow(s, i, i === d.sel, typedText));
  });
  list.replaceChildren(...parts);
  for (const row of list.querySelectorAll('.row')) {
    const i = Number(row.dataset.i);
    row.addEventListener('pointerdown', ev => ev.preventDefault()); // the address box keeps the keyboard
    row.addEventListener('pointerenter', () => { light(i); send('omni', { a: 'hover', index: i }); });
    row.addEventListener('click', ev => {
      if (ev.target.closest('.forget')) { send('omni', { a: 'forget', index: i }); return; }
      send('omni', { a: 'pick', index: i, ...mods(ev) });
    });
  }
  // The box's left mark says what Enter will do: the engine's mark (a search), the site's icon, = for a sum, a file.
  const mark = $('#omni-mark');
  if (d.mark) {
    mark.replaceChildren(d.mark.img ? el('img', { src: d.mark.img, alt: '', width: 16, height: 16 }) : el('span', { class: 'glyph', text: d.mark.glyph || '' }));
    omni.classList.add('marked');
  }
  list.hidden = false;
  omni.setAttribute('aria-expanded', 'true');
  // Opening: the card settles from the address box's corner and the rows flow in under it (20 ms apart).
  if (opening && !d.reduced) {
    list.animate([{ opacity: 0, transform: 'translateY(-4px) scale(.985)' }, { opacity: 1, transform: 'none' }], { duration: 240, easing: 'cubic-bezier(.2,.9,.25,1)' });
    [...list.children].forEach((row, i) => row.animate([{ opacity: 0, transform: 'translateY(6px)' }, { opacity: 1, transform: 'none' }],
      { duration: 260, delay: 20 + Math.min(160, i * 20), easing: 'cubic-bezier(.2,.9,.25,1)', fill: 'backwards' }));
  }
  soon();
});

/** A word of the title shown bold where it starts with a word that was typed ("sho" in "Shoes and boots"). */
function boldWords(title, typedText) {
  const words = typedText.toLowerCase().split(/\s+/).filter(Boolean);
  const out = [];
  for (const part of title.split(/(\s+)/)) {
    const w = words.find(w => part.toLowerCase().startsWith(w));
    if (w && part.trim()) out.push(el('b', { text: part.slice(0, w.length) }), document.createTextNode(part.slice(w.length)));
    else out.push(document.createTextNode(part));
  }
  return out;
}

/** One row: a page (48: title, then its site and address), a search (36: what was typed, then what the engine adds), a sum, or Go. */
function suggestRow(s, i, lit, typedText) {
  const glyph = g => el('span', { class: 'glyph', text: g });
  const row = el('div', { class: `row ${s.kind}${lit ? ' sel' : ''}`, role: 'option', 'data-i': i });
  const key = el('span', { class: 'key', text: s.kind === 'sum' ? 'Enter copies' : 'Enter' });
  if (s.kind === 'search') {
    const q = s.title || '';
    const t1 = el('span', { class: 't1' });
    if (typedText && q.toLowerCase().startsWith(typedText.toLowerCase()) && q.length > typedText.length)
      t1.append(el('span', { class: 'q', text: q.slice(0, typedText.length) }), el('b', { text: q.slice(typedText.length) }));
    else t1.textContent = q;
    row.append(el('span', { class: 'mk' }, glyph('\uE721')), el('span', { class: 'tx' }, t1), key);
  } else if (s.kind === 'sum') {
    row.append(el('span', { class: 'mk' }, glyph('\uE8EF')), el('span', { class: 'tx' }, el('span', { class: 't1', text: s.title || '' }), el('span', { class: 't2', text: s.detail || '' })), key);
  } else if (s.kind === 'go') {
    row.append(el('span', { class: 'mk' }, glyph(s.glyph || '\uE72A')),
      el('span', { class: 'tx' }, el('span', { class: 't1' }, document.createTextNode(s.title || ''), el('span', { class: 'd', text: '  ' + (s.detail || '') }))), key);
  } else {
    const tag = s.tag === 'tab' ? el('span', { class: 'tag' }, glyph('\uE8A7'), el('span', { text: 'Switch to tab' }))
      : s.tag === 'app' ? el('span', { class: 'tag' }, glyph('\uECA5'), el('span', { text: 'App' }))
      : s.tag === 'star' ? el('span', { class: 'star', title: 'Bookmarked' }, glyph('\uE734')) : null;
    row.append(
      el('span', { class: 'mk' }, s.img ? el('img', { src: s.img, alt: '', width: 16, height: 16 }) : glyph('\uE774')),
      el('span', { class: 'tx' },
        el('span', { class: 't1' }, ...boldWords(s.title || '', typedText)),
        el('span', { class: 't2' }, el('span', { class: 'h', text: s.host || '' }), document.createTextNode(s.path || ''))),
      el('span', { class: 'end' }, key, ...(tag ? [tag] : [])),
      ...(s.forget ? [el('button', { class: 'forget glyph', 'aria-label': 'Forget this page', tabindex: '-1', text: '\uE711' })] : []));
  }
  return row;
}

function light(i) {
  for (const row of $$('#suggest .row')) row.classList.toggle('sel', Number(row.dataset.i) === i);
}
on('suggest-sel', d => light(d.sel));

function closeSuggest() {
  const list = $('#suggest');
  if (list) list.hidden = true;
  omni.classList.remove('marked');
  omni.setAttribute('aria-expanded', 'false');
  soon();
}
