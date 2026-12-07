// The interface's only line to its window: messages both ways. The window sends what to show ({t, d}); the interface sends
// what was asked ({t, ...}). Nothing else reaches the window (no host objects, no network).

const handlers = new Map();
const view = window.chrome?.webview;

/** Tells the window something: a type and what goes with it. */
export function send(t, data = {}) {
  view?.postMessage({ t, ...data });
}

/** What to do when the window sends a type of message (one handler per type). */
export function on(t, fn) {
  handlers.set(t, fn);
}

view?.addEventListener('message', e => {
  const m = e.data;
  if (!m || typeof m.t !== 'string') return;
  const fn = handlers.get(m.t);
  if (!fn) return;
  try { fn(m.d ?? {}); } catch (err) { console.error(m.t, err); }
});

/** A short way to find one element. */
export const $ = (sel, root = document) => root.querySelector(sel);
export const $$ = (sel, root = document) => [...root.querySelectorAll(sel)];

/** Makes an element: el('div', {class: 'x', onclick}, child, 'text'). */
export function el(tag, props = {}, ...children) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (v == null || v === false) continue;
    if (k === 'class') e.className = v;
    else if (k === 'text') e.textContent = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k === 'style' && typeof v === 'object') Object.assign(e.style, v);
    else e.setAttribute(k, v === true ? '' : v);
  }
  for (const c of children) if (c != null) e.append(c);
  return e;
}
