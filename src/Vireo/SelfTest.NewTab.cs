using System.Diagnostics;
using System.Windows.Media;
using Vireo.Models;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>A heavy page: a big page, animations, and scripts that hold it for 60 ms several times a second (as sites with ads do).</summary>
    private const string HeavyPage = """
        <!doctype html><title>Heavy</title>
        <style>.c { display: inline-block; width: 40px; height: 40px; margin: 2px; background: #3a6; animation: s 1.2s infinite alternate; } @keyframes s { to { transform: rotate(90deg) scale(.6); } }</style>
        <canvas id="v" width="600" height="300"></canvas><div id="g"></div>
        <script>
          const g = document.getElementById('g');
          for (let i = 0; i < 3000; i++) { const d = document.createElement('div'); d.className = 'c'; g.appendChild(d); }
          const x = document.getElementById('v').getContext('2d'); let k = 0;
          (function f() { x.fillStyle = `hsl(${k++ % 360},60%,50%)`; x.fillRect(Math.random() * 600, Math.random() * 300, 40, 40); requestAnimationFrame(f); })();
          setInterval(() => { const t = performance.now(); while (performance.now() - t < 60) {} }, 300);
        </script>
        """;

    /// <summary>
    /// The "+" beside the tabs, clicked, timed by the frames the window draws: when the new tab is the selected one (its header
    /// lit, the address bar ready for typing) and when its page is on screen. Quiet, then with many heavy tabs open. A click
    /// must answer at once: the tab is selected in the next frame or two, whatever the pages are doing.
    /// </summary>
    private async Task RunNewTabTimingAsync()
    {
        using var site = new PageSite();
        site.Html("/heavy.html", HeavyPage);

        async Task<(double Handler, double Selected, double Shown)> ClickPlus()
        {
            var before = w.Active;
            BrowserTab? added = null;
            double selected = -1, shown = -1;
            var clock = Stopwatch.StartNew();
            void OnFrame(object? s, EventArgs e)
            {
                var a = w.Active;
                if (selected < 0 && a is not null && a != before && a.IsStartPage) { selected = clock.Elapsed.TotalMilliseconds; added = a; }
                if (shown < 0 && added?.View is { IsVisible: true, Visibility: System.Windows.Visibility.Visible }) shown = clock.Elapsed.TotalMilliseconds;
            }
            CompositionTarget.Rendering += OnFrame;
            var gcBefore = GC.GetTotalPauseDuration();
            clock.Restart();
            w.ClickNewTabForTest();
            var handler = clock.Elapsed.TotalMilliseconds; // how long the click held the window
            var gcMs = (GC.GetTotalPauseDuration() - gcBefore).TotalMilliseconds;
            if (gcMs > 1) Console.WriteLine($"INFO  memory clean-up paused the click {gcMs:0} ms of its {handler:0} ms");
            await WaitFor(() => shown >= 0, 15000);
            CompositionTarget.Rendering -= OnFrame;
            if (added is not null) { await Task.Delay(300); await w.CloseTabAsync(added, remember: false); }
            await Task.Delay(400);
            return (handler, selected, shown);
        }

        // ready: each click finds the start page made ahead (as after a moment's calm); not: clicks come one after another.
        async Task Round(string name, int times, bool ready)
        {
            var all = new List<(double Handler, double Selected, double Shown)>();
            for (var i = 0; i < times; i++)
            {
                if (ready) await WaitFor(() => w.HasSpareForTest, 10000);
                all.Add(await ClickPlus());
            }
            string Line(Func<(double Handler, double Selected, double Shown), double> f) { var v = all.Select(f).OrderBy(x => x).ToList(); return $"median {v[v.Count / 2]:0}, worst {v[^1]:0} ms"; }
            Console.WriteLine($"INFO  each click held the window: {string.Join(" ", all.Select(r => $"{r.Handler:0}"))} ms");
            Console.WriteLine($"NEWTAB  {name}: click held the window {Line(r => r.Handler)}; selected {Line(r => r.Selected)}; page shown {Line(r => r.Shown)}");
            var worstHeld = all.Max(r => r.Handler);
            var worstSelected = all.Max(r => r.Selected);
            var worstShown = all.Max(r => r.Shown);
            // Selected within 100 ms (six frames: what reads as "at once"). The click itself holds the window a few ms; now and
            // then (about one click in twenty with heavy pages) Windows' own text box takes some 50 ms more taking the new address.
            var medianHeld = all.Select(r => r.Handler).OrderBy(x => x).ElementAt(all.Count / 2);
            Check($"\"+\" selects the new tab at once ({name})", all.All(r => r.Selected >= 0) && worstSelected < 100 && medianHeld < 20 && worstHeld < 80,
                $"worst {worstSelected:0} ms, the click held the window {medianHeld:0} ms (worst {worstHeld:0})");
            if (ready) Check($"and its start page is on screen at once ({name})", all.All(r => r.Shown >= 0) && worstShown < 150, $"worst {worstShown:0} ms");
            else Check($"and its page shows ({name})", all.All(r => r.Shown >= 0) && worstShown < 2000, $"worst {worstShown:0} ms");
        }

        await Round("a quiet browser", 5, ready: true);
        await Round("a quiet browser, one click after another", 5, ready: false);

        var heavy = new List<BrowserTab>();
        for (var i = 0; i < 14; i++) heavy.Add(await w.OpenTabAsync(site.Base + "/heavy.html?n=" + i, activate: false));
        await w.ActivateAsync(heavy[0]);
        await WaitFor(() => heavy.All(t => !t.IsLoading), 30000);
        await Task.Delay(1000);
        await Round("14 heavy tabs open, a heavy one in front", 6, ready: true);
        await Round("14 heavy tabs open, one click after another", 6, ready: false);
        foreach (var t in heavy) await w.CloseTabAsync(t, remember: false);
    }
}
