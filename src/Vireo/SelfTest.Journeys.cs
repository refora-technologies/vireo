using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Vireo.Controls;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Whole tasks done the way a person does them: the real pointer and real keys, aimed at where things are drawn on the
    /// screen, across windows (the browser, Apps, app windows), and a link handed over by another program. The other steps
    /// press most buttons from inside the page; these catch what only real input shows (a click that lands on the wrong
    /// window, a shortcut another window swallows, an app that opens as a browser tab).
    /// </summary>
    private async Task RunJourneysAsync()
    {
        var browser = w;
        browser.Activate();
        var topmost = browser.Topmost;
        try
        {
            await JourneyAppsFromToolbarAsync(browser);
            await JourneyAppsByKeysAsync(browser);
            await JourneyLinkFromAnotherProgramAsync(browser);
            await JourneyTypedAddressAsync(browser);
        }
        finally
        {
            browser.Topmost = topmost;
            foreach (var app in MainWindow.AppWindows.ToList()) app.Close();
            // Closed for good, not hidden: a hidden Apps keeps its page engine running into the next steps.
            PrismWidget.CloseForGood();
            await WaitFor(() => !PrismWidget.IsAlive, 5000);
            await Task.Delay(500);
        }
    }

    // ---- Apps ----

    /// <summary>The toolbar's Apps button, then a tile, both clicked for real: the app opens in a window of its own, not a tab.</summary>
    private async Task JourneyAppsFromToolbarAsync(MainWindow browser)
    {
        await CloseAppWindowsAsync();
        PrismWidget.WindowForTest?.Hide();
        await Task.Delay(400);
        var tabs = browser.AllTabs.Count;
        var button = await ShellCentreAsync(browser, "document.getElementById('apps')");
        if (button is null) { Check("journey: the toolbar's Apps button is on screen", false); return; }
        await OnTopOfAsync(browser, () => RealClickAt(button.Value.X, button.Value.Y));
        var shown = await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
        Check("journey: a real click on the toolbar's Apps button opens Apps", shown);
        if (!shown) return;
        await Task.Delay(700);
        await ClickTileAsync("youtube");
        var opened = await WaitFor(() => MainWindow.AppWindowFor("youtube") is { IsVisible: true }, 15000);
        Check("journey: a real click on a tile in Apps opens the app in a window of its own", opened,
            $"app windows: {string.Join(", ", MainWindow.AppWindows.Select(a => a.AppId))}");
        Check("journey: and not as a tab in the browser", browser.AllTabs.Count == tabs && !browser.AllTabs.Any(t => t.Url.Contains("youtube.com")),
            $"tabs {tabs} -> {browser.AllTabs.Count}: {string.Join(" | ", browser.AllTabs.Select(t => t.Url))}");
        await Shot("j1-apps-toolbar-tile");

        // The same tile again: the open window comes forward, no second one.
        if (!PrismWidget.IsShowing) { PrismWidget.ShowWidget(); await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 10000); await Task.Delay(500); }
        await ClickTileAsync("youtube");
        await Task.Delay(1500);
        Check("journey: clicking an open app again brings its window, it does not open a second",
            MainWindow.AppWindows.Count(a => a.AppId == "youtube") == 1 && browser.AllTabs.Count == tabs,
            $"{MainWindow.AppWindows.Count(a => a.AppId == "youtube")} windows, tabs {browser.AllTabs.Count}");
    }

    /// <summary>Alt+G pressed for real, from the browser, then a tile: Apps opens over it, the app in its own window.</summary>
    private async Task JourneyAppsByKeysAsync(MainWindow browser)
    {
        await CloseAppWindowsAsync();
        PrismWidget.WindowForTest?.Hide();
        await Task.Delay(500);
        var tabs = browser.AllTabs.Count;
        await OnTopOfAsync(browser, async () =>
        {
            await RealClickAt(ScreenOf(browser, browser.ActualWidth / 2, browser.ActualHeight / 2)); // the browser is the window in use
            await Task.Delay(300);
            RealKeys(KeyEvent(0x12), KeyEvent(0x47), KeyEvent(0x47, up: true), KeyEvent(0x12, up: true)); // Alt+G
        });
        var shown = await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
        Check("journey: Alt+G pressed for real opens Apps", shown);
        if (!shown) return;
        await Task.Delay(700);
        await ClickTileAsync("gmail");
        var opened = await WaitFor(() => MainWindow.AppWindowFor("gmail") is { IsVisible: true }, 15000);
        Check("journey: from Alt+G, a tile opens its app in its own window, not a tab", opened && browser.AllTabs.Count == tabs,
            $"app {(opened ? "open" : "missing")}, tabs {tabs} -> {browser.AllTabs.Count}");
        await Shot("j2-apps-keys-tile");
    }

    /// <summary>
    /// Another program opens a link (as Windows does with the default browser: Vireo.exe started with the address): for an
    /// app that is open, its window takes the link; anything else goes to a browser tab. The second start hands the link to
    /// this Vireo and ends.
    /// </summary>
    private async Task JourneyLinkFromAnotherProgramAsync(MainWindow browser)
    {
        await CloseAppWindowsAsync();
        var site = baseUrl.Replace("127.0.0.1", "localhost"); // a site of its own, so the app's links are told apart
        var app = new WebApp("journey-app", "Journey app", site + "/pages/") { Installed = true };
        browser.Profile.Apps.Save(app);
        try
        {
            var window = await MainWindow.OpenAppAsync(app);
            await WaitFor(() => window.Active is { IsLoading: false }, 10000);
            var tabs = browser.AllTabs.Count;
            var handedOver = await StartSecondVireoAsync(site + "/pages/file.html?from=outside");
            var took = await WaitFor(() => window.Active?.Url.Contains("from=outside") == true, 10000);
            Check("journey: a link from another program for an open app goes to the app's window", handedOver && took && browser.AllTabs.Count == tabs,
                $"second start {(handedOver ? "ended" : "did not end")}, app at {window.Active?.Url}, tabs {tabs} -> {browser.AllTabs.Count}");

            var other = await StartSecondVireoAsync(baseUrl + "/one.html?from=outside");
            var tabbed = await WaitFor(() => browser.AllTabs.Any(t => t.Url.Contains("one.html?from=outside")), 10000);
            Check("journey: a link from another program for no app opens a browser tab", other && tabbed,
                string.Join(" | ", browser.AllTabs.Select(t => t.Url)));
            if (browser.AllTabs.FirstOrDefault(t => t.Url.Contains("from=outside")) is { } t) await browser.CloseTabAsync(t, remember: false);
        }
        finally
        {
            await CloseAppWindowsAsync();
            try { browser.Profile.Apps.Uninstall(app); } catch { }
        }
    }

    // ---- Tabs ----

    /// <summary>Ctrl+T, an address typed key by key, Enter; then Ctrl+W and Ctrl+Shift+T, all as real keys.</summary>
    private async Task JourneyTypedAddressAsync(MainWindow browser)
    {
        var before = browser.AllTabs.Count;
        var address = baseUrl + "/pages/news.html?typed";
        await OnTopOfAsync(browser, async () =>
        {
            await RealClickAt(ScreenOf(browser, browser.ActualWidth / 2, browser.ActualHeight / 2));
            await Task.Delay(300);
            RealKeys(KeyEvent(0x11), KeyEvent(0x54), KeyEvent(0x54, up: true), KeyEvent(0x11, up: true)); // Ctrl+T
            await Task.Delay(900);
            RealType(address);
            await Task.Delay(200);
            RealKeys(KeyEvent(0x0D), KeyEvent(0x0D, up: true)); // Enter
        });
        var loaded = await WaitFor(() => browser.Active is { IsLoading: false } a && a.Url.Contains("news.html?typed") && a.Title.StartsWith("Busy news page"), 10000);
        Check("journey: Ctrl+T, typing an address and Enter opens it in a new tab", loaded && browser.AllTabs.Count == before + 1,
            $"{browser.Active?.Url} '{browser.Active?.Title}', tabs {before} -> {browser.AllTabs.Count}");
        await Shot("j4-typed-address");

        await OnTopOfAsync(browser, async () => { RealKeys(KeyEvent(0x11), KeyEvent(0x57), KeyEvent(0x57, up: true), KeyEvent(0x11, up: true)); await Task.Delay(100); }); // Ctrl+W
        var closed = await WaitFor(() => browser.AllTabs.Count == before && !browser.AllTabs.Any(t => t.Url.Contains("?typed")), 5000);
        Check("journey: Ctrl+W closes it", closed, $"tabs {browser.AllTabs.Count}");

        await OnTopOfAsync(browser, async () => { RealKeys(KeyEvent(0x11), KeyEvent(0x10), KeyEvent(0x54), KeyEvent(0x54, up: true), KeyEvent(0x10, up: true), KeyEvent(0x11, up: true)); await Task.Delay(100); }); // Ctrl+Shift+T
        var back = await WaitFor(() => browser.AllTabs.Any(t => t.Url.Contains("?typed")), 8000);
        Check("journey: Ctrl+Shift+T brings it back", back, string.Join(" | ", browser.AllTabs.Select(t => t.Url)));
        if (browser.AllTabs.FirstOrDefault(t => t.Url.Contains("?typed")) is { } again) await browser.CloseTabAsync(again, remember: false);
    }

    // ---- Helpers ----

    private static async Task CloseAppWindowsAsync()
    {
        foreach (var app in MainWindow.AppWindows.ToList()) app.Close();
        await WaitFor(() => MainWindow.AppWindows.Count == 0, 5000);
    }

    /// <summary>A tile in Apps clicked with the real pointer, where it is drawn (Apps kept above other windows for the click).</summary>
    private async Task ClickTileAsync(string id)
    {
        if (PrismWidget.WindowForTest is not { } apps) { Check($"journey: Apps' window for the {id} tile", false); return; }
        var raw = await AppsEval($"(() => {{ const t = document.querySelector('.app[data-id=\"{id}\"]'); if (!t) return null; t.scrollIntoView({{ block: 'center' }}); const r = t.getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; }})()");
        var at = raw is { Length: > 2 } && raw != "null" ? JsonSerializer.Deserialize<double[]>(raw) : null;
        if (at is not { Length: 2 }) { Check($"journey: the {id} tile is in Apps", false, raw); return; }
        var p = apps.PointToScreen(new Point(at[0], at[1]));
        var was = apps.Topmost;
        apps.Topmost = true;
        try { await RealClickAt(p.X, p.Y); }
        finally { apps.Topmost = was; }
    }

    /// <summary>The middle of a shell element, on the screen (null when it is not drawn).</summary>
    private static async Task<Point?> ShellCentreAsync(MainWindow window, string element)
    {
        var r = await window.ShellQueryAsync<double[]>($"(() => {{ const e = {element}; if (!e) return null; const r = e.getBoundingClientRect(); return r.width ? [r.left + r.width / 2, r.top + r.height / 2] : null; }})()");
        return r is { Length: 2 } ? window.PointToScreen(new Point(r[0], r[1])) : null;
    }

    private static Point ScreenOf(MainWindow window, double x, double y) => window.PointToScreen(new Point(x, y));

    private static Task RealClickAt(Point p) => RealClickAt(p.X, p.Y);

    /// <summary>Runs real input with the window above any other program's window (a chat app that keeps coming forward).</summary>
    private static async Task OnTopOfAsync(MainWindow window, Func<Task> act)
    {
        var was = window.Topmost;
        window.Topmost = true;
        window.Activate();
        await Task.Delay(150);
        try { await act(); }
        finally { window.Topmost = was; }
    }

    /// <summary>Starts Vireo again with an address, as another program does; true when that second start handed it over and ended.</summary>
    private static async Task<bool> StartSecondVireoAsync(string link)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!, $"\"{link}\"") { UseShellExecute = false };
        using var second = Process.Start(info);
        if (second is null) return false;
        var ended = await Task.Run(() => second.WaitForExit(20000));
        if (!ended) try { second.Kill(); } catch { }
        return ended;
    }

    private static KeyInput KeyEvent(ushort vk, bool up = false) => new() { Type = 1, Vk = vk, Flags = up ? 0x0002u : 0 };

    private static void RealKeys(params KeyInput[] keys) => SendInput((uint)keys.Length, keys, Marshal.SizeOf<KeyInput>());

    /// <summary>Text typed as real key presses (each character as itself, whatever the keyboard layout).</summary>
    private static void RealType(string text)
    {
        foreach (var c in text)
        {
            RealKeys(new KeyInput { Type = 1, Scan = c, Flags = 0x0004 }, new KeyInput { Type = 1, Scan = c, Flags = 0x0004 | 0x0002 });
            Thread.Sleep(8);
        }
    }
}
