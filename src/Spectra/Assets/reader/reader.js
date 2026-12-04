// Reader view, the part that runs in the page: is this an article, and the article itself. Spectra puts Mozilla's
// Readability (Readability-readerable.js and Readability.js, Apache-2.0) in front of this file and runs it only when asked.
// It reads a copy of the page and changes nothing; the article is shown by Spectra's reader page, where no script runs.
(() => {
  const api = {
    // Quick, and never changes the page: whether the reader is worth offering here.
    check() {
      try { return isProbablyReaderable(document, { minContentLength: 140, minScore: 20 }); } catch (e) { return false; }
    },
    // The article as JSON (null when there is none). Pictures keep their full address; links open in the browser.
    extract() {
      try {
        const copy = document.cloneNode(true);
        // Pictures loaded on scroll: their real address, so the reader shows them.
        for (const img of copy.querySelectorAll('img')) {
          const lazy = img.getAttribute('data-src') || img.getAttribute('data-lazy-src') || img.getAttribute('data-original');
          if (lazy && (!img.getAttribute('src') || img.getAttribute('src').startsWith('data:'))) img.setAttribute('src', lazy);
        }
        const a = new Readability(copy, { charThreshold: 300, keepClasses: false }).parse();
        if (!a || !a.content || (a.textContent || '').trim().length < 200) return null;
        const words = (a.textContent || '').trim().split(/\s+/).length;
        return JSON.stringify({
          title: a.title || document.title || '',
          byline: a.byline || '',
          site: a.siteName || location.hostname.replace(/^www\./, ''),
          url: location.href,
          dir: a.dir || '',
          lang: a.lang || document.documentElement.lang || '',
          html: a.content,
          minutes: Math.max(1, Math.round(words / 230)),
        });
      } catch (e) { return null; }
    },
  };
  Object.defineProperty(window, '__spectraReader', { value: Object.freeze(api), configurable: true });
})();
