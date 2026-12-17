using System.IO;
using System.Text.Json;
using System.Windows;
using Vireo.Controls;
using Vireo.Media;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The changes of 2026-12-16 in the real browser: the side tab list folding (the page resized once, at the end) and opened
    /// over the page by resting on it (the page not touched, closed when the pointer leaves); the start page's switches and
    /// its dim slider; magnet links found in a page and the Save button's landing; the Downloads window's details and its own
    /// settings page; a clicked link of an installed app; no outline inside text fields.
    /// </summary>
    private async Task RunRoundStepsAsync()
    {
        w.Activate();
        await WaitFor(() => w.IsActive, 2000);
        await RunSideFoldChecksAsync();
        await RunStartPageChecksAsync();
        await RunMagnetChecksAsync();
        await RunStudioPaneChecksAsync();
        await RunClickedAppLinkCheckAsync();
    }

    /// <summary>
    /// A window closed at the very moment its next start page is being made: its page engine must end all the same (it
    /// stayed, with no page in it, holding its memory until Vireo quit).
    /// </summary>
    private async Task RunEngineEndsStepsAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "vireo-selftest-engineends-" + Guid.NewGuid().ToString("N"));
        var rootBefore = Environment.GetEnvironmentVariable("VIREO_PROFILES_ROOT");
        Environment.SetEnvironmentVariable("VIREO_PROFILES_ROOT", root);
        var other = Profiles.Add("Ends", Profiles.Colors[2]);
        static bool Alive(int id) { try { using var p = System.Diagnostics.Process.GetProcessById(id); return !p.HasExited; } catch { return false; } }
        try
        {
            // An app window closed while its page is being made: no page is left running for a window that is gone.
            var app = new WebApp("ends-app", "Ends app", baseUrl.Replace("127.0.0.1", "localhost") + "/pages/") { Installed = true };
            w.Profile.Apps.Save(app);
            foreach (var wait in new[] { 0, 1, 10, 25, 50, 100, 200, 400 })
            {
                _ = MainWindow.OpenAppAsync(app, link: app.Url + "file.html?ends" + wait);
                for (var t = 0; t < 8000 && MainWindow.AppWindowFor(app.Id)?.Active?.Url.Contains("?ends" + wait) != true; t++) await Task.Delay(1);
                if (wait > 0) await Task.Delay(wait);
                MainWindow.AppWindowFor(app.Id)?.Close();
                await Task.Delay(2500);
                var left = await (await w.EnginePagesAsync())();
                Check($"an app window closed {wait} ms after its address appears leaves no page behind", MainWindow.AppWindowFor(app.Id) is null && !left.Contains("?ends"), left.Contains("?ends") ? left : "");
            }
            w.Profile.Apps.Forget(app.Id);

            foreach (var wait in new[] { 0, 15, 60, 200 })
            {
                var win = MainWindow.OpenProfile(other.Id);
                await win.Ready;
                for (var t = 0; t < 12000 && !win.SpareMakingForTest; t += 5) await Task.Delay(5);
                var making = win.SpareMakingForTest;
                var engine = await win.EngineProcessIdsAsync();
                if (wait > 0) await Task.Delay(wait);
                var still = win.SpareMakingForTest;
                win.Close();
                await WaitFor(() => !engine.Any(Alive), 12000);
                Check($"a window closed {wait} ms into making its next start page leaves no engine behind", making && engine.Count > 0 && !engine.Any(Alive),
                    $"making {making}, still at the close {still}; {engine.Count(Alive)} of {engine.Count} still running");
                foreach (var id in engine.Where(Alive)) try { System.Diagnostics.Process.GetProcessById(id).Kill(); } catch { } // the next round starts clean
                await Task.Delay(500);
            }
        }
        finally
        {
            try { Profiles.Remove(other.Id); } catch { }
            Environment.SetEnvironmentVariable("VIREO_PROFILES_ROOT", rootBefore);
        }
    }

    private async Task RunSideFoldChecksAsync()
    {
        var (side, folded) = (w.Settings.TabSide, w.Settings.VerticalCollapsed);
        var tab = await w.OpenTabAsync(baseUrl + "/pages/news.html?fold");
        await WaitFor(() => !tab.IsLoading, 8000);
        // The pointer is moved for real: the window must be the one under it, above any other program's window.
        var topmost = w.Topmost;
        w.Activate();
        w.Topmost = true;
        try
        {
            foreach (var where in new[] { TabSide.Left, TabSide.Right })
            {
                w.SetTabSide(where);
                await Task.Delay(900);
                if (w.Settings.VerticalCollapsed) { w.ToggleCollapse(); await Task.Delay(700); }
                var name = where.ToString().ToLowerInvariant();
                await w.EvalAsync(tab, "(() => { window.__sizes = []; if (!window.__on) { window.__on = 1; addEventListener('resize', () => window.__sizes.push(innerWidth)); } })()");
                async Task<int[]> Sizes() => JsonSerializer.Deserialize<int[]>(await w.EvalAsync(tab, "(() => { const s = window.__sizes; window.__sizes = []; return s; })()")) ?? [];
                var wide = w.PagesSize.Width;

                w.ToggleCollapse();
                await Task.Delay(110);
                var midway = w.PagesSize.Width;
                await Task.Delay(800);
                var sizes = await Sizes();
                Check($"{name}: folding the side list keeps the page's size while it moves", Math.Abs(midway - wide) < 1, $"{wide:0} then {midway:0}");
                Check($"{name}: and resizes the page once, at the end", sizes.Distinct().Count() == 1 && Math.Abs(w.PagesSize.Width - wide - 192) < 2, $"{string.Join(",", sizes)}; {wide:0} -> {w.PagesSize.Width:0}");
                Check($"{name}: the list is a rail of icons", Math.Abs(await w.SideWidthAsync() - 56) < 2, $"{await w.SideWidthAsync():0}");
                await Shot($"60-side-{name}-rail");

                // Resting on the rail opens it over the page, which does not move; leaving closes it, also when a button in it
                // was the last thing clicked (it kept the list open for good).
                var rail = w.PagesSize.Width;
                await w.ShellQueryAsync<bool>("(() => { document.getElementById('collapse').focus({ focusVisible: false }); return true; })()");
                var at = await w.ShellQueryAsync<double[]>("(() => { const r = document.getElementById('side-tabs').getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height * .6]; })()") ?? [0, 0];
                async Task PointAt(double x, double y) { var p = w.PointToScreen(new Point(x, y)); PointerTo(p.X, p.Y); await Task.Delay(40); PointerTo(p.X + 1, p.Y); }
                await PointAt(at[0], at[1]);
                var opened = await WaitForShellAsync("document.documentElement.classList.contains('side-peek')", 2500);
                await Task.Delay(450);
                Check($"{name}: resting on the rail opens the list", opened && Math.Abs(await w.SideWidthAsync() - 248) < 2, $"{await w.SideWidthAsync():0}");
                sizes = await Sizes();
                Check($"{name}: over the page, which is not touched", sizes.Length == 0 && Math.Abs(w.PagesSize.Width - rail) < 1, $"{string.Join(",", sizes)}; {rail:0} -> {w.PagesSize.Width:0}");
                await Shot($"60-side-{name}-open");
                await PointAt(where == TabSide.Left ? 400 : 120, w.ActualHeight / 2); // on the page, also with a panel open beside it
                var closed = await WaitForShellAsync("!document.documentElement.classList.contains('side-peek')", 2500);
                Check($"{name}: and closes when the pointer leaves it", closed && Math.Abs(await w.SideWidthAsync() - 56) < 2, $"{await w.SideWidthAsync():0}");

                // Turned round half way: it ends where it was asked to, and the page with it.
                w.ToggleCollapse();
                await Task.Delay(90);
                w.ToggleCollapse();
                await Task.Delay(60);
                w.ToggleCollapse();
                await Task.Delay(900);
                Check($"{name}: pressed three times quickly, it ends open with the page beside it", Math.Abs(await w.SideWidthAsync() - 248) < 2 && Math.Abs(w.PagesSize.Width - wide) < 1,
                    $"{await w.SideWidthAsync():0}; {wide:0} -> {w.PagesSize.Width:0}");
                Check($"{name}: the page still answers a click where it is", await PageClickAsync(tab, where == TabSide.Left ? 400 : 120), "");
            }
            var icon = await w.ShellQueryAsync<double>("parseFloat(getComputedStyle(document.getElementById('side-recent')).fontSize)");
            Check("the icons at the list's foot are 17 px", Math.Abs(icon - 17) < 0.5, $"{icon}");
        }
        finally
        {
            w.Topmost = topmost;
            w.SetTabSide(side);
            if (w.Settings.VerticalCollapsed != folded) w.ToggleCollapse();
            await Task.Delay(600);
            await w.CloseTabAsync(tab, remember: false);
        }
    }

    /// <summary>Clicks the page for real, <paramref name="x"/> from the window's left: does the page get it?</summary>
    private async Task<bool> PageClickAsync(Models.BrowserTab tab, double x)
    {
        await w.EvalAsync(tab, "(() => { window.__hit = 0; addEventListener('pointerdown', () => window.__hit++, { once: true }); })()");
        var p = w.PointToScreen(new Point(x, w.ActualHeight / 2));
        await OnTopAsync(() => RealClickAt(p.X, p.Y));
        await Task.Delay(300);
        return await w.EvalAsync(tab, "window.__hit") == "1";
    }

    /// <summary>Puts a link that opens a new tab over the whole page and clicks it with the real pointer.</summary>
    private async Task ClickLinkAsync(Models.BrowserTab tab, string href)
    {
        w.Activate();
        await w.EvalAsync(tab, $"(() => {{ document.getElementById('__link')?.remove(); const a = document.createElement('a'); a.id = '__link'; a.href = '{href}'; a.target = '_blank'; a.textContent = 'Link'; a.style.cssText = 'position:fixed;inset:0;z-index:99999;background:#222'; document.body.append(a); }})()");
        await Task.Delay(250);
        var p = w.PointToScreen(new Point(w.ActualWidth / 2, w.ActualHeight / 2));
        await OnTopAsync(() => RealClickAt(p.X, p.Y));
    }

    /// <summary>
    /// A real click must land on this window, not on another program's window over it (a chat app that keeps coming to
    /// the front, say): for the click, the window is kept above the others.
    /// </summary>
    private async Task OnTopAsync(Func<Task> click)
    {
        var was = w.Topmost;
        w.Topmost = true;
        await Task.Delay(120);
        try { await click(); }
        finally { w.Topmost = was; }
    }

    private async Task<bool> WaitForShellAsync(string condition, int ms)
    {
        for (var t = 0; t < ms; t += 50) { if (await w.ShellQueryAsync<bool>(condition)) return true; await Task.Delay(50); }
        return false;
    }

    private async Task RunStartPageChecksAsync()
    {
        var kept = JsonSerializer.Serialize(w.Settings.StartPage);
        w.Settings.StartPage = new StartLook();
        w.Settings.Commit();
        var tab = await w.OpenTabAsync(null);
        await Task.Delay(1800);
        async Task<string> Js(string s) => (await w.EvalAsync(tab, s)).Trim('"');
        try
        {
            Check("the start page: Recent downloads starts off", await Js("document.querySelector('.sp-sec[data-sec=dl]').classList.contains('off')") == "true");
            Check("no outline inside the search field while it is typed in",
                await Js("(() => { const q = document.querySelector('.sbox input') || document.getElementById('q'); q.focus(); return getComputedStyle(q).outlineStyle; })()") == "none");
            await Js("document.querySelector('[data-a=cz]').click()");
            await Task.Delay(500);

            // Every section's switch hides it, whatever its own layout; and brings it back.
            foreach (var k in StartLook.AllSections)
            {
                var look = $"(() => {{ const e = document.querySelector('.sp-sec[data-sec={k}]'); return e.classList.contains('off') + ' ' + getComputedStyle(e).display; }})()";
                var press = $"document.querySelector('.sp-panel [data-sw=\"sec:{k}\"]').click()";
                if ((await Js(look)).StartsWith("true", StringComparison.Ordinal)) { await Js(press); await Task.Delay(250); }
                await Js(press);
                await Task.Delay(350);
                var off = await Js(look);
                await Js(press);
                await Task.Delay(350);
                var on = await Js(look);
                Check($"Customize hides and shows \"{k}\"", off == "true none" && on.StartsWith("false", StringComparison.Ordinal), $"off: {off}; on: {on}");
            }

            // The dim slider: held for longer than the page's own refresh, it is neither redrawn nor put back.
            await Js("(() => { const r = window.__r = document.querySelector('[data-range=dim]'); r.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true })); r.value = 45; r.dispatchEvent(new Event('input', { bubbles: true })); })()");
            await Task.Delay(2600);
            Check("the dim slider keeps its place while it is held", await Js("window.__r.isConnected + ' ' + window.__r.value + ' ' + document.querySelector('.sp-dim').style.opacity") == "true 45 0.45",
                await Js("window.__r.isConnected + ' ' + window.__r.value + ' ' + document.querySelector('.sp-dim').style.opacity"));
            await Js("window.dispatchEvent(new PointerEvent('pointerup'))");
            await WaitFor(() => w.Settings.StartPage.Dim == 45, 3000);
            Check("and is kept when let go", w.Settings.StartPage.Dim == 45, $"{w.Settings.StartPage.Dim}");
            Check("with its amount beside it", await Js("window.__r.parentElement.querySelector('output').textContent") == "45%");
            await Shot("61-start-customize");
        }
        finally
        {
            w.Settings.StartPage = JsonSerializer.Deserialize<StartLook>(kept) ?? new();
            w.Settings.Commit();
            await w.CloseTabAsync(tab, remember: false);
        }
    }

    private async Task RunMagnetChecksAsync()
    {
        const string magnet = "magnet:?xt=urn:btih:89abcdef0123456789abcdef0123456789abcdef&dn=Harbour+lights+4k";
        await w.ShellQueryAsync<bool>("(() => { const b = document.getElementById('media'); if (!b.__a) { b.__a = b.animate.bind(b); b.animate = (...x) => { window.__pops = (window.__pops || 0) + 1; return b.__a(...x); }; } window.__pops = 0; return true; })()");
        var tab = await w.OpenTabAsync(baseUrl + "/pages/news.html?magnets");
        await WaitFor(() => !tab.IsLoading, 8000);
        await w.EvalAsync(tab, $"(() => {{ const a = document.createElement('a'); a.href = '{magnet}'; a.textContent = 'Magnet'; document.body.append(a); }})()");
        var found = await WaitFor(() => tab.Media.Any(m => m.Kind == MediaKind.Torrent), 7000);
        Check("a magnet link on a page is found like a video", found && tab.Media.Single(m => m.Kind == MediaKind.Torrent).Title == "Harbour lights 4k", tab.Media.FirstOrDefault()?.Title ?? "nothing");
        await Task.Delay(600);
        Check("and the toolbar says Save torrent", (await w.ShellQueryAsync<string>("document.getElementById('media').hidden ? '' : document.getElementById('media-text').textContent")) == "Save torrent");
        var once = await w.ShellQueryAsync<int>("window.__pops");
        for (var i = 0; i < 12; i++) { w.QueueToolbar(); await Task.Delay(60); } // as a running download does
        var still = await w.ShellQueryAsync<int>("window.__pops");
        Check("the Save button lands once, and stays still while the toolbar is updated", once == 1 && still == 1, $"{once}, then {still}");
        if (found && tab.Media.FirstOrDefault(m => m.Kind == MediaKind.Torrent) is { } item)
        {
            await w.StartChoiceAsync(tab, item, item.Choices[0]);
            var sheet = await WaitFor(() => Application.Current.Windows.OfType<AddTorrentSheet>().Any(), 5000);
            Check("choosing it opens the Add torrent sheet", sheet);
            foreach (var s in Application.Current.Windows.OfType<AddTorrentSheet>().ToList()) s.Close();
        }
        // Opened in a new tab by the page, as many torrent sites do: the sheet, and no blank tab.
        await Task.Delay(500);
        var tabs = w.AllTabs.Count;
        await ClickLinkAsync(tab, magnet);
        var again = await WaitFor(() => Application.Current.Windows.OfType<AddTorrentSheet>().Any(), 5000);
        await Task.Delay(500);
        Check("a magnet link opened in a new tab opens the sheet, not a tab", again && w.AllTabs.Count == tabs, $"sheet {again}, tabs {tabs} -> {w.AllTabs.Count}");
        foreach (var s in Application.Current.Windows.OfType<AddTorrentSheet>().ToList()) s.Close();
        await w.CloseTabAsync(tab, remember: false);
    }

    private async Task RunStudioPaneChecksAsync()
    {
        w.RunCommand("downloadswindow");
        await WaitFor(() => MainWindow.StudioForTest is { IsVisible: true }, 5000);
        if (MainWindow.StudioForTest is not { } studio) { Check("the Downloads window opens for its panes", false); return; }
        await Task.Delay(500);
        var pane = studio.DetailsWidthForTest;
        studio.SetDetails(false);
        await Task.Delay(500);
        Check("the Downloads window's details close", !studio.DetailsOpenForTest && studio.DetailsWidthForTest < 1, $"{pane:0} -> {studio.DetailsWidthForTest:0}");
        var tabs = w.AllTabs.Count;
        MainWindow.OpenDownloadSettings();
        await Task.Delay(700);
        Check("Download settings open inside it, not in the browser", studio.SettingsShownForTest && w.AllTabs.Count == tabs && !w.SettingsShowing);
        studio.PressNavForTest("all");
        await Task.Delay(500);
        Check("a place on the rail goes back to the list, the details still closed", !studio.SettingsShownForTest && studio.DetailsWidthForTest < 1, $"{studio.DetailsWidthForTest:0}");
        studio.SetDetails(true);
        await Task.Delay(500);
        Check("and Details brings them back", studio.DetailsOpenForTest && Math.Abs(studio.DetailsWidthForTest - pane) < 1, $"{studio.DetailsWidthForTest:0}");
        studio.Close();
    }

    private async Task RunClickedAppLinkCheckAsync()
    {
        var site = baseUrl.Replace("127.0.0.1", "localhost"); // another site than the page with the link
        var app = new WebApp("round-app", "Round app", site + "/pages/") { Installed = true };
        w.Profile.Apps.Save(app);
        var tab = await w.OpenTabAsync(baseUrl + "/pages/news.html?links");
        await WaitFor(() => !tab.IsLoading, 8000);
        try
        {
            var tabs = w.AllTabs.Count;
            await ClickLinkAsync(tab, site + "/pages/file.html?clicked");
            var opened = await WaitFor(() => MainWindow.AppWindowFor(app.Id) is { Active: { } a } && a.Url.Contains("?clicked"), 10000);
            Check("a link a page opens in a new tab goes to its installed app", opened && w.AllTabs.Count == tabs, $"{MainWindow.AppWindowFor(app.Id)?.Active?.Url ?? "no app window"}, tabs {tabs} -> {w.AllTabs.Count}");
            MainWindow.AppWindowFor(app.Id)?.Close();
            await Task.Delay(500);
        }
        finally
        {
            w.Profile.Apps.Forget(app.Id);
            await w.CloseTabAsync(tab, remember: false);
        }
    }
}
