// Prism Mini View widget (new UI by Luma), now part of Vireo: your favourites, search, profile and options.
// Uses the existing Prism engine through window.prism (see src/main/preload.js).
import { GOOGLE_APPS, APP_MAP } from './apps.js';

const $ = (s) => document.querySelector(s);
const api = window.prism;
const ICONS = 'app-icons/';
const DARK_ICONS = new Set([]); // the 2026 icons are all in colour (NotebookLM's used to be black and was inverted)
const DEFAULT_FAVS = ['gmail', 'drive', 'youtube', 'gemini', 'maps', 'calendar', 'photos', 'meet', 'docs', 'keep', 'translate', 'news'];

let prefs = {};
let profile = null;
let openIds = new Set();

const ui = () => prefs.lumaWidget || {};
const favs = () => (ui().favs || DEFAULT_FAVS).filter((id) => APP_MAP[id]);
// Sites installed as apps in Vireo ("Install this site as an app"): they show here too, with their own icons.
let userApps = [];
function useUserApps(list) {
  for (const a of userApps) if (APP_MAP[a.id] === a) delete APP_MAP[a.id];
  userApps = (list || []).map((a) => ({ ...a, category: 'Installed', user: true }));
  for (const a of userApps) if (!APP_MAP[a.id]) APP_MAP[a.id] = a;
}
// What the grid shows: every app (the default) or only your favourites and the sites you installed.
const homeAll = () => ui().home !== 'favs';
const allApps = () => [...userApps, ...GOOGLE_APPS];
// "Order by use" (Vireo's own setting): the favourites by real use (launches and visits, worked out by Vireo on this
// computer), the most used first; apps never used keep your order after them. Off: your own order, untouched.
const shownFavs = () => {
  const list = favs();
  if (!prefs.orderByUse) return list;
  const use = prefs.appUse || {};
  return list.map((id, i) => ({ id, i, s: use[id] || 0 })).sort((a, b) => b.s - a.s || a.i - b.i).map((x) => x.id);
};
function saveUi(patch) {
  prefs.lumaWidget = { ...ui(), ...patch };
  api.savePrefs({ lumaWidget: prefs.lumaWidget });
}

/* ---------- helpers ---------- */
function iconImg(a) {
  const img = new Image();
  img.alt = '';
  img.draggable = false;
  if (a.user && a.icon) {
    img.src = a.icon;
  } else if (a.id === 'account' && profile?.avatarDataUrl) {
    img.src = profile.avatarDataUrl;
    img.className = 'round';
  } else {
    img.src = ICONS + a.id + '.png';
    if (DARK_ICONS.has(a.id)) img.className = 'dark';
    img.onerror = () => { img.onerror = null; img.src = ICONS + 'search.png'; };
  }
  return img;
}
let toastT;
function toast(msg) {
  const t = $('#toast');
  t.textContent = msg;
  t.classList.add('on');
  clearTimeout(toastT);
  toastT = setTimeout(() => t.classList.remove('on'), 2200);
}
function launch(a, extra = {}) {
  // "Open apps in Zen": a new tab in your Zen Browser instead of a Prism window
  if (ui().openInZen && zenOk && !extra.forceNew) return api.openInZen(extra.url || a.url);
  return api.launchApp({ id: a.id, name: a.name, url: a.url, accent: a.accent, ...extra });
}
let zenOk = false;
let installedIds = new Set();
async function refreshInstalled() { installedIds = new Set((await api.getInstalledApps?.().catch(() => [])) || []); }

/* Drag a tile out of the widget and let go: the app opens in its own window right there. */
function dragOut(b, a) {
  let start = null;
  b.addEventListener('pointerdown', (e) => {
    if (e.button !== 0) return;
    start = { x: e.clientX, y: e.clientY, id: e.pointerId, moved: false };
  });
  b.addEventListener('pointermove', (e) => {
    if (!start || e.pointerId !== start.id) return;
    if (!start.moved && Math.hypot(e.clientX - start.x, e.clientY - start.y) > 6) {
      start.moved = true;
      b.setPointerCapture(e.pointerId); // keep following the pointer past the widget's edge
      b.classList.add('lifting');
    }
  });
  const end = (e) => {
    if (!start || e.pointerId !== start.id) return;
    const s = start; start = null;
    b.classList.remove('lifting');
    if (!s.moved) return;
    b.dataset.dragged = '1';
    setTimeout(() => delete b.dataset.dragged, 0);
    const outside = e.clientX < 0 || e.clientY < 0 || e.clientX > innerWidth || e.clientY > innerHeight;
    if (outside && e.type === 'pointerup') launch(a, { at: [e.screenX, e.screenY] });
  };
  b.addEventListener('pointerup', end);
  b.addEventListener('pointercancel', end);
}

/* ---------- tiles ---------- */
function tile(a, i) {
  const b = document.createElement('button');
  b.className = 'app enter' + (openIds.has(a.id) ? ' running' : '');
  b.dataset.id = a.id;
  b.title = a.name;
  b.style.setProperty('--c', a.accent || '#8ab4f8');
  b.style.setProperty('--d', Math.min(i, 24) * 24 + 'ms'); // flow: 24 ms apart (water)
  const icon = document.createElement('span');
  icon.className = 'icon';
  icon.append(iconImg(a));
  const label = document.createElement('span');
  label.className = 'label';
  label.textContent = a.name;
  const dot = document.createElement('span');
  dot.className = 'dot';
  b.append(icon, label, dot);
  b.addEventListener('click', () => {
    if (b.dataset.dragged) { delete b.dataset.dragged; return; } // it was dropped somewhere, not clicked
    b.classList.remove('launch'); void b.offsetWidth; b.classList.add('launch');
    launch(a);
  });
  dragOut(b, a);
  b.addEventListener('contextmenu', (e) => { e.preventDefault(); showMenu(e, a.id); });
  return b;
}

function render() {
  const box = $('#content');
  delete box.dataset.all;
  delete box.dataset.searching;
  box.innerHTML = '';
  const grid = document.createElement('div');
  grid.className = 'grid';
  if (homeAll()) {
    allApps().forEach((a, i) => grid.append(tile(a, i)));
    box.append(grid);
    filter(true);
    fitWindow();
    return;
  }
  const shown = shownFavs();
  [...shown, ...userApps.map((a) => a.id).filter((id) => !shown.includes(id))].map((id) => APP_MAP[id]).forEach((a, i) => grid.append(tile(a, i)));
  const more = document.createElement('button');
  more.className = 'app more enter';
  more.title = 'Find more Google apps';
  more.style.setProperty('--d', Math.min(favs().length, 24) * 24 + 'ms');
  more.innerHTML = '<span class="icon"><span class="plus"></span></span><span class="label">More</span>';
  more.addEventListener('click', () => { $('#q').focus(); showAll(); });
  grid.append(more);
  box.append(grid);
  filter(true);
  fitWindow();
}

function showAll() {
  const box = $('#content');
  box.dataset.searching = '1';
  box.dataset.all = '1';
  box.innerHTML = '';
  const grid = document.createElement('div');
  grid.className = 'grid';
  allApps().forEach((a, i) => grid.append(tile(a, i)));
  box.append(grid);
  filter(true);
  fitWindow();
}

/* ---------- fit the window to its content: 4 icons across, no empty space ---------- */
const COLS = 4;
let fitT;
function fitWindow() {
  clearTimeout(fitT);
  fitT = setTimeout(() => {
    if (!api.fitWidget) return;
    const cell = parseFloat(getComputedStyle(document.body).getPropertyValue('--cell')) || 86;
    const width = Math.round(COLS * cell + 20 + 12);                      // grid + side padding
    const content = $('#content');
    const top = $('#wrap').offsetTop;                                     // header + search
    const rows = Math.ceil(content.querySelectorAll('.app:not(.gone)').length / COLS) || 1;
    const first = content.querySelector('.app:not(.gone)');
    const rowH = first ? first.offsetHeight + 4 : cell; // offsetHeight ignores the entrance animation's scale
    const searching = !!content.dataset.searching || homeAll();
    let height = Math.round(top + Math.min(rows, searching ? 5 : 99) * rowH + 30);
    // Options open: tall enough for the whole panel (with a short grid its last rows fell below the window).
    const prefs = $('#prefs');
    if (!prefs.hidden && !prefs.classList.contains('closing')) height = Math.max(height, prefs.offsetTop + prefs.offsetHeight + 12);
    api.fitWidget(width, height);
  }, 30);
}

/* ---------- search ---------- */
function filter(instant) {
  const q = $('#q').value.trim().toLowerCase();
  const box = $('#content');
  if (q && !box.dataset.searching) {
    box.dataset.searching = '1';
    box.innerHTML = '';
    const grid = document.createElement('div');
    grid.className = 'grid';
    allApps().forEach((a, i) => grid.append(tile(a, i)));
    box.append(grid);
  } else if (!q && box.dataset.searching && !box.dataset.all) {
    return render();
  }
  const items = [...box.querySelectorAll('.app')];
  const before = new Map(items.map((el) => [el, el.getBoundingClientRect()]));
  let shown = 0;
  items.forEach((el) => {
    const a = APP_MAP[el.dataset.id];
    const hit = !q || a.name.toLowerCase().includes(q) || a.id.includes(q) || (a.category || '').toLowerCase().includes(q);
    el.classList.toggle('gone', !hit);
    if (hit) shown++;
  });
  box.querySelector('.empty')?.remove();
  if (q && !shown) {
    const e = document.createElement('div');
    e.className = 'empty';
    e.textContent = `No app matches — press Enter to search the web for “${$('#q').value.trim()}”`;
    box.append(e);
  }
  if (instant) return;
  items.forEach((el) => {
    if (el.classList.contains('gone')) return;
    const b = before.get(el), r = el.getBoundingClientRect();
    if (!b.width) return;
    const dx = b.left - r.left, dy = b.top - r.top;
    if (dx || dy) el.animate([{ transform: `translate(${dx}px, ${dy}px)` }, { transform: 'none' }], { duration: 460, easing: 'cubic-bezier(.22,1.06,.36,1)' });
  });
}

/* ---------- right-click menu ---------- */
function showMenu(e, id) {
  closeMenus();
  const a = APP_MAP[id];
  const m = $('#menu');
  m.innerHTML = '';
  const head = document.createElement('div');
  head.className = 'mh';
  head.append(iconImg(a), document.createTextNode(a.name));
  m.append(head);
  const item = (label, fn, check) => {
    const b = document.createElement('button');
    b.append(document.createTextNode(label));
    if (check !== undefined) { const c = document.createElement('span'); c.className = 'chk' + (check ? ' on' : ''); b.append(c); }
    b.addEventListener('click', () => { closeMenus(); fn(); });
    m.append(b);
  };
  item('Open', () => launch(a));
  item('Open in a new window', () => launch(a, { forceNew: true }));
  if (openIds.has(id)) item('Close app', () => api.closeApp(id));
  if (installedIds.has(id)) item('Uninstall app', async () => {
    if (await api.uninstallApp(id)) { installedIds.delete(id); toast(`${a.name} is no longer installed`); }
  });
  else item('Install app', async () => {
    if (await api.installApp(id)) { installedIds.add(id); toast(`${a.name} is installed: Start menu`); }
    else toast(`${a.name} could not be installed`);
  });
  m.append(document.createElement('hr'));
  const fav = favs().includes(id);
  item('Favorite', () => {
    saveUi({ favs: fav ? favs().filter((x) => x !== id) : [...favs(), id] });
    toast(fav ? `${a.name} removed from favorites` : `${a.name} added to favorites`);
    if (!$('#content').dataset.searching) render();
  }, fav);
  m.hidden = false;
  const w = m.offsetWidth, h = m.offsetHeight;
  m.style.left = Math.min(e.clientX, innerWidth - w - 8) + 'px';
  m.style.top = Math.min(e.clientY, innerHeight - h - 8) + 'px';
}

/* ---------- profile (detected from your signed-in Google session) ---------- */
function showProfile(p) {
  profile = p && (p.name || p.email) ? p : null;
  const img = $('#avatarImg');
  img.onload = () => img.classList.add('on');
  if (profile) {
    $('#pName').textContent = profile.name || profile.email.split('@')[0];
    $('#pMail').textContent = profile.email || 'Google Account';
    img.src = profile.avatarDataUrl || ICONS + 'account.png';
    $('#acctState').textContent = profile.email || profile.name;
    $('#acctBtn').textContent = 'Switch';
    $('#acctBtn').classList.add('ghost');
  } else {
    // Short enough for the header beside its five buttons (nothing cut off with "...").
    $('#pName').textContent = 'Sign in';
    $('#pMail').textContent = 'for all your apps';
    img.src = ICONS + 'search.png';
    $('#acctState').textContent = 'Not signed in';
    $('#acctBtn').textContent = 'Sign in';
    $('#acctBtn').classList.remove('ghost');
  }
  const acc = document.querySelector('.app[data-id="account"] .icon');
  if (acc) { acc.innerHTML = ''; acc.append(iconImg(APP_MAP.account)); }
}
function openSignIn() {
  launch(APP_MAP.account, { url: 'https://accounts.google.com/AddSession?continue=https%3A%2F%2Fmyaccount.google.com%2F' });
}

/* ---------- options ---------- */
function placeThumb(seg) {
  const on = seg.querySelector('button.on');
  const th = seg.querySelector('.thumb');
  if (!on) return;
  th.style.width = on.offsetWidth + 'px';
  th.style.transform = `translateX(${on.offsetLeft}px)`;
}
function applyUi() {
  document.body.dataset.size = ui().size || 'm';
  document.body.classList.toggle('no-names', ui().names === false);
  document.body.classList.toggle('no-glow', ui().glow === false);
  document.querySelectorAll('#segSize button').forEach((b) => b.classList.toggle('on', b.dataset.v === (ui().size || 'm')));
  document.querySelectorAll('#segHome button').forEach((b) => b.classList.toggle('on', b.dataset.v === (homeAll() ? 'all' : 'favs')));
  $('#swNames').classList.toggle('on', ui().names !== false);
  $('#swGlow').classList.toggle('on', ui().glow !== false);
  $('#swOrder').classList.toggle('on', !!prefs.orderByUse);
  $('#swStartup').classList.toggle('on', prefs.launchOnStartup !== false);
  $('#swTray').classList.toggle('on', prefs.closeToTray !== false);
  $('#swTop').classList.toggle('on', !!prefs.widgetAlwaysOnTop);
  $('#swZen').classList.toggle('on', !!ui().openInZen);
  $('#rowZen').hidden = !zenOk;
  if (!$('#prefs').hidden) { placeThumb($('#segSize')); placeThumb($('#segHome')); }
}
function setUi(k, v) {
  const before = new Map([...document.querySelectorAll('.app:not(.gone)')].map((el) => [el, el.getBoundingClientRect()]));
  saveUi({ [k]: v });
  applyUi();
  fitWindow();
  before.forEach((b, el) => {
    const r = el.getBoundingClientRect();
    const dx = b.left - r.left, dy = b.top - r.top;
    if (dx || dy) el.animate([{ transform: `translate(${dx}px, ${dy}px)` }, { transform: 'none' }], { duration: 500, easing: 'cubic-bezier(.22,1.06,.36,1)' });
  });
}
function togglePrefs(force) {
  const p = $('#prefs');
  const open = force ?? p.hidden;
  if (open) {
    p.classList.remove('closing'); p.hidden = false; $('#btnPrefs').classList.add('on');
    requestAnimationFrame(() => { placeThumb($('#segSize')); placeThumb($('#segHome')); });
    fitWindow();
    return;
  }
  if (p.hidden) return;
  $('#btnPrefs').classList.remove('on');
  p.classList.add('closing');
  setTimeout(() => { p.hidden = true; p.classList.remove('closing'); fitWindow(); }, 190);
}
function closeMenus() { $('#menu').hidden = true; togglePrefs(false); }

/* ---------- wiring ---------- */
$('#btnMin').addEventListener('click', () => api.minimize());
$('#btnClose').addEventListener('click', () => api.close());
$('#btnPrefs').addEventListener('click', (e) => { e.stopPropagation(); $('#menu').hidden = true; togglePrefs(); });
document.addEventListener('mousedown', (e) => {
  if (!e.target.closest('#prefs') && !e.target.closest('#btnPrefs')) togglePrefs(false);
  if (!e.target.closest('#menu')) $('#menu').hidden = true;
});
document.querySelector('#profile .avatar').addEventListener('click', () => (profile ? launch(APP_MAP.account) : openSignIn()));
$('#acctBtn').addEventListener('click', () => { togglePrefs(false); openSignIn(); });
$('#btnBrowser').addEventListener('click', () => { togglePrefs(false); api.openPrimaryBrowser(''); });
$('#btnDefault').addEventListener('click', async () => { togglePrefs(false); await api.setDefaultBrowser(); toast('In Windows Settings, choose Vireo for links (HTTP/HTTPS)'); });
document.querySelectorAll('#segSize button').forEach((b) => b.addEventListener('click', () => setUi('size', b.dataset.v)));
document.querySelectorAll('#segHome button').forEach((b) => b.addEventListener('click', () => {
  saveUi({ home: b.dataset.v });
  applyUi();
  if (!$('#content').dataset.searching || $('#content').dataset.all) render();
}));
// Add a site: its address, then Vireo opens it in the browser with the install window ready (name and icon from the site).
$('#btnAddSite').addEventListener('click', () => {
  const row = $('#addSiteRow');
  row.hidden = !row.hidden;
  if (!row.hidden) requestAnimationFrame(() => $('#addSiteUrl').focus());
});
async function addSite() {
  const v = $('#addSiteUrl').value.trim();
  if (!v) return;
  if (await api.addSite?.(v)) { $('#addSiteUrl').value = ''; $('#addSiteRow').hidden = true; togglePrefs(false); toast('Opening it in Vireo: install it from there'); }
  else toast('Type a site address, like example.com');
}
$('#btnAddSiteGo').addEventListener('click', addSite);
$('#addSiteUrl').addEventListener('keydown', (e) => { if (e.key === 'Enter') addSite(); if (e.key === 'Escape') { $('#addSiteRow').hidden = true; } e.stopPropagation(); });
$('#btnPin').addEventListener('click', async () => {
  togglePrefs(false);
  // Pinned at once; if Windows would not take it, Apps' own button is on the taskbar for a right-click.
  toast(await api.pinToTaskbar?.() ? 'Vireo Apps is pinned to the taskbar' : 'Right-click Vireo Apps on the taskbar, then Pin to taskbar');
});
$('#swNames').addEventListener('click', () => setUi('names', ui().names === false));
$('#swGlow').addEventListener('click', () => setUi('glow', ui().glow === false));
$('#swOrder').addEventListener('click', async () => {
  prefs.orderByUse = !prefs.orderByUse;
  await api.savePrefs({ orderByUse: prefs.orderByUse });
  if (prefs.orderByUse) prefs = { ...prefs, appUse: ((await api.getPrefs()) || {}).appUse || {} }; // the latest use
  applyUi();
  // The tiles glide to their new places (as Icon size does).
  const before = new Map([...document.querySelectorAll('#content .app')].map((el) => [el.dataset.id, el.getBoundingClientRect()]));
  if ($('#content').dataset.searching) return;
  render();
  document.querySelectorAll('#content .app').forEach((el) => {
    const b = before.get(el.dataset.id);
    if (!b) return;
    const r = el.getBoundingClientRect();
    el.classList.remove('enter');
    const dx = b.left - r.left, dy = b.top - r.top;
    if (dx || dy) el.animate([{ transform: `translate(${dx}px, ${dy}px)` }, { transform: 'none' }], { duration: 500, easing: 'cubic-bezier(.22,1.06,.36,1)' });
  });
});
$('#swZen').addEventListener('click', () => { saveUi({ openInZen: !ui().openInZen }); applyUi(); toast(ui().openInZen ? 'Apps will open in Zen' : 'Apps will open in Vireo'); });
$('#swTray').addEventListener('click', async () => { prefs.closeToTray = prefs.closeToTray === false; await api.savePrefs({ closeToTray: prefs.closeToTray }); applyUi(); });
$('#btnQuit').addEventListener('click', () => { togglePrefs(false); api.quit(); });
$('#swStartup').addEventListener('click', async () => { prefs.launchOnStartup = prefs.launchOnStartup === false; await api.savePrefs({ launchOnStartup: prefs.launchOnStartup }); applyUi(); });
$('#swTop').addEventListener('click', async () => { const r = await api.setAlwaysOnTop(!prefs.widgetAlwaysOnTop); prefs.widgetAlwaysOnTop = typeof r === 'boolean' ? r : !prefs.widgetAlwaysOnTop; applyUi(); });
$('#q').addEventListener('input', () => { filter(false); fitWindow(); });
$('#q').addEventListener('keydown', (e) => {
  if (e.key === 'Enter') {
    const q = $('#q').value.trim();
    const hit = document.querySelector('#content .app:not(.gone):not(.more)');
    if (hit && q) hit.click();
    else if (q) {
      // An address opens as it is; words are searched with the search engine chosen in Vireo (the browser decides).
      const url = q;
      if (ui().openInZen && zenOk) api.openInZen(url); else api.openPrimaryBrowser(url);
      $('#q').value = ''; render();
    }
  }
  if (e.key === 'Escape') { $('#q').value = ''; render(); $('#q').blur(); }
});
document.addEventListener('keydown', (e) => {
  if (e.key === 'Escape') closeMenus();
  if (e.target === $('#q') || e.target.tagName === 'INPUT' || e.ctrlKey || e.altKey || e.metaKey) return;
  if (e.key.length === 1 && /\S/.test(e.key)) $('#q').focus();
});
window.addEventListener('blur', () => { $('#menu').hidden = true; });

api.onProfileUpdated?.((p) => showProfile(p));
api.onOpenAppsChanged?.((ids) => {
  openIds = new Set(ids || []);
  document.querySelectorAll('.app').forEach((el) => el.classList.toggle('running', openIds.has(el.dataset.id)));
});
api.onLiveAccent?.((hex) => { if (hex) document.body.style.setProperty('--accent', hex); });
api.onPrefsUpdated?.((p) => { if (p) { prefs = { ...prefs, ...p }; applyUi(); } });
// A site installed or removed in Vireo: the grid follows.
api.onUserApps?.((list) => { useUserApps(list); refreshInstalled().then(() => { if (!$('#content').dataset.searching) render(); }); });
// "Order by use": the order is brought up to date when the widget comes back, never while you look at it.
document.addEventListener('visibilitychange', async () => {
  if (document.hidden || $('#content').dataset.searching) return;
  const fresh = (await api.getPrefs()) || {};
  const was = shownFavs().join();
  prefs = { ...prefs, orderByUse: fresh.orderByUse, appUse: fresh.appUse || {} };
  applyUi();
  if (shownFavs().join() !== was) render();
});

(async () => {
  prefs = (await api.getPrefs()) || {};
  useUserApps(prefs.userApps);
  zenOk = !!(await api.zenAvailable?.().catch(() => false));
  openIds = new Set((await api.getOpenApps().catch(() => [])) || []);
  await refreshInstalled();
  const accent = await api.getLiveAccent?.().catch(() => null);
  if (accent) document.body.style.setProperty('--accent', accent);
  const ink = await api.getAccentInk?.().catch(() => null); // what reads on the accent (dark on Vireo's teal)
  if (ink) document.body.style.setProperty('--accent-ink', ink);
  applyUi();
  showProfile(prefs.userProfile);
  render();
})();
