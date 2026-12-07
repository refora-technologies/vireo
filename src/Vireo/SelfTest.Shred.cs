using Vireo.Controls;

namespace Vireo;

/// <summary>
/// Shred in All tabs: each of the five animations runs on real cards (pictures part-way through, slowed down so they show
/// something), and leaves one new tab; a cookie set before is gone after; Only this site closes that site's tabs and keeps
/// the others; shredded tabs are not offered again under Recently closed; at full speed the frames keep coming.
/// </summary>
internal sealed partial class SelfTest
{
    private async Task RunShredStepsAsync()
    {
        string[] pages = ["/pages/news.html", "/pages/long.html", "/pages/links.html", "/pages/mixed.html", "/pages/spa.html"];

        async Task Fill(string host)
        {
            foreach (var p in pages) await w.OpenTabAsync(baseUrl.Replace("127.0.0.1", host) + p);
            await WaitFor(() => w.AllTabs.All(t => !t.IsLoading), 15000);
            await Task.Delay(400);
        }

        async Task OpenGrid()
        {
            if (!w.OverviewShowing) await w.ToggleOverviewAsync();
            await WaitFor(() => w.OverviewShowing, 3000);
            await Task.Delay(700);
        }

        foreach (var kind in ShredMotion.Kinds)
        {
            await Fill("127.0.0.1");
            await w.EvalAsync(w.AllTabs.First(t => t.Url.Contains("news.html")), "document.cookie = 'shred=" + kind + "; max-age=3600; path=/'");
            var closedBefore = w.RecentlyClosed.Count;
            await OpenGrid();
            w.ShredSpeed = 0.3;
            var run = w.ShredAsync(all: true, site: null, motion: kind);
            for (var i = 1; i <= 3; i++) { await Task.Delay(kind == "splash" ? 1500 : 1000); await Shot($"shred-{kind}-{i}"); }
            await run;
            if (w.ShredFinished is { } done) await done;
            w.ShredSpeed = 1;
            await Task.Delay(500);
            await Shot($"shred-{kind}-after");
            Check($"Shred ({kind}) leaves one new tab", w.AllTabs.Count == 1 && w.AllTabs[0].IsStartPage && w.OverviewCardCount == 1, $"{w.AllTabs.Count} tabs, {w.OverviewCardCount} cards, {w.ShredFrames} frames");
            Check($"Shred ({kind}) keeps nothing for Recently closed", w.RecentlyClosed.Count == closedBefore, $"{closedBefore} -> {w.RecentlyClosed.Count}");
            if (kind == ShredMotion.Kinds[0])
            {
                // The fresh tab's card shows its real start page (not an empty mark), and no suggestion about the gone tabs stays.
                string? fresh = null;
                for (var i = 0; i < 30 && fresh != "picture"; i++) { await Task.Delay(100); fresh = await w.ShellQueryAsync<string>("document.querySelector('.ov-card .ov-img') ? 'picture' : document.querySelector('.ov-card .ov-none') ? 'empty mark' : 'no card'"); }
                await Shot("shred-fresh-card");
                Check("after a shred the new tab's card shows its page", fresh == "picture", fresh ?? "no answer");
                var tidy = await w.ShellQueryAsync<int>("document.querySelectorAll('.ov-tidy-pill').length");
                Check("and no suggestion about the shredded tabs stays", tidy == 0, $"{tidy} left");
            }
            w.CloseOverview();
            var probe = await w.OpenTabAsync(baseUrl + "/pages/news.html");
            await WaitFor(() => !probe.IsLoading, 8000);
            var cookie = await w.EvalAsync(probe, "document.cookie");
            Check($"Shred ({kind}) deletes the sites' cookies", !cookie.Contains("shred="), cookie);
            await w.CloseTabAsync(probe);
        }

        // Only this site: tabs from 127.0.0.1 go, those from localhost stay (with their cookie).
        await Fill("127.0.0.1");
        await Fill("localhost");
        var keep = w.AllTabs.First(t => t.Url.Contains("localhost"));
        await w.EvalAsync(keep, "document.cookie = 'stay=1; max-age=3600; path=/'");
        var gone = w.AllTabs.First(t => t.Url.Contains("127.0.0.1"));
        await w.EvalAsync(gone, "document.cookie = 'shredsite=1; max-age=3600; path=/'");
        await w.ActivateAsync(gone);
        await OpenGrid();
        var localTabs = w.AllTabs.Count(t => t.Url.Contains("localhost"));
        await w.ShredAsync(all: false, site: "127.0.0.1");
        if (w.ShredFinished is { } finished) await finished;
        Check("Shred, only this site, closes that site's tabs and keeps the others", w.AllTabs.All(t => !t.Url.Contains("127.0.0.1")) && w.AllTabs.Count(t => t.Url.Contains("localhost")) == localTabs, string.Join(", ", w.AllTabs.Select(t => t.Url)));
        w.CloseOverview();
        var stayed = await w.EvalAsync(w.AllTabs.First(t => t.Url.Contains("localhost")), "document.cookie");
        Check("and the other site keeps its cookies", stayed.Contains("stay=1"), stayed);
        var again = await w.OpenTabAsync(baseUrl + "/pages/news.html");
        await WaitFor(() => !again.IsLoading, 8000);
        var siteCookie = await w.EvalAsync(again, "document.cookie");
        Check("while the shredded site's cookies are gone", !siteCookie.Contains("shredsite="), siteCookie);

        // At full speed the animation keeps its frames coming (the default one, on a full grid).
        await Fill("127.0.0.1");
        await OpenGrid();
        await w.ShredAsync(all: true, site: null, motion: "splash");
        if (w.ShredFinished is { } last) await last;
        Check("Splash draws smoothly", w.ShredFrames > 40 && w.ShredWorstGapMs < 120, $"{w.ShredFrames} frames, worst gap {w.ShredWorstGapMs:0} ms");
        w.CloseOverview();
    }
}
