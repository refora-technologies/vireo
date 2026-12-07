using Vireo.Services;

namespace Vireo;

/// <summary>
/// The bookmarks bar (the Classic layout's): an optional row under the toolbar, off, always, or only on the start page
/// (Settings). The interface draws it (Shell/browser.js); the top level's folders open as a short list; bookmarks open in
/// the tab, or a new one with Ctrl or the middle button.
/// </summary>
public partial class MainWindow
{
    private string _barKey = "";
    private bool _bookmarksBarShown;
    private List<string> _barUrls = [];

    internal bool BookmarksBarShown => _bookmarksBarShown;

    /// <summary>Shows or hides the bar for the tab shown, and fills it when the bookmarks change.</summary>
    private void UpdateBookmarksBar()
    {
        var mode = _settings.BookmarksBar;
        var show = !IsApp && _settings.TabSide == TabSide.Top && !_fullscreen && (mode == "always" || (mode == "start" && Active is { IsStartPage: true }))
            && (_library.BookmarksIn("").Count > 0 || _library.FoldersIn("").Count > 0);
        if (show != _bookmarksBarShown)
        {
            _bookmarksBarShown = show;
            QueueWindow();
        }
        if (!show) return;
        // Sent again only when the bookmarks change (the key is what it shows).
        var folders = _library.FoldersIn("");
        var marks = _library.BookmarksIn("");
        var key = string.Join("|", folders.Select(f => f.Id + f.Title)) + "#" + string.Join("|", marks.Select(b => b.Url + b.Title));
        if (key == _barKey) return;
        _barKey = key;
        _barUrls = marks.Select(b => b.Url).ToList();
        var items = folders.Select(f => (object)new { id = "f:" + f.Id, title = f.Title, folder = true })
            .Concat(marks.Select((b, i) => (object)new
            {
                id = "b:" + i, title = b.Title.Length > 0 ? b.Title : UrlInput.Display(b.Url), url = UrlInput.Display(b.Url),
                icon = SiteIcons.For(b.Url) is { } icon ? IconUrl(icon) : null,
            }));
        Shell.Post("bookmarks", new { items = items.ToArray() });
    }

    /// <summary>The bar's buttons: a bookmark opens (in a new tab with Ctrl or the middle button), a folder shows its list.</summary>
    private void OnShellBookmark(string action, string id, System.Text.Json.JsonElement m)
    {
        if (id.StartsWith("f:", StringComparison.Ordinal))
        {
            if (action == "folder") ShowFolderMenu(id[2..], Num(m, "x"), Num(m, "y"));
            return;
        }
        if (!id.StartsWith("b:", StringComparison.Ordinal) || !int.TryParse(id[2..], out var i) || i < 0 || i >= _barUrls.Count) return;
        var url = _barUrls[i];
        if (action != "open") return;
        if (Flag(m, "newTab") || Flag(m, "ctrl")) _ = OpenTabAsync(url, activate: false);
        else if (Active is { } tab) Navigate(tab, url);
    }

    /// <summary>A folder's bookmarks (and folders in it) as a short list under its button.</summary>
    private void ShowFolderMenu(string folder, double x, double y)
    {
        var urls = new Dictionary<string, string>();
        List<MenuEntry> Fill(string id)
        {
            var list = new List<MenuEntry>();
            foreach (var f in _library.FoldersIn(id)) list.Add(new MenuEntry("folder:" + f.Id, f.Title, Sub: Fill(f.Id)));
            foreach (var bm in _library.BookmarksIn(id))
            {
                var key = "url:" + urls.Count;
                urls[key] = bm.Url;
                list.Add(new MenuEntry(key, bm.Title.Length > 0 ? bm.Title : UrlInput.Display(bm.Url), Hint: UrlInput.Display(bm.Url), Kind: "tip-only"));
            }
            if (list.Count == 0) list.Add(new MenuEntry("empty", "Empty", Disabled: true));
            return list;
        }
        ShowShellMenu("folder", x, y, Fill(folder), item =>
        {
            if (urls.TryGetValue(item, out var url) && Active is { } tab) Navigate(tab, url);
        }, context: true);
    }
}
