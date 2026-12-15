using System.IO;
using System.Text.Json;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The History panel of the 2026-12-15 design, used as a person would: Recently closed comes first (a closed file by its
    /// name, with a file's mark; a closed window as one card with Restore); a row brings its tab back; "Save this session"
    /// keeps the session and its name can be typed at once; Choose tabs opens only the ticked ones; a kept session comes
    /// back as a window; the day's visits are grouped into sittings, and a sitting can be removed and the removal undone.
    /// The menu's Recently closed ends with "Show all history"; Settings has "History and suggestions"; the start page's
    /// suggestions have a menu with why, and "Never" can be undone.
    /// </summary>
    private async Task RunHistoryPanelStepsAsync()
    {
        using var site = new PageSite()
            .Html("/hp-a.html", "<!doctype html><title>History page A</title><body>A</body>")
            .Html("/hp-b.html", "<!doctype html><title>History page B</title><body>B</body>")
            .Html("/hp-c.html", "<!doctype html><title>History page C</title><body>C</body>")
            .Html("/files/Quarterly%20report.pdf", "<!doctype html><body>a file</body>");
        async Task<T?> Q<T>(string script) => await w.ShellQueryAsync<T>(script);
        string S(string text) => JsonSerializer.Serialize(text);
        async Task<string[]> Texts(string selector) => await Q<string[]>($"[...document.querySelectorAll('.sp-card {selector}')].map(e => e.textContent)") ?? [];
        // Clicks the element under .sp-card matching the selector whose text is (or starts with) the given words.
        async Task<bool> Click(string selector, string? text = null, bool starts = false) => await Q<bool>(
            $"(() => {{ const t = {S(text ?? "")}; const e = [...document.querySelectorAll('.sp-card {selector}')].find(x => !t || ({(starts ? "true" : "false")} ? x.textContent.startsWith(t) : x.textContent === t)); if (!e) return false; e.click(); return true; }})()");
        async Task OpenHistory()
        {
            w.CloseDrawer();
            await Task.Delay(300);
            w.ShowHistory();
            await WaitFor(() => w.IsDrawerShowing("History"), 2000);
            await Task.Delay(700);
        }

        var errorsBefore = App.Errors;
        w.ClearRecentlyClosedForTest();
        var folder = SessionStore.SavedFolder(Path.Combine(w.DataFolderForTest, "session.json"));
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }

        // Two pages one after the other (a sitting), a file opened straight, then closed.
        var a = await w.OpenTabAsync(site.Base + "/hp-a.html");
        await WaitFor(() => !a.IsLoading && a.Title == "History page A");
        w.Navigate(a, site.Base + "/hp-b.html");
        await WaitFor(() => !a.IsLoading && a.Title == "History page B");
        var file = await w.OpenTabAsync(site.Base + "/files/Quarterly%20report.pdf");
        await WaitFor(() => !file.IsLoading, 5000);
        await w.CloseTabAsync(file);
        await Task.Delay(400);

        await OpenHistory();
        var heads = await Texts(".k-text");
        var titles = await Texts(".k-entry-title");
        Check("History starts with Recently closed", heads.Length > 0 && heads.Contains("Recently closed") && Array.IndexOf(heads, "Recently closed") < Math.Max(0, Array.IndexOf(heads, "Today")), string.Join(" | ", heads.Take(6)));
        Check("a closed file is named by its file name", titles.Contains("Quarterly report.pdf"), string.Join(" | ", titles.Take(5)));
        Check("with a file's mark, not a site's icon", await Q<bool>("[...document.querySelectorAll('.sp-card .k-entry')].some(e => e.textContent.includes('Quarterly report.pdf') && e.querySelector('img')?.src.startsWith('data:image/svg'))"));
        Check("the day's visits are a sitting: its times, pages and sites", heads.Contains("Today") && heads.Any(t => t.Contains(" page") && t.Contains(" site")), string.Join(" | ", heads.Where(t => t.Contains("page"))));
        Check("its pages are listed under it, the newest first", Array.IndexOf(titles, "History page B") >= 0 && Array.IndexOf(titles, "History page B") < Array.IndexOf(titles, "History page A"),
            string.Join(" | ", titles));
        await Shot("history-panel");

        // A closed row brings its tab back, and leaves the list.
        var tabsBefore = w.AllTabs.Count;
        await Click(".k-entry", "Quarterly report.pdf", starts: true);
        await WaitFor(() => w.AllTabs.Count == tabsBefore + 1, 4000);
        await Task.Delay(400);
        Check("a closed row opens its tab again", w.AllTabs.Count == tabsBefore + 1, $"{tabsBefore} -> {w.AllTabs.Count}");
        Check("and leaves Recently closed", !w.RecentlyClosed.Any(c => c.Url.Contains("Quarterly")) && !(await Texts(".k-text")).Contains("Recently closed"));
        if (w.AllTabs.LastOrDefault(t => t.Url.Contains("Quarterly")) is { } reopened) await w.CloseTabAsync(reopened);
        w.ClearRecentlyClosedForTest();

        // A whole window closed: one card, its sites, Restore.
        var win = w.OpenWindow(async x => await x.RestoreSessionAsync(new SessionState([new SessionTab(site.Base + "/hp-b.html", "History page B", false), new SessionTab(site.Base + "/hp-c.html", "History page C", false)], 0)));
        await win.Ready;
        await WaitFor(() => win.AllTabs.Count >= 2, 8000);
        var windows = MainWindow.NormalWindows.Count;
        win.Close();
        await WaitFor(() => MainWindow.NormalWindows.Count == windows - 1, 5000);
        await OpenHistory();
        heads = await Texts(".k-text");
        Check("a closed window is one card: \"Window · 2 tabs\"", heads.Contains("Window · 2 tabs"), string.Join(" | ", heads.Take(6)));
        await Shot("history-closed-window");
        await Click(".k-frame .pbtn", "Restore");
        await WaitFor(() => MainWindow.NormalWindows.Count == windows, 8000);
        var back = MainWindow.NormalWindows.LastOrDefault();
        await WaitFor(() => back?.AllTabs.Count >= 2, 6000);
        Check("its Restore brings the window back with its tabs", back is not null && back != w && back.AllTabs.Count == 2, back is null ? "none" : string.Join(", ", back.AllTabs.Select(t => t.Title)));
        Check("and says so", w.LastToastForTest?.Title == "Window restored · 2 tabs", w.LastToastForTest?.Title ?? "no toast");
        back?.Close();
        await WaitFor(() => MainWindow.NormalWindows.Count == windows - 1, 5000);
        w.ClearRecentlyClosedForTest();

        // Save this session: kept, and its name can be typed at once.
        await OpenHistory();
        await Click(".pbtn", "Save this session");
        await WaitFor(() => SessionStore.SavedSessions(Path.Combine(w.DataFolderForTest, "session.json"), w.Profile.Vault).Count == 1, 3000);
        await Task.Delay(500);
        var kept = SessionStore.SavedSessions(Path.Combine(w.DataFolderForTest, "session.json"), w.Profile.Vault);
        Check("Save this session keeps it", kept.Count == 1 && kept[0].State.TabCount >= 1, $"{kept.Count} kept");
        Check("its name box has the keyboard, the name selected to type over",
            await Q<bool>("document.activeElement?.classList.contains('k-input') && document.activeElement.selectionEnd - document.activeElement.selectionStart === document.activeElement.value.length && document.activeElement.value.startsWith('Saved ')"));
        await Q<bool>("(() => { const i = document.activeElement; i.value = 'Selftest trip'; i.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true })); return true; })()");
        await WaitFor(() => SessionStore.SavedSessions(Path.Combine(w.DataFolderForTest, "session.json"), w.Profile.Vault).FirstOrDefault()?.Name == "Selftest trip", 3000);
        await Task.Delay(400);
        Check("Enter gives it the name", SessionStore.SavedSessions(Path.Combine(w.DataFolderForTest, "session.json"), w.Profile.Vault).FirstOrDefault()?.Name == "Selftest trip");
        Check("and it is listed under Earlier sessions by its name", (await Texts(".k-text")).Contains("Selftest trip"));
        Check("the saved file is locked", kept.Count == 1 && Vault.IsLockedFile(kept[0].Path));
        await Shot("history-kept-session");

        // Choose tabs: only the ticked ones open, here.
        await Q<bool>("(() => { const row = [...document.querySelectorAll('.sp-card .k-cols')].find(r => r.textContent.includes('Selftest trip')); const b = row?.querySelector('button[aria-haspopup=menu]'); if (!b) return false; b.click(); return true; })()");
        await Task.Delay(300);
        var items = await Q<string[]>("[...document.querySelectorAll('.k-list .item .label')].map(e => e.textContent)") ?? [];
        Check("a session's menu offers Choose tabs, Rename and Remove", items.Contains("Choose tabs…") && items.Contains("Rename…") && items.Contains("Remove"), string.Join(" | ", items));
        await Q<bool>("(() => { const e = [...document.querySelectorAll('.k-list .item')].find(x => x.textContent.includes('Choose tabs')); if (!e) return false; e.click(); return true; })()");
        await Task.Delay(600);
        var boxes = await Q<int>("document.querySelectorAll('.sp-card .k-check').length");
        Check("Choose tabs lists the session's tabs with boxes to tick", boxes >= 1 && (await Texts(".k-text")).Contains("Choose tabs"), $"{boxes} boxes");
        Check("nothing to open until one is ticked", await Q<bool>("[...document.querySelectorAll('.sp-card .pbtn')].some(b => b.textContent === 'Tick the tabs to open' && b.disabled)"));
        await Click(".k-check");
        await Task.Delay(400);
        tabsBefore = w.AllTabs.Count;
        await Click(".pbtn", "Open 1 tab");
        await WaitFor(() => w.AllTabs.Count == tabsBefore + 1, 4000);
        Check("the ticked tab opens here, asleep", w.AllTabs.Count == tabsBefore + 1 && w.AllTabs[^1] != w.Active, $"{tabsBefore} -> {w.AllTabs.Count}");
        await Task.Delay(400);
        Check("and the panel is back to History", (await Texts(".k-text")).Contains("Earlier sessions"));
        if (w.AllTabs.Count == tabsBefore + 1) await w.CloseTabAsync(w.AllTabs[^1]);

        // A kept session comes back as a window of its own.
        windows = MainWindow.NormalWindows.Count;
        await Q<bool>("(() => { const row = [...document.querySelectorAll('.sp-card .k-cols')].find(r => r.textContent.includes('Selftest trip')); const b = [...(row?.querySelectorAll('.pbtn') || [])].find(x => x.textContent === 'Restore'); if (!b) return false; b.click(); return true; })()");
        await WaitFor(() => MainWindow.NormalWindows.Count == windows + 1, 8000);
        var restored = MainWindow.NormalWindows.LastOrDefault();
        await WaitFor(() => restored?.AllTabs.Count >= 1, 6000);
        Check("a kept session's Restore opens it as a window next to this one", restored is not null && restored != w && restored.AllTabs.Count >= 1, $"{windows} -> {MainWindow.NormalWindows.Count}");
        restored?.Close();
        await WaitFor(() => MainWindow.NormalWindows.Count == windows, 5000);
        w.ClearRecentlyClosedForTest();

        // A sitting removed, and the removal undone.
        await OpenHistory();
        var since = DateTime.Today;
        var visitsBefore = w.Library.Visits(since).Count;
        await Q<bool>("(() => { const b = document.querySelector('.sp-card button[aria-label=\"Remove this sitting from history\"]'); if (!b) return false; b.click(); return true; })()");
        await WaitFor(() => w.Library.Visits(since).Count < visitsBefore, 3000);
        var visitsAfter = w.Library.Visits(since).Count;
        Check("a sitting's remove button takes its visits out of history", visitsAfter < visitsBefore, $"{visitsBefore} -> {visitsAfter}");
        Check("with Undo", w.LastToastForTest is { } t1 && t1.Title.StartsWith("Removed ") && t1.Actions.Contains("Undo"), w.LastToastForTest?.Title ?? "no toast");
        w.PressToastActionForTest(0);
        await WaitFor(() => w.Library.Visits(since).Count == visitsBefore, 3000);
        Check("Undo puts them back", w.Library.Visits(since).Count == visitsBefore, $"{w.Library.Visits(since).Count} of {visitsBefore}");
        w.CloseDrawer();

        // The menu's Recently closed leads to History.
        var recent = w.MainMenuItems().FirstOrDefault(i => i.Id == "recent");
        Check("the menu's Recently closed ends with Show all history", recent?.Sub?.LastOrDefault()?.Id == "closed:history", string.Join(" | ", recent?.Sub?.Select(s => s.Label ?? s.Id) ?? []));

        // Settings: History and suggestions.
        w.Settings.SettingsSection = "History and suggestions";
        await w.ShowSettingsAsync();
        await WaitFor(() => w.SettingsShowing, 6000);
        await Task.Delay(700);
        var page = (await w.SettingsEvalAsync("document.body.innerText")).Trim('"');
        Check("Settings has History and suggestions, with what was learned and Forget everything",
            page.Contains("History and suggestions") && page.Contains("What Vireo has learned") && page.Contains("Forget everything") && page.Contains("Keep visits for"),
            page.Length > 200 ? page[..200] : page);
        await Shot("settings-history");
        await w.CloseSettingsAsync();

        // The start page: why a suggestion is there, Never, and Undo.
        var habits = w.HabitsForTest;
        var now = DateTime.Now;
        for (var i = 1; i <= 6; i++) habits.Record("https://hp-news.example/", "HP News", now.AddDays(-i));
        var start = await w.OpenTabAsync(null);
        await WaitFor(() => start.View?.CoreWebView2 is not null && !start.IsLoading, 6000);
        async Task<string> P(string js) => start.View?.CoreWebView2 is { } c ? await c.ExecuteScriptAsync(js) : "null";
        // (Asked of the page and awaited: never waited on with .Result, which would hold the window's own thread.)
        for (var i = 0; i < 60 && await P("!!document.querySelector('#suggest .sg-more')") != "true"; i++) await Task.Delay(100);
        Check("a suggestion on the start page has a quiet menu button", await P("!!document.querySelector('#suggest .sg-more')") == "true");
        await P("document.querySelector('#suggest .sg-more').click()");
        await Task.Delay(300);
        var pop = (await P("document.querySelector('.sg-pop')?.innerText || ''")).Trim('"');
        Check("its menu says why, with Not today, Never and the settings", pop.Contains("Why this") && pop.Contains("Not today") && pop.Contains("Never suggest hp-news.example") && pop.Contains("Suggestion settings"), pop.Replace("\\n", " / "));
        await Shot("start-suggestion-menu");
        Check("Esc closes it", await P("(() => { document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })); return !document.querySelector('.sg-pop'); })()") == "true");
        await P("document.querySelector('#suggest .sg-more').click()");
        await Task.Delay(200);
        await P("document.querySelector('.sg-pop [data-a=never]').click()");
        await WaitFor(() => habits.Never.Contains("hp-news.example"), 3000);
        Check("Never suggest turns the site away", habits.Never.Contains("hp-news.example") && !habits.Sites.ContainsKey("hp-news.example"));
        Check("with Undo", w.LastToastForTest is { } t2 && t2.Title.Contains("won't be suggested") && t2.Actions.Contains("Undo"), w.LastToastForTest?.Title ?? "no toast");
        w.PressToastActionForTest(0);
        Check("Undo brings it back, with what was known", !habits.Never.Contains("hp-news.example") && habits.Sites.TryGetValue("hp-news.example", out var back2) && back2.Total >= 5);
        await w.CloseTabAsync(start);

        // Windows were restored and closed again at once above (one while still bringing its tabs back): nothing went wrong.
        Check("restoring and closing windows at once writes no error to the log", App.Errors == errorsBefore, $"{App.Errors - errorsBefore} errors");
        habits.Forget("hp-news.example");
        await w.CloseTabAsync(a);
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
        w.ClearRecentlyClosedForTest();
    }
}
