namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The side panels the interface draws (Shell/panel.js, kit.js): each opens beside the page with its title, and its
    /// parts answer. History lists the visits by day, its search narrows the list as it is typed (the box keeps the words),
    /// a row opens its page and its cross removes it; Bookmarks the same; Extensions, Profiles and Import show their parts;
    /// Esc in a panel and its close button close it, and the page takes the room back.
    /// </summary>
    private async Task RunPanelStepsAsync()
    {
        using var site = new PageSite()
            .Html("/panel-a.html", "<!doctype html><title>Panel page A</title><body>A</body>")
            .Html("/panel-b.html", "<!doctype html><title>Panel page B</title><body>B</body>");
        var tab = await w.OpenTabAsync(site.Base + "/panel-a.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Panel page A");
        w.Navigate(tab, site.Base + "/panel-b.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Panel page B");
        await Task.Delay(600);
        var pageWidth = w.PagesSize.Width;

        async Task<T?> Q<T>(string script) => await w.ShellQueryAsync<T>(script);
        async Task<int> Rows() => await Q<int>("document.querySelectorAll('.sp-card .k-entry').length");
        async Task Click(string selector) => await Q<bool>($"(() => {{ const e = document.querySelector({System.Text.Json.JsonSerializer.Serialize(selector)}); if (!e) return false; e.click(); return true; }})()");

        // History
        w.ShowHistory();
        await WaitFor(() => w.IsDrawerShowing("History"), 2000);
        await Task.Delay(500);
        var title = await Q<string>("document.querySelector('.sp-card .sp-name')?.textContent || ''");
        Check("History opens beside the page, with its title", title == "History" && w.PagesSize.Width < pageWidth - 100, $"'{title}', page {w.PagesSize.Width:0} of {pageWidth:0}");
        var rows = await Rows();
        Check("it lists the visits, under the day", rows >= 2 && await Q<bool>("[...document.querySelectorAll('.sp-card .k-text')].some(t => t.textContent === 'Today')"), $"{rows} rows");
        Check("the rows that can be seen follow the panel in", w.DrawerFlowed > 0 || Services.Motion.Reduced, $"{w.DrawerFlowed} rows");
        Check("the search box has the keyboard", await Q<bool>("document.activeElement?.classList.contains('k-search-input') === true"));
        await Q<bool>("(() => { const i = document.querySelector('.sp-card .k-search-input'); i.value = 'Panel page A'; i.dispatchEvent(new Event('input')); return true; })()");
        await Task.Delay(500);
        var found = await Q<string[]>("[...document.querySelectorAll('.sp-card .k-entry-title')].map(t => t.textContent)") ?? [];
        Check("searching narrows the list as it is typed, the best match first", found.Length >= 1 && found.Length < rows && found[0].Contains("Panel page A"), $"{string.Join(" | ", found)} (of {rows})");
        Check("and the box keeps what was typed", await Q<string>("document.querySelector('.sp-card .k-search-input')?.value") == "Panel page A");
        await Click(".sp-card .k-entry");
        await WaitFor(() => tab.Url.EndsWith("/panel-a.html") && !tab.IsLoading, 4000);
        Check("a row opens its page", tab.Url.EndsWith("/panel-a.html"), tab.Url);
        var before = w.Library.History.Count(h => h.Url.EndsWith("/panel-b.html"));
        await Q<bool>("(() => { const i = document.querySelector('.sp-card .k-search-input'); i.value = 'Panel page B'; i.dispatchEvent(new Event('input')); return true; })()");
        await Task.Delay(400);
        await Click(".sp-card .k-entry-x");
        await WaitFor(() => !w.Library.History.Any(h => h.Url.EndsWith("/panel-b.html")), 2000);
        Check("its cross removes it from history", before > 0 && !w.Library.History.Any(h => h.Url.EndsWith("/panel-b.html")), $"{before} before");
        await Task.Delay(300);
        Check("and the list follows at once", !(await Q<string[]>("[...document.querySelectorAll('.sp-card .k-entry-title')].map(t => t.textContent)") ?? []).Any(t => t.Contains("Panel page B")));
        await Shot("panel-history");

        // Bookmarks: the same panel, its own list
        w.BookmarkActive();
        w.ShowBookmarks();
        await WaitFor(() => w.IsDrawerShowing("Bookmarks"), 2000);
        await Task.Delay(500);
        var marks = await Q<string[]>("[...document.querySelectorAll('.sp-card .k-entry-title')].map(t => t.textContent)") ?? [];
        Check("Bookmarks takes History's place and lists the bookmarks", await Q<string>("document.querySelector('.sp-card .sp-name')?.textContent") == "Bookmarks" && marks.Any(t => t.Contains("Panel page A")), string.Join(" | ", marks));
        Check("only one panel is drawn at a time", await Q<int>("document.querySelectorAll('.sp-card').length") == 1);

        // Extensions, Profiles, Import: their parts are there
        w.ShowExtensions();
        await Task.Delay(700);
        Check("Extensions shows how to add one", await Q<bool>("[...document.querySelectorAll('.sp-card .pbtn')].some(b => b.textContent.includes('Chrome Web Store'))"));
        await HoverEveryButtonAsync("Extensions panel (HTML)");
        w.ShowProfiles();
        await Task.Delay(700);
        // Mockup 1: a card for this window's profile with Edit, and Add a profile; no form until one is pressed.
        Check("Profiles shows this window's profile as a card with Edit, and Add a profile",
            await Q<bool>("!!document.querySelector('.sp-card .k-badge') && document.querySelectorAll('.sp-card .k-input, .sp-card .k-swatches').length === 0 && [...document.querySelectorAll('.sp-card .pbtn')].some(b => b.textContent === 'Edit') && [...document.querySelectorAll('.sp-card .pbtn')].some(b => b.textContent === 'Add a profile')"));
        await Shot("panel-profiles");
        w.ShowImport();
        await Task.Delay(700);
        Check("Import offers a file and says nothing leaves this computer",
            await Q<bool>("document.querySelector('.sp-card')?.textContent.includes('Nothing leaves this computer') && [...document.querySelectorAll('.sp-card .pbtn')].some(b => b.textContent.startsWith('Bookmarks (.html)'))"));

        // Closing: Esc in the panel, and the close button; the page gets its room back
        await Q<bool>("(() => { const c = document.querySelector('.sp-card'); c.tabIndex = -1; c.focus(); c.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true })); return true; })()");
        await WaitFor(() => !w.IsDrawerShowing("Import"), 2000);
        await Task.Delay(500);
        Check("Esc in a panel closes it, and the page takes its room back", !w.IsDrawerShowing("Import") && Math.Abs(w.PagesSize.Width - pageWidth) < 2 && await Q<int>("document.querySelectorAll('.sp-card').length") == 0,
            $"page {w.PagesSize.Width:0} of {pageWidth:0}");
        w.ShowHistory();
        await Task.Delay(600);
        await Click(".sp-card .sp-head .icon");
        await WaitFor(() => !w.IsDrawerShowing("History"), 2000);
        await Task.Delay(400);
        Check("its close button closes it", !w.IsDrawerShowing("History") && w.DrawerContent is null);
        w.Library.RemoveBookmark(site.Base + "/panel-a.html");
        await w.CloseTabAsync(tab);
    }
}
