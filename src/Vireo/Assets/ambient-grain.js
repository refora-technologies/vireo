// YouTube's ambient glow (the colour behind the video) is a small picture stretched large, so its colours change in steps of
// one shade; Vireo makes the glow stronger, which makes each step two shades and shows as lines across the glow. A grain too
// fine to see on its own breaks the steps up, as designers dither a gradient.
//
// The grain is part of the glow's own mask (see the "vireo-ambient" style in MainWindow.Media.cs): each glow pixel is let
// through at 97.5 to 100%, at random. It only ever thins the glow where there is glow. (It was once a grey layer of its
// own over the glow's whole box; where there was no glow it showed as a grey veil over the page, brightened by the boost.)
(() => {
  if (!/(^|\.)youtube\.com$/.test(location.hostname)) return;
  const add = () => {
    if (document.getElementById('vireo-ambient-grain')) return;
    const t = document.createElement('canvas');
    t.width = t.height = 128;
    const g = t.getContext('2d');
    const img = g.createImageData(128, 128);
    for (let i = 0; i < img.data.length; i += 4) {
      img.data[i] = img.data[i + 1] = img.data[i + 2] = 0;
      img.data[i + 3] = 255 - Math.round(Math.random() * Math.random() * 13); // mostly near opaque, now and then a little less
    }
    g.putImageData(img, 0, 0);
    const s = document.createElement('style');
    s.id = 'vireo-ambient-grain';
    s.textContent = `:root{--vireo-grain:url(${t.toDataURL('image/png')})}`;
    (document.head || document.documentElement).appendChild(s);
  };
  if (document.documentElement) add(); else document.addEventListener('DOMContentLoaded', add, { once: true });
})();
