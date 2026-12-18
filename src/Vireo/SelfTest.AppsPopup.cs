using System.Text.Json;
using System.IO;
using System.Windows;
using Vireo.Controls;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The Apps popup as a person uses it: it opens, its options fit, a click on the browser puts it away (as a flyout does),
    /// closing the browser leaves it open with Vireo by the clock, closing it frees the page engine, and it opens again with
    /// no browser at all. Runs after the background steps: it closes the browser for real.
    /// </summary>
    private async Task RunAppsPopupStepsAsync()
    {
        var browser = MainWindow.EveryWindow.FirstOrDefault(x => x.IsLoaded);
        if (browser is null)
        {
            MainWindow.OpenBrowserFromBackground(null);
            await WaitFor(() => MainWindow.EveryWindow.Any(x => x.IsLoaded), 15000);
            browser = MainWindow.EveryWindow.FirstOrDefault(x => x.IsLoaded);
        }
        if (browser is null) { Check("a browser window to start the Apps steps from", false); return; }
        await browser.Ready;
        MainWindow.SelfTestClosesForReal = true;
        try
        {
            // It opens, with its page drawn.
            browser.Activate();
            PrismWidget.ShowWidget();
            await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
            Check("Apps opens (Alt+G)", PrismWidget.IsShowing && PrismWidget.PageReadyForTest);
            Check("Apps is not on the taskbar as a running app", PrismWidget.WindowForTest is { } appsWindow && !OnTaskbar(appsWindow));
            await Task.Delay(900);
            await AppsShot("95-apps");
            var header = await AppsEval("(() => { const n = document.getElementById('pName'), m = document.getElementById('pMail'); return [n, m].filter(e => e && e.scrollWidth > e.clientWidth + 1).map(e => e.textContent).join(' | '); })()");
            Check("the header's words fit (nothing cut short)", header == "\"\"", header);

            // No ring around the profile picture (his pick).
            var ring = (await AppsEval("getComputedStyle(document.querySelector('.avatar'), '::before').content")).Trim('"');
            Check("no ring around the profile picture", ring is "none" or "normal", ring);
            // Its options: a page that slides in inside the window (his pick A); the window keeps its size; Back closes it.
            var sizeBefore = PrismWidget.WindowForTest is { } wb ? (wb.ActualWidth, wb.ActualHeight) : (0, 0);
            await AppsEval("document.getElementById('btnPrefs').click()");
            await Task.Delay(900);
            var page = (await AppsEval("(() => { const p = document.getElementById('prefs'), r = p.getBoundingClientRect(); return [p.hidden ? 'hidden' : 'shown', Math.round(r.left), Math.round(r.top), Math.round(innerWidth - r.right), Math.round(innerHeight - r.bottom), document.querySelector('.op-t')?.textContent].join(' | '); })()")).Trim('"');
            var sizeOpen = PrismWidget.WindowForTest is { } wo ? (wo.ActualWidth, wo.ActualHeight) : (0, 0);
            var why = page == "shown | 0 | 0 | 0 | 0 | Options" ? "" : (await AppsEval("(() => { const p = document.getElementById('prefs'); return 'warm ' + document.documentElement.dataset.prefsWarm + ', class ' + p.className + ', anim ' + p.getAnimations().map(a => a.animationName + ' ' + a.playState + ' ' + Math.round(a.currentTime)).join(',') + ', hidden-doc ' + document.hidden; })()")).Trim('"');
            Check("Options open as a page filling the window, with Back and its title", page == "shown | 0 | 0 | 0 | 0 | Options", $"{page} {why}");
            Check("the window keeps its size while Options show", Math.Abs(sizeOpen.Item1 - sizeBefore.Item1) < 2 && Math.Abs(sizeOpen.Item2 - sizeBefore.Item2) < 2, $"{sizeBefore} -> {sizeOpen}");
            await AppsShot("96-apps-options");
            var spill = await AppsEval("""
                (() => {
                  const p = document.getElementById('prefs'); if (!p || p.hidden) return 'no panel';
                  const box = p.getBoundingClientRect(), bad = [];
                  p.querySelectorAll('span, button, b, div').forEach(e => {
                    if (e.closest('.op-head, [inert]')) return; // the page's own header runs edge to edge; a style's small player is a picture
                    const r = e.getBoundingClientRect();
                    if (!r.width) return;
                    const label = (e.id || e.className || e.tagName) + ' "' + (e.textContent || '').trim().slice(0, 24) + '"';
                    if (r.right > box.right - 4 || r.left < box.left + 4) bad.push('outside: ' + label);
                    else if (e.children.length === 0 && e.clientWidth > 0 && e.scrollWidth > e.clientWidth + 1) bad.push('spills or cut: ' + label);
                  });
                  return bad.join(' | ');
                })()
                """);
            Check("the options fit inside their page", spill == "\"\"", spill);
            await AppsEval("document.getElementById('btnPrefsBack').click()");
            await Task.Delay(500);
            Check("Back closes Options", (await AppsEval("document.getElementById('prefs').hidden ? 'closed' : 'open'")).Trim('"') == "closed");

            await RunAppsNowPlayingAsync(browser);
            await RunAppsPopupUseAsync(browser);
            PrismWidget.ShowWidget();
            await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
            await Task.Delay(600);

            // Apps is a window of its own: using the browser (its close button, say) leaves it open.
            browser.Activate();
            await Task.Delay(1200);
            Check("Apps stays open while you use the browser", PrismWidget.IsShowing);

            // The browser closes: Apps stays (it comes back), Vireo stays by the clock, the engine keeps running for Apps.
            browser.Close();
            await WaitFor(() => PrismWidget.IsShowing && !MainWindow.EveryWindow.Any(), 6000);
            Check("closing the browser leaves Apps open", PrismWidget.IsShowing && !MainWindow.EveryWindow.Any(),
                $"apps {(PrismWidget.IsShowing ? "open" : "gone")}, {MainWindow.EveryWindow.Count()} browser windows");
            Check("and Vireo stays by the clock", MainWindow.InBackground);
            Check("and the page engine keeps running for Apps", MainWindow.EngineRunning);
            await Task.Delay(600);
            await AppsShot("97-apps-browser-closed");

            // Apps closes: its memory goes back, and with no window left the page engine stops; Vireo stays by the clock.
            PrismWidget.WindowForTest?.Close();
            await WaitFor(() => !PrismWidget.IsAlive && !MainWindow.EngineRunning, 10000);
            Check("closing Apps frees its memory: the page engine stops", !PrismWidget.IsAlive && !MainWindow.EngineRunning,
                $"apps {(PrismWidget.IsAlive ? "alive" : "gone")}, engine {(MainWindow.EngineRunning ? "running" : "stopped")}");
            Check("and Vireo is still by the clock", MainWindow.InBackground);

            // Apps on its own (the taskbar button or Alt+G with only the icon by the clock): no browser comes with it.
            PrismWidget.ShowWidget();
            await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
            Check("Apps opens again with only the icon by the clock, without the browser",
                PrismWidget.IsShowing && !MainWindow.EveryWindow.Any());

            // From Apps, "Open the full browser": the browser comes back.
            await AppsEval("document.getElementById('btnPrefs').click()");
            await Task.Delay(400);
            await AppsEval("document.getElementById('btnBrowser').click()");
            await WaitFor(() => MainWindow.EveryWindow.Any(x => x.IsLoaded) && !MainWindow.InBackground, 15000);
            Check("Open the full browser (in Apps' options) brings the browser back", MainWindow.EveryWindow.Any(x => x.IsLoaded) && !MainWindow.InBackground);
            PrismWidget.WindowForTest?.Close();
            await WaitFor(() => !PrismWidget.IsAlive, 5000);
        }
        finally { MainWindow.SelfTestClosesForReal = false; }
    }

    /// <summary>
    /// Everything on the popup a person uses while the browser is open: search, opening an app (and its running dot), the
    /// right-click menu, favourites, what the grid shows, icon size and names, pinning it beside the browser, minimizing,
    /// Alt+G, mini mode, and "keep Apps ready". (Installing, pinning to the taskbar and the default browser change Windows
    /// itself, so they are not pressed here.)
    /// </summary>
    private async Task RunAppsPopupUseAsync(MainWindow browser)
    {
        const string visible = "document.querySelectorAll('#content .app:not(.gone):not(.more)').length";
        async Task<int> Count() => int.TryParse(await AppsEval(visible), out var n) ? n : -1;
        async Task Type(string text) { await AppsEval($"(() => {{ const q = document.getElementById('q'); q.value = {JsonSerializer.Serialize(text)}; q.dispatchEvent(new Event('input')); }})()"); await Task.Delay(500); }
        async Task Enter() { await AppsEval("document.getElementById('q').dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))"); }

        // Search finds an app by its name.
        var all = await Count();
        await Type("calen");
        var found = await AppsEval("[...document.querySelectorAll('#content .app:not(.gone):not(.more)')].map(e => e.dataset.id).join(',')");
        Check("searching Apps finds the app by its name", found.Contains("calendar") && await Count() < all, $"{all} -> {found}");

        // Enter opens the app it found, in its own window; its tile gets the "running" dot.
        await Enter();
        await WaitFor(() => MainWindow.AppWindowFor("calendar") is not null, 10000);
        Check("Enter opens that app in its own window", MainWindow.AppWindowFor("calendar") is not null);
        if (!PrismWidget.IsShowing) { PrismWidget.ShowWidget(); await WaitFor(() => PrismWidget.IsShowing, 3000); }
        await Type("");
        for (var i = 0; i < 20 && await AppsEval("!!document.querySelector('#content .app.running[data-id=\"calendar\"]')") != "true"; i++) await Task.Delay(250);
        Check("and its tile shows it is open (the running dot)", await AppsEval("!!document.querySelector('#content .app.running[data-id=\"calendar\"]')") == "true");

        // Right-click on it: its menu, with Close app now that it runs; Close app closes its window.
        await AppsEval("(() => { const t = document.querySelector('#content .app[data-id=\"calendar\"]'); const r = t.getBoundingClientRect(); t.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, clientX: r.left + 10, clientY: r.top + 10 })); })()");
        await Task.Delay(500);
        var menu = await AppsEval("[...document.querySelectorAll('#menu button')].map(b => b.textContent.trim()).join(' | ')");
        Check("right-click on an app shows its menu (open, new window, close, favorite)", menu.Contains("Open") && menu.Contains("new window") && menu.Contains("Close app") && menu.Contains("Favorite"), menu);
        await AppsEval("[...document.querySelectorAll('#menu button')].find(b => b.textContent.includes('Close app'))?.click()");
        await WaitFor(() => MainWindow.AppWindowFor("calendar") is null, 6000);
        Check("and Close app closes that app's window", MainWindow.AppWindowFor("calendar") is null);

        // Words that are not an app: Enter searches the web in the browser, with Vireo's chosen search engine.
        if (!PrismWidget.IsShowing) { PrismWidget.ShowWidget(); await WaitFor(() => PrismWidget.IsShowing, 3000); }
        var tabsBefore = browser.AllTabs.Count;
        await Type("tidal pools zqx");
        Check("words that are no app say Enter searches the web", (await AppsEval("document.querySelector('#content .empty')?.textContent || ''")).Contains("Enter"));
        await Enter();
        await WaitFor(() => browser.AllTabs.Any(t => t.Url.Contains("tidal")), 8000);
        Check("and Enter searches them in the browser", browser.AllTabs.Any(t => t.Url.Contains("tidal")), $"{tabsBefore} -> {browser.AllTabs.Count} tabs");
        // Tidied away, keeping the browser open (closing its last tab would close the window).
        if (browser.AllTabs.All(t => t.Url.Contains("tidal"))) await browser.OpenTabAsync(null);
        foreach (var t in browser.AllTabs.Where(t => t.Url.Contains("tidal")).ToList()) await browser.CloseTabAsync(t, remember: false);

        // Favourites and what the grid shows.
        PrismWidget.ShowWidget();
        await WaitFor(() => PrismWidget.IsShowing, 3000);
        await Task.Delay(400);
        await AppsEval("(() => { const p = document.getElementById('prefs'); if (p.hidden) document.getElementById('btnPrefs').click(); })()");
        await Task.Delay(500);
        await AppsEval("document.querySelector('#segHome button[data-v=\"favs\"]').click()");
        await Task.Delay(700);
        var favCount = await Count();
        var favIds = await AppsEval("[...document.querySelectorAll('#content .app:not(.more)')].map(e => e.dataset.id).join(',')");
        await AppsEval("document.querySelector('#segHome button[data-v=\"all\"]').click()");
        await Task.Delay(700);
        var allCount = await Count();
        Check("Show: Favorites shows fewer apps than All", favCount > 0 && favCount < allCount, $"favorites {favCount}, all {allCount}");
        Check("and the choice is kept", PrismWidget.Home == "all");

        // A favourite added from the right-click menu shows under Favorites.
        await AppsEval("document.getElementById('btnPrefs').click()");
        await Task.Delay(400);
        var pick = favIds.Split(',').Contains("earth") ? "keep" : "earth";
        await AppsEval($"(() => {{ const t = document.querySelector('#content .app[data-id=\"{pick}\"]'); const r = t.getBoundingClientRect(); t.dispatchEvent(new MouseEvent('contextmenu', {{ bubbles: true, clientX: r.left + 10, clientY: r.top + 10 }})); }})()");
        await Task.Delay(400);
        await AppsEval("[...document.querySelectorAll('#menu button')].find(b => b.textContent.trim() === 'Favorite')?.click()");
        await Task.Delay(400);
        PrismWidget.SetHome("favs");
        await Task.Delay(700);
        var nowFavs = await AppsEval("[...document.querySelectorAll('#content .app:not(.more)')].map(e => e.dataset.id).join(',')");
        Check("a favourite added from the right-click menu shows under Favorites", nowFavs.Contains(pick), $"{pick} in {nowFavs}");

        // "+" on your favourites shows every app, and there is a way back (it used to stay on every app for good).
        // Favorites chosen as a person does, in the options (the grid is drawn again).
        await AppsEval("(() => { const p = document.getElementById('prefs'); if (p.hidden) document.getElementById('btnPrefs').click(); })()");
        await Task.Delay(400);
        await AppsEval("document.querySelector('#segHome button[data-v=\"favs\"]').click()");
        await Task.Delay(300);
        await AppsEval("document.getElementById('btnPrefs').click()");
        await Task.Delay(700);
        nowFavs = await AppsEval("[...document.querySelectorAll('#content .app:not(.more)')].map(e => e.dataset.id).join(',')");
        await AppsEval("document.querySelector('#content .app.more').click()");
        await Task.Delay(600);
        var afterPlus = await Count();
        var backShown = await AppsEval("!!document.querySelector('#content .back-row')") == "true";
        await AppsEval("document.querySelector('#content .back-row')?.click()");
        await Task.Delay(600);
        var afterBack = await AppsEval("[...document.querySelectorAll('#content .app:not(.more)')].map(e => e.dataset.id).join(',')");
        Check("\"+\" shows every app, with a way back to Favorites", backShown && afterPlus > nowFavs.Split(',').Length, $"{afterPlus} apps, back row {backShown}");
        Check("and Favorites comes back", afterBack == nowFavs, $"{afterBack} vs {nowFavs}");
        await AppsEval("document.querySelector('#content .app.more').click()");
        await Task.Delay(400);
        PrismWidget.HideWidget();
        await Task.Delay(400);
        PrismWidget.ShowWidget();
        await Task.Delay(600);
        Check("hiding Apps on every app opens it on Favorites next time", await AppsEval("!document.querySelector('#content').dataset.all") == "true");

        // Put at the bottom right of its screen, Apps grows upward for its options and comes back to the same place after.
        if (PrismWidget.RectForTest is { } was && PrismWidget.WindowForTest is { } widgetWindow
            && Native.ScreenOf(new System.Windows.Interop.WindowInteropHelper(widgetWindow).Handle) is { } screen)
        {
            PrismWidget.MoveForTest(screen.Work.Right - was.Width - 24, screen.Work.Bottom - was.Height - 24);
            await Task.Delay(500);
            var put = PrismWidget.RectForTest!.Value;
            await AppsEval("(() => { const p = document.getElementById('prefs'); if (p.hidden) document.getElementById('btnPrefs').click(); })()");
            await Task.Delay(900);
            var open = PrismWidget.RectForTest!.Value;
            await AppsEval("document.getElementById('btnPrefs').click()");
            await Task.Delay(900);
            var closed = PrismWidget.RectForTest!.Value;
            Check("with its options open Apps grows upward from where it was put (its bottom stays)",
                Math.Abs(open.Y + open.Height - (put.Y + put.Height)) <= 2 && open.Height >= put.Height, $"put {put}, options {open}");
            Check("and closing them brings it back exactly where it was", Math.Abs(closed.X - put.X) <= 2 && Math.Abs(closed.Y - put.Y) <= 2 && Math.Abs(closed.Height - put.Height) <= 2,
                $"put {put}, after {closed}");
            PrismWidget.MoveForTest(was.X, was.Y);
            await Task.Delay(300);
        }
        PrismWidget.SetHome("all");
        await Task.Delay(500);

        // Icon size and names.
        await AppsEval("(() => { const p = document.getElementById('prefs'); if (p.hidden) document.getElementById('btnPrefs').click(); })()");
        await Task.Delay(400);
        await AppsEval("document.querySelector('#segSize button[data-v=\"l\"]').click()");
        await Task.Delay(300);
        Check("icon size L makes the icons large", await AppsEval("document.body.dataset.size") == "\"l\"");
        await AppsEval("document.querySelector('#segSize button[data-v=\"m\"]').click()");
        await AppsEval("document.getElementById('swNames').click()");
        await Task.Delay(300);
        Check("Show names off hides the names", await AppsEval("document.body.classList.contains('no-names')") == "true");
        await AppsEval("document.getElementById('swNames').click()");
        await Task.Delay(300);
        Check("and on shows them again", await AppsEval("document.body.classList.contains('no-names')") == "false");
        await AppsEval("document.getElementById('btnPrefs').click()");
        await Task.Delay(300);

        // Pinned (the pin in its header): it stays open while you use the browser. Unpinned again afterwards.
        PrismWidget.ShowWidget();
        await WaitFor(() => PrismWidget.IsShowing, 3000);
        var shownBefore = PrismWidget.IsShowing;
        await AppsEval("document.getElementById('btnKeepBoth').click()");
        await WaitFor(() => PrismWidget.KeepBoth, 2000);
        var shownPinned = PrismWidget.IsShowing;
        browser.Activate();
        await Task.Delay(800);
        Check("pinned, Apps stays open while you use the browser", PrismWidget.KeepBoth && PrismWidget.IsShowing,
            $"shown before {shownBefore}, after pinning {shownPinned}; pinned {PrismWidget.KeepBoth}, showing {PrismWidget.IsShowing}, hiding {PrismWidget.HidingForTest}, browser active {browser.IsActive}");
        // Minimizing the browser as Windows does (its button, the taskbar, Win+Down) leaves the pinned Apps on screen.
        {
            var apps = new System.Windows.Interop.WindowInteropHelper(PrismWidget.WindowForTest!).Handle;
            Host.Win32.PostMessage(browser.Handle, Host.Win32.WM_SYSCOMMAND, (IntPtr)0xF020 /* SC_MINIMIZE */, IntPtr.Zero);
            await WaitFor(() => browser.WindowState == WindowState.Minimized, 3000);
            await Task.Delay(600);
            var onScreen = Host.Win32.IsWindowVisible(apps) && !Host.Win32.IsIconic(apps);
            Check("minimizing the browser leaves the pinned Apps on screen", browser.WindowState == WindowState.Minimized && onScreen,
                $"browser {browser.WindowState}, Apps visible {Host.Win32.IsWindowVisible(apps)}, minimized {Host.Win32.IsIconic(apps)}");
            browser.WindowState = WindowState.Normal;
            browser.Activate();
            await WaitFor(() => browser.WindowState == WindowState.Normal, 3000);
            await Task.Delay(400);
        }
        await AppsEval("document.getElementById('btnKeepBoth').click()");
        await WaitFor(() => !PrismWidget.KeepBoth, 2000);

        // Minimize and Alt+G.
        PrismWidget.ShowWidget();
        await WaitFor(() => PrismWidget.IsShowing, 3000);
        await AppsEval("document.getElementById('btnMin').click()");
        await WaitFor(() => !PrismWidget.IsShowing, 3000);
        Check("its minimize button puts it away", !PrismWidget.IsShowing);
        PrismWidget.Toggle();
        await WaitFor(() => PrismWidget.IsShowing, 3000);
        Check("Alt+G brings it back", PrismWidget.IsShowing, $"showing {PrismWidget.IsShowing}, hiding {PrismWidget.HidingForTest}");
        await Task.Delay(500);
        PrismWidget.Toggle();
        await WaitFor(() => !PrismWidget.IsShowing, 3000);
        Check("and Alt+G again puts it away", !PrismWidget.IsShowing, $"showing {PrismWidget.IsShowing}, active {PrismWidget.WindowForTest?.IsActive}");

        // Mini mode: the browser is put away and Apps is what is left; the same button brings the browser back.
        PrismWidget.ShowWidget();
        await WaitFor(() => PrismWidget.IsShowing, 3000);
        await AppsEval("document.getElementById('btnBrowserMode').click()");
        await WaitFor(() => MainWindow.Parked && PrismWidget.IsShowing, 5000);
        // The browser is put away the way Spectra does it: minimized to the tray, or hidden.
        Check("mini mode puts the browser away and keeps Apps", MainWindow.Parked && PrismWidget.IsShowing && (!browser.IsVisible || browser.WindowState == WindowState.Minimized),
            $"parked {MainWindow.Parked}, apps {PrismWidget.IsShowing}, browser visible {browser.IsVisible}, state {browser.WindowState}");
        await AppsEval("document.getElementById('btnBrowserMode').click()");
        await WaitFor(() => !MainWindow.Parked && browser.IsVisible, 5000);
        Check("and the browser comes back from it", !MainWindow.Parked && browser.IsVisible);

        // "When you close Apps: keep it ready": closing only hides it (it opens at once); the default frees it.
        var settings = MainWindow.SettingsNow;
        settings.AppsCloseAction = "ready";
        PrismWidget.ShowWidget();
        await WaitFor(() => PrismWidget.IsShowing, 3000);
        PrismWidget.WindowForTest?.Close();
        await Task.Delay(1500);
        Check("kept ready, closing Apps only hides it", PrismWidget.IsAlive && !PrismWidget.IsShowing);
        settings.AppsCloseAction = "free";
        PrismWidget.ShowWidget();
        await WaitFor(() => PrismWidget.IsShowing, 3000);
        PrismWidget.WindowForTest?.Close();
        await WaitFor(() => !PrismWidget.IsAlive, 5000);
        Check("freeing it (the default), closing Apps lets it go", !PrismWidget.IsAlive);
        browser.Activate();
    }

    private static async Task<string> AppsEval(string js) =>
        PrismWidget.PageForTest is { } core ? await core.ExecuteScriptAsync(js) : "\"no page\"";

    /// <summary>A picture of the Apps popup's page (the page itself, as it is drawn).</summary>
    private async Task AppsShot(string name)
    {
        // Taken whole first (a capture can take a while on a busy computer), then written: never an empty file.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (PrismWidget.PageForTest is not { } core) return;
            try
            {
                using var picture = new MemoryStream();
                var capture = core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, picture);
                if (await Task.WhenAny(capture, Task.Delay(8000)) != capture) continue;
                await capture;
                if (picture.Length == 0) continue;
                await File.WriteAllBytesAsync(Path.Combine(outDir, name + ".png"), picture.ToArray());
                return;
            }
            catch (Exception e) { Console.WriteLine($"SKIP  picture {name}: {e.Message}"); }
            await Task.Delay(500);
        }
    }
}
