using System.Text.Json;

namespace Vireo;

internal sealed partial class SelfTest
{
    // A page with every kind of thing a wheel can meet: the page itself, a box inside it, a box that snaps to places (a
    // carousel, a feed of short videos), a box that keeps the wheel to itself, a site that handles the wheel itself (a map)
    // and a box that scrolls sideways.
    private const string ScrollPage = """
        <!doctype html><title>Scroll</title>
        <style>
          body { margin: 0; } .tall { height: 6000px; }
          .box { position: fixed; width: 260px; height: 200px; overflow: auto; } .box .in { height: 2000px; }
          #inner { left: 20px; top: 20px; } #map { left: 580px; top: 20px; overflow: hidden; }
          #snap { left: 300px; top: 20px; scroll-snap-type: y mandatory; } #snap section { height: 200px; scroll-snap-align: start; }
          #keep { left: 20px; top: 260px; overscroll-behavior: contain; }
          #wide { left: 300px; top: 260px; width: 400px; height: 120px; overflow-x: auto; overflow-y: hidden; } #wide .in { width: 4000px; height: 100px; }
        </style>
        <div class="tall"></div>
        <div class="box" id="inner"><div class="in"></div></div>
        <div class="box" id="snap"><section></section><section></section><section></section><section></section><section></section></div>
        <div class="box" id="map"></div>
        <div class="box" id="keep"><div class="in"></div></div>
        <div class="box" id="wide"><div class="in"></div></div>
        <script>document.getElementById('map').addEventListener('wheel', e => { e.preventDefault(); window.mapGot = (window.mapGot || 0) + 1; }, { passive: false });</script>
        """;

    /// <summary>
    /// Smooth scrolling (Settings, Look) with real mouse-wheel turns, in each of its styles: Soft and Quick glide in many small
    /// steps (Quick sooner), Off moves at once, and all three leave alone what the browser itself would leave alone.
    /// </summary>
    private async Task RunSmoothScrollStepsAsync()
    {
        using var site = new PageSite();
        site.Html("/scroll.html", ScrollPage);
        var tab = await w.OpenTabAsync(site.Base + "/scroll.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Scroll");
        await Task.Delay(800);
        var core = tab.View!.CoreWebView2;
        var before = w.Settings.SmoothScroll;
        var who = JsonSerializer.Deserialize<string>(await w.EvalAsync(tab, "window.__vireoSmooth ? window.__vireoSmooth.who + ' (' + window.__vireoSmooth.why + ')' : 'none'"));
        Check("the page is shown, to the engine too", tab.View.IsVisible && MainWindow.EngineSeesShownForTest(tab) == true, $"WPF {tab.View.IsVisible}, engine {MainWindow.EngineSeesShownForTest(tab)}, scroll by {who}");

        // One turn of the wheel (or a few) over a box, then where it went, frame by frame.
        async Task<(double End, int Steps, int SettledMs, double Page, int MapGot)> Turn(string box, int x, int y, int notches = 1, string setup = "", bool sideways = false)
        {
            await w.EvalAsync(tab, "document.scrollingElement.scrollTop = 0; for (const id of ['inner','snap','keep','wide']) { const b = document.getElementById(id); b.scrollTop = 0; b.scrollLeft = 0; } window.mapGot = 0; " + setup);
            await Task.Delay(300);
            var el = box == "page" ? "document.scrollingElement" : $"document.getElementById('{box}')";
            var prop = sideways ? "scrollLeft" : "scrollTop";
            await w.EvalAsync(tab, $"(() => {{ const el = {el}, t0 = performance.now(); window.__s = []; const f = () => {{ __s.push([performance.now() - t0, el.{prop}]); if (performance.now() - t0 < 1400) requestAnimationFrame(f); }}; requestAnimationFrame(f); }})()");
            for (var i = 0; i < notches; i++)
            {
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseWheel", x, y, deltaX = sideways ? 100 : 0, deltaY = sideways ? 0 : 100 }));
                await Task.Delay(40);
            }
            await Task.Delay(1600);
            var json = JsonSerializer.Deserialize<string>(await w.EvalAsync(tab, "JSON.stringify({ s: __s, page: document.scrollingElement.scrollTop, map: window.mapGot || 0 })"))!;
            using var doc = JsonDocument.Parse(json);
            var s = doc.RootElement.GetProperty("s").EnumerateArray().Select(r => (Ms: r[0].GetDouble(), V: Math.Round(r[1].GetDouble(), 1))).ToList();
            if (s.Count == 0) return (0, 0, 0, doc.RootElement.GetProperty("page").GetDouble(), doc.RootElement.GetProperty("map").GetInt32());
            var end = s[^1].V;
            return (end, s.Select(r => r.V).Distinct().Count() - 1, (int)s.First(r => Math.Abs(r.V - end) < 1).Ms,
                doc.RootElement.GetProperty("page").GetDouble(), doc.RootElement.GetProperty("map").GetInt32());
        }

        // The wheel turned steadily (12 notches, 60 ms apart): how much the page's speed rises and falls between notches
        // while it turns (a share of its average speed), measured frame by frame.
        async Task<double> SteadyTurn()
        {
            await w.EvalAsync(tab, "document.scrollingElement.scrollTop = 0");
            await Task.Delay(300);
            await w.EvalAsync(tab, "(() => { const el = document.scrollingElement, t0 = performance.now(); window.__s = []; const f = () => { __s.push([performance.now() - t0, el.scrollTop]); if (performance.now() - t0 < 2000) requestAnimationFrame(f); }; requestAnimationFrame(f); })()");
            var start = Environment.TickCount64;
            for (var i = 0; i < 12; i++)
            {
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseWheel", x = 900, y = 600, deltaX = 0, deltaY = 100 }));
                var due = start + (i + 1) * 60 - Environment.TickCount64;
                if (due > 0) await Task.Delay((int)due);
            }
            await Task.Delay(2100);
            var json = JsonSerializer.Deserialize<string>(await w.EvalAsync(tab, "JSON.stringify(__s)"))!;
            using var doc = JsonDocument.Parse(json);
            var s = doc.RootElement.EnumerateArray().Select(r => (T: r[0].GetDouble(), P: r[1].GetDouble())).ToList();
            var first = s.FindIndex(r => r.P > 0);
            if (first < 0) return 1;
            var t0 = s[first].T;
            // Speeds over three frames at a time (one frame alone mostly shows when the screen drew), in the middle of the turn.
            var speeds = new List<double>();
            for (var i = first + 3; i < s.Count; i++)
                if (s[i].T - t0 is > 250 and < 620) speeds.Add((s[i].P - s[i - 3].P) / (s[i].T - s[i - 3].T));
            return speeds.Count < 5 ? 1 : (speeds.Max() - speeds.Min()) / speeds.Average();
        }

        var settle = new Dictionary<string, int>();
        foreach (var (style, name) in new[] { ("zen", "Soft"), ("quick", "Quick"), ("off", "Off") })
        {
            w.Settings.SmoothScroll = style;
            MainWindow.ApplySmoothScrollEverywhere(); // as Settings does: the open page switches at once
            await Task.Delay(400);

            var page = await Turn("page", 900, 600);
            settle[style] = page.SettledMs;
            Check($"{name}: one notch moves the page", page.End == 100, $"{page.End}");
            Check(style == "off" ? $"{name}: at once" : $"{name}: in a glide", style == "off" ? page.Steps <= 2 : page.Steps >= 15, $"{page.Steps} steps, settled after {page.SettledMs} ms");
            if (style != "off")
            {
                var ripple = await SteadyTurn();
                Check($"{name}: a wheel turned steadily glides evenly", ripple < 0.45, $"its speed rises and falls by {ripple:P0} between notches");
            }
            var inner = await Turn("inner", 140, 120);
            Check($"{name}: a box inside the page moves, the page does not", inner.End == 100 && inner.Page == 0, $"box {inner.End}, page {inner.Page}");
            var snap = await Turn("snap", 420, 120, notches: 3);
            Check($"{name}: a box that snaps reaches its next place", snap.End >= 190, $"{snap.End}");
            var keep = await Turn("keep", 140, 360, setup: "document.getElementById('keep').scrollTop = 99999");
            Check($"{name}: a box that keeps the wheel does not pass it to the page at its end", keep.Page == 0, $"page {keep.Page}");
            var map = await Turn("map", 700, 120);
            Check($"{name}: a site that handles the wheel itself gets it, and nothing moves", map.MapGot >= 1 && map.Page == 0, $"site got {map.MapGot}, page {map.Page}");
            var wide = await Turn("wide", 500, 320, sideways: true);
            Check($"{name}: a sideways wheel moves a sideways box", wide.End == 100, $"{wide.End}");
        }
        Check("Soft glides longer than Quick", settle["zen"] > settle["quick"] + 100, $"Soft {settle["zen"]} ms, Quick {settle["quick"]} ms");

        w.Settings.SmoothScroll = before;
        MainWindow.ApplySmoothScrollEverywhere();
        await w.CloseTabAsync(tab, remember: false);
        await RunScrollbarChecksAsync();
    }

    /// <summary>One turn of the wheel over a point of a page: how many steps the box (or the page) took to get where it went.</summary>
    private static async Task<(double End, int Steps)> WheelSteps(Microsoft.Web.WebView2.Core.CoreWebView2 core, string el, int x, int y)
    {
        await core.ExecuteScriptAsync($"(() => {{ const el = {el}; el.scrollTop = 0; const t0 = performance.now(); window.__s = []; const f = () => {{ __s.push(el.scrollTop); if (performance.now() - t0 < 1400) requestAnimationFrame(f); }}; requestAnimationFrame(f); }})()");
        await Task.Delay(100);
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseWheel", x, y, deltaX = 0, deltaY = 100 }));
        await Task.Delay(1500);
        var json = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("JSON.stringify(window.__s || [])"))!;
        var s = JsonSerializer.Deserialize<double[]>(json) ?? [];
        return (s.Length == 0 ? 0 : s[^1], s.Select(v => Math.Round(v, 1)).Distinct().Count() - 1);
    }

    /// <summary>Smooth scrolling in app windows (an installed site, a Google app from Apps) and in the Apps popup itself.</summary>
    private async Task RunAppSmoothStepsAsync()
    {
        using var site = new PageSite();
        site.Html("/scroll.html", ScrollPage);
        site.Html("/bodyscroll.html", "<!doctype html><title>Body scroll</title><style>html, body { height: 100%; margin: 0; overflow-x: hidden; } .tall { height: 6000px; }</style><div class=tall></div>");
        site.Html("/bodyplain.html", "<!doctype html><title>Body plain</title><style>html, body { height: 100%; margin: 0; } body { overflow-x: hidden; } .tall { height: 6000px; }</style><div class=tall></div>");
        var before = w.Settings.SmoothScroll;
        w.Settings.SmoothScroll = "zen";
        MainWindow.ApplySmoothScrollEverywhere();

        var win = await MainWindow.OpenAppAsync(new Vireo.Services.WebApp("smoothapp", "Smooth App", site.Base + "/scroll.html"));
        await win.Ready;
        var tab = win.Active!;
        await WaitFor(() => !tab.IsLoading && tab.Title == "Scroll");
        await Task.Delay(800);
        var core = tab.View!.CoreWebView2;
        var has = await core.ExecuteScriptAsync("!!window.__vireoSmooth");
        Check("an app window's first page has smooth scrolling", has == "true", has);
        var page = await WheelSteps(core, "document.scrollingElement", 900, 600);
        Check("an app window's page glides with the wheel", page.End == 100 && page.Steps >= 15, $"{page.End}, {page.Steps} steps");
        var box = await WheelSteps(core, "document.getElementById('inner')", 140, 120);
        Check("and a box inside it", box.End == 100 && box.Steps >= 15, $"{box.End}, {box.Steps} steps");
        win.NavigateActive(site.Base + "/scroll.html?again");
        await WaitFor(() => !tab.IsLoading && tab.Url.EndsWith("again"));
        await Task.Delay(500);
        page = await WheelSteps(core, "document.scrollingElement", 900, 600);
        Check("and its next page", page.Steps >= 15, $"{page.End}, {page.Steps} steps");
        // A turn the browser has already scrolled for (not cancelable) is left to it: gliding as well would move the page twice.
        // (Made-up turns, in lines: the browser does not scroll for them, so only a glide moves the page.)
        async Task<double> MadeUpTurn(bool cancelable)
        {
            await core.ExecuteScriptAsync("document.scrollingElement.scrollTop = 0");
            await Task.Delay(200);
            await core.ExecuteScriptAsync($"document.body.dispatchEvent(new WheelEvent('wheel', {{ deltaY: 2.5, deltaMode: 1, cancelable: {(cancelable ? "true" : "false")}, bubbles: true }}))");
            await Task.Delay(1200);
            return double.Parse(await core.ExecuteScriptAsync("document.scrollingElement.scrollTop"), System.Globalization.CultureInfo.InvariantCulture);
        }
        var taken = await MadeUpTurn(true);
        var leftAlone = await MadeUpTurn(false);
        Check("a turn the browser scrolls for itself is not glided on top", taken == 100 && leftAlone == 0, $"cancelable {taken}, not cancelable {leftAlone}");
        // A site whose body is the box that scrolls (html and body both 100% high with overflow-x hidden, as many sites have
        // it): the page itself never moves there, the body does, and it glides too.
        win.NavigateActive(site.Base + "/bodyscroll.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Body scroll");
        await Task.Delay(500);
        var body = await WheelSteps(core, "document.body", 600, 400);
        Check("a site whose body scrolls glides too", body.End == 100 && body.Steps >= 15, $"{body.End}, {body.Steps} steps");
        // And where the body is not the box that scrolls (its overflow goes to the page), the page glides as before.
        win.NavigateActive(site.Base + "/bodyplain.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Body plain");
        await Task.Delay(500);
        page = await WheelSteps(core, "document.scrollingElement", 600, 400);
        Check("a site with overflow on its body alone still glides", page.End == 100 && page.Steps >= 15, $"{page.End}, {page.Steps} steps");
        win.NavigateActive(site.Base + "/scroll.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Scroll");
        await Task.Delay(500);
        w.Settings.SmoothScroll = "off";
        MainWindow.ApplySmoothScrollEverywhere();
        await Task.Delay(400);
        page = await WheelSteps(core, "document.scrollingElement", 900, 600);
        Check("Off in Settings reaches app windows at once", page.Steps <= 2, $"{page.End}, {page.Steps} steps");
        w.Settings.SmoothScroll = "zen";
        MainWindow.ApplySmoothScrollEverywhere();
        win.Close();
        await Task.Delay(500);

        // The Apps popup: its list of apps glides too.
        Controls.PrismWidget.ShowWidget();
        await WaitFor(() => Controls.PrismWidget.IsShowing && Controls.PrismWidget.PageReadyForTest, 20000);
        await Task.Delay(900);
        if (Controls.PrismWidget.PageForTest is { } apps)
        {
            // Enough rows to scroll, whatever this computer's list holds.
            await apps.ExecuteScriptAsync("(() => { const c = document.getElementById('content'); const pad = document.createElement('div'); pad.id = '__pad'; pad.style.height = '2000px'; c.appendChild(pad); })()");
            var r = await apps.ExecuteScriptAsync("JSON.stringify((r => [Math.round(r.left + r.width / 2), Math.round(r.top + r.height / 2)])(document.getElementById('wrap').getBoundingClientRect()))");
            var at = JsonSerializer.Deserialize<int[]>(JsonSerializer.Deserialize<string>(r)!)!;
            var list = await WheelSteps(apps, "document.getElementById('wrap')", at[0], at[1]);
            Check("the Apps popup's list glides with the wheel", list.End > 0 && list.Steps >= 15, $"{list.End}, {list.Steps} steps");
            await apps.ExecuteScriptAsync("document.getElementById('__pad')?.remove(); document.getElementById('wrap').scrollTop = 0");
        }
        else Check("the Apps popup opens", false);
        Controls.PrismWidget.HideWidget();
        w.Settings.SmoothScroll = before;
        MainWindow.ApplySmoothScrollEverywhere();
        w.Activate();
    }

    /// <summary>
    /// A real site in an app window (only on request: VIREO_STEPS=scrollprobe with VIREO_PROBE_URL; needs the internet): which
    /// box the wheel moves there, and whether it glides. For a site where someone found the wheel not gliding.
    /// </summary>
    private async Task RunScrollProbeAsync()
    {
        var url = Environment.GetEnvironmentVariable("VIREO_PROBE_URL") ?? "";
        if (url.Length == 0) { Check("a site to look at (VIREO_PROBE_URL)", false); return; }
        w.Settings.SmoothScroll = "zen";
        MainWindow.ApplySmoothScrollEverywhere();
        var win = await MainWindow.OpenAppAsync(new Vireo.Services.WebApp("probe", "Probe", url));
        await win.Ready;
        var tab = win.Active!;
        await WaitFor(() => !tab.IsLoading, 30000);
        await Task.Delay(4000);
        var core = tab.View!.CoreWebView2;
        var about = await core.ExecuteScriptAsync("""
            JSON.stringify((() => {
              const h = document.documentElement, b = document.body, cs = e => getComputedStyle(e);
              return { smooth: !!window.__vireoSmooth, mode: document.compatMode, se: document.scrollingElement && document.scrollingElement.tagName,
                html: [cs(h).overflowX, cs(h).overflowY, h.scrollHeight, h.clientHeight], body: [cs(b).overflowX, cs(b).overflowY, b.scrollHeight, b.clientHeight] };
            })())
            """);
        Check("what the site's page is made of", true, JsonSerializer.Deserialize<string>(about) ?? about);
        // Whichever box moves with one notch of the wheel in the middle of the window, frame by frame.
        await core.ExecuteScriptAsync("""
            (() => { window.__moved = new Map(); const t0 = performance.now();
              const f = () => { for (const el of [document.scrollingElement, document.body, ...document.querySelectorAll('*')]) { if (el && el.scrollTop > 0) { const k = el === document.scrollingElement ? 'page' : el.tagName + (el.id ? '#' + el.id : '') + (el.className && typeof el.className === 'string' ? '.' + el.className.split(' ')[0] : ''); const s = __moved.get(k) || new Set(); s.add(Math.round(el.scrollTop)); __moved.set(k, s); } }
                if (performance.now() - t0 < 1500) requestAnimationFrame(f); };
              requestAnimationFrame(f); })()
            """);
        await Task.Delay(100);
        var size = win.PagesSize;
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseWheel", x = (int)(size.Width / 2), y = (int)(size.Height / 2), deltaX = 0, deltaY = 100 }));
        await Task.Delay(1700);
        var moved = await core.ExecuteScriptAsync("JSON.stringify([...__moved].map(([k, s]) => k + ': ' + s.size + ' steps to ' + Math.max(...s)))");
        var text = JsonSerializer.Deserialize<string>(moved) ?? moved;
        Check("the wheel glides on the site", text.Contains("steps") && !text.Contains(": 1 steps"), text);
        win.Close();
    }

    /// <summary>
    /// How the wheel feels, with real wheel notches (posted to the page's own window, as a mouse sends them; the mouse itself
    /// is not touched): a steady turn of 8 notches on a quiet page and on a busy one (its scripts hold the page for 30 ms of
    /// every 50, as heavy sites with ads do), in each style. Frame by frame: how far it went, how long it took, and the
    /// hitches (a frame that should have moved and did not, or came late). VIREO_STEPS=wheelfeel.
    /// </summary>
    private async Task RunWheelFeelAsync()
    {
        using var site = new PageSite();
        site.Html("/feel.html", """
            <!doctype html><title>Feel</title><body style="margin:0;background:#000">
            <canvas id="c" width="64" height="30000" style="display:block;margin:0 auto;width:64px;height:30000px;image-rendering:pixelated"></canvas>
            <script>
              // Every row its own colour (red: the row / 256, green: the row % 256), so the screen tells where the page is.
              const g = document.getElementById('c').getContext('2d');
              for (let y = 0; y < 30000; y++) { g.fillStyle = `rgb(${y >> 8},${y & 255},0)`; g.fillRect(0, y, 64, 1); }
              window.__busy = 0;
              setInterval(() => { const t = performance.now(); while (performance.now() - t < window.__busy) {} }, 50);
            </script>
            """);
        var tab = await w.OpenTabAsync(site.Base + "/feel.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Feel");
        await Task.Delay(800);
        var before = w.Settings.SmoothScroll;
        var view = tab.View!;
        var centre = view.PointToScreen(new System.Windows.Point(view.ActualWidth / 2, view.ActualHeight / 2));
        var (cx, cy) = ((int)centre.X, (int)centre.Y);
        // The wheel goes to the window, which hands it to the page under the pointer (the page has no window of its own).
        var page = w.Handle;

        // One turn: the notches given (negative: down, as a wheel turned towards you), 70 ms apart, from the top of the page;
        // who was to scroll it (the glide or the browser) and how it went, frame by frame.
        async Task<(string Who, List<(double T, double P)> S, string Feel)> TurnOf(int busy, params int[] notches)
        {
            await w.EvalAsync(tab, "window.__busy = 0; document.scrollingElement.scrollTop = 0");
            await Task.Delay(300);
            var who = JsonSerializer.Deserialize<string>(await w.EvalAsync(tab, "window.__vireoSmooth ? window.__vireoSmooth.who + ' (' + window.__vireoSmooth.why + ')' : 'none'")) ?? "";
            await w.EvalAsync(tab, $"(() => {{ const el = document.scrollingElement, t0 = performance.now(); window.__s = []; const f = () => {{ __s.push([performance.now() - t0, el.scrollTop]); if (performance.now() - t0 < 2600) requestAnimationFrame(f); }}; requestAnimationFrame(f); window.__busy = {busy}; }})()");
            var screen = Task.Run(() => Native.WatchScreenPointForTest(cx, cy, 2200));
            var start = Environment.TickCount64;
            for (var i = 0; i < notches.Length; i++)
            {
                Native.PostWheelForTest(page, notches[i], cx, cy);
                var due = start + (i + 1) * 70 - Environment.TickCount64;
                if (due > 0) await Task.Delay((int)due);
            }
            await Task.Delay(2400);
            await w.EvalAsync(tab, "window.__busy = 0");
            var json = JsonSerializer.Deserialize<string>(await w.EvalAsync(tab, "JSON.stringify(__s)"))!;
            using var doc = JsonDocument.Parse(json);
            var s = doc.RootElement.EnumerateArray().Select(r => (T: r[0].GetDouble(), P: r[1].GetDouble())).ToList();
            var seen = (await screen).Select(v => (T: v.Ms, P: (double)((v.Colour & 0xFF) * 256 + ((v.Colour >> 8) & 0xFF)))).ToList();
            return (who, s, FeelOf(s) + " || on screen: " + SeenOf(seen));
        }
        async Task<string> Who() => JsonSerializer.Deserialize<string>(await w.EvalAsync(tab, "window.__vireoSmooth ? window.__vireoSmooth.who : ''")) ?? "";
        static double Moved(List<(double T, double P)> s) => s.Count == 0 ? 0 : s[^1].P;
        static double Took(List<(double T, double P)> s)
        {
            if (s.Count == 0 || s[^1].P <= 0) return 0;
            var end = s[^1].P;
            return s.First(r => Math.Abs(r.P - end) < 0.5).T - s.First(r => r.P > 0).T;
        }
        var down = Enumerable.Repeat(-120, 8).ToArray();
        var lines = Math.Max(1, System.Windows.SystemParameters.WheelScrollLines);
        var notchPx = lines * 100.0 / 3;
        var turnPx = down.Length * notchPx * 0.95; // eight notches, all of them
        {
            // What one notch of a real wheel is to the page (as a mouse sends it): its deltaY, and the page's height beside it.
            w.Settings.SmoothScroll = "off";
            MainWindow.ApplySmoothScrollEverywhere();
            await Task.Delay(300);
            await w.EvalAsync(tab, "window.__d = []; addEventListener('wheel', e => __d.push([e.deltaY, e.deltaMode, e.wheelDeltaY]), { passive: true }); document.scrollingElement.scrollTop = 0");
            Native.PostWheelForTest(page, -120, cx, cy);
            await Task.Delay(600);
            var one = JsonSerializer.Deserialize<string>(await w.EvalAsync(tab, "JSON.stringify({ d: __d, top: document.scrollingElement.scrollTop })")) ?? "";
            using var got = JsonDocument.Parse(one);
            var events = got.RootElement.GetProperty("d").GetArrayLength();
            var dy = events > 0 ? got.RootElement.GetProperty("d")[0][0].GetDouble() : 0;
            Check("one notch of a real wheel is one wheel event to the page, of the system's lines (100/3 px a line, as in other browsers)",
                events == 1 && Math.Abs(dy - notchPx) < 1, $"{one}; {lines} lines");
        }

        var full = Only?.Contains("wheelfeel") == true;
        foreach (var style in full ? new[] { "zen", "quick", "off" } : ["zen"])
        {
            w.Settings.SmoothScroll = style;
            MainWindow.ApplySmoothScrollEverywhere();
            await Task.Delay(300);
            // A page just loaded is busy for a moment (its long tasks): the browser scrolls it until it is calm.
            for (var i = 0; i < 40 && style != "off" && await Who() != "glide"; i++) await Task.Delay(200);
            var turns = new List<(int Busy, string Who, List<(double T, double P)> S)>();
            var calmAfter = 0;
            foreach (var busy in new[] { 0, 30, 30, 0 })
            {
                if (turns.Count == 3) // calm again: the glide comes back by itself within a few seconds
                    for (; calmAfter < 8000 && style != "off" && await Who() != "glide"; calmAfter += 200) await Task.Delay(200);
                var (who, s, feel) = await TurnOf(busy, down);
                turns.Add((busy, who, s));
                Console.WriteLine($"FEEL  {style,-5} busy {busy,2} ms, {who}: {feel}");
            }
            if (style != "zen") continue;
            Check("a real wheel turned on a calm page glides (Soft)", turns[0].Who.StartsWith("glide") && Moved(turns[0].S) >= turnPx && Took(turns[0].S) > 900, $"{Moved(turns[0].S):0} px in {Took(turns[0].S):0} ms");
            Check("a page too busy to glide evenly is scrolled by the browser from its next turn", turns[2].Who.StartsWith("browser") && Moved(turns[2].S) >= turnPx, turns[2].Who);
            Check("and once it is calm again, it glides again within a few seconds", turns[3].Who.StartsWith("glide") && Took(turns[3].S) > 900 && calmAfter <= 6000, $"{turns[3].Who} {calmAfter} ms later, {Took(turns[3].S):0} ms");
        }
        w.Settings.SmoothScroll = before;
        MainWindow.ApplySmoothScrollEverywhere();
        await w.CloseTabAsync(tab, remember: false);
    }

    /// <summary>
    /// What the screen showed at one point, read as fast as it can be: how many times it changed while the page moved, the
    /// longest it stood still in between (a hitch a person sees), and the biggest jump.
    /// </summary>
    internal static string SeenOf(List<(double T, double P)> seen)
    {
        if (seen.Count < 2) return "nothing read";
        var changes = new List<(double T, double P)>();
        for (var i = 1; i < seen.Count; i++) if (seen[i].P != seen[i - 1].P) changes.Add(seen[i]);
        var rate = seen.Count / (seen[^1].T / 1000);
        if (changes.Count < 2) return $"{changes.Count} changes ({rate:0} reads a second)";
        var stills = changes.Zip(changes.Skip(1), (a, b) => b.T - a.T).ToList();
        var jumps = changes.Zip(changes.Skip(1), (a, b) => Math.Abs(b.P - a.P)).ToList();
        return $"{changes.Count} changes over {changes[^1].T - changes[0].T:0} ms, longest still {stills.Max():0} ms, {HitchesSeen(seen)} hitches, biggest jump {jumps.Max():0} px ({rate:0} reads a second)";
    }

    /// <summary>
    /// The hitches a person sees: while the page moves fast, it stands still on screen for over 25 ms (seen in readings that
    /// came steadily, under 16 ms apart, so a slow reading is not taken for a still page) and then jumps on by over 40 px. The
    /// last, slow pixels of a glide settling are not hitches.
    /// </summary>
    internal static int HitchesSeen(List<(double T, double P)> seen)
    {
        var n = 0;
        var i = 1;
        while (i < seen.Count)
        {
            if (seen[i].P != seen[i - 1].P) { i++; continue; }
            // A still stretch from i - 1: as long as the readings stay the same and come steadily.
            var from = i - 1;
            var steady = true;
            while (i < seen.Count && seen[i].P == seen[from].P) { if (seen[i].T - seen[i - 1].T > 16) steady = false; i++; }
            if (i >= seen.Count) break;
            if (seen[i].T - seen[i - 1].T > 16) steady = false;
            var still = seen[i].T - seen[from].T;
            if (steady && still > 25 && Math.Abs(seen[i].P - seen[from].P) > 40) n++;
        }
        return n;
    }

    /// <summary>A scroll recorded frame by frame, in a line: where it ended, how long it moved, its frames and its hitches.</summary>
    internal static string FeelOf(List<(double T, double P)> s)
    {
        var first = s.FindIndex(r => r.P > 0);
        if (first < 0) return "did not move";
        var end = s[^1].P;
        var last = s.FindIndex(r => Math.Abs(r.P - end) < 0.5);
        var moving = s.Skip(Math.Max(0, first - 1)).Take(last - first + 2).ToList();
        var gaps = moving.Zip(moving.Skip(1), (a, b) => b.T - a.T).ToList();
        var steps = moving.Zip(moving.Skip(1), (a, b) => b.P - a.P).ToList();
        // A hitch: a frame of the glide where the page stood still between frames that moved, or a frame over 25 ms late.
        var still = 0;
        var where = new List<string>();
        for (var i = 1; i < steps.Count - 1; i++)
            if (steps[i] == 0 && steps[i - 1] > 0 && steps.Skip(i + 1).Any(v => v > 0)) { still++; if (where.Count < 8) where.Add($"{moving[i + 1].T:0}ms@{moving[i + 1].P:0}(gap {gaps[i]:0})"); }
        var late = gaps.Count(g => g > 25);
        var biggest = steps.Count == 0 ? 0 : steps.Max();
        return $"to {end:0} px, from {s[first].T:0} to {s[last].T:0} ms, {moving.Count} frames, biggest step {biggest:0} px, longest frame {(gaps.Count == 0 ? 0 : gaps.Max()):0} ms, still frames {still}{(where.Count > 0 ? " [" + string.Join(" ", where) + "]" : "")}, late frames {late}";
    }

    /// <summary>
    /// "Show scrollbars" off hides them on every page, also where the site's security policy forbids added styles (as
    /// mkvdrama.net's does), and on again brings them back on both.
    /// </summary>
    private async Task RunScrollbarChecksAsync()
    {
        using var site = new PageSite();
        site.Html("/plain.html", "<!doctype html><title>Plain</title><body style='height:4000px'>plain</body>");
        site.Html("/strict.html", "<!doctype html><title>Strict</title><body style='height:4000px'>strict</body>");
        site.Intercept = c => { if (c.Request.Url!.AbsolutePath == "/strict.html") c.Response.AddHeader("Content-Security-Policy", "style-src 'self'"); return false; };
        var shown = w.Settings.ShowScrollbars;
        w.Settings.ShowScrollbars = false;
        MainWindow.ApplyScrollbarsEverywhere();

        var plain = await w.OpenTabAsync(site.Base + "/plain.html");
        await WaitFor(() => !plain.IsLoading && plain.Title == "Plain");
        var strict = await w.OpenTabAsync(site.Base + "/strict.html");
        await WaitFor(() => !strict.IsLoading && strict.Title == "Strict");
        await Task.Delay(600);
        const string Bars = "getComputedStyle(document.documentElement).scrollbarWidth";
        Check("no scrollbars on a page", await w.EvalAsync(plain, Bars) == "\"none\"", await w.EvalAsync(plain, Bars));
        var blocked = await w.EvalAsync(strict, "(() => { const s = document.getElementById('vireo-no-scrollbars'); return !s || !s.sheet; })()");
        Check("none on a site whose policy blocks added styles either", await w.EvalAsync(strict, Bars) == "\"none\"", $"{await w.EvalAsync(strict, Bars)}, added style blocked: {blocked}");

        w.Settings.ShowScrollbars = true;
        MainWindow.ApplyScrollbarsEverywhere();
        await Task.Delay(600);
        Check("Show scrollbars brings them back on both", await w.EvalAsync(plain, Bars) != "\"none\"" && await w.EvalAsync(strict, Bars) != "\"none\"",
            $"{await w.EvalAsync(plain, Bars)} / {await w.EvalAsync(strict, Bars)}");

        w.Settings.ShowScrollbars = shown;
        MainWindow.ApplyScrollbarsEverywhere();
        await w.CloseTabAsync(plain, remember: false);
        await w.CloseTabAsync(strict, remember: false);
    }
}
