using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Smarter tab sleeping (Services/TabSleepPolicy, MainWindow.Sleep.cs), on a memory reading the test makes up (never the
    /// computer's own): seldom-used tabs pause first and well-used ones later; with plenty of memory nothing is freed however
    /// long it was hidden; when memory runs low the least used tab goes first, and pinned, kept-awake and unsent-text tabs stay.
    /// </summary>
    private async Task RunSleepStepsAsync()
    {
        const long Gb = 1024L * 1024 * 1024;
        var fixedTimes = w.Suspension;
        var keptSites = w.Settings.KeepAwakeSites.ToList();
        var mode = w.Settings.TabSleep;
        w.Suspension = null; // Settings' Tab sleeping, not the fixed times the earlier steps use
        w.Settings.TabSleep = "auto";
        w.Settings.KeepAwakeSites.Clear();
        var opened = new List<Models.BrowserTab>();
        try
        {
            var home = w.Active!;
            var seldom = await w.OpenTabAsync(baseUrl + "/pages/long.html?sleep=seldom");
            var used = await w.OpenTabAsync(baseUrl + "/pages/long.html?sleep=used");
            var pinned = await w.OpenTabAsync(baseUrl + "/pages/long.html?sleep=pinned");
            var typed = await w.OpenTabAsync(baseUrl + "/pages/long.html?sleep=typed");
            var local = baseUrl.Replace("127.0.0.1", "localhost", StringComparison.Ordinal);
            var kept = await w.OpenTabAsync(local + "/pages/long.html?sleep=kept");
            opened.AddRange([seldom, used, pinned, typed, kept]);
            foreach (var t in opened) await WaitFor(() => !t.IsLoading, 8000);
            // Text typed and not sent: a field the person changed.
            await w.EvalAsync(typed, "(() => { const t = document.createElement('textarea'); document.body.append(t); t.value = 'a reply not sent yet'; return 1; })()");
            await w.ActivateAsync(home);
            seldom.ShownCount = 1;
            used.ShownCount = 12;
            pinned.ShownCount = 0;
            pinned.IsPinned = true;
            typed.ShownCount = 0;
            kept.ShownCount = 0;
            w.KeepAwake(local, true);

            // Hidden for 2 minutes, with plenty of memory.
            MainWindow.MemoryForTest = () => (8 * Gb, 16 * Gb);
            foreach (var t in opened) { t.Life = TabLife.Background; t.HiddenSince = DateTime.UtcNow - TimeSpan.FromMinutes(2); }
            await w.SweepNowAsync();
            await WaitFor(() => seldom.Life == TabLife.Suspended, 3000);
            Check("a tab you seldom use pauses after a minute", seldom.Life == TabLife.Suspended, $"{seldom.Life}");
            Check("one you keep coming back to stays awake longer", used.Life == TabLife.Background, $"{used.Life}");
            Check("pinned tabs and sites kept awake are never paused", pinned.Life == TabLife.Background && kept.Life == TabLife.Background, $"{pinned.Life} {kept.Life}");

            // A week hidden, still plenty of memory: nothing is freed.
            foreach (var t in opened) t.HiddenSince = DateTime.UtcNow - TimeSpan.FromDays(7);
            var none = await w.FreeOneForMemoryAsync(SleepMode.Automatic);
            Check("with plenty of memory nothing is closed, however long it was hidden", none is null && opened.All(t => t.Life != TabLife.Discarded),
                string.Join(",", opened.Select(t => t.Life)));

            // Windows runs low: the least used goes first; the one holding unsent text, the pinned one and the kept one stay.
            MainWindow.MemoryForTest = () => (1 * Gb, 16 * Gb);
            var first = await w.FreeOneForMemoryAsync(SleepMode.Automatic);
            Check("when Windows runs low, the least used tab is closed first, and one holding unsent text is passed over",
                first == seldom && seldom.Life == TabLife.Discarded && seldom.FreedForMemory && typed.Life != TabLife.Discarded,
                $"{first?.Url} typed:{typed.Life}");
            var second = await w.FreeOneForMemoryAsync(SleepMode.Automatic);
            Check("then the next, one at a time; pinned and kept-awake tabs stay",
                second == used && pinned.Life != TabLife.Discarded && kept.Life != TabLife.Discarded, $"{second?.Url}");

            // What it did, in plain words: the menu and Settings.
            var memoryText = w.MemoryText;
            Check("the menu says what sleeping did", memoryText.Contains("closed to free memory") && memoryText.Contains("Windows has"), memoryText);
            w.ShowMenu();
            await Task.Delay(500);
            var drawn = await w.ShellQueryAsync<string>("(() => { const r = document.querySelector('.menu .tabsrow'); let e = r; while (e && e.scrollHeight <= e.clientHeight + 1) e = e.parentElement; if (e) e.scrollTop = e.scrollHeight; return r ? r.innerText : ''; })()");
            Check("the menu's tabs line has what sleeping did, and Windows' memory under it", drawn.Contains("closed to free memory") && drawn.Contains("Windows has"), drawn.Replace('\n', '|'));
            await Task.Delay(300);
            await Shot("90-sleep-menu");
            w.HideMenu();
            await w.ShowSettingsAsync();
            await WaitFor(() => w.SettingsShowing, 6000);
            await Task.Delay(900);
            var text = await w.EvalAsync(w.Active!, "document.body.innerText");
            await w.EvalAsync(w.Active!, "(() => { const e = [...document.querySelectorAll('.k-label')].find(x => x.textContent === 'Tab sleeping'); e?.scrollIntoView({ block: 'center' }); return 1; })()");
            await Task.Delay(500);
            Check("Settings has Tab sleeping as one choice, with what it is doing now",
                text.Contains("Tab sleeping") && text.Contains("closed to free memory") && text.Contains("Never sleep these sites")
                && !text.Contains("Free completely after") && !text.Contains("Memory saver"), "");
            await Shot("91-sleep-settings");
            await w.CloseSettingsAsync();
            w.ShowKeepAwake();
            await Task.Delay(700);
            var panel = await w.ShellQueryAsync<string>("document.querySelector('.sp-card')?.innerText || ''");
            Check("Never sleep these sites lists the kept ones and offers the sites open now", panel.Contains("localhost") && panel.Contains("Sites open now"), panel.Replace('\n', '|'));
            await Shot("92-keep-awake");
            w.CloseDrawer();
        }
        finally
        {
            MainWindow.MemoryForTest = PlentyOfMemory;
            w.Suspension = fixedTimes;
            w.Settings.TabSleep = mode;
            w.Settings.KeepAwakeSites.Clear();
            w.Settings.KeepAwakeSites.AddRange(keptSites);
            foreach (var t in opened) { t.IsPinned = false; if (w.AllTabs.Contains(t)) await w.CloseTabAsync(t, remember: false); }
        }
    }
}
