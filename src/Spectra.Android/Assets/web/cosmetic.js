// Ad boxes hidden by the names a page uses (desktop Spectra's CosmeticScript, MainWindow.Blocking.cs, with one change for
// phones: after the first look, only what the page adds is looked at, not the whole page again on every change).
(() => {
  if (window.__spectraCos || window !== window.top) return;
  window.__spectraCos = true;
  const wv = window.chrome && window.chrome.webview;
  if (!wv) return;
  // A constructable stylesheet: strict style policies cannot block it the way they block <style> elements.
  const apply = css => {
    if (!css) return;
    const sheet = new CSSStyleSheet();
    sheet.replaceSync(css);
    document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
  };
  wv.addEventListener('message', e => { if (e.data && e.data.t === 'css') apply(e.data.css); });
  const seen = new Set();
  let c = [], i = [], timer = 0;
  const note = el => {
    if (el.id && !seen.has('#' + el.id)) { seen.add('#' + el.id); i.push(el.id); }
    if (el.classList) for (const k of el.classList) if (!seen.has('.' + k)) { seen.add('.' + k); c.push(k); }
  };
  const look = root => {
    if (root.nodeType !== 1) return;
    note(root);
    for (const el of root.querySelectorAll('[class],[id]')) note(el);
  };
  const send = () => {
    timer = 0;
    if (c.length || i.length) wv.postMessage({ t: 'names', c: c.slice(0, 1500), i: i.slice(0, 1500) });
    c = []; i = [];
  };
  const later = () => { if (!timer) timer = setTimeout(send, 300); };
  wv.postMessage({ t: 'hello' });
  document.addEventListener('DOMContentLoaded', () => {
    look(document.documentElement);
    send();
    new MutationObserver(records => {
      for (const r of records) {
        if (r.type === 'attributes') note(r.target);
        else for (const n of r.addedNodes) look(n);
      }
      if (c.length || i.length) later();
    }).observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['class', 'id'] });
  });
})();
