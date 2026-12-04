// Spectra's own pages: every sheet from the bottom (.psheet) follows the finger down and closes past a third of its
// height or on a flick; otherwise it settles back. While a sheet is open, a drag on it or on the dim behind it never
// reaches the page (so the page does not scroll, and Spectra's pull-to-reload does not start).
(() => {
  const ease = 'cubic-bezier(.22,.9,.3,1)';
  function attach(sheet) {
    if (sheet.__drag) return;
    sheet.__drag = true;
    const scrim = sheet.previousElementSibling && sheet.previousElementSibling.classList.contains('scrim') ? sheet.previousElementSibling : document.querySelector('.scrim');
    let y0 = 0, x0 = 0, dy = 0, t0 = 0, lastY = 0, lastT = 0, v = 0, dragging = false, scrolled = false;
    sheet.addEventListener('touchstart', e => {
      const t = e.touches[0]; y0 = lastY = t.clientY; x0 = t.clientX; t0 = lastT = e.timeStamp; dy = 0; v = 0; dragging = false;
      // A sheet that scrolls inside drags only from its top.
      scrolled = sheet.scrollTop > 0;
    }, { passive: true });
    sheet.addEventListener('touchmove', e => {
      const t = e.touches[0], d = t.clientY - y0;
      if (!dragging && !scrolled && d > 6 && Math.abs(d) > Math.abs(t.clientX - x0)) { dragging = true; sheet.style.animation = 'none'; sheet.style.transition = 'none'; }
      if (!dragging) { if (!scrolled && sheet.scrollHeight <= sheet.clientHeight) e.preventDefault(); return; }
      e.preventDefault();
      if (e.timeStamp > lastT) v = (t.clientY - lastY) / (e.timeStamp - lastT);
      lastY = t.clientY; lastT = e.timeStamp;
      // Up, it gives only a little (a rubber band); down, it follows the finger.
      dy = d >= 0 ? d : -18 * (1 - Math.exp(d / 60));
      sheet.style.transform = `translateY(${dy}px)`;
      if (scrim) { scrim.style.animation = 'none'; scrim.style.opacity = String(Math.max(0, 1 - Math.max(0, dy) / sheet.offsetHeight)); }
    }, { passive: false });
    const end = () => {
      if (!dragging) return;
      dragging = false;
      const h = sheet.offsetHeight;
      if (dy > h / 3 || v > 0.8) {
        const ms = Math.max(140, Math.min(260, (h - dy) / Math.max(1.2, v)));
        sheet.style.transition = `transform ${ms}ms ${ease}`;
        sheet.style.transform = `translateY(${h + 8}px)`;
        if (scrim) { scrim.style.transition = `opacity ${ms}ms linear`; scrim.style.opacity = '0'; }
        // Then the sheet's own close (it tidies up after itself); it is already out of sight.
        setTimeout(() => { sheet.style.visibility = 'hidden'; if (scrim) { scrim.style.visibility = 'hidden'; scrim.click(); } }, ms);
      } else {
        sheet.style.transition = `transform 300ms ${ease}`;
        sheet.style.transform = 'translateY(0)';
        if (scrim) { scrim.style.transition = 'opacity 215ms linear'; scrim.style.opacity = '1'; }
      }
    };
    sheet.addEventListener('touchend', end);
    sheet.addEventListener('touchcancel', end);
    if (scrim) scrim.addEventListener('touchmove', e => e.preventDefault(), { passive: false });
  }
  const look = () => document.querySelectorAll('.psheet').forEach(attach);
  new MutationObserver(look).observe(document.documentElement, { childList: true, subtree: true });
  document.addEventListener('DOMContentLoaded', look);
})();
