using System.Diagnostics;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// How much a page's loading depends on Vireo's own thread (VIREO_STEPS=netcost): a page of 400 small files, loaded with
    /// Vireo looking at every request and without, while Vireo's thread is free and while it is busy.
    /// </summary>
    private async Task RunNetCostStepsAsync()
    {
        using var site = new PageSite();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
        site.Intercept = c =>
        {
            if (!c.Request.Url!.AbsolutePath.StartsWith("/r/")) return false;
            c.Response.ContentType = c.Request.Url.AbsolutePath.EndsWith(".js") ? "text/javascript" : "image/png";
            var body = c.Request.Url.AbsolutePath.EndsWith(".js") ? Encoding.UTF8.GetBytes("window.__s=(window.__s||0)+1;") : png;
            c.Response.ContentLength64 = body.Length;
            c.Response.OutputStream.Write(body);
            return true;
        };
        var html = new StringBuilder("<!doctype html><title>Many</title><body>");
        for (var i = 0; i < 350; i++) html.Append($"<img src='/r/i{i}.png?{{q}}' width=4 height=4>");
        for (var i = 0; i < 50; i++) html.Append($"<script src='/r/s{i}.js?{{q}}'></script>");
        site.Html("/many.html", html.ToString().Replace("{q}", "x"));
        var tab = await w.OpenTabAsync(null);
        await WaitFor(() => !tab.IsLoading);
        var core = tab.View!.CoreWebView2!;

        async Task<long> Load(int n)
        {
            var done = new TaskCompletionSource();
            void Completed(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult();
            core.NavigationCompleted += Completed;
            var clock = Stopwatch.StartNew();
            core.Navigate(site.Base + "/many.html?n=" + n + "&t=" + Environment.TickCount64);
            await Task.WhenAny(done.Task, Task.Delay(60000));
            core.NavigationCompleted -= Completed;
            return clock.ElapsedMilliseconds;
        }
        // Vireo's thread busy 35 ms of every 50 (drawing, saving, a heavy page's events): as it is at busy moments.
        System.Windows.Threading.DispatcherTimer? busy = null;
        void Busy(bool on)
        {
            busy?.Stop();
            busy = null;
            if (!on) return;
            busy = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal, w.Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
            busy.Tick += (_, _) => Thread.Sleep(35);
            busy.Start();
        }
        async Task<long> Median(int seed)
        {
            var times = new List<long>();
            for (var k = 0; k < 3; k++) times.Add(await Load(seed * 10 + k));
            times.Sort();
            return times[1];
        }
        await Load(0); // warm
        var watchedIdle = await Median(1);
        Busy(true); var watchedBusy = await Median(2); Busy(false);
        core.RemoveWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        var freeIdle = await Median(3);
        Busy(true); var freeBusy = await Median(4); Busy(false);
        Console.WriteLine($"NETCOST  400 files: every request seen by Vireo {watchedIdle} ms (thread free), {watchedBusy} ms (thread busy); not seen {freeIdle} ms (free), {freeBusy} ms (busy)");
        Check("a page's loading does not wait on Vireo's thread", watchedBusy < freeBusy * 1.5 + 300,
            $"seen: {watchedIdle} / {watchedBusy} ms, not seen: {freeIdle} / {freeBusy} ms (free / busy)");
        await w.CloseTabAsync(tab, remember: false);

        // The blocker's own costs, with the community lists in.
        await WaitFor(() => w.CommunityListsReady, 60000);
        var f = w.Filters;
        var urls = new[] { "https://www.youtube.com/youtubei/v1/browse?key=x", "https://i.ytimg.com/vi/abc/hqdefault.jpg", "https://www.googletagmanager.com/gtag/js?id=G-1",
            "https://securepubads.g.doubleclick.net/tag/js/gpt.js", "https://cdn.example.com/static/app.4f3a.js", "https://fonts.gstatic.com/s/roboto/v30/x.woff2" };
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 20000; i++) f.Check(urls[i % urls.Length] + "&n=" + i, "https://www.youtube.com/", Blocking.ResourceType.Script);
        var perCheck = clock.Elapsed.TotalMilliseconds / 20000;
        clock.Restart();
        var css = f.CosmeticCss("www.youtube.com");
        var hello = clock.Elapsed.TotalMilliseconds;
        var names = Enumerable.Range(0, 1500).Select(i => "yt-class-" + i).ToList();
        clock.Restart();
        var forNames = f.CssForNames(names, names.Take(300), "www.youtube.com");
        var namesMs = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"NETCOST  community lists {w.CommunityListsReady}: a request check {perCheck * 1000:0} µs; a page's first styles {hello:0.0} ms ({css.Length / 1024} KB); 1,500 names {namesMs:0.0} ms ({forNames.Length} chars)");
    }
}
