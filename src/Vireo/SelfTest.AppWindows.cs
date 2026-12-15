using Vireo.Controls;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// App windows. A page's own picture-in-picture window (Meet's call while you present) opens as a small window on top, as
    /// in other browsers: never as a tab in the browser. It closes when the page closes it, and when the app window goes. And
    /// the menu never offers to install an app that is already one.
    /// </summary>
    private async Task RunAppWindowStepsAsync()
    {
        using var site = new PageSite()
            .Html("/app/", "<!doctype html><title>Call</title><body><h1>Call</h1></body>")
            .Html("/other.html", "<!doctype html><title>Other</title><body>other</body>");
        var app = new WebApp("callapp", "Call App", site.Base + "/app/");
        var win = await MainWindow.OpenAppAsync(app);
        await win.Ready;
        var tab = win.Active!;
        await WaitFor(() => !tab.IsLoading && tab.Title == "Call");
        var browserTabs = w.AllTabs.Count;
        var appWindows = MainWindow.AppWindows.Count;
        // The app window's very first page has Vireo's page scripts (it loads at once; a call page never reloads).
        var scripts = await GestureEval(tab, "window.__vireoCapture === true");
        Check("an app window's first page has Vireo's page scripts", scripts.Contains("\"value\":true"), scripts);

        // The site card in an app window: from the shield before the app's name (design/app-site-info.png, A), hung under it.
        {
            await Task.Delay(500);
            var shown = await win.ShellQueryAsync<string>("""
                (() => { const s = document.getElementById('app-shield'), t = document.getElementById('app-title');
                  return (s.hidden ? 'hidden' : 'shown') + ' ' + (s.getBoundingClientRect().right <= t.getBoundingClientRect().left + 0.5 ? 'before the name' : 'not before'); })()
                """) ?? "no answer";
            var why = shown == "shown before the name" ? "" : await win.ShellQueryAsync<string>("`omni ${document.getElementById('omnibox').hidden} shield ${document.getElementById('shield').hidden} title '${document.getElementById('app-title').textContent}' ${document.documentElement.className}`") ?? "";
            Check("an app window shows the shield before its name", shown == "shown before the name", $"{shown} {why} {win.Active?.Url}");
            await win.ShellQueryAsync<bool>("(() => { document.getElementById('app-shield').click(); return true; })()");
            await WaitFor(() => win.PageInfoShowing, 3000);
            await Task.Delay(400);
            var hung = await win.ShellQueryAsync<string>("""
                (() => { const s = document.getElementById('app-shield').getBoundingClientRect(), c = document.querySelector('.c-card')?.getBoundingClientRect();
                  if (!c) return 'no card';
                  return (Math.abs(c.left - s.left) < 1.5 && Math.abs(c.top - s.bottom - 6) < 1.5 && s.top >= 0 && c.right <= innerWidth && c.bottom <= innerHeight ? 'under it' : 'elsewhere')
                    + ` card ${Math.round(c.left)},${Math.round(c.top)} shield ${Math.round(s.left)},${Math.round(s.bottom)}`; })()
                """) ?? "no answer";
            Check("clicking it opens the site card, hung under it", win.PageInfoShowing && hung.StartsWith("under it"), hung);
            await Shot("99b-app-site-card", win);
            // The bar (folded away in an app window until wanted) came down for it, and stays while the card is open.
            await Task.Delay(2000);
            var still = await win.ShellQueryAsync<double>("document.getElementById('app-shield').getBoundingClientRect().top");
            Check("the app's bar stays down while the card is open", win.PageInfoShowing && still >= 0, $"shield top {still:0}");
            // A click into the page closes it.
            var area = win.PageAreaPixels;
            var at = (IntPtr)(((area.Bottom - 40) << 16) | ((area.Left + area.Width / 2) & 0xFFFF));
            Host.Win32.PostMessage(win.Handle, 0x0201, (IntPtr)1, at);
            Host.Win32.PostMessage(win.Handle, 0x0202, IntPtr.Zero, at);
            Check("a click into the app's page closes it", await WaitFor(() => !win.PageInfoShowing, 2000));
            // Its link to the blocking details opens them in the app's own window.
            win.ShowPageInfo();
            await WaitFor(() => win.PageInfoShowing, 2000);
            await Task.Delay(300);
            await win.ShellQueryAsync<bool>("(() => { const b = document.querySelector('.c-card .c-foot .ghost'); b?.click(); return !!b; })()");
            var panel = await WaitFor(() => win.DrawerContent is not null, 3000);
            Check("its blocking details open in the app's window", panel && !win.PageInfoShowing, $"panel {win.DrawerContent}");
            await Shot("99c-app-blocking-panel", win);
            win.CloseDrawer();
            await Task.Delay(300);
        }

        const string open = "documentPictureInPicture.requestWindow({width:320,height:240}).then(p=>{window.__pip=p;p.document.body.innerHTML='<div style=\"font:600 15px Segoe UI;color:#fff;background:#202124;height:100vh;display:grid;place-items:center\">the call</div>';p.document.body.style.margin=0;return 'opened '+p.innerWidth}).catch(e=>'error '+e)";
        var got = await GestureEval(tab, open, awaitPromise: true);
        Check("the page's picture in picture opens", got.Contains("opened"), got);
        Check("as a small window of its own", await WaitFor(() => PagePipWindow.Open.Count == 1, 3000));
        var pip = PagePipWindow.Open.FirstOrDefault();
        Check("it stays on top", pip?.Topmost == true);
        Check("no tab opened in the browser", w.AllTabs.Count == browserTabs, $"{browserTabs} -> {w.AllTabs.Count}");
        Check("no other app window opened", MainWindow.AppWindows.Count == appWindows);
        Check("the app window keeps the keyboard", win.IsActive || !w.IsActive, $"app {win.IsActive}, pip {pip?.IsActive}");
        await Task.Delay(400);
        if (pip is not null)
        {
            try { using var picture = Native.CaptureOwnWindows(pip); picture.Save(System.IO.Path.Combine(outDir, "99-page-pip.png"), System.Drawing.Imaging.ImageFormat.Png); }
            catch (Exception ex) { Console.WriteLine("SKIP  picture of the small window: " + ex.Message); }
        }
        var size = await GestureEval(tab, "window.__pip.innerWidth+'x'+window.__pip.innerHeight");
        Check("at the size the page asked for", size.Contains("320x240"), size);
        Check("with Vireo's header strip above the page (site, Back to the tab, Close)", pip is not null && pip.WindowStyle == System.Windows.WindowStyle.None
            && Math.Abs(pip.ActualHeight - 240 - PagePipWindow.StripHeight) < 3, $"{pip?.ActualWidth:0}x{pip?.ActualHeight:0}");
        if (pip is not null)
        {
            w.Activate();
            await Task.Delay(400);
            pip.BackForTest();
            Check("Back to the tab brings the call's window in front, the small window stays", await WaitFor(() => win.IsActive, 3000) && PagePipWindow.Open.Count == 1);
        }
        var drawn = await GestureEval(tab, "window.__pip.document.body.textContent");
        Check("the page draws into it", drawn.Contains("the call"), drawn);

        await GestureEval(tab, "window.__pip.close()");
        Check("the page closes it", await WaitFor(() => PagePipWindow.Open.Count == 0, 3000));

        await GestureEval(tab, open, awaitPromise: true);
        await WaitFor(() => PagePipWindow.Open.Count == 1, 3000);
        win.NavigateActive(site.Base + "/other.html");
        Check("it closes when the page goes to another page", await WaitFor(() => PagePipWindow.Open.Count == 0, 4000));
        win.NavigateActive(site.Base + "/app/");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Call");

        // A page that stops its messages from reaching Vireo (Google Meet does): it still opens as a small window, not a tab.
        await GestureEval(tab, "chrome.webview.postMessage = function () { }; 1");
        got = await GestureEval(tab, open, awaitPromise: true);
        Check("a page that blocks its messages (as Meet does) still gets the small window", await WaitFor(() => PagePipWindow.Open.Count == 1, 3000) && w.AllTabs.Count == browserTabs, got);
        await GestureEval(tab, "window.__pip.close()");
        await WaitFor(() => PagePipWindow.Open.Count == 0, 3000);
        win.NavigateActive(site.Base + "/app/");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Call");

        // The same in a browser tab.
        var bt = await w.OpenTabAsync(site.Base + "/app/");
        await WaitFor(() => !bt.IsLoading && bt.Title == "Call");
        var count = w.AllTabs.Count;
        got = await GestureEval(bt, open, awaitPromise: true);
        Check("in a browser tab too: a small window, not a tab", await WaitFor(() => PagePipWindow.Open.Count == 1, 3000) && w.AllTabs.Count == count, got);
        await w.CloseTabAsync(bt, remember: false);
        Check("it closes with its tab", await WaitFor(() => PagePipWindow.Open.Count == 0, 5000));

        // An ordinary new window from an app still goes to the browser.
        await GestureEval(tab, "window.open('" + site.Base + "/other.html','_blank');1");
        Check("an ordinary link out of an app opens in the browser", await WaitFor(() => w.AllTabs.Any(t => t.Url.EndsWith("/other.html")), 5000));
        foreach (var t in w.AllTabs.Where(t => t.Url.EndsWith("/other.html")).ToList()) await w.CloseTabAsync(t, remember: false);

        // A window the page opened (here in the browser) that the page closes again: only its tab goes, never the whole
        // browser with every other tab (the engine's control closed the window: Meet's call window, sign-in pop-ups).
        var before = w.AllTabs.Count;
        await GestureEval(tab, "window.__w = window.open('about:blank', '_blank'); 1");
        await WaitFor(() => w.AllTabs.Count == before + 1, 5000);
        await Task.Delay(500);
        await GestureEval(tab, "window.__w.close(); 1");
        await Task.Delay(1500);
        Check("a page closing a window it opened closes that tab only, not the browser", w.IsVisible && w.AllTabs.Count == before && MainWindow.EveryWindow.Contains(w),
            $"visible {w.IsVisible}, tabs {before} -> {w.AllTabs.Count}");

        // Vireo as the default browser: a link from another program that belongs to an installed app opens in the app's
        // window, not in a browser tab; any other link still opens in the browser. (The app is only listed in the test
        // profile's apps.json: no shortcuts are made.)
        w.Profile.Apps.Save(app with { Installed = true });
        try
        {
            var tabsBefore = w.AllTabs.Count;
            MainWindow.OpenBrowserFromOutside(site.Base + "/app/?from=outside");
            var inApp = await WaitFor(() => win.Active is { } at && at.Url.Contains("from=outside") && !at.IsLoading, 6000);
            Check("a link of an installed app from another program opens in its window", inApp && w.AllTabs.Count == tabsBefore && MainWindow.AppWindows.Count == appWindows,
                $"app at {win.Active?.Url}, browser tabs {tabsBefore} -> {w.AllTabs.Count}, app windows {MainWindow.AppWindows.Count}");
            MainWindow.OpenBrowserFromOutside(site.Base + "/other.html?from=outside");
            Check("a link outside the app still opens in the browser", await WaitFor(() => w.AllTabs.Any(t => t.Url.Contains("other.html?from=outside")), 6000)
                && !(win.Active?.Url.Contains("other.html") ?? false));
            foreach (var t in w.AllTabs.Where(t => t.Url.Contains("from=outside")).ToList()) await w.CloseTabAsync(t, remember: false);

            var tabsThen = string.Join(" | ", w.AllTabs.Select(t => t.Url));
            win.Close();
            await WaitFor(() => MainWindow.AppWindowFor(app.Id) is null, 4000);
            var tabsClosed = w.AllTabs.Count;
            MainWindow.OpenBrowserFromOutside(site.Base + "/app/?from=closed");
            var reopened = await WaitFor(() => MainWindow.AppWindowFor(app.Id) is { Active: { IsLoading: false } at } && at.Url.Contains("from=closed"), 10000);
            // No browser tab was opened for it (a tab an earlier step left may close itself meanwhile: counted tabs are not compared).
            var openedInBrowser = w.AllTabs.Any(t => t.Url.Contains("from=closed"));
            Check("with the app closed, its link opens the app's window at that link", reopened && !openedInBrowser && w.AllTabs.Count <= tabsBefore,
                $"{MainWindow.AppWindowFor(app.Id)?.Active?.Url ?? "no app window"} loading {MainWindow.AppWindowFor(app.Id)?.Active?.IsLoading}; browser tabs {tabsBefore} -> {tabsClosed} after closing the app -> {w.AllTabs.Count}: {string.Join(" | ", w.AllTabs.Select(t => t.Url))} (before: {tabsThen})");
            win = MainWindow.AppWindowFor(app.Id) ?? win;
            tab = win.Active!;
            win.NavigateActive(site.Base + "/app/");
            await WaitFor(() => !tab.IsLoading && tab.Title == "Call");
        }
        finally { w.Profile.Apps.Forget(app.Id); }

        // The menu: an app window is already an app.
        Check("an app window's menu does not offer Install as an app", !win.MenuOffersInstallForTest());
        await GestureEval(tab, open, awaitPromise: true);
        await WaitFor(() => PagePipWindow.Open.Count == 1, 3000);
        win.Close();
        Check("closing the app window closes its picture in picture", await WaitFor(() => PagePipWindow.Open.Count == 0, 5000));

        var page = await w.OpenTabAsync(site.Base + "/other.html");
        await WaitFor(() => !page.IsLoading && page.Title == "Other");
        Check("a browser tab's menu still offers it", w.MenuOffersInstallForTest());
        await w.CloseTabAsync(page, remember: false);
    }
}
