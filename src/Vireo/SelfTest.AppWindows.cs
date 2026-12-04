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
