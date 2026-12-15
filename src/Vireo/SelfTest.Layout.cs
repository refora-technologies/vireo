using System.IO;
using System.Text.Json;
using System.Windows;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>Tabs on every side, the folding side list, the drawer, and saved settings.</summary>
    private async Task RunLayoutStepsAsync()
    {
        var pagesTop = w.PagesSize;

        foreach (var side in new[] { TabSide.Bottom, TabSide.Left, TabSide.Right, TabSide.Top })
        {
            w.SetTabSide(side);
            await Task.Delay(700);
            var where = w.TabsPlacement;
            Check($"tabs move to the {side.ToString().ToLowerInvariant()}", where == side.ToString().ToLowerInvariant(), where);
            var size = w.PagesSize;
            if (side is TabSide.Left or TabSide.Right)
                Check($"page makes room for the {side.ToString().ToLowerInvariant()} list", Math.Abs(pagesTop.Width - size.Width - (248 + 8 + 8)) < 3 /* the list, and the page as a sheet: 8 from the list, 8 from the edge */, $"{pagesTop.Width:0} -> {size.Width:0}");
            else
                Check($"page uses the full width with tabs {side.ToString().ToLowerInvariant()}", Math.Abs(pagesTop.Width - size.Width) < 3, $"{size.Width:0}");
            if (side is TabSide.Left or TabSide.Right)
            {
                var gap = await w.ShellQueryAsync<double>("(() => { const b = document.getElementById('bar').getBoundingClientRect(), p = document.getElementById('page').getBoundingClientRect(); return p.top - b.bottom; })()");
                Check($"the page sits below the top bar with the {side.ToString().ToLowerInvariant()} list", Math.Abs(gap - 8) < 1.5, $"{gap:0.#}px");
            }
            var shown = await w.VisibleTabHeadersAsync();
            Check($"every tab is shown with tabs {side.ToString().ToLowerInvariant()}", shown == w.AllTabs.Count, $"{shown} of {w.AllTabs.Count}");
            await Shot($"10-tabs-{side.ToString().ToLowerInvariant()}");
        }

        // Folding the side list down to icons
        w.SetTabSide(TabSide.Left);
        await Task.Delay(500);
        w.ToggleCollapse();
        await Task.Delay(700);
        var folded = await w.SideWidthAsync();
        Check("the side list folds to icons", Math.Abs(folded - 56) < 2, $"{folded:0}px");
        await Shot("11-tabs-left-folded");
        w.ToggleCollapse();
        await Task.Delay(700);
        var open = await w.SideWidthAsync();
        Check("and opens again", Math.Abs(open - 248) < 2, $"{open:0}px");
        w.SetTabSide(TabSide.Top);
        await Task.Delay(500);

        // Files dropped on the window open in tabs (the first in an empty start page).
        var dropped = Path.Combine(outDir, "dropped page.html");
        File.WriteAllText(dropped, "<!doctype html><title>Dropped page</title><p>From this computer.</p>");
        var before = w.AllTabs.Count;
        w.OpenDroppedForTest(dropped);
        await WaitFor(() => w.AllTabs.Any(t => t.Title == "Dropped page"), 8000);
        Check("a file dropped on the window opens in a tab", w.AllTabs.Any(t => t.Title == "Dropped page" && t.Url.StartsWith("file:///")), $"{before} -> {w.AllTabs.Count} tabs");
        if (w.AllTabs.FirstOrDefault(t => t.Title == "Dropped page") is { } droppedTab && w.AllTabs.Count > 1) await w.CloseTabAsync(droppedTab);

        // Screen readers: every button on screen (toolbar, tabs, window buttons, the open menu) has a name.
        var nameless = await w.NamelessButtonsAsync();
        Check("every button has a name a screen reader can say", nameless.Count == 0, string.Join(", ", nameless.Take(8)));

        // "+" sits on the tabs' centre line (the title bar's empty space is checked in a window with one tab: see windows).
        var bar = w.TitleBarForTest();
        Check("+ is on the tabs' centre line", Math.Abs(bar.PlusOffCentre) < 1.5, $"{bar.PlusOffCentre:0.0} px");

        // Settings are saved
        var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(w.DataFolder, "settings.json")));
        Check("the tab position is saved", saved.RootElement.GetProperty("TabSide").GetString() == "Top");

        // Settings: a page of its own, in a tab ("Vireo / Settings"); opening it again goes back to that tab.
        var tabsBefore = w.AllTabs.Count;
        await w.ShowSettingsAsync();
        await WaitFor(() => w.SettingsShowing, 5000);
        Check("Settings opens as a page in a tab of its own", w.SettingsShowing && w.AllTabs.Count == tabsBefore + 1 && IsSettings(w.Active), $"{w.AllTabs.Count} tabs, active {w.Active?.Url}");
        await Task.Delay(500);
        var address = await w.ShellQueryAsync<string>("(document.getElementById('omni-icon').hidden ? 'no icon' : document.getElementById('omni-icon').textContent.codePointAt(0).toString(16)) + ' | ' + document.getElementById('address-view').textContent") ?? "";
        Check("its address reads Vireo / Settings, by a gear", address == "e713 | Vireo / Settings", address);
        await Shot("12-settings");
        await w.ActivateAsync(w.AllTabs[0]);
        Check("another tab hides it", !w.SettingsShowing);
        await w.ShowSettingsAsync();
        Check("and opening it again goes back to its tab", w.SettingsShowing && w.AllTabs.Count == tabsBefore + 1);
        await w.CloseSettingsAsync();
        await Task.Delay(400);
        Check("closing its tab closes it", !w.SettingsShowing && w.AllTabs.Count == tabsBefore);
    }

    private static bool IsSettings(Models.BrowserTab? tab) => tab is not null && MainWindow.IsSettingsUrl(tab.Url);
}
