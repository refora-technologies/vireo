using Vireo.Models;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// What was built on 2026-12-15 from his prototype picks, end to end: closing the tab on screen shows the one beside it;
    /// a window closed on a new tab opens on it again; tab groups (made, drawn, folded, kept in the session, closed whole and
    /// brought back); a tab put to sleep by hand and woken; the side tab list (find, the page as a rounded sheet); the start
    /// page's look and Customize; the Extensions panel and the site card in their new designs; the two tray marks.
    /// </summary>
    private async Task RunPickStepsAsync()
    {
        using var site = new PageSite()
            .Html("/a.html", "<!doctype html><title>Pick A</title><body>A</body>")
            .Html("/b.html", "<!doctype html><title>Pick B</title><body>B</body>")
            .Html("/c.html", "<!doctype html><title>Pick C</title><body>C</body>")
            .Html("/d.html", "<!doctype html><title>Pick D</title><body>D</body>");
        async Task<T?> Q<T>(MainWindow win, string script) => await win.ShellQueryAsync<T>(script);
        // The pictures are of the screen: the window is brought in front of the main test window first.
        async Task ShotFront(string name, MainWindow win)
        {
            win.Topmost = true;
            await Task.Delay(400);
            try { await Shot(name, win); }
            finally { win.Topmost = false; }
        }

        // ---- Closing the tab on screen: the one to its right, else the one to its left ----
        var x = w.OpenWindow();
        await x.Ready;
        var tabs = new List<BrowserTab>();
        foreach (var p in new[] { "a", "b", "c", "d" })
        {
            var t = await x.OpenTabAsync($"{site.Base}/{p}.html");
            await WaitFor(() => !t.IsLoading && t.Title.StartsWith("Pick"), 5000);
            tabs.Add(t);
        }
        foreach (var t in x.AllTabs.Where(t => t.IsStartPage).ToList()) await x.CloseTabAsync(t, remember: false);
        await x.ActivateAsync(tabs[1]);
        await x.CloseTabAsync(tabs[1]);
        Check("closing the tab on screen shows the one to its right", x.Active == tabs[2], x.Active?.Title);
        await x.ActivateAsync(tabs[3]);
        await x.CloseTabAsync(tabs[3]);
        Check("closing the last one shows the one to its left", x.Active == tabs[2], x.Active?.Title);

        // ---- A window closed while a new tab was in front opens on a new tab in the same place ----
        await x.ActivateAsync(tabs[0]);
        var start = await x.OpenTabAsync(null);
        await WaitFor(() => start.IsStartPage && x.Active == start, 4000);
        var saved = x.CurrentSession();
        Check("the session keeps where the new tab was", saved.StartAt is { } at && at >= 0 && at <= saved.Tabs.Count && saved.Tabs.All(t => !t.Url.Contains("newtab")),
            $"StartAt {saved.StartAt}, {saved.Tabs.Count} tabs");
        var y = w.OpenWindow(async z => await z.RestoreSessionAsync(saved));
        await y.Ready;
        await WaitFor(() => y.AllTabs.Count >= saved.Tabs.Count + 1, 6000);
        await Task.Delay(500);
        var placeOk = y.Active is { IsStartPage: true } && y.AllTabs.ToList().IndexOf(y.Active) == saved.StartAt;
        Check("and opens on a new tab there", placeOk, $"active {y.Active?.Title} at {y.AllTabs.ToList().IndexOf(y.Active!)}, wanted {saved.StartAt}");
        y.Close();
        await Task.Delay(300);

        // ---- Tab groups ----
        var b = await x.OpenTabAsync($"{site.Base}/b.html");
        await WaitFor(() => !b.IsLoading, 4000);
        var d = await x.OpenTabAsync($"{site.Base}/d.html");
        await WaitFor(() => !d.IsLoading, 4000);
        await x.CloseTabAsync(start, remember: false);
        var g = x.GroupTabs([b, d], edit: false);
        await Task.Delay(500);
        var row = x.AllTabs.ToList();
        Check("a group's tabs stand together", g is not null && row.IndexOf(d) == row.IndexOf(b) + 1, string.Join(" | ", row.Select(t => t.Title)));
        var strip = await Q<string>(x, "(() => { const p = document.querySelector('#tabs .gpill'); return p ? p.querySelector('.gname').textContent + ' | ' + document.querySelectorAll('#tabs .tab.tg').length : 'no pill'; })()");
        Check("the strip draws its name before its first tab, and a line under its tabs", strip?.EndsWith("| 2") == true && !strip.StartsWith("no pill"), strip);
        await ShotFront("picks-groups", x);
        await x.ActivateAsync(d);
        x.FoldGroupForTest(g!, true);
        await Task.Delay(500);
        Check("folding the group with the tab on screen shows a tab outside it", g!.Folded && x.Active?.Group != g, x.Active?.Title);
        var folded = await Q<int>(x, "document.querySelectorAll('#tabs .tab.tg-folded').length");
        Check("its tabs fold away in the strip", folded == 2, $"{folded} folded");
        await x.ActivateAsync(b);
        await Task.Delay(300);
        Check("opening one of its tabs opens the group", !g.Folded);
        var kept = x.CurrentSession();
        Check("the session keeps the group and which tabs are in it", kept.Groups?.Any(sg => sg.Id == g.Id && sg.Name == g.Name) == true
            && kept.Tabs.Count(t => t.Group == g.Id) == 2, $"{kept.Groups?.Count} groups, {kept.Tabs.Count(t => t.Group == g.Id)} tabs in it");
        x.ClearRecentlyClosedForTest();
        await x.CloseGroupForTestAsync(g);
        await Task.Delay(400);
        Check("closing the group closes its tabs and keeps it whole in Recently closed",
            !x.AllTabs.Any(t => t.Group == g) && x.RecentlyClosed.FirstOrDefault()?.Group?.Name == g.Name && x.RecentlyClosed[0].Window?.Tabs.Count == 2,
            $"{x.RecentlyClosed.FirstOrDefault()?.Title}, {x.RecentlyClosed.FirstOrDefault()?.Window?.Tabs.Count} tabs");
        await x.ReopenClosedForTestAsync();
        await Task.Delay(800);
        var back = x.Groups.FirstOrDefault(gg => gg.Name == g.Name);
        Check("and it comes back as a group", back is not null && x.AllTabs.Count(t => t.Group == back) == 2, $"{x.Groups.Count} groups");
        if (back is not null)
        {
            x.UngroupForTest(back);
            await Task.Delay(300);
            Check("ungrouping leaves the tabs where they were", x.Groups.Count == 0 && x.AllTabs.Count >= 4);
            Check("with Undo", x.LastToastForTest?.Actions.Contains("Undo") == true, x.LastToastForTest?.Title);
        }

        // ---- Sleep by hand ----
        var sleeper = x.AllTabs.First(t => t != x.Active && !t.IsStartPage);
        Check("a tab out of sight may be put to sleep by hand", x.CanSleepByHandForTest(sleeper), sleeper.Life.ToString());
        await x.SleepByHandForTestAsync(sleeper);
        await Task.Delay(500);
        Check("put to sleep, it gives its page up", sleeper.Life == TabLife.Discarded, sleeper.Life.ToString());
        var moon = await Q<bool>(x, $"!!document.querySelector('#tabs .tab[data-id=\"{MainWindow.TabId(sleeper)}\"] .moon')");
        Check("and the strip shows the moon on it", moon);
        await x.WakeForTestAsync(sleeper);
        await WaitFor(() => sleeper.Life != TabLife.Discarded && sleeper.View is not null, 5000);
        Check("woken, its page loads again out of sight", sleeper.Life != TabLife.Discarded && sleeper.View is not null && x.Active != sleeper, sleeper.Life.ToString());
        await Task.Delay(400);
        Check("and the moon goes", !await Q<bool>(x, $"!!document.querySelector('#tabs .tab[data-id=\"{MainWindow.TabId(sleeper)}\"] .moon')"));

        // ---- The side tab list ----
        x.SetTabSide(TabSide.Left);
        await Task.Delay(900);
        Check("tabs beside the page: the list has its find box", await Q<bool>(x, "document.documentElement.classList.contains('tabs-side') && !!document.getElementById('side-q')"));
        Check("and the page is a sheet with round corners", x.Shell.Layout.PageCorner > 0, $"{x.Shell.Layout.PageCorner}");
        await Q<bool>(x, "(() => { const i = document.getElementById('side-q'); i.value = 'Pick C'; i.dispatchEvent(new Event('input', { bubbles: true })); return true; })()");
        await Task.Delay(400);
        var shown = await Q<string[]>(x, "[...document.querySelectorAll('#tabs .tab')].filter(e => e.offsetParent !== null && getComputedStyle(e).display !== 'none').map(e => e.textContent.trim())") ?? [];
        Check("finding narrows the list to the tabs that match", shown.Length >= 1 && shown.All(t => t.Contains("Pick C")), string.Join(" | ", shown));
        await ShotFront("picks-side-list", x);
        await Q<bool>(x, "(() => { const i = document.getElementById('side-q'); i.value = ''; i.dispatchEvent(new Event('input', { bubbles: true })); return true; })()");
        x.SetTabSide(TabSide.Top);
        await Task.Delay(700);
        Check("back on top, the page is square again", x.Shell.Layout.PageCorner == 0, $"{x.Shell.Layout.PageCorner}");

        // ---- The start page's look and Customize ----
        var home = await x.OpenTabAsync(null);
        await WaitFor(() => home.IsStartPage && !home.IsLoading, 5000);
        await Task.Delay(2500);
        async Task<string> Home(string js) => (await x.EvalAsync(home, js)).Trim('"');
        var built = await Home("(() => { const sp = document.getElementById('sp'); if (!sp) return 'none'; return [sp.className, !!sp.querySelector('.sp-scene svg'), sp.querySelector('.sp-clock time')?.textContent || '', !!sp.querySelector('.sbox'), !!sp.querySelector('#sites'), !document.getElementById('col') || getComputedStyle(document.getElementById('col')).display].join(' | '); })()");
        Check("the start page draws its picture, clock, search and sites", built.Contains("bg-ridge") && built.Contains("| true |") && System.Text.RegularExpressions.Regex.IsMatch(built, @"\d{1,2}:\d{2}") && built.EndsWith("true | true | none"), built);
        await ShotFront("picks-start-page", x);
        await Home("(() => { document.querySelector('.sp-cz').click(); return ''; })()");
        await Task.Delay(500);
        Check("Customize opens its sheet", await Home("document.querySelector('.sp-panel:not([hidden])') ? 'open' : 'closed'") == "open");
        await ShotFront("picks-start-customize", x);
        await Home("(() => { document.querySelector('.sp-panel [data-sw=\"clock\"]').click(); document.querySelector('.sp-panel [data-bg=\"lines\"]').click(); return ''; })()");
        await WaitFor(() => !x.StartLookForTest.Clock && x.StartLookForTest.Background == "lines", 3000);
        Check("its choices are kept by Vireo", !x.StartLookForTest.Clock && x.StartLookForTest.Background == "lines", $"clock {x.StartLookForTest.Clock}, {x.StartLookForTest.Background}");
        await Task.Delay(600);
        Check("and the page follows at once", await Home("(() => { const sp = document.getElementById('sp'); return sp.classList.contains('bg-lines') && sp.querySelector('.sp-clock time').hidden ? 'yes' : sp.className; })()") == "yes");
        await Home("(() => { document.querySelector('.sp-panel [data-a=\"reset\"]').click(); return ''; })()");
        await WaitFor(() => x.StartLookForTest.Clock && x.StartLookForTest.Background == "ridge", 3000);
        Check("Reset brings the default back", x.StartLookForTest.Clock && x.StartLookForTest.Background == "ridge");
        await Home("(() => { document.querySelector('.sp-sec[data-sec=\"week\"] .sp-hide')?.click(); return ''; })()");
        await WaitFor(() => x.StartLookForTest.Off.Contains("week"), 3000);
        Check("a section hidden from the page stays hidden", x.StartLookForTest.Off.Contains("week"), string.Join(",", x.StartLookForTest.Off));
        await Home("(() => { document.querySelector('.sp-panel [data-a=\"reset\"]')?.click() ?? document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' })); return ''; })()");
        x.StartLookForTest.Off.Clear();
        x.SendHomeForTest();
        await x.CloseTabAsync(home, remember: false);

        // ---- The Extensions panel ----
        x.ShowExtensions();
        await Task.Delay(900);
        var ext = await Q<string>(x, "[...document.querySelectorAll('.sp-card .k-text')].map(t => t.textContent).join(' | ')") ?? "";
        Check("Extensions shows the stores first", ext.Contains("Add what you are missing") || ext.Contains("Get extensions"), ext.Length > 200 ? ext[..200] : ext);
        Check("and keeps the other ways folded under More ways to add", await Q<bool>(x, "[...document.querySelectorAll('.sp-card *')].some(e => e.children.length === 0 && e.textContent.startsWith('More ways to add'))"));
        await ShotFront("picks-extensions", x);
        x.CloseDrawer();

        // ---- The site card ----
        await x.ActivateAsync(x.AllTabs.First(t => t.Url.StartsWith(site.Base)));
        x.ShowPageInfo();
        await WaitFor(() => x.PageInfoShowing, 2000);
        await Task.Delay(500);
        var card = await Q<string>(x, "(() => { const c = document.querySelector('.c-card'); return c ? [c.querySelectorAll('.c-stat').length, c.querySelectorAll('.c-perm').length, c.querySelectorAll('.c-foot button').length, !!c.querySelector('.c-x')].join(' ') : 'none'; })()");
        Check("the site card has its counts, what the site may use, and its buttons", card == "3 6 2 true", card);
        await Task.Delay(800);
        var stored = await Q<string>(x, "document.querySelectorAll('.c-stat b')[2]?.textContent || ''");
        Check("what the site stores is read from the engine", stored is { Length: > 0 } && stored != "…", stored);
        await ShotFront("picks-site-card", x);
        await Q<bool>(x, "(() => { document.querySelector('.c-card .c-x').click(); return true; })()");
        await WaitFor(() => !x.PageInfoShowing, 2000);
        Check("its close button closes it", !x.PageInfoShowing);

        // ---- The marks by the clock ----
        var apps = TrayMarks.Apps(20);
        var dl = TrayMarks.Downloads(24, 0.4, 3);
        Check("the Apps and Downloads marks are drawn", apps != IntPtr.Zero && dl != IntPtr.Zero);
        TrayMarksFree(apps);
        TrayMarksFree(dl);

        x.Close();
        await Task.Delay(400);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "DestroyIcon")]
    private static extern bool TrayMarksFree(IntPtr icon);
}
