# Run from anywhere: python tools/make-icon-font.py
# Builds src/Spectra/Fonts/SpectraIcons.ttf: the Material Symbols Sharp icons (Apache-2.0, Google, weight 400) that the
# desktop uses, each at the code of the Segoe Fluent Icons glyph it replaces. The desktop's buttons keep their codes; the
# font they are drawn with changes (Theme.xaml "Icons"). Window caption buttons keep Windows' own Segoe glyphs.
import os, urllib.request, re
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.pens.cu2quPen import Cu2QuPen
from fontTools.pens.transformPen import TransformPen
from fontTools.svgLib.path import parse_path

V = '0.40.2'
MAP = {
    0xE700: 'menu', 0xE708: 'bedtime', 0xE70D: 'keyboard_arrow_down', 0xE70E: 'keyboard_arrow_up', 0xE710: 'add', 0xE711: 'close',
    0xE712: 'more_horiz', 0xE713: 'settings', 0xE714: 'smart_display', 0xE718: 'keep', 0xE71B: 'link', 0xE71E: 'zoom_in',
    0xE721: 'search', 0xE722: 'photo_camera', 0xE728: 'collections_bookmark', 0xE72A: 'arrow_forward', 0xE72B: 'arrow_back',
    0xE72C: 'refresh', 0xE72E: 'lock', 0xE734: 'star', 0xE735: 'star-fill', 0xE737: 'web_asset', 0xE738: 'remove',
    0xE73E: 'check', 0xE740: 'fullscreen', 0xE749: 'print', 0xE74D: 'delete', 0xE767: 'volume_up', 0xE768: 'play_arrow',
    0xE769: 'pause', 0xE774: 'language', 0xE777: 'update', 0xE77B: 'person', 0xE7B8: 'install_desktop', 0xE7BA: 'warning',
    0xE81C: 'history', 0xE838: 'folder_open', 0xE896: 'download', 0xE8A5: 'description', 0xE8A7: 'open_in_new',
    0xE8A9: 'grid_view', 0xE8B3: 'select_all', 0xE8B5: 'move_to_inbox', 0xE8B7: 'folder', 0xE8BB: 'close', 0xE8D6: 'music_note',
    0xE8E5: 'file_open', 0xE943: 'code', 0xEA18: 'shield', 0xEA86: 'extension', 0xEA90: 'picture_as_pdf', 0xEB9F: 'image',
    # Spectra's own (new screens): private, reader, translate, tune, visibility, cookie, sleep.
    0xF000: 'domino_mask', 0xF001: 'chrome_reader_mode', 0xF002: 'translate', 0xF003: 'tune', 0xF004: 'visibility',
    0xF005: 'cookie', 0xF006: 'bedtime', 0xF007: 'download_done', 0xF008: 'undo', 0xF009: 'content_copy',
    # The menu and the page card (Classic layout): share, what a site may use, a row that opens more, the sleeping tabs.
    0xF00A: 'share', 0xF00B: 'location_on', 0xF00C: 'notifications', 0xF00D: 'chevron_right', 0xF00E: 'memory', 0xF00F: 'mic',
    # Sound: a muted tab, and what a page is using now (camera, screen; the microphone is 0xF00F).
    0xE74F: 'volume_off', 0xF010: 'videocam', 0xF011: 'screen_share',
}
cache = os.path.join(os.path.dirname(os.path.abspath(__file__)), '.icon-cache')
os.makedirs(cache, exist_ok=True)

def svg_path(name):
    f = os.path.join(cache, name + '.svg')
    if not os.path.exists(f):
        data = urllib.request.urlopen(f'https://cdn.jsdelivr.net/npm/@material-symbols/svg-400@{V}/sharp/{name}.svg').read()
        open(f, 'wb').write(data)
    svg = open(f, encoding='utf-8').read()
    paths = re.findall(r'<path d="([^"]+)"', svg)
    assert len(paths) == 1 and 'viewBox="0 -960 960 960"' in svg, name
    return paths[0]

order = ['.notdef'] + [f'u{c:04X}' for c in MAP]
glyphs, cmap, metrics = {}, {}, {}
empty = TTGlyphPen(None); glyphs['.notdef'] = empty.glyph(); metrics['.notdef'] = (960, 0)
for code, name in MAP.items():
    gname = f'u{code:04X}'
    pen = TTGlyphPen(None)
    # SVG y runs down from -960 to 0; the font's runs up from 0 to 960.
    parse_path(svg_path(name), TransformPen(Cu2QuPen(pen, 1.0, reverse_direction=True), (1, 0, 0, -1, 0, 0)))
    glyphs[gname] = pen.glyph()
    cmap[code] = gname
    metrics[gname] = (960, 0)

fb = FontBuilder(960, isTTF=True)
fb.setupGlyphOrder(order)
fb.setupCharacterMap(cmap)
fb.setupGlyf(glyphs)
fb.setupHorizontalMetrics({g: (960, glyphs[g].xMin if hasattr(glyphs[g], 'xMin') and glyphs[g].numberOfContours else 0) for g in order})
fb.setupHorizontalHeader(ascent=960, descent=0)
# The family name Theme.xaml asks for ("#Spectra Icons"): a different name makes WPF fall back to Segoe and drop the new icons.
fb.setupNameTable({'familyName': 'Spectra Icons', 'styleName': 'Regular', 'uniqueFontIdentifier': 'Spectra Icons 1', 'fullName': 'Spectra Icons',
                   'version': 'Version 1.0', 'psName': 'SpectraIcons-Regular',
                   'licenseDescription': 'Material Symbols by Google, Apache License 2.0'})
fb.setupOS2(sTypoAscender=960, sTypoDescender=0, sTypoLineGap=0, usWinAscent=960, usWinDescent=0, fsType=0)
fb.setupPost()
out = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'Spectra', 'Fonts', 'SpectraIcons.ttf')
fb.save(out)
print('wrote', out, len(MAP), 'icons')
