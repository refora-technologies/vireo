using System.IO;
using System.Windows.Input;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Vireo's own pages stay Vireo's: a website cannot send a tab to the start page or Settings (where a page could see
    /// what they show). Also records whether an installed extension's script runs on the start page.
    /// </summary>
    private async Task RunOwnPagesStepsAsync()
    {
        using var site = new PageSite()
            .Html("/sendhome.html", """
                <!doctype html><title>Send home</title><body><a id="go" href="https://vireo.test/newtab.html">start page</a>
                <script>setTimeout(() => { location.href = 'https://vireo.test/settings.html'; }, 300);</script></body>
                """)
            .Html("/plain.html", "<!doctype html><title>Plain</title><body>plain</body>")
            .Html("/quick.html", "<!doctype html><title>Quick</title><body><script>location.replace(location.search.slice(1));</script></body>")
            .Html("/redirect", "");
        site.Intercept = c =>
        {
            if (c.Request.Url?.AbsolutePath != "/redirect") return false;
            c.Response.StatusCode = 302;
            c.Response.RedirectLocation = "https://vireo.test/newtab.html";
            return true;
        };
        var tab = await w.OpenTabAsync(site.Base + "/sendhome.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Send home");
        await Task.Delay(1500);
        Check("a website cannot send its tab to Vireo's Settings", tab.Url.StartsWith(site.Base) && !tab.IsStartPage, tab.Url);
        await w.EvalAsync(tab, "document.getElementById('go').click()");
        await Task.Delay(1500);
        Check("nor to the start page by a link", tab.Url.StartsWith(site.Base) && !tab.IsStartPage, tab.Url);
        // Straight after Vireo opened a page (its own mark still fresh), the page jumps to the start page's exact address.
        foreach (var target in new[] { "https://vireo.test/newtab.html", w.StartPageUrl, "https://vireo.test/settings.html" })
        {
            w.Navigate(tab, site.Base + "/quick.html?" + target);
            await Task.Delay(1800);
            Check($"nor straight after Vireo opened it ({target[16..]})", tab.Url.StartsWith(site.Base) && !tab.IsStartPage && !MainWindow.IsSettingsUrl(tab.Url), tab.Url);
        }
        // A server redirect to the start page.
        w.Navigate(tab, site.Base + "/redirect");
        await Task.Delay(1800);
        Check("nor by a server's redirect", !tab.IsStartPage && !MainWindow.IsSettingsUrl(tab.Url), tab.Url);
        // The same from a new tab (the tab is still on the start page when the server answers).
        var fresh = await w.OpenTabAsync(null);
        await WaitFor(() => fresh.IsStartPage && !fresh.IsLoading, 5000);
        await w.EvalAsync(fresh, "window.__sameDocument = 1");
        w.Navigate(fresh, site.Base + "/redirect");
        await Task.Delay(1800);
        // Refused: the tab is still the very start page it was (the redirect did not load a new one).
        var same = await w.EvalAsync(fresh, "String(window.__sameDocument)");
        Check("nor by a redirect from a new tab", same == "\"1\"", $"{fresh.Url} start={fresh.IsStartPage} same={same}");
        await w.CloseTabAsync(fresh);
        // A page that opens the start page in a new window: it gets nothing of the start page's data.
        w.Navigate(tab, site.Base + "/plain.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Plain");
        var before = w.AllTabs.Count;
        await w.EvalAsync(tab, "window.open('https://vireo.test/newtab.html')");
        await Task.Delay(1500);
        var opened = w.AllTabs.Skip(before).FirstOrDefault();
        if (opened is not null)
        {
            var shown = await w.EvalAsync(opened, "String(document.querySelectorAll('#suggest a, #jumpBox a, #contBox a').length)");
            Check("a start page a website opened shows none of your sites or tabs", shown is "\"0\"" or "null" or "", shown);
            await w.CloseTabAsync(opened);
        }
        else Console.WriteLine("INFO  the website's new window was not opened (pop-up blocking)");
        // Vireo itself still opens them (the address bar is Vireo's).
        w.Navigate(tab, null);
        await WaitFor(() => tab.IsStartPage, 5000);
        Check("Vireo itself still opens the start page", tab.IsStartPage, tab.Url);
        // Back from a site to the start page the tab began on is fine.
        w.Navigate(tab, site.Base + "/plain.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Plain");
        w.HandleShortcut(Key.Left, ModifierKeys.Alt);
        await WaitFor(() => tab.IsStartPage, 5000);
        Check("going back to the start page the tab began on still works", tab.IsStartPage, tab.Url);
        await w.CloseTabAsync(tab);

        if (!w.ExtensionsAvailable) { Console.WriteLine("SKIP  extension on the start page (no profile yet)"); return; }
        var dir = MakeSampleExtension();
        try
        {
            var error = await w.InstallExtensionAsync(() => w.Extensions.InstallFolderAsync(w.CurrentProfile!, dir));
            await w.RefreshExtensionsAsync();
            var start = await w.OpenTabAsync(null);
            await WaitFor(() => start.IsStartPage && !start.IsLoading, 5000);
            var marked = "";
            for (var i = 0; i < 20 && marked != "\"yes\""; i++) { await Task.Delay(200); marked = await w.EvalAsync(start, "String(document.documentElement.getAttribute('data-vireo-ext'))"); }
            // Information, not a pass/fail: it decides whether Vireo's pages move to a scheme of their own.
            Console.WriteLine($"INFO  an extension's script on the start page: {(marked == "\"yes\"" ? "RUNS" : "does not run")} (install: {(error.Length == 0 ? "ok" : error)})");
            await w.CloseTabAsync(start);
            foreach (var e in w.InstalledExtensions.ToList()) await w.Extensions.RemoveAsync(w.CurrentProfile!, e.Id);
            await w.RefreshExtensionsAsync();
        }
        finally { try { Directory.Delete(dir, true); } catch { /* in use */ } }
    }

    /// <summary>
    /// Nothing of a session is lost: a tab's Back and Forward survive its sleep (and so a restart), and a closed window comes
    /// back whole with Ctrl+Shift+T.
    /// </summary>
    private async Task RunSessionStepsAsync()
    {
        using var site = new PageSite()
            .Html("/a.html", "<!doctype html><title>Page A</title><body>a</body>")
            .Html("/b.html", "<!doctype html><title>Page B</title><body>b</body>")
            .Html("/c.html", "<!doctype html><title>Page C</title><body>c</body>")
            .Html("/x.html", "<!doctype html><title>Page X</title><body>x</body>");

        // Back and Forward, kept by Vireo through the tab's sleep.
        var tab = await w.OpenTabAsync(site.Base + "/a.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Page A");
        w.Navigate(tab, site.Base + "/b.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Page B");
        w.Navigate(tab, site.Base + "/c.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Page C");
        await WaitFor(() => tab.Trail.Back()?.Count >= 2, 3000);
        Check("the tab's Back list is kept by Vireo", string.Join(",", tab.Trail.Back()?.Select(s => s.Url[^6..]) ?? []) == "b.html,a.html",
            string.Join(",", tab.Trail.Back()?.Select(s => s.Url) ?? []));
        var saved = w.CurrentSession().Tabs.FirstOrDefault(t => t.Url.EndsWith("/c.html"));
        Check("and saved with the session", saved?.Back?.Count == 2, saved?.Back?.Count.ToString() ?? "no tab");

        var other = await w.OpenTabAsync(site.Base + "/x.html");
        await WaitFor(() => !other.IsLoading);
        w.Discard(tab); // asleep: its page engine (and the engine's own history) is gone
        Check("a tab put to sleep keeps Back", tab.View is null && tab.Trail.CanBackBeyond);
        await w.ActivateAsync(tab);
        await WaitFor(() => !tab.IsLoading && tab.Title == "Page C" && tab.View is not null, 8000);
        await WaitFor(() => tab.CanGoBack, 3000);
        Check("woken, its Back button works", tab.CanGoBack);
        w.HandleShortcut(Key.Left, ModifierKeys.Alt);
        await WaitFor(() => !tab.IsLoading && tab.Title == "Page B", 6000);
        Check("Back goes to the page before it", tab.Title == "Page B", tab.Url);
        w.HandleShortcut(Key.Left, ModifierKeys.Alt);
        await WaitFor(() => !tab.IsLoading && tab.Title == "Page A", 6000);
        Check("and again to the one before that", tab.Title == "Page A", tab.Url);
        await WaitFor(() => tab.CanGoForward, 3000);
        w.HandleShortcut(Key.Right, ModifierKeys.Alt);
        await WaitFor(() => !tab.IsLoading && tab.Title == "Page B", 6000);
        Check("Forward comes back", tab.Title == "Page B", tab.Url);
        await w.CloseTabAsync(other);
        await w.CloseTabAsync(tab);

        // A whole window closed, then brought back.
        var tabs = new[] { "a", "b", "c" }.Select(x => new SessionTab($"{site.Base}/{x}.html", "Page " + x.ToUpperInvariant(), false)).ToList();
        var win = w.OpenWindow(async x => await x.RestoreSessionAsync(new SessionState(tabs, 1)));
        await win.Ready;
        await WaitFor(() => win.AllTabs.Count >= 3, 8000);
        var before = MainWindow.NormalWindows.Count;
        win.Close();
        await WaitFor(() => MainWindow.NormalWindows.Count == before - 1, 5000);
        var closed = w.RecentlyClosed.FirstOrDefault();
        Check("a closed window is kept whole in Recently closed", closed?.Window?.Tabs.Count == 3, closed is null ? "nothing" : MainWindow.ClosedLabel(closed));
        Check("named by its tabs", closed is not null && MainWindow.ClosedLabel(closed) == "Window: 3 tabs", closed is null ? "" : MainWindow.ClosedLabel(closed));
        w.HandleShortcut(Key.T, ModifierKeys.Control | ModifierKeys.Shift);
        await WaitFor(() => MainWindow.NormalWindows.Count == before, 8000);
        var back = MainWindow.NormalWindows.LastOrDefault();
        await WaitFor(() => back?.AllTabs.Count >= 3, 8000);
        Check("Ctrl+Shift+T brings the whole window back", back is not null && back != w && back.AllTabs.Count == 3 && back.AllTabs[1].Title == "Page B",
            back is null ? "no window" : string.Join(", ", back.AllTabs.Select(t => t.Title)));
        back?.Close();
        await WaitFor(() => MainWindow.NormalWindows.Count == before - 1, 5000);
        // Not this window's own entry again (closing a test window adds one; clear it so later steps start clean).
        if (w.RecentlyClosed.FirstOrDefault()?.Window is not null) w.ClearRecentlyClosedForTest();
    }
}
