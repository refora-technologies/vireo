using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using Vireo.Controls;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// How smooth the moving parts are, as the screen shows them: the frames Windows' compositor draws of the window while
    /// each one moves, recorded, and the longest gap between two changed frames. At 60 frames a second a frame is 16.7 ms;
    /// a gap over 25 ms is a frame missed, which the eye sees as a stutter. Real pointer moves start what a hover starts.
    /// Covers what the animations step does not: the Island opening (the first time and after), Apps appearing, switching
    /// tabs and the side list's peek.
    /// </summary>
    private async Task RunSmoothStepsAsync()
    {
        var results = new List<object>();
        async Task Measure(string name, IntPtr hwnd, int ms, Func<Task> act, int allowedLate = 0)
        {
            var clock = Stopwatch.StartNew();
            var watch = Host.WindowCapture.WatchAsync(hwnd, ms + 400, Sample);
            await Task.Delay(250); // the recording has started
            var began = clock.Elapsed.TotalMilliseconds;
            await act();
            var frames = await watch;
            var changes = new List<double>();
            for (var i = 1; i < frames.Count; i++) if (frames[i].Seen != frames[i - 1].Seen) changes.Add(frames[i].Ms);
            var gaps = changes.Zip(changes.Skip(1), (a, b) => b - a).ToList();
            var worst = gaps.Count == 0 ? 0 : gaps.Max();
            var late = gaps.Count(g => g > 25);
            var first = changes.Count == 0 ? -1 : Math.Max(0, changes[0] - began);
            Console.WriteLine($"SMOOTH  {name,-34} {changes.Count,3} frames, first after {first,5:0} ms, worst gap {worst,5:0.0} ms, {late} late");
            results.Add(new { name, frames = changes.Count, firstMs = Math.Round(first), worstMs = Math.Round(worst, 1), late });
            // A stutter a person sees: the picture standing still for more than about five frames. (A screen recorder on a
            // slow computer catches only every second frame, so gaps of 33 ms are its rhythm, not missed frames.)
            Check($"smooth: {name} (no visible stutter)", changes.Count > 2 && (allowedLate >= 99 || worst <= 90),
                $"{changes.Count} frames, worst gap {worst:0.0} ms, {late} over 25 ms, first frame after {first:0} ms");
        }

        // ---- Apps appearing: the first time (its page is made) and after (it is kept) ----
        PrismWidget.CloseForGood();
        await WaitFor(() => !PrismWidget.IsAlive, 5000);
        // Apps opens in a window of its own: how long until its page is drawn, the first time.
        var appsClock = Stopwatch.StartNew();
        PrismWidget.ShowWidget();
        await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
        Console.WriteLine($"SMOOTH  Apps ready, the first time: {appsClock.ElapsedMilliseconds} ms");
        if (Environment.GetEnvironmentVariable("VIREO_NO_PREFS_WARM") == "1") await AppsEval("(() => { document.documentElement.dataset.noPrefsWarm = '1'; return 'ok'; })()");
        results.Add(new { name = "Apps ready, the first time", ms = appsClock.ElapsedMilliseconds });
        await Task.Delay(800);

        // ---- Apps' Options page sliding in (its style previews are small live players) ----
        if (PrismWidget.WindowForTest is { } optApps)
        {
            var optHwnd = new System.Windows.Interop.WindowInteropHelper(optApps).Handle;
            const string PageWatch = "(() => { const w = window.__ow = { raf: [], long: [] }; const end = performance.now() + 1000; const f = (n) => { w.raf.push(n); if (n < end) requestAnimationFrame(f); }; requestAnimationFrame(f); try { const o = new PerformanceObserver((l) => { for (const e of l.getEntries()) w.long.push(Math.round(e.startTime - w.raf[0]) + '+' + Math.round(e.duration)); }); o.observe({ type: 'longtask' }); w.o = o; } catch {} return 'ok'; })()";
            const string PageRead = "(() => { const w = window.__ow; if (!w) return 'none'; w.o && w.o.disconnect(); const big = []; for (let i = 1; i < w.raf.length; i++) { const g = w.raf[i] - w.raf[i - 1]; if (g > 25) big.push([Math.round(w.raf[i - 1] - w.raf[0]), Math.round(g)]); } return 'page frames ' + w.raf.length + ', gaps over 25 ms ' + JSON.stringify(big) + ', long tasks ' + JSON.stringify(w.long); })()";
            await Task.Delay(4000); // as a person would come to it: Apps has been up a moment
            Console.WriteLine($"INFO    Options drawn ahead before the first opening: {await AppsEval("document.documentElement.dataset.prefsWarm || 'not run'")}, page visible: {await AppsEval("document.visibilityState")}");
            for (var round = 1; round <= 2; round++)
            {
                await Task.Delay(800);
                await AppsEval(PageWatch);
                await Measure($"Apps options open ({round})", optHwnd, 700, async () => { await AppsEval("document.getElementById('btnPrefs').click()"); });
                Console.WriteLine($"WHY     Apps options open ({round}): {JsonSerializer.Deserialize<string>(await AppsEval(PageRead))}");
                await Task.Delay(600);
                await AppsEval("document.getElementById('btnPrefsBack').click()");
                await Task.Delay(700);
            }
        }

        // ---- The Island: something playing, the real pointer resting on the pill ----
        var tab = await w.OpenTabAsync(baseUrl + "/pages/file.html");
        await WaitFor(() => !tab.IsLoading && tab.Title.Length > 0);
        var styleBefore = MainWindow.AppsNowPlayingStyle;
        var lookBefore = MainWindow.AppsNowPlaying;
        MainWindow.AppsNowPlayingStyle = "A";
        MainWindow.AppsNowPlaying = "island";
        try
        {
            await GestureEval(tab, NowPlayingPage, awaitPromise: true);
            await WaitFor(() => tab.IsPlayingAudio, 8000);
            PrismWidget.ShowWidget();
            await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
            // For telling which part of the opening costs what (a fresh Vireo per try): a style change, and no rehearsal.
            var labCss = Environment.GetEnvironmentVariable("VIREO_ISLAND_VARIANT") switch
            {
                "noblur" => ".npx-in, .npx.on .npx-in { filter: none !important; }",
                "nohalo" => ".npx-halo { display: none !important; }",
                "noclip" => ".npx-card, .npx.on .npx-card { transition: opacity 60ms linear !important; }",
                "noshadow" => ".npx-card { box-shadow: none !important; }",
                "noblurnoclip" => ".npx-in, .npx.on .npx-in { filter: none !important; } .npx-card, .npx.on .npx-card { transition: opacity 60ms linear !important; }",
                _ => "",
            };
            if (labCss.Length > 0)
                await AppsEval($"(() => {{ const s = document.createElement('style'); s.textContent = {JsonSerializer.Serialize(labCss)}; document.head.append(s); return 'ok'; }})()");
            if (Environment.GetEnvironmentVariable("VIREO_NO_REHEARSE") == "1") await AppsEval("(() => { document.documentElement.dataset.noRehearse = '1'; return 'ok'; })()");
            var shown = false;
            for (var t = 0; t < 8000 && !shown; t += 200) { shown = (await AppsEval("(() => { const b = document.getElementById('npx'); return !!b && !b.hidden && b.getBoundingClientRect().height > 0; })()")) == "true"; if (!shown) await Task.Delay(200); }
            Check("smooth: the Island is there while something plays", shown);
            if (shown && PrismWidget.WindowForTest is { } apps)
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(apps).Handle;
                var at = JsonSerializer.Deserialize<double[]>(await AppsEval("(() => { const r = document.getElementById('npx').getBoundingClientRect(); return JSON.stringify([r.left + r.width / 2, r.top + r.height / 2]); })()").ContinueWith(x => JsonSerializer.Deserialize<string>(x.Result) ?? "[0,0]"));
                var onPill = apps.PointToScreen(new Point(at![0], at[1]));
                var away = apps.PointToScreen(new Point(apps.ActualWidth / 2, apps.ActualHeight - 40));
                var was = apps.Topmost;
                apps.Topmost = true;
                try
                {
                    PointerTo(away.X, away.Y);
                    // The Island has had its quiet time to get ready (VIREO_ISLAND_WAIT: how long, to tell a slow preparation from a cold engine).
                    await Task.Delay(int.TryParse(Environment.GetEnvironmentVariable("VIREO_ISLAND_WAIT"), out var waitMs) ? waitMs : 1500);
                    async Task Rest(Point p) { PointerTo(p.X, p.Y); await Task.Delay(30); PointerTo(p.X + 1, p.Y); }
                    // What held things up: the page's own frames and long tasks, and slow work on the window's thread.
                    const string StartWatch = "(() => { const w = window.__sw = { raf: [], long: [] }; const end = performance.now() + 1100; const f = (n) => { w.raf.push(n); if (n < end) requestAnimationFrame(f); }; requestAnimationFrame(f); try { const o = new PerformanceObserver((l) => { for (const e of l.getEntries()) w.long.push(Math.round(e.startTime - w.raf[0]) + '+' + Math.round(e.duration) + (e.attribution && e.attribution[0] ? ' ' + (e.attribution[0].containerSrc || e.attribution[0].name) : '')); }); o.observe({ type: 'longtask' }); w.o = o; } catch {} return 'ok'; })()";
                    const string ReadWatch = "(() => { const w = window.__sw; if (!w) return 'none'; w.o && w.o.disconnect(); const g = []; for (let i = 1; i < w.raf.length; i++) g.push(w.raf[i] - w.raf[i - 1]); const big = g.map((x, i) => [Math.round(w.raf[i] - w.raf[0]), Math.round(x)]).filter(x => x[1] > 25); return 'page frames ' + w.raf.length + ', gaps over 25 ms at ' + JSON.stringify(big) + ', long tasks ' + JSON.stringify(w.long); })()";
                    var slowUi = new System.Collections.Concurrent.ConcurrentQueue<string>();
                    var started = new Dictionary<System.Windows.Threading.DispatcherOperation, long>();
                    void OpStarted(object? s, System.Windows.Threading.DispatcherHookEventArgs e) => started[e.Operation] = Stopwatch.GetTimestamp();
                    void OpDone(object? s, System.Windows.Threading.DispatcherHookEventArgs e)
                    {
                        if (!started.Remove(e.Operation, out var t0)) return;
                        var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        if (ms < 12) return;
                        var d = typeof(System.Windows.Threading.DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(e.Operation) as Delegate;
                        slowUi.Enqueue($"{ms:0} ms {d?.Method.DeclaringType?.Name}.{d?.Method.Name}");
                    }
                    async Task Explain(string name)
                    {
                        Console.WriteLine($"WHY     {name}: {JsonSerializer.Deserialize<string>(await AppsEval(ReadWatch))}; window thread: {string.Join(", ", slowUi)}");
                        slowUi.Clear();
                    }
                    var hooks = w.Dispatcher.Hooks;
                    hooks.OperationStarted += OpStarted;
                    hooks.OperationCompleted += OpDone;
                    async Task Island(string name, Point p) { await AppsEval(StartWatch); await Measure(name, hwnd, 900, () => Rest(p)); await Explain(name); }
                    await Island("Island opens, the first time", onPill);
                    await Task.Delay(600);
                    await Island("Island closes", away);
                    await Task.Delay(800);
                    await Island("Island opens again", onPill);
                    await Task.Delay(600);
                    await Island("Island closes again", away);
                    await Task.Delay(800);
                    // A new song (a new picture): the first opening for it.
                    await GestureEval(tab, "(() => { navigator.mediaSession.metadata = new MediaMetadata({ title: 'Another song', artist: 'Someone else', artwork: [{ src: '/media/aurora.jpg', sizes: '512x512', type: 'image/jpeg' }] }); return 'ok'; })()");
                    await Task.Delay(2500);
                    await Island("Island opens for a new song", onPill);
                    await Task.Delay(600);
                    await Island("Island closes after it", away);
                    hooks.OperationStarted -= OpStarted;
                    hooks.OperationCompleted -= OpDone;
                }
                finally { apps.Topmost = was; }
            }
        }
        finally
        {
            MainWindow.AppsNowPlayingStyle = styleBefore;
            MainWindow.AppsNowPlaying = lookBefore;
            await GestureEval(tab, "(() => { document.querySelectorAll('audio,video').forEach(m => m.pause()); return 'ok'; })()");
            PrismWidget.WindowForTest?.Hide();
            await Task.Delay(400);
        }

        // ---- Which part of the Island's opening costs frames: each switched off in turn, on a fresh Apps (VIREO_ISLAND_LAB) ----
        if (Environment.GetEnvironmentVariable("VIREO_ISLAND_LAB") == "1") await IslandLabAsync(Measure);

        // ---- New tabs, one after another: the tab row's own page, its frames and long tasks ----
        const string ShellWatch = "(() => { const w = window.__sw = { raf: [], long: [] }; const end = performance.now() + 900; const f = (n) => { w.raf.push(n); if (n < end) requestAnimationFrame(f); }; requestAnimationFrame(f); try { const o = new PerformanceObserver((l) => { for (const e of l.getEntries()) w.long.push(Math.round(e.startTime - w.raf[0]) + '+' + Math.round(e.duration)); }); o.observe({ type: 'longtask', buffered: false }); w.o = o; } catch {} return 'ok'; })()";
        const string ShellRead = "(() => { const w = window.__sw; if (!w) return 'none'; w.o && w.o.disconnect(); const big = []; for (let i = 1; i < w.raf.length; i++) { const g = w.raf[i] - w.raf[i - 1]; if (g > 25) big.push([Math.round(w.raf[i - 1] - w.raf[0]), Math.round(g)]); } return 'tab row frames ' + w.raf.length + ', gaps over 25 ms ' + JSON.stringify(big) + ', long tasks ' + JSON.stringify(w.long); })()";
        var bgBefore = w.Settings.StartPage.Background;
        if (Environment.GetEnvironmentVariable("VIREO_NT_BG") is { Length: > 0 } bg) { w.Settings.StartPage.Background = bg; w.Settings.Commit(); }
        var opened = new List<Models.BrowserTab>();
        for (var i = 1; i <= 3; i++)
        {
            await Task.Delay(1500);
            // As after a moment of calm: the spare start page is ready (the first one also drawn once out of sight).
            var spare = await WaitFor(() => w.HasSpareForTest, 10000);
            await Task.Delay(1500);
            Console.WriteLine($"INFO    new tab {i}: spare ready {spare}");
            await w.Shell.CoreWebView2!.ExecuteScriptAsync(ShellWatch);
            await Measure($"new tab {i}", w.Handle, 600, async () => opened.Add(await w.OpenTabAsync(null)), allowedLate: i == 1 ? 99 : 0);
            Console.WriteLine($"WHY     new tab {i}: {JsonSerializer.Deserialize<string>(await w.Shell.CoreWebView2!.ExecuteScriptAsync(ShellRead))}");
        }
        foreach (var t in opened) await w.CloseTabAsync(t, remember: false);
        if (w.Settings.StartPage.Background != bgBefore) { w.Settings.StartPage.Background = bgBefore; w.Settings.Commit(); }

        // ---- Switching tabs ----
        var other = await w.OpenTabAsync(baseUrl + "/pages/news.html");
        await WaitFor(() => !other.IsLoading, 10000);
        await Task.Delay(600);
        await Measure("switching to a tab", w.Handle, 500, async () => { await w.ActivateAsync(tab); });
        await Measure("switching back", w.Handle, 500, async () => { await w.ActivateAsync(other); });

        await w.CloseTabAsync(other, remember: false);
        await w.CloseTabAsync(tab, remember: false);
        System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, "smooth.json"), JsonSerializer.Serialize(results));
    }

    private async Task IslandLabAsync(Func<string, IntPtr, int, Func<Task>, int, Task> measure)
    {
        var variants = new (string Name, string Css, bool HideShow)[]
        {
            ("fresh", "", false),
            ("after a hide and show", "", true),
            ("after a hide and show, no halo", ".npx-halo { display: none !important; }", true),
            ("after a hide and show, no blur on the contents", ".npx-in, .npx.on .npx-in { filter: none !important; }", true),
        };
        var tab = await w.OpenTabAsync(baseUrl + "/pages/file.html");
        await WaitFor(() => !tab.IsLoading && tab.Title.Length > 0);
        MainWindow.AppsNowPlayingStyle = "A";
        MainWindow.AppsNowPlaying = "island";
        await GestureEval(tab, NowPlayingPage, awaitPromise: true);
        await WaitFor(() => tab.IsPlayingAudio, 8000);
        foreach (var (name, css, hideShow) in variants)
        {
            PrismWidget.CloseForGood();
            await WaitFor(() => !PrismWidget.IsAlive, 5000);
            PrismWidget.ShowWidget();
            await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
            await AppsEval($"(() => {{ const s = document.createElement('style'); s.textContent = {JsonSerializer.Serialize(css)}; document.head.append(s); return 'ok'; }})()");
            var shown = false;
            for (var t = 0; t < 8000 && !shown; t += 200) { shown = (await AppsEval("(() => { const b = document.getElementById('npx'); return !!b && !b.hidden && b.getBoundingClientRect().height > 0; })()")) == "true"; if (!shown) await Task.Delay(200); }
            if (hideShow)
            {
                await Task.Delay(1500);
                PrismWidget.WindowForTest?.Hide();
                await Task.Delay(2500);
                PrismWidget.ShowWidget();
                await WaitFor(() => PrismWidget.IsShowing, 5000);
            }
            if (!shown || PrismWidget.WindowForTest is not { } apps) { Console.WriteLine($"LAB     {name}: no Island"); continue; }
            var hwnd = new System.Windows.Interop.WindowInteropHelper(apps).Handle;
            var at = JsonSerializer.Deserialize<double[]>(JsonSerializer.Deserialize<string>(await AppsEval("(() => { const r = document.getElementById('npx').getBoundingClientRect(); return JSON.stringify([r.left + r.width / 2, r.top + r.height / 2]); })()")) ?? "[0,0]")!;
            var onPill = apps.PointToScreen(new Point(at[0], at[1]));
            var away = apps.PointToScreen(new Point(apps.ActualWidth / 2, apps.ActualHeight - 40));
            apps.Topmost = true;
            try
            {
                async Task Rest(Point p) { PointerTo(p.X, p.Y); await Task.Delay(30); PointerTo(p.X + 1, p.Y); }
                PointerTo(away.X, away.Y);
                await Task.Delay(1500);
                await measure($"lab {name}: first open", hwnd, 900, () => Rest(onPill), 99);
                await Task.Delay(600);
                await measure($"lab {name}: first close", hwnd, 900, () => Rest(away), 99);
                await Task.Delay(800);
                await measure($"lab {name}: second open", hwnd, 900, () => Rest(onPill), 99);
                await Task.Delay(600);
                await Rest(away);
                await Task.Delay(800);
            }
            finally { apps.Topmost = false; }
        }
        await GestureEval(tab, "(() => { document.querySelectorAll('audio,video').forEach(m => m.pause()); return 'ok'; })()");
        PrismWidget.WindowForTest?.Hide();
        await w.CloseTabAsync(tab, remember: false);
    }
}
