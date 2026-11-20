// Ad boxes hidden by the names a page uses (the same script as desktop Vireo: MainWindow.Blocking.cs, CosmeticScript).
(() => {
  if (window.__vireoCos || window !== window.top) return;
  window.__vireoCos = true;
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
  const seen = new Set(); let timer;
  const scan = () => {
    const c = [], i = [];
    for (const el of document.querySelectorAll('[class],[id]')) {
      if (el.id && !seen.has('#' + el.id)) { seen.add('#' + el.id); i.push(el.id); }
      if (el.classList) for (const k of el.classList) if (!seen.has('.' + k)) { seen.add('.' + k); c.push(k); }
    }
    if (c.length || i.length) wv.postMessage({ t: 'names', c: c.slice(0, 1500), i: i.slice(0, 1500) });
  };
  wv.postMessage({ t: 'hello' });
  document.addEventListener('DOMContentLoaded', () => {
    scan();
    new MutationObserver(() => { clearTimeout(timer); timer = setTimeout(scan, 300); })
      .observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['class', 'id'] });
  });
})();
