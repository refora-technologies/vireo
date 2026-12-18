// Apps (from Chethiya's Prism app), part of Vireo: your favourites, search, profile and options.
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
  if ($('#content').dataset.all) setTimeout(backToFavs, 400); // the app is opening: your favourites are what you come back to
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
  // Opened from "+" on your favourites: a plain way back (Escape, launching an app or hiding Apps go back too).
  if (!homeAll()) {
    const back = document.createElement('button');
    back.className = 'back-row';
    back.innerHTML = '<span class="arrow" aria-hidden="true"></span><span>Favorites</span>';
    back.addEventListener('click', () => backToFavs());
    box.append(back);
  }
  const grid = document.createElement('div');
  grid.className = 'grid';
  allApps().forEach((a, i) => grid.append(tile(a, i)));
  box.append(grid);
  filter(true);
  fitWindow();
}

/** Back from every app (opened from "+") to your favourites. */
function backToFavs() {
  if (homeAll()) return;
  const box = $('#content');
  if (!box.dataset.all && !box.dataset.searching) return;
  $('#q').value = '';
  render();
}

/* ---------- fit the window to its content: 4 icons across, no empty space ---------- */
const COLS = 4;
let fitT, lastHeight = 0;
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
    const backRow = content.querySelector('.back-row');
    let height = Math.round(top + Math.min(rows, searching ? 5 : 99) * rowH + 30 + (backRow ? backRow.offsetHeight + 4 : 0));
    const bar = $('#pbar');
    if (!bar.hidden) { const m = getComputedStyle(bar); height += bar.offsetHeight + parseFloat(m.marginTop) + parseFloat(m.marginBottom); }
    // Vireo's Now playing Island opens over the apps: room for the open card under its pill (nowplaying.js).
    height = Math.max(height, window.vireoNeedHeight?.() || 0);
    // Options are a page inside the window: it keeps the height it had (its list scrolls); only the width follows the icon size.
    const prefs = $('#prefs');
    if (!prefs.hidden && lastHeight) height = lastHeight; else lastHeight = height;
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

/* ---------- profiles: Apps shows one profile's apps at a time; the bar along the bottom switches ---------- */
let profiles = null; // { shown, list: [{ id, name, color, initial, apps, status }] }, only with two or more profiles
const shownProfile = () => profiles?.list.find((p) => p.id === profiles.shown);

function useProfiles(data) {
  const before = profiles?.shown;
  profiles = data && data.list && data.list.length > 1 ? data : null;
  document.body.classList.toggle('multi', !!profiles);
  $('#pbar').hidden = !profiles;
  if (!profiles) { toggleSheet(false); if (before !== undefined) showProfile(profile); fitWindow(); return; }
  // The shown profile's colour: the glow and the switches.
  document.body.style.setProperty('--accent', shownProfile().color);
  document.body.style.setProperty('--accent-ink', '#0A0D0C');
  headerForProfile();
  layoutBar();
  if (!$('#psheet').hidden) renderSheet();
  // Another profile: its grid comes in from the side it was picked on.
  if (before !== undefined && before !== profiles.shown && !matchMedia('(prefers-reduced-motion: reduce)').matches) {
    const from = profiles.list.findIndex((p) => p.id === before), to = profiles.list.findIndex((p) => p.id === profiles.shown);
    $('#content').animate([{ opacity: 0, transform: `translateX(${to > from ? 28 : -28}px)` }, { opacity: 1, transform: 'none' }], { duration: 320, easing: 'cubic-bezier(.2,.8,.2,1)' });
  }
  fitWindow();
}

/** The header says whose apps these are: the profile's name, and the account signed in, if any. */
function headerForProfile() {
  const me = shownProfile();
  if (!me) return;
  $('#pName').textContent = me.name;
  // Under the profile's name: its own Google account, or that it has none (never another profile's).
  if (!profile) $('#pMail').textContent = 'Not signed in';
  $('#profile').title = `${me.name}'s apps. Click for all profiles.`;
}

function pickProfile(id) {
  toggleSheet(false);
  if (!profiles || id === profiles.shown) return;
  api.showProfile?.(id);
}

function faceButton(p, named) {
  const b = document.createElement('button');
  b.className = 'pf' + (p.id === profiles.shown ? ' on' : '') + (named ? ' named' : '');
  b.style.setProperty('--pc', p.color);
  b.title = `${p.name}: ${p.status}`;
  b.setAttribute('aria-label', `${p.name}, ${p.status}`);
  if (p.id === profiles.shown) b.setAttribute('aria-current', 'true');
  const f = document.createElement('span');
  f.className = 'face';
  f.textContent = p.initial;
  b.append(f);
  if (named) { const n = document.createElement('span'); n.className = 'pn'; n.textContent = p.name; b.append(n); }
  b.addEventListener('click', () => pickProfile(p.id));
  return b;
}

/**
 * The bar fits by measuring, not by counting: every profile with its name first; names go from the right (the shown one
 * keeps its own) until it fits; then faces fold, from the right, behind "+N".
 */
function layoutBar() {
  const bar = $('#pbar');
  if (!profiles || bar.hidden) return;
  const list = profiles.list;
  const others = list.filter((p) => p.id !== profiles.shown);
  const build = (unnamed, folded) => {
    const hide = new Set(others.slice(others.length - folded).map((p) => p.id));
    const bare = new Set(others.slice(Math.max(0, others.length - unnamed)).map((p) => p.id));
    const kids = list.filter((p) => !hide.has(p.id)).map((p) => faceButton(p, !bare.has(p.id)));
    const more = document.createElement('button');
    more.className = 'pf more';
    if (folded > 0) { more.textContent = `+${folded}`; more.title = 'All profiles'; more.addEventListener('click', () => toggleSheet()); }
    else { more.textContent = '+'; more.title = 'Add a profile'; more.addEventListener('click', () => api.addProfile?.()); }
    more.setAttribute('aria-label', more.title);
    bar.replaceChildren(...kids, more);
  };
  const fits = () => bar.scrollWidth <= bar.clientWidth + 1;
  for (let unnamed = 0; unnamed <= others.length; unnamed++) { build(unnamed, 0); if (fits()) return; }
  for (let folded = 1; folded <= others.length; folded++) { build(others.length, folded); if (fits()) return; }
}

/** The full list: a sheet rising from the bar, with each profile, its apps and what is open, and the ways out. */
function toggleSheet(show) {
  const sheet = $('#psheet');
  const open = show ?? sheet.hidden;
  if (!profiles && open) return;
  sheet.hidden = !open;
  document.body.classList.toggle('sheet-open', open);
  if (open) { renderSheet(); sheet.querySelector('button')?.focus(); }
}

function renderSheet() {
  const sheet = $('#psheet');
  if (!profiles) return;
  const rows = profiles.list.map((p, i) => {
    const r = document.createElement('button');
    r.className = 'prow' + (p.id === profiles.shown ? ' on' : '');
    r.style.setProperty('--pc', p.color);
    const f = document.createElement('span'); f.className = 'face'; f.textContent = p.initial;
    const t = document.createElement('span'); t.className = 'pt';
    const n = document.createElement('span'); n.className = 'pn'; n.textContent = p.name;
    const s = document.createElement('span'); s.className = 'ps'; s.textContent = `${p.apps === 0 ? 'No apps added' : p.apps === 1 ? '1 app added' : p.apps + ' apps added'} · ${p.status}`;
    t.append(n, s);
    const k = document.createElement('span'); k.className = 'pk'; k.textContent = i < 9 ? `Ctrl+${i + 1}` : '';
    r.append(f, t, k);
    r.addEventListener('click', () => pickProfile(p.id));
    return r;
  });
  const me = shownProfile();
  const actions = document.createElement('div');
  actions.className = 'pact';
  const browser = document.createElement('button');
  browser.className = 'pill ghost';
  browser.textContent = `Open ${me.name}'s browser`;
  browser.addEventListener('click', () => { toggleSheet(false); api.openProfileBrowser?.(me.id); });
  const add = document.createElement('button');
  add.className = 'pill ghost';
  add.textContent = 'Add a profile';
  add.addEventListener('click', () => { toggleSheet(false); api.addProfile?.(); });
  actions.append(browser, add);
  sheet.replaceChildren(...rows, actions);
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
  if (profiles) headerForProfile();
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
  const open = force ?? (p.hidden || p.classList.contains('warming')); // being drawn ahead counts as closed
  if (open) {
    // Opened while being drawn ahead: it is already laid out and drawn in its place, so it shows at once. Starting the
    // slide from there left it stuck on the slide's first frame (off to the side, see-through) for a second or more.
    const drawn = p.classList.contains('warming');
    p.style.animation = drawn ? 'none' : '';
    if (drawn) { clearTimeout(prefsWarmTimer); document.documentElement.dataset.prefsWarm = 'opened'; }
    p.classList.remove('closing', 'warming'); p.classList.add('arriving'); p.hidden = false; p.scrollTop = 0; $('#btnPrefs').classList.add('on');
    // The previews come one after another once the page is in place (.24 s): drawn together, they held the screen still.
    clearTimeout(p._arrived);
    const thumbs = [...p.querySelectorAll('.np-thumb')];
    thumbs.forEach((t) => t.classList.add('waiting'));
    p._arrived = setTimeout(() => {
      p.classList.remove('arriving');
      thumbs.forEach((t, i) => setTimeout(() => t.classList.remove('waiting'), i * 50));
    }, 250);
    requestAnimationFrame(() => { placeThumb($('#segSize')); placeThumb($('#segHome')); $('#btnPrefsBack').focus({ preventScroll: true }); });
    fitWindow();
    return;
  }
  if (p.hidden) return;
  if (p.classList.contains('warming')) { p.hidden = true; p.classList.remove('warming'); return; } // drawn ahead, never shown
  $('#btnPrefs').classList.remove('on');
  p.style.animation = ''; // its own slide out (and the next opening slides in again)
  p.classList.add('closing');
  setTimeout(() => { p.hidden = true; p.classList.remove('closing'); fitWindow(); }, 190);
}
function closeMenus() { $('#menu').hidden = true; togglePrefs(false); }

/* Options drawn once before they are first opened: the first opening built and drew the page, with its seven small live
   players, in the click's frames and stood still for almost half a second on a slow computer; later ones were smooth.
   So once Apps is up and quiet, the page is laid out and drawn for a few frames at 1% (not seen, not clickable), then
   hidden again. */
let prefsWarmed = false, prefsWarmTimer = 0, lastInput = 0;
// The warm-up never runs while you use Apps: scrolling the list while the page was being drawn made the scroll stutter.
// It waits for 1.5 s without wheel, click or key, and anything you do while it draws stops it; it tries again later.
const QUIET_MS = 1500;
function noteInput() {
  lastInput = performance.now();
  const p = $('#prefs');
  if (p.classList.contains('warming')) {
    p.hidden = true; p.classList.remove('warming');
    clearTimeout(prefsWarmTimer);
    prefsWarmed = false;
    document.documentElement.dataset.prefsWarm = 'stopped';
    warmPrefsSoon();
  }
}
for (const ev of ['wheel', 'pointerdown', 'keydown', 'touchstart']) addEventListener(ev, noteInput, { capture: true, passive: true });
function warmPrefs() {
  const p = $('#prefs');
  if (prefsWarmed || !p.hidden || document.hidden || document.documentElement.dataset.noPrefsWarm) return;
  const quietFor = performance.now() - lastInput;
  if (quietFor < QUIET_MS) { setTimeout(warmPrefsIdle, QUIET_MS - quietFor + 50); return; }
  prefsWarmed = true;
  document.documentElement.dataset.prefsWarm = 'drawing';
  p.classList.add('warming');
  p.hidden = false;
  document.dispatchEvent(new Event('vireo:prefs-shown'));
  // Long enough for the drawing itself, which the graphics engine does apart from the page's frames (the glass in some
  // previews is set up the first time it is drawn).
  clearTimeout(prefsWarmTimer);
  prefsWarmTimer = setTimeout(() => {
    if (!p.classList.contains('warming')) return; // opened for real meanwhile
    p.hidden = true;
    p.classList.remove('warming');
    document.documentElement.dataset.prefsWarm = 'done';
  }, 600);
}
function warmPrefsIdle() { window.requestIdleCallback ? requestIdleCallback(warmPrefs, { timeout: 2500 }) : warmPrefs(); }
function warmPrefsSoon() { setTimeout(warmPrefsIdle, 1200); }

/* ---------- wiring ---------- */
$('#btnMin').addEventListener('click', () => api.minimize());
$('#btnClose').addEventListener('click', () => api.close());
$('#btnPrefs').addEventListener('click', (e) => { e.stopPropagation(); $('#menu').hidden = true; togglePrefs(); });
$('#btnPrefsBack').addEventListener('click', (e) => { e.stopPropagation(); togglePrefs(false); });
document.addEventListener('mousedown', (e) => {
  if (!e.target.closest('#prefs') && !e.target.closest('#btnPrefs')) togglePrefs(false);
  if (!e.target.closest('#menu')) $('#menu').hidden = true;
});
document.querySelector('#profile .avatar').addEventListener('click', () => (profiles ? toggleSheet() : profile ? launch(APP_MAP.account) : openSignIn()));
document.querySelector('#profile .who').addEventListener('click', () => { if (profiles) toggleSheet(); });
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
  // Pinned at once; if Windows would not take it, from Start (Apps never shows as a running app on the taskbar).
  toast(await api.pinToTaskbar?.() ? 'Vireo Apps is pinned to the taskbar' : 'Windows did not pin it: find Vireo Apps in Start, right-click it, then Pin to taskbar');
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
  // Profiles: Ctrl+1..9 shows that profile's apps, Ctrl+Tab and Ctrl+Shift+Tab go round them.
  if (profiles && e.ctrlKey && !e.altKey && /^[1-9]$/.test(e.key)) { e.preventDefault(); const p = profiles.list[+e.key - 1]; if (p) pickProfile(p.id); return; }
  if (profiles && e.ctrlKey && e.key === 'Tab') {
    e.preventDefault();
    const i = profiles.list.findIndex((p) => p.id === profiles.shown), n = profiles.list.length;
    pickProfile(profiles.list[(i + (e.shiftKey ? n - 1 : 1)) % n].id);
    return;
  }
  if (e.key === 'Escape' && !$('#psheet').hidden) { toggleSheet(false); return; }
  if (e.key === 'Escape') closeMenus();
  if (e.target === $('#q') || e.target.tagName === 'INPUT' || e.ctrlKey || e.altKey || e.metaKey) return;
  if (!$('#prefs').hidden) return; // typing on the Options page does not jump to the search behind it
  if (e.key.length === 1 && /\S/.test(e.key)) $('#q').focus();
});
window.addEventListener('blur', () => { $('#menu').hidden = true; });

api.onProfileUpdated?.((p) => showProfile(p));
api.onHiding?.(() => backToFavs()); // put away: it opens on your favourites next time
api.onProfiles?.((data) => useProfiles(data));
addEventListener('resize', () => { if (profiles) layoutBar(); });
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
  if (document.hidden) { backToFavs(); return; } // Apps opens on your favourites next time
  warmPrefsSoon();
  if ($('#content').dataset.searching) return;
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
  useProfiles(await api.getProfiles?.().catch(() => null));
  showProfile(prefs.userProfile);
  render();
  warmPrefsSoon(); // Options drawn once while nothing else is going on
})();
