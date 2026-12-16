using System.Diagnostics;
using System.Net.Http;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Real sites, as people keep them (VIREO_STEPS=realswitch, online only): a dozen busy sites open, left to fall asleep and
    /// be freed, then opened one after another. For each: how long until its page is on screen and drawing, where the time
    /// went, and whether Vireo's window stopped answering meanwhile.
    /// </summary>
    private async Task RunRealSwitchStepsAsync()
    {
        try { using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(5) }; if (!(await probe.GetAsync("https://www.google.com/generate_204")).IsSuccessStatusCode) throw new Exception(); }
        catch { Console.WriteLine("SKIP  realswitch (offline)"); return; }
        var dog = w.Watchdog;
        var sites = new[]
        {
            "https://www.youtube.com/", "https://en.wikipedia.org/wiki/Web_browser", "https://www.bbc.com/news", "https://www.theverge.com/",
            "https://github.com/trending", "https://www.reddit.com/r/videos/", "https://edition.cnn.com/", "https://www.amazon.com/",
            "https://www.crunchyroll.com/", "https://stackoverflow.com/questions", "https://www.imdb.com/", "https://news.ycombinator.com/",
        };
        var tabs = new List<BrowserTab>();
        var load = Stopwatch.StartNew();
        foreach (var s in sites) tabs.Add(await w.OpenTabAsync(s, activate: false));
        await w.ActivateAsync(tabs[0]);
        await WaitFor(() => tabs.All(t => !t.IsLoading), 60000);
        Console.WriteLine($"REAL  {sites.Length} sites loaded in {load.Elapsed.TotalSeconds:0.0} s");

        var before = w.Suspension;
        async Task Round(string name, Func<Task> prepare, bool warmFirst = false)
        {
            await prepare();
            dog?.Reset();
            var times = new List<string>();
            long worst = 0;
            var wrong = 0;
            foreach (var t in tabs.Skip(1).Append(tabs[0]))
            {
                if (warmFirst) { w.WarmTab(t); await Task.Delay(250); } // the pointer rests on the tab a quarter second before the click
                var clock = Stopwatch.StartNew();
                await w.ActivateAsync(t);
                var activated = clock.ElapsedMilliseconds;
                // On screen and drawing, and the page has its content (it is at least interactive).
                string? problem = null;
                var until = Environment.TickCount64 + 15000;
                do
                {
                    problem = await w.ShownProblemAsync();
                    if (problem is null && await w.EvalAsync(t, "document.readyState") is var rs && rs.Contains("loading")) problem = "still loading its document";
                    if (problem is not null) await Task.Delay(100);
                }
                while (problem is not null && Environment.TickCount64 < until);
                var ms = clock.ElapsedMilliseconds;
                worst = Math.Max(worst, ms);
                if (problem is not null) wrong++;
                var (make, engine, show) = MainWindow.LastSwitchParts;
                times.Add($"{new Uri(t.Url).Host}: {ms} ms (switch {activated}: make {make}, engine {engine}, show {show}){(problem is not null ? " NOT RIGHT: " + problem : "")}");
                await Task.Delay(300);
            }
            var stalls = dog?.Stalls ?? [];
            Console.WriteLine($"REAL  {name}:");
            foreach (var x in times) Console.WriteLine("REAL    " + x);
            Console.WriteLine($"REAL    window stalls: {stalls.Count}{(stalls.Count > 0 ? " — " + string.Join(" | ", stalls.OrderByDescending(s => s.Ms).Take(4).Select(s => $"{s.Ms:0} ms: {s.Doing}")) : "")}");
            Check($"real sites, {name}: every one comes up right", wrong == 0, $"{wrong} not right; slowest {worst} ms");
            Check($"real sites, {name}: the window keeps answering", (dog?.WorstMs ?? 0) < 1000, $"worst {dog?.WorstMs:0} ms");
        }
        try
        {
            await Round("awake", () => Task.CompletedTask);
            await Round("paused", async () =>
            {
                foreach (var t in tabs) if (t != w.Active) await w.SuspendAsync(t);
                await Task.Delay(1000);
            });
            await Round("freed", async () =>
            {
                foreach (var t in tabs) if (t != w.Active) w.Discard(t);
                await Task.Delay(1000);
            });
            await Round("freed, the pointer resting on each first", async () =>
            {
                foreach (var t in tabs) if (t != w.Active) w.Discard(t);
                await Task.Delay(1000);
            }, warmFirst: true);
        }
        finally { w.Suspension = before; }
        foreach (var t in tabs.ToList()) await w.CloseTabAsync(t, remember: false);
    }
}
