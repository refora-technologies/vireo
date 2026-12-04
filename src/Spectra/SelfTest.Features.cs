using System.Windows.Input;

namespace Spectra;

internal sealed partial class SelfTest
{
    /// <summary>The everyday browser basics: the shortcuts, the back list, the zoom note, view source, picture in picture.</summary>
    private async Task RunFeatureStepsAsync()
    {
        var page = await w.OpenTabAsync(baseUrl + "/pages/links.html");
        await WaitFor(() => !page.IsLoading && page.Title.Length > 0);

        w.NavigateActive(baseUrl + "/pages/news.html");
        await WaitFor(() => page.Url.EndsWith("/pages/news.html") && !page.IsLoading);
        w.NavigateActive(baseUrl + "/pages/file.html");
        await WaitFor(() => page.Url.EndsWith("/pages/file.html") && !page.IsLoading && page.CanGoBack);

        // Back keeps a list: nearest first.
        var steps = await w.HistoryStepsAsync(back: true);
        Check("back keeps a list of the pages behind, nearest first", steps.Count == 2 && steps[0].Url.EndsWith("/pages/news.html") && steps[1].Url.EndsWith("/pages/links.html"),
            string.Join(" | ", steps.Select(s => s.Url)));
        await w.ShowHistoryMenuForTest();
        await WaitFor(() => w.HistoryMenu?.IsOpen == true, 3000);
        Check("right-click on back shows that list", w.HistoryMenu?.IsOpen == true && w.HistoryMenu.Items.Count == 4, $"{w.HistoryMenu?.Items.Count} items");
        await Shot("feat-back-list");
        if (w.HistoryMenu is { } menu) menu.IsOpen = false;

        // Zoom shows a small note with the size and Reset.
        w.HandleShortcut(Key.OemPlus, ModifierKeys.Control);
        await WaitFor(() => w.ZoomNoteShowing, 2000);
        Check("zooming shows the size", w.ZoomNoteShowing && w.ZoomNoteText == "115%", w.ZoomNoteText);
        await Shot("feat-zoom-note");
        w.HandleShortcut(Key.D0, ModifierKeys.Control);
        await WaitFor(() => w.ZoomNoteText == "100%", 2000);
        Check("Ctrl+0 resets it", w.ZoomNoteText == "100%", w.ZoomNoteText);
        // Zooming again while it fades away keeps it (the fade used to close it under the new figure).
        w.FadeZoomNoteForTest();
        await Task.Delay(60);
        w.HandleShortcut(Key.OemPlus, ModifierKeys.Control);
        await Task.Delay(400);
        Check("zooming while the note fades keeps it", w.ZoomNoteShowing && w.ZoomNoteText == "115%", $"{w.ZoomNoteShowing} {w.ZoomNoteText}");
        w.HandleShortcut(Key.D0, ModifierKeys.Control);
        await WaitFor(() => !w.ZoomNoteShowing, 4000);
        Check("the zoom note goes by itself", !w.ZoomNoteShowing);
        // With the ⋯ menu open the figure ticks there: no second note beside it.
        w.ShowMenu();
        await Task.Delay(400);
        w.HandleShortcut(Key.OemPlus, ModifierKeys.Control);
        await Task.Delay(400);
        Check("no zoom note while the menu shows the figure", !w.ZoomNoteShowing, w.ZoomNoteText);
        w.HideMenu();
        w.HandleShortcut(Key.D0, ModifierKeys.Control);
        await WaitFor(() => !w.ZoomNoteShowing, 4000);

        // Hard reload loads the page again.
        var reloaded = false;
        void Started(object? s, Microsoft.Web.WebView2.Core.CoreWebView2NavigationStartingEventArgs e) => reloaded = true;
        page.View!.CoreWebView2.NavigationStarting += Started;
        w.HandleShortcut(Key.F5, ModifierKeys.Control);
        await WaitFor(() => reloaded && !page.IsLoading, 8000);
        page.View.CoreWebView2.NavigationStarting -= Started;
        Check("Ctrl+F5 loads the page again", reloaded);

        // Picture in picture: the video floats, and comes back.
        await page.View.CoreWebView2.ExecuteScriptAsync("new Promise(r=>{const v=document.querySelector('video');if(v.readyState>0)r();else v.addEventListener('loadedmetadata',r)})");
        await WaitFor(() => false, 800);
        var on = await w.TogglePictureInPictureAsync();
        var inPip = await page.View.CoreWebView2.ExecuteScriptAsync("!!document.pictureInPictureElement");
        Check("picture in picture opens for the page's video", on && inPip == "true", inPip);
        await w.TogglePictureInPictureAsync();
        inPip = await page.View.CoreWebView2.ExecuteScriptAsync("!!document.pictureInPictureElement");
        Check("and closes again", inPip == "false", inPip);

        // Ctrl+U: the source, in a tab of its own.
        var before = w.AllTabs.Count;
        var handled = w.HandleShortcut(Key.U, ModifierKeys.Control);
        // The engine reports the source tab's address without "view-source:"; its title keeps it.
        await WaitFor(() => w.AllTabs.Count == before + 1 && w.Active == w.AllTabs[^1] && w.Active.Title.StartsWith("view-source:"), 8000);
        var source = w.AllTabs[^1];
        Check("Ctrl+U shows the page's source", w.Active == source && source.Title.StartsWith("view-source:"), $"handled={handled} title={source.Title}");
        await Shot("feat-view-source");

        // Ctrl+PageUp / PageDown step through the tabs.
        w.HandleShortcut(Key.PageUp, ModifierKeys.Control);
        await WaitFor(() => w.Active == page, 3000);
        Check("Ctrl+PageUp goes to the tab before", w.Active == page);
        w.HandleShortcut(Key.PageDown, ModifierKeys.Control);
        await WaitFor(() => w.Active == source, 3000);
        Check("Ctrl+PageDown goes to the next", w.Active == source);
        await w.CloseTabAsync(source);

        // Ctrl+Shift+B: the bookmarks bar on, then off.
        var mode = w.Settings.BookmarksBar;
        w.Library.AddBookmark(baseUrl + "/pages/news.html", "News test");
        w.HandleShortcut(Key.B, ModifierKeys.Control | ModifierKeys.Shift);
        await WaitFor(() => w.BookmarksBarShown, 2000);
        Check("Ctrl+Shift+B shows the bookmarks bar", w.Settings.BookmarksBar == "always" && w.BookmarksBarShown);
        w.HandleShortcut(Key.B, ModifierKeys.Control | ModifierKeys.Shift);
        await WaitFor(() => !w.BookmarksBarShown, 2000);
        Check("and hides it", w.Settings.BookmarksBar == "off" && !w.BookmarksBarShown);
        w.Settings.BookmarksBar = mode;
        w.Settings.Commit();
        w.Library.RemoveBookmark(baseUrl + "/pages/news.html");

        // Alt+Home: the start page.
        await w.ActivateAsync(page);
        w.HandleShortcut(Key.Home, ModifierKeys.Alt);
        await WaitFor(() => page.IsStartPage && !page.IsLoading, 5000);
        Check("Alt+Home opens the start page", page.IsStartPage, page.Url);

        // Ctrl+Shift+Delete: Settings, at clearing data.
        w.HandleShortcut(Key.Delete, ModifierKeys.Control | ModifierKeys.Shift);
        await WaitFor(() => w.SettingsShowing, 5000);
        await Task.Delay(400);
        Check("Ctrl+Shift+Delete opens Settings at Clear browsing data", w.SettingsShowing);
        await Shot("feat-clear-data");
        await w.CloseSettingsAsync();
        await w.CloseTabAsync(page);
    }
}
