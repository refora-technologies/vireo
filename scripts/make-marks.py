# Draws the two marks that stand for parts of Vireo on the taskbar and in the Start menu: the same marks as by the clock
# (Services/TrayMarks.cs, which he likes), in white with Vireo's teal, with nothing behind them (his choice, 2026-12-15;
# the Downloads window draws its own taskbar icon at run time, near-black on a light taskbar):
#   Assets/prism/apps.ico + prism.png   Apps: four tiles (his pick "Tiles", 2026-12-14)
#   Assets/downloads.ico + downloads-256.png   Vireo Downloads: an arrow over a line (the tray's Downloads mark)
# Run from Browser\: python scripts/make-marks.py   (needs Pillow)
from PIL import Image, ImageDraw
import os

ROOT = os.path.join(os.path.dirname(__file__), '..', 'src', 'Vireo', 'Assets')
INK = (255, 255, 255, 255)
TEAL = (0x3D, 0xDB, 0xB9, 255)
SS = 4  # drawn 4 times larger, then made smaller: smooth edges


def badge(size):
    s = size * SS
    img = Image.new('RGBA', (s, s), (0, 0, 0, 0))
    return img


def tiles(size):
    img = badge(size)
    s = size * SS
    k = s / 64
    d = ImageDraw.Draw(img)
    t, g, rad = 26 * k, 7.5 * k, 7 * k
    a, b = 32 * k - t - g / 2, 32 * k + g / 2
    for x, y in ((a, a), (b, a), (a, b), (b, b)):
        d.rounded_rectangle([x, y, x + t, y + t], radius=rad, fill=TEAL if (x, y) == (b, a) else INK)
    return img.resize((size, size), Image.LANCZOS)


def arrow(size):
    img = badge(size)
    s = size * SS
    k = s / 64
    d = ImageDraw.Draw(img)
    w = round(6.4 * k)
    def line(p, q):
        d.line([p, q], fill=INK, width=w)
        for c in (p, q):
            d.ellipse([c[0] - w / 2, c[1] - w / 2, c[0] + w / 2, c[1] + w / 2], fill=INK)
    # the tray's drawing (Services/TrayMarks.cs), inside the badge
    def P(x, y):
        return (32 * k + (x - 0.5) * 60 * k, 32 * k + (y - 0.5) * 60 * k)
    line(P(0.5, 0.1), P(0.5, 0.64))
    line(P(0.24, 0.42), P(0.5, 0.68))
    line(P(0.76, 0.42), P(0.5, 0.68))
    line(P(0.18, 0.92), P(0.82, 0.92))
    return img.resize((size, size), Image.LANCZOS)


def save(draw, ico, png):
    sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    frames = [draw(n) for n in sizes]
    frames[-1].save(ico, format='ICO', sizes=[(n, n) for n in sizes], append_images=frames[:-1])
    frames[-1].save(png)


save(tiles, os.path.join(ROOT, 'prism', 'apps.ico'), os.path.join(ROOT, 'prism', 'prism.png'))
save(arrow, os.path.join(ROOT, 'downloads.ico'), os.path.join(ROOT, 'downloads-256.png'))
print('done')
