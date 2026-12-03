using Spectra.Services;

namespace Spectra;

internal sealed partial class SelfTest
{
    /// <summary>Browser intelligence in the real window (SPECTRA_STEPS=intel): the address bar, tab housekeeping, apps offered, order by use.</summary>
    private async Task RunIntelligenceStepsAsync()
    {
        w.ForegroundForTest = true;
        var authority = new Uri(baseUrl).Authority;
        var page = baseUrl + "/pages/file.html";
        var tab = await w.OpenTabAsync(page);
        await WaitFor(() => !tab.IsLoading && tab.Title.Length > 0);
        for (var i = 0; i < 3; i++) w.Library.Visit(page, tab.Title);

        // Finishing a site's name: typing its start fills in the rest, selected, so typing on replaces it.
        var other = await w.OpenTabAsync(null);
        await Task.Delay(400);
        var typed = authority[..4];
        w.TypeLettersInAddress(typed);
        await WaitFor(() => w.AddressText.Length > typed.Length, 4000);
        Check("typing the start of a site finishes its name", w.AddressText == authority && w.AddressSelection == (typed.Length, authority.Length - typed.Length), $"'{w.AddressText}' sel {w.AddressSelection}");
        await Shot("intel-inline-complete");
        w.TypeInAddress(typed); // put in by Spectra (or deleted): nothing is finished
        await Task.Delay(500);
        Check("text not typed letter by letter is left alone", w.AddressText == typed, w.AddressText);

        // Switch to tab: the page open in another tab is offered as that tab.
        w.TypeInAddress("file.html");
        await WaitFor(() => w.Suggestions.Any(s => s.OpenTab), 4000);
        var at = w.Suggestions.FindIndex(s => s.OpenTab);
        Check("a page open in another tab says Switch to tab", at >= 0, string.Join(" | ", w.Suggestions.Select(s => $"{s.Title}{(s.OpenTab ? " [tab]" : "")}")));
        await Shot("intel-switch-to-tab");
        var before = w.AllTabs.Count;
        w.PickSuggestionAt(at);
        await WaitFor(() => w.Active != other, 4000);
        Check("picking it goes to that tab, opening nothing", w.Active != other && TabSense.PageKey(w.Active!.Url) == TabSense.PageKey(page) && w.AllTabs.Count == before, w.Active?.Url);

        // A sum is answered first, and picking it copies the answer.
        await w.ActivateAsync(other);
        w.TypeInAddress("12*4+2");
        await WaitFor(() => w.SuggestionCount > 0 && w.Suggestions[0].Answer is not null, 3000);
        Check("a sum is answered first", w.Suggestions.FirstOrDefault()?.Answer == "50", w.Suggestions.FirstOrDefault()?.Title);
        await Shot("intel-sum");
        w.TypeInAddress("2026-12-03");
        await Task.Delay(300);
        Check("a date is not a sum", w.Suggestions.All(s => s.Answer is null));

        // An app from the widget's catalogue, by its name.
        w.TypeInAddress("youtu");
        await WaitFor(() => w.Suggestions.Any(s => s.AppId == "youtube"), 3000);
        Check("typing an app's name offers it in its own window", w.Suggestions.Any(s => s.AppId == "youtube"), string.Join(" | ", w.Suggestions.Select(s => s.Title + (s.AppId is null ? "" : " [app]"))));
        await Shot("intel-app-suggestion");
        w.ClearAddressFocus();

        // Housekeeping in All tabs: the same page twice, and a tab untouched for days.
        var twin = await w.OpenTabAsync(page + "#again");
        await WaitFor(() => !twin.IsLoading);
        var old = await w.OpenTabAsync(baseUrl + "/pages/spa.html?v=left-alone", activate: false);
        old.LastShown = DateTime.UtcNow - TimeSpan.FromDays(5);
        await w.ActivateAsync(other);
        Check("the same page open twice is spotted", w.DuplicateTabs().Count >= 1 && w.DuplicateTabs().All(d => w.AllTabs.Count(t => TabSense.PageKey(t.Url) == TabSense.PageKey(d.Url)) >= 2), string.Join(",", w.DuplicateTabs().Select(t => t.Url)));
        Check("a tab untouched for days is spotted", w.StaleTabs().Contains(old) && !w.StaleTabs().Contains(other));
        await w.ToggleOverviewAsync();
        await Shot("intel-tidy-row");
        Check("All tabs offers to tidy, closing nothing on its own", w.AllTabs.Contains(old) && w.AllTabs.Contains(twin));
        var count = w.AllTabs.Count;
        var pages = w.AllTabs.Select(t => TabSense.PageKey(t.Url) ?? t.Url).Distinct().Count();
        var repeats = w.DuplicateTabs();
        await w.CloseTabsAsync(repeats);
        Check("Close duplicates closes only the repeats", w.AllTabs.Count == count - repeats.Count && w.DuplicateTabs().Count == 0
            && w.AllTabs.Select(t => TabSense.PageKey(t.Url) ?? t.Url).Distinct().Count() == pages, $"{count} -> {w.AllTabs.Count}");
        await w.ToggleOverviewAsync();

        // A site visited often that has an app is offered as one, once.
        var yt = "https://www.youtube.com/feed/subscriptions";
        Check("not before real visits", !w.OfferAppForTest(yt));
        for (var i = 0; i < AppSense.OfferAfterVisits; i++) w.Library.Visit(yt + "?n=" + i, "YouTube");
        Check("offered after visiting often", w.OfferAppForTest(yt));
        await Shot("intel-app-offer");
        Check("and never again", !w.OfferAppForTest(yt));

        // Order by use: launches and visits rank the widget's apps.
        MainWindow.NoteAppUse("gmail");
        var use = MainWindow.AppUse(Controls.PrismWidget.CatalogApps());
        Check("apps are ranked by real use", use.GetValueOrDefault("youtube") > 0 && use.GetValueOrDefault("gmail") > 0 && !use.ContainsKey("keep"), string.Join(", ", use.Select(kv => $"{kv.Key}={kv.Value}")));

        // Clear what Spectra learned.
        w.ClearLearned();
        Check("Clear what Spectra learned forgets it", MainWindow.Learned.IsEmpty);
        w.ForegroundForTest = null;
    }
}
