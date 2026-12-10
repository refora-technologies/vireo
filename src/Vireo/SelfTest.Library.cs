namespace Vireo;

internal sealed partial class SelfTest
{
    private async Task RunLibraryStepsAsync()
    {
        using var site = new AdSite();
        w.Settings.BlockAds = false;
        w.Settings.Commit();
        var tab = await w.OpenTabAsync(site.Base + "/ads.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Shop");
        await Task.Delay(600);

        // History remembers the page, with its title
        Check("a visited page is remembered with its title", w.Library.History.Any(h => h.Url == site.Base + "/ads.html" && h.Title == "Shop"), $"{w.Library.History.Count} entries");

        // Bookmark star
        Check("the star starts empty", !w.BookmarkFilled);
        w.BookmarkActive();
        await Task.Delay(400);
        Check("pressing the star bookmarks the page", w.Library.IsBookmarked(tab.Url) && w.BookmarkFilled);
        await Shot("18-bookmarked");

        // The bookmarks bar: on the start page (the usual choice), with the bookmark on it; not on other pages.
        Check("the bookmarks bar stays off a normal page", !w.BookmarksBarShown);
        var start = await w.OpenTabAsync(null);
        await Task.Delay(600);
        Check("and shows on the start page", w.BookmarksBarShown);
        await Shot("18-bookmarks-bar");
        await w.CloseTabAsync(start);
        await Task.Delay(300);

        // Suggestions while typing
        w.TypeInAddress("sho");
        await Task.Delay(500);
        var shown = string.Join(" | ", w.Suggestions.Select(s => (s.IsSearch ? "search " : "") + s.Title));
        Check("what was typed comes first, as a search (nothing was finished in the box)", w.Suggestions.FirstOrDefault() is { IsSearch: true, Title: "sho" }, shown);
        var shop = w.Suggestions.FirstOrDefault(s => !s.IsSearch && s.Url.StartsWith(site.Base));
        Check("typing offers matching pages", shop is not null, shown);
        Check("a bookmarked page is marked as one", shop?.IsBookmark == true, shown);
        Check("each page once", w.Suggestions.Where(s => !s.IsSearch).Select(s => Services.TabSense.PageKey(s.Url)).Distinct().Count() == w.Suggestions.Count(s => !s.IsSearch), shown);
        await Shot("19-suggestions");
        w.ClearAddressFocus();
        await Task.Delay(400);
        Check("suggestions go away when you leave the address bar", w.SuggestionCount == 0 || !w.SuggestionsOpen);

        // The panels
        w.ShowBookmarks();
        await Task.Delay(700);
        await Shot("20-bookmarks");
        w.ShowHistory();
        await Task.Delay(500);
        await Shot("21-history");
        w.CloseDrawer();
        await Task.Delay(400);

        // Find in the page
        w.ShowFind();
        await Task.Delay(300);
        w.TypeInFind("content");
        await Task.Delay(900);
        Check("find counts the matches in the page", w.FindCountText == "1 of 1", w.FindCountText);
        await Shot("22-find");
        w.CloseFind();
        Check("and closes", !w.FindOpen);

        // Pressing the star again removes it
        w.BookmarkActive();
        await Task.Delay(300);
        Check("pressing the star again removes the bookmark", !w.Library.IsBookmarked(tab.Url) && !w.BookmarkFilled);
    }
}
