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
        var browser = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(x => x.IsLoaded);
        if (browser is null)
        {
            MainWindow.OpenBrowserFromBackground(null);
            await WaitFor(() => Application.Current.Windows.OfType<MainWindow>().Any(x => x.IsLoaded), 15000);
            browser = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(x => x.IsLoaded);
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
            await Task.Delay(900);
            await AppsShot("95-apps");
            var header = await AppsEval("(() => { const n = document.getElementById('pName'), m = document.getElementById('pMail'); return [n, m].filter(e => e && e.scrollWidth > e.clientWidth + 1).map(e => e.textContent).join(' | '); })()");
            Check("the header's words fit (nothing cut short)", header == "\"\"", header);

            // Its options: every row inside the panel, no word spilling out or cut short.
            await AppsEval("document.getElementById('btnPrefs').click()");
            await Task.Delay(900);
            await AppsShot("96-apps-options");
            var spill = await AppsEval("""
                (() => {
                  const p = document.getElementById('prefs'); if (!p || p.hidden) return 'no panel';
                  const box = p.getBoundingClientRect(), bad = [];
                  p.querySelectorAll('span, button, b, div').forEach(e => {
                    const r = e.getBoundingClientRect();
                    if (!r.width) return;
                    const label = (e.id || e.className || e.tagName) + ' "' + (e.textContent || '').trim().slice(0, 24) + '"';
                    if (r.right > box.right - 4 || r.left < box.left + 4) bad.push('outside: ' + label);
                    else if (e.children.length === 0 && e.clientWidth > 0 && e.scrollWidth > e.clientWidth + 1) bad.push('spills or cut: ' + label);
                  });
                  return bad.join(' | ');
                })()
                """);
            Check("the options fit inside their panel", spill == "\"\"", spill);
            await AppsEval("document.getElementById('btnPrefs').click()");
            await Task.Delay(500);

            // The click goes to the browser (its close button, say): Apps steps aside, as a flyout does.
            browser.Activate();
            await WaitFor(() => !PrismWidget.IsShowing, 3000);
            Check("a click on the browser puts Apps away for the moment", !PrismWidget.IsShowing);

            // The browser closes: Apps stays (it comes back), Vireo stays by the clock, the engine keeps running for Apps.
            browser.Close();
            await WaitFor(() => PrismWidget.IsShowing && !Application.Current.Windows.OfType<MainWindow>().Any(), 6000);
            Check("closing the browser leaves Apps open", PrismWidget.IsShowing && !Application.Current.Windows.OfType<MainWindow>().Any(),
                $"apps {(PrismWidget.IsShowing ? "open" : "gone")}, {Application.Current.Windows.OfType<MainWindow>().Count()} browser windows");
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
                PrismWidget.IsShowing && !Application.Current.Windows.OfType<MainWindow>().Any());
            PrismWidget.WindowForTest?.Close();
            await WaitFor(() => !PrismWidget.IsAlive, 5000);
        }
        finally { MainWindow.SelfTestClosesForReal = false; }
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
