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
    const r = b.getBoundingClientRect();
    send('cmd', { id: b.dataset.cmd, x: r.left, y: r.bottom, w: r.width, ctrl: ev.ctrlKey, shift: ev.shiftKey });
  });
}
// Middle click on back, forward and reload: in a new tab, as in other browsers.
for (const id of ['back', 'forward', 'reload']) $('#' + id).addEventListener('auxclick', ev => { if (ev.button === 1) send('cmd', { id, newTab: true }); });
// Right click on back or forward: the history list.
for (const id of ['back', 'forward']) $('#' + id).addEventListener('contextmenu', ev => {
  ev.preventDefault(); const r = ev.currentTarget.getBoundingClientRect(); send('cmd', { id: id + '-list', x: r.left, y: r.bottom });
});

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
  $('#install-offer').hidden = !s.install;
  const shield = $('#shield');
  shield.hidden = !s.web;
  $('#omni-icon').hidden = !!s.web;
  shield.classList.toggle('off', s.shieldOff);
  $('#shield-count').textContent = s.blocked ? String(s.blocked) : '';
  if (!editing) showAddress();
  showMedia(s.media);
  showDownloads(s.downloads);
  $('#update-dot').hidden = !s.update;
  if (s.profile) { const p = $('#profile-initial'); p.textContent = s.profile.initial || 'P'; p.style.background = s.profile.color || ''; p.style.color = s.profile.ink || ''; }
  $('#capture').hidden = !s.capture;
  if (s.capture) $('#capture-glyphs').textContent = s.capture;
  $('#sound').hidden = !s.sound;
  if (s.sound) $('#sound').textContent = s.sound === 'muted' ? '' : '';
  $('#app-title').hidden = !s.app;
  if (s.app) $('#app-title').textContent = s.app.title || '';
  omni.hidden = !!s.app && !s.appOffSite;
  $('#apps').hidden = $('#profile').hidden = !!s.app;
  soon();
}

function showAddress() {
  const a = state.address || {};
  address.value = a.text || '';
  // While not editing: the site's name stands out, the rest of the address steps back.
  if (a.site) {
    view.replaceChildren(el('span', { class: 'before', text: a.before || '' }), el('span', { class: 'site', text: a.site }), el('span', { class: 'rest', text: a.rest || '' }));
    view.hidden = false; address.classList.add('has-view');
  } else { view.hidden = true; address.classList.remove('has-view'); }
  hint.hidden = !!address.value;
}

function showMedia(m) {
  const b = $('#media');
  b.hidden = !m || m.hidden;
  if (!m) return;
  b.classList.toggle('found', (m.count || 0) > 0);
  $('#media-count').hidden = !(m.count > 1);
  $('#media-count').textContent = m.count > 99 ? '99+' : String(m.count || '');
  $('#media-text').hidden = !m.text;
  $('#media-text').textContent = m.text || '';
  $('#media-quality').hidden = !m.quality;
  $('#media-quality').textContent = m.quality || '';
}

function showDownloads(d) {
  const ring = $('#download-ring');
  ring.hidden = !(d && d.active);
  if (d && d.active) ring.querySelector('.done').style.strokeDashoffset = String(75.4 * (1 - Math.max(0, Math.min(1, d.progress || 0))));
  $('#download-badge').hidden = !(d && d.badge);
  $('#download-badge').textContent = d?.badge ? String(d.badge) : '';
}

// ---- The address box ----

address.addEventListener('focus', () => {
  omni.classList.add('focused');
  editing = true;
  typed = address.value;
  requestAnimationFrame(() => address.select());
  send('omni', { a: 'focus' });
});
address.addEventListener('blur', () => {
  omni.classList.remove('focused');
  editing = false;
  closeSuggest();
  showAddress();
  send('omni', { a: 'blur' });
});
address.addEventListener('input', () => {
  typed = address.value;
  hint.hidden = !!typed;
  hint.classList.toggle('typed', !!typed);
  send('omni', { a: 'type', text: typed });
});
address.addEventListener('keydown', ev => {
  const list = $('#suggest');
  if (ev.key === 'Enter') {
    ev.preventDefault();
    const pick = list?.querySelector('.row.sel');
    send('omni', { a: 'go', text: address.value, pick: pick?.dataset.i != null ? Number(pick.dataset.i) : null, alt: ev.altKey, ctrl: ev.ctrlKey, shift: ev.shiftKey });
    address.blur();
    send('cmd', { id: 'focus-page' });
  } else if (ev.key === 'Escape') {
    ev.preventDefault();
    if (list && !list.hidden) { closeSuggest(); address.value = typed; return; }
    editing = false; showAddress(); address.select();
    if (!address.value) { address.blur(); send('cmd', { id: 'focus-page' }); }
  } else if (ev.key === 'ArrowDown' || ev.key === 'ArrowUp') {
    if (!list || list.hidden) return;
    ev.preventDefault();
    const rows = [...list.querySelectorAll('.row')];
    let i = rows.findIndex(r => r.classList.contains('sel'));
    i = ev.key === 'ArrowDown' ? Math.min(rows.length - 1, i + 1) : Math.max(-1, i - 1);
    rows.forEach((r, j) => r.classList.toggle('sel', j === i));
    address.value = i >= 0 ? rows[i].dataset.fill || typed : typed;
  }
});

/** Focuses the address box (Ctrl+L, F6, a new tab), with everything in it selected. */
on('focus-address', d => {
  address.focus();
  if (d?.text != null) { address.value = d.text; typed = d.text; }
  address.select();
});

// ---- Suggestions under the address box ----

on('suggest', d => {
  let list = $('#suggest');
  if (!d.items?.length || document.activeElement !== address) { closeSuggest(); return; }
  if (!list) { list = el('div', { id: 'suggest', class: 'card', role: 'listbox', 'data-over': '' }); $('#layer').append(list); }
  const r = omni.getBoundingClientRect();
  Object.assign(list.style, { left: `${r.left}px`, top: `${r.bottom + 4}px`, width: `${r.width}px` });
  list.replaceChildren(...d.items.map((s, i) => el('div', { class: 'row' + (i === 0 && d.selectFirst ? ' sel' : ''), role: 'option', 'data-i': i, 'data-fill': s.fill || '' },
    el('span', { class: 'glyph sicon', text: s.glyph || '' }),
    el('span', { class: 'stitle', text: s.title || '' }),
    s.detail ? el('span', { class: 'sdetail', text: s.detail }) : null,
    s.action ? el('span', { class: 'saction', text: s.action }) : null)));
  for (const row of list.querySelectorAll('.row')) {
    row.addEventListener('pointerdown', ev => ev.preventDefault()); // the address box keeps the keyboard
    row.addEventListener('click', () => { send('omni', { a: 'go', text: address.value, pick: Number(row.dataset.i) }); address.blur(); send('cmd', { id: 'focus-page' }); });
  }
  list.hidden = false;
  omni.setAttribute('aria-expanded', 'true');
  soon();
});

function closeSuggest() {
  const list = $('#suggest');
  if (list) list.hidden = true;
  omni.setAttribute('aria-expanded', 'false');
  soon();
}
