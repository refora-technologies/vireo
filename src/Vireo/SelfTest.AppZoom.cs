using System.Text.Json;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// An app's zoom stays, without fail: on every page of the app (also on another of its sites, as a mail app goes through
    /// its sign-in site), after a reload, when the engine sets it back by itself, and when the app is opened again. It is kept
    /// by the app, apart from the sites' zooms (which make room for new ones), until the person resets it.
    /// </summary>
    private async Task RunAppZoomStepsAsync()
    {
        using var site = new PageSite()
            .Html("/zoomapp/", "<!doctype html><title>Zoom app</title><body style='font:20px Segoe UI'>app</body>")
            .Html("/zoomapp/two.html", "<!doctype html><title>Zoom two</title><body>two</body>");
        var other = site.Base.Replace("127.0.0.1", "localhost"); // the same app on another of its sites
        var app = new WebApp("zoomapp", "Zoom App", site.Base + "/zoomapp/");
        var win = await MainWindow.OpenAppAsync(app);
        await win.Ready;
        var tab = win.Active!;
        await WaitFor(() => !tab.IsLoading && tab.Title == "Zoom app");
        double Zoom() => win.Active is { } a ? MainWindow.EngineZoomForTest(a) : 0; // the engine's own figure: what the page is shown at

        win.ZoomActive(1.25);
        await Task.Delay(400);
        var chosen = Zoom();
        Check("an app zooms", chosen > 1.2, $"{chosen:0.00}");
        Check("and the zoom is kept for the app (not for the site)", win.Settings.AppZoom.TryGetValue("zoomapp", out var kept) && Math.Abs(kept - chosen) < 0.01 && !win.Settings.SiteZoom.ContainsKey("127.0.0.1"),
            $"apps {JsonSerializer.Serialize(win.Settings.AppZoom)}, sites {JsonSerializer.Serialize(win.Settings.SiteZoom)}");

        win.NavigateActive(site.Base + "/zoomapp/two.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Zoom two");
        await Task.Delay(300);
        Check("another page of the app keeps it", Math.Abs(Zoom() - chosen) < 0.01, $"{Zoom():0.00}");
        win.NavigateActive(other + "/zoomapp/");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Zoom app" && tab.Url.Contains("localhost"));
        await Task.Delay(300);
        Check("so does another of its sites", Math.Abs(Zoom() - chosen) < 0.01, $"{Zoom():0.00} on {tab.Url}");

        tab.View!.CoreWebView2.Reload();
        await WaitFor(() => !tab.IsLoading);
        await Task.Delay(400);
        Check("and a reload", Math.Abs(Zoom() - chosen) < 0.01, $"{Zoom():0.00}");

        // The engine setting the zoom back by itself (no Ctrl held, not Vireo's zoom buttons), which the control does not
        // always hear of: the next page of the app is at the app's zoom again (the control's own copy still said it was).
        MainWindow.SetEngineZoomForTest(tab, 1.0);
        await Task.Delay(200);
        win.NavigateActive(site.Base + "/zoomapp/two.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Zoom two");
        await Task.Delay(300);
        Check("the engine setting it back by itself does not lose it", Math.Abs(Zoom() - chosen) < 0.01 && win.Settings.AppZoom.ContainsKey("zoomapp"),
            $"{Zoom():0.00}, kept {JsonSerializer.Serialize(win.Settings.AppZoom)}");

        // Many sites zoomed since: an app's zoom is not pushed out.
        for (var i = 0; i < Settings.MaxSiteZooms + 5; i++) win.Settings.SiteZoom[$"site{i}.example"] = 1.1;
        win.Close();
        await Task.Delay(800);
        var again = await MainWindow.OpenAppAsync(app);
        await again.Ready;
        var tab2 = again.Active!;
        await WaitFor(() => !tab2.IsLoading && tab2.Title == "Zoom app");
        await Task.Delay(300);
        Check("opened again, the app is at its zoom", Math.Abs(MainWindow.EngineZoomForTest(tab2) - chosen) < 0.01, $"{MainWindow.EngineZoomForTest(tab2):0.00}");

        again.ResetZoomActive();
        await Task.Delay(400);
        Check("resetting the zoom forgets it for the app", Math.Abs(MainWindow.EngineZoomForTest(tab2) - 1) < 0.01 && !again.Settings.AppZoom.ContainsKey("zoomapp"), JsonSerializer.Serialize(again.Settings.AppZoom));
        foreach (var k in again.Settings.SiteZoom.Keys.Where(k => k.EndsWith(".example")).ToList()) again.Settings.SiteZoom.Remove(k);
        again.Close();
    }
}
