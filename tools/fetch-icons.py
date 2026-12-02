# Run from anywhere: python tools/fetch-icons.py
# Fetches the Material Symbols Sharp icons Spectra's Android look uses (Apache-2.0) and writes them as path data:
# SignalIcons.cs for the app's own screens and web/icons.js for Spectra's pages. Run once; the output is checked in.
import re, urllib.request, os, sys
V = '0.40.2'
NAMES = {
 'Shield': 'shield', 'ShieldFill': 'shield-fill', 'Search': 'search', 'More': 'more_vert', 'Back': 'arrow_back', 'Forward': 'arrow_forward',
 'Reload': 'refresh', 'Bookmark': 'bookmark', 'BookmarkFill': 'bookmark-fill', 'Share': 'share', 'Add': 'add', 'Private': 'domino_mask',
 'Download': 'download', 'Bookmarks': 'collections_bookmark', 'History': 'history', 'Settings': 'settings', 'Grid': 'grid_view',
 'Find': 'find_in_page', 'Video': 'smart_display', 'Close': 'close', 'Check': 'check', 'Pause': 'pause', 'Play': 'play_arrow',
 'File': 'description', 'Cookie': 'cookie', 'Dark': 'dark_mode', 'Desktop': 'desktop_windows', 'Globe': 'language', 'Info': 'info',
 'Tab': 'tab', 'Lock': 'lock', 'Unlock': 'lock_open_right', 'FillIn': 'north_west', 'Memory': 'memory', 'Bolt': 'bolt', 'Copy': 'content_copy',
 'Paste': 'content_paste', 'Edit': 'edit', 'Undo': 'undo', 'Delete': 'delete', 'Up': 'keyboard_arrow_up', 'Down': 'keyboard_arrow_down',
 'TextSize': 'format_size', 'Open': 'open_in_new', 'Chevron': 'chevron_right', 'Block': 'block', 'Media': 'perm_media', 'Warning': 'warning',
 'Music': 'music_note', 'Image': 'image', 'Zip': 'folder_zip', 'Apk': 'android', 'Draft': 'draft', 'Palette': 'palette', 'Speed': 'speed',
 'Link': 'link', 'Key': 'key', 'Folder': 'folder', 'Visibility': 'visibility', 'Wifi': 'wifi', 'Upgrade': 'upgrade', 'Code': 'code', 'Bug': 'bug_report',
 'Gavel': 'gavel', 'Retry': 'replay', 'Stop': 'stop', 'Swap': 'swap_vert', 'Tune': 'tune', 'Home': 'home', 'Star': 'star',
}
out = {}
for key, name in NAMES.items():
    url = f'https://cdn.jsdelivr.net/npm/@material-symbols/svg-400@{V}/sharp/{name}.svg'
    svg = urllib.request.urlopen(url).read().decode()
    paths = re.findall(r'<path d="([^"]+)"', svg)
    assert len(paths) == 1 and 'viewBox="0 -960 960 960"' in svg, (name, svg[:200])
    out[key] = paths[0]
    print(key, len(paths[0]))
repo = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'Spectra.Android')
cs = ['// Material Symbols Sharp (Apache License 2.0, Google), weight 400, as path data on their 960 box (y from -960 to 0).',
      '// Made by tools/fetch-icons.py from @material-symbols/svg-400 ' + V + '. Drawn by Sym (Ui.cs).',
      'namespace Spectra.Mobile;', '', 'public static class Icons', '{']
for k, d in out.items(): cs.append(f'    public const string {k} = "{d}";')
cs.append('}')
open(os.path.join(repo, 'SignalIcons.cs'), 'w', encoding='utf-8', newline='\n').write('\n'.join(cs) + '\n')
js = ['// Material Symbols Sharp (Apache License 2.0, Google), weight 400. Made by tools/fetch-icons.py from @material-symbols/svg-400 ' + V + '.',
      'window.ICONS = {']
for k, d in out.items(): js.append(f"  {k[0].lower() + k[1:]}: '{d}',")
js.append('};')
js.append("window.ic = (n, cls) => `<svg class=\"ms${cls ? ' ' + cls : ''}\" viewBox=\"0 -960 960 960\" aria-hidden=\"true\"><path d=\"${window.ICONS[n] || ''}\"/></svg>`;")
open(os.path.join(repo, 'Assets', 'web', 'icons.js'), 'w', encoding='utf-8', newline='\n').write('\n'.join(js) + '\n')
print('done', len(out))
